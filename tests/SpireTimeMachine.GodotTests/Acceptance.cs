using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Debug;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Connection;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using SpireTimeMachine;
using SpireTimeMachine.Engine;

public partial class Acceptance : Node
{
    public override async void _Ready()
    {
        try
        {
            string game = System.Environment.GetEnvironmentVariable("STM_TEST_GAME") ?? throw new Exception("STM_TEST_GAME is required");
            string bundle = System.Environment.GetEnvironmentVariable("STM_TEST_BUNDLE") ?? throw new Exception("STM_TEST_BUNDLE is required");
            string pack = Path.Combine(bundle, "SpireTimeMachine.pck");
            var context = AssemblyLoadContext.GetLoadContext(GetType().Assembly)!;
            context.Resolving += (loader, name) =>
            {
                string file = Path.Combine(game, "data_sts2_windows_x86_64", name.Name + ".dll");
                return File.Exists(file) ? loader.LoadFromAssemblyPath(file) : null;
            };
            Check(ProjectSettings.LoadResourcePack(Path.Combine(game, "SlayTheSpire2.pck")), "game PCK");
            Check(ProjectSettings.LoadResourcePack(pack), "Mod PCK");
            if (System.Environment.GetEnvironmentVariable("STM_TEST_SPINE") == "1")
            {
                string library = Path.Combine(game, "libspine_godot.windows.template_release.x86_64.dll").Replace('\\', '/');
                Check(File.Exists(library), $"Steam Spine library was not found at {library}");
                const string descriptor = "user://steam_spine.gdextension";
                File.WriteAllText(ProjectSettings.GlobalizePath(descriptor),
                    "[configuration]\nentry_symbol=\"spine_godot_library_init\"\ncompatibility_minimum=\"4.1\"\n" +
                    $"[libraries]\nwindows.x86_64=\"{library}\"\n");
                var status = GDExtensionManager.LoadExtension(descriptor);
                Check(ClassDB.ClassExists("SpineSkeletonDataResource"), $"Steam Spine registration failed ({status})");
            }
            InitializeMod(bundle);
            var bridge = typeof(Node).Assembly.GetType("Godot.Bridge.ScriptManagerBridge", throwOnError: true)!;
            AccessTools.Method(bridge, "LookupScriptsInAssembly").Invoke(null, [typeof(ModelDb).Assembly]);
            VerifyHandshake();
            MegaCrit.Sts2.Core.TestSupport.TestMode.IsOn = true;
            MegaCrit.Sts2.Core.Saves.SaveManager.Instance.InitPrefsDataForTest();
            MegaCrit.Sts2.Core.Saves.SaveManager.Instance.InitSettingsDataForTest();
            MegaCrit.Sts2.Core.Localization.LocManager.Initialize();
            await VerifyHistoricalHandlers();
            await VerifyGrappleTuneShot();
            await VerifyDoorEncounters();
            await VerifyHistoricalCardRules();
            await VerifyHistoricalRelics();
            await VerifyHistoricalPowers();
            VerifyMechanicsAndVisibility();
            await VerifyExhaustiveCatalogSweep();
            await VerifyNativeScreen();
            await VerifyFrameUploads();
            GD.Print("STM_NATIVE_OK");
            GetTree().Quit();
        }
        catch (Exception ex)
        {
            GD.PushError(ex.ToString());
            GetTree().Quit(1);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void InitializeMod(string bundle)
    {
        // The portable test editor lives outside Steam. Let the game parse the installed release metadata.
        var metadata = new Harmony("SpireTimeMachine.Tests.ReleaseMetadata");
        try
        {
            metadata.Patch(AccessTools.Method(typeof(ReleaseInfoManager), "GetPossibleReleaseInfoPaths"),
                postfix: new HarmonyMethod(typeof(Acceptance), nameof(UseInstalledReleaseInfo)));
            Check(ReleaseInfoManager.Instance.ReleaseInfo?.Version == "v0.114.0", "Unexpected game baseline");
        }
        finally { metadata.UnpatchAll(metadata.Id); }
        Check(System.Environment.Version.Major == 9, $"Expected .NET 9, got {System.Environment.Version}");
        var assembly = typeof(ModEntry).Assembly;
        using var manifestStream = File.OpenRead(Path.Combine(bundle, "mod_manifest.json"));
        var manifest = ModManifest.ReadFromStream(manifestStream, out var errors) ?? throw new InvalidDataException("Unreadable mod_manifest.json");
        Check(errors is not { Count: > 0 } && manifest.id == ModEntry.ModId && manifest.hasPck && manifest.hasDll && manifest.affectsGameplay,
            $"Invalid gameplay bundle manifest in {bundle}");
        Check(manifest.version == ModEntry.ModVersion, $"Manifest version {manifest.version} differs from loaded assembly version {ModEntry.ModVersion}");
        static string Hash(string file)
        {
            using var stream = File.OpenRead(file);
            return Convert.ToHexString(SHA256.HashData(stream));
        }
        string dllHash = Hash(Path.Combine(bundle, "SpireTimeMachine.dll"));
        // Godot loads debug assemblies from streams, so Assembly.Location can be empty. Match its MVID to the shadow image.
        string loadedPath = assembly.Location.Length != 0 ? assembly.Location :
            System.Environment.GetEnvironmentVariable("STM_TEST_SHADOW_DLL") ?? throw new Exception("STM_TEST_SHADOW_DLL is required");
        using var image = File.OpenRead(loadedPath);
        Check(Convert.ToHexString(SHA256.HashData(image)) == dllHash, $"Assembly bytes at {loadedPath} differ from bundle {bundle}");
        image.Position = 0;
        using var pe = new PEReader(image);
        var metadataReader = pe.GetMetadataReader();
        var mvid = metadataReader.GetGuid(metadataReader.GetModuleDefinition().Mvid);
        Check(assembly.ManifestModule.ModuleVersionId == mvid, $"Running assembly does not match {loadedPath}");
        GD.Print($"STM_NATIVE_BUNDLE {bundle} | version={manifest.version} | DLL SHA256={dllHash} | PCK SHA256={Hash(Path.Combine(bundle, "SpireTimeMachine.pck"))} | MVID={mvid}");
        var mod = new Mod
        {
            path = bundle, state = ModLoadState.Loaded, manifest = manifest, assemblies = new() { assembly }
        };
        var mods = (List<Mod>)typeof(ModManager).GetField("_mods", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        mods.Add(mod);
        typeof(ModManager).GetProperty("State")!.SetValue(null, ModManagerState.Initialized);
        ModEntry.Initialize();
        var guard = PatchOrchestrator.Instance.Guard;
        var unresolved = guard.Records.Values.Where(r => r.State != SpireTimeMachine.Core.CompatibilityState.Healthy).ToArray();
        Check(unresolved.Length == 0, string.Join(", ", unresolved.Select(r => $"{r.Key}: {r.Message}")));
        MegaCrit.Sts2.Core.Modding.AssemblyInfo.Init();
        ModelDb.Init();
        ModelIdSerializationCache.Init();
        ModelDb.InitIds();
        GD.Print($"Runtime {System.Environment.Version} / STM {ModEntry.ModVersion}");
    }

    private static void UseInstalledReleaseInfo(ref string[] __result) =>
        __result = new[] { Path.Combine(System.Environment.GetEnvironmentVariable("STM_TEST_GAME")!, "release_info.json") };

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }

    private sealed class Transport : IHandshakeHandler
    {
        public NetGameType Type => NetGameType.Host;
        public bool? Accepted { get; private set; }
        public void SendHandshakeMessage(ulong id, PacketWriter writer) { }
        public void HandshakeFailed(ulong id, NetErrorInfo error)
        {
            Check(error.GetReason() == NetError.ModMismatch, error.ToString());
            Accepted = false;
        }
        public void HandshakeSucceeded(ulong id, PeerVersionInfo peer) => Accepted = true;
    }

    private static void VerifyHandshake()
    {
        var runtime = PatchOrchestrator.Instance;
        var manifests = runtime.Registry.PatchFiles.ToArray();
        runtime.Profiles.ResetAllToLatest();
        var originalMods = ModManager.GetGameplayRelevantModNameList()!;
        var originalCosmetics = ModManager.GetNonGameplayRelevantModNameList()!;
        string modName = $"{ModEntry.ModId}-{ModEntry.ModVersion}";
        Check(originalMods.SequenceEqual([modName]), "Unexpected gameplay mod list before handshake");
        var allLatest = PeerVersionInfo.LocalDefault();
        Check(allLatest.version == "v0.114.0" && allLatest.gameplayAffectingMods!.Single() ==
            $"{modName}+cfg:vanilla:m{runtime.Registry.ManifestDigest}", "Incorrect all-latest rule advertisement");

        bool Connect(PeerVersionInfo local, PeerVersionInfo remote)
        {
            // This game protocol keys the exchange by peer ID and has no serialized nonce.
            const ulong peerId = 2;
            Check(local.version == remote.version && local.branch == remote.branch &&
                local.idDatabaseHash == remote.idDatabaseHash && local.otherMods!.SequenceEqual(remote.otherMods!),
                "Handshake fixture changed an unrelated protocol field");
            var writer = new PacketWriter();
            HandshakeManager.WriteHandshakeMessage(peerId, remote, writer);
            var reader = new PacketReader();
            reader.Reset(writer.Buffer.Take(writer.BytePosition).ToArray());
            var transport = new Transport();
            var handshake = new HandshakeManager(transport, local, new PacketWriter());
            handshake.BeginHandshakeFor(peerId);
            handshake.HandshakeMessageReceived(peerId, reader);
            return transport.Accepted ?? throw new Exception("No handshake result");
        }

        try
        {
            Check(Connect(allLatest, PeerVersionInfo.LocalDefault()), "Identical vanilla profiles did not connect");
            var previousRelease = allLatest;
            previousRelease.gameplayAffectingMods = [$"{ModEntry.ModId}-0.14.0+cfg:vanilla:m{runtime.Registry.ManifestDigest}"];
            Check(!Connect(allLatest, previousRelease) && !Connect(previousRelease, allLatest),
                "The native handshake must reject v0.14.0 and the current release even when both advertise identical rules");
            // Gameplay token captured from the published v0.14.0 ZIP by the pre-release audit.
            previousRelease.gameplayAffectingMods = ["SpireTimeMachine-0.14.0+cfg:8201D62F:mF7477B02"];
            Check(!Connect(allLatest, previousRelease) && !Connect(previousRelease, allLatest),
                "The gameplay token from the published v0.14.0 ZIP must be refused in both directions");
            string id = "CARD.LULLABY";
            string target = runtime.Registry.GetTimeline(id)!.Snapshots[0].TargetVersion;
            runtime.Profiles.SetEntityVersion(id, target);
            var lullaby = PeerVersionInfo.LocalDefault();
            Check(!Connect(allLatest, lullaby) && Connect(lullaby, PeerVersionInfo.LocalDefault()),
                "Expected identical selected card to connect and unselected card to reject");
            string originalDigest = runtime.Registry.ManifestDigest;
            string fingerprint = runtime.Profiles.EffectiveFingerprint;
            runtime.Registry.LoadFromPatchFiles(manifests.SkipLast(1));
            Check(runtime.Registry.ManifestDigest != originalDigest && runtime.Profiles.EffectiveFingerprint == fingerprint &&
                runtime.Profiles.EffectiveSelectedVersions.Count == 1 && runtime.Profiles.EffectiveSelectedVersions[id] == target &&
                runtime.Registry.GetTimeline(id)!.FindByTargetVersion(target) != null, "Invalid manifest-only handshake fixture");
            Check(!Connect(lullaby, PeerVersionInfo.LocalDefault()), "Same selection with a different manifest connected");
            runtime.Registry.LoadFromPatchFiles(manifests.Reverse());
            Check(Connect(lullaby, PeerVersionInfo.LocalDefault()), "Reordering identical manifests broke reconnect");

            runtime.Profiles.ResetAllToLatest();
            runtime.Profiles.SetEntityVersion("CARD.CHO_READY", target);
            Check(runtime.Profiles.EffectiveSelectedVersions.Count == 1 && runtime.Profiles.EffectiveSelectedVersions["CARD.CHO_READY"] == target &&
                !Connect(lullaby, PeerVersionInfo.LocalDefault()), "Different entities with the same number of equal-version pins connected");
            runtime.Profiles.ResetAllToLatest();
            var blaze = runtime.Registry.GetTimeline("CARD.BLAZE")!.Snapshots.Single(s => s.IsDisabledInVersion);
            runtime.Profiles.SetEntityVersion(blaze.EntityId, blaze.TargetVersion);
            Check(!Connect(allLatest, PeerVersionInfo.LocalDefault()), "Disabling an added card did not reject a latest peer");
            runtime.Profiles.ResetAllToLatest();
            Check(Connect(allLatest, PeerVersionInfo.LocalDefault()), "Reverted profiles did not reconnect");
            Check(originalMods.SequenceEqual([modName]) && ModManager.GetGameplayRelevantModNameList()!.SequenceEqual(originalMods) &&
                ModManager.GetNonGameplayRelevantModNameList()!.SequenceEqual(originalCosmetics),
                "Handshake annotations escaped into the native mod lists");
            GD.Print("PASS native handshake (equal, v0.14.0 rejected both ways, different card, equal-version different entities, disabled card, manifest only, reconnect, clean mod lists)");
        }
        finally
        {
            runtime.Registry.LoadFromPatchFiles(manifests);
            runtime.Profiles.ResetAllToLatest();
        }
    }
}
