using System;
using System.Linq;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Potions;
using MegaCrit.Sts2.Core.Models.Relics;
using SpireTimeMachine.Core.Models;
using SpireTimeMachine.Engine.Handlers;

namespace SpireTimeMachine.Tests;

internal static partial class Program
{
    private static void TestHistoricalCardRules(string patchesDir)
    {
        var registry = LoadRealRegistry(patchesDir);
        var ritual = registry.GetTimeline("CARD.FORGOTTEN_RITUAL")!;
        Assert(ritual.Snapshots.Count == 3 && ritual.FindByTargetVersion("0.107.1")!.Directions == ChangeDirection.PlayerBuff,
            "Forgotten Ritual must record the intervening unconditional energy buff");
        foreach (var (pin, expected) in new[] { ("0.99.1", "0.99.1"), ("0.103.2", "0.107.1"), ("0.107.1", "0.107.1"), ("0.111.1", "0.111.1") })
            Assert(registry.BuildPresetPinToVersion(pin)["CARD.FORGOTTEN_RITUAL"] == expected, $"Forgotten Ritual pinned to {pin}");
        Assert(!registry.BuildPresetPinToVersion("0.113.0").ContainsKey("CARD.FORGOTTEN_RITUAL"), "0.113.0 already uses the live Ritual");
        Assert(registry.BuildPresetRevertPatch("0.111.1")["CARD.FORGOTTEN_RITUAL"] == "0.107.1", "Reverting the buff must restore the exhaustion requirement");
        Assert(registry.GetTimeline("CARD.RIP_AND_TEAR")!.FindByTargetVersion("0.99.1")!.Entry.RollbackTo.Card!.Rarity == "Uncommon", "Archived Rip and Tear rarity");
        Assert(registry.GetTimeline("MONSTER.NIBBIT")!.FindByTargetVersion("0.99.1")!.Entry.RollbackTo.Monster!.IntProperties!["SliceBlock"].AscensionLevel == "DeadlyEnemies", "Nibbit historical ascension tier");
        var handlers = new IBalanceRollbackHandler[]
        {
            new ForgottenRitualExhaustHandler("0.99.1"), new ForgottenRitualExhaustHandler("0.107.1"), new ScrapeLocalCostHandler(),
            new EnergyOnlyDiscountHandler(typeof(Discovery), "OnPlay", "CARD.DISCOVERY"),
            new EnergyOnlyDiscountHandler(typeof(Crossbow), nameof(Crossbow.AfterSideTurnStart), "RELIC.CROSSBOW"),
            new EnergyOnlyDiscountHandler(typeof(LiquidMemories), "OnUse", "POTION.LIQUID_MEMORIES"), new RoundTeaPartyEligibilityHandler()
        };
        foreach (var handler in handlers)
        {
            Assert(handler.CheckCompatibility(out string? error), $"{handler.HandlerId}: {error}");
            Assert(registry.GetTimeline(handler.EntityId)!.FindByTargetVersion(handler.TargetVersion)!.Entry.RollbackTo.HandlerId == handler.HandlerId,
                $"Missing native rule {handler.HandlerId}");
        }
    }
}
