using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Encounters;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Nodes.Screens.RunHistoryScreen;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Runs.History;
using SpireTimeMachine.Core;
using SpireTimeMachine.Engine;
using SpireTimeMachine.Engine.Handlers;
using SpireTimeMachine.Engine.LegacyModels;
using Mode = SpireTimeMachine.Engine.Handlers.DoormakerRollbackCoordinator.DoormakerMode;

namespace SpireTimeMachine.Tests;

internal static partial class Program
{
    private static void AssertSharedDoormakerPrefixes(MethodInfo target, int expected, string step)
    {
        const string sharedOwner = "SpireTimeMachine.DoormakerCoordinator";
        var owned = Harmony.GetPatchInfo(target)?.Prefixes.Where(p => p.owner == sharedOwner).ToArray() ?? [];
        Assert(owned.Length == expected && owned.All(p => p.PatchMethod ==
            AccessTools.Method(typeof(DoormakerRollbackCoordinator), "BeforeAeonglassGenerateMonsters")),
            $"{step}: expected {expected} coordinator prefixes on AeonglassBoss.GenerateMonsters, found {owned.Length}");
    }

    private static void TestDoormakerHistoryAndInstall(string patchesDir)
    {
        var family = new Harmony("yu.SpireTimeMachine.Tests.DoormakerOwnership");
        var first = new Harmony(family.Id + "/stm/0991");
        var sibling = new Harmony(family.Id + "/stm/1032");
        var independent = new Harmony("yu.SpireTimeMachine.Tests.IndependentDoormaker");
        var guard = new CompatibilityGuard();
        MethodInfo generate = AccessTools.Method(typeof(AeonglassBoss), "GenerateMonsters");
        int OriginalPrefixes() => Harmony.GetPatchInfo(generate)?.Prefixes.Count ?? 0;
        int initial = OriginalPrefixes();
        string? Text(string key) => LocOverlayPatcher.ResolveCustomOrDynamic("encounters", "AEONGLASS_BOSS." + key, "eng");
        static RunHistory History(GameMode mode, params ModelId[] monsters) => new()
        {
            GameMode = mode, KilledByEncounter = ModelDb.GetId<AeonglassBoss>(),
            MapPointHistory = [[new MapPointHistoryEntry { Rooms = [new MapPointRoomHistoryEntry
                { ModelId = ModelDb.GetId<AeonglassBoss>(), MonsterIds = [.. monsters] }] }]]
        };
        try
        {
            AssertSharedDoormakerPrefixes(generate, 0, "Independent test entry");
            DoormakerRollbackCoordinator.SetDreadOverrideForTests(() => false);
            Assert(!guard.TryInstall(first, "MONSTER.AEONGLASS", "0.99.1", "fault", owner =>
                DoormakerRollbackCoordinator.InstallForOwner(owner, Mode.V0991DoorAndDoormaker, () => true, shared =>
                {
                    shared.Patch(generate, prefix: new HarmonyMethod(typeof(Program), nameof(DoormakerInstallationProbe)));
                    throw new InvalidOperationException("induced coordinator installation failure");
                })), "Coordinator must propagate failure to the guard");
            Assert(OriginalPrefixes() == initial && Text("title") == null, "Failed install must remove early hooks and withhold the localization provider");
            AssertSharedDoormakerPrefixes(generate, 0, "Failed installation");

            bool enabled = true;
            DoormakerRollbackCoordinator.EnsureInstalled(first);
            AssertSharedDoormakerPrefixes(generate, 1, "First EnsureInstalled");
            DoormakerRollbackCoordinator.EnsureInstalled(first);
            new AeonglassDoormakerV0991Handler().Install(first, () => enabled);
            new AeonglassDoormakerV1032Handler().Install(sibling, () => enabled);
            new AeonglassDoormakerV1032Handler().Install(independent, () => enabled);
            AssertSharedDoormakerPrefixes(generate, 1, "Multiple eras and independent owners");
            Assert(OriginalPrefixes() == initial + 1 && DoormakerRollbackCoordinator.GetActiveMode() == Mode.V0991DoorAndDoormaker,
                "Multiple callers share only one copy of the hooks");
            foreach (string target in new[] {nameof(NRunHistory.GetDeathQuote), "LoadDeathQuote"})
            {
                var patches = Harmony.GetPatchInfo(AccessTools.Method(typeof(NRunHistory), target));
                Assert(patches?.Prefixes.Any(p => p.PatchMethod.Name == "BeforeHistoryText") == true
                    && patches.Finalizers.Any(p => p.PatchMethod.Name == "AfterHistoryText"), $"Missing history scope on {target}");
            }
            var vanilla = History(GameMode.Standard, ModelDb.GetId<Aeonglass>());
            var dread = History(GameMode.Dread, ModelDb.GetId<StmLegacyDoor>());
            ModelId aeonglassBossId = ModelDb.GetId<AeonglassBoss>();
            ModelId queenBossId = ModelDb.GetId<QueenBoss>();
            const string vanillaIcon = "res://images/ui/run_history/aeonglass_boss.png";
            const string vanillaOutline = "res://images/ui/run_history/aeonglass_boss_outline.png";
            Assert(ImageHelper.GetRoomIconPath(MapPointType.Boss, RoomType.Boss, aeonglassBossId) == LegacyDoormakerAssets.DoormakerRoomIconResPath &&
                   ImageHelper.GetRoomIconOutlinePath(MapPointType.Boss, RoomType.Boss, aeonglassBossId) == LegacyDoormakerAssets.DoormakerRoomIconOutlineResPath,
                "Active Doormaker must rewrite top-bar boss icon and outline paths");
            Assert(ImageHelper.GetRoomIconPath(MapPointType.Boss, RoomType.Boss, queenBossId) == "res://images/ui/run_history/queen_boss.png",
                "Other bosses must keep their own top-bar icon path");
            DoormakerRollbackCoordinator.SetDreadOverrideForTests(() => true);
            Assert(ImageHelper.GetRoomIconPath(MapPointType.Boss, RoomType.Boss, aeonglassBossId) == vanillaIcon &&
                   ImageHelper.GetRoomIconOutlinePath(MapPointType.Boss, RoomType.Boss, aeonglassBossId) == vanillaOutline,
                "Dread mode must preserve vanilla Aeonglass top-bar icon paths");
            DoormakerRollbackCoordinator.SetDreadOverrideForTests(() => false);
            foreach (var legacy in new[] {ModelDb.GetId<StmLegacyDoor>(), ModelDb.GetId<StmLegacyDoormakerV0991>(), ModelDb.GetId<StmLegacyDoormakerV1032>()})
            {
                enabled = false;
                Assert(ImageHelper.GetRoomIconPath(MapPointType.Boss, RoomType.Boss, aeonglassBossId) == vanillaIcon,
                    "Disabled Doormaker must restore vanilla Aeonglass top-bar icon path");
                DoormakerRollbackCoordinator.BeforeHistoryText(History(GameMode.Standard, legacy), out var outer);
                try
                {
                    Assert(Text("title") == "The Doormaker" && Text("loss")?.Contains("{encounter}") == true, "Recorded legacy room must override today's vanilla rule");
                    Assert(ImageHelper.GetRoomIconPath(MapPointType.Boss, RoomType.Boss, aeonglassBossId) == LegacyDoormakerAssets.DoormakerRoomIconResPath &&
                           ImageHelper.GetRoomIconOutlinePath(MapPointType.Boss, RoomType.Boss, aeonglassBossId) == LegacyDoormakerAssets.DoormakerRoomIconOutlineResPath,
                        "Recorded legacy history scope must return Doormaker room icon paths");
                    enabled = true;
                    foreach (var history in new[] {vanilla, dread, History(GameMode.Standard)})
                    {
                        DoormakerRollbackCoordinator.BeforeHistoryText(history, out var inner);
                        try
                        {
                            Assert(Text("title") == null && Text("loss") == null, "Modern, dread and old records without evidence keep the vanilla text");
                            Assert(ImageHelper.GetRoomIconPath(MapPointType.Boss, RoomType.Boss, aeonglassBossId) == vanillaIcon &&
                                   ImageHelper.GetRoomIconOutlinePath(MapPointType.Boss, RoomType.Boss, aeonglassBossId) == vanillaOutline,
                                "Modern, dread and old records without evidence keep vanilla Aeonglass icon paths");
                        }
                        finally { DoormakerRollbackCoordinator.AfterHistoryText(inner); }
                        Assert(Text("title") == "The Doormaker", "Nested history scope must restore the outer record");
                    }
                }
                finally { DoormakerRollbackCoordinator.AfterHistoryText(outer); }
                enabled = false;
                Assert(Text("title") == null && ImageHelper.GetRoomIconPath(MapPointType.Boss, RoomType.Boss, aeonglassBossId) == vanillaIcon,
                    "History context must not leak back to the live encounter");
            }
            enabled = true;
            CompatibilityGuard.UninstallOwnerTree(first);
            Assert(DoormakerRollbackCoordinator.GetActiveMode() == Mode.V1032ThreePhase && OriginalPrefixes() == initial + 1,
                "Removing a sibling releases only its own provider");
            CompatibilityGuard.UninstallOwnerTree(family);
            Assert(Text("title") == "The Doormaker" && OriginalPrefixes() == initial + 1,
                "An independent owner keeps the coordinator alive");
            CompatibilityGuard.UninstallOwnerTree(independent);
            Assert(Text("title") == null && OriginalPrefixes() == initial &&
                   ImageHelper.GetRoomIconPath(MapPointType.Boss, RoomType.Boss, aeonglassBossId) == vanillaIcon,
                "Final owner removal must withdraw hooks and provider");
        }
        finally
        {
            CompatibilityGuard.UninstallOwnerTree(family);
            CompatibilityGuard.UninstallOwnerTree(independent);
            DoormakerRollbackCoordinator.SetDreadOverrideForTests(null);
            AssertSharedDoormakerPrefixes(generate, 0, "Ownership test teardown");
        }
    }

    private static void DoormakerInstallationProbe() { }
}
