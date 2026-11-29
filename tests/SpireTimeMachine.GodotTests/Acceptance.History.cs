using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Entities.Ascension;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.Encounters;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Nodes.HoverTips;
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
    private void VerifyRecordedBossHistory()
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
            VerifyMapPointHistoryHoverTipIsolation();
            VerifyTopBarAndHistoryBossIcons();
            VerifyRealDreadMonsterDeltas();
        }
        finally
        {
            screen.Free();
            profiles.SetEntityVersion(entity, previousVersion);
            LocManager.Instance.SetLanguage(previousLanguage);
        }
    }

    private void VerifyMapPointHistoryHoverTipIsolation()
    {
        const string entity = "MONSTER.AEONGLASS";
        var profiles = PatchOrchestrator.Instance.Profiles;
        string previousVersion = profiles.GetSelectedVersionOrLatest(entity);
        string previousLanguage = LocManager.Instance.Language;
        ModelId encounter = ModelDb.GetId<AeonglassBoss>();
        ModelId aeonglass = ModelDb.GetId<Aeonglass>();
        ModelId legacyDoor = ModelDb.GetId<StmLegacyDoor>();
        ModelId legacyV1032 = ModelDb.GetId<StmLegacyDoormakerV1032>();
        int checkedTips = 0;

        try
        {
            foreach (string lang in new[] { "eng", "zhs", "jpn" })
            {
                LocManager.Instance.SetLanguage(lang);
                foreach (string menuEra in new[] { "latest", "0.103.2", "0.99.1" })
                {
                    Check(profiles.SetEntityVersion(entity, menuEra) == ProfileMutationStatus.Applied, $"Cannot switch menu era {menuEra}");
                    foreach (GameMode mode in new[] { GameMode.Standard, GameMode.Blitz, GameMode.Dread })
                    foreach (ModelId recordedMonster in new[] { aeonglass, legacyDoor, legacyV1032 })
                    {
                        var pointEntry = new MapPointHistoryEntry
                        {
                            MapPointType = MapPointType.Boss,
                            Rooms = [new MapPointRoomHistoryEntry
                            {
                                RoomType = RoomType.Boss,
                                ModelId = encounter,
                                MonsterIds = [recordedMonster],
                                TurnsTaken = 4
                            }],
                            PlayerStats = [new PlayerMapPointHistoryEntry
                            {
                                PlayerId = 1,
                                CurrentHp = 50,
                                MaxHp = 80,
                                CurrentGold = 123
                            }]
                        };

                        NMapPointHistoryHoverTip tip = NMapPointHistoryHoverTip.Create(50, 1, pointEntry, mode);
                        AddChild(tip);
                        try
                        {
                            var roomStats = (RichTextLabel)AccessTools.Field(typeof(NMapPointHistoryHoverTip), "_roomStats").GetValue(tip)!;
                            bool expectLegacy = mode != GameMode.Dread && recordedMonster != aeonglass;
                            string expectedName;
                            if (expectLegacy)
                            {
                                expectedName = lang == "zhs" ? "门扉缔造者" : "The Doormaker";
                            }
                            else
                            {
                                using (PreviewOverrideScope.EnterVanillaBypass())
                                    expectedName = ModelDb.Encounter<AeonglassBoss>().Title.GetFormattedText();
                            }
                            Check(roomStats.Text.Contains(expectedName, StringComparison.Ordinal),
                                $"NMapPointHistoryHoverTip boss title mismatch for {lang}/menu={menuEra}/mode={mode}/monster={recordedMonster}: expected '{expectedName}' in '{roomStats.Text}'");
                            checkedTips++;
                        }
                        finally
                        {
                            RemoveChild(tip);
                            tip.Free();
                        }
                    }
                }
            }
            // Exception-recovery check: if NMapPointHistoryHoverTip._Ready throws (e.g., missing playerId),
            // the Harmony finalizer must still restore _historyMode so subsequent encounter titles do not leak.
            LocManager.Instance.SetLanguage("eng");
            Check(profiles.SetEntityVersion(entity, "latest") == ProfileMutationStatus.Applied, "Reset Aeonglass to latest for finalizer check");
            var throwingEntry = new MapPointHistoryEntry
            {
                MapPointType = MapPointType.Boss,
                Rooms = [new MapPointRoomHistoryEntry { RoomType = RoomType.Boss, ModelId = encounter, MonsterIds = [legacyV1032], TurnsTaken = 2 }],
                PlayerStats = [new PlayerMapPointHistoryEntry { PlayerId = 1, CurrentHp = 50, MaxHp = 80, CurrentGold = 10 }]
            };
            NMapPointHistoryHoverTip throwingTip = NMapPointHistoryHoverTip.Create(50, 999, throwingEntry, GameMode.Standard);
            bool threw = false;
            try
            {
                throwingTip._Ready();
            }
            catch (InvalidOperationException)
            {
                threw = true;
            }
            finally
            {
                throwingTip.Free();
            }
            Check(threw, "Expected NMapPointHistoryHoverTip._Ready to throw for missing playerId");
            Check(AccessTools.Field(typeof(DoormakerRollbackCoordinator), "_historyMode")!.GetValue(null) == null,
                "DoormakerRollbackCoordinator._historyMode leaked after NMapPointHistoryHoverTip._Ready threw");
            string postThrowTitle = ModelDb.Encounter<AeonglassBoss>().Title.GetFormattedText();
            Check(postThrowTitle == "Aeonglass", $"AeonglassBoss.Title leaked after hover-tip exception: '{postThrowTitle}'");

            GD.Print($"PASS native {checkedTips} NMapPointHistoryHoverTip boss hover tips isolated across Standard/Blitz/Dread and eng/zhs/jpn (+ finalizer recovery)");
        }
        finally
        {
            profiles.SetEntityVersion(entity, previousVersion);
            LocManager.Instance.SetLanguage(previousLanguage);
        }
    }

    private static void VerifyRealDreadMonsterDeltas()
    {
        var profiles = PatchOrchestrator.Instance.Profiles;
        string prevVantom = profiles.GetSelectedVersionOrLatest("MONSTER.VANTOM");
        string prevTorch = profiles.GetSelectedVersionOrLatest("MONSTER.TORCH_HEAD_AMALGAM");
        var stateProp = AccessTools.Property(typeof(RunManager), "State")!;
        var ascProp = AccessTools.Property(typeof(RunManager), nameof(RunManager.AscensionManager))!;
        object? prevState = stateProp.GetValue(RunManager.Instance);
        object? prevAsc = ascProp.GetValue(RunManager.Instance);

        var vantom = ModelDb.Monster<Vantom>();
        var torch = ModelDb.Monster<TorchHeadAmalgam>();
        var vantomSlippery = AccessTools.PropertyGetter(typeof(Vantom), "SlipperyAmt")!;
        var torchStrongTackle = AccessTools.PropertyGetter(typeof(TorchHeadAmalgam), "StrongTackleDamage")!;

        void BindRun(GameMode mode, int ascLevel)
        {
            var run = RunState.CreateForTest(gameMode: mode, ascensionLevel: ascLevel, seed: $"STM-{mode}-{ascLevel}");
            stateProp.SetValue(RunManager.Instance, run);
            ascProp.SetValue(RunManager.Instance, new AscensionManager(run.GameMode, run.AscensionLevel));
        }

        try
        {
            // 1. Real Dread vanilla baselines (NO EnterDreadSimulation)
            Check(profiles.SetEntityVersion("MONSTER.VANTOM", "latest") == ProfileMutationStatus.Applied, "Set Vantom latest");
            Check(profiles.SetEntityVersion("MONSTER.TORCH_HEAD_AMALGAM", "latest") == ProfileMutationStatus.Applied, "Set TorchHeadAmalgam latest");

            BindRun(GameMode.Dread, ascLevel: 0);
            Check(AscensionHelper.IsDread(), "Expected real RunManager GameMode.Dread to make AscensionHelper.IsDread() true");
            Check((int)vantomSlippery.Invoke(vantom, null)! == 10, "Real Dread A0 vanilla Vantom.SlipperyAmt must be 10 (8+2)");
            Check((int)torchStrongTackle.Invoke(torch, null)! == 31, "Real Dread A0 vanilla TorchHeadAmalgam.StrongTackleDamage must be 31 (26+5)");

            BindRun(GameMode.Dread, ascLevel: 10);
            Check((int)vantomSlippery.Invoke(vantom, null)! == 11, "Real Dread A10 vanilla Vantom.SlipperyAmt must be 11 (9+2)");
            Check((int)torchStrongTackle.Invoke(torch, null)! == 37, "Real Dread A10 vanilla TorchHeadAmalgam.StrongTackleDamage must be 37 (32+5)");

            // Clear RunState briefly so ProfileManager is unlocked to apply historical versions
            stateProp.SetValue(RunManager.Instance, null);
            Check(profiles.SetEntityVersion("MONSTER.VANTOM", "0.103.2") == ProfileMutationStatus.Applied, "Enable Vantom@0.103.2");
            Check(profiles.SetEntityVersion("MONSTER.TORCH_HEAD_AMALGAM", "0.107.1") == ProfileMutationStatus.Applied, "Enable TorchHeadAmalgam@0.107.1");

            // 2. Real Standard run (NO Dread delta)
            BindRun(GameMode.Standard, ascLevel: 0);
            Check(!AscensionHelper.IsDread(), "Expected Standard run to report IsDread() == false");
            Check((int)vantomSlippery.Invoke(vantom, null)! == 9, "Real Standard A0 Vantom@0.103.2 SlipperyAmt must be 9");
            Check((int)torchStrongTackle.Invoke(torch, null)! == 18, "Real Standard A0 TorchHeadAmalgam@0.107.1 StrongTackleDamage must be 18");

            // 3. Real Dread run (A0 & A10) — historical overrides MUST stack v0.114.0 Dread deltas (+2 / +5) without simulation hooks
            BindRun(GameMode.Dread, ascLevel: 0);
            Check(AscensionHelper.IsDread(), "Expected real Dread A0 run to report IsDread() == true");
            Check((int)vantomSlippery.Invoke(vantom, null)! == 11, "Real Dread A0 Vantom@0.103.2 SlipperyAmt must stack +2 to 11");
            Check((int)torchStrongTackle.Invoke(torch, null)! == 23, "Real Dread A0 TorchHeadAmalgam@0.107.1 StrongTackleDamage must stack +5 to 23");

            BindRun(GameMode.Dread, ascLevel: 10);
            Check((int)vantomSlippery.Invoke(vantom, null)! == 11, "Real Dread A10 Vantom@0.103.2 SlipperyAmt must stack +2 to 11");
            Check((int)torchStrongTackle.Invoke(torch, null)! == 24, "Real Dread A10 TorchHeadAmalgam@0.107.1 StrongTackleDamage must stack +5 to 24");

            // 4. UI MonsterStage Ascension preview inside an active real Dread run must NOT leak Dread deltas
            using (PreviewOverrideScope.EnterAscensionSimulation(false))
            {
                Check((int)vantomSlippery.Invoke(vantom, null)! == 9 &&
                      (int)torchStrongTackle.Invoke(torch, null)! == 18,
                    "UI A0 preview during an active Dread run must suppress Dread deltas");
            }
            using (PreviewOverrideScope.EnterAscensionSimulation(true))
            {
                Check((int)vantomSlippery.Invoke(vantom, null)! == 9 &&
                      (int)torchStrongTackle.Invoke(torch, null)! == 19,
                    "UI A8/A9 preview during an active Dread run must suppress Dread deltas");
            }

            GD.Print("PASS native real RunManager GameMode.Dread monster deltas (Vantom 9->11, TorchHeadAmalgam 18/19->23/24) + UI preview isolation");
        }
        finally
        {
            stateProp.SetValue(RunManager.Instance, prevState);
            ascProp.SetValue(RunManager.Instance, prevAsc);
            profiles.SetEntityVersion("MONSTER.VANTOM", prevVantom);
            profiles.SetEntityVersion("MONSTER.TORCH_HEAD_AMALGAM", prevTorch);
        }
    }

    private static void VerifyTopBarAndHistoryBossIcons()
    {
        const string entity = "MONSTER.AEONGLASS";
        var profiles = PatchOrchestrator.Instance.Profiles;
        string previousVersion = profiles.GetSelectedVersionOrLatest(entity);

        const string vanillaIconPath = "res://images/ui/run_history/aeonglass_boss.png";
        const string vanillaOutlinePath = "res://images/ui/run_history/aeonglass_boss_outline.png";

        // 0. Verify rewriting room icon paths preloads Doormaker icons into PreloadManager.Cache without missed-cache warnings.
        Check(profiles.SetEntityVersion(entity, "0.103.2") == ProfileMutationStatus.Applied, "Unable to enable Doormaker for room icon preload check");
        DoormakerRollbackCoordinator.SetDreadOverrideForTests(() => false);
        int missedBefore = PreloadManager.Cache.MissedCacheAssetCount;
        string? rewrittenIconPath = ImageHelper.GetRoomIconPath(MapPointType.Boss, RoomType.Boss, ModelDb.GetId<AeonglassBoss>());
        string? rewrittenOutlinePath = ImageHelper.GetRoomIconOutlinePath(MapPointType.Boss, RoomType.Boss, ModelDb.GetId<AeonglassBoss>());
        Check(rewrittenIconPath == LegacyDoormakerAssets.DoormakerRoomIconResPath &&
              rewrittenOutlinePath == LegacyDoormakerAssets.DoormakerRoomIconOutlineResPath &&
              PreloadManager.Cache.ContainsKey(LegacyDoormakerAssets.DoormakerRoomIconResPath) &&
              PreloadManager.Cache.ContainsKey(LegacyDoormakerAssets.DoormakerRoomIconOutlineResPath),
            "Doormaker room icon rewrite must preload both icon and outline into PreloadManager.Cache");
        var doormakerIconTex = PreloadManager.Cache.GetCompressedTexture2D(LegacyDoormakerAssets.DoormakerRoomIconResPath);
        var doormakerOutlineTex = PreloadManager.Cache.GetCompressedTexture2D(LegacyDoormakerAssets.DoormakerRoomIconOutlineResPath);
        Check(PreloadManager.Cache.MissedCacheAssetCount == missedBefore,
            $"Loading Doormaker room icons must not increment MissedCacheAssetCount ({missedBefore} -> {PreloadManager.Cache.MissedCacheAssetCount})");
        DoormakerRollbackCoordinator.SetDreadOverrideForTests(null);

        var vanillaIconTex = PreloadManager.Cache.GetCompressedTexture2D(vanillaIconPath);
        var vanillaOutlineTex = PreloadManager.Cache.GetCompressedTexture2D(vanillaOutlinePath);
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
