using System.Runtime.CompilerServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using SpireTimeMachine.Core;
using SpireTimeMachine.Engine;
using SpireTimeMachine.Engine.Handlers;

namespace SpireTimeMachine.Tests;

internal static partial class Program
{
    private static void TestHistoricalPowerRules(string patchesDir)
    {
        TestSharedExoskeletonRule(patchesDir);
        var registry = LoadRealRegistry(patchesDir);
        var profiles = new ProfileManager(registry, () => null, _ => { });
        var harmony = new Harmony("yu.SpireTimeMachine.Tests.HistoricalPowers");
        try
        {
            var handlers = HistoricalPowerHandlers.Create().ToArray();
            Assert(handlers.Length == 6, "Expected six independent historical power rules");
            foreach (var handler in handlers)
            {
                var snapshot = registry.GetTimeline(handler.EntityId)?.FindByTargetVersion(handler.TargetVersion);
                Assert(snapshot?.Entry.RollbackTo.HandlerId == handler.HandlerId, $"Missing historical rule {handler.HandlerId}");
                Assert(handler.CheckCompatibility(out var reason), $"{handler.HandlerId}: {reason}");
                handler.Install(harmony, () => profiles.GetActiveSnapshot(handler.EntityId)?.TargetVersion == handler.TargetVersion);
            }
            var fight = new CombatState();
            var allies = (List<Creature>)AccessTools.Field(typeof(CombatState), "_allies").GetValue(fight)!;
            var enemy = (Creature)RuntimeHelpers.GetUninitializedObject(typeof(Creature));
            AccessTools.Field(typeof(Creature), "<Side>k__BackingField").SetValue(enemy, CombatSide.Enemy);
            for (int i = 0; i < 4; i++) allies.Add(new Creature((Player)RuntimeHelpers.GetUninitializedObject(typeof(Player)), 10, 10));
            var artifact = new ArtifactPower();
            var slippery = new SlipperyPower();
            var skittish = new SkittishPower();
            profiles.SetEntityVersion("POWER.ARTIFACT_POWER", "0.103.2");
            Assert(artifact.GetScaledAmountForMultiplayer(fight, enemy, 10, enemy, null) == 70 &&
                slippery.GetScaledAmountForMultiplayer(fight, enemy, 10, enemy, null) == 40 &&
                skittish.GetScaledAmountForMultiplayer(fight, enemy, 10, enemy, null) == 25, "An individual scaling rule changed its neighbors");
            Assert(artifact.GetScaledAmountForMultiplayer(fight, enemy, 10, allies[0], null) == 13,
                "Native scaling helper behavior on a player target changed");
            profiles.ResetAllToLatest();
            Assert(artifact.GetScaledAmountForMultiplayer(fight, enemy, 10, enemy, null) == 13, "Reset did not restore the current Artifact formula");
        }
        finally { CompatibilityGuard.UninstallOwnerTree(harmony); }
    }

    private sealed class CapInstallProbe(IBalanceRollbackHandler rule, bool fail) : IBalanceRollbackHandler
    {
        public string EntityId => rule.EntityId;
        public string TargetVersion => rule.TargetVersion;
        public string HandlerId => rule.HandlerId;
        public int Checks { get; private set; }
        public Func<bool> Active { get; private set; } = () => false;
        public bool CheckCompatibility(out string? reason)
        {
            Checks++;
            reason = fail ? "injected damage cap failure" : null;
            return !fail;
        }

        public void Install(Harmony owner, Func<bool> isActive)
        {
            rule.Install(owner, isActive);
            Active = isActive;
        }
    }

    private static void TestSharedExoskeletonRule(string patchesDir)
    {
        const string entity = "MONSTER.EXOSKELETON", newer = "0.113.0", older = "0.107.1";
        var original = HistoricalPowerHandlers.Create().Single(h => h.EntityId == entity);
        foreach (var (fail, isolateNewer) in new[] { (false, false), (true, false), (false, true) })
        {
            var coordinator = new PatchOrchestrator();
            coordinator.Registry.LoadFromJsonStrings(Directory.GetFiles(patchesDir, "*.json").Select(File.ReadAllText));
            var guard = coordinator.Guard;
            var profiles = new ProfileManager(coordinator.Registry, () => null, _ => { }, () => false, guard.IsHealthy);
            AccessTools.PropertySetter(typeof(PatchOrchestrator), nameof(PatchOrchestrator.Profiles)).Invoke(coordinator, [profiles]);
            var observer = new CapInstallProbe(original, fail);
            coordinator.RegisterHandler(observer);
            guard.MarkPendingHandler(entity, original.HandlerId, older);
            guard.MarkPendingHandler(entity, original.HandlerId, newer);
            if (isolateNewer) guard.MarkIncompatible(entity, newer, "other component", "unavailable newer data");
            var harmony = new Harmony("yu.SpireTimeMachine.Tests.SharedDamageCap");
            try
            {
                var errors = new List<string>();
                coordinator.InstallRegisteredHandlers(harmony, errors.Add);
                Assert(observer.Checks == 1 && errors.Count == (fail ? 1 : 0), "The shared rule must be checked once");
                var target = AccessTools.Method(typeof(AbstractModel), nameof(AbstractModel.AfterModifyingDamageAmount));
                int callbacks = Harmony.GetPatchInfo(target)?.Postfixes.Count(p => p.owner.StartsWith(harmony.Id + "/stm/")) ?? 0;
                Assert(callbacks == (fail ? 0 : 1), "Both snapshots must share exactly one flash callback after a successful install");
                foreach (string era in new[] { older, newer })
                {
                    bool healthy = !fail && !(isolateNewer && era == newer);
                    Assert(guard.GetStatus(entity, era).State == (healthy ? CompatibilityState.Healthy : CompatibilityState.Incompatible),
                        $"Unexpected compatibility after installing {era}, failed={fail}, isolated newer={isolateNewer}");
                    profiles.ResetAllToLatest();
                    var result = profiles.SetEntityVersion(entity, era);
                    Assert(result == (healthy ? ProfileMutationStatus.Applied : ProfileMutationStatus.InvalidInput) &&
                        observer.Active() == healthy, $"Incorrect shared callback activation in {era}");
                }
                profiles.ResetAllToLatest();
                Assert(!observer.Active(), "Latest Exoskeleton kept a historical callback");
            }
            finally { CompatibilityGuard.UninstallOwnerTree(harmony); }
        }
    }
}
