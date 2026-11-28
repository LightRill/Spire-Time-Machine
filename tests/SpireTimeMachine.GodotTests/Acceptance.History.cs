using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.Encounters;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Nodes.Screens.RunHistoryScreen;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Runs.History;
using MegaCrit.Sts2.Core.Unlocks;
using MegaCrit.sts2.Core.Nodes.TopBar;
using SpireTimeMachine.Core;
using SpireTimeMachine.Engine;
using SpireTimeMachine.Engine.Handlers;
using SpireTimeMachine.Engine.LegacyModels;

public partial class Acceptance
{
    private static void VerifyRecordedBossHistory()
    {
        const string entity = "MONSTER.AEONGLASS";
        var profiles = PatchOrchestrator.Instance.Profiles;
        string previousVersion = profiles.GetSelectedVersionOrLatest(entity);
        string previousLanguage = LocManager.Instance.Language;
        var screen = new NRunHistory();
        var label = new MegaRichTextLabel();
        screen.AddChild(label);
        try
        {
            AccessTools.Field(typeof(NRunHistory), "_deathQuoteLabel").SetValue(screen, label);
            var loadQuote = AccessTools.Method(typeof(NRunHistory), "LoadDeathQuote", [typeof(RunHistory), typeof(ModelId)]);
            ModelId character = ModelDb.GetId<Ironclad>();
            ModelId aeonglass = ModelDb.GetId<Aeonglass>();
            ModelId encounter = ModelDb.GetId<AeonglassBoss>();
            int cases = 0;
            foreach (string lang in new[] { "eng", "zhs" })
            {
                LocManager.Instance.SetLanguage(lang);
                foreach (string version in new[] { "latest", "0.103.2", "0.99.1" })
                {
                    Check(profiles.SetEntityVersion(entity, version) == ProfileMutationStatus.Applied, "Cannot switch the current boss era");
                    foreach (GameMode mode in new[] { GameMode.Standard, GameMode.Dread })
                    foreach (ModelId monster in new[] { aeonglass, ModelDb.GetId<StmLegacyDoor>(),
                        ModelDb.GetId<StmLegacyDoormakerV0991>(), ModelDb.GetId<StmLegacyDoormakerV1032>() })
                    {
                        var history = new RunHistory
                        {
                            GameMode = mode, KilledByEncounter = encounter, Seed = "STM-HISTORY",
                            MapPointHistory = [[new MapPointHistoryEntry { Rooms = [new MapPointRoomHistoryEntry
                                { ModelId = encounter, MonsterIds = [monster] }] }]]
                        };
                        bool legacy = mode == GameMode.Standard && monster != aeonglass;
                        string expectedName = lang == "eng" ? (legacy ? "The Doormaker" : "Aeonglass") : (legacy ? "门扉缔造者" : "永世沙漏");
                        string quote = NRunHistory.GetDeathQuote(history, character, GameOverType.CombatDeath);
                        loadQuote.Invoke(screen, [history, character]);
                        Check(quote == label.Text && quote.Contains(expectedName, StringComparison.Ordinal) && !quote.Contains('{'),
                            $"Incorrect recorded boss quote for {lang}/{version}/{mode}/{monster}: {quote} / {label.Text}");
                        cases++;
                    }
                }
            }
            GD.Print($"PASS native {cases} recorded boss histories, {cases * 2} formatted quotes across both UI entry points");
            VerifyTopBarAndHistoryBossIcons();
        }
        finally
        {
            screen.Free();
            profiles.SetEntityVersion(entity, previousVersion);
            LocManager.Instance.SetLanguage(previousLanguage);
        }
    }

    private static void VerifyTopBarAndHistoryBossIcons()
    {
        const string entity = "MONSTER.AEONGLASS";
        var profiles = PatchOrchestrator.Instance.Profiles;
        string previousVersion = profiles.GetSelectedVersionOrLatest(entity);

        const string vanillaIconPath = "res://images/ui/run_history/aeonglass_boss.png";
        const string vanillaOutlinePath = "res://images/ui/run_history/aeonglass_boss_outline.png";
        var vanillaIconTex = PreloadManager.Cache.GetCompressedTexture2D(vanillaIconPath);
        var vanillaOutlineTex = PreloadManager.Cache.GetCompressedTexture2D(vanillaOutlinePath);
        var doormakerIconTex = PreloadManager.Cache.GetCompressedTexture2D(LegacyDoormakerAssets.DoormakerRoomIconResPath);
        var doormakerOutlineTex = PreloadManager.Cache.GetCompressedTexture2D(LegacyDoormakerAssets.DoormakerRoomIconOutlineResPath);
        Check(vanillaIconTex != null && doormakerIconTex != null && vanillaIconTex != doormakerIconTex,
            "Live PCK must provide distinct Aeonglass and Doormaker CompressedTexture2D room icons");

        // 1. Preload asset paths include BOTH vanilla Aeonglass and Doormaker icons even when Doormaker is active.
        Check(profiles.SetEntityVersion(entity, "0.103.2") == ProfileMutationStatus.Applied, "Unable to enable Doormaker for AssetPaths check");
        var preloadPaths = new HashSet<string>(NMapPointHistoryEntry.AssetPaths, StringComparer.Ordinal);
        Check(preloadPaths.Contains(vanillaIconPath) && preloadPaths.Contains(vanillaOutlinePath) &&
              preloadPaths.Contains(LegacyDoormakerAssets.DoormakerRoomIconResPath) &&
              preloadPaths.Contains(LegacyDoormakerAssets.DoormakerRoomIconOutlineResPath),
            "NMapPointHistoryEntry.AssetPaths must preload both Aeonglass and Doormaker room icons");

        // 2. Real NTopBarBossIcon primary & double-boss second icon across eras and Dread mode.
        var topBarBoss = new NTopBarBossIcon();
        var iconRect = new TextureRect { Name = "Icon" };
        var outlineRect = new TextureRect { Name = "Outline" };
        iconRect.AddChild(outlineRect);
        topBarBoss.AddChild(iconRect);
        AccessTools.Field(typeof(NTopBarBossIcon), "_bossIcon").SetValue(topBarBoss, iconRect);
        AccessTools.Field(typeof(NTopBarBossIcon), "_bossIconOutline").SetValue(topBarBoss, outlineRect);

        var run = RunState.CreateForTest(players: [Player.CreateForNewRun<Ironclad>(UnlockState.all, 1)], seed: "STM-TOPBAR-BOSS");
        var rooms = AccessTools.Field(typeof(ActModel), "_rooms").GetValue(run.Act)!;
        var bossProp = AccessTools.Property(rooms.GetType(), "Boss");
        var secondBossProp = AccessTools.Property(rooms.GetType(), "SecondBoss");
        EncounterModel aeonglassEncounter = ModelDb.Encounter<AeonglassBoss>().ToMutable();
        EncounterModel queenEncounter = ModelDb.Encounter<QueenBoss>().ToMutable();

        try
        {
            // Primary Boss = AeonglassBoss, Second Boss = QueenBoss (matches double-boss Act 3 screenshot)
            bossProp.SetValue(rooms, aeonglassEncounter);
            secondBossProp.SetValue(rooms, queenEncounter);
            AccessTools.Field(typeof(NTopBarBossIcon), "_runState").SetValue(topBarBoss, run);

            foreach (string era in new[] { "latest", "0.107.1", "0.103.2", "0.99.1" })
            {
                Check(profiles.SetEntityVersion(entity, era) == ProfileMutationStatus.Applied, $"Cannot set boss era {era}");
                bool expectDoormaker = era is "0.103.2" or "0.99.1";
                DoormakerRollbackCoordinator.SetDreadOverrideForTests(() => false);
                topBarBoss.RefreshBossIcon();
                Check(iconRect.Texture == (expectDoormaker ? doormakerIconTex : vanillaIconTex),
                    $"NTopBarBossIcon primary texture mismatch for era {era}");
                Check(outlineRect.Texture == (expectDoormaker ? doormakerOutlineTex : vanillaOutlineTex),
                    $"NTopBarBossIcon primary outline mismatch for era {era}");

                if (expectDoormaker)
                {
                    DoormakerRollbackCoordinator.SetDreadOverrideForTests(() => true);
                    topBarBoss.RefreshBossIcon();
                    Check(iconRect.Texture == vanillaIconTex && outlineRect.Texture == vanillaOutlineTex,
                        $"NTopBarBossIcon must keep Aeonglass in Dread mode for era {era}");
                    DoormakerRollbackCoordinator.SetDreadOverrideForTests(() => false);
                }
            }

            // Secondary Boss = AeonglassBoss, Primary Boss = QueenBoss
            bossProp.SetValue(rooms, queenEncounter);
            secondBossProp.SetValue(rooms, aeonglassEncounter);
            Check(profiles.SetEntityVersion(entity, "0.99.1") == ProfileMutationStatus.Applied, "Cannot set boss era 0.99.1");
            topBarBoss.RefreshBossIcon();
            var secondIconRect = (TextureRect?)AccessTools.Field(typeof(NTopBarBossIcon), "_secondBossIcon").GetValue(topBarBoss);
            var secondOutlineRect = (TextureRect?)AccessTools.Field(typeof(NTopBarBossIcon), "_secondBossIconOutline").GetValue(topBarBoss);
            Check(secondIconRect != null && secondOutlineRect != null &&
                  secondIconRect.Texture == doormakerIconTex && secondOutlineRect.Texture == doormakerOutlineTex,
                "NTopBarBossIcon second boss slot must show Doormaker icon and outline when AeonglassBoss is second boss");

            // 3. Recorded Run History NMapPointHistoryEntry isolates historical boss icon from current menu setting.
            ModelId encounterId = ModelDb.GetId<AeonglassBoss>();
            ModelId aeonglassId = ModelDb.GetId<Aeonglass>();
            ModelId legacyDoorId = ModelDb.GetId<StmLegacyDoor>();
            foreach (string menuEra in new[] { "latest", "0.99.1" })
            {
                Check(profiles.SetEntityVersion(entity, menuEra) == ProfileMutationStatus.Applied, $"Cannot set menu era {menuEra}");
                foreach ((GameMode mode, ModelId monster, bool expectLegacy) in new[]
                {
                    (GameMode.Standard, legacyDoorId, true),
                    (GameMode.Standard, aeonglassId, false),
                    (GameMode.Dread, legacyDoorId, false)
                })
                {
                    var entryNode = new NMapPointHistoryEntry();
                    var entryIcon = new TextureRect { Name = "Icon", UniqueNameInOwner = true };
                    var entryOutline = new TextureRect { Name = "Outline", UniqueNameInOwner = true };
                    var entryQuest = new TextureRect { Name = "QuestIcon", UniqueNameInOwner = true };
                    entryNode.AddChild(entryIcon);
                    entryNode.AddChild(entryOutline);
                    entryNode.AddChild(entryQuest);
                    entryIcon.Owner = entryNode;
                    entryOutline.Owner = entryNode;
                    entryQuest.Owner = entryNode;
                    var pointEntry = new MapPointHistoryEntry
                    {
                        MapPointType = MapPointType.Boss,
                        Rooms = [new MapPointRoomHistoryEntry { RoomType = RoomType.Boss, ModelId = encounterId, MonsterIds = [monster] }]
                    };
                    var history = new RunHistory { GameMode = mode, Seed = "STM-ICON-HIST", MapPointHistory = [[pointEntry]] };
                    AccessTools.Field(typeof(NMapPointHistoryEntry), "_runHistory").SetValue(entryNode, history);
                    AccessTools.Field(typeof(NMapPointHistoryEntry), "_entry").SetValue(entryNode, pointEntry);
                    try
                    {
                        entryNode._Ready();
                        Check(entryIcon.Texture == (expectLegacy ? doormakerIconTex : vanillaIconTex) &&
                              entryOutline.Texture == (expectLegacy ? doormakerOutlineTex : vanillaOutlineTex),
                            $"NMapPointHistoryEntry icon mismatch for menu={menuEra}/mode={mode}/monster={monster}");
                    }
                    finally { entryNode.Free(); }
                }
            }

            GD.Print("PASS native NTopBarBossIcon (primary + second boss + Dread) and NMapPointHistoryEntry recorded boss icons");
        }
        finally
        {
            DoormakerRollbackCoordinator.SetDreadOverrideForTests(null);
            topBarBoss.Free();
            profiles.SetEntityVersion(entity, previousVersion);
        }
    }
}
