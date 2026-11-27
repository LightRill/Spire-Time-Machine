using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Ascension;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Enchantments;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;
using MegaCrit.Sts2.Core.MonsterMoves.MonsterMoveStateMachine;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.ValueProps;
using SpireTimeMachine.Core;
using SpireTimeMachine.Core.Models;
using SpireTimeMachine.Engine;
using SpireTimeMachine.Engine.Handlers;
using SpireTimeMachine.Engine.Legacy;

namespace SpireTimeMachine.Tests;

internal static class Program
{
    private static int _passed;
    private static int _failed;

    private static int Main(string[] args)
    {
        string repoRoot = args.Length > 0 ? args[0] : FindRepoRoot();
        string patchesDir = Path.Combine(repoRoot, "src", "SpireTimeMachine", "SpireTimeMachine", "data", "patches");

        RunTest("VersionComparer_OrdersSemverCorrectly", TestVersionComparer);
        RunTest("RollbackRegistry_MultiVersionTimeline_Axebot", () => TestMultiVersionTimeline(patchesDir));
        RunTest("RollbackRegistry_SmartPresets_DirectionsAndPinVersion", () => TestSmartPresets(patchesDir));
        RunTest("RollbackRegistry_Rule2_MultiPatchBuffNerfEdgeCases", TestRule2MultiPatchEdgeCases);
        RunTest("ProfileShareCode_RoundTripAndTamperRejection", TestShareCode);
        RunTest("ProfileManager_PersistenceCorruptFallbackAndRunLock", () => TestProfileManager(patchesDir));
        RunTest("CompatibilityGuard_IsolatesFaults", TestCompatibilityGuard);
        RunTest("PreviewOverrideScope_IsolatesVanillaAndSnapshotBindings", () => TestPreviewOverrideScope(patchesDir));
        RunTest("LiveHarmony_RendCalculatedDamageAndMonsterAscensionPreview", () => TestLiveHarmonyFixes(patchesDir));
        RunTest("M3_LocOverlayPatcher_GlobalAndPreviewIsolation", () => TestLocOverlayPatcher(patchesDir));
        RunTest("M3_BuiltInHandlers_CompatibilityAndLiveBehavior", () => TestM3BuiltInHandlers(patchesDir));
        RunTest("PatchData_FullReflectionValidationAgainstRealSts2Dll", () => TestPatchDataAgainstSts2Dll(patchesDir));
        RunTest("P2_CustomPresetsAndCoopShareCodeDiff", () => TestCustomPresetsAndCoopDiff(patchesDir));
        RunTest("P2_LocalizationParityAndTerminologyLint", () => TestLocalizationParityAndTerminology(repoRoot, patchesDir));
        RunTest("P3_VersionRangeMatcherAndFutureGameResilience", TestVersionRangeMatcherAndResilience);
        RunTest("P3_LegacyModuleHostClassicRemovedCardsAndPortraitTitleIsolation", () => TestP3LegacyModulesAndRemovedCards(repoRoot, patchesDir));

        Console.WriteLine();
        Console.WriteLine($"TEST SUMMARY: {_passed} passed, {_failed} failed.");
        return _failed == 0 ? 0 : 1;
    }

    private static void RunTest(string name, Action test)
    {
        try
        {
            test();
            _passed++;
            Console.WriteLine($"[PASS] {name}");
        }
        catch (Exception ex)
        {
            _failed++;
            Console.Error.WriteLine($"[FAIL] {name}: {ex.Message}");
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new Exception(message);
        }
    }

    private static string FindRepoRoot()
    {
        DirectoryInfo? dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "SpireTimeMachine.sln")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        return Directory.GetCurrentDirectory();
    }

    private static RollbackRegistry LoadRealRegistry(string patchesDir)
    {
        Assert(Directory.Exists(patchesDir), $"Patches directory not found: {patchesDir}");
        string[] files = Directory.GetFiles(patchesDir, "*.json");
        Assert(files.Length >= 3, $"Expected at least 3 patch files, found {files.Length}");

        var registry = new RollbackRegistry();
        registry.LoadFromJsonStrings(files.Select(File.ReadAllText));
        return registry;
    }

    private static void TestVersionComparer()
    {
        Assert(VersionComparer.Instance.Compare("0.107.1", "0.111.1") < 0, "0.107.1 < 0.111.1");
        Assert(VersionComparer.Instance.Compare("v0.111.1", "0.113.0") < 0, "v0.111.1 < 0.113.0");
        Assert(VersionComparer.Instance.Compare("0.114.0", "0.113.0") > 0, "0.114.0 > 0.113.0");
        Assert(VersionComparer.Instance.Compare("v0.114.0", "0.114.0") == 0, "v0.114.0 == 0.114.0");
    }

    private static void TestMultiVersionTimeline(string patchesDir)
    {
        RollbackRegistry reg = LoadRealRegistry(patchesDir);
        EntityTimeline? axebot = reg.GetTimeline("MONSTER.AXEBOT");
        Assert(axebot != null, "MONSTER.AXEBOT timeline must exist");
        Assert(axebot!.Snapshots.Count == 2, $"MONSTER.AXEBOT expected 2 snapshots (0.111.1 & 0.107.1), got {axebot.Snapshots.Count}");
        Assert(axebot.Snapshots[0].TargetVersion == "0.111.1", $"Newest target should be 0.111.1, got {axebot.Snapshots[0].TargetVersion}");
        Assert(axebot.Snapshots[1].TargetVersion == "0.107.1", $"Oldest target should be 0.107.1, got {axebot.Snapshots[1].TargetVersion}");

        VersionSnapshot? snap111 = axebot.FindByTargetVersion("0.111.1");
        Assert(snap111?.Entry.RollbackTo.Monster?.MinInitialHp?.AddInstanceProperty == "RespawnMaxHpBonus",
            "0.111.1 Axebot snapshot should preserve RespawnMaxHpBonus");

        VersionSnapshot? snap107 = axebot.FindByTargetVersion("0.107.1");
        Assert(snap107?.Entry.RollbackTo.Monster?.IntProperties?["RespawnMaxHpBonus"].Base == 0,
            "0.107.1 Axebot snapshot should zero RespawnMaxHpBonus");
    }

    private static void TestSmartPresets(string patchesDir)
    {
        RollbackRegistry reg = LoadRealRegistry(patchesDir);

        Dictionary<string, string> allNerfs = reg.BuildPresetByDirections(ChangeDirection.PlayerNerf);
        Assert(allNerfs.ContainsKey("CARD.LULLABY"), "PlayerNerf preset must include CARD.LULLABY");
        Assert(allNerfs.ContainsKey("CARD.MOTIF"), "PlayerNerf preset must include CARD.MOTIF (Uncommon -> Rare)");
        Assert(allNerfs.ContainsKey("CARD.MELODIC_SHOT"), "PlayerNerf preset must include CARD.MELODIC_SHOT");
        Assert(allNerfs.ContainsKey("RELIC.SIGNET_RING"), "PlayerNerf preset must include RELIC.SIGNET_RING");
        Assert(allNerfs.ContainsKey("RELIC.BRILLIANT_SCARF"), "PlayerNerf preset must include RELIC.BRILLIANT_SCARF");
        Assert(allNerfs.ContainsKey("CARD.BRIGHTEST_FLAME"), "PlayerNerf preset must include CARD.BRIGHTEST_FLAME");
        Assert(allNerfs["MONSTER.AXEBOT"] == "0.107.1", "Unified PlayerNerf preset must pin Axebot to 0.107.1 (monster buff)");
        Assert(allNerfs.ContainsKey("MONSTER.TUNNELER"), "Unified PlayerNerf preset must include MONSTER.TUNNELER");
        Assert(!allNerfs.ContainsKey("CARD.UPROOT"), "PlayerNerf preset must NOT revert pure PlayerBuff CARD.UPROOT");
        Assert(!allNerfs.ContainsKey("MONSTER.AEONGLASS"), "PlayerNerf preset must NOT revert PlayerBuff MONSTER.AEONGLASS");
        Assert(!allNerfs.ContainsKey("CARD.ARCHERY"), "Pure PlayerNerf preset must NOT include MixedLeansNerf CARD.ARCHERY");
        Assert(!allNerfs.ContainsKey("CARD.REND"), "Pure PlayerNerf preset must NOT include MixedLeansBuff CARD.REND");

        Dictionary<string, string> nerfsAndMixed = reg.BuildPresetByDirections(ChangeDirection.PlayerNerf | ChangeDirection.MixedLeansNerf);
        Assert(nerfsAndMixed.ContainsKey("CARD.ARCHERY"), "PlayerNerf | MixedLeansNerf preset must include CARD.ARCHERY");
        Assert(!nerfsAndMixed.ContainsKey("CARD.HEAVY_SHOT"), "PlayerNerf | MixedLeansNerf must NOT include MixedLeansBuff CARD.HEAVY_SHOT");

        Dictionary<string, string> monsterOnly = reg.BuildPresetByDirections(
            ChangeDirection.PlayerNerf,
            entityFilter: t => t.EntityKind == EntityKind.Monster);
        Assert(monsterOnly["MONSTER.AXEBOT"] == "0.107.1", "Monster-only preset must pin Axebot to 0.107.1");
        Assert(monsterOnly.ContainsKey("MONSTER.ENTOMANCER"), "Monster-only preset must include MONSTER.ENTOMANCER");
        Assert(!monsterOnly.ContainsKey("CARD.LULLABY"), "Monster-only preset must NOT include cards");

        // Verify all 8 audited entries have the exact user-approved unified classifications
        Assert(reg.GetTimeline("CARD.HEAVY_SHOT")!.Snapshots[0].Directions == ChangeDirection.MixedLeansBuff, "HEAVY_SHOT must be MixedLeansBuff");
        Assert(reg.GetTimeline("CARD.REND")!.Snapshots[0].Directions == ChangeDirection.MixedLeansBuff, "REND must be MixedLeansBuff");
        Assert(reg.GetTimeline("CARD.TAUNT")!.Snapshots[0].Directions == ChangeDirection.MixedLeansBuff, "TAUNT must be MixedLeansBuff");
        Assert(reg.GetTimeline("CARD.ARCHERY")!.Snapshots[0].Directions == ChangeDirection.MixedLeansNerf, "ARCHERY must be MixedLeansNerf");
        Assert(reg.GetTimeline("CARD.QUIVER")!.Snapshots[0].Directions == ChangeDirection.MixedLeansBuff, "QUIVER must be MixedLeansBuff");
        Assert(reg.GetTimeline("CARD.CHO_BARBS")!.Snapshots[0].Directions == ChangeDirection.MixedLeansBuff, "CHO_BARBS must be MixedLeansBuff");
        Assert(reg.GetTimeline("MONSTER.AXEBOT")!.FindByTargetVersion("0.111.1")!.Directions == ChangeDirection.MixedNeutral, "AXEBOT v0.113.0 must be MixedNeutral");

        Dictionary<string, string> pin111 = reg.BuildPresetPinToVersion("0.111.1");
        Assert(pin111["MONSTER.AXEBOT"] == "0.111.1", "Pin to 0.111.1 should pin Axebot to 0.111.1 (not 0.107.1)");
        Assert(pin111["CARD.LULLABY"] == "0.113.0", "Pin to 0.111.1 should rollback Lullaby from 0.114.0 -> 0.113.0");
    }

    private static void TestRule2MultiPatchEdgeCases()
    {
        // Construct synthetic multi-patch timelines testing ALL 5 Rule-2 cases:
        // 1) CARD.BUFF_THEN_NERF:       v1 -> v2 [PlayerBuff] -> v3 [PlayerNerf]          => must stop at v2 (preserve buff!)
        // 2) CARD.DOUBLE_NERF:          v1 -> v2 [PlayerNerf] -> v3 [PlayerNerf]          => must revert to v1 (undo both!)
        // 3) CARD.NERF_THEN_NEUTRAL:    v1 -> v2 [PlayerNerf] -> v3 [MixedNeutral]        => must revert to v1 (like Axebot!)
        // 4) CARD.NERF_THEN_BUFF_AUTO:  v1 -> v2 [PlayerNerf] -> v3 [PlayerBuff] (no pin) => must SKIP (keep stronger v3!)
        // 5) CARD.NERF_THEN_BUFF_PEAK:  v1 -> v2 [PlayerNerf] -> v3 [PlayerBuff] (pin v1) => must revert to v1 (20->12->15 peak!)
        var patchV2 = new PatchFile
        {
            PatchVersion = "0.2.0",
            PreviousVersion = "0.1.0",
            ReleaseDate = "2026-01-01",
            Entries = new List<PatchEntry>
            {
                new() { EntityId = "CARD.BUFF_THEN_NERF", ClassName = "A", EntityKind = EntityKind.Card, Directions = new() { ChangeDirection.PlayerBuff } },
                new() { EntityId = "CARD.DOUBLE_NERF", ClassName = "B", EntityKind = EntityKind.Card, Directions = new() { ChangeDirection.PlayerNerf } },
                new() { EntityId = "CARD.NERF_THEN_NEUTRAL", ClassName = "C", EntityKind = EntityKind.Card, Directions = new() { ChangeDirection.PlayerNerf } },
                new() { EntityId = "CARD.NERF_THEN_BUFF_AUTO", ClassName = "D", EntityKind = EntityKind.Card, Directions = new() { ChangeDirection.PlayerNerf } },
                new() { EntityId = "CARD.NERF_THEN_BUFF_PEAK", ClassName = "E", EntityKind = EntityKind.Card, Directions = new() { ChangeDirection.PlayerNerf } }
            }
        };
        var patchV3 = new PatchFile
        {
            PatchVersion = "0.3.0",
            PreviousVersion = "0.2.0",
            ReleaseDate = "2026-02-01",
            Entries = new List<PatchEntry>
            {
                new() { EntityId = "CARD.BUFF_THEN_NERF", ClassName = "A", EntityKind = EntityKind.Card, Directions = new() { ChangeDirection.PlayerNerf } },
                new() { EntityId = "CARD.DOUBLE_NERF", ClassName = "B", EntityKind = EntityKind.Card, Directions = new() { ChangeDirection.PlayerNerf } },
                new() { EntityId = "CARD.NERF_THEN_NEUTRAL", ClassName = "C", EntityKind = EntityKind.Card, Directions = new() { ChangeDirection.MixedNeutral } },
                new() { EntityId = "CARD.NERF_THEN_BUFF_AUTO", ClassName = "D", EntityKind = EntityKind.Card, Directions = new() { ChangeDirection.PlayerBuff } },
                new() { EntityId = "CARD.NERF_THEN_BUFF_PEAK", ClassName = "E", EntityKind = EntityKind.Card, Directions = new() { ChangeDirection.PlayerBuff }, PresetTargetVersion = "0.1.0" }
            }
        };

        var reg = new RollbackRegistry();
        reg.LoadFromPatchFiles(new[] { patchV2, patchV3 });

        Dictionary<string, string> preset = reg.BuildPresetByDirections(ChangeDirection.PlayerNerf);
        Assert(preset.TryGetValue("CARD.BUFF_THEN_NERF", out string? t1) && t1 == "0.2.0",
            $"Buff-then-Nerf must stop at 0.2.0 to preserve buff, got '{t1}'");
        Assert(preset.TryGetValue("CARD.DOUBLE_NERF", out string? t2) && t2 == "0.1.0",
            $"Double-Nerf must rollback to 0.1.0, got '{t2}'");
        Assert(preset.TryGetValue("CARD.NERF_THEN_NEUTRAL", out string? t3) && t3 == "0.1.0",
            $"Nerf-then-Neutral must rollback to 0.1.0, got '{t3}'");
        Assert(!preset.ContainsKey("CARD.NERF_THEN_BUFF_AUTO"),
            "Nerf-then-Buff without explicit peak pin must be skipped to never downgrade a stronger latest card");
        Assert(preset.TryGetValue("CARD.NERF_THEN_BUFF_PEAK", out string? t5) && t5 == "0.1.0",
            $"Nerf-then-Buff with Rule-2 PresetTargetVersion='0.1.0' must rollback to 0.1.0, got '{t5}'");
    }

    private static void TestShareCode()
    {
        var mapA = new Dictionary<string, string>
        {
            ["CARD.REND"] = "0.107.1",
            ["MONSTER.AXEBOT"] = "0.107.1",
            ["CARD.LULLABY"] = "0.113.0"
        };
        var mapB = new Dictionary<string, string>
        {
            ["card.lullaby"] = "v0.113.0",
            ["monster.axebot"] = "0.107.1",
            ["card.rend"] = "0.107.1",
            ["CARD.IGNORED"] = "latest"
        };

        string fpA = ProfileShareCode.ComputeFingerprint(mapA);
        string fpB = ProfileShareCode.ComputeFingerprint(mapB);
        Assert(fpA == fpB && fpA.Length == 8, $"Deterministic fingerprint mismatch: {fpA} vs {fpB}");

        string code = ProfileShareCode.Encode(mapA);
        Assert(code.StartsWith($"STM1:{fpA}:"), $"Unexpected share code prefix: {code}");

        bool ok = ProfileShareCode.TryDecode(code, out Dictionary<string, string> decoded, out string? error);
        Assert(ok && error == null, $"Decode failed: {error}");
        Assert(decoded.Count == 3 && decoded["CARD.REND"] == "0.107.1", "Decoded selection mismatch");

        // Tamper checksum
        string tampered = code.Replace(fpA, "DEADBEEF");
        bool badOk = ProfileShareCode.TryDecode(tampered, out _, out string? badErr);
        Assert(!badOk && badErr != null && badErr.Contains("Checksum"), "Tampered share code must fail checksum");
    }

    private static void TestProfileManager(string patchesDir)
    {
        RollbackRegistry reg = LoadRealRegistry(patchesDir);
        string? savedJson = "{ invalid json !!!";
        bool runInProgress = false;

        var pm = new ProfileManager(reg, () => savedJson, json => savedJson = json, () => runInProgress);
        pm.Load();
        Assert(pm.ActiveRollbackCount == 0, "Corrupt profile must cleanly fall back to 0 active rollbacks");

        Assert(pm.SetEntityVersion("CARD.LULLABY", "0.113.0") == ProfileMutationStatus.Applied, "SetEntityVersion should succeed");
        Assert(pm.ActiveRollbackCount == 1, "Expected 1 active rollback");
        Assert(savedJson != null && savedJson.Contains("CARD.LULLABY"), "Profile should persist to storage");

        // Reload in a fresh manager
        var pm2 = new ProfileManager(reg, () => savedJson, json => savedJson = json, () => runInProgress);
        pm2.Load();
        Assert(pm2.GetActiveSnapshot("CARD.LULLABY")?.TargetVersion == "0.113.0", "Reloaded profile should preserve CARD.LULLABY");

        // Verify Run Lock
        runInProgress = true;
        Assert(pm2.SetEntityVersion("CARD.LULLABY", "latest") == ProfileMutationStatus.BlockedByActiveRun, "Run lock must block mid-run mutation");
        Assert(pm2.ResetAllToLatest() == ProfileMutationStatus.BlockedByActiveRun, "Run lock must block mid-run reset");
        Assert(pm2.ActiveRollbackCount == 1, "Active rollback count must remain unchanged when blocked");
    }

    private static void TestCompatibilityGuard()
    {
        var guard = new CompatibilityGuard();
        bool ok1 = guard.TryExecute("CARD.OK", () => { });
        bool ok2 = guard.TryExecute("CARD.BROKEN", () => throw new MissingMethodException("FakeCard", "FakeMethod"));

        Assert(ok1 && guard.GetStatus("CARD.OK").State == CompatibilityState.Healthy, "Healthy entry status mismatch");
        Assert(!ok2 && guard.GetStatus("CARD.BROKEN").State == CompatibilityState.Incompatible, "Broken entry must be marked Incompatible");
        Assert(guard.IncompatibleCount == 1, "IncompatibleCount should be 1");
    }

    private static void TestPreviewOverrideScope(string patchesDir)
    {
        RollbackRegistry reg = LoadRealRegistry(patchesDir);
        VersionSnapshot? lullabySnap = reg.GetTimeline("CARD.LULLABY")?.FindByTargetVersion("0.113.0");
        Assert(lullabySnap != null, "CARD.LULLABY 0.113.0 snapshot must exist");

        Assembly sts2Assembly = typeof(CardModel).Assembly;
        Type lullabyType = sts2Assembly.GetType("MegaCrit.Sts2.Core.Models.Cards.Lullaby")!;
        var cardHist = (CardModel)Activator.CreateInstance(lullabyType)!;
        var cardVan = (CardModel)Activator.CreateInstance(lullabyType)!;
        var cardUnbound = (CardModel)Activator.CreateInstance(lullabyType)!;

        PreviewOverrideScope.BindSnapshot(cardHist, lullabySnap);
        PreviewOverrideScope.BindVanilla(cardVan);

        Assert(PreviewOverrideScope.TryGetCardOverride(cardHist, out CardOverride? histOv) && histOv?.EnergyCost == 0,
            "Bound historical card must resolve snapshot override (EnergyCost = 0)");
        Assert(PreviewOverrideScope.TryGetCardOverride(cardVan, out CardOverride? vanOv) && vanOv == null,
            "Bound vanilla card must resolve null override");
        Assert(!PreviewOverrideScope.TryGetCardOverride(cardUnbound, out _),
            "Unbound card must fall through to active profile");

        using (PreviewOverrideScope.EnterVanillaBypass())
        {
            Assert(PreviewOverrideScope.IsBypassedForCurrentThread, "Vanilla bypass flag must be active inside scope");
            Assert(PreviewOverrideScope.TryGetCardOverride(cardHist, out CardOverride? bypassed) && bypassed == null,
                "Vanilla bypass scope must force null override even for snapshot-bound models");
        }
        Assert(!PreviewOverrideScope.IsBypassedForCurrentThread, "Vanilla bypass flag must clear after Dispose");
    }

    private static void TestLiveHarmonyFixes(string patchesDir)
    {
        RollbackRegistry reg = LoadRealRegistry(patchesDir);
        var pm = new ProfileManager(reg, () => null, _ => { }, () => false);
        var guard = new CompatibilityGuard();
        var harmony = new Harmony("yu.SpireTimeMachine.Tests.LiveFixes");
        try
        {
            new DataCardPatcher().Install(harmony, reg, pm, guard);
            new DataMonsterPatcher().Install(harmony, reg, pm, guard);
            new DataAncientPatcher().Install(harmony, reg, pm, guard);

            // 1. Verify Rend CalculatedDamage syncs to 15 (not stale 10) under v0.107.1 snapshot
            Assembly sts2 = typeof(CardModel).Assembly;
            Type rendType = sts2.GetType("MegaCrit.Sts2.Core.Models.Cards.Rend")!;
            var rendHist = (CardModel)Activator.CreateInstance(rendType)!;
            var rendVan = (CardModel)Activator.CreateInstance(rendType)!;

            VersionSnapshot rendSnap = reg.GetTimeline("CARD.REND")!.FindByTargetVersion("0.107.1")!;
            PreviewOverrideScope.BindSnapshot(rendHist, rendSnap);
            PreviewOverrideScope.BindVanilla(rendVan);

            Assert(rendHist.DynamicVars["CalculationBase"].BaseValue == 15m,
                $"Rend historical CalculationBase expected 15, got {rendHist.DynamicVars["CalculationBase"].BaseValue}");
            Assert(rendHist.DynamicVars["CalculatedDamage"].BaseValue == 15m,
                $"Rend historical CalculatedDamage expected 15, got {rendHist.DynamicVars["CalculatedDamage"].BaseValue}");
            Assert(rendVan.DynamicVars["CalculatedDamage"].BaseValue == 10m,
                $"Rend vanilla CalculatedDamage expected 10, got {rendVan.DynamicVars["CalculatedDamage"].BaseValue}");

            // 2. Verify Exoskeleton Base (24-28) & A8 (26-30) read cleanly without an active RunManager
            Type exoType = sts2.GetType("MegaCrit.Sts2.Core.Models.Monsters.Exoskeleton")!;
            var exo = (MonsterModel)Activator.CreateInstance(exoType)!;
            using (PreviewOverrideScope.EnterMonsterPreview(null, forceVanilla: true))
            using (PreviewOverrideScope.EnterAscensionSimulation(false))
            {
                Assert(exo.MinInitialHp == 24 && exo.MaxInitialHp == 28,
                    $"Exoskeleton vanilla base HP expected 24-28, got {exo.MinInitialHp}-{exo.MaxInitialHp}");
            }
            using (PreviewOverrideScope.EnterMonsterPreview(null, forceVanilla: true))
            using (PreviewOverrideScope.EnterAscensionSimulation(true))
            {
                Assert(exo.MinInitialHp == 26 && exo.MaxInitialHp == 30,
                    $"Exoskeleton vanilla A8 HP expected 26-30, got {exo.MinInitialHp}-{exo.MaxInitialHp}");
            }

            // 3. Verify Axebot evaluates ALL 3 versions (v0.114.0, v0.111.1, v0.107.1) under Base & Ascension!
            Type axeType = sts2.GetType("MegaCrit.Sts2.Core.Models.Monsters.Axebot")!;
            var axe = (MonsterModel)Activator.CreateInstance(axeType)!;
            PropertyInfo hammerProp = axeType.GetProperty("HammerUppercutDamage", BindingFlags.Instance | BindingFlags.NonPublic)!;
            VersionSnapshot axe111 = reg.GetTimeline("MONSTER.AXEBOT")!.FindByTargetVersion("0.111.1")!;
            VersionSnapshot axe107 = reg.GetTimeline("MONSTER.AXEBOT")!.FindByTargetVersion("0.107.1")!;

            using (PreviewOverrideScope.EnterMonsterPreview(null, forceVanilla: true))
            using (PreviewOverrideScope.EnterAscensionSimulation(true))
            {
                Assert(axe.MinInitialHp == 80 && axe.MaxInitialHp == 80 && (int)hammerProp.GetValue(axe)! == 18,
                    $"Axebot v0.114.0 A8/A9 expected 80/80/18, got {axe.MinInitialHp}/{axe.MaxInitialHp}/{hammerProp.GetValue(axe)}");
            }
            using (PreviewOverrideScope.EnterMonsterPreview(axe111, forceVanilla: false))
            using (PreviewOverrideScope.EnterAscensionSimulation(true))
            {
                Assert(axe.MinInitialHp == 76 && axe.MaxInitialHp == 86 && (int)hammerProp.GetValue(axe)! == 18,
                    $"Axebot v0.111.1 A8/A9 expected 76/86/18, got {axe.MinInitialHp}/{axe.MaxInitialHp}/{hammerProp.GetValue(axe)}");
            }
            using (PreviewOverrideScope.EnterMonsterPreview(axe107, forceVanilla: false))
            using (PreviewOverrideScope.EnterAscensionSimulation(true))
            {
                Assert(axe.MinInitialHp == 76 && axe.MaxInitialHp == 86 && (int)hammerProp.GetValue(axe)! == 14,
                    $"Axebot v0.107.1 A8/A9 expected 76/86/14, got {axe.MinInitialHp}/{axe.MaxInitialHp}/{hammerProp.GetValue(axe)}");
            }
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }
    }

    private static void TestPatchDataAgainstSts2Dll(string patchesDir)
    {
        RollbackRegistry reg = LoadRealRegistry(patchesDir);
        Assembly sts2Assembly = typeof(CardModel).Assembly;
        int checkedEntries = 0;

        foreach (PatchFile pf in reg.PatchFiles)
        {
            Assert(!string.IsNullOrWhiteSpace(pf.PatchVersion), "PatchVersion cannot be empty");
            Assert(!string.IsNullOrWhiteSpace(pf.PreviousVersion), "PreviousVersion cannot be empty");

            foreach (PatchEntry entry in pf.Entries)
            {
                checkedEntries++;
                Assert(!string.IsNullOrWhiteSpace(entry.ClassName), $"{entry.EntityId}: ClassName missing");
                Assert(entry.Summary.ContainsKey("zhs") && entry.Summary.ContainsKey("eng"),
                    $"{entry.EntityId}: Summary must provide both zhs and eng");

                string ns = entry.EntityId.Split('.')[0] switch
                {
                    "CARD" => "MegaCrit.Sts2.Core.Models.Cards",
                    "MONSTER" => "MegaCrit.Sts2.Core.Models.Monsters",
                    "RELIC" => "MegaCrit.Sts2.Core.Models.Relics",
                    "EVENT" => "MegaCrit.Sts2.Core.Models.Events",
                    _ => throw new Exception($"Unsupported category in {entry.EntityId}")
                };

                Type? modelType = sts2Assembly.GetType($"{ns}.{entry.ClassName}");
                Assert(modelType != null, $"{entry.EntityId}: Type '{ns}.{entry.ClassName}' NOT found in sts2.dll!");

                string actualModelId = ModelDb.GetId(modelType!).ToString();
                Assert(string.Equals(actualModelId, entry.EntityId, StringComparison.Ordinal),
                    $"{entry.EntityId}: ModelId mismatch! sts2.dll reports '{actualModelId}' for {entry.ClassName}");

                // Validate CardOverride fields & real DynamicVar keys
                if (entry.RollbackTo.Card is CardOverride cardOv)
                {
                    if (!string.IsNullOrEmpty(cardOv.Rarity))
                    {
                        Assert(Enum.TryParse<CardRarity>(cardOv.Rarity, true, out _),
                            $"{entry.EntityId}: Invalid CardRarity '{cardOv.Rarity}'");
                    }
                    ValidateKeywords(entry.EntityId, cardOv.AddKeywords);
                    ValidateKeywords(entry.EntityId, cardOv.RemoveKeywords);
                    ValidateKeywords(entry.EntityId, cardOv.UpgradeAddKeywords);
                    ValidateKeywords(entry.EntityId, cardOv.UpgradeRemoveKeywords);

                    if ((cardOv.CanonicalVars != null && cardOv.CanonicalVars.Count > 0) ||
                        (cardOv.UpgradeDeltas != null && cardOv.UpgradeDeltas.Count > 0))
                    {
                        var cardInstance = (CardModel)Activator.CreateInstance(modelType!)!;
                        DynamicVarSet vars = cardInstance.DynamicVars;

                        if (cardOv.CanonicalVars != null)
                        {
                            foreach (string varKey in cardOv.CanonicalVars.Keys)
                            {
                                Assert(vars.ContainsKey(varKey),
                                    $"{entry.EntityId}: CanonicalVar '{varKey}' not found! Available: [{string.Join(", ", vars.Keys)}]");
                            }
                        }

                        if (cardOv.UpgradeDeltas != null)
                        {
                            foreach (string varKey in cardOv.UpgradeDeltas.Keys)
                            {
                                Assert(vars.ContainsKey(varKey),
                                    $"{entry.EntityId}: UpgradeDelta var '{varKey}' not found! Available: [{string.Join(", ", vars.Keys)}]");
                            }
                        }
                    }
                }

                // Validate MonsterOverride property getters & AscensionLevel enums
                if (entry.RollbackTo.Monster is MonsterOverride monsterOv)
                {
                    const BindingFlags flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

                    void CheckMonsterInt(string propName, MonsterIntValue spec)
                    {
                        PropertyInfo? prop = modelType!.GetProperty(propName, flags);
                        Assert(prop != null && prop.PropertyType == typeof(int) && prop.GetGetMethod(true) != null,
                            $"{entry.EntityId}: Monster int property '{propName}' not found on {modelType.FullName}");
                        if (spec.Ascension.HasValue)
                        {
                            Assert(Enum.TryParse<AscensionLevel>(spec.AscensionLevel, true, out _),
                                $"{entry.EntityId}: Invalid AscensionLevel '{spec.AscensionLevel}'");
                        }
                        if (!string.IsNullOrEmpty(spec.AddInstanceProperty))
                        {
                            PropertyInfo? extra = modelType.GetProperty(spec.AddInstanceProperty, flags);
                            Assert(extra != null && extra.PropertyType == typeof(int),
                                $"{entry.EntityId}: AddInstanceProperty '{spec.AddInstanceProperty}' not found on {modelType.FullName}");
                        }
                    }

                    if (monsterOv.MinInitialHp != null) CheckMonsterInt("MinInitialHp", monsterOv.MinInitialHp);
                    if (monsterOv.MaxInitialHp != null) CheckMonsterInt("MaxInitialHp", monsterOv.MaxInitialHp);
                    if (monsterOv.IntProperties != null)
                    {
                        foreach (KeyValuePair<string, MonsterIntValue> kvp in monsterOv.IntProperties)
                        {
                            CheckMonsterInt(kvp.Key, kvp.Value);
                        }
                    }
                }

                // Validate RelicOverride fields & real DynamicVar keys
                if (entry.RollbackTo.Relic is RelicOverride relicOv)
                {
                    if (!string.IsNullOrEmpty(relicOv.Rarity))
                    {
                        Assert(Enum.TryParse<RelicRarity>(relicOv.Rarity, true, out _),
                            $"{entry.EntityId}: Invalid RelicRarity '{relicOv.Rarity}'");
                    }
                    if (relicOv.CanonicalVars != null && relicOv.CanonicalVars.Count > 0)
                    {
                        var relicInstance = (RelicModel)Activator.CreateInstance(modelType!)!;
                        DynamicVarSet vars = relicInstance.DynamicVars;
                        foreach (string varKey in relicOv.CanonicalVars.Keys)
                        {
                            Assert(vars.ContainsKey(varKey),
                                $"{entry.EntityId}: Relic DynamicVar '{varKey}' not found! Available: [{string.Join(", ", vars.Keys)}]");
                        }
                    }
                }

                // Validate Event/Ancient CanonicalVars against real EventModel DynamicVars
                if (entry.RollbackTo.EventCanonicalVars is { Count: > 0 } eventVars)
                {
                    var eventInstance = (EventModel)Activator.CreateInstance(modelType!)!;
                    DynamicVarSet vars = eventInstance.DynamicVars;
                    foreach (string varKey in eventVars.Keys)
                    {
                        Assert(vars.ContainsKey(varKey),
                            $"{entry.EntityId}: Event DynamicVar '{varKey}' not found! Available: [{string.Join(", ", vars.Keys)}]");
                    }
                }
            }
        }

        Console.WriteLine($"       Verified {checkedEntries} patch entries directly against real sts2.dll (v0.114.0)!");
        Assert(checkedEntries >= 81, $"Expected at least 81 verified entries, got {checkedEntries}");
    }

    private static void TestLocOverlayPatcher(string patchesDir)
    {
        RollbackRegistry reg = LoadRealRegistry(patchesDir);
        var pm = new ProfileManager(reg, () => null, _ => { }, () => false);
        var guard = new CompatibilityGuard();
        var harmony = new Harmony("yu.SpireTimeMachine.Tests.LocOverlay");

        try
        {
            new LocOverlayPatcher().Install(harmony, reg, pm, guard);
            Assert(guard.IncompatibleCount == 0, $"LocOverlayPatcher had incompatible hooks: {guard.IncompatibleCount}");

            // Activate CARD.TRACKING rollback (v0.107.1) & RELIC.MEAT_CLEAVER rollback (v0.107.1)
            pm.SetEntityVersion("CARD.TRACKING", "0.107.1");
            pm.SetEntityVersion("RELIC.MEAT_CLEAVER", "0.107.1");

            // 1. Live LocTable.GetRawText postfix returns active rolled-back text
            var cardsTable = new LocTable("cards", new Dictionary<string, string>
            {
                ["TRACKING.description"] = "处于[gold]虚弱[/gold]状态的敌人从你的攻击中受到的伤害增加50%。"
            });
            string activeTracking = cardsTable.GetRawText("TRACKING.description");
            Assert(activeTracking.Contains("伤害翻倍"), $"Expected historical double-damage text, got: {activeTracking}");

            var tipsTable = new LocTable("static_hover_tips", new Dictionary<string, string>
            {
                ["COOK.description"] = "移除2张牌并获得[green]5[/green]点最大生命。"
            });
            string activeCook = tipsTable.GetRawText("COOK.description");
            Assert(activeCook.Contains("[green]9[/green]"), $"Expected historical +9 Max HP Cook tip, got: {activeCook}");

            // 2. EnterVanillaBypass returns untouched vanilla text even while globally active
            using (PreviewOverrideScope.EnterVanillaBypass())
            {
                string vanillaTracking = cardsTable.GetRawText("TRACKING.description");
                Assert(vanillaTracking.Contains("50%"), $"Expected vanilla 50% text inside bypass, got: {vanillaTracking}");
            }

            // 3. Per-instance PreviewOverrideScope propagates to CardModel.Description LocString!
            var trackingHist = (CardModel)Activator.CreateInstance(typeof(Tracking))!;
            var trackingVan = (CardModel)Activator.CreateInstance(typeof(Tracking))!;
            VersionSnapshot trackingSnap = reg.GetTimeline("CARD.TRACKING")!.FindByTargetVersion("0.107.1")!;
            PreviewOverrideScope.BindSnapshot(trackingHist, trackingSnap);
            PreviewOverrideScope.BindVanilla(trackingVan);

            LocString histLoc = trackingHist.Description;
            LocString vanLoc = trackingVan.Description;

            Assert(PreviewOverrideScope.TryGetBoundLocOverride(histLoc, "zhs", out bool isHistBound, out string? histText) &&
                   isHistBound && histText != null && histText.Contains("伤害翻倍"),
                $"Historical preview LocString must resolve historical zhs text, got: {histText}");
            Assert(PreviewOverrideScope.TryGetBoundLocOverride(vanLoc, "zhs", out bool isVanBound, out string? vanText) &&
                   isVanBound && vanText == null,
                "Vanilla preview LocString must be preview-bound with null override (forcing vanilla bypass)");

            // 4. Resetting profile clears global active overrides cleanly
            pm.ResetAllToLatest();
            Assert(cardsTable.GetRawText("TRACKING.description").Contains("50%"),
                "Resetting profile must restore vanilla LocTable text immediately");
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }
    }

    private static void TestM3BuiltInHandlers(string patchesDir)
    {
        RollbackRegistry reg = LoadRealRegistry(patchesDir);
        var pm = new ProfileManager(reg, () => null, _ => { }, () => false);
        var guard = new CompatibilityGuard();
        var harmony = new Harmony("yu.SpireTimeMachine.Tests.M3Handlers");

        IBalanceRollbackHandler[] handlers =
        {
            new MythicFormV01130Handler(),
            new WahSymphonyV01130Handler(),
            new KiVerseV01130Handler(),
            new TheHierophantV01130Handler(),
            new TheSunV01130Handler(),
            new ArrowStabV01130Handler(),
            new TrickShotV01130Handler(),
            new FlorescenceV01130Handler(),
            new GrowthV01130Handler(),
            new RecallV01130Handler(),
            new TuneV01130Handler(),
            new WahKiV01130Handler(),
            new ForgottenRitualV01111Handler(),
            new ExpertiseV01111Handler(),
            new ExpectAFightV01111Handler(),
            new MementoMoriV01111Handler(),
            new DowsingV01111Handler(),
            new ByrdpipV01111Handler(),
            new InfestedPrismV01111Handler(),
            new DoorsOfLightAndDarkV01111Handler(),
            new ZenWeaverV01111Handler(),
            new MeatCleaverV01071Handler(),
            new HistoryCourseV01071Handler(),
            new TrackingV01071Handler(),
            new RocketPunchV01071Handler(),
            new MechaKnightV01071Handler(),
            new HyperbeamV01071Handler(),
            new RegaliteV01071Handler(),
            new BladeOfInkV01071Handler(),
            new SacrificeV01071Handler(),
            new TankV01071Handler(),
            new GuidingStarV01071Handler(),
            new EidolonV01071Handler(),
            new ExpectAFightV01071Handler(),
            new ExpertiseV01071Handler(),
            new FuelV01071Handler(),
            new HazeV01071Handler(),
            new OutbreakV01071Handler(),
            new WellLaidPlansV01071Handler(),
            new BeautifulBraceletV01071Handler(),
            new DiamondDiademV01071Handler(),
            new DistinguishedCapeV01071Handler(),
            new SereTalonV01071Handler(),
            new ToastyMittensV01071Handler()
        };

        try
        {
            // 1. Every handlerId declared in patch JSONs must have a matching registered handler
            var handlerMap = handlers.ToDictionary(h => h.HandlerId, StringComparer.OrdinalIgnoreCase);
            int manifestHandlerCount = 0;
            foreach (EntityTimeline tl in reg.AllTimelines)
            {
                foreach (VersionSnapshot snap in tl.Snapshots)
                {
                    string? hid = snap.Entry.RollbackTo.HandlerId;
                    if (!string.IsNullOrWhiteSpace(hid))
                    {
                        manifestHandlerCount++;
                        Assert(handlerMap.ContainsKey(hid), $"Manifest references unregistered handlerId '{hid}' on {tl.EntityId}");
                    }
                }
            }
            Assert(manifestHandlerCount == handlers.Length,
                $"Expected {handlers.Length} manifest handler bindings, found {manifestHandlerCount}");

            // 2. Every handler must pass CheckCompatibility against real sts2.dll and install cleanly
            new DataCardPatcher().Install(harmony, reg, pm, guard);
            new DataMonsterPatcher().Install(harmony, reg, pm, guard);
            new DataAncientPatcher().Install(harmony, reg, pm, guard);
            // Note: RelicModel..cctor() allocates a Godot.StringName via native Godot interop,
            // so we verify DataRelicPatcher.Install() in a separate Harmony scope and unpatch it
            // before inspecting RelicModel instances in this standalone .NET test process.
            var relicCheckHarmony = new Harmony("yu.SpireTimeMachine.Tests.RelicPatcherCheck");
            try
            {
                new DataRelicPatcher().Install(relicCheckHarmony, reg, pm, guard);
            }
            finally
            {
                relicCheckHarmony.UnpatchAll(relicCheckHarmony.Id);
            }
            foreach (IBalanceRollbackHandler h in handlers)
            {
                Assert(h.CheckCompatibility(out string? reason), $"{h.HandlerId} failed compatibility: {reason}");
                h.Install(harmony, () =>
                {
                    VersionSnapshot? active = pm.GetActiveSnapshot(h.EntityId);
                    return active != null && string.Equals(active.TargetVersion, h.TargetVersion, StringComparison.OrdinalIgnoreCase);
                });
            }
            Assert(guard.IncompatibleCount == 0, $"Guard reported {guard.IncompatibleCount} incompatible item(s)");

            // 3. Live behavior: ForgottenRitual v0.111.1 forces WasCardExhaustedThisTurn == true & suppresses glow
            var ritual = (ForgottenRitual)Activator.CreateInstance(typeof(ForgottenRitual))!;
            PropertyInfo exhaustedProp = typeof(ForgottenRitual).GetProperty("WasCardExhaustedThisTurn", BindingFlags.Instance | BindingFlags.NonPublic)!;
            PropertyInfo glowProp = typeof(ForgottenRitual).GetProperty("ShouldGlowGoldInternal", BindingFlags.Instance | BindingFlags.NonPublic)!;
            VersionSnapshot ritualSnap = reg.GetTimeline("CARD.FORGOTTEN_RITUAL")!.FindByTargetVersion("0.111.1")!;
            PreviewOverrideScope.BindSnapshot(ritual, ritualSnap);
            Assert((bool)exhaustedProp.GetValue(ritual)!, "ForgottenRitual v0.111.1 must treat WasCardExhaustedThisTurn as true");
            Assert(!(bool)glowProp.GetValue(ritual)!, "ForgottenRitual v0.111.1 must not require conditional gold glow");

            // 4. Live behavior: MechaKnight v0.107.1 removes SingleAttackIntent from FLAMETHROWER_MOVE & zeroes FlamethrowerDamage
            var mecha = (MechaKnight)Activator.CreateInstance(typeof(MechaKnight))!;
            MethodInfo genSm = typeof(MechaKnight).GetMethod("GenerateMoveStateMachine", BindingFlags.Instance | BindingFlags.NonPublic)!;
            PropertyInfo flameDmgProp = typeof(MechaKnight).GetProperty("FlamethrowerDamage", BindingFlags.Static | BindingFlags.NonPublic)!;

            var vanillaSm = (MonsterMoveStateMachine)genSm.Invoke(mecha, null)!;
            var vanillaFlame = (MoveState)vanillaSm.States["FLAMETHROWER_MOVE"];
            Assert(vanillaFlame.Intents.OfType<SingleAttackIntent>().Any(), "Vanilla MechaKnight FLAMETHROWER_MOVE must have SingleAttackIntent");

            pm.SetEntityVersion("MONSTER.MECHA_KNIGHT", "0.107.1");
            var histSm = (MonsterMoveStateMachine)genSm.Invoke(mecha, null)!;
            var histFlame = (MoveState)histSm.States["FLAMETHROWER_MOVE"];
            Assert(!histFlame.Intents.OfType<SingleAttackIntent>().Any() && histFlame.Intents.OfType<StatusIntent>().Any(),
                "Historical v0.107.1 MechaKnight FLAMETHROWER_MOVE must have ONLY StatusIntent (no attack)");

            VersionSnapshot mechaSnap = reg.GetTimeline("MONSTER.MECHA_KNIGHT")!.FindByTargetVersion("0.107.1")!;
            using (PreviewOverrideScope.EnterMonsterPreview(mechaSnap, forceVanilla: false))
            using (PreviewOverrideScope.EnterAscensionSimulation(true))
            {
                Assert((int)flameDmgProp.GetValue(null)! == 0, "Historical v0.107.1 MechaKnight FlamethrowerDamage must be 0");
            }
            using (PreviewOverrideScope.EnterMonsterPreview(null, forceVanilla: true))
            using (PreviewOverrideScope.EnterAscensionSimulation(true))
            {
                Assert((int)flameDmgProp.GetValue(null)! == 12, "Vanilla A9 MechaKnight FlamethrowerDamage must be 12");
            }

            // 5. Live behavior: Honing v0.113.0 sets HoningPower to 50 (vanilla = 100)
            var honingHist = (Honing)Activator.CreateInstance(typeof(Honing))!;
            var honingVan = (Honing)Activator.CreateInstance(typeof(Honing))!;
            PreviewOverrideScope.BindSnapshot(honingHist, reg.GetTimeline("CARD.HONING")!.FindByTargetVersion("0.113.0")!);
            PreviewOverrideScope.BindVanilla(honingVan);
            Assert(honingHist.DynamicVars["HoningPower"].BaseValue == 50m, "Honing v0.113.0 HoningPower must be 50");
            Assert(honingVan.DynamicVars["HoningPower"].BaseValue == 100m, "Honing vanilla HoningPower must be 100");

            // 6. Live behavior: MyShinies v0.113.0 (verified against real v0.113.1 source: multi-hit Damage=1, CalculationBase=0, Gold=20)
            var shiniesHist = (MyShinies)Activator.CreateInstance(typeof(MyShinies))!;
            var shiniesVan = (MyShinies)Activator.CreateInstance(typeof(MyShinies))!;
            PreviewOverrideScope.BindSnapshot(shiniesHist, reg.GetTimeline("CARD.MY_SHINIES")!.FindByTargetVersion("0.113.0")!);
            PreviewOverrideScope.BindVanilla(shiniesVan);
            Assert(shiniesHist.DynamicVars.Damage.BaseValue == 1m && shiniesHist.DynamicVars.CalculationBase.BaseValue == 0m && shiniesHist.DynamicVars.Gold.BaseValue == 20m,
                "MyShinies v0.113.0 must restore Damage=1, CalculationBase=0, Gold=20 (multi-hit)");
            Assert(shiniesVan.DynamicVars.Damage.BaseValue == 2m && shiniesVan.DynamicVars.CalculationBase.BaseValue == 1m && shiniesVan.DynamicVars.Gold.BaseValue == 25m,
                "MyShinies vanilla must preserve Damage=2, CalculationBase=1, Gold=25");

            // 7. Live behavior: HarmonicShield v0.113.0 sets CalculationBase=0, CalculationExtra=5 (vanilla: 4, 4)
            var shieldHist = (HarmonicShield)Activator.CreateInstance(typeof(HarmonicShield))!;
            PreviewOverrideScope.BindSnapshot(shieldHist, reg.GetTimeline("CARD.HARMONIC_SHIELD")!.FindByTargetVersion("0.113.0")!);
            Assert(shieldHist.DynamicVars.CalculationBase.BaseValue == 0m && shieldHist.DynamicVars.CalculationExtra.BaseValue == 5m,
                "HarmonicShield v0.113.0 must have CalculationBase=0, CalculationExtra=5");

            // 8. Live behavior: TwinShot v0.113.0 restores Uncommon rarity, Damage=3, HitCount=3
            var twinHist = (TwinShot)Activator.CreateInstance(typeof(TwinShot))!;
            PreviewOverrideScope.BindSnapshot(twinHist, reg.GetTimeline("CARD.TWIN_SHOT")!.FindByTargetVersion("0.113.0")!);
            Assert(twinHist.Rarity == CardRarity.Uncommon && twinHist.DynamicVars.Damage.BaseValue == 3m && twinHist.DynamicVars.HitCount.BaseValue == 3m,
                "TwinShot v0.113.0 must restore Uncommon rarity, 3 damage, 3 hits");

            // 9. Live behavior: Wave 3 full reworks (Growth, Tune, WahKi, ExpectAFight, MementoMori, Florescence/TheShot)
            var growthHist = (Growth)Activator.CreateInstance(typeof(Growth))!;
            PreviewOverrideScope.BindSnapshot(growthHist, reg.GetTimeline("CARD.GROWTH")!.FindByTargetVersion("0.113.0")!);
            Assert(!growthHist.GainsBlock && growthHist.DynamicVars.CalculationExtra.BaseValue == 4m && growthHist.DynamicVars.ContainsKey("CalculatedStretch"),
                "Growth v0.113.0 must disable GainsBlock and expose CalculationExtra=4 + CalculatedStretch");

            var tuneHist = (Tune)Activator.CreateInstance(typeof(Tune))!;
            PreviewOverrideScope.BindSnapshot(tuneHist, reg.GetTimeline("CARD.TUNE")!.FindByTargetVersion("0.113.0")!);
            Assert(tuneHist.EnergyCost.Canonical == 2 && tuneHist.DynamicVars.Energy.BaseValue == 1m,
                "Tune v0.113.0 must cost 2 and expose EnergyVar(1)");

            var wahKiHist = (WahKi)Activator.CreateInstance(typeof(WahKi))!;
            PreviewOverrideScope.BindSnapshot(wahKiHist, reg.GetTimeline("CARD.WAH_KI")!.FindByTargetVersion("0.113.0")!);
            Assert(wahKiHist.DynamicVars.Damage.BaseValue == 2m && wahKiHist.DynamicVars.Energy.BaseValue == 1m && wahKiHist.DynamicVars.Cards.BaseValue == 1m,
                "WahKi v0.113.0 must expose Damage=2, Energy=1, Cards=1");

            var expectHist = (ExpectAFight)Activator.CreateInstance(typeof(ExpectAFight))!;
            PreviewOverrideScope.BindSnapshot(expectHist, reg.GetTimeline("CARD.EXPECT_A_FIGHT")!.FindByTargetVersion("0.111.1")!);
            Assert(expectHist.DynamicVars.CalculationBase.BaseValue == 15m && expectHist.DynamicVars.CalculationExtra.BaseValue == 5m && expectHist.DynamicVars.ContainsKey("CalculatedBlock"),
                "ExpectAFight v0.111.1 must expose CalculationBase=15, CalculationExtra=5, CalculatedBlock");

            var mementoHist = (MementoMori)Activator.CreateInstance(typeof(MementoMori))!;
            PreviewOverrideScope.BindSnapshot(mementoHist, reg.GetTimeline("CARD.MEMENTO_MORI")!.FindByTargetVersion("0.111.1")!);
            Assert(mementoHist.EnergyCost.Canonical == 1 && mementoHist.TargetType == TargetType.AnyEnemy && !mementoHist.Keywords.Contains(CardKeyword.Sly) && mementoHist.DynamicVars.CalculationBase.BaseValue == 9m,
                "MementoMori v0.111.1 must cost 1, target AnyEnemy, drop Sly, and expose CalculationBase=9");

            pm.SetEntityVersion("CARD.FLORESCENCE", "0.113.0");
            var theShotHist = (TheShot)Activator.CreateInstance(typeof(TheShot))!;
            Assert(theShotHist.EnergyCost.Canonical == 1 && !theShotHist.Keywords.Contains(CardKeyword.Exhaust) && theShotHist.DynamicVars.ExtraDamage.BaseValue == 10m,
                "TheShot under Florescence v0.113.0 must cost 1, lose Exhaust, and expose ExtraDamage=10");
            pm.ResetAllToLatest();

            // 10. Live behavior: Wave 4 Batch A handlers (BladeOfInk/Inky, Tank/TankPower, Salvo multi-patch)
            pm.SetEntityVersion("CARD.BLADE_OF_INK", "0.107.1");
            var inkyHist = (Inky)Activator.CreateInstance(typeof(Inky))!;
            Assert(inkyHist.DynamicVars.ContainsKey("Damage") && inkyHist.DynamicVars.Damage.BaseValue == 1m,
                "Inky under BladeOfInk v0.107.1 must expose DamageVar(1)");
            Assert(inkyHist.DynamicVars.Damage.Props == ValueProp.Unpowered,
                "Inky tooltip DamageVar must use ValueProp.Unpowered to prevent self-doubling to +2 in Hand");
            Assert(inkyHist.EnchantDamageAdditive(1m, inkyHist.DynamicVars.Damage.Props) == 0m,
                "Inky must NOT add +1 damage to its own tooltip DamageVar");
            Assert(inkyHist.EnchantDamageAdditive(4m, ValueProp.Move) == 1m,
                "Inky under BladeOfInk v0.107.1 must add +1 powered attack damage to Shiv");

            pm.SetEntityVersion("CARD.TANK", "0.107.1");
            var tankPowerHist = (TankPower)Activator.CreateInstance(typeof(TankPower))!;
            Assert(tankPowerHist.DynamicVars["DamageIncrease"].BaseValue == 2m,
                "TankPower under Tank v0.107.1 must set DamageIncrease to 2.0x (double)");

            var salvo107 = (Salvo)Activator.CreateInstance(typeof(Salvo))!;
            PreviewOverrideScope.BindSnapshot(salvo107, reg.GetTimeline("CARD.SALVO")!.FindByTargetVersion("0.107.1")!);
            Assert(salvo107.Rarity == CardRarity.Rare && salvo107.DynamicVars.Damage.BaseValue == 12m,
                "Salvo v0.107.1 must restore Rare rarity and 12 base Damage");
            Dictionary<string, string> nerfPreset = reg.BuildPresetByDirections(ChangeDirection.PlayerNerf);
            Assert(nerfPreset.TryGetValue("CARD.SALVO", out string? salvoPin) && salvoPin == "0.111.1",
                $"Rule-2 PlayerNerf preset must pin Salvo to peak v0.111.1 (Uncommon + 12 dmg), got '{salvoPin}'");

            pm.ResetAllToLatest();
            var inkyVan = (Inky)Activator.CreateInstance(typeof(Inky))!;
            Assert(inkyVan.EnchantDamageAdditive(4m, ValueProp.Move) == 0m,
                "Vanilla Inky must add 0 attack damage");

            // 11. Live behavior: Wave 4 Finale (3-era ExpectAFight & Expertise, Outbreak Power, WellLaidPlans, Fuel, Haze, Eidolon, 5 Ancient Relics)
            var expect107 = (ExpectAFight)Activator.CreateInstance(typeof(ExpectAFight))!;
            PreviewOverrideScope.BindSnapshot(expect107, reg.GetTimeline("CARD.EXPECT_A_FIGHT")!.FindByTargetVersion("0.107.1")!);
            Assert(expect107.EnergyCost.Canonical == 2 && !expect107.GainsBlock && expect107.DynamicVars.ContainsKey("CalculatedEnergy"),
                "ExpectAFight v0.107.1 must cost 2, disable GainsBlock, and expose CalculatedEnergy");

            var expertise107 = (Expertise)Activator.CreateInstance(typeof(Expertise))!;
            PreviewOverrideScope.BindSnapshot(expertise107, reg.GetTimeline("CARD.EXPERTISE")!.FindByTargetVersion("0.107.1")!);
            Assert(expertise107.DynamicVars.Cards.BaseValue == 6m,
                "Expertise v0.107.1 must expose Cards=6");

            var fuel107 = (Fuel)Activator.CreateInstance(typeof(Fuel))!;
            PreviewOverrideScope.BindSnapshot(fuel107, reg.GetTimeline("CARD.FUEL")!.FindByTargetVersion("0.107.1")!);
            Assert(fuel107.DynamicVars.Energy.BaseValue == 1m && fuel107.DynamicVars.Cards.BaseValue == 1m,
                "Fuel v0.107.1 must expose Energy=1 and Cards=1");

            var haze107 = (Haze)Activator.CreateInstance(typeof(Haze))!;
            PreviewOverrideScope.BindSnapshot(haze107, reg.GetTimeline("CARD.HAZE")!.FindByTargetVersion("0.107.1")!);
            Assert(haze107.EnergyCost.Canonical == 3 && haze107.Keywords.Contains(CardKeyword.Sly) && !haze107.DynamicVars.ContainsKey("WeakPower"),
                "Haze v0.107.1 must cost 3, have Sly, and not expose WeakPower");

            var eidolon107 = (Eidolon)Activator.CreateInstance(typeof(Eidolon))!;
            PreviewOverrideScope.BindSnapshot(eidolon107, reg.GetTimeline("CARD.EIDOLON")!.FindByTargetVersion("0.107.1")!);
            Assert(!eidolon107.Keywords.Contains(CardKeyword.Exhaust) && eidolon107.CanBeGeneratedInCombat,
                "Eidolon v0.107.1 must remove Exhaust and allow combat generation");

            var outbreak107 = (Outbreak)Activator.CreateInstance(typeof(Outbreak))!;
            PreviewOverrideScope.BindSnapshot(outbreak107, reg.GetTimeline("CARD.OUTBREAK")!.FindByTargetVersion("0.107.1")!);
            Assert(outbreak107.Type == CardType.Power && outbreak107.TargetType == TargetType.Self &&
                   outbreak107.EnergyCost.Canonical == 1 && outbreak107.Rarity == CardRarity.Uncommon &&
                   outbreak107.DynamicVars["OutbreakPower"].BaseValue == 11m && outbreak107.DynamicVars.Repeat.BaseValue == 3m,
                "Outbreak v0.107.1 must be 1-cost Uncommon Power targeting Self with OutbreakPower=11 and Repeat=3");

            var wlp107 = (WellLaidPlans)Activator.CreateInstance(typeof(WellLaidPlans))!;
            PreviewOverrideScope.BindSnapshot(wlp107, reg.GetTimeline("CARD.WELL_LAID_PLANS")!.FindByTargetVersion("0.107.1")!);
            Assert(wlp107.EnergyCost.Canonical == 1 && wlp107.Rarity == CardRarity.Uncommon &&
                   wlp107.MultiplayerConstraint == CardMultiplayerConstraint.SingleplayerOnly &&
                   wlp107.DynamicVars["RetainAmount"].BaseValue == 1m,
                "WellLaidPlans v0.107.1 must be 1-cost Uncommon SingleplayerOnly with RetainAmount=1");

            pm.SetEntityVersion("CARD.WELL_LAID_PLANS", "0.107.1");
            var wlpPower = (WellLaidPlansPower)Activator.CreateInstance(typeof(WellLaidPlansPower))!;
            Assert(wlpPower.StackType == PowerStackType.Counter && wlpPower.ShouldFlush(null!),
                "WellLaidPlansPower under v0.107.1 must be Counter stack and allow normal hand flush");

            // Verify prefix LocTable.GetRawText resolves removed key WELL_LAID_PLANS_POWER.selectionScreenPrompt without throwing
            new LocOverlayPatcher().Install(harmony, reg, pm, guard);
            var emptyPowersTable = new LocTable("powers", new Dictionary<string, string>());
            Assert(emptyPowersTable.GetRawText("WELL_LAID_PLANS_POWER.selectionScreenPrompt").Contains("保留"),
                "Prefix LocOverlayPatcher must resolve deleted v0.107.1 selectionScreenPrompt cleanly");
            pm.ResetAllToLatest();

            var diadem107 = (DiamondDiadem)Activator.CreateInstance(typeof(DiamondDiadem))!;
            PreviewOverrideScope.BindSnapshot(diadem107, reg.GetTimeline("RELIC.DIAMOND_DIADEM")!.FindByTargetVersion("0.107.1")!);
            Assert(diadem107.DynamicVars["CardThreshold"].BaseValue == 2m,
                "DiamondDiadem v0.107.1 must expose CardThreshold=2");

            var cape107 = (DistinguishedCape)Activator.CreateInstance(typeof(DistinguishedCape))!;
            PreviewOverrideScope.BindSnapshot(cape107, reg.GetTimeline("RELIC.DISTINGUISHED_CAPE")!.FindByTargetVersion("0.107.1")!);
            Assert(cape107.DynamicVars.HpLoss.BaseValue == 9m && cape107.DynamicVars.Cards.BaseValue == 3m,
                "DistinguishedCape v0.107.1 must expose HpLoss=9 and Cards=3");

            var talon107 = (SereTalon)Activator.CreateInstance(typeof(SereTalon))!;
            PreviewOverrideScope.BindSnapshot(talon107, reg.GetTimeline("RELIC.SERE_TALON")!.FindByTargetVersion("0.107.1")!);
            Assert(talon107.DynamicVars["Curses"].BaseValue == 2m && talon107.DynamicVars["Wishes"].BaseValue == 3m,
                "SereTalon v0.107.1 must expose Curses=2 and Wishes=3");

            VersionSnapshot braceletSnap = reg.GetTimeline("RELIC.BEAUTIFUL_BRACELET")!.FindByTargetVersion("0.107.1")!;
            Assert(braceletSnap.Entry.RollbackTo.Relic?.CanonicalVars?["Cards"] == 3m &&
                   braceletSnap.Entry.RollbackTo.Relic?.CanonicalVars?["Swift"] == 3m,
                "BeautifulBracelet v0.107.1 manifest must specify Cards=3 and Swift=3");

            // 12. Regression tests (v0.6.1): Derivative HoverTip preview isolation (Florescence -> TheShot+, BladeOfInk -> Inky)
            VersionSnapshot florSnap = reg.GetTimeline("CARD.FLORESCENCE")!.FindByTargetVersion("0.113.0")!;
            VersionSnapshot bladeSnap = reg.GetTimeline("CARD.BLADE_OF_INK")!.FindByTargetVersion("0.107.1")!;
            PropertyInfo isMutableProp = typeof(AbstractModel).GetProperty("IsMutable", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;

            CardModel MakeBoundChildTheShot(CardModel parentPreview, bool upgrade)
            {
                using (PreviewOverrideScope.EnterPreviewContextFor(parentPreview))
                {
                    var shot = (CardModel)Activator.CreateInstance(typeof(TheShot))!;
                    isMutableProp.SetValue(shot, true);
                    PreviewOverrideScope.PropagateActiveThreadContext(shot);
                    if (upgrade)
                    {
                        shot.UpgradeInternal(silent: true);
                        shot.FinalizeUpgradeInternal();
                    }
                    return shot;
                }
            }

            // Case A: Global Florescence = v0.114.0 (vanilla), Right preview = v0.113.0 -> TheShot+ must show v0.113.0 (1 cost, no Exhaust, ExtraDamage=13, historical loc)
            pm.ResetAllToLatest();
            var florPreview113 = (Florescence)Activator.CreateInstance(typeof(Florescence))!;
            PreviewOverrideScope.BindSnapshot(florPreview113, florSnap);
            CardModel shot113 = MakeBoundChildTheShot(florPreview113, upgrade: true);
            Assert(shot113.EnergyCost.Canonical == 1 && !shot113.Keywords.Contains(CardKeyword.Exhaust) &&
                   shot113.DynamicVars.ExtraDamage.BaseValue == 13m,
                $"Preview TheShot+ under Florescence v0.113.0 must be 1-cost, non-Exhaust, ExtraDamage=13 (got cost={shot113.EnergyCost.Canonical}, exhaust={shot113.Keywords.Contains(CardKeyword.Exhaust)})");
            LocString shot113Loc = shot113.Description;
            Assert(PreviewOverrideScope.TryGetBoundLocOverride(shot113Loc, "zhs", out bool isBound113, out string? shot113Raw) &&
                   isBound113 && shot113Raw != null && shot113Raw.Contains("ExtraDamage"),
                $"Preview TheShot+ LocString under v0.113.0 must resolve historical ExtraDamage template, got: {shot113Raw}");

            // Case B: Global Florescence = v0.113.0 (active rollback), Right preview = v0.114.0 (vanilla) -> TheShot+ must show v0.114.0 (0 cost, Exhaust, Damage=25, vanilla loc)
            pm.SetEntityVersion("CARD.FLORESCENCE", "0.113.0");
            var florPreview114 = (Florescence)Activator.CreateInstance(typeof(Florescence))!;
            PreviewOverrideScope.BindVanilla(florPreview114);
            CardModel shot114 = MakeBoundChildTheShot(florPreview114, upgrade: true);
            Assert(shot114.EnergyCost.Canonical == 0 && shot114.Keywords.Contains(CardKeyword.Exhaust) &&
                   shot114.DynamicVars.Damage.BaseValue == 25m,
                $"Preview TheShot+ under Florescence v0.114.0 must be 0-cost, Exhaust, Damage=25 (got cost={shot114.EnergyCost.Canonical}, exhaust={shot114.Keywords.Contains(CardKeyword.Exhaust)})");
            LocString shot114Loc = shot114.Description;
            Assert(PreviewOverrideScope.TryGetBoundLocOverride(shot114Loc, "zhs", out bool isBound114, out string? shot114Raw) &&
                   isBound114 && shot114Raw == null,
                "Preview TheShot+ LocString under v0.114.0 must bind to vanilla (null override), not leak global v0.113.0");

            // Case C: BladeOfInk -> Inky enchantment preview isolation in BOTH directions!
            var enchTable = new LocTable("enchantments", new Dictionary<string, string>
            {
                ["INKY.description"] = "这张牌造成[blue]{WeakPower}[/blue]层[gold]虚弱[/gold]。"
            });

            pm.ResetAllToLatest();
            var bladePreview107 = (BladeOfInk)Activator.CreateInstance(typeof(BladeOfInk))!;
            PreviewOverrideScope.BindSnapshot(bladePreview107, bladeSnap);
            using (PreviewOverrideScope.EnterPreviewContextFor(bladePreview107))
            {
                var inky107 = (Inky)Activator.CreateInstance(typeof(Inky))!;
                Assert(inky107.DynamicVars.ContainsKey("Damage") && inky107.DynamicVars.Damage.BaseValue == 1m,
                    "Inky under BladeOfInk v0.107.1 preview context must expose DamageVar(1) even when global is v0.114.0");
                Assert(enchTable.GetRawText("INKY.description").Contains("额外造成"),
                    "LocTable INKY.description under BladeOfInk v0.107.1 preview context must resolve historical +1 damage text");
            }

            pm.SetEntityVersion("CARD.BLADE_OF_INK", "0.107.1");
            var bladePreview114 = (BladeOfInk)Activator.CreateInstance(typeof(BladeOfInk))!;
            PreviewOverrideScope.BindVanilla(bladePreview114);
            using (PreviewOverrideScope.EnterPreviewContextFor(bladePreview114))
            {
                var inky114 = (Inky)Activator.CreateInstance(typeof(Inky))!;
                Assert(!inky114.DynamicVars.ContainsKey("Damage"),
                    "Inky under BladeOfInk v0.114.0 preview context must NOT expose Damage even when global is v0.107.1");
                Assert(!enchTable.GetRawText("INKY.description").Contains("额外造成"),
                    "LocTable INKY.description under BladeOfInk v0.114.0 preview context must resolve vanilla text");
            }

            // 13. Live behavior (v0.6.2 P0): Vakuu linkage, Dowsing, Byrdpip, InfestedPrism
            pm.ResetAllToLatest();

            // 13a. Vakuu.Pool2 linkage for DistinguishedCape & SereTalon (independent toggle of WillKillPlayer)
            MethodInfo capePool2Hook = typeof(DistinguishedCapeV01071Handler).GetMethod("AfterGetVakuuPool2", BindingFlags.Static | BindingFlags.NonPublic)!;
            MethodInfo talonPool2Hook = typeof(SereTalonV01071Handler).GetMethod("AfterGetVakuuPool2", BindingFlags.Static | BindingFlags.NonPublic)!;
            PropertyInfo optionRelicProp = typeof(EventOption).GetProperty(nameof(EventOption.Relic), BindingFlags.Instance | BindingFlags.Public)!;
            EventOption MakeFakeRelicOption(RelicModel relic, bool withMaxHpLoss)
            {
                var opt = (EventOption)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(EventOption));
                optionRelicProp.SetValue(opt, relic);
                if (withMaxHpLoss)
                {
                    opt.ThatDecreasesMaxHp(9m);
                }
                return opt;
            }

            var vakuuPoolVanilla = new List<EventOption>
            {
                MakeFakeRelicOption(talon107, withMaxHpLoss: true),
                MakeFakeRelicOption(cape107, withMaxHpLoss: false)
            };
            // Only DistinguishedCape rolled back -> BOTH carry WillKillPlayer (SereTalon stays vanilla, Cape gets -9 Max HP)
            pm.SetEntityVersion("RELIC.DISTINGUISHED_CAPE", "0.107.1");
            object[] poolArgs = { vakuuPoolVanilla };
            capePool2Hook.Invoke(null, poolArgs);
            talonPool2Hook.Invoke(null, poolArgs);
            Assert(vakuuPoolVanilla[0].WillKillPlayer != null && vakuuPoolVanilla[1].WillKillPlayer != null,
                "When only DistinguishedCape is v0.107.1, DistinguishedCape option must gain WillKillPlayer while SereTalon keeps it");

            // Now ALSO roll back SereTalon -> SereTalon clears WillKillPlayer while DistinguishedCape keeps it
            pm.SetEntityVersion("RELIC.SERE_TALON", "0.107.1");
            talonPool2Hook.Invoke(null, poolArgs);
            Assert(vakuuPoolVanilla[0].WillKillPlayer == null && vakuuPoolVanilla[1].WillKillPlayer != null,
                "When both are v0.107.1, SereTalon must clear WillKillPlayer and DistinguishedCape must keep it");
            pm.ResetAllToLatest();

            // 13b. Dowsing v0.111.1: Rooms=5, RoomsEntered=3 -> Rooms=2, ModifyUnknownMapPointRoomTypes keeps Monster & Elite
            var dowsingHist = (Dowsing)Activator.CreateInstance(typeof(Dowsing))!;
            isMutableProp.SetValue(dowsingHist, true);
            PreviewOverrideScope.BindSnapshot(dowsingHist, reg.GetTimeline("CARD.DOWSING")!.FindByTargetVersion("0.111.1")!);
            Assert(dowsingHist.DynamicVars["Rooms"].BaseValue == 5m,
                $"Dowsing v0.111.1 must start at Rooms=5, got {dowsingHist.DynamicVars["Rooms"].BaseValue}");
            dowsingHist.RoomsEntered = 3;
            Assert(dowsingHist.DynamicVars["Rooms"].BaseValue == 2m,
                $"Dowsing v0.111.1 with RoomsEntered=3 must display Rooms=2, got {dowsingHist.DynamicVars["Rooms"].BaseValue}");

            var allRoomTypes = new HashSet<RoomType> { RoomType.Event, RoomType.Monster, RoomType.Elite, RoomType.Shop };
            pm.SetEntityVersion("CARD.DOWSING", "0.111.1");
            IReadOnlySet<RoomType> histRooms = dowsingHist.ModifyUnknownMapPointRoomTypes(allRoomTypes);
            Assert(histRooms.Contains(RoomType.Monster) && histRooms.Contains(RoomType.Elite),
                "Dowsing v0.111.1 must NOT remove Monster/Elite from '?' room pool at RoomsEntered=3");
            pm.ResetAllToLatest();
            IReadOnlySet<RoomType> vanillaRooms = dowsingHist.ModifyUnknownMapPointRoomTypes(allRoomTypes);
            Assert(!vanillaRooms.Contains(RoomType.Monster) && !vanillaRooms.Contains(RoomType.Elite),
                "Vanilla Dowsing must remove Monster/Elite from '?' room pool at RoomsEntered=3");

            // 13c. Byrdpip v0.111.1: disables ShowCounter, clears CanonicalVars, suppresses RestSite Evolve, resolves v0.111.1 loc
            var byrdpipHist = (MegaCrit.Sts2.Core.Models.Relics.Byrdpip)Activator.CreateInstance(typeof(MegaCrit.Sts2.Core.Models.Relics.Byrdpip))!;
            var byrdpipVan = (MegaCrit.Sts2.Core.Models.Relics.Byrdpip)Activator.CreateInstance(typeof(MegaCrit.Sts2.Core.Models.Relics.Byrdpip))!;
            PreviewOverrideScope.BindSnapshot(byrdpipHist, reg.GetTimeline("RELIC.BYRDPIP")!.FindByTargetVersion("0.111.1")!);
            PreviewOverrideScope.BindVanilla(byrdpipVan);
            Assert(!byrdpipHist.ShowCounter && byrdpipVan.ShowCounter,
                "Byrdpip v0.111.1 must disable ShowCounter while vanilla enables it");
            Assert(!byrdpipHist.DynamicVars.ContainsKey("Repeat") && byrdpipVan.DynamicVars.ContainsKey("Repeat"),
                "Byrdpip v0.111.1 must remove Repeat DynamicVar while vanilla preserves it");
            pm.SetEntityVersion("RELIC.BYRDPIP", "0.111.1");
            var relicsTable = new LocTable("relics", new Dictionary<string, string>
            {
                ["BYRDPIP.description"] = "拾起时，获得一张[gold]异鸟扑击[/gold]。一只[gold]异鸟宝宝[/gold]会在战斗中陪伴你。当你打出[gold]异鸟扑击[/gold][blue]{Repeat}[/blue]次后，你可以在[gold]休息处[/gold]进化[gold]异鸟宝宝[/gold]。"
            });
            string byrdpipLoc = relicsTable.GetRawText("BYRDPIP.description");
            Assert(byrdpipLoc.Contains("幼年异鸟") && !byrdpipLoc.Contains("进化"),
                $"Byrdpip v0.111.1 loc must omit evolution clause, got: {byrdpipLoc}");
            pm.ResetAllToLatest();

            // 13d. InfestedPrism v0.111.1: restores RADIATE_MOVE (Attack+Defend) & PULSATE_MOVE (Attack+Buff+Defend, no Debuff) + deleted loc key
            var prism = (InfestedPrism)Activator.CreateInstance(typeof(InfestedPrism))!;
            MethodInfo prismGenSm = typeof(InfestedPrism).GetMethod("GenerateMoveStateMachine", BindingFlags.Instance | BindingFlags.NonPublic)!;

            var prismVanSm = (MonsterMoveStateMachine)prismGenSm.Invoke(prism, null)!;
            Assert(prismVanSm.States.ContainsKey("JAB_MOVE_2") && !prismVanSm.States.ContainsKey("RADIATE_MOVE"),
                "Vanilla InfestedPrism must use JAB_MOVE_2 (no RADIATE_MOVE)");
            var prismVanPulsate = (MoveState)prismVanSm.States["PULSATE_MOVE"];
            Assert(prismVanPulsate.Intents.OfType<DebuffIntent>().Any() && !prismVanPulsate.Intents.OfType<DefendIntent>().Any(),
                "Vanilla InfestedPrism PULSATE_MOVE must have DebuffIntent and no DefendIntent");

            pm.SetEntityVersion("MONSTER.INFESTED_PRISM", "0.111.1");
            var prismHistSm = (MonsterMoveStateMachine)prismGenSm.Invoke(prism, null)!;
            Assert(prismHistSm.States.ContainsKey("RADIATE_MOVE") && !prismHistSm.States.ContainsKey("JAB_MOVE_2"),
                "Historical v0.111.1 InfestedPrism must restore RADIATE_MOVE instead of JAB_MOVE_2");
            var prismHistRadiate = (MoveState)prismHistSm.States["RADIATE_MOVE"];
            Assert(prismHistRadiate.Intents.OfType<SingleAttackIntent>().Any() && prismHistRadiate.Intents.OfType<DefendIntent>().Any(),
                "Historical v0.111.1 InfestedPrism RADIATE_MOVE must have SingleAttackIntent + DefendIntent");
            var prismHistPulsate = (MoveState)prismHistSm.States["PULSATE_MOVE"];
            Assert(prismHistPulsate.Intents.OfType<SingleAttackIntent>().Any() &&
                   prismHistPulsate.Intents.OfType<BuffIntent>().Any() &&
                   prismHistPulsate.Intents.OfType<DefendIntent>().Any() &&
                   !prismHistPulsate.Intents.OfType<DebuffIntent>().Any(),
                "Historical v0.111.1 InfestedPrism PULSATE_MOVE must have Attack + Buff + Defend (no Debuff)");

            var emptyMonstersTable = new LocTable("monsters", new Dictionary<string, string>());
            Assert(emptyMonstersTable.GetRawText("INFESTED_PRISM.moves.RADIATE.title") == "辐射",
                "Prefix LocOverlayPatcher must resolve deleted INFESTED_PRISM.moves.RADIATE.title cleanly");

            // 14. Live behavior (v0.7.0 P1 Events): WaterloggedScriptorium, DoorsOfLightAndDark, ZenWeaver + Preview Isolation
            pm.ResetAllToLatest();

            // 14a. WaterloggedScriptorium (DataOnly PlayerNerf): PricklySpongeGold 99 (v0.111.1) vs 120 (vanilla)
            var scriptoriumHist = (WaterloggedScriptorium)Activator.CreateInstance(typeof(WaterloggedScriptorium))!;
            var scriptoriumVan = (WaterloggedScriptorium)Activator.CreateInstance(typeof(WaterloggedScriptorium))!;
            PreviewOverrideScope.BindSnapshot(scriptoriumHist, reg.GetTimeline("EVENT.WATERLOGGED_SCRIPTORIUM")!.FindByTargetVersion("0.111.1")!);
            PreviewOverrideScope.BindVanilla(scriptoriumVan);
            Assert(scriptoriumHist.DynamicVars["PricklySpongeGold"].BaseValue == 99m,
                $"WaterloggedScriptorium v0.111.1 must set PricklySpongeGold=99, got {scriptoriumHist.DynamicVars["PricklySpongeGold"].BaseValue}");
            Assert(scriptoriumVan.DynamicVars["PricklySpongeGold"].BaseValue == 120m,
                $"WaterloggedScriptorium vanilla must preserve PricklySpongeGold=120, got {scriptoriumVan.DynamicVars["PricklySpongeGold"].BaseValue}");

            // 14b. DoorsOfLightAndDark (BehaviorPatch MixedNeutral): Cards=2 + isolated events loc override
            var eventsTable = new LocTable("events", new Dictionary<string, string>
            {
                ["DOORS_OF_LIGHT_AND_DARK.pages.INITIAL.options.LIGHT.description"] = "[gold]升级[/gold]一张牌。",
                ["ZEN_WEAVER.pages.INITIAL.options.BREATHING_TECHNIQUES.description"] = "支付[red]{BreathingTechniquesCost}[/red][gold]金币[/gold]。将一张[gold]开悟[/gold]加入到你的[gold]牌组[/gold]。"
            });

            var doorsHist = (DoorsOfLightAndDark)Activator.CreateInstance(typeof(DoorsOfLightAndDark))!;
            var doorsVan = (DoorsOfLightAndDark)Activator.CreateInstance(typeof(DoorsOfLightAndDark))!;
            PreviewOverrideScope.BindSnapshot(doorsHist, reg.GetTimeline("EVENT.DOORS_OF_LIGHT_AND_DARK")!.FindByTargetVersion("0.111.1")!);
            PreviewOverrideScope.BindVanilla(doorsVan);
            Assert(doorsHist.DynamicVars.ContainsKey("Cards") && doorsHist.DynamicVars.Cards.BaseValue == 2m,
                "DoorsOfLightAndDark v0.111.1 must restore CardsVar(2)");
            Assert(!doorsVan.DynamicVars.ContainsKey("Cards"),
                "Vanilla DoorsOfLightAndDark must not expose CardsVar");

            using (PreviewOverrideScope.EnterPreviewContextFor(doorsHist))
            {
                string raw = eventsTable.GetRawText("DOORS_OF_LIGHT_AND_DARK.pages.INITIAL.options.LIGHT.description");
                Assert(raw.Contains("随机") && raw.Contains("{Cards}"),
                    $"DoorsOfLightAndDark v0.111.1 preview loc must resolve random 2 upgrade template, got: {raw}");
            }
            pm.SetEntityVersion("EVENT.DOORS_OF_LIGHT_AND_DARK", "0.111.1");
            using (PreviewOverrideScope.EnterPreviewContextFor(doorsVan))
            {
                string raw = eventsTable.GetRawText("DOORS_OF_LIGHT_AND_DARK.pages.INITIAL.options.LIGHT.description");
                Assert(!raw.Contains("随机"),
                    $"DoorsOfLightAndDark vanilla preview loc must stay isolated from active global rollback, got: {raw}");
            }
            pm.ResetAllToLatest();

            // 14c. ZenWeaver (BehaviorPatch MixedLeansBuff): BreathingTechniquesCost=50 + 2 Enlightenments loc
            var zenHist = (ZenWeaver)Activator.CreateInstance(typeof(ZenWeaver))!;
            var zenVan = (ZenWeaver)Activator.CreateInstance(typeof(ZenWeaver))!;
            PreviewOverrideScope.BindSnapshot(zenHist, reg.GetTimeline("EVENT.ZEN_WEAVER")!.FindByTargetVersion("0.111.1")!);
            PreviewOverrideScope.BindVanilla(zenVan);
            Assert(zenHist.DynamicVars["BreathingTechniquesCost"].BaseValue == 50m,
                $"ZenWeaver v0.111.1 must set BreathingTechniquesCost=50, got {zenHist.DynamicVars["BreathingTechniquesCost"].BaseValue}");
            Assert(zenVan.DynamicVars["BreathingTechniquesCost"].BaseValue == 25m,
                $"ZenWeaver vanilla must preserve BreathingTechniquesCost=25, got {zenVan.DynamicVars["BreathingTechniquesCost"].BaseValue}");
            using (PreviewOverrideScope.EnterPreviewContextFor(zenHist))
            {
                string raw = eventsTable.GetRawText("ZEN_WEAVER.pages.INITIAL.options.BREATHING_TECHNIQUES.description");
                Assert(raw.Contains("[blue]2[/blue]"),
                    $"ZenWeaver v0.111.1 preview loc must show 2 Enlightenments, got: {raw}");
            }

            // 14d. Preset check: PlayerNerf includes WaterloggedScriptorium but not Doors/ZenWeaver
            Dictionary<string, string> p1NerfPreset = reg.BuildPresetByDirections(ChangeDirection.PlayerNerf);
            Assert(p1NerfPreset.TryGetValue("EVENT.WATERLOGGED_SCRIPTORIUM", out string? wsVer) && wsVer == "0.111.1",
                "PlayerNerf preset must include EVENT.WATERLOGGED_SCRIPTORIUM -> 0.111.1");
            Assert(!p1NerfPreset.ContainsKey("EVENT.DOORS_OF_LIGHT_AND_DARK") && !p1NerfPreset.ContainsKey("EVENT.ZEN_WEAVER"),
                "PlayerNerf preset must NOT include MixedNeutral Doors or MixedLeansBuff ZenWeaver");

            pm.ResetAllToLatest();
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }
    }

    private static void ValidateKeywords(string entityId, List<string>? keywords)
    {
        if (keywords == null) return;
        foreach (string kw in keywords)
        {
            Assert(Enum.TryParse<CardKeyword>(kw, true, out _), $"{entityId}: Invalid CardKeyword '{kw}'");
        }
    }

    private static void TestCustomPresetsAndCoopDiff(string patchesDir)
    {
        RollbackRegistry reg = LoadRealRegistry(patchesDir);
        string? savedJson = null;
        bool inRun = false;

        var pm = new ProfileManager(reg, () => savedJson, s => savedJson = s, () => inRun);
        pm.Load();

        // 1. Save custom preset & reject invalid names
        Assert(pm.SaveCurrentAsPreset("   ", out _) == ProfileMutationStatus.InvalidInput,
            "Blank preset name must be rejected");
        Assert(pm.SaveCurrentAsPreset(new string('A', 41), out _) == ProfileMutationStatus.InvalidInput,
            "Preset name > 40 chars must be rejected");

        pm.SetEntityVersion("CARD.FLORESCENCE", "0.113.0");
        pm.SetEntityVersion("EVENT.WATERLOGGED_SCRIPTORIUM", "0.111.1");
        Assert(pm.SaveCurrentAsPreset("CoopClassic", out string? saveErr) == ProfileMutationStatus.Applied && saveErr == null,
            $"Saving valid custom preset failed: {saveErr}");
        Assert(pm.SavedPresets.ContainsKey("CoopClassic") && pm.SavedPresets["CoopClassic"].Count == 2,
            "Saved preset must capture the 2 active rollbacks");

        // 2. Reload from persisted JSON & verify saved preset survives
        var pmReloaded = new ProfileManager(reg, () => savedJson, s => savedJson = s, () => inRun);
        pmReloaded.Load();
        Assert(pmReloaded.SavedPresets.ContainsKey("CoopClassic") && pmReloaded.SavedPresets["CoopClassic"].Count == 2,
            "Custom presets must persist across reload");

        // 3. Reset & load preset back (respecting active-run lock)
        pmReloaded.ResetAllToLatest();
        Assert(pmReloaded.ActiveRollbackCount == 0, "Expected 0 active after reset");

        inRun = true;
        Assert(pmReloaded.LoadSavedPreset("CoopClassic", out _) == ProfileMutationStatus.BlockedByActiveRun,
            "Loading custom preset must be blocked while a run is active");
        inRun = false;

        Assert(pmReloaded.LoadSavedPreset("CoopClassic", out string? loadErr) == ProfileMutationStatus.Applied && loadErr == null,
            $"Loading saved preset failed: {loadErr}");
        Assert(pmReloaded.ActiveRollbackCount == 2 &&
               pmReloaded.GetSelectedVersionOrLatest("EVENT.WATERLOGGED_SCRIPTORIUM") == "0.111.1",
            "Loaded custom preset must restore exact entity versions");

        // 4. Co-op share code comparison: exact match vs diff detection
        string codeA = pmReloaded.ExportShareCode();
        Assert(pmReloaded.CompareWithShareCode(codeA, out string fpSame, out List<ProfileDiffEntry> noDiffs, out string? cmpErr) && cmpErr == null,
            $"CompareWithShareCode failed on valid code: {cmpErr}");
        Assert(noDiffs.Count == 0 && fpSame == pmReloaded.Fingerprint,
            $"Identical share code must yield 0 diffs and matching fingerprint (got {noDiffs.Count} diffs)");

        var peer = new ProfileManager(reg, () => null, _ => { }, () => false);
        peer.SetEntityVersion("CARD.FLORESCENCE", "0.113.0");
        peer.SetEntityVersion("MONSTER.INFESTED_PRISM", "0.111.1");
        string codeB = peer.ExportShareCode();

        Assert(pmReloaded.CompareWithShareCode(codeB, out string fpRemote, out List<ProfileDiffEntry> diffs, out _),
            "CompareWithShareCode must succeed on differing valid code");
        Assert(fpRemote == peer.Fingerprint && diffs.Count == 2,
            $"Expected 2 diffs (WaterloggedScriptorium + InfestedPrism), got {diffs.Count}");
        Assert(diffs.Any(d => d.EntityId == "EVENT.WATERLOGGED_SCRIPTORIUM" && d.LocalVersion == "0.111.1" && d.RemoteVersion == "latest"),
            "Diff must report local-only WaterloggedScriptorium rollback");
        Assert(diffs.Any(d => d.EntityId == "MONSTER.INFESTED_PRISM" && d.LocalVersion == "latest" && d.RemoteVersion == "0.111.1"),
            "Diff must report peer-only InfestedPrism rollback");

        // 5. Delete custom preset
        Assert(pmReloaded.DeleteSavedPreset("CoopClassic") && !pmReloaded.SavedPresets.ContainsKey("CoopClassic"),
            "DeleteSavedPreset must remove preset cleanly");
    }

    private static void TestLocalizationParityAndTerminology(string repoRoot, string patchesDir)
    {
        // 1. UI localization parity between zhs & eng main_menu_ui.json
        string locRoot = Path.Combine(repoRoot, "src", "SpireTimeMachine", "SpireTimeMachine", "localization");
        var zhsUi = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(
            File.ReadAllText(Path.Combine(locRoot, "zhs", "main_menu_ui.json")))!;
        var engUi = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(
            File.ReadAllText(Path.Combine(locRoot, "eng", "main_menu_ui.json")))!;

        List<string> missingInEng = zhsUi.Keys.Except(engUi.Keys).ToList();
        List<string> missingInZhs = engUi.Keys.Except(zhsUi.Keys).ToList();
        Assert(missingInEng.Count == 0 && missingInZhs.Count == 0,
            $"main_menu_ui.json key mismatch! missingInEng=[{string.Join(",", missingInEng)}], missingInZhs=[{string.Join(",", missingInZhs)}]");
        Assert(zhsUi.Values.All(v => !string.IsNullOrWhiteSpace(v)) && engUi.Values.All(v => !string.IsNullOrWhiteSpace(v)),
            "main_menu_ui.json must not contain empty values");

        // 2. Patch manifest locOverrides parity + duplicate ID guard + ZHS terminology lint
        RollbackRegistry reg = LoadRealRegistry(patchesDir);
        foreach (PatchFile pf in reg.PatchFiles)
        {
            var seenInPatch = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (PatchEntry entry in pf.Entries)
            {
                Assert(seenInPatch.Add(entry.EntityId),
                    $"Duplicate entityId '{entry.EntityId}' inside patch v{pf.PatchVersion}");

                string zhsSummary = entry.Summary.TryGetValue("zhs", out string? zs) ? zs : string.Empty;
                Assert(!zhsSummary.Contains("狡猾"),
                    $"{entry.EntityId} v{pf.PatchVersion} ZHS summary uses forbidden mistranslation '狡猾' (must be '奇巧')");

                if (entry.RollbackTo.LocOverrides is { Count: > 0 } locOv)
                {
                    Assert(locOv.ContainsKey("zhs") && locOv.ContainsKey("eng"),
                        $"{entry.EntityId} v{pf.PatchVersion} locOverrides must provide both zhs and eng");

                    var zKeys = locOv["zhs"].Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
                    var eKeys = locOv["eng"].Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
                    Assert(zKeys.SequenceEqual(eKeys, StringComparer.Ordinal),
                        $"{entry.EntityId} v{pf.PatchVersion} locOverrides key mismatch between zhs and eng");

                    foreach (KeyValuePair<string, string> kvp in locOv["zhs"])
                    {
                        Assert(!string.IsNullOrWhiteSpace(kvp.Value), $"{entry.EntityId}: empty ZHS locOverride for {kvp.Key}");
                        Assert(!kvp.Value.Contains("狡猾"),
                            $"{entry.EntityId}: ZHS locOverride '{kvp.Key}' uses forbidden mistranslation '狡猾' (must be '奇巧')");
                    }
                    foreach (KeyValuePair<string, string> kvp in locOv["eng"])
                    {
                        Assert(!string.IsNullOrWhiteSpace(kvp.Value), $"{entry.EntityId}: empty ENG locOverride for {kvp.Key}");
                    }
                }
            }
        }
    }

    private static void TestVersionRangeMatcherAndResilience()
    {
        Assert(VersionRangeMatcher.IsSatisfied("0.114.0", "*"), "'*' must match any version");
        Assert(VersionRangeMatcher.IsSatisfied("v0.114.0", "0.114.0"), "Exact match must accept v-prefix");
        Assert(!VersionRangeMatcher.IsSatisfied("0.114.1", "0.114.0"), "Exact match must reject newer patch");
        Assert(VersionRangeMatcher.IsSatisfied("0.114.0", ">=0.114.0 <0.116.0"), "Lower-inclusive bound must match");
        Assert(VersionRangeMatcher.IsSatisfied("0.115.9", ">=0.114.0 <0.116.0"), "Mid-range version must match");
        Assert(!VersionRangeMatcher.IsSatisfied("0.113.1", ">=0.114.0 <0.116.0"), "Below lower bound must fail");
        Assert(!VersionRangeMatcher.IsSatisfied("0.116.0", ">=0.114.0 <0.116.0"), "At exclusive upper bound must fail");
        Assert(VersionRangeMatcher.IsSatisfied("0.114.0", ">=0.107.1, <=0.114.0"), "Comma-separated inclusive range must match");

        var current = new GameVersionReport { DetectedVersion = "0.114.0" };
        Assert(!current.IsAheadOfTestedBaseline && !current.IsOlderThanTestedBaseline, "v0.114.0 must match baseline");

        var future = new GameVersionReport { DetectedVersion = "0.115.0" };
        Assert(future.IsAheadOfTestedBaseline && future.DisplayVersion == "0.115.0", "v0.115.0 must trigger ahead-of-baseline flag");

        var fallback = new GameVersionReport { DetectedVersion = null };
        Assert(fallback.DisplayVersion == VersionRangeMatcher.TestedBaselineGameVersion && !fallback.IsAheadOfTestedBaseline,
            "Missing ReleaseInfo must safely default to baseline version");
    }

    private static void TestP3LegacyModulesAndRemovedCards(string repoRoot, string patchesDir)
    {
        // 1. Verify packed legacy portraits exist on disk and have valid PNG magic headers
        string legacyCardsDir = Path.Combine(repoRoot, "src", "SpireTimeMachine", "SpireTimeMachine", "assets", "legacy", "cards");
        foreach (string pngName in new[] { "scare.png", "rapid_shot.png" })
        {
            string full = Path.Combine(legacyCardsDir, pngName);
            Assert(File.Exists(full), $"Missing extracted official legacy portrait: {full}");
            byte[] header = new byte[8];
            using (FileStream fs = File.OpenRead(full))
            {
                int read = fs.Read(header, 0, 8);
                Assert(read == 8 && header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47,
                    $"Legacy portrait '{pngName}' does not have a valid PNG signature");
            }
        }

        // 2. Test LegacyModuleHost lifecycle: pre-init queue, deduplication, version mismatch, fault isolation, external discovery
        RollbackRegistry reg = LoadRealRegistry(patchesDir);
        var pm = new ProfileManager(reg, () => null, _ => { }, () => false);
        var guard = new CompatibilityGuard();
        var host = new LegacyModuleHost();
        var harmony = new Harmony("yu.SpireTimeMachine.Tests.P3Legacy");

        try
        {
            new DataCardPatcher().Install(harmony, reg, pm, guard);
            new LocOverlayPatcher().Install(harmony, reg, pm, guard);
            new LegacyAssetOverlay().Install(harmony, pm, guard);

            var classic = new ClassicRemovedContentModule();
            Assert(host.QueueModule(classic), "First QueueModule(classic) should succeed");
            Assert(!host.QueueModule(classic), "Duplicate QueueModule(classic) must be rejected");

            int discovered = host.DiscoverExternalModules(new[] { typeof(Program).Assembly });
            Assert(discovered >= 1, $"Expected auto-discovery to find TestDiscoverableLegacyModule in test assembly, got {discovered}");

            host.ActivateQueuedModules(harmony, reg, pm, guard, "0.114.0");
            Assert(host.LoadedModuleCount >= 2, $"Expected at least 2 loaded modules, got {host.LoadedModuleCount}");

            LegacyModuleRecord mismatchRec = host.ActivateSingleModule(new TestVersionMismatchModule(), harmony, reg, pm, guard, "0.114.0");
            Assert(mismatchRec.State == LegacyModuleState.VersionMismatch, $"Expected VersionMismatch, got {mismatchRec.State}");

            LegacyModuleRecord failedRec = host.ActivateSingleModule(new TestThrowingLegacyModule(), harmony, reg, pm, guard, "0.114.0");
            Assert(failedRec.State == LegacyModuleState.Failed, $"Expected Failed state for throwing module, got {failedRec.State}");

            // 3. Verify CARD.SIDESTEP -> Scare (v0.107.1) registration, mechanics, title & portrait isolation
            EntityTimeline? sidestepTl = reg.GetTimeline("CARD.SIDESTEP");
            Assert(sidestepTl != null, "ClassicRemovedContentModule must register CARD.SIDESTEP timeline");
            VersionSnapshot? scareSnap = sidestepTl!.FindByTargetVersion("0.107.1");
            Assert(scareSnap != null && scareSnap.Tier == RollbackTier.LegacyRemoved && scareSnap.Directions == ChangeDirection.MixedNeutral,
                "CARD.SIDESTEP 0.107.1 snapshot must have Tier=LegacyRemoved and Directions=MixedNeutral");

            // Globally activate Scare AND ensure vanilla preview card stays 100% isolated!
            pm.SetEntityVersion("CARD.SIDESTEP", "0.107.1");

            PropertyInfo isMutableProp = typeof(AbstractModel).GetProperty("IsMutable", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;

            var scareCard = (Sidestep)Activator.CreateInstance(typeof(Sidestep))!;
            var sidestepVan = (Sidestep)Activator.CreateInstance(typeof(Sidestep))!;
            isMutableProp.SetValue(scareCard, true);
            isMutableProp.SetValue(sidestepVan, true);
            PreviewOverrideScope.BindSnapshot(scareCard, scareSnap);
            PreviewOverrideScope.BindVanilla(sidestepVan);

            Assert(scareCard.TargetType == TargetType.AllEnemies, $"Scare v0.107.1 TargetType expected AllEnemies, got {scareCard.TargetType}");
            Assert(sidestepVan.TargetType == TargetType.Self, $"Sidestep vanilla TargetType expected Self, got {sidestepVan.TargetType}");
            Assert(scareCard.Keywords.Contains(CardKeyword.Exhaust), "Scare v0.107.1 must have Exhaust keyword");
            Assert(!sidestepVan.Keywords.Contains(CardKeyword.Exhaust), "Sidestep vanilla must NOT have Exhaust keyword");

            // Upgrade Scare removes Exhaust (does NOT leak Sidestep's +1 Energy)
            scareCard.UpgradeInternal(silent: true);
            Assert(!scareCard.Keywords.Contains(CardKeyword.Exhaust), "Upgraded Scare v0.107.1 must remove Exhaust keyword");

            // Verify portrait overlay isolation
            Assert(LegacyAssetOverlay.ResolvePortraitResPath(scareCard) == ClassicRemovedContentModule.ScarePortraitResPath,
                "Scare preview card must resolve scare.png portrait");
            Assert(LegacyAssetOverlay.ResolvePortraitResPath(sidestepVan) == null,
                "Vanilla Sidestep preview card must NOT leak Scare portrait even when globally active");

            // Verify TitleLocString & Description preview isolation
            Assert(PreviewOverrideScope.TryGetBoundLocOverride(scareCard.TitleLocString, "zhs", out bool sb1, out string? sTitleZhs) && sb1 && sTitleZhs == "恫吓",
                $"Scare v0.107.1 zhs title expected '恫吓', got '{sTitleZhs}'");
            Assert(PreviewOverrideScope.TryGetBoundLocOverride(scareCard.TitleLocString, "eng", out bool sb2, out string? sTitleEng) && sb2 && sTitleEng == "Scare",
                $"Scare v0.107.1 eng title expected 'Scare', got '{sTitleEng}'");
            Assert(PreviewOverrideScope.TryGetBoundLocOverride(sidestepVan.TitleLocString, "zhs", out bool vb1, out string? vTitle) && vb1 && vTitle == null,
                "Vanilla Sidestep TitleLocString must stay vanilla-bound with null override");

            // Verify Harmony hooks attached to Sidestep.ExtraHoverTips & Sidestep.OnPlay
            MethodInfo sidestepOnPlay = AccessTools.Method(typeof(Sidestep), "OnPlay", new[] { typeof(MegaCrit.Sts2.Core.GameActions.Multiplayer.PlayerChoiceContext), typeof(CardPlay) })!;
            Assert(Harmony.GetPatchInfo(sidestepOnPlay)?.Prefixes.Count > 0, "Sidestep.OnPlay must have Scare prefix installed");
            MethodInfo sidestepTips = AccessTools.PropertyGetter(typeof(Sidestep), "ExtraHoverTips")!;
            Assert(Harmony.GetPatchInfo(sidestepTips)?.Prefixes.Count > 0, "Sidestep.ExtraHoverTips must have Scare prefix installed");

            // 4. Verify CARD.TWIN_SHOT -> RapidShot (v0.113.0) title & portrait isolation
            VersionSnapshot rapidSnap = reg.GetTimeline("CARD.TWIN_SHOT")!.FindByTargetVersion("0.113.0")!;
            var rapidCard = (TwinShot)Activator.CreateInstance(typeof(TwinShot))!;
            var twinVan = (TwinShot)Activator.CreateInstance(typeof(TwinShot))!;
            isMutableProp.SetValue(rapidCard, true);
            isMutableProp.SetValue(twinVan, true);
            PreviewOverrideScope.BindSnapshot(rapidCard, rapidSnap);
            PreviewOverrideScope.BindVanilla(twinVan);

            Assert(LegacyAssetOverlay.ResolvePortraitResPath(rapidCard) == ClassicRemovedContentModule.RapidShotPortraitResPath,
                "RapidShot preview card must resolve rapid_shot.png portrait");
            Assert(LegacyAssetOverlay.ResolvePortraitResPath(twinVan) == null,
                "Vanilla TwinShot preview card must NOT resolve RapidShot portrait");
            Assert(PreviewOverrideScope.TryGetBoundLocOverride(rapidCard.TitleLocString, "zhs", out bool rb1, out string? rTitleZhs) && rb1 && rTitleZhs == "迅捷射击",
                $"RapidShot v0.113.0 zhs title expected '迅捷射击', got '{rTitleZhs}'");
            Assert(PreviewOverrideScope.TryGetBoundLocOverride(rapidCard.TitleLocString, "eng", out bool rb2, out string? rTitleEng) && rb2 && rTitleEng == "Rapid Shot",
                $"RapidShot v0.113.0 eng title expected 'Rapid Shot', got '{rTitleEng}'");
            Assert(rapidCard.Rarity == CardRarity.Uncommon && rapidCard.DynamicVars["Damage"].BaseValue == 3m && rapidCard.DynamicVars["HitCount"].BaseValue == 3m,
                "RapidShot v0.113.0 must have Uncommon rarity, 3 Damage, 3 HitCount");
            rapidCard.UpgradeInternal(silent: true);
            Assert(rapidCard.DynamicVars["HitCount"].BaseValue == 4m, "Upgraded RapidShot v0.113.0 must have HitCount=4");

            pm.ResetAllToLatest();
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }
    }

    public sealed class TestDiscoverableLegacyModule : ILegacyContentModule
    {
        public string ModuleId => "stm.test.discoverable";
        public string DisplayName => "Test Discoverable Pack";
        public string RequiredGameVersionRange => ">=0.114.0";
        public IReadOnlyList<PatchFile> ProvideLegacyPatchFiles() => Array.Empty<PatchFile>();
        public void RegisterContent(Harmony harmony, Func<string, bool> isEntityEnabled) { }
    }

    private sealed class TestVersionMismatchModule : ILegacyContentModule
    {
        public string ModuleId => "stm.test.future_only";
        public string DisplayName => "Future Version Only Pack";
        public string RequiredGameVersionRange => ">=0.999.0";
        public IReadOnlyList<PatchFile> ProvideLegacyPatchFiles() => Array.Empty<PatchFile>();
        public void RegisterContent(Harmony harmony, Func<string, bool> isEntityEnabled) { }
    }

    private sealed class TestThrowingLegacyModule : ILegacyContentModule
    {
        public string ModuleId => "stm.test.broken";
        public string DisplayName => "Broken Pack";
        public string RequiredGameVersionRange => "*";
        public IReadOnlyList<PatchFile> ProvideLegacyPatchFiles() => Array.Empty<PatchFile>();
        public void RegisterContent(Harmony harmony, Func<string, bool> isEntityEnabled) => throw new InvalidOperationException("Simulated broken addon");
    }
}
