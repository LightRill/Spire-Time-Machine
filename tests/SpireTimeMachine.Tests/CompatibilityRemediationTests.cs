using System.Runtime.CompilerServices;
using System.Text.Json;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Multiplayer;
using SpireTimeMachine.Core;
using SpireTimeMachine.Core.Models;
using SpireTimeMachine.Engine;

namespace SpireTimeMachine.Tests;

internal static partial class Program
{
    private static void TestMultiplayerHandshake(string patchesDir)
    {
        var registry = LoadRealRegistry(patchesDir);
        var reordered = new RollbackRegistry();
        var copies = registry.PatchFiles.Select(file =>
            JsonSerializer.Deserialize<PatchFile>(JsonSerializer.Serialize(file))!).Reverse().ToArray();
        foreach (var file in copies) file.Entries.Reverse();
        reordered.LoadFromPatchFiles(copies);
        Assert(registry.ManifestDigest.Length == 8 && registry.ManifestDigest == reordered.ManifestDigest,
            "Canonical manifest digest must be independent of file and entry order");
        var card = copies.SelectMany(file => file.Entries).Select(entry => entry.RollbackTo.Card)
            .First(payload => payload?.EnergyCost != null && payload.CanonicalVars is { Count: > 1 })!;
        card.CanonicalVars = card.CanonicalVars!.Reverse().ToDictionary(pair => pair.Key, pair => pair.Value);
        card.PortraitResPath = "res://changed-art.png";
        copies[0].Entries[0].Summary["eng"] = "Edited display text";
        copies[0].Entries[0].RollbackTo.LocOverrides = new() { ["eng"] = new() { ["cards/EXAMPLE.title"] = "Example" } };
        reordered.LoadFromPatchFiles(copies);
        Assert(registry.ManifestDigest == reordered.ManifestDigest, "Dictionary order and display fields changed the gameplay handshake");
        card.EnergyCost++;
        var changed = new RollbackRegistry();
        changed.LoadFromPatchFiles(copies);
        Assert(changed.ManifestDigest != registry.ManifestDigest, "Changing only a card cost must change the digest");
        card.EnergyCost--;
        var hp = copies.SelectMany(file => file.Entries).Select(entry => entry.RollbackTo.Monster?.MinInitialHp).First(value => value != null)!;
        hp.Base++;
        changed.LoadFromPatchFiles(copies);
        Assert(changed.ManifestDigest != registry.ManifestDigest, "Changing only monster HP must change the digest");
        hp.Base--;
        string nextRevision = RollbackRegistry.ComputeManifestDigest(registry.AllTimelines.SelectMany(t => t.Snapshots),
            ModEntry.GameplayBehaviorRevision + 1);
        Assert(MultiplayerHandshakePatcher.BuildToken("vanilla", registry.ManifestDigest) != MultiplayerHandshakePatcher.BuildToken("vanilla", nextRevision),
            "A behavior-only revision must change the native handshake token");
        CheckPortraitFailureIsolation(registry.PatchFiles);
        var profiles = new ProfileManager(registry, () => null, _ => { });
        string modName = $"{ModEntry.ModId}-{ModEntry.ModVersion}";
        var original = new List<string> { "Other-2", modName };
        var cosmetics = new List<string> { "OtherCosmetic-1" };
        PeerVersionInfo Advertise(ProfileManager peer, RollbackRegistry rules)
        {
            var info = new PeerVersionInfo { version = "v0.114.0", idDatabaseHash = 42,
                gameplayAffectingMods = original, otherMods = cosmetics };
            var token = MultiplayerHandshakePatcher.BuildToken(peer.EffectiveFingerprint, rules.ManifestDigest);
            MultiplayerHandshakePatcher.ReplaceGameplayToken(ref info, token, true);
            Assert(info.gameplayAffectingMods!.Count == 2 && info.gameplayAffectingMods[0] == "Other-2" &&
                ReferenceEquals(info.otherMods, cosmetics), "Advertisement modified another mod");
            return info;
        }

        static void AssertMismatch(PeerVersionInfo local, PeerVersionInfo remote, string scenario)
        {
            var difference = new ConnectionFailureExtraInfo { localInfo = local, remoteInfo = remote };
            Assert(difference.GetMissingModsOnLocal(false).SequenceEqual([remote.gameplayAffectingMods![1]]) &&
                difference.GetMissingModsOnRemote(false).SequenceEqual([local.gameplayAffectingMods![1]]) &&
                difference.GetMissingModsOnLocal(true).Count == 0 && difference.GetMissingModsOnRemote(true).Count == 0,
                $"{scenario}: native difference should name only the two rule advertisements");
        }

        var clean = Advertise(profiles, registry);
        Assert(clean.gameplayAffectingMods![1] == $"{modName}+cfg:vanilla:m{registry.ManifestDigest}", "Latest must advertise vanilla");
        Assert(clean.gameplayAffectingMods.SequenceEqual(Advertise(profiles, reordered).gameplayAffectingMods!),
            "Matching profiles with reordered files must advertise identically");

        var alternate = new RollbackRegistry();
        alternate.LoadFromPatchFiles(registry.PatchFiles.SkipLast(1));
        var peer = new ProfileManager(alternate, () => null, _ => { });
        string id = "CARD.LULLABY";
        string version = registry.GetTimeline(id)!.Snapshots[0].TargetVersion;
        profiles.SetEntityVersion(id, version);
        peer.SetEntityVersion(id, version);
        var lullaby = Advertise(profiles, registry);
        AssertMismatch(clean, lullaby, "Single selected card");
        Assert(profiles.EffectiveSelectedVersions.Count == 1 && peer.EffectiveSelectedVersions.Count == 1 &&
            profiles.EffectiveFingerprint == peer.EffectiveFingerprint && alternate.ManifestDigest != registry.ManifestDigest,
            "Manifest-only peers must have the same effective selection and distinct manifests");
        AssertMismatch(lullaby, Advertise(peer, alternate), "Only manifest differs");

        profiles.ResetAllToLatest();
        profiles.SetEntityVersion("CARD.CHO_READY", version);
        Assert(profiles.EffectiveSelectedVersions.Count == 1 && profiles.EffectiveSelectedVersions["CARD.CHO_READY"] == version,
            "Second entity must select the same target version");
        AssertMismatch(lullaby, Advertise(profiles, registry), "Different entities, one identical target version");
        profiles.ResetAllToLatest();
        var blaze = registry.GetTimeline("CARD.BLAZE")!.Snapshots.Single(s => s.IsDisabledInVersion);
        profiles.SetEntityVersion(blaze.EntityId, blaze.TargetVersion);
        AssertMismatch(clean, Advertise(profiles, registry), "Added card disabled");
        profiles.ResetAllToLatest();

        Assert(original.SequenceEqual(["Other-2", modName]) && cosmetics.SequenceEqual(["OtherCosmetic-1"]),
            "Handshake contaminated the original mod lists");
        Assert(clean.gameplayAffectingMods.SequenceEqual(Advertise(profiles, registry).gameplayAffectingMods!), "Reset must restore original token");
        PeerVersionInfo absent = default;
        MultiplayerHandshakePatcher.ReplaceGameplayToken(ref absent, "example", false);
        Assert(absent.gameplayAffectingMods == null, "Unmodded empty peer must stay empty");
        MultiplayerHandshakePatcher.ReplaceGameplayToken(ref absent, "example", true);
        Assert(absent.gameplayAffectingMods!.SequenceEqual(new[] { "example" }), "Modded test hosts must include the token");

        // Verify disconnect mismatch classification distinguishes config/share-code vs version vs manifest vs missing mod.
        string tokLocal = MultiplayerHandshakePatcher.BuildToken("3F9AF965", registry.ManifestDigest);
        string tokHostDiffCfg = MultiplayerHandshakePatcher.BuildToken("7DCF55E6", registry.ManifestDigest);
        string tokHostOldVer = $"{ModEntry.ModId}-0.13.0+cfg:7DCF55E6:m{registry.ManifestDigest}";
        string tokHostDiffManifest = MultiplayerHandshakePatcher.BuildToken("3F9AF965", alternate.ManifestDigest);

        Assert(MultiplayerHandshakePatcher.TryParseToken(tokLocal, out var parsedLocal) &&
               parsedLocal.ModVersion == ModEntry.ModVersion &&
               parsedLocal.ConfigFingerprint == "3F9AF965" &&
               parsedLocal.ManifestDigest == registry.ManifestDigest,
            "TryParseToken must parse full handshake tokens");
        Assert(MultiplayerHandshakePatcher.TryParseToken($"{ModEntry.ModId}-0.12.0", out var parsedLegacy) &&
               parsedLegacy.ModVersion == "0.12.0" && parsedLegacy.ConfigFingerprint == null,
            "TryParseToken must parse legacy version-only tokens");

        Assert(MultiplayerHandshakePatcher.DiagnoseMismatch([tokLocal], [tokHostDiffCfg]).Kind == HandshakeMismatchKind.ConfigMismatch,
            "Same version + manifest with different cfg must classify as ConfigMismatch");
        Assert(MultiplayerHandshakePatcher.DiagnoseMismatch([tokLocal], [tokHostOldVer]).Kind == HandshakeMismatchKind.VersionMismatch,
            "Different mod version must classify as VersionMismatch");
        Assert(MultiplayerHandshakePatcher.DiagnoseMismatch([tokLocal], [tokHostDiffManifest]).Kind == HandshakeMismatchKind.ManifestMismatch,
            "Same version with different manifest must classify as ManifestMismatch");
        Assert(MultiplayerHandshakePatcher.DiagnoseMismatch([tokLocal], Array.Empty<string>()).Kind == HandshakeMismatchKind.MissingOnRemote,
            "Missing STM on remote must classify as MissingOnRemote");
        Assert(MultiplayerHandshakePatcher.DiagnoseMismatch(Array.Empty<string>(), [tokHostDiffCfg]).Kind == HandshakeMismatchKind.MissingOnLocal,
            "Missing STM on local must classify as MissingOnLocal");
        Assert(MultiplayerHandshakePatcher.DiagnoseMismatch(["OtherMod-1"], ["OtherMod-2"]).Kind == HandshakeMismatchKind.None,
            "Unrelated mod mismatches must not be intercepted");

        Assert(MultiplayerHandshakePatcher.TryFormatMismatchMessage([tokLocal, "ExtraLocal-1"], [tokHostDiffCfg, "ExtraHost-2"], localIsHost: false, "zhs", out string zhsCfgMsg) &&
               zhsCfgMsg.Contains("联机码不一致") && zhsCfgMsg.Contains("#3F9AF965") && zhsCfgMsg.Contains("#7DCF55E6") &&
               zhsCfgMsg.Contains("ExtraLocal-1") && zhsCfgMsg.Contains("ExtraHost-2") && !zhsCfgMsg.Contains("版本不兼容"),
            $"Unexpected zhs config mismatch message: {zhsCfgMsg}");
        Assert(MultiplayerHandshakePatcher.TryFormatMismatchMessage([tokLocal], [tokHostOldVer], localIsHost: false, "zhs", out string zhsVerMsg) &&
               zhsVerMsg.Contains("版本不兼容") && zhsVerMsg.Contains("v0.13.0") && zhsVerMsg.Contains($"v{ModEntry.ModVersion}") && !zhsVerMsg.Contains("联机码不一致"),
            $"Unexpected zhs version mismatch message: {zhsVerMsg}");
        Assert(MultiplayerHandshakePatcher.TryFormatMismatchMessage([tokLocal], [tokHostDiffManifest], localIsHost: true, "eng", out string engManMsg) &&
               engManMsg.Contains("Patch Data Incompatible") && engManMsg.Contains(registry.ManifestDigest) && engManMsg.Contains(alternate.ManifestDigest),
            $"Unexpected eng manifest mismatch message: {engManMsg}");
        Assert(!MultiplayerHandshakePatcher.TryFormatMismatchMessage(["OtherMod-1"], ["OtherMod-2"], localIsHost: false, "zhs", out _),
            "Non-STM mod mismatch must leave vanilla formatting intact");
        string legacy = $"{ModEntry.ModId}-{ModEntry.ModVersion}";
        foreach (string incomplete in new[] { legacy, legacy + "+cfg:", legacy + "+cfg:123:m", legacy + "+cfg::m123" })
        {
            Assert(MultiplayerHandshakePatcher.DiagnoseMismatch([tokLocal], [incomplete]).Kind == HandshakeMismatchKind.MetadataMissing &&
                   MultiplayerHandshakePatcher.DiagnoseMismatch([incomplete], [tokLocal]).Kind == HandshakeMismatchKind.MetadataMissing,
                "Both peers must diagnose an incomplete handshake");
        }
        foreach (string language in new[] { "fra", "jpn", "kor", "deu", "eng", "zhs", "zht" })
        {
            bool chinese = language.StartsWith("zh", StringComparison.Ordinal);
            Assert(MultiplayerHandshakePatcher.TryFormatMismatchMessage([tokLocal], [legacy], false, language, out string detail) &&
                   detail.Contains(chinese ? "握手信息不完整" : "Incomplete Spire Time Machine handshake") &&
                   !detail.Contains("manifests differ") && !detail.Contains('?'),
                $"Missing metadata message for {language}: {detail}");
            Assert(MultiplayerHandshakePatcher.TryFormatMismatchMessage([tokLocal], [tokHostDiffCfg], false, language, out detail) &&
                   detail.Contains(chinese ? "联机码不一致" : "Co-op Code Mismatch"), $"Fallback language {language}: {detail}");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int InstallationTarget() => 1;
    private static void InstallationPostfix(ref int __result) => __result++;

    private static void CheckPortraitFailureIsolation(IReadOnlyList<PatchFile> manifests)
    {
        const string module = "Engine.Card.PortraitOverlay";
        var orchestrator = new PatchOrchestrator();
        orchestrator.Registry.LoadFromPatchFiles(manifests);
        orchestrator.Guard.MarkIncompatible(module, "Missing portrait getter");
        orchestrator.IsolateFailedModules();
        var snapshots = orchestrator.Registry.AllTimelines.SelectMany(t => t.Snapshots).ToArray();
        var affected = snapshots.Where(s => !orchestrator.Guard.IsHealthy(s.EntityId, s.TargetVersion)).ToArray();
        Assert(affected.Length == 5 && affected.All(s => !string.IsNullOrWhiteSpace(s.Entry.RollbackTo.Card?.PortraitResPath)) &&
            orchestrator.Guard.IsHealthy("CARD.CHO_READY", "0.113.0"), "Portrait failure must isolate exactly the five historical artwork snapshots");
        Assert(orchestrator.Guard.TryExecute(module, () => { }), "Module retry failed");
        orchestrator.IsolateFailedModules();
        Assert(snapshots.All(s => orchestrator.Guard.IsHealthy(s.EntityId, s.TargetVersion)), "Retry did not restore dependent snapshots");

        // Shared concrete getters can serve several versions of the same model.
        var timeline = orchestrator.Registry.GetTimeline("CARD.SIDESTEP")!;
        var parent = new Harmony("yu.SpireTimeMachine.Tests.ConcreteGetterScope");
        bool NeedsPortrait(VersionSnapshot s) => !string.IsNullOrWhiteSpace(s.Entry.RollbackTo.Card?.PortraitResPath);
        orchestrator.Guard.InstallForSnapshots(parent, timeline, "test-getter", NeedsPortrait,
            _ => throw new MissingMethodException(), _ => { });
        Assert(timeline.Snapshots.All(s => orchestrator.Guard.IsHealthy(s.EntityId, s.TargetVersion) != NeedsPortrait(s)),
            "A concrete getter failed outside its version scope");
        orchestrator.Guard.InstallForSnapshots(parent, timeline, "test-getter", NeedsPortrait, _ => { }, _ => { });
        Assert(timeline.Snapshots.All(s => orchestrator.Guard.IsHealthy(s.EntityId, s.TargetVersion)),
            "Successful getter retry left a dependent version disabled");
    }

    private static void TestScopedInstallation()
    {
        var guard = new CompatibilityGuard();
        var parent = new Harmony("yu.SpireTimeMachine.Tests.Atomic");
        var target = AccessTools.Method(typeof(Program), nameof(InstallationTarget));
        var patch = new HarmonyMethod(typeof(Program), nameof(InstallationPostfix));
        try
        {
            bool installed = guard.TryInstall(parent, "CARD.A", "1", "bad", owner =>
            {
                owner.Patch(target, postfix: patch);
                throw new MissingMethodException("Second hook unavailable");
            });
            Assert(!installed && InstallationTarget() == 1, "Failed batch must remove its first hook");
            Assert(guard.TryInstall(parent, "CARD.A", "2", "good", owner => owner.Patch(target, postfix: patch)), "Healthy sibling must install");
            Assert(!guard.IsHealthy("CARD.A", "1") && guard.IsHealthy("CARD.A", "2") && guard.IsHealthy("CARD.A", "latest"), "Failure must isolate only the target");
            Assert(guard.GetStatus("CARD.A").State == CompatibilityState.Incompatible && InstallationTarget() == 2, "Later success must not erase the aggregate failure");
            guard.MarkIncompatible("CARD.A", "1", "other", "unrelated failure");
            Assert(guard.TryInstall(parent, "CARD.A", "1", "bad", _ => { }) &&
                guard.GetStatus("CARD.A", "1").Message == "unrelated failure", "Retry removed another component's issue");
            Assert(guard.TryInstall(parent, "CARD.A", "1", "other", _ => { }) &&
                guard.IsHealthy("CARD.A", "1") && guard.Records["CARD.A"].State == CompatibilityState.Healthy,
                "Retry of the last failed component did not restore health");
        }
        finally { CompatibilityGuard.UninstallOwnerTree(parent); }
        Assert(InstallationTarget() == 1, "Owner cleanup left a patch");

        var install = new PatchOrchestrator();
        install.Registry.LoadFromJsonStrings(new[] { """{"patchVersion":"2","previousVersion":"1","entries":[{"entityId":"CARD.B","supportedGameVersions":">0.114.0"}]}""" });
        install.CheckSupportedVersions();
        Assert(!install.Guard.IsHealthy("CARD.B", "1"), "Entry range must control runtime health");

        var surviving = new CrabRagePower();
        var vars = AccessTools.Field(typeof(PowerModel), "_dynamicVars");
        _ = surviving.DynamicVars;
        Assert(vars.GetValue(surviving) != null, "Cache must be warm before reset");
        var warnings = new List<string>();
        PatchOrchestrator.ResetAuxiliaryCaches(new (Type, string, Func<AbstractModel>)[]
        {
            (typeof(PowerModel), "broken", () => throw new KeyNotFoundException()),
            (typeof(PowerModel), "survivor", () => surviving)
        }, warnings.Add);
        Assert(warnings.Count == 1 && warnings[0].Contains("broken") && vars.GetValue(surviving) == null, "An unrelated cache must still be reset");
    }
}
