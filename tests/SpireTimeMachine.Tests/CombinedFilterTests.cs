using SpireTimeMachine.Core;
using SpireTimeMachine.UI;
using Direction = SpireTimeMachine.UI.TimeMachineScreenController.DirectionFilter;

namespace SpireTimeMachine.Tests;

internal static partial class Program
{
    private static void TestCombinedFilter(string patchesDir)
    {
        var registry = LoadRealRegistry(patchesDir);
        var profiles = new ProfileManager(registry, () => null, _ => { });
        var ritual = registry.GetTimeline("CARD.FORGOTTEN_RITUAL")!;
        bool Matches(string? patch, Direction filter) => TimeMachineScreenController.MatchesFilters(ritual, patch, filter, profiles);
        Assert(Matches("0.103.2", Direction.PlayerNerf) && !Matches("0.103.2", Direction.PlayerBuff)
            && Matches("0.111.1", Direction.PlayerBuff) && !Matches("0.111.1", Direction.PlayerNerf),
            "Forgotten Ritual's two patches must independently satisfy their snapshot direction");
        Assert(Matches(null, Direction.PlayerBuff) && Matches(null, Direction.PlayerNerf)
            && Matches("0.103.2", Direction.All) && !Matches("0.114.0", Direction.All),
            "Version-only and direction-only filters must remain independent");
        Assert(!Matches("0.103.2", Direction.ActiveOnly) && !Matches(null, Direction.AddedContent),
            "Latest and existing cards do not match active/added filters");
        profiles.SetEntityVersion(ritual.EntityId, ritual.Snapshots[0].TargetVersion);
        Assert(Matches("0.103.2", Direction.ActiveOnly) && !Matches("0.114.0", Direction.ActiveOnly),
            "Active-only applies to the entity while the selected patch must exist");
        var added = registry.AllTimelines.First(t => t.HasDisabledVersion);
        Assert(TimeMachineScreenController.MatchesFilters(added, added.Snapshots[0].IntroducedInPatch, Direction.AddedContent, profiles)
            && !TimeMachineScreenController.MatchesFilters(added, "0.0.0", Direction.AddedContent, profiles),
            "Added-content applies to the entity while the selected patch must exist");
    }
}
