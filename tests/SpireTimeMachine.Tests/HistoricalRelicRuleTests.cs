using SpireTimeMachine.Core.Models;
using SpireTimeMachine.Engine.Handlers;

namespace SpireTimeMachine.Tests;

internal static partial class Program
{
    private static void TestHistoricalRelicRules(string patchesDir)
    {
        var registry = LoadRealRegistry(patchesDir);
        foreach (var rule in HistoricalRelicHandlers.Create())
        {
            var snap = registry.GetTimeline(rule.EntityId)?.FindByTargetVersion(rule.TargetVersion);
            Assert(snap?.Entry.RollbackTo.HandlerId == rule.HandlerId, "Missing manifest entry for " + rule.HandlerId);
            Assert(rule.CheckCompatibility(out var reason), reason ?? rule.HandlerId);
        }
        foreach (string version in new[] { "0.99.1", "0.103.2", "0.107.1" })
        {
            var pin = registry.BuildPresetPinToVersion(version);
            Assert(pin["RELIC.REGALITE"] == version, "Incorrect Regalite era at " + version);
            var snapshot = registry.GetTimeline("RELIC.REGALITE")!.FindByTargetVersion(version)!;
            Assert(snapshot.Entry.RollbackTo.Relic!.CanonicalVars!["Block"] == 2, "Incorrect historical Block at " + version);
        }
        foreach (string version in new[] { "0.103.2", "0.107.1" })
            Assert(registry.GetTimeline("RELIC.SEAL_OF_GOLD")!.FindByTargetVersion(version)!.Entry.RollbackTo.Relic!.CanonicalVars!["Gold"] == 5,
                "Seal of Gold must cost five in " + version);
        var card = registry.GetTimeline("CARD.MELODIC_SHOT")!.Snapshots[0];
        Assert(card.Directions == ChangeDirection.MixedLeansNerf, "Melodic Shot's upgrade has a damage benefit.");
        Assert(registry.GetTimeline("CARD.RIP_AND_TEAR")!.Snapshots[0].Entry.RollbackTo.Card!.Rarity == "Uncommon", "Rip and Tear rarity");
        var moves = registry.GetTimeline("MONSTER.TEST_SUBJECT")!.FindByTargetVersion("0.99.1")!.Entry.RollbackTo.LocOverrides!;
        foreach (var language in moves.Values)
            Assert(language["monsters/TEST_SUBJECT.moves.POUNCE.title"] == language["monsters/TEST_SUBJECT.moves.POUNCE_MOVE.title"],
                "Old Pounce alias and normalized move name must agree.");
    }
}
