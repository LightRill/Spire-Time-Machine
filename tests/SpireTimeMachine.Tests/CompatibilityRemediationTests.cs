using System.Runtime.CompilerServices;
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
        reordered.LoadFromPatchFiles(registry.PatchFiles.Reverse());
        Assert(registry.ManifestDigest.Length == 8 && registry.ManifestDigest == reordered.ManifestDigest,
            "Canonical manifest digest must be independent of file order");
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
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int InstallationTarget() => 1;
    private static void InstallationPostfix(ref int __result) => __result++;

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
