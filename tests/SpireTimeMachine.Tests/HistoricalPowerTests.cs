using System.Runtime.CompilerServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models.Powers;
using SpireTimeMachine.Core;
using SpireTimeMachine.Engine.Handlers;

namespace SpireTimeMachine.Tests;

internal static partial class Program
{
    private static void TestHistoricalPowerRules(string patchesDir)
    {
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
}
