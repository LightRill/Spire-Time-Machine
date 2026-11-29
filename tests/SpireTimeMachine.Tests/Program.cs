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
using MegaCrit.Sts2.Core.Models.Encounters;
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
using SpireTimeMachine.Engine.LegacyModels;

namespace SpireTimeMachine.Tests;

internal static partial class Program
{
    private static int _passed;
    private static int _failed;

    private static int Main(string[] args)
    {
        string repoRoot = Path.GetFullPath(args.Length > 0 ? args[0] : FindRepoRoot());
        string patchesDir = Path.Combine(repoRoot, "src", "SpireTimeMachine", "SpireTimeMachine", "data", "patches");

        var cases = new (string Name, Action Run)[]
        {
            ("VersionComparer_OrdersSemverCorrectly", TestVersionComparer),
            ("RollbackRegistry_MultiVersionTimeline_Axebot", () => TestMultiVersionTimeline(patchesDir)),
            ("RollbackRegistry_SmartPresets_DirectionsAndPinVersion", () => TestSmartPresets(patchesDir)),
            ("RollbackRegistry_Rule2_MultiPatchBuffNerfEdgeCases", TestRule2MultiPatchEdgeCases),
            ("ProfileShareCode_RoundTripAndTamperRejection", TestShareCode),
            ("ProfileManager_PersistenceCorruptFallbackAndRunLock", () => TestProfileManager(patchesDir)),
            ("CompatibilityGuard_IsolatesFaults", TestCompatibilityGuard),
            ("MultiplayerHandshake_EffectiveFingerprintAndManifestDigest", () => TestMultiplayerHandshake(patchesDir)),
            ("CompatibilityGuard_ScopedKeysAndAtomicRollback", () =>
            {
                TestScopedInstallation();
                TestDoormakerHistoryAndInstall(patchesDir);
            }),
            ("CoopCompare_UnknownEntitiesAndShareCodeBudgets", () => TestProfileRemediation(patchesDir)),
            ("Persistence_AtomicBackupAndRunBindings", () => TestPersistenceAtomicBackupAndRunBindings(patchesDir)),
            ("Packaging_MandatoryVerifyAndFailFast", () => TestPackagingMandatoryVerifyAndFailFast(repoRoot)),
            ("PreviewOverrideScope_IsolatesVanillaAndSnapshotBindings", () => TestPreviewOverrideScope(patchesDir)),
            ("LiveHarmony_RendCalculatedDamageAndMonsterAscensionPreview", () => TestLiveHarmonyFixes(patchesDir)),
            ("M3_LocOverlayPatcher_GlobalAndPreviewIsolation", () => TestLocOverlayPatcher(patchesDir)),
            ("M3_BuiltInHandlers_CompatibilityAndLiveBehavior", () => TestM3BuiltInHandlers(patchesDir)),
            ("PatchData_FullReflectionValidationAgainstRealSts2Dll", () => TestPatchDataAgainstSts2Dll(patchesDir)),
            ("P2_CustomPresetsAndCoopShareCodeDiff", () => TestCustomPresetsAndCoopDiff(patchesDir)),
            ("P2_LocalizationParityAndTerminologyLint", () => TestLocalizationParityAndTerminology(repoRoot, patchesDir)),
            ("P3_VersionRangeMatcherAndFutureGameResilience", TestVersionRangeMatcherAndResilience),
            ("P3_ClassicRemovedCardsAndPortraitTitleIsolation", () => TestP3ClassicRemovedCardsAndPortraitTitleIsolation(repoRoot, patchesDir)),
            ("V01071_HandlersAndMultiVersionTimelines", () => TestV01071HandlersAndMultiVersionTimelines(patchesDir)),
            ("V01032_HandlersAndMultiVersionTimelines", () => TestV01032HandlersAndMultiVersionTimelines(patchesDir)),
            ("HandlerBugs_GrappleBowlerTuneShotCrabsNightmare", () =>
            {
                TestGrappleTuneShotContracts();
                TestHandlerSafety(patchesDir);
                TestDoormakerHistoryAndInstall(patchesDir);
                TestStage3DoormakerAndEncounters(repoRoot, patchesDir);
            }),
            ("AddedHistoricalEntries_FullTruthVerification", () =>
            {
                TestArchivedHistoricalTruth(repoRoot, patchesDir);
                TestHistoricalCardRules(patchesDir);
                TestHistoricalRelicRules(patchesDir);
                TestHistoricalPowerRules(patchesDir);
                TestMechanicsAndVisibility(patchesDir);
            }),
            ("UiFilters_SameSnapshotForPatchAndDirection", () => TestCombinedFilter(patchesDir)),
            ("UiResources_SingleDeliveryAndStaleRequests", TestUiResourceDelivery),
            ("Doormaker_HistoryAndTransactionalInstall", () => TestDoormakerHistoryAndInstall(patchesDir)),
            ("Stage3_DoormakerBossAndLegacyEncounters", () => TestStage3DoormakerAndEncounters(repoRoot, patchesDir)),
            ("ContentAvailability_AddedContentToggles", () => TestContentAvailabilityAddedToggles(patchesDir)),
            ("Exhaustive_LocalizationAndArchiveParityGuard", () => TestExhaustiveLocalizationGuard(repoRoot, patchesDir)),
            ("Audit_ManifestTruthAndGuardrails", () => TestAuditManifestGuardrails(patchesDir)),
            ("Audit_EngineDreadPreviewAndIsolationRegressions", () => TestAuditEngineRegressions(patchesDir)),
        };
        string? filter = args.Skip(1).FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal));
        var selected = cases.Where(c => filter == null || string.Equals(c.Name, filter, StringComparison.Ordinal)).ToArray();
        if (selected.Length == 0) throw new ArgumentException($"Unknown test: {filter}");
        foreach (var test in selected) RunTest(test.Name, test.Run);
        if (args.Contains("--roundtrip"))
            foreach (var test in selected.Reverse()) RunTest(test.Name, test.Run);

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
            Exception root = ex is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : ex;
            Console.Error.WriteLine($"[FAIL] {name}: {root.GetType().Name}: {root.Message}");
            Console.Error.WriteLine(root.StackTrace);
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
        Assert(files.Length >= 5, $"Expected at least 5 patch files, found {files.Length}");

        var registry = new RollbackRegistry();
        registry.LoadFromJsonStrings(files.Select(File.ReadAllText));
        return registry;
    }

    private static void TestVersionComparer()
    {
        Assert(VersionComparer.Instance.Compare("0.103.2", "0.107.1") < 0, "0.103.2 < 0.107.1");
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
        Assert(axebot!.Snapshots.Count == 3, $"MONSTER.AXEBOT expected 3 snapshots (0.111.1, 0.107.1, 0.103.2), got {axebot.Snapshots.Count}");
        Assert(axebot.Snapshots[0].TargetVersion == "0.111.1", $"Newest target should be 0.111.1, got {axebot.Snapshots[0].TargetVersion}");
        Assert(axebot.Snapshots[1].TargetVersion == "0.107.1", $"Middle target should be 0.107.1, got {axebot.Snapshots[1].TargetVersion}");
        Assert(axebot.Snapshots[2].TargetVersion == "0.103.2", $"Oldest target should be 0.103.2, got {axebot.Snapshots[2].TargetVersion}");

        VersionSnapshot? snap111 = axebot.FindByTargetVersion("0.111.1");
        Assert(snap111?.Entry.RollbackTo.Monster?.MinInitialHp?.AddInstanceProperty == "RespawnMaxHpBonus",
            "0.111.1 Axebot snapshot should preserve RespawnMaxHpBonus");

        VersionSnapshot? snap107 = axebot.FindByTargetVersion("0.107.1");
        Assert(snap107?.Entry.RollbackTo.Monster?.IntProperties?["RespawnMaxHpBonus"].Base == 0,
            "0.107.1 Axebot snapshot should zero RespawnMaxHpBonus");

        VersionSnapshot? snap103 = axebot.FindByTargetVersion("0.103.2");
        Assert(snap103?.Entry.RollbackTo.Monster?.MinInitialHp?.Base == 40 &&
               snap103.Entry.RollbackTo.Monster?.MaxInitialHp?.Base == 44,
            "0.103.2 Axebot snapshot should restore 40-44 base HP");
    }

    private static void TestSmartPresets(string patchesDir)
    {
        RollbackRegistry reg = LoadRealRegistry(patchesDir);

        Dictionary<string, string> allNerfs = reg.BuildPresetByDirections(ChangeDirection.PlayerNerf);
        Assert(allNerfs.ContainsKey("CARD.LULLABY"), "PlayerNerf preset must include CARD.LULLABY");
        Assert(allNerfs.ContainsKey("CARD.MOTIF"), "PlayerNerf preset must include CARD.MOTIF (Uncommon -> Rare)");
        Assert(!allNerfs.ContainsKey("CARD.MELODIC_SHOT"), "Pure nerfs exclude Melodic Shot's improved upgrade.");
        Assert(allNerfs.ContainsKey("RELIC.SIGNET_RING"), "PlayerNerf preset must include RELIC.SIGNET_RING");
        Assert(allNerfs.ContainsKey("RELIC.BRILLIANT_SCARF"), "PlayerNerf preset must include RELIC.BRILLIANT_SCARF");
        Assert(allNerfs.ContainsKey("CARD.BRIGHTEST_FLAME"), "PlayerNerf preset must include CARD.BRIGHTEST_FLAME");
        Assert(allNerfs["MONSTER.AXEBOT"] == "0.107.1", "Unified PlayerNerf preset must pin Axebot to 0.107.1 (monster buff)");
        Assert(allNerfs.ContainsKey("MONSTER.TUNNELER"), "Unified PlayerNerf preset must include MONSTER.TUNNELER");
        Assert(!allNerfs.ContainsKey("CARD.UPROOT"), "PlayerNerf preset must NOT revert pure PlayerBuff CARD.UPROOT");
        Assert(!allNerfs.ContainsKey("MONSTER.AEONGLASS"), "PlayerNerf preset must NOT revert PlayerBuff MONSTER.AEONGLASS");
        Assert(!allNerfs.ContainsKey("CARD.ARCHERY"), "Pure PlayerNerf preset must NOT include MixedNeutral CARD.ARCHERY");
        Assert(!allNerfs.ContainsKey("CARD.REND"), "Pure PlayerNerf preset must NOT include MixedLeansBuff CARD.REND");
        Assert(allNerfs.ContainsKey("CARD.BANSHEES_CRY"), "Pure PlayerNerf preset must include CARD.BANSHEES_CRY");
        Assert(!allNerfs.ContainsKey("CARD.HARMONIC_SHIELD"), "Pure PlayerNerf preset must NOT include PlayerBuff CARD.HARMONIC_SHIELD");
        Assert(!allNerfs.ContainsKey("CARD.PREDATOR"), "Pure PlayerNerf preset must NOT include PlayerBuff CARD.PREDATOR");
        Assert(!allNerfs.ContainsKey("CARD.EXPECT_A_FIGHT"), "Pure PlayerNerf preset must skip CARD.EXPECT_A_FIGHT");
        Assert(!allNerfs.ContainsKey("CARD.FUEL"), "Pure PlayerNerf preset must NOT include MixedLeansNerf CARD.FUEL");

        Dictionary<string, string> nerfsAndMixed = reg.BuildPresetByDirections(ChangeDirection.PlayerNerf | ChangeDirection.MixedLeansNerf);
        Assert(nerfsAndMixed.ContainsKey("CARD.MELODIC_SHOT"), "Mixed nerfs must include Melodic Shot.");
        Assert(nerfsAndMixed.ContainsKey("CARD.FUEL"), "PlayerNerf | MixedLeansNerf preset must include MixedLeansNerf CARD.FUEL");
        Assert(nerfsAndMixed.ContainsKey("CARD.MY_SHINIES"), "PlayerNerf | MixedLeansNerf preset must include MixedLeansNerf CARD.MY_SHINIES");
        Assert(!nerfsAndMixed.ContainsKey("CARD.ARCHERY"), "PlayerNerf | MixedLeansNerf must NOT include MixedNeutral CARD.ARCHERY");
        Assert(!nerfsAndMixed.ContainsKey("CARD.TWIN_SHOT"), "PlayerNerf | MixedLeansNerf must NOT include MixedNeutral CARD.TWIN_SHOT");
        Assert(!nerfsAndMixed.ContainsKey("CARD.HEAVY_SHOT"), "PlayerNerf | MixedLeansNerf must NOT include MixedNeutral CARD.HEAVY_SHOT");
        Assert(!nerfsAndMixed.ContainsKey("CARD.TREMBLE"), "PlayerNerf | MixedLeansNerf must NOT revert MixedLeansBuff CARD.TREMBLE");
        Assert(!nerfsAndMixed.ContainsKey("CARD.EXPECT_A_FIGHT"), "PlayerNerf | MixedLeansNerf must skip CARD.EXPECT_A_FIGHT");

        Dictionary<string, string> monsterOnly = reg.BuildPresetByDirections(
            ChangeDirection.PlayerNerf,
            entityFilter: t => t.EntityKind == EntityKind.Monster);
        Assert(monsterOnly["MONSTER.AXEBOT"] == "0.107.1", "Monster-only preset must pin Axebot to 0.107.1");
        Assert(monsterOnly.ContainsKey("MONSTER.ENTOMANCER"), "Monster-only preset must include MONSTER.ENTOMANCER");
        Assert(!monsterOnly.ContainsKey("CARD.LULLABY"), "Monster-only preset must NOT include cards");

        // Verify all audited entries have the exact user-approved unified classifications
        Assert(reg.GetTimeline("CARD.BANSHEES_CRY")!.Snapshots[0].Directions == ChangeDirection.PlayerNerf, "BANSHEES_CRY must be PlayerNerf");
        Assert(reg.GetTimeline("CARD.HARMONIC_SHIELD")!.Snapshots[0].Directions == ChangeDirection.PlayerBuff, "HARMONIC_SHIELD must be PlayerBuff");
        Assert(reg.GetTimeline("CARD.PREDATOR")!.Snapshots[0].Directions == ChangeDirection.PlayerBuff, "PREDATOR must be PlayerBuff");
        Assert(reg.GetTimeline("CARD.EXPECT_A_FIGHT")!.FindByTargetVersion("0.111.1")!.Entry.PresetTargetVersion == "skip", "EXPECT_A_FIGHT must declare presetTargetVersion=skip");
        Assert(reg.GetTimeline("CARD.ARCHERY")!.Snapshots[0].Directions == ChangeDirection.MixedNeutral, "ARCHERY must be MixedNeutral");
        Assert(reg.GetTimeline("CARD.TWIN_SHOT")!.Snapshots[0].Directions == ChangeDirection.MixedNeutral, "TWIN_SHOT must be MixedNeutral");
        Assert(reg.GetTimeline("CARD.FUEL")!.Snapshots[0].Directions == ChangeDirection.MixedLeansNerf, "FUEL must be MixedLeansNerf");
        Assert(reg.GetTimeline("CARD.MY_SHINIES")!.Snapshots[0].Directions == ChangeDirection.MixedLeansNerf, "MY_SHINIES must remain MixedLeansNerf");
        Assert(reg.GetTimeline("CARD.HEAVY_SHOT")!.Snapshots[0].Directions == ChangeDirection.MixedNeutral, "HEAVY_SHOT must be MixedNeutral");
        Assert(reg.GetTimeline("CARD.CHO_BARBS")!.Snapshots[0].Directions == ChangeDirection.MixedNeutral, "CHO_BARBS must be MixedNeutral");
        Assert(reg.GetTimeline("CARD.QUIVER")!.Snapshots[0].Directions == ChangeDirection.MixedNeutral, "QUIVER must be MixedNeutral");
        Assert(reg.GetTimeline("CARD.ASTRAL_PULSE")!.Snapshots[0].Directions == ChangeDirection.MixedNeutral, "ASTRAL_PULSE must be MixedNeutral");
        Assert(reg.GetTimeline("CARD.TAUNT")!.Snapshots[0].Directions == ChangeDirection.MixedNeutral, "TAUNT must be MixedNeutral");
        Assert(reg.GetTimeline("CARD.THE_SEALED_THRONE")!.Snapshots[0].Directions == ChangeDirection.MixedLeansBuff, "THE_SEALED_THRONE must be MixedLeansBuff");
        Assert(reg.GetTimeline("CARD.TRASH_TO_TREASURE")!.Snapshots[0].Directions == ChangeDirection.MixedLeansBuff, "TRASH_TO_TREASURE must be MixedLeansBuff");
        Assert(reg.GetTimeline("CARD.TREMBLE")!.Snapshots[0].Directions == ChangeDirection.MixedLeansBuff, "TREMBLE (enemy Vulnerable 2(3)->3(4) + Exhaust) must be MixedLeansBuff");
        Assert(reg.GetTimeline("CARD.REND")!.Snapshots[0].Directions == ChangeDirection.MixedLeansBuff, "REND must be MixedLeansBuff");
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
        var reg = new RollbackRegistry();
        reg.LoadFromPatchFiles([
            new PatchFile
            {
                PatchVersion = "0.111.1",
                PreviousVersion = "0.107.1",
                Entries =
                [
                    new PatchEntry { EntityId = "CARD.REND" },
                    new PatchEntry { EntityId = "MONSTER.AXEBOT" }
                ]
            },
            new PatchFile
            {
                PatchVersion = "0.114.0",
                PreviousVersion = "0.113.0",
                Entries = [new PatchEntry { EntityId = "CARD.LULLABY" }]
            }
        ]);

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

        string code = ProfileShareCode.Encode(mapA, reg);
        Assert(code.StartsWith("STM2:", StringComparison.Ordinal), $"Unexpected share code prefix: {code}");

        bool ok = ProfileShareCode.TryDecode(code, reg, out Dictionary<string, string> decoded, out string? error);
        Assert(ok && error == null, $"Decode failed: {error}");
        Assert(decoded.Count == 3 && decoded["CARD.REND"] == "0.107.1", "Decoded selection mismatch");

        // Tamper CRC32 byte in STM2 header
        byte[] packet = System.Buffers.Text.Base64Url.DecodeFromChars(code.AsSpan(5));
        packet[4] ^= 1;
        string tampered = "STM2:" + System.Buffers.Text.Base64Url.EncodeToString(packet);
        bool badOk = ProfileShareCode.TryDecode(tampered, reg, out _, out string? badErr, out var badKind);
        Assert(!badOk && badKind == ShareCodeErrorKind.ChecksumMismatch && badErr != null && badErr.Contains("Checksum"),
            "Tampered share code must fail checksum");

        // Legacy STM1 format is no longer supported
        bool legacyOk = ProfileShareCode.TryDecode($"STM1:{fpA}:AAAA", reg, out _, out _, out var legacyKind);
        Assert(!legacyOk && legacyKind == ShareCodeErrorKind.InvalidFormat, "Legacy STM1 codes must be rejected as InvalidFormat");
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
            CompatibilityGuard.UninstallOwnerTree(harmony);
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
                    "POWER" => "MegaCrit.Sts2.Core.Models.Powers",
                    "POTION" => "MegaCrit.Sts2.Core.Models.Potions",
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
        Assert(checkedEntries >= 396, $"Expected at least 396 verified entries, got {checkedEntries}");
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
            CompatibilityGuard.UninstallOwnerTree(harmony);
        }
    }

    private static void TestM3BuiltInHandlers(string patchesDir)
    {
        RollbackRegistry reg = LoadRealRegistry(patchesDir);
        var pm = new ProfileManager(reg, () => null, _ => { }, () => false);
        var guard = new CompatibilityGuard();
        var harmony = new Harmony("yu.SpireTimeMachine.Tests.M3Handlers");

        IBalanceRollbackHandler[] handlers = PatchOrchestrator.CreateBuiltInHandlers().ToArray();

        try
        {
            // 1. Every handlerId declared in patch JSONs must have a matching registered handler
            var handlerMap = handlers.ToDictionary(h => h.HandlerId, StringComparer.OrdinalIgnoreCase);
            var referencedHandlers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (EntityTimeline tl in reg.AllTimelines)
            {
                foreach (VersionSnapshot snap in tl.Snapshots)
                {
                    string? hid = snap.Entry.RollbackTo.HandlerId;
                    if (!string.IsNullOrWhiteSpace(hid))
                    {
                        referencedHandlers.Add(hid);
                        Assert(handlerMap.TryGetValue(hid, out var handler) && handler.EntityId == tl.EntityId,
                            $"Manifest references unknown or unrelated handler '{hid}' on {tl.EntityId}");
                    }
                }
            }
            Assert(referencedHandlers.SetEquals(handlerMap.Keys), "Every registered handler must have a manifest binding");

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
                CompatibilityGuard.UninstallOwnerTree(relicCheckHarmony);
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
            CompatibilityGuard.UninstallOwnerTree(harmony);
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

    private static void TestP3ClassicRemovedCardsAndPortraitTitleIsolation(string repoRoot, string patchesDir)
    {
        const string followThroughPortrait = "res://SpireTimeMachine/assets/legacy/cards/follow_through.png";
        const string scarePortrait = "res://SpireTimeMachine/assets/legacy/cards/scare.png";
        const string rapidShotPortrait = "res://SpireTimeMachine/assets/legacy/cards/rapid_shot.png";
        const string grapplePortrait = "res://SpireTimeMachine/assets/legacy/cards/grapple.png";

        // 1. Verify packed historical portraits exist on disk and have valid PNG magic headers
        string legacyCardsDir = Path.Combine(repoRoot, "src", "SpireTimeMachine", "SpireTimeMachine", "assets", "legacy", "cards");
        foreach (string pngName in new[] { "follow_through.png", "scare.png", "rapid_shot.png", "grapple.png" })
        {
            string full = Path.Combine(legacyCardsDir, pngName);
            Assert(File.Exists(full), $"Missing extracted official portrait: {full}");
            byte[] header = new byte[8];
            using (FileStream fs = File.OpenRead(full))
            {
                int read = fs.Read(header, 0, 8);
                Assert(read == 8 && header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47,
                    $"Portrait '{pngName}' does not have a valid PNG signature");
            }
        }

        // 2. Verify built-in 3-era CARD.SIDESTEP (v0.103.2 FollowThrough -> v0.107.1 Scare -> v0.114.0 Sidestep) & CARD.TWIN_SHOT
        RollbackRegistry reg = LoadRealRegistry(patchesDir);
        var pm = new ProfileManager(reg, () => null, _ => { }, () => false);
        var guard = new CompatibilityGuard();
        var harmony = new Harmony("yu.SpireTimeMachine.Tests.P3ClassicCards");

        try
        {
            new DataCardPatcher().Install(harmony, reg, pm, guard);
            new LocOverlayPatcher().Install(harmony, reg, pm, guard);
            new CardPortraitOverlay().Install(harmony, pm, guard);

            var scareHandler = new SidestepScareV01071Handler();
            Assert(scareHandler.CheckCompatibility(out string? compatErr), $"SidestepScareV01071Handler compat failed: {compatErr}");
            scareHandler.Install(harmony, () =>
            {
                VersionSnapshot? active = pm.GetActiveSnapshot(scareHandler.EntityId);
                return active != null && string.Equals(active.TargetVersion, scareHandler.TargetVersion, StringComparison.OrdinalIgnoreCase);
            });

            var followHandler = new SidestepFollowThroughV01032Handler();
            Assert(followHandler.CheckCompatibility(out string? followCompatErr), $"SidestepFollowThroughV01032Handler compat failed: {followCompatErr}");
            followHandler.Install(harmony, () =>
            {
                VersionSnapshot? active = pm.GetActiveSnapshot(followHandler.EntityId);
                return active != null && string.Equals(active.TargetVersion, followHandler.TargetVersion, StringComparison.OrdinalIgnoreCase);
            });

            var follow991Handler = new SidestepFollowThroughV0991Handler();
            Assert(follow991Handler.CheckCompatibility(out string? follow991CompatErr), $"SidestepFollowThroughV0991Handler compat failed: {follow991CompatErr}");
            follow991Handler.Install(harmony, () =>
            {
                VersionSnapshot? active = pm.GetActiveSnapshot(follow991Handler.EntityId);
                return active != null && string.Equals(active.TargetVersion, follow991Handler.TargetVersion, StringComparison.OrdinalIgnoreCase);
            });

            var grappleHandler = new NotYetGrappleV0991Handler();
            Assert(grappleHandler.CheckCompatibility(out string? grappleCompatErr), $"NotYetGrappleV0991Handler compat failed: {grappleCompatErr}");
            grappleHandler.Install(harmony, () =>
            {
                VersionSnapshot? active = pm.GetActiveSnapshot(grappleHandler.EntityId);
                return active != null && string.Equals(active.TargetVersion, grappleHandler.TargetVersion, StringComparison.OrdinalIgnoreCase);
            });

            EntityTimeline? sidestepTl = reg.GetTimeline("CARD.SIDESTEP");
            Assert(sidestepTl != null && sidestepTl.Snapshots.Count == 3,
                $"CARD.SIDESTEP must have 3 historical snapshots (0.107.1 Scare, 0.103.2 FollowThrough, 0.99.1 FollowThrough), got {sidestepTl?.Snapshots.Count}");
            VersionSnapshot? scareSnap = sidestepTl!.FindByTargetVersion("0.107.1");
            Assert(scareSnap != null && scareSnap.Tier == RollbackTier.LegacyRemoved && scareSnap.Directions == ChangeDirection.MixedNeutral,
                "CARD.SIDESTEP 0.107.1 snapshot must have Tier=LegacyRemoved and Directions=MixedNeutral");
            VersionSnapshot? followSnap = sidestepTl.FindByTargetVersion("0.103.2");
            Assert(followSnap != null && followSnap.Tier == RollbackTier.LegacyRemoved && followSnap.Directions == ChangeDirection.MixedNeutral,
                "CARD.SIDESTEP 0.103.2 snapshot must have Tier=LegacyRemoved and Directions=MixedNeutral");
            VersionSnapshot? follow991Snap = sidestepTl.FindByTargetVersion("0.99.1");
            Assert(follow991Snap != null && follow991Snap.Tier == RollbackTier.LegacyRemoved && follow991Snap.Directions == ChangeDirection.MixedNeutral,
                "CARD.SIDESTEP 0.99.1 snapshot must have Tier=LegacyRemoved and Directions=MixedNeutral");

            // Globally activate Scare AND ensure both FollowThrough preview and vanilla preview stay 100% isolated!
            pm.SetEntityVersion("CARD.SIDESTEP", "0.107.1");

            PropertyInfo isMutableProp = typeof(AbstractModel).GetProperty("IsMutable", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;

            var followCard = (Sidestep)Activator.CreateInstance(typeof(Sidestep))!;
            var scareCard = (Sidestep)Activator.CreateInstance(typeof(Sidestep))!;
            var sidestepVan = (Sidestep)Activator.CreateInstance(typeof(Sidestep))!;
            isMutableProp.SetValue(followCard, true);
            isMutableProp.SetValue(scareCard, true);
            isMutableProp.SetValue(sidestepVan, true);
            PreviewOverrideScope.BindSnapshot(followCard, followSnap);
            PreviewOverrideScope.BindSnapshot(scareCard, scareSnap);
            PreviewOverrideScope.BindVanilla(sidestepVan);

            // FollowThrough (v0.103.2) assertions
            Assert(followCard.EnergyCost.Canonical == 1 && followCard.Rarity == CardRarity.Common &&
                   followCard.Type == CardType.Attack && followCard.TargetType == TargetType.AnyEnemy,
                $"FollowThrough v0.103.2 must be 1-cost Common Attack targeting AnyEnemy (got cost={followCard.EnergyCost.Canonical}, rarity={followCard.Rarity}, type={followCard.Type}, target={followCard.TargetType})");
            Assert(followCard.DynamicVars.Damage.BaseValue == 7m && followCard.DynamicVars["CardCount"].BaseValue == 5m,
                $"FollowThrough v0.103.2 expected Damage=7, CardCount=5, got {followCard.DynamicVars.Damage.BaseValue}/{followCard.DynamicVars["CardCount"].BaseValue}");
            Assert(!followCard.Keywords.Contains(CardKeyword.Exhaust), "FollowThrough v0.103.2 must NOT have Exhaust");
            followCard.UpgradeInternal(silent: true);
            Assert(followCard.DynamicVars.Damage.BaseValue == 9m, $"Upgraded FollowThrough v0.103.2 expected Damage=9, got {followCard.DynamicVars.Damage.BaseValue}");
            Assert(CardPortraitOverlay.ResolvePortraitResPath(followCard) == followThroughPortrait,
                "FollowThrough preview card must resolve follow_through.png portrait");
            Assert(PreviewOverrideScope.TryGetBoundLocOverride(followCard.TitleLocString, "zhs", out bool fb1, out string? fTitleZhs) && fb1 && fTitleZhs == "跟进",
                $"FollowThrough v0.103.2 zhs title expected '跟进', got '{fTitleZhs}'");
            Assert(PreviewOverrideScope.TryGetBoundLocOverride(followCard.TitleLocString, "eng", out bool fb2, out string? fTitleEng) && fb2 && fTitleEng == "Follow Through",
                $"FollowThrough v0.103.2 eng title expected 'Follow Through', got '{fTitleEng}'");

            // Scare (v0.107.1) & Vanilla Sidestep (v0.114.0) assertions
            Assert(scareCard.TargetType == TargetType.AllEnemies, $"Scare v0.107.1 TargetType expected AllEnemies, got {scareCard.TargetType}");
            Assert(sidestepVan.TargetType == TargetType.Self, $"Sidestep vanilla TargetType expected Self, got {sidestepVan.TargetType}");
            Assert(scareCard.Keywords.Contains(CardKeyword.Exhaust), "Scare v0.107.1 must have Exhaust keyword");
            Assert(!sidestepVan.Keywords.Contains(CardKeyword.Exhaust), "Sidestep vanilla must NOT have Exhaust keyword");

            scareCard.UpgradeInternal(silent: true);
            Assert(!scareCard.Keywords.Contains(CardKeyword.Exhaust), "Upgraded Scare v0.107.1 must remove Exhaust keyword");

            Assert(CardPortraitOverlay.ResolvePortraitResPath(scareCard) == scarePortrait,
                "Scare preview card must resolve scare.png portrait");
            Assert(CardPortraitOverlay.ResolvePortraitResPath(sidestepVan) == null,
                "Vanilla Sidestep preview card must NOT leak Scare portrait even when globally active");

            Assert(PreviewOverrideScope.TryGetBoundLocOverride(scareCard.TitleLocString, "zhs", out bool sb1, out string? sTitleZhs) && sb1 && sTitleZhs == "恫吓",
                $"Scare v0.107.1 zhs title expected '恫吓', got '{sTitleZhs}'");
            Assert(PreviewOverrideScope.TryGetBoundLocOverride(scareCard.TitleLocString, "eng", out bool sb2, out string? sTitleEng) && sb2 && sTitleEng == "Scare",
                $"Scare v0.107.1 eng title expected 'Scare', got '{sTitleEng}'");
            Assert(PreviewOverrideScope.TryGetBoundLocOverride(sidestepVan.TitleLocString, "zhs", out bool vb1, out string? vTitle) && vb1 && vTitle == null,
                "Vanilla Sidestep TitleLocString must stay vanilla-bound with null override");

            MethodInfo sidestepOnPlay = AccessTools.Method(typeof(Sidestep), "OnPlay", new[] { typeof(MegaCrit.Sts2.Core.GameActions.Multiplayer.PlayerChoiceContext), typeof(CardPlay) })!;
            Assert(Harmony.GetPatchInfo(sidestepOnPlay)?.Prefixes.Count >= 3, "Sidestep.OnPlay must have Scare + FollowThrough 0.103.2 + FollowThrough 0.99.1 prefixes installed");
            MethodInfo sidestepTips = AccessTools.PropertyGetter(typeof(Sidestep), "ExtraHoverTips")!;
            Assert(Harmony.GetPatchInfo(sidestepTips)?.Prefixes.Count >= 3, "Sidestep.ExtraHoverTips must have all 3 era prefixes installed");

            // 2b. Verify 4th era FollowThrough (v0.99.1): 1-cost Uncommon Attack AllEnemies 6(8) + 1(2) Weak
            var follow991Card = (Sidestep)Activator.CreateInstance(typeof(Sidestep))!;
            isMutableProp.SetValue(follow991Card, true);
            PreviewOverrideScope.BindSnapshot(follow991Card, follow991Snap);
            Assert(follow991Card.EnergyCost.Canonical == 1 && follow991Card.Rarity == CardRarity.Uncommon &&
                   follow991Card.Type == CardType.Attack && follow991Card.TargetType == TargetType.AllEnemies &&
                   follow991Card.DynamicVars.Damage.BaseValue == 6m && follow991Card.DynamicVars.Weak.BaseValue == 1m,
                "FollowThrough v0.99.1 must be 1-cost Uncommon Attack AllEnemies with Damage=6 and Weak=1");
            follow991Card.UpgradeInternal(silent: true);
            Assert(follow991Card.DynamicVars.Damage.BaseValue == 8m && follow991Card.DynamicVars.Weak.BaseValue == 2m,
                "Upgraded FollowThrough v0.99.1 must have Damage=8 and Weak=2");
            Assert(CardPortraitOverlay.ResolvePortraitResPath(follow991Card) == followThroughPortrait,
                "FollowThrough v0.99.1 must resolve follow_through.png portrait");

            // 2c. Verify CARD.NOT_YET -> Grapple (v0.99.1): 1-cost Uncommon Attack AnyEnemy 7(9) + GrapplePower 5(7) + grapple.png
            VersionSnapshot grappleSnap = reg.GetTimeline("CARD.NOT_YET")!.FindByTargetVersion("0.99.1")!;
            Assert(grappleSnap.Tier == RollbackTier.LegacyRemoved && grappleSnap.Directions == ChangeDirection.MixedNeutral,
                "CARD.NOT_YET 0.99.1 snapshot must have Tier=LegacyRemoved and Directions=MixedNeutral");
            var grappleCard = (NotYet)Activator.CreateInstance(typeof(NotYet))!;
            var notYetVan = (NotYet)Activator.CreateInstance(typeof(NotYet))!;
            isMutableProp.SetValue(grappleCard, true);
            isMutableProp.SetValue(notYetVan, true);
            PreviewOverrideScope.BindSnapshot(grappleCard, grappleSnap);
            PreviewOverrideScope.BindVanilla(notYetVan);
            Assert(grappleCard.EnergyCost.Canonical == 1 && grappleCard.Rarity == CardRarity.Uncommon &&
                   grappleCard.Type == CardType.Attack && grappleCard.TargetType == TargetType.AnyEnemy &&
                   !grappleCard.Keywords.Contains(CardKeyword.Exhaust) && grappleCard.CanBeGeneratedInCombat &&
                   grappleCard.DynamicVars.Damage.BaseValue == 7m && grappleCard.DynamicVars["GrapplePower"].BaseValue == 5m,
                "Grapple v0.99.1 must be 1-cost Uncommon non-Exhaust Attack targeting AnyEnemy with Damage=7, GrapplePower=5");
            grappleCard.UpgradeInternal(silent: true);
            Assert(grappleCard.DynamicVars.Damage.BaseValue == 9m && grappleCard.DynamicVars["GrapplePower"].BaseValue == 7m,
                "Upgraded Grapple v0.99.1 must have Damage=9, GrapplePower=7");
            Assert(CardPortraitOverlay.ResolvePortraitResPath(grappleCard) == grapplePortrait &&
                   CardPortraitOverlay.ResolvePortraitResPath(notYetVan) == null,
                "Grapple must resolve grapple.png while vanilla NotYet stays untouched");
            Assert(PreviewOverrideScope.TryGetBoundLocOverride(grappleCard.TitleLocString, "zhs", out bool gb1, out string? gTitleZhs) && gb1 && gTitleZhs == "擒拿",
                $"Grapple v0.99.1 zhs title expected '擒拿', got '{gTitleZhs}'");
            Assert(PreviewOverrideScope.TryGetBoundLocOverride(grappleCard.TitleLocString, "eng", out bool gb2, out string? gTitleEng) && gb2 && gTitleEng == "Grapple",
                $"Grapple v0.99.1 eng title expected 'Grapple', got '{gTitleEng}'");

            // 3. Verify CARD.TWIN_SHOT -> RapidShot (v0.113.0) title & portrait isolation
            VersionSnapshot rapidSnap = reg.GetTimeline("CARD.TWIN_SHOT")!.FindByTargetVersion("0.113.0")!;
            var rapidCard = (TwinShot)Activator.CreateInstance(typeof(TwinShot))!;
            var twinVan = (TwinShot)Activator.CreateInstance(typeof(TwinShot))!;
            isMutableProp.SetValue(rapidCard, true);
            isMutableProp.SetValue(twinVan, true);
            PreviewOverrideScope.BindSnapshot(rapidCard, rapidSnap);
            PreviewOverrideScope.BindVanilla(twinVan);

            Assert(CardPortraitOverlay.ResolvePortraitResPath(rapidCard) == rapidShotPortrait,
                "RapidShot preview card must resolve rapid_shot.png portrait");
            Assert(CardPortraitOverlay.ResolvePortraitResPath(twinVan) == null,
                "Vanilla TwinShot preview card must NOT resolve RapidShot portrait");
            Assert(PreviewOverrideScope.TryGetBoundLocOverride(rapidCard.TitleLocString, "zhs", out bool rb1, out string? rTitleZhs) && rb1 && rTitleZhs == "迅捷射击",
                $"RapidShot v0.113.0 zhs title expected '迅捷射击', got '{rTitleZhs}'");
            Assert(PreviewOverrideScope.TryGetBoundLocOverride(rapidCard.TitleLocString, "eng", out bool rb2, out string? rTitleEng) && rb2 && rTitleEng == "Rapid Shot",
                $"RapidShot v0.113.0 eng title expected 'Rapid Shot', got '{rTitleEng}'");
            Assert(rapidCard.Rarity == CardRarity.Uncommon && rapidCard.DynamicVars["Damage"].BaseValue == 3m && rapidCard.DynamicVars["HitCount"].BaseValue == 3m,
                "RapidShot v0.113.0 must have Uncommon rarity, 3 Damage, 3 HitCount");
            rapidCard.UpgradeInternal(silent: true);
            Assert(rapidCard.DynamicVars["HitCount"].BaseValue == 4m, "Upgraded RapidShot v0.113.0 must have HitCount=4");

            // 4. Verify MixedNeutral CARD.SIDESTEP is excluded from disadvantage presets and pinned accurately per era
            Dictionary<string, string> nerfPlusPreset = reg.BuildPresetByDirections(ChangeDirection.PlayerNerf | ChangeDirection.MixedLeansNerf);
            Assert(!nerfPlusPreset.ContainsKey("CARD.SIDESTEP"), "MixedNeutral CARD.SIDESTEP must NOT be included in Nerf+LeansNerf preset");
            Dictionary<string, string> pin107 = reg.BuildPresetPinToVersion("0.107.1");
            Assert(pin107.TryGetValue("CARD.SIDESTEP", out string? sidestepPin) && sidestepPin == "0.107.1",
                "PinToVersion('0.107.1') must revert CARD.SIDESTEP to Scare (0.107.1)");
            Dictionary<string, string> pin103 = reg.BuildPresetPinToVersion("0.103.2");
            Assert(pin103.TryGetValue("CARD.SIDESTEP", out string? followPin) && followPin == "0.103.2",
                "PinToVersion('0.103.2') must revert CARD.SIDESTEP to Follow Through (0.103.2)");

            pm.ResetAllToLatest();
        }
        finally
        {
            CompatibilityGuard.UninstallOwnerTree(harmony);
        }
    }

    private static void TestV01071HandlersAndMultiVersionTimelines(string patchesDir)
    {
        RollbackRegistry reg = LoadRealRegistry(patchesDir);
        var pm = new ProfileManager(reg, () => null, _ => { }, () => false);
        var guard = new CompatibilityGuard();
        var harmony = new Harmony("yu.SpireTimeMachine.Tests.V01071");

        IBalanceRollbackHandler[] v01071Handlers =
        {
            new BladeOfInkV01071Handler(),
            new BladeOfInkV01032Handler(),
            new HyperbeamV01071Handler(),
            new HyperbeamV01032Handler(),
            new HowlFromBeyondV01032Handler(),
            new PactsEndV01032Handler(),
            new ConflagrationV01032Handler(),
            new DrumOfBattleV01032Handler(),
            new SidestepScareV01071Handler(),
            new SidestepFollowThroughV01032Handler(),
            new ParryV01032Handler(),
            new SwordSageV01032Handler(),
            new ShatterV01032Handler(),
            new TeslaCoilV01032Handler(),
            new EntrenchV01032Handler(),
            new NeowsFuryV01032Handler(),
            new NightmareV01032Handler(),
            new GoldAxeV01032Handler(),
            new StratagemV01032Handler(),
            new TagTeamV01032Handler(),
            new AxebotV01032Handler(),
            new InfestedPrismV01111Handler(),
            new InfestedPrismV01032Handler(),
            new SkulkingColonyV01032Handler(),
            new HauntedShipV01032Handler(),
            new PunchConstructV01032Handler(),
            new FossilStalkerV01032Handler(),
            new PumpkinCandleV01032Handler(),
            new BoomingConchV01032Handler(),
            new NutritiousSoupV01032Handler(),
            new ScrollBoxesV01032Handler(),
            new InfusedCoreV01032Handler(),
            new TheBootV01032Handler(),
            new SlipperyBridgeV01032Handler(),
            new WarHistorianRepyV01032Handler(),
            // v0.103.2 -> v0.99.1 (Cards)
            new ArsenalV0991Handler(),
            new BeaconOfHopeV0991Handler(),
            new BegoneV0991Handler(),
            new BladeOfInkV0991Handler(),
            new BorrowedTimeV0991Handler(),
            new ChargeV0991Handler(),
            new CinderV0991Handler(),
            new DominateV0991Handler(),
            new ExpectAFightV0991Handler(),
            new SidestepFollowThroughV0991Handler(),
            new GlowV0991Handler(),
            new GraveWardenV0991Handler(),
            new HiddenGemV0991Handler(),
            new MementoMoriV0991Handler(),
            new NeowsFuryV0991Handler(),
            new NotYetGrappleV0991Handler(),
            new ParryV0991Handler(),
            new RocketPunchV0991Handler(),
            new SeanceV0991Handler(),
            new SpiteV0991Handler(),
            new SpoilsOfBattleV0991Handler(),
            new StokeV0991Handler(),
            new SwordSageV0991Handler(),
            // v0.103.2 -> v0.99.1 (Monsters)
            new CrusherV0991Handler(),
            new RocketV0991Handler(),
            new DecimillipedeV0991Handler(),
            new HauntedShipV0991Handler(),
            new LivingFogV0991Handler(),
            new SkulkingColonyV0991Handler(),
            new TerrorEelV0991Handler(),
            new TestSubjectV0991Handler(),
            new TheForgottenV0991Handler(),
            new AeonglassDoormakerV1032Handler(),
            new AeonglassDoormakerV0991Handler(),
            new SeapunkEncounterV0991Handler(),
            new TunnelerEncounterV0991Handler(),
            // v0.103.2 -> v0.99.1 (Relics, Ancients & Events)
            new AmethystAubergineV0991Handler(),
            new BowlerHatV0991Handler(),
            new LuckyFyshV0991Handler(),
            new OldCoinV0991Handler(),
            new TheCourierV0991Handler(),
            new PendulumV0991Handler(),
            new RegaliteV0991Handler(),
            new StoneCrackerV0991Handler(),
            new TinyMailboxV0991Handler(),
            new TriBoomerangV0991Handler(),
            new VexingPuzzleboxV0991Handler(),
            new DenseVegetationV0991Handler(),
            new EndlessConveyorV0991Handler(),
            new MorphicGroveV0991Handler(),
            new SpiritGrafterV0991Handler(),
            new WaterloggedScriptoriumV0991Handler(),
            new WhisperingHollowV0991Handler()
        };

        try
        {
            new DataCardPatcher().Install(harmony, reg, pm, guard);
            new DataMonsterPatcher().Install(harmony, reg, pm, guard);
            new DataAncientPatcher().Install(harmony, reg, pm, guard);
            new LocOverlayPatcher().Install(harmony, reg, pm, guard);

            foreach (IBalanceRollbackHandler h in v01071Handlers)
            {
                Assert(h.CheckCompatibility(out string? err), $"{h.HandlerId} failed compat: {err}");
                h.Install(harmony, () =>
                {
                    VersionSnapshot? active = pm.GetActiveSnapshot(h.EntityId);
                    return active != null && string.Equals(active.TargetVersion, h.TargetVersion, StringComparison.OrdinalIgnoreCase);
                });
            }
            Assert(guard.IncompatibleCount == 0, $"V01071 test encountered {guard.IncompatibleCount} incompatible hook(s)");

            PropertyInfo isMutableProp = typeof(AbstractModel).GetProperty("IsMutable", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;

            // 1. DataOnly cards (including undocumented AstralPulse & Juggernaut + multi-stat Fusion/TheSealedThrone/Reflect/DeathMarch)
            var astral = (AstralPulse)Activator.CreateInstance(typeof(AstralPulse))!;
            isMutableProp.SetValue(astral, true);
            PreviewOverrideScope.BindSnapshot(astral, reg.GetTimeline("CARD.ASTRAL_PULSE")!.FindByTargetVersion("0.103.2")!);
            Assert(astral.DynamicVars.Damage.BaseValue == 14m && astral.DynamicVars["HitCount"].BaseValue == 1m,
                $"AstralPulse v0.103.2 expected Damage=14, HitCount=1, got {astral.DynamicVars.Damage.BaseValue}/{astral.DynamicVars["HitCount"].BaseValue}");
            astral.UpgradeInternal(silent: true);
            Assert(astral.DynamicVars.Damage.BaseValue == 18m && astral.DynamicVars["HitCount"].BaseValue == 1m,
                $"AstralPulse+ v0.103.2 expected Damage=18, HitCount=1, got {astral.DynamicVars.Damage.BaseValue}/{astral.DynamicVars["HitCount"].BaseValue}");

            var fusion = (Fusion)Activator.CreateInstance(typeof(Fusion))!;
            isMutableProp.SetValue(fusion, true);
            PreviewOverrideScope.BindSnapshot(fusion, reg.GetTimeline("CARD.FUSION")!.FindByTargetVersion("0.103.2")!);
            Assert(fusion.EnergyCost.Canonical == 2 && !fusion.Keywords.Contains(CardKeyword.Exhaust),
                "Fusion v0.103.2 must cost 2 and remove Exhaust");
            fusion.UpgradeInternal(silent: true);
            Assert(fusion.EnergyCost.GetResolved() == 1 && fusion.EnergyCost.WasJustUpgraded,
                $"Fusion+ v0.103.2 must upgrade resolved cost to 1, got {fusion.EnergyCost.GetResolved()}");

            var throne = (TheSealedThrone)Activator.CreateInstance(typeof(TheSealedThrone))!;
            isMutableProp.SetValue(throne, true);
            PreviewOverrideScope.BindSnapshot(throne, reg.GetTimeline("CARD.THE_SEALED_THRONE")!.FindByTargetVersion("0.103.2")!);
            Assert(!throne.Keywords.Contains(CardKeyword.Innate), "TheSealedThrone v0.103.2 base must NOT be Innate");
            throne.UpgradeInternal(silent: true);
            Assert(throne.Keywords.Contains(CardKeyword.Innate), "TheSealedThrone+ v0.103.2 must add Innate");

            var jugg = (Juggernaut)Activator.CreateInstance(typeof(Juggernaut))!;
            PreviewOverrideScope.BindSnapshot(jugg, reg.GetTimeline("CARD.JUGGERNAUT")!.FindByTargetVersion("0.103.2")!);
            Assert(jugg.DynamicVars["JuggernautPower"].BaseValue == 5m, "Juggernaut v0.103.2 must expose JuggernautPower=5");

            var reflect = (Reflect)Activator.CreateInstance(typeof(Reflect))!;
            isMutableProp.SetValue(reflect, true);
            PreviewOverrideScope.BindSnapshot(reflect, reg.GetTimeline("CARD.REFLECT")!.FindByTargetVersion("0.103.2")!);
            Assert(reflect.DynamicVars.Block.BaseValue == 17m, "Reflect v0.103.2 must expose Block=17");
            reflect.UpgradeInternal(silent: true);
            Assert(reflect.DynamicVars.Block.BaseValue == 21m, "Reflect+ v0.103.2 must upgrade Block to 21");

            var deathMarch = (DeathMarch)Activator.CreateInstance(typeof(DeathMarch))!;
            isMutableProp.SetValue(deathMarch, true);
            PreviewOverrideScope.BindSnapshot(deathMarch, reg.GetTimeline("CARD.DEATH_MARCH")!.FindByTargetVersion("0.103.2")!);
            Assert(deathMarch.DynamicVars.CalculationBase.BaseValue == 8m && deathMarch.DynamicVars.ExtraDamage.BaseValue == 3m,
                "DeathMarch v0.103.2 must expose CalculationBase=8, ExtraDamage=3");
            deathMarch.UpgradeInternal(silent: true);
            Assert(deathMarch.DynamicVars.CalculationBase.BaseValue == 9m && deathMarch.DynamicVars.ExtraDamage.BaseValue == 4m,
                "DeathMarch+ v0.103.2 must upgrade to 9/+4");

            // 2. Handler Cards: Conflagration, DrumOfBattle, BladeOfInk 3-era, Shatter, TeslaCoil, Stratagem, Entrench/Nimble
            var conflag = (Conflagration)Activator.CreateInstance(typeof(Conflagration))!;
            isMutableProp.SetValue(conflag, true);
            PreviewOverrideScope.BindSnapshot(conflag, reg.GetTimeline("CARD.CONFLAGRATION")!.FindByTargetVersion("0.103.2")!);
            Assert(conflag.DynamicVars.CalculationBase.BaseValue == 8m && conflag.DynamicVars.ExtraDamage.BaseValue == 2m &&
                   conflag.DynamicVars["CalculatedDamage"].BaseValue == 8m,
                "Conflagration v0.103.2 must expose CalculationBase=8, ExtraDamage=2, CalculatedDamage=8");
            conflag.UpgradeInternal(silent: true);
            Assert(conflag.DynamicVars.CalculationBase.BaseValue == 9m && conflag.DynamicVars.ExtraDamage.BaseValue == 3m,
                "Conflagration+ v0.103.2 must upgrade to 9/+3");

            var drum = (DrumOfBattle)Activator.CreateInstance(typeof(DrumOfBattle))!;
            isMutableProp.SetValue(drum, true);
            PreviewOverrideScope.BindSnapshot(drum, reg.GetTimeline("CARD.DRUM_OF_BATTLE")!.FindByTargetVersion("0.103.2")!);
            Assert(drum.EnergyCost.Canonical == 0 && drum.Type == CardType.Power && drum.DynamicVars.Cards.BaseValue == 2m,
                $"DrumOfBattle v0.103.2 must be 0-cost Power with Cards=2 (got cost={drum.EnergyCost.Canonical}, type={drum.Type}, cards={drum.DynamicVars.Cards.BaseValue})");
            drum.UpgradeInternal(silent: true);
            Assert(drum.DynamicVars.Cards.BaseValue == 3m, "DrumOfBattle+ v0.103.2 must upgrade Cards to 3");

            // BladeOfInk 3-era Inky isolation: +2 (0.103.2) vs +1 (0.107.1) vs 0 (v0.114.0)
            pm.SetEntityVersion("CARD.BLADE_OF_INK", "0.103.2");
            var inky103 = (Inky)Activator.CreateInstance(typeof(Inky))!;
            Assert(inky103.DynamicVars.ContainsKey("Damage") && inky103.DynamicVars.Damage.BaseValue == 2m &&
                   inky103.EnchantDamageAdditive(4m, ValueProp.Move) == 2m &&
                   inky103.EnchantDamageAdditive(2m, inky103.DynamicVars.Damage.Props) == 0m,
                "Inky under BladeOfInk v0.103.2 must add +2 powered attack damage without self-doubling");
            pm.SetEntityVersion("CARD.BLADE_OF_INK", "0.107.1");
            var inky107 = (Inky)Activator.CreateInstance(typeof(Inky))!;
            Assert(inky107.DynamicVars.Damage.BaseValue == 1m && inky107.EnchantDamageAdditive(4m, ValueProp.Move) == 1m,
                "Inky under BladeOfInk v0.107.1 must add +1 powered attack damage");
            pm.ResetAllToLatest();

            var shatter = (Shatter)Activator.CreateInstance(typeof(Shatter))!;
            PreviewOverrideScope.BindSnapshot(shatter, reg.GetTimeline("CARD.SHATTER")!.FindByTargetVersion("0.103.2")!);
            Assert(shatter.DynamicVars.Damage.BaseValue == 11m && !shatter.Keywords.Contains(CardKeyword.Exhaust),
                "Shatter v0.103.2 must deal 11 damage and have no Exhaust");

            var tesla = (TeslaCoil)Activator.CreateInstance(typeof(TeslaCoil))!;
            isMutableProp.SetValue(tesla, true);
            PreviewOverrideScope.BindSnapshot(tesla, reg.GetTimeline("CARD.TESLA_COIL")!.FindByTargetVersion("0.103.2")!);
            Assert(tesla.DynamicVars.Damage.BaseValue == 3m, "TeslaCoil v0.103.2 base damage expected 3");
            tesla.UpgradeInternal(silent: true);
            Assert(tesla.DynamicVars.Damage.BaseValue == 6m, $"TeslaCoil+ v0.103.2 expected Damage=6 (+3), got {tesla.DynamicVars.Damage.BaseValue}");

            var stratagem = (Stratagem)Activator.CreateInstance(typeof(Stratagem))!;
            PreviewOverrideScope.BindSnapshot(stratagem, reg.GetTimeline("CARD.STRATAGEM")!.FindByTargetVersion("0.103.2")!);
            Assert(stratagem.MultiplayerConstraint == CardMultiplayerConstraint.SingleplayerOnly,
                "Stratagem v0.103.2 must restore SingleplayerOnly constraint");

            var entrench = (Entrench)Activator.CreateInstance(typeof(Entrench))!;
            var nimble = (Nimble)Activator.CreateInstance(typeof(Nimble))!;
            isMutableProp.SetValue(entrench, true);
            isMutableProp.SetValue(nimble, true);
            AccessTools.Property(typeof(EnchantmentModel), nameof(EnchantmentModel.Card))!.SetValue(nimble, entrench);
            AccessTools.Property(typeof(EnchantmentModel), nameof(EnchantmentModel.Amount))!.SetValue(nimble, 2);
            pm.SetEntityVersion("CARD.ENTRENCH", "0.103.2");
            Assert(nimble.EnchantBlockAdditive(10m) == 0m,
                "Nimble bound to Entrench under v0.103.2 must add 0 Block (pre-block-modifier fix)");
            pm.ResetAllToLatest();
            Assert(nimble.EnchantBlockAdditive(10m) == 2m,
                "Vanilla Nimble bound to Entrench must add +2 Block");

            // 3. Monster State Machines & Ascension Stats
            // 3a. Axebot 0.103.2: 40-44 / A8: 42-46 HP, SHARPEN_MOVE + RAND_MOVE, AxebotsNormal.HasScene=false
            var axebot = (Axebot)Activator.CreateInstance(typeof(Axebot))!;
            VersionSnapshot axe103 = reg.GetTimeline("MONSTER.AXEBOT")!.FindByTargetVersion("0.103.2")!;
            using (PreviewOverrideScope.EnterMonsterPreview(axe103, forceVanilla: false))
            using (PreviewOverrideScope.EnterAscensionSimulation(false))
            {
                Assert(axebot.MinInitialHp == 40 && axebot.MaxInitialHp == 44,
                    $"Axebot v0.103.2 base HP expected 40-44, got {axebot.MinInitialHp}-{axebot.MaxInitialHp}");
            }
            using (PreviewOverrideScope.EnterMonsterPreview(axe103, forceVanilla: false))
            using (PreviewOverrideScope.EnterAscensionSimulation(true))
            {
                Assert(axebot.MinInitialHp == 42 && axebot.MaxInitialHp == 46,
                    $"Axebot v0.103.2 A8 HP expected 42-46, got {axebot.MinInitialHp}-{axebot.MaxInitialHp}");
            }
            pm.SetEntityVersion("MONSTER.AXEBOT", "0.103.2");
            var axebotsEncounter = (AxebotsNormal)Activator.CreateInstance(typeof(AxebotsNormal))!;
            Assert(!axebotsEncounter.HasScene && axebotsEncounter.Slots.Count == 0 && Math.Abs(axebotsEncounter.GetCameraScaling() - 0.9f) < 0.001f,
                "AxebotsNormal under v0.103.2 must disable custom scene (auto-layout), clear slots, and set camera scaling 0.9f");
            MethodInfo axeGenSm = typeof(Axebot).GetMethod("GenerateMoveStateMachine", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var axeSm103 = (MonsterMoveStateMachine)axeGenSm.Invoke(axebot, null)!;
            Assert(axeSm103.States.ContainsKey("SHARPEN_MOVE") && axeSm103.States.ContainsKey("RAND_MOVE"),
                "Axebot v0.103.2 state machine must include SHARPEN_MOVE and RAND_MOVE");
            pm.ResetAllToLatest();

            // 3b. InfestedPrism 3-era (0.103.2): HP 200/215, PULSATE_MOVE has Buff+Defend (no Attack/Debuff), VitalSparkPower EnergyVar(1)
            var prism = (InfestedPrism)Activator.CreateInstance(typeof(InfestedPrism))!;
            VersionSnapshot prism103 = reg.GetTimeline("MONSTER.INFESTED_PRISM")!.FindByTargetVersion("0.103.2")!;
            using (PreviewOverrideScope.EnterMonsterPreview(prism103, forceVanilla: false))
            using (PreviewOverrideScope.EnterAscensionSimulation(true))
            {
                Assert(prism.MinInitialHp == 215 && prism.MaxInitialHp == 215,
                    $"InfestedPrism v0.103.2 A8 HP expected 215, got {prism.MinInitialHp}");
            }
            pm.SetEntityVersion("MONSTER.INFESTED_PRISM", "0.103.2");
            MethodInfo prismGenSm = typeof(InfestedPrism).GetMethod("GenerateMoveStateMachine", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var prismSm103 = (MonsterMoveStateMachine)prismGenSm.Invoke(prism, null)!;
            var pulsate103 = (MoveState)prismSm103.States["PULSATE_MOVE"];
            Assert(prismSm103.States.ContainsKey("RADIATE_MOVE") &&
                   pulsate103.Intents.OfType<BuffIntent>().Any() &&
                   pulsate103.Intents.OfType<DefendIntent>().Any() &&
                   !pulsate103.Intents.OfType<SingleAttackIntent>().Any() &&
                   !pulsate103.Intents.OfType<DebuffIntent>().Any(),
                "InfestedPrism v0.103.2 PULSATE_MOVE must have Buff+Defend with NO Attack and NO Debuff");
            var vitalSpark = (VitalSparkPower)Activator.CreateInstance(typeof(VitalSparkPower))!;
            Assert(vitalSpark.DynamicVars.ContainsKey("Energy") && vitalSpark.DynamicVars.Energy.BaseValue == 1m,
                "VitalSparkPower under InfestedPrism v0.103.2 must expose EnergyVar(1)");
            pm.ResetAllToLatest();

            // 3c. SkulkingColony, HauntedShip, PunchConstruct state machines
            pm.SetEntityVersion("MONSTER.SKULKING_COLONY", "0.103.2");
            var colony = (SkulkingColony)Activator.CreateInstance(typeof(SkulkingColony))!;
            var colonySm = (MonsterMoveStateMachine)typeof(SkulkingColony).GetMethod("GenerateMoveStateMachine", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(colony, null)!;
            var zoom103 = (MoveState)colonySm.States["ZOOM_MOVE"];
            Assert(colonySm.States.ContainsKey("SMASH_MOVE") &&
                   zoom103.Intents.OfType<SingleAttackIntent>().Any() &&
                   zoom103.Intents.OfType<DefendIntent>().Any(),
                "SkulkingColony v0.103.2 must restore SMASH_MOVE and Attack+Defend ZOOM_MOVE");

            pm.SetEntityVersion("MONSTER.HAUNTED_SHIP", "0.103.2");
            var ship = (HauntedShip)Activator.CreateInstance(typeof(HauntedShip))!;
            var shipSm = (MonsterMoveStateMachine)typeof(HauntedShip).GetMethod("GenerateMoveStateMachine", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(ship, null)!;
            var haunt103 = (MoveState)shipSm.States["HAUNT_MOVE"];
            Assert(shipSm.States.ContainsKey("RAMMING_SPEED_MOVE") && shipSm.States.ContainsKey("RAND") &&
                   haunt103.Intents.OfType<StatusIntent>().Any() && !haunt103.Intents.OfType<DebuffIntent>().Any(),
                "HauntedShip v0.103.2 must restore RAMMING_SPEED_MOVE, RAND branch, and Status-only HAUNT_MOVE");

            pm.SetEntityVersion("MONSTER.PUNCH_CONSTRUCT", "0.103.2");
            var punch = (PunchConstruct)Activator.CreateInstance(typeof(PunchConstruct))!;
            var punchSm = (MonsterMoveStateMachine)typeof(PunchConstruct).GetMethod("GenerateMoveStateMachine", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(punch, null)!;
            var readyMove = (MoveState)punchSm.States["READY_MOVE"];
            Assert(readyMove.FollowUpState?.Id == "STRONG_PUNCH_MOVE",
                $"PunchConstruct v0.103.2 READY_MOVE must transition to STRONG_PUNCH_MOVE, got '{readyMove.FollowUpState?.Id}'");
            pm.ResetAllToLatest();

            // 3d. DataOnly monsters: Vantom, WaterfallGiant, SoulFysh, ScrollOfBiting
            const BindingFlags monsterPropFlags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            var vantom = (Vantom)Activator.CreateInstance(typeof(Vantom))!;
            VersionSnapshot vantom103 = reg.GetTimeline("MONSTER.VANTOM")!.FindByTargetVersion("0.103.2")!;
            PropertyInfo slipperyProp = typeof(Vantom).GetProperty("SlipperyAmt", monsterPropFlags)!;
            PropertyInfo dismemberProp = typeof(Vantom).GetProperty("DismemberDamage", monsterPropFlags)!;
            using (PreviewOverrideScope.EnterMonsterPreview(vantom103, forceVanilla: false))
            using (PreviewOverrideScope.EnterAscensionSimulation(true))
            {
                Assert((int)slipperyProp.GetValue(vantom)! == 9 && (int)dismemberProp.GetValue(vantom)! == 30,
                    $"Vantom v0.103.2 A9 expected Slippery=9, Dismember=30, got {slipperyProp.GetValue(vantom)}/{dismemberProp.GetValue(vantom)}");
            }

            var soulFysh = (SoulFysh)Activator.CreateInstance(typeof(SoulFysh))!;
            VersionSnapshot fysh103 = reg.GetTimeline("MONSTER.SOUL_FYSH")!.FindByTargetVersion("0.103.2")!;
            PropertyInfo screamProp = typeof(SoulFysh).GetProperty("ScreamDamage", monsterPropFlags)!;
            using (PreviewOverrideScope.EnterMonsterPreview(fysh103, forceVanilla: false))
            using (PreviewOverrideScope.EnterAscensionSimulation(false))
            {
                Assert((int)screamProp.GetValue(soulFysh)! == 11,
                    $"SoulFysh v0.103.2 base ScreamDamage expected 11, got {screamProp.GetValue(soulFysh)}");
            }

            // 4. Relics & Enchantments: PumpkinCandle, BoomingConch, NutritiousSoup/TezcatarasEmber, InfusedCore
            var candle = (PumpkinCandle)Activator.CreateInstance(typeof(PumpkinCandle))!;
            PreviewOverrideScope.BindSnapshot(candle, reg.GetTimeline("RELIC.PUMPKIN_CANDLE")!.FindByTargetVersion("0.103.2")!);
            Assert(!candle.ShowCounter && candle.DynamicVars.Energy.BaseValue == 1m,
                "PumpkinCandle v0.103.2 must hide counter and expose EnergyVar(1)");

            var conch = (BoomingConch)Activator.CreateInstance(typeof(BoomingConch))!;
            PreviewOverrideScope.BindSnapshot(conch, reg.GetTimeline("RELIC.BOOMING_CONCH")!.FindByTargetVersion("0.103.2")!);
            Assert(conch.DynamicVars.Cards.BaseValue == 2m && !conch.DynamicVars.ContainsKey("Energy"),
                "BoomingConch v0.103.2 must expose CardsVar(2) without EnergyVar");

            var soup103 = (NutritiousSoup)Activator.CreateInstance(typeof(NutritiousSoup))!;
            PreviewOverrideScope.BindSnapshot(soup103, reg.GetTimeline("RELIC.NUTRITIOUS_SOUP")!.FindByTargetVersion("0.103.2")!);
            using (PreviewOverrideScope.EnterPreviewContextFor(soup103))
            {
                var ember103 = (TezcatarasEmber)Activator.CreateInstance(typeof(TezcatarasEmber))!;
                Assert(ember103.EnchantDamageAdditive(6m, ValueProp.Move) == 0m && !ember103.DynamicVars.ContainsKey("Damage"),
                    "TezcatarasEmber under NutritiousSoup v0.103.2 preview must add 0 damage and drop DamageVar");
            }
            var emberVan = (TezcatarasEmber)Activator.CreateInstance(typeof(TezcatarasEmber))!;
            Assert(emberVan.EnchantDamageAdditive(6m, ValueProp.Move) == 3m,
                "Vanilla TezcatarasEmber must add +3 damage");

            var core103 = (InfusedCore)Activator.CreateInstance(typeof(InfusedCore))!;
            PreviewOverrideScope.BindSnapshot(core103, reg.GetTimeline("RELIC.INFUSED_CORE")!.FindByTargetVersion("0.103.2")!);
            Assert(core103.DynamicVars["Lightning"].BaseValue == 3m && !core103.DynamicVars.ContainsKey("Damage"),
                "InfusedCore v0.103.2 must expose Lightning=3 without DamageVar");
            pm.SetEntityVersion("RELIC.INFUSED_CORE", "0.103.2");
            Assert(core103.ModifyOrbValue(null!, 5m) == 5m,
                "InfusedCore v0.103.2 ModifyOrbValue must leave orb value unchanged");
            pm.ResetAllToLatest();

            // 5. Smart Preset Multi-Version Verification (Double-Nerf, Buff-then-Nerf, MixedLeansNerf, MixedNeutral)
            Dictionary<string, string> pureNerfs = reg.BuildPresetByDirections(ChangeDirection.PlayerNerf);
            Assert(pureNerfs.TryGetValue("CARD.MINION_SACRIFICE", out string? msPin) && msPin == "0.103.2",
                $"Double-nerf CARD.MINION_SACRIFICE must pin to 0.103.2, got '{msPin}'");
            Assert(pureNerfs.TryGetValue("CARD.BLADE_OF_INK", out string? boiPin) && boiPin == "0.103.2",
                $"Double-nerf CARD.BLADE_OF_INK must pin to 0.103.2, got '{boiPin}'");
            Assert(pureNerfs.TryGetValue("MONSTER.SOUL_FYSH", out string? sfPin) && sfPin == "0.103.2",
                $"Double-nerf MONSTER.SOUL_FYSH must pin to 0.103.2, got '{sfPin}'");
            Assert(pureNerfs.TryGetValue("CARD.SHATTER", out string? shPin) && shPin == "0.107.1",
                $"Buff-then-Nerf CARD.SHATTER must stop at peak 0.107.1, got '{shPin}'");
            Assert(pureNerfs.TryGetValue("MONSTER.AXEBOT", out string? axPin) && axPin == "0.107.1",
                $"Neutral-Nerf-Neutral MONSTER.AXEBOT must still pin to 0.107.1, got '{axPin}'");
            Assert(!pureNerfs.ContainsKey("MONSTER.HAUNTED_SHIP"),
                "Pure PlayerNerf must NOT include MixedLeansNerf MONSTER.HAUNTED_SHIP");
            Assert(!pureNerfs.ContainsKey("MONSTER.SCROLL_OF_BITING") &&
                   !pureNerfs.ContainsKey("MONSTER.OWL_MAGISTRATE") &&
                   !pureNerfs.ContainsKey("MONSTER.SLIMED_BERSERKER"),
                "User-confirmed MixedNeutral HP curve monsters must NOT be in PlayerNerf preset");

            Dictionary<string, string> nerfAndLeans = reg.BuildPresetByDirections(ChangeDirection.PlayerNerf | ChangeDirection.MixedLeansNerf);
            Assert(nerfAndLeans.TryGetValue("MONSTER.HAUNTED_SHIP", out string? hsPin) && hsPin == "0.103.2",
                $"PlayerNerf | MixedLeansNerf must pin MONSTER.HAUNTED_SHIP to 0.103.2, got '{hsPin}'");
        }
        finally
        {
            CompatibilityGuard.UninstallOwnerTree(harmony);
        }
    }

    private static void TestV01032HandlersAndMultiVersionTimelines(string patchesDir)
    {
        RollbackRegistry reg = LoadRealRegistry(patchesDir);
        var pm = new ProfileManager(reg, () => null, _ => { }, () => false);
        var guard = new CompatibilityGuard();
        var harmony = new Harmony("yu.SpireTimeMachine.Tests.V01032");

        IBalanceRollbackHandler[] handlers =
        {
            // Multi-era coexisting handlers
            new BladeOfInkV01071Handler(),
            new BladeOfInkV01032Handler(),
            new BladeOfInkV0991Handler(),
            new ExpectAFightV01111Handler(),
            new ExpectAFightV01071Handler(),
            new ExpectAFightV0991Handler(),
            new MementoMoriV01111Handler(),
            new MementoMoriV0991Handler(),
            new SidestepScareV01071Handler(),
            new SidestepFollowThroughV01032Handler(),
            new SidestepFollowThroughV0991Handler(),
            new ParryV01032Handler(),
            new ParryV0991Handler(),
            new SwordSageV01032Handler(),
            new SwordSageV0991Handler(),
            new RocketPunchV01071Handler(),
            new RocketPunchV0991Handler(),
            new NeowsFuryV01032Handler(),
            new NeowsFuryV0991Handler(),
            new RegaliteV01071Handler(),
            new RegaliteV0991Handler(),
            new HauntedShipV01032Handler(),
            new HauntedShipV0991Handler(),
            new SkulkingColonyV01032Handler(),
            new SkulkingColonyV0991Handler(),
            // Remaining v0.99.1 handlers
            new ArsenalV0991Handler(),
            new BeaconOfHopeV0991Handler(),
            new BegoneV0991Handler(),
            new BorrowedTimeV0991Handler(),
            new ChargeV0991Handler(),
            new CinderV0991Handler(),
            new DominateV0991Handler(),
            new GlowV0991Handler(),
            new GraveWardenV0991Handler(),
            new HiddenGemV0991Handler(),
            new NotYetGrappleV0991Handler(),
            new SeanceV0991Handler(),
            new SpiteV0991Handler(),
            new SpoilsOfBattleV0991Handler(),
            new StokeV0991Handler(),
            new CrusherV0991Handler(),
            new RocketV0991Handler(),
            new DecimillipedeV0991Handler(),
            new LivingFogV0991Handler(),
            new TerrorEelV0991Handler(),
            new TestSubjectV0991Handler(),
            new TheForgottenV0991Handler(),
            new AeonglassDoormakerV1032Handler(),
            new AeonglassDoormakerV0991Handler(),
            new SeapunkEncounterV0991Handler(),
            new TunnelerEncounterV0991Handler(),
            new AmethystAubergineV0991Handler(),
            new BowlerHatV0991Handler(),
            new LuckyFyshV0991Handler(),
            new OldCoinV0991Handler(),
            new TheCourierV0991Handler(),
            new PendulumV0991Handler(),
            new StoneCrackerV0991Handler(),
            new TinyMailboxV0991Handler(),
            new TriBoomerangV0991Handler(),
            new VexingPuzzleboxV0991Handler(),
            new DenseVegetationV0991Handler(),
            new EndlessConveyorV0991Handler(),
            new MorphicGroveV0991Handler(),
            new SpiritGrafterV0991Handler(),
            new WaterloggedScriptoriumV0991Handler(),
            new WhisperingHollowV0991Handler()
        };

        try
        {
            new DataCardPatcher().Install(harmony, reg, pm, guard);
            new DataMonsterPatcher().Install(harmony, reg, pm, guard);
            new DataAncientPatcher().Install(harmony, reg, pm, guard);
            new LocOverlayPatcher().Install(harmony, reg, pm, guard);

            foreach (IBalanceRollbackHandler h in handlers)
            {
                Assert(h.CheckCompatibility(out string? err), $"{h.HandlerId} failed compat: {err}");
                h.Install(harmony, () =>
                {
                    VersionSnapshot? active = pm.GetActiveSnapshot(h.EntityId);
                    return active != null && string.Equals(active.TargetVersion, h.TargetVersion, StringComparison.OrdinalIgnoreCase);
                });
            }
            Assert(guard.IncompatibleCount == 0, $"V01032 test encountered {guard.IncompatibleCount} incompatible hook(s)");

            PropertyInfo isMutableProp = typeof(AbstractModel).GetProperty("IsMutable", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;

            // 1. Representative DataOnly cards from v0.103.2.json
            var acro = (Acrobatics)Activator.CreateInstance(typeof(Acrobatics))!;
            PreviewOverrideScope.BindSnapshot(acro, reg.GetTimeline("CARD.ACROBATICS")!.FindByTargetVersion("0.99.1")!);
            Assert(acro.Rarity == CardRarity.Common, $"Acrobatics v0.99.1 expected Common, got {acro.Rarity}");

            var celMight = (CelestialMight)Activator.CreateInstance(typeof(CelestialMight))!;
            isMutableProp.SetValue(celMight, true);
            PreviewOverrideScope.BindSnapshot(celMight, reg.GetTimeline("CARD.CELESTIAL_MIGHT")!.FindByTargetVersion("0.99.1")!);
            Assert(celMight.DynamicVars.Damage.BaseValue == 6m, "CelestialMight v0.99.1 expected Damage=6");
            celMight.UpgradeInternal(silent: true);
            Assert(celMight.DynamicVars.Damage.BaseValue == 8m, "CelestialMight+ v0.99.1 expected Damage=8");

            var guiding = (GuidingStar)Activator.CreateInstance(typeof(GuidingStar))!;
            PreviewOverrideScope.BindSnapshot(guiding, reg.GetTimeline("CARD.GUIDING_STAR")!.FindByTargetVersion("0.99.1")!);
            Assert(guiding.CanonicalStarCost == 2, $"GuidingStar v0.99.1 expected StarCost=2, got {guiding.CanonicalStarCost}");

            var prod = (Production)Activator.CreateInstance(typeof(Production))!;
            isMutableProp.SetValue(prod, true);
            PreviewOverrideScope.BindSnapshot(prod, reg.GetTimeline("CARD.PRODUCTION")!.FindByTargetVersion("0.99.1")!);
            Assert(prod.EnergyCost.Canonical == 0 && prod.Keywords.Contains(CardKeyword.Exhaust),
                "Production v0.99.1 must cost 0 and have Exhaust");

            // 2. Handler Cards & 4-Era Timelines
            var begone = (Begone)Activator.CreateInstance(typeof(Begone))!;
            isMutableProp.SetValue(begone, true);
            PreviewOverrideScope.BindSnapshot(begone, reg.GetTimeline("CARD.BEGONE")!.FindByTargetVersion("0.99.1")!);
            Assert(begone.Type == CardType.Attack && begone.TargetType == TargetType.AnyEnemy && begone.DynamicVars.Damage.BaseValue == 4m,
                "Begone v0.99.1 must be Attack AnyEnemy with Damage=4");
            begone.UpgradeInternal(silent: true);
            Assert(begone.DynamicVars.Damage.BaseValue == 5m, "Begone+ v0.99.1 must upgrade Damage to 5");

            var blade991 = (BladeOfInk)Activator.CreateInstance(typeof(BladeOfInk))!;
            isMutableProp.SetValue(blade991, true);
            PreviewOverrideScope.BindSnapshot(blade991, reg.GetTimeline("CARD.BLADE_OF_INK")!.FindByTargetVersion("0.99.1")!);
            Assert(blade991.DynamicVars.Strength.BaseValue == 2m && !blade991.DynamicVars.ContainsKey("Cards"),
                "BladeOfInk v0.99.1 must expose Strength=2 without Cards");
            blade991.UpgradeInternal(silent: true);
            Assert(blade991.DynamicVars.Strength.BaseValue == 3m, "BladeOfInk+ v0.99.1 must upgrade Strength to 3");

            var borrowed = (BorrowedTime)Activator.CreateInstance(typeof(BorrowedTime))!;
            isMutableProp.SetValue(borrowed, true);
            PreviewOverrideScope.BindSnapshot(borrowed, reg.GetTimeline("CARD.BORROWED_TIME")!.FindByTargetVersion("0.99.1")!);
            Assert(borrowed.EnergyCost.Canonical == 0 && borrowed.DynamicVars.Doom.BaseValue == 3m && borrowed.DynamicVars.Energy.BaseValue == 1m,
                "BorrowedTime v0.99.1 must cost 0 with Doom=3, Energy=1");
            borrowed.UpgradeInternal(silent: true);
            Assert(borrowed.DynamicVars.Energy.BaseValue == 2m, "BorrowedTime+ v0.99.1 must upgrade Energy to 2");

            var dominate = (Dominate)Activator.CreateInstance(typeof(Dominate))!;
            isMutableProp.SetValue(dominate, true);
            PreviewOverrideScope.BindSnapshot(dominate, reg.GetTimeline("CARD.DOMINATE")!.FindByTargetVersion("0.99.1")!);
            Assert(dominate.Rarity == CardRarity.Uncommon && !dominate.DynamicVars.ContainsKey("VulnerablePower"),
                "Dominate v0.99.1 must be Uncommon without VulnerablePower");
            dominate.UpgradeInternal(silent: true);
            Assert(!dominate.Keywords.Contains(CardKeyword.Exhaust), "Dominate+ v0.99.1 must remove Exhaust");

            var expect991 = (ExpectAFight)Activator.CreateInstance(typeof(ExpectAFight))!;
            PreviewOverrideScope.BindSnapshot(expect991, reg.GetTimeline("CARD.EXPECT_A_FIGHT")!.FindByTargetVersion("0.99.1")!);
            Assert(expect991.EnergyCost.Canonical == 2 && !expect991.GainsBlock && expect991.DynamicVars.ContainsKey("CalculatedEnergy"),
                "ExpectAFight v0.99.1 must cost 2, disable GainsBlock, and expose CalculatedEnergy");

            var memento991 = (MementoMori)Activator.CreateInstance(typeof(MementoMori))!;
            PreviewOverrideScope.BindSnapshot(memento991, reg.GetTimeline("CARD.MEMENTO_MORI")!.FindByTargetVersion("0.99.1")!);
            Assert(memento991.EnergyCost.Canonical == 1 && memento991.TargetType == TargetType.AnyEnemy &&
                   !memento991.Keywords.Contains(CardKeyword.Sly) && memento991.DynamicVars.CalculationBase.BaseValue == 8m,
                "MementoMori v0.99.1 must cost 1, target AnyEnemy, drop Sly, CalculationBase=8");

            var spite = (Spite)Activator.CreateInstance(typeof(Spite))!;
            isMutableProp.SetValue(spite, true);
            PreviewOverrideScope.BindSnapshot(spite, reg.GetTimeline("CARD.SPITE")!.FindByTargetVersion("0.99.1")!);
            Assert(spite.DynamicVars.Damage.BaseValue == 6m && spite.DynamicVars.Cards.BaseValue == 1m,
                "Spite v0.99.1 must expose Damage=6 and Cards=1");
            spite.UpgradeInternal(silent: true);
            Assert(spite.DynamicVars.Damage.BaseValue == 9m, "Spite+ v0.99.1 must upgrade Damage to 9");

            var spoils = (SpoilsOfBattle)Activator.CreateInstance(typeof(SpoilsOfBattle))!;
            isMutableProp.SetValue(spoils, true);
            PreviewOverrideScope.BindSnapshot(spoils, reg.GetTimeline("CARD.SPOILS_OF_BATTLE")!.FindByTargetVersion("0.99.1")!);
            Assert(spoils.DynamicVars.Forge.BaseValue == 10m && !spoils.DynamicVars.ContainsKey("Cards"),
                "SpoilsOfBattle v0.99.1 must expose Forge=10 without Cards");
            spoils.UpgradeInternal(silent: true);
            Assert(spoils.DynamicVars.Forge.BaseValue == 15m, "SpoilsOfBattle+ v0.99.1 must upgrade Forge to 15");

            var stoke = (Stoke)Activator.CreateInstance(typeof(Stoke))!;
            isMutableProp.SetValue(stoke, true);
            PreviewOverrideScope.BindSnapshot(stoke, reg.GetTimeline("CARD.STOKE")!.FindByTargetVersion("0.99.1")!);
            Assert(stoke.Keywords.Contains(CardKeyword.Exhaust), "Stoke v0.99.1 must have Exhaust");
            stoke.UpgradeInternal(silent: true);
            Assert(stoke.EnergyCost.GetResolved() == 0, "Stoke+ v0.99.1 must upgrade resolved cost to 0");

            var hiddenGem = (HiddenGem)Activator.CreateInstance(typeof(HiddenGem))!;
            PreviewOverrideScope.BindSnapshot(hiddenGem, reg.GetTimeline("CARD.HIDDEN_GEM")!.FindByTargetVersion("0.99.1")!);
            Assert(hiddenGem.CanBeGeneratedInCombat, "HiddenGem v0.99.1 must allow combat generation");

            pm.SetEntityVersion("CARD.BEACON_OF_HOPE", "0.99.1");
            var beaconPower = (BeaconOfHopePower)Activator.CreateInstance(typeof(BeaconOfHopePower))!;
            Assert(beaconPower.StackType == PowerStackType.Counter, "BeaconOfHopePower v0.99.1 must use Counter stack type");
            pm.ResetAllToLatest();

            // 3. Relics & Instinct Enchantment (live handler hooks + DataRelicPatcher manifest specs)
            var aubergine = (AmethystAubergine)Activator.CreateInstance(typeof(AmethystAubergine))!;
            var aubergineVan = (AmethystAubergine)Activator.CreateInstance(typeof(AmethystAubergine))!;
            VersionSnapshot aubSnap = reg.GetTimeline("RELIC.AMETHYST_AUBERGINE")!.FindByTargetVersion("0.99.1")!;
            PreviewOverrideScope.BindSnapshot(aubergine, aubSnap);
            PreviewOverrideScope.BindVanilla(aubergineVan);
            Assert(aubergine.IsAllowedInShops && !aubergineVan.IsAllowedInShops && aubSnap.Entry.RollbackTo.Relic?.CanonicalVars?["Gold"] == 10m,
                "AmethystAubergine v0.99.1 must allow Shops (handler) with Gold=10 (manifest) while vanilla blocks Shops");

            var courier = (TheCourier)Activator.CreateInstance(typeof(TheCourier))!;
            PreviewOverrideScope.BindSnapshot(courier, reg.GetTimeline("RELIC.THE_COURIER")!.FindByTargetVersion("0.99.1")!);
            Assert(courier.IsAllowedInShops, "TheCourier v0.99.1 must allow Shops");

            var pendulum = (Pendulum)Activator.CreateInstance(typeof(Pendulum))!;
            PreviewOverrideScope.BindSnapshot(pendulum, reg.GetTimeline("RELIC.PENDULUM")!.FindByTargetVersion("0.99.1")!);
            Assert(!pendulum.ShowCounter && !pendulum.DynamicVars.ContainsKey("Turns"),
                "Pendulum v0.99.1 must hide counter and drop Turns var");

            VersionSnapshot mailboxSnap = reg.GetTimeline("RELIC.TINY_MAILBOX")!.FindByTargetVersion("0.99.1")!;
            Assert(mailboxSnap.Entry.RollbackTo.Relic?.Rarity == "Common", "TinyMailbox v0.99.1 manifest must set Common rarity");
            VersionSnapshot bowlerSnap = reg.GetTimeline("RELIC.BOWLER_HAT")!.FindByTargetVersion("0.99.1")!;
            Assert(bowlerSnap.Entry.RollbackTo.HandlerId == "RELIC.BOWLER_HAT@0.99.1" &&
                bowlerSnap.Entry.RollbackTo.Relic?.CanonicalVars?.ContainsKey("GoldIncrease") != true,
                "BowlerHat v0.99.1 must deliver its bonus through the independent gold event");
            VersionSnapshot crackerSnap = reg.GetTimeline("RELIC.STONE_CRACKER")!.FindByTargetVersion("0.99.1")!;
            Assert(crackerSnap.Entry.RollbackTo.Relic?.CanonicalVars?["Cards"] == 3m, "StoneCracker v0.99.1 manifest must set Cards=3");

            var boomerang = (TriBoomerang)Activator.CreateInstance(typeof(TriBoomerang))!;
            PreviewOverrideScope.BindSnapshot(boomerang, reg.GetTimeline("RELIC.TRI_BOOMERANG")!.FindByTargetVersion("0.99.1")!);
            using (PreviewOverrideScope.EnterPreviewContextFor(boomerang))
            {
                var instinct991 = (Instinct)Activator.CreateInstance(typeof(Instinct))!;
                Assert(instinct991.EnchantDamageMultiplicative(10m, ValueProp.Move) == 1m,
                    "Instinct under TriBoomerang v0.99.1 preview must NOT double attack damage");
            }
            var instinctVan = (Instinct)Activator.CreateInstance(typeof(Instinct))!;
            Assert(instinctVan.EnchantDamageMultiplicative(10m, ValueProp.Move) == 2m,
                "Vanilla Instinct must double powered attack damage");

            // 4. Monsters: Crusher/CrabRage, Decimillipede (all 3 segments!), HauntedShip 3-era, SkulkingColony 3-era, TestSubject, TheForgotten
            pm.SetEntityVersion("MONSTER.CRUSHER", "0.99.1");
            var crabRage = (CrabRagePower)Activator.CreateInstance(typeof(CrabRagePower))!;
            Assert(crabRage.DynamicVars.Strength.BaseValue == 6m,
                $"Ownerless CrabRagePower must retain canonical Strength=6, got {crabRage.DynamicVars.Strength.BaseValue}");
            pm.ResetAllToLatest();

            pm.SetEntityVersion("MONSTER.DECIMILLIPEDE_SEGMENT_FRONT", "0.99.1");
            var segFront = (DecimillipedeSegmentFront)Activator.CreateInstance(typeof(DecimillipedeSegmentFront))!;
            var segMid = (DecimillipedeSegmentMiddle)Activator.CreateInstance(typeof(DecimillipedeSegmentMiddle))!;
            var segBack = (DecimillipedeSegmentBack)Activator.CreateInstance(typeof(DecimillipedeSegmentBack))!;
            using (PreviewOverrideScope.EnterAscensionSimulation(false))
            {
                Assert(segFront.MinInitialHp == 42 && segFront.MaxInitialHp == 48 &&
                       segMid.MinInitialHp == 42 && segMid.MaxInitialHp == 48 &&
                       segBack.MinInitialHp == 42 && segBack.MaxInitialHp == 48,
                    "All 3 Decimillipede segments under v0.99.1 must roll back to 42-48 base HP");
            }
            using (PreviewOverrideScope.EnterAscensionSimulation(true))
            {
                Assert(segFront.MinInitialHp == 48 && segFront.MaxInitialHp == 56 &&
                       segMid.MinInitialHp == 48 && segBack.MaxInitialHp == 56,
                    "All 3 Decimillipede segments under v0.99.1 must roll back to 48-56 A8 HP");
            }
            pm.ResetAllToLatest();

            pm.SetEntityVersion("MONSTER.HAUNTED_SHIP", "0.99.1");
            var ship = (HauntedShip)Activator.CreateInstance(typeof(HauntedShip))!;
            var shipSm991 = (MonsterMoveStateMachine)typeof(HauntedShip).GetMethod("GenerateMoveStateMachine", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(ship, null)!;
            var ram991 = (MoveState)shipSm991.States["RAMMING_SPEED_MOVE"];
            var haunt991 = (MoveState)shipSm991.States["HAUNT_MOVE"];
            Assert(shipSm991.StateLog.Count > 0 && shipSm991.StateLog[0].Id == "RAMMING_SPEED_MOVE" &&
                   ram991.Intents.OfType<StatusIntent>().Any() &&
                   haunt991.Intents.OfType<DebuffIntent>().Any() && !haunt991.Intents.OfType<StatusIntent>().Any(),
                "HauntedShip v0.99.1 must open with Status RAMMING_SPEED_MOVE and Debuff-only HAUNT_MOVE");

            pm.SetEntityVersion("MONSTER.SKULKING_COLONY", "0.99.1");
            var colony = (SkulkingColony)Activator.CreateInstance(typeof(SkulkingColony))!;
            var colonySm991 = (MonsterMoveStateMachine)typeof(SkulkingColony).GetMethod("GenerateMoveStateMachine", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(colony, null)!;
            Assert(colonySm991.States.ContainsKey("SUPER_CRAB_MOVE") &&
                   ((MoveState)colonySm991.States["SMASH_MOVE"]).Intents.OfType<StatusIntent>().Any() &&
                   ((MoveState)colonySm991.States["INERTIA_MOVE"]).Intents.OfType<DefendIntent>().Any(),
                "SkulkingColony v0.99.1 must restore SUPER_CRAB_MOVE, Status SMASH_MOVE, and Defend+Buff INERTIA_MOVE");

            pm.SetEntityVersion("MONSTER.TEST_SUBJECT", "0.99.1");
            var subject = (TestSubject)Activator.CreateInstance(typeof(TestSubject))!;
            var subjectSm991 = (MonsterMoveStateMachine)typeof(TestSubject).GetMethod("GenerateMoveStateMachine", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(subject, null)!;
            Assert(subjectSm991.States.ContainsKey("POUNCE_MOVE") &&
                   ((MoveState)subjectSm991.States["MULTI_CLAW_MOVE"]).FollowUpState?.Id == "POUNCE_MOVE" &&
                   ((MoveState)subjectSm991.States["POUNCE_MOVE"]).FollowUpState?.Id == "MULTI_CLAW_MOVE",
                "TestSubject v0.99.1 must restore POUNCE_MOVE alternating with MULTI_CLAW_MOVE");

            var forgotten = (TheForgotten)Activator.CreateInstance(typeof(TheForgotten))!;
            PropertyInfo dreadProp = typeof(TheForgotten).GetProperty("DreadDamage", BindingFlags.Instance | BindingFlags.NonPublic)!;
            VersionSnapshot forgotten991 = reg.GetTimeline("MONSTER.THE_FORGOTTEN")!.FindByTargetVersion("0.99.1")!;
            using (PreviewOverrideScope.EnterMonsterPreview(forgotten991, forceVanilla: false))
            using (PreviewOverrideScope.EnterAscensionSimulation(false))
            {
                Assert((int)dreadProp.GetValue(forgotten)! == 15, "TheForgotten v0.99.1 base DreadDamage must be flat 15 without null Creature crash");
            }
            using (PreviewOverrideScope.EnterMonsterPreview(forgotten991, forceVanilla: false))
            using (PreviewOverrideScope.EnterAscensionSimulation(true))
            {
                Assert((int)dreadProp.GetValue(forgotten)! == 17, "TheForgotten v0.99.1 A9 DreadDamage must be flat 17");
            }
            pm.ResetAllToLatest();

            // 5. Events: DenseVegetation, EndlessConveyor, MorphicGrove, SpiritGrafter, WaterloggedScriptorium 3-era, WhisperingHollow
            var dense = (DenseVegetation)Activator.CreateInstance(typeof(DenseVegetation))!;
            PreviewOverrideScope.BindSnapshot(dense, reg.GetTimeline("EVENT.DENSE_VEGETATION")!.FindByTargetVersion("0.99.1")!);
            Assert(dense.DynamicVars.HpLoss.BaseValue == 11m, $"DenseVegetation v0.99.1 expected HpLoss=11, got {dense.DynamicVars.HpLoss.BaseValue}");

            var conveyor = (EndlessConveyor)Activator.CreateInstance(typeof(EndlessConveyor))!;
            PreviewOverrideScope.BindSnapshot(conveyor, reg.GetTimeline("EVENT.ENDLESS_CONVEYOR")!.FindByTargetVersion("0.99.1")!);
            Assert(conveyor.DynamicVars.Gold.BaseValue == 35m, $"EndlessConveyor v0.99.1 expected Gold=35, got {conveyor.DynamicVars.Gold.BaseValue}");

            var morphic = (MorphicGrove)Activator.CreateInstance(typeof(MorphicGrove))!;
            PreviewOverrideScope.BindSnapshot(morphic, reg.GetTimeline("EVENT.MORPHIC_GROVE")!.FindByTargetVersion("0.99.1")!);
            Assert(morphic.DynamicVars.ContainsKey("Gold") && morphic.DynamicVars.Gold.BaseValue == 100m,
                "MorphicGrove v0.99.1 must restore GoldVar(100)");

            var scriptorium991 = (WaterloggedScriptorium)Activator.CreateInstance(typeof(WaterloggedScriptorium))!;
            PreviewOverrideScope.BindSnapshot(scriptorium991, reg.GetTimeline("EVENT.WATERLOGGED_SCRIPTORIUM")!.FindByTargetVersion("0.99.1")!);
            Assert(scriptorium991.DynamicVars.Gold.BaseValue == 65m && scriptorium991.DynamicVars["PricklySpongeGold"].BaseValue == 155m,
                "WaterloggedScriptorium v0.99.1 must set Gold=65 and PricklySpongeGold=155");

            var hollow = (WhisperingHollow)Activator.CreateInstance(typeof(WhisperingHollow))!;
            PreviewOverrideScope.BindSnapshot(hollow, reg.GetTimeline("EVENT.WHISPERING_HOLLOW")!.FindByTargetVersion("0.99.1")!);
            Assert(hollow.DynamicVars.Gold.BaseValue == 50m, $"WhisperingHollow v0.99.1 expected Gold=50, got {hollow.DynamicVars.Gold.BaseValue}");

            // 6. Smart Preset Verification across all 5 patches (Rule-1, Rule-2 peaks, user-confirmed directions)
            Dictionary<string, string> pureNerfs = reg.BuildPresetByDirections(ChangeDirection.PlayerNerf);
            Assert(pureNerfs.TryGetValue("CARD.ANTICIPATE", out string? antPin) && antPin == "0.99.1",
                $"Rule-2 peak CARD.ANTICIPATE must pin to 0.99.1, got '{antPin}'");
            Assert(pureNerfs.TryGetValue("CARD.UNTOUCHABLE", out string? untPin) && untPin == "0.99.1",
                $"Rule-2 peak CARD.UNTOUCHABLE must pin to 0.99.1, got '{untPin}'");
            Assert(pureNerfs.TryGetValue("CARD.BEACON_OF_HOPE", out string? bohPin) && bohPin == "0.99.1",
                $"Double-nerf CARD.BEACON_OF_HOPE must pin to 0.99.1, got '{bohPin}'");
            Assert(pureNerfs.TryGetValue("CARD.GLOW", out string? glowPin) && glowPin == "0.99.1",
                $"User-confirmed pure nerf CARD.GLOW must pin to 0.99.1, got '{glowPin}'");
            Assert(pureNerfs.TryGetValue("MONSTER.TEST_SUBJECT", out string? tsPin) && tsPin == "0.99.1",
                $"User-confirmed pure nerf MONSTER.TEST_SUBJECT must pin to 0.99.1, got '{tsPin}'");
            Assert(!pureNerfs.ContainsKey("CARD.PRODUCTION"),
                "User-confirmed MixedLeansNerf CARD.PRODUCTION must NOT be in pure PlayerNerf preset");
            Assert(pureNerfs.TryGetValue("CARD.COLLISION_COURSE", out string? ccPin) && ccPin == "0.107.1",
                $"Buff-then-Nerf CARD.COLLISION_COURSE must stop at 0.107.1, got '{ccPin}'");
            Assert(pureNerfs.TryGetValue("EVENT.WATERLOGGED_SCRIPTORIUM", out string? wsPin) && wsPin == "0.111.1",
                $"Buff-then-Nerf EVENT.WATERLOGGED_SCRIPTORIUM must stop at 0.111.1, got '{wsPin}'");

            Dictionary<string, string> nerfAndLeans = reg.BuildPresetByDirections(ChangeDirection.PlayerNerf | ChangeDirection.MixedLeansNerf);
            Assert(nerfAndLeans.TryGetValue("CARD.PRODUCTION", out string? prodPin) && prodPin == "0.99.1",
                $"PlayerNerf | MixedLeansNerf must pin CARD.PRODUCTION to 0.99.1, got '{prodPin}'");

            Dictionary<string, string> pin991 = reg.BuildPresetPinToVersion("0.99.1");
            Assert(pin991.TryGetValue("CARD.NOT_YET", out string? nyPin) && nyPin == "0.99.1",
                $"PinToVersion('0.99.1') must pin CARD.NOT_YET to Grapple (0.99.1), got '{nyPin}'");
            Assert(pin991.TryGetValue("CARD.SIDESTEP", out string? ssPin) && ssPin == "0.99.1",
                $"PinToVersion('0.99.1') must pin CARD.SIDESTEP to FollowThrough (0.99.1), got '{ssPin}'");
        }
        finally
        {
            CompatibilityGuard.UninstallOwnerTree(harmony);
        }
    }

    private static void TestStage3DoormakerAndEncounters(string repoRoot, string patchesDir)
    {
        RollbackRegistry reg = LoadRealRegistry(patchesDir);
        var pm = new ProfileManager(reg, () => null, _ => { }, () => false);
        var harmony = new Harmony("yu.SpireTimeMachine.Tests.Stage3");
        MethodInfo aeonGenMonsters = AccessTools.Method(typeof(AeonglassBoss), "GenerateMonsters", Type.EmptyTypes);

        // 1. Verify all 9 official extracted Doormaker & Power PNG assets exist on disk
        string legacyRoot = Path.Combine(repoRoot, "src", "SpireTimeMachine", "SpireTimeMachine", "assets", "legacy");
        string[] requiredPngs =
        {
            Path.Combine(legacyRoot, "monsters", "doormaker", "door_closed.png"),
            Path.Combine(legacyRoot, "monsters", "doormaker", "doormaker_scrutiny.png"),
            Path.Combine(legacyRoot, "monsters", "doormaker", "doormaker_hunger.png"),
            Path.Combine(legacyRoot, "monsters", "doormaker", "doormaker_grasp.png"),
            Path.Combine(legacyRoot, "monsters", "doormaker", "doormaker_boss_icon.png"),
            Path.Combine(legacyRoot, "monsters", "doormaker", "doormaker_boss_icon_outline.png"),
            Path.Combine(legacyRoot, "powers", "hunger_power.png"),
            Path.Combine(legacyRoot, "powers", "scrutiny_power.png"),
            Path.Combine(legacyRoot, "powers", "grasp_power.png")
        };
        foreach (string png in requiredPngs)
        {
            Assert(File.Exists(png) && new FileInfo(png).Length > 1000, $"Missing or empty Stage 3 official PNG: {png}");
        }

        // 2. Verify MONSTER.AEONGLASS 4-era timeline & LegacyRemoved / MixedNeutral metadata
        EntityTimeline aeonTl = reg.GetTimeline("MONSTER.AEONGLASS")!;
        Assert(aeonTl != null && aeonTl.Snapshots.Count == 3,
            $"MONSTER.AEONGLASS must have 3 historical snapshots (0.107.1 / 0.103.2 / 0.99.1), got {aeonTl?.Snapshots.Count}");
        VersionSnapshot snap1032 = aeonTl!.FindByTargetVersion("0.103.2")!;
        VersionSnapshot snap991 = aeonTl.FindByTargetVersion("0.99.1")!;
        Assert(snap1032.Tier == RollbackTier.LegacyRemoved && snap1032.Directions == ChangeDirection.MixedNeutral,
            "MONSTER.AEONGLASS@0.103.2 must be Tier=LegacyRemoved, Directions=MixedNeutral");
        Assert(snap991.Tier == RollbackTier.LegacyRemoved && snap991.Directions == ChangeDirection.MixedNeutral,
            "MONSTER.AEONGLASS@0.99.1 must be Tier=LegacyRemoved, Directions=MixedNeutral");

        // 3. Inject needed vanilla + all 9 custom legacy AbstractModel subclasses into ModelDb
        //    (selective ModelDb.Inject avoids initializing Godot-native RelicModel static StringNames in headless CLI)
        Type[] modelsToInject =
        {
            typeof(Aeonglass),
            typeof(AeonglassBoss),
            typeof(Seapunk),
            typeof(SeapunkNormal),
            typeof(CalcifiedCultist),
            typeof(Toadpole),
            typeof(Tunneler),
            typeof(TunnelerNormal),
            typeof(Chomper),
            typeof(BowlbugEgg),
            typeof(BowlbugSilk),
            typeof(StmDevouredAffliction),
            typeof(StmWeightedAffliction),
            typeof(StmHungerPower),
            typeof(StmScrutinyPower),
            typeof(StmGraspPower),
            typeof(StmDoorRevivalPower),
            typeof(StmLegacyDoormakerV1032),
            typeof(StmLegacyDoor),
            typeof(StmLegacyDoormakerV0991)
        };
        foreach (Type t in modelsToInject)
        {
            ModelDb.Inject(t);
            Assert(ModelDb.Contains(t), $"ModelDb.Inject failed for {t.Name}");
        }
        // Populate ModelId fields directly without requiring Godot-native Epoch/NetId serialization cache
        FieldInfo? modelIdField = AccessTools.Field(typeof(AbstractModel), "_id");
        if (modelIdField != null)
        {
            foreach (Type t in modelsToInject)
            {
                ModelId id = ModelDb.GetId(t);
                AbstractModel? inst = ModelDb.GetByIdOrNull<AbstractModel>(id);
                if (inst != null && modelIdField.GetValue(inst) == null)
                {
                    modelIdField.SetValue(inst, id);
                }
            }
        }

        // 4. Verify all 4 Stage 3 handlers pass compatibility & install cleanly
        IBalanceRollbackHandler[] handlers =
        {
            new AeonglassDoormakerV1032Handler(),
            new AeonglassDoormakerV0991Handler(),
            new SeapunkEncounterV0991Handler(),
            new TunnelerEncounterV0991Handler()
        };

        try
        {
            var guard = new CompatibilityGuard();
            new DataMonsterPatcher().Install(harmony, reg, pm, guard);
            Assert(guard.IncompatibleCount == 0, $"Stage3 DataMonsterPatcher encountered {guard.IncompatibleCount} incompatible hook(s)");
            AssertSharedDoormakerPrefixes(aeonGenMonsters, 0, "Stage3 independent test entry");
            DoormakerRollbackCoordinator.EnsureInstalled(harmony);
            AssertSharedDoormakerPrefixes(aeonGenMonsters, 1, "Stage3 first EnsureInstalled");
            Assert(Harmony.GetPatchInfo(aeonGenMonsters)?.Prefixes.Count == 1,
                "First installation must add exactly one original-method prefix");

            foreach (IBalanceRollbackHandler h in handlers)
            {
                Assert(h.CheckCompatibility(out string? err), $"{h.HandlerId} failed compat: {err}");
                h.Install(harmony, () =>
                {
                    VersionSnapshot? active = pm.GetActiveSnapshot(h.EntityId);
                    return active != null && string.Equals(active.TargetVersion, h.TargetVersion, StringComparison.OrdinalIgnoreCase);
                });
            }

            DoormakerRollbackCoordinator.EnsureInstalled(harmony);

            AssertSharedDoormakerPrefixes(aeonGenMonsters, 1, "Stage3 repeated and multiple-era installation");
            Assert(Harmony.GetPatchInfo(aeonGenMonsters)?.Prefixes.Count == 1,
                "Installing both Doormaker eras and repeating EnsureInstalled must leave one original-method prefix");
            var aeonBoss = (AeonglassBoss)ModelDb.Encounter<AeonglassBoss>().ToMutable();

            // 5. Standard runs (Dread = false): Vanilla vs v0.103.2 vs v0.99.1
            DoormakerRollbackCoordinator.SetDreadOverrideForTests(() => false);
            pm.ResetAllToLatest();
            var vanList = (IReadOnlyList<(MonsterModel, string?)>)aeonGenMonsters.Invoke(aeonBoss, null)!;
            Assert(vanList.Count == 1 && vanList[0].Item1 is Aeonglass && !aeonBoss.HasScene && aeonBoss.Slots.Count == 0,
                "Vanilla AeonglassBoss must generate Aeonglass with HasScene=false");
            Assert(LocOverlayPatcher.ResolveCustomOrDynamic("encounters", "AEONGLASS_BOSS.title", "zhs") == null,
                "Vanilla AeonglassBoss must NOT trigger dynamic Doormaker encounter title");

            // 5a. v0.103.2 (3-Phase Doormaker)
            pm.SetEntityVersion("MONSTER.AEONGLASS", "0.103.2");
            var list1032 = (IReadOnlyList<(MonsterModel, string?)>)aeonGenMonsters.Invoke(aeonBoss, null)!;
            Assert(list1032.Count == 1 && list1032[0].Item1 is StmLegacyDoormakerV1032 && list1032[0].Item2 == null && !aeonBoss.HasScene,
                "AeonglassBoss@0.103.2 must spawn StmLegacyDoormakerV1032 with HasScene=false");
            Assert(LocOverlayPatcher.ResolveCustomOrDynamic("encounters", "AEONGLASS_BOSS.title", "zhs") == "门扉缔造者" &&
                   LocOverlayPatcher.ResolveCustomOrDynamic("encounters", "AEONGLASS_BOSS.title", "eng") == "The Doormaker",
                "AeonglassBoss@0.103.2 must expose dynamic Doormaker encounter title in zhs & eng");

            // 5b. v0.99.1 (Door + Doormaker)
            pm.SetEntityVersion("MONSTER.AEONGLASS", "0.99.1");
            var list991 = (IReadOnlyList<(MonsterModel, string?)>)aeonGenMonsters.Invoke(aeonBoss, null)!;
            Assert(list991.Count == 1 && list991[0].Item1 is StmLegacyDoor && list991[0].Item2 == "door",
                "AeonglassBoss@0.99.1 must spawn StmLegacyDoor in slot 'door'");
            Assert(aeonBoss.HasScene && aeonBoss.Slots.Count == 2 && aeonBoss.Slots[0] == "doormaker" && aeonBoss.Slots[1] == "door",
                "AeonglassBoss@0.99.1 must enable HasScene=true and expose ['doormaker', 'door'] slots");
            Assert(aeonBoss.AllPossibleMonsters.Any(m => m is StmLegacyDoor) &&
                   aeonBoss.AllPossibleMonsters.Any(m => m is StmLegacyDoormakerV0991),
                "AeonglassBoss@0.99.1 AllPossibleMonsters must include both StmLegacyDoor and StmLegacyDoormakerV0991");

            // 6. Dread mode exclusion (IsDread == true): MUST keep vanilla Aeonglass & Dominion!
            DoormakerRollbackCoordinator.SetDreadOverrideForTests(() => true);
            foreach (string ver in new[] { "0.103.2", "0.99.1" })
            {
                pm.SetEntityVersion("MONSTER.AEONGLASS", ver);
                Assert(DoormakerRollbackCoordinator.GetActiveMode() == DoormakerRollbackCoordinator.DoormakerMode.None,
                    $"Dread run must force DoormakerMode.None even when MONSTER.AEONGLASS is set to {ver}");
                var dreadList = (IReadOnlyList<(MonsterModel, string?)>)aeonGenMonsters.Invoke(aeonBoss, null)!;
                Assert(dreadList.Count == 1 && dreadList[0].Item1 is Aeonglass && !aeonBoss.HasScene && aeonBoss.Slots.Count == 0,
                    $"Dread run must keep vanilla Aeonglass even when MONSTER.AEONGLASS is set to {ver}");
                Assert(LocOverlayPatcher.ResolveCustomOrDynamic("encounters", "AEONGLASS_BOSS.title", "zhs") == null,
                    "Dread run must NOT override AEONGLASS_BOSS.title to Doormaker");
            }
            DoormakerRollbackCoordinator.SetDreadOverrideForTests(() => false);
            pm.ResetAllToLatest();

            // 7. Verify authentic stats, move state machines, powers, afflictions, and custom localization
            var dm1032 = (StmLegacyDoormakerV1032)ModelDb.Monster<StmLegacyDoormakerV1032>().ToMutable();
            using (PreviewOverrideScope.EnterAscensionSimulation(false))
            {
                Assert(dm1032.MinInitialHp == 489 && dm1032.MaxInitialHp == 489 && !dm1032.ShouldShowInCompendium,
                    $"StmLegacyDoormakerV1032 base HP expected 489, got {dm1032.MinInitialHp}");
            }
            using (PreviewOverrideScope.EnterAscensionSimulation(true))
            {
                Assert(dm1032.MinInitialHp == 512 && dm1032.HungerDamage == 35 && dm1032.ScrutinyDamage == 26 &&
                       dm1032.GraspDamage == 11 && dm1032.GraspStrengthGain == 4,
                    "StmLegacyDoormakerV1032 A8/A9 stats mismatch");
            }
            dm1032.SetUpForCombat();
            MonsterMoveStateMachine sm1032 = dm1032.MoveStateMachine!;
            Assert(((MoveState)sm1032.States["DRAMATIC_OPEN_MOVE"]).FollowUpState?.Id == "HUNGER_MOVE" &&
                   ((MoveState)sm1032.States["HUNGER_MOVE"]).FollowUpState?.Id == "SCRUTINY_MOVE" &&
                   ((MoveState)sm1032.States["SCRUTINY_MOVE"]).FollowUpState?.Id == "GRASP_MOVE" &&
                   ((MoveState)sm1032.States["GRASP_MOVE"]).FollowUpState?.Id == "HUNGER_MOVE",
                "StmLegacyDoormakerV1032 move cycle must be DRAMATIC_OPEN -> HUNGER -> SCRUTINY -> GRASP -> HUNGER");

            var door991 = (StmLegacyDoor)ModelDb.Monster<StmLegacyDoor>().ToMutable();
            using (PreviewOverrideScope.EnterAscensionSimulation(false))
            {
                Assert(door991.MinInitialHp == 155 && !door991.ShouldDisappearFromDoom,
                    $"StmLegacyDoor base HP expected 155, got {door991.MinInitialHp}");
            }
            using (PreviewOverrideScope.EnterAscensionSimulation(true))
            {
                Assert(door991.MinInitialHp == 165 && door991.DramaticOpenDamage == 28 && door991.EnforceStrength == 4,
                    "StmLegacyDoor A8/A9 stats mismatch");
            }
            door991.SetUpForCombat();
            MonsterMoveStateMachine doorSm = door991.MoveStateMachine!;
            Assert(((MoveState)doorSm.States["DRAMATIC_OPEN_MOVE"]).FollowUpState?.Id == "DOOR_SLAM_MOVE" &&
                   ((MoveState)doorSm.States["DOOR_SLAM_MOVE"]).FollowUpState?.Id == "ENFORCE_MOVE" &&
                   ((MoveState)doorSm.States["ENFORCE_MOVE"]).FollowUpState?.Id == "DRAMATIC_OPEN_MOVE" &&
                   doorSm.States.ContainsKey("DEAD_MOVE"),
                "StmLegacyDoor move cycle mismatch");

            var dm991 = (StmLegacyDoormakerV0991)ModelDb.Monster<StmLegacyDoormakerV0991>().ToMutable();
            dm991.SetUpForCombat();
            Assert(((MoveState)dm991.MoveStateMachine!.States["WHAT_IS_IT_MOVE"]).FollowUpState?.Id == "BEAM_MOVE" &&
                   ((MoveState)dm991.MoveStateMachine.States["BEAM_MOVE"]).FollowUpState?.Id == "GET_BACK_IN_MOVE",
                "StmLegacyDoormakerV0991 move cycle must be WHAT_IS_IT -> BEAM -> GET_BACK_IN");
            // CombatManager.RemoveCreature resets the state machine after the monster's callback.
            dm991.BeforeRemovedFromRoom();
            dm991.ResetStateMachine();
            dm991.SetUpForCombat();
            Assert(dm991.MoveStateMachine!.RollMove([], null!, new MegaCrit.Sts2.Core.Random.Rng(17)).Id == "WHAT_IS_IT_MOVE",
                "Doormaker's second breakout must start with WHAT_IS_IT_MOVE");

            var scrutiny = (StmScrutinyPower)ModelDb.Power<StmScrutinyPower>().ToMutable();
            Assert(scrutiny.ShouldDraw(null!, fromHandDraw: true) && !scrutiny.ShouldDraw(null!, fromHandDraw: false),
                "StmScrutinyPower must allow hand draw and block extra draw");
            var devoured = (StmDevouredAffliction)ModelDb.Affliction<StmDevouredAffliction>().ToMutable();
            Assert(devoured.CanAfflictCardType(CardType.Attack) && devoured.CanAfflictCardType(CardType.Skill) &&
                   !devoured.CanAfflictCardType(CardType.Power) && !devoured.CanAfflictCardType(CardType.Status),
                "StmDevouredAffliction must afflict only Attack and Skill cards");
            var weighted = (StmWeightedAffliction)ModelDb.Affliction<StmWeightedAffliction>().ToMutable();
            Assert(weighted.HasExtraCardText, "StmWeightedAffliction must have HasExtraCardText=true");

            Assert(LocOverlayPatcher.ResolveCustomOrDynamic("powers", "STM_HUNGER_POWER.title", "zhs") == "饥饿" &&
                   LocOverlayPatcher.ResolveCustomOrDynamic("powers", "STM_SCRUTINY_POWER.title", "eng") == "Scrutiny" &&
                   LocOverlayPatcher.ResolveCustomOrDynamic("powers", "STM_GRASP_POWER.title", "zhs") == "紧握" &&
                   LocOverlayPatcher.ResolveCustomOrDynamic("afflictions", "STM_DEVOURED_AFFLICTION.title", "zhs") == "吞噬" &&
                   LocOverlayPatcher.ResolveCustomOrDynamic("afflictions", "STM_WEIGHTED_AFFLICTION.title", "eng") == "Weighted" &&
                   LocOverlayPatcher.ResolveCustomOrDynamic("monsters", "STM_LEGACY_DOORMAKER_V0991.moves.WHAT_IS_IT.deadDoorSpeakLine", "zhs") == "我的门！！！！！！",
                "Custom localization entries for Doormaker/Door/Powers/Afflictions must be registered in zhs & eng");

            // 8. Act 1 SeapunkNormal (-> ToadpolesNormal) & Act 2 TunnelerNormal (-> BowlbugEgg/BowlbugSilk)
            var seapunkEnc = (SeapunkNormal)ModelDb.Encounter<SeapunkNormal>().ToMutable();
            MethodInfo seaGen = typeof(SeapunkNormal).GetMethod("GenerateMonsters", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var seaVan = (IReadOnlyList<(MonsterModel, string?)>)seaGen.Invoke(seapunkEnc, null)!;
            Assert(seaVan.Any(x => x.Item1 is Seapunk) && seaVan.Any(x => x.Item1 is CalcifiedCultist),
                "Vanilla SeapunkNormal must spawn CalcifiedCultist + Seapunk");
            pm.SetEntityVersion("MONSTER.SEAPUNK", "0.99.1");
            var sea991 = (IReadOnlyList<(MonsterModel, string?)>)seaGen.Invoke(seapunkEnc, null)!;
            Assert(sea991.Any(x => x.Item1 is Toadpole) && sea991.Any(x => x.Item1 is CalcifiedCultist) && !sea991.Any(x => x.Item1 is Seapunk),
                "SeapunkNormal@0.99.1 must spawn CalcifiedCultist + Toadpole");

            var tunnelerEnc = (TunnelerNormal)ModelDb.Encounter<TunnelerNormal>().ToMutable();
            MethodInfo tunGen = typeof(TunnelerNormal).GetMethod("GenerateMonsters", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var tunVan = (IReadOnlyList<(MonsterModel, string?)>)tunGen.Invoke(tunnelerEnc, null)!;
            Assert(tunVan.Any(x => x.Item1 is Chomper) && tunVan.Any(x => x.Item1 is Tunneler),
                "Vanilla TunnelerNormal must spawn Chomper + Tunneler");
            pm.SetEntityVersion("MONSTER.TUNNELER", "0.99.1");
            var tun991 = (IReadOnlyList<(MonsterModel, string?)>)tunGen.Invoke(tunnelerEnc, null)!;
            Assert(tun991.Any(x => x.Item1 is BowlbugEgg or BowlbugSilk) && tun991.Any(x => x.Item1 is Tunneler) && !tun991.Any(x => x.Item1 is Chomper),
                "TunnelerNormal@0.99.1 must spawn Bowlbug(Egg/Silk) + Tunneler");
            pm.ResetAllToLatest();

            // 9. Smart Preset Guarantees for Aeonglass & Tunneler
            Dictionary<string, string> pureNerfs = reg.BuildPresetByDirections(ChangeDirection.PlayerNerf);
            Assert(!pureNerfs.ContainsKey("MONSTER.AEONGLASS"),
                "Pure PlayerNerf must NOT auto-swap Aeonglass to Doormaker");
            Assert(pureNerfs.TryGetValue("MONSTER.TUNNELER", out string? tunPurePin) && tunPurePin == "0.111.1",
                $"Pure PlayerNerf must pin MONSTER.TUNNELER to 0.111.1, got '{tunPurePin}'");

            Dictionary<string, string> nerfAndLeans = reg.BuildPresetByDirections(ChangeDirection.PlayerNerf | ChangeDirection.MixedLeansNerf);
            Assert(nerfAndLeans.TryGetValue("MONSTER.TUNNELER", out string? tunLeansPin) && tunLeansPin == "0.99.1",
                $"PlayerNerf | MixedLeansNerf must pin MONSTER.TUNNELER to 0.99.1, got '{tunLeansPin}'");

            Dictionary<string, string> pin1032 = reg.BuildPresetPinToVersion("0.103.2");
            Assert(pin1032.TryGetValue("MONSTER.AEONGLASS", out string? aeon1032Pin) && aeon1032Pin == "0.103.2",
                $"PinToVersion('0.103.2') must pin MONSTER.AEONGLASS to 0.103.2, got '{aeon1032Pin}'");
            Dictionary<string, string> pin991 = reg.BuildPresetPinToVersion("0.99.1");
            Assert(pin991.TryGetValue("MONSTER.AEONGLASS", out string? aeon991Pin) && aeon991Pin == "0.99.1",
                $"PinToVersion('0.99.1') must pin MONSTER.AEONGLASS to 0.99.1, got '{aeon991Pin}'");
        }
        finally
        {
            DoormakerRollbackCoordinator.SetDreadOverrideForTests(null);
            CompatibilityGuard.UninstallOwnerTree(harmony);
            AssertSharedDoormakerPrefixes(aeonGenMonsters, 0, "Stage3 teardown");
        }
    }

    private static void TestContentAvailabilityAddedToggles(string patchesDir)
    {
        RollbackRegistry reg = LoadRealRegistry(patchesDir);
        var pm = new ProfileManager(reg, () => null, _ => { }, () => false);
        var guard = new CompatibilityGuard();
        var harmony = new Harmony("yu.SpireTimeMachine.Tests.ContentAvailability");

        // Verify single-entity vs bulk scope event
        var scopedEvents = new List<string?>();
        pm.ProfileChangedWithScope += id => scopedEvents.Add(id);

        try
        {
            // 1. Verify exact inventory of 33 newly-added disableEntity entries (18 Cards, 10 Ancients, 5 Events)
            List<VersionSnapshot> disabledSnaps = reg.AllTimelines
                .SelectMany(t => t.Snapshots)
                .Where(s => s.IsDisabledInVersion)
                .ToList();
            Assert(disabledSnaps.Count == 33, $"Expected exactly 33 disableEntity snapshots, got {disabledSnaps.Count}");
            Assert(disabledSnaps.Count(s => s.EntityKind == EntityKind.Card) == 18, "Expected 18 newly-added card toggles");
            Assert(disabledSnaps.Count(s => s.EntityKind == EntityKind.Ancient) == 10, "Expected 10 newly-added Ancient Neow relic toggles");
            Assert(disabledSnaps.Count(s => s.EntityKind == EntityKind.Event) == 5, "Expected 5 newly-added event toggles");

            // CARD.MY_SHINIES has both v0.114.0 adjustment (0.113.0) and v0.113.0 addition (0.111.1 disabled)
            EntityTimeline? myShiniesTl = reg.GetTimeline("CARD.MY_SHINIES");
            Assert(myShiniesTl != null && myShiniesTl.Snapshots.Count == 2 &&
                   !myShiniesTl.FindByTargetVersion("0.113.0")!.IsDisabledInVersion &&
                   myShiniesTl.FindByTargetVersion("0.111.1")!.IsDisabledInVersion &&
                   !myShiniesTl.IsPureAddedContentTimeline && myShiniesTl.HasDisabledVersion,
                "CARD.MY_SHINIES must have both 0.113.0 balance rollback and 0.111.1 disabled state");

            EntityTimeline? blazeTl = reg.GetTimeline("CARD.BLAZE");
            Assert(blazeTl != null && blazeTl.IsPureAddedContentTimeline && blazeTl.FindByTargetVersion("0.107.1")!.IsDisabledInVersion,
                "CARD.BLAZE must be a pure added-content timeline disabled at v0.107.1");

            // 2. Install ContentAvailabilityPatcher cleanly (0 incompatible hooks)
            var patcher = new ContentAvailabilityPatcher();
            patcher.Install(harmony, reg, pm, guard);
            Assert(guard.IncompatibleCount == 0, $"ContentAvailabilityPatcher had {guard.IncompatibleCount} incompatible hooks");

            // 3. Test live IsEntityDisabled & ProfileChangedWithScope
            Assert(!ContentAvailabilityPatcher.IsEntityDisabled("CARD.BLAZE"), "CARD.BLAZE should be enabled by default");
            pm.SetEntityVersion("CARD.BLAZE", "0.107.1");
            Assert(ContentAvailabilityPatcher.IsEntityDisabled("CARD.BLAZE"), "CARD.BLAZE must be disabled at v0.107.1");
            Assert(scopedEvents.Count == 1 && scopedEvents[0] == "CARD.BLAZE",
                "SetEntityVersion must emit single-entity scope on ProfileChangedWithScope");

            using (PreviewOverrideScope.EnterVanillaBypass())
            {
                Assert(!ContentAvailabilityPatcher.IsEntityDisabled("CARD.BLAZE"),
                    "VanillaBypass must temporarily ignore disabled state");
            }

            // 4. Test live RelicModel.IsAllowedAtNeow postfix on newly-added Ancient relics
            var stubPlayer = (MegaCrit.Sts2.Core.Entities.Players.Player)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(MegaCrit.Sts2.Core.Entities.Players.Player));
            AccessTools.Field(typeof(MegaCrit.Sts2.Core.Entities.Players.Player), "_runState")!.SetValue(stubPlayer, MegaCrit.Sts2.Core.Runs.NullRunState.Instance);
            var fishingRod = (FishingRod)Activator.CreateInstance(typeof(FishingRod))!;
            Assert(fishingRod.IsAllowedAtNeow(stubPlayer), "FishingRod must be allowed at Neow when set to latest");
            pm.SetEntityVersion("RELIC.FISHING_ROD", "0.103.2");
            Assert(!fishingRod.IsAllowedAtNeow(stubPlayer), "FishingRod must be disallowed at Neow when rolled back to v0.103.2");

            var heftyTablet = (HeftyTablet)Activator.CreateInstance(typeof(HeftyTablet))!;
            Assert(heftyTablet.IsAllowedAtNeow(stubPlayer), "HeftyTablet must be allowed at Neow when latest");
            pm.SetEntityVersion("RELIC.HEFTY_TABLET", "0.99.1");
            Assert(!heftyTablet.IsAllowedAtNeow(stubPlayer), "HeftyTablet must be disallowed at Neow when rolled back to v0.99.1");

            // 5. Test live EventModel.IsAllowed postfix (both base method & subclass override!)
            var waterfall = (WaterfallOfObviousSecrets)Activator.CreateInstance(typeof(WaterfallOfObviousSecrets))!;
            Assert(waterfall.IsAllowed(null!), "WaterfallOfObviousSecrets must be allowed when latest");
            pm.SetEntityVersion("EVENT.WATERFALL_OF_OBVIOUS_SECRETS", "0.111.1");
            Assert(!waterfall.IsAllowed(null!), "WaterfallOfObviousSecrets must be blocked when rolled back to v0.111.1");

            // 6. Test CardPoolModel.GetUnlockedCards filtering postfix directly
            var blazeCard = (Blaze)Activator.CreateInstance(typeof(Blaze))!;
            var angerCard = (Anger)Activator.CreateInstance(typeof(Anger))!;
            IEnumerable<CardModel> poolCards = new CardModel[] { blazeCard, angerCard };
            MethodInfo afterPool = typeof(ContentAvailabilityPatcher).GetMethod("AfterGetUnlockedCards", BindingFlags.Static | BindingFlags.NonPublic)!;
            object[] args = { poolCards };
            afterPool.Invoke(null, args);
            List<CardModel> filtered = ((IEnumerable<CardModel>)args[0]).ToList();
            Assert(filtered.Count == 1 && filtered[0] is Anger,
                $"Disabled CARD.BLAZE must be filtered out of CardPoolModel.GetUnlockedCards, remaining: {filtered.Count}");

            // 7. ResetAllToLatest emits null (bulk) scope and re-enables all entities
            pm.ResetAllToLatest();
            Assert(scopedEvents[^1] == null, "ResetAllToLatest must emit null scope");
            Assert(!ContentAvailabilityPatcher.IsEntityDisabled("CARD.BLAZE") && fishingRod.IsAllowedAtNeow(stubPlayer) && waterfall.IsAllowed(null!),
                "ResetAllToLatest must re-enable all newly-added entities");

            // 8. Smart Presets: disadvantage presets must NOT disable neutral newly-added entities,
            //    while PinToVersion("0.107.1") DOES cleanly disable v0.111.1+ additions!
            Dictionary<string, string> pureNerf = reg.BuildPresetByDirections(ChangeDirection.PlayerNerf);
            Dictionary<string, string> nerfPlus = reg.BuildPresetByDirections(ChangeDirection.PlayerNerf | ChangeDirection.MixedLeansNerf);
            foreach (VersionSnapshot ds in disabledSnaps)
            {
                if (ds.EntityId == "CARD.MY_SHINIES")
                {
                    continue;
                }
                Assert(!pureNerf.ContainsKey(ds.EntityId) && !nerfPlus.ContainsKey(ds.EntityId),
                    $"Disadvantage preset must NOT auto-disable neutral added entity {ds.EntityId}");
            }

            Dictionary<string, string> pin107 = reg.BuildPresetPinToVersion("0.107.1");
            Assert(pin107.TryGetValue("CARD.BLAZE", out string? blazePin) && blazePin == "0.107.1",
                $"PinToVersion('0.107.1') must disable CARD.BLAZE at 0.107.1, got '{blazePin}'");
            Assert(pin107.TryGetValue("EVENT.MUSEUM_OF_TORTURE", out string? museumPin) && museumPin == "0.111.1",
                $"PinToVersion('0.107.1') must disable EVENT.MUSEUM_OF_TORTURE at 0.111.1, got '{museumPin}'");
            Assert(pin107.TryGetValue("RELIC.DOWSING_ROD", out string? dowsingPin) && dowsingPin == "0.107.1",
                $"PinToVersion('0.107.1') must disable RELIC.DOWSING_ROD at 0.107.1, got '{dowsingPin}'");
            Assert(!pin107.ContainsKey("RELIC.FISHING_ROD"),
                "PinToVersion('0.107.1') must KEEP RELIC.FISHING_ROD (already existed in v0.107.1)");
        }
        finally
        {
            pm.ResetAllToLatest();
            CompatibilityGuard.UninstallOwnerTree(harmony);
        }
    }
}
