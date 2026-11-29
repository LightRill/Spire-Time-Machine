using HarmonyLib;
using MegaCrit.Sts2.Core.Localization;
using SpireTimeMachine.Core;
using SpireTimeMachine.Core.Models;
using SpireTimeMachine.Engine;
using SpireTimeMachine.UI;

namespace SpireTimeMachine.Tests;

internal static partial class Program
{
    private static void TestMechanicsAndVisibility(string patchesDir)
    {
        RollbackRegistry registry = LoadRealRegistry(patchesDir);
        var all = registry.AllTimelines.ToList();
        var mechanics = all.Where(t => TimeMachineScreenController.MatchesCategory(t, TimeMachineScreenController.CategoryFilter.Mechanics)).ToArray();
        Assert(mechanics.Length == 5 && mechanics.Count(t => t.EntityKind == EntityKind.Power) == 4
            && mechanics.Single(t => t.EntityKind == EntityKind.Potion).EntityId == "POTION.LIQUID_MEMORIES", "Mechanics filter must expose four powers and the potion");
        var crossbow = registry.GetTimeline("RELIC.CROSSBOW")!;
        Assert(crossbow.EntityKind == EntityKind.Ancient && registry.GetTimeline("CARD.CROSSBOW") == null
            && !TimeMachineScreenController.MatchesCategory(crossbow, TimeMachineScreenController.CategoryFilter.Card)
            && TimeMachineScreenController.MatchesCategory(crossbow, TimeMachineScreenController.CategoryFilter.Relic)
            && TimeMachineScreenController.MatchesCategory(crossbow, TimeMachineScreenController.CategoryFilter.Ancient),
            "Crossbow must appear only under Relics / Ancients and never under Cards");
        var cardNerfs = registry.BuildPresetByDirections(ChangeDirection.PlayerNerf | ChangeDirection.MixedLeansNerf,
            entityFilter: t => TimeMachineScreenController.MatchesCategory(t, TimeMachineScreenController.CategoryFilter.Card));
        Assert(!cardNerfs.ContainsKey("RELIC.CROSSBOW"), "Card presets must not include RELIC.CROSSBOW");

        var profiles = new ProfileManager(registry, () => null, _ => { });
        var harmony = new Harmony("yu.SpireTimeMachine.Tests.HistoricalMoveVisibility");
        try
        {
            new LocOverlayPatcher().Install(harmony, registry, profiles, new CompatibilityGuard());
            var table = new LocTable("monsters", new Dictionary<string, string>());
            const string key = "TEST_SUBJECT.moves.POUNCE.title";
            void ExpectMissing()
            {
                Assert(!table.HasEntry(key), "Vanilla should hide the historical-only move key");
                try { table.GetRawText(key); }
                catch (LocException) { return; }
                throw new Exception("Raw lookup unexpectedly returned an absent move key");
            }
            ExpectMissing();
            profiles.SetEntityVersion("MONSTER.TEST_SUBJECT", "0.99.1");
            Assert(table.HasEntry(key) && !string.IsNullOrWhiteSpace(table.GetRawText(key)) && table.HasEntry("TEST_SUBJECT.moves.POUNCE_MOVE.title"), "Both historical Pounce names must resolve when active");
            var historical = profiles.GetActiveSnapshot("MONSTER.TEST_SUBJECT")!;
            using (PreviewOverrideScope.EnterVanillaBypass()) ExpectMissing();
            profiles.ResetAllToLatest();
            using (PreviewOverrideScope.EnterMonsterPreview(historical, false))
                Assert(table.HasEntry(key) && !string.IsNullOrWhiteSpace(table.GetRawText(key)), "An inactive historical preview can resolve its own key");
            ExpectMissing();
        }
        finally { CompatibilityGuard.UninstallOwnerTree(harmony); }
    }
}
