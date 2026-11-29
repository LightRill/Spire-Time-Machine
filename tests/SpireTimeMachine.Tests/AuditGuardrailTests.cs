using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Acts;
using MegaCrit.Sts2.Core.Models.CardPools;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Encounters;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.RelicPools;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Nodes.HoverTips;
using MegaCrit.Sts2.Core.Runs;
using SpireTimeMachine.Core;
using SpireTimeMachine.Core.Models;
using SpireTimeMachine.Engine;
using SpireTimeMachine.Engine.Handlers;
using SpireTimeMachine.UI;

namespace SpireTimeMachine.Tests;

internal static partial class Program
{
    private static void TestAuditManifestGuardrails(string patchesDir)
    {
        RollbackRegistry registry = LoadRealRegistry(patchesDir);
        Assembly sts2 = typeof(CardModel).Assembly;

        // 1. Multi-version cumulative override check (including MONSTER.TUNNELER@0.99.1 FromBelowDamage)
        VersionSnapshot tunneler991 = registry.GetTimeline("MONSTER.TUNNELER")!.FindByTargetVersion("0.99.1")!;
        MonsterIntValue? tunnelerFromBelow = tunneler991.Entry.RollbackTo.Monster?.IntProperties?.GetValueOrDefault("FromBelowDamage");
        Assert(tunnelerFromBelow != null && tunnelerFromBelow.Base == 23 && tunnelerFromBelow.Ascension == 26 &&
               string.Equals(tunnelerFromBelow.AscensionLevel, "DeadlyEnemies", StringComparison.OrdinalIgnoreCase),
            "MONSTER.TUNNELER@0.99.1 must cumulatively carry FromBelowDamage 23/A9:26");

        // General cumulative override guardrail: for any multi-snapshot monster timeline, if a newer snapshot
        // overrides an int property (not a FullRework replacement like Aeonglass -> Doormaker), any older
        // non-disabled, non-FullRework snapshot must not silently lose that override unless that older version
        // reverted it to vanilla or handled it via a behavior handler.
        var allowedCumulativeDrop = new HashSet<(string EntityId, string OldTarget, string Prop)>();
        foreach (EntityTimeline timeline in registry.AllTimelines.Where(t => t.EntityKind == EntityKind.Monster && t.Snapshots.Count > 1))
        {
            for (int newerIdx = 0; newerIdx < timeline.Snapshots.Count - 1; newerIdx++)
            {
                VersionSnapshot newer = timeline.Snapshots[newerIdx];
                if (newer.IsDisabledInVersion || newer.Entry.RollbackTo.Monster?.IntProperties == null) continue;
                for (int olderIdx = newerIdx + 1; olderIdx < timeline.Snapshots.Count; olderIdx++)
                {
                    VersionSnapshot older = timeline.Snapshots[olderIdx];
                    if (older.IsDisabledInVersion || older.Tier is RollbackTier.FullRework or RollbackTier.LegacyRemoved) continue;
                    foreach (string propName in newer.Entry.RollbackTo.Monster.IntProperties.Keys)
                    {
                        if (allowedCumulativeDrop.Contains((timeline.EntityId, older.TargetVersion, propName))) continue;
                        bool hasProp = older.Entry.RollbackTo.Monster?.IntProperties?.ContainsKey(propName) == true;
                        bool hasCustomHandler = !string.IsNullOrWhiteSpace(older.Entry.RollbackTo.HandlerId);
                        // If older snapshot explicitly rewrites the whole move via handler, only flag missing raw intProperties
                        // when the property itself isn't superseded by an entirely new move.
                        // Known case: SkulkingColony@0.99.1 replaces moves with Smash/Zoom/Inertia via handler (ZoomDamage differs),
                        // while Tunneler@0.99.1 only changes the encounter partner and MUST keep FromBelowDamage.
                        if (!hasProp && !(timeline.EntityId == "MONSTER.SKULKING_COLONY" && older.TargetVersion == "0.99.1" && hasCustomHandler))
                        {
                            Assert(false,
                                $"Multi-version cumulative override drop: {timeline.EntityId}@{older.TargetVersion} is missing Monster.IntProperties['{propName}'] declared in newer snapshot @{newer.TargetVersion}.");
                        }
                    }
                }
            }
        }

        // 2. Group & EntityKind <-> live sts2.dll source-of-truth consistency check across ALL manifest entries
        var cardPoolGroups = new (Type PoolType, string Group)[]
        {
            (typeof(IroncladCardPool), "Ironclad"),
            (typeof(SilentCardPool), "Silent"),
            (typeof(RegentCardPool), "Regent"),
            (typeof(DefectCardPool), "Defect"),
            (typeof(NecrobinderCardPool), "Necrobinder"),
            (typeof(FoolCardPool), "Fool"),
            (typeof(ColorlessCardPool), "Colorless"),
            (typeof(CurseCardPool), "Curse"),
            (typeof(EventCardPool), "Event")
        };
        var expectedCardGroup = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (poolType, groupName) in cardPoolGroups)
        {
            MethodInfo? gen = AccessTools.Method(poolType, "GenerateAllCards");
            Assert(gen != null, $"Missing GenerateAllCards on {poolType.Name}");
            foreach (Type cardType in ExtractGenericModelTypes(gen!, "Card"))
            {
                expectedCardGroup[cardType.Name] = groupName;
            }
        }

        var relicPoolGroups = new (Type PoolType, string Group)[]
        {
            (typeof(IroncladRelicPool), "Ironclad"),
            (typeof(SilentRelicPool), "Silent"),
            (typeof(RegentRelicPool), "Regent"),
            (typeof(DefectRelicPool), "Defect"),
            (typeof(NecrobinderRelicPool), "Necrobinder"),
            (typeof(FoolRelicPool), "Fool"),
            (typeof(SharedRelicPool), "Relic"),
            (typeof(EventRelicPool), "Event")
        };
        var expectedRelicGroup = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (poolType, groupName) in relicPoolGroups)
        {
            MethodInfo? gen = AccessTools.Method(poolType, "GenerateAllRelics");
            Assert(gen != null, $"Missing GenerateAllRelics on {poolType.Name}");
            foreach (Type relicType in ExtractGenericModelTypes(gen!, "Relic"))
            {
                expectedRelicGroup[relicType.Name] = groupName;
            }
        }

        var actDefs = new (Type ActType, string Group)[]
        {
            (typeof(Overgrowth), "Act1"),
            (typeof(Underdocks), "Act1"),
            (typeof(Hive), "Act2"),
            (typeof(Glory), "Act3")
        };
        var monsterActs = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var eventActs = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var (actType, actGroup) in actDefs)
        {
            const BindingFlags allDeclared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            MethodInfo? genEnc = AccessTools.Method(actType, "GenerateAllEncounters");
            Assert(genEnc != null, $"Missing GenerateAllEncounters on {actType.Name}");
            var actMonsterQueue = new Queue<Type>();
            var actSeenMonsters = new HashSet<Type>();
            void RecordActMonster(Type monsterType)
            {
                if (!monsterActs.TryGetValue(monsterType.Name, out var acts))
                {
                    acts = new HashSet<string>(StringComparer.Ordinal);
                    monsterActs[monsterType.Name] = acts;
                }
                acts.Add(actGroup);
                if (actSeenMonsters.Add(monsterType)) actMonsterQueue.Enqueue(monsterType);
            }
            foreach (Type encType in ExtractGenericModelTypes(genEnc!, "Encounter"))
            {
                foreach (MethodBase m in encType.GetMethods(allDeclared).Cast<MethodBase>().Concat(encType.GetConstructors(allDeclared)))
                foreach (Type monsterType in ExtractGenericModelTypes(m, "Monster"))
                {
                    RecordActMonster(monsterType);
                }
            }
            // Include summoned minions referenced via ModelDb.Monster<T>() inside an Act's monsters (e.g. Fabricator -> Guardbot).
            while (actMonsterQueue.Count > 0)
            {
                Type summoner = actMonsterQueue.Dequeue();
                foreach (MethodBase m in summoner.GetMethods(allDeclared).Cast<MethodBase>().Concat(summoner.GetConstructors(allDeclared)))
                foreach (Type minion in ExtractGenericModelTypes(m, "Monster"))
                {
                    RecordActMonster(minion);
                }
            }

            MethodInfo? eventsGetter = AccessTools.PropertyGetter(actType, nameof(ActModel.AllEvents));
            Assert(eventsGetter != null, $"Missing AllEvents on {actType.Name}");
            foreach (Type evType in ExtractGenericModelTypes(eventsGetter!, "Event"))
            {
                if (!eventActs.TryGetValue(evType.Name, out var acts))
                {
                    acts = new HashSet<string>(StringComparer.Ordinal);
                    eventActs[evType.Name] = acts;
                }
                acts.Add(actGroup);
            }
        }

        foreach (PatchFile file in registry.PatchFiles)
        {
            foreach (PatchEntry entry in file.Entries)
            {
                switch (entry.EntityKind)
                {
                    case EntityKind.Card:
                    {
                        Type? cardType = sts2.GetType($"MegaCrit.Sts2.Core.Models.Cards.{entry.ClassName}");
                        Assert(cardType != null, $"Missing Card type {entry.ClassName}");
                        CardModel card = ModelDb.GetByIdOrNull<CardModel>(ModelDb.GetId(cardType!))
                            ?? (CardModel)Activator.CreateInstance(cardType!)!;
                        if (expectedCardGroup.TryGetValue(entry.ClassName, out string? poolGroup))
                        {
                            if (poolGroup != "Event")
                            {
                                Assert(entry.Group == poolGroup,
                                    $"{entry.EntityId} ({file.PatchVersion}) belongs to {poolGroup}CardPool, but manifest group is '{entry.Group}'");
                            }
                            else
                            {
                                // EventCardPool holds Event-rarity cards, Ancient-offered cards, and historically moved cards (e.g. Entrench from Ironclad).
                                Assert(entry.Group is "Event" or "Ancient" || (entry.EntityId == "CARD.ENTRENCH" && entry.Group == "Ironclad"),
                                    $"{entry.EntityId} ({file.PatchVersion}) belongs to EventCardPool (Rarity={card.Rarity}), unexpected group '{entry.Group}'");
                            }
                        }
                        else if (card.Rarity == CardRarity.Ancient)
                        {
                            Assert(entry.Group == "Ancient",
                                $"{entry.EntityId} ({file.PatchVersion}) has CardRarity.Ancient so group must be 'Ancient' (got '{entry.Group}')");
                        }
                        break;
                    }
                    case EntityKind.Relic:
                    case EntityKind.Ancient:
                    {
                        if (entry.EntityId.StartsWith("RELIC.", StringComparison.OrdinalIgnoreCase))
                        {
                            Type? relicType = sts2.GetType($"MegaCrit.Sts2.Core.Models.Relics.{entry.ClassName}");
                            Assert(relicType != null, $"Missing Relic type {entry.ClassName}");
                            RelicModel relic = ModelDb.GetByIdOrNull<RelicModel>(ModelDb.GetId(relicType!))
                                ?? (RelicModel)Activator.CreateInstance(relicType!)!;
                            if (relic.Rarity == RelicRarity.Ancient)
                            {
                                Assert(entry.EntityKind == EntityKind.Ancient,
                                    $"{entry.EntityId} ({file.PatchVersion}) has RelicRarity.Ancient so entityKind must be Ancient (got {entry.EntityKind})");
                                Assert(entry.Group == "Ancient",
                                    $"{entry.EntityId} ({file.PatchVersion}) has RelicRarity.Ancient so group must be Ancient (got '{entry.Group}')");
                            }
                            else
                            {
                                Assert(entry.EntityKind == EntityKind.Relic,
                                    $"{entry.EntityId} ({file.PatchVersion}) has RelicRarity.{relic.Rarity} so entityKind must be Relic (got {entry.EntityKind})");
                                if (expectedRelicGroup.TryGetValue(entry.ClassName, out string? expectedGroup))
                                {
                                    if (expectedGroup == "Event" && relic.Rarity == RelicRarity.Starter)
                                    {
                                        // Upgraded starter relics (e.g. DivineDestiny, InfusedCore) live in EventRelicPool
                                        // with RelicRarity.Starter and belong to their respective character group.
                                        string[] characterGroups = ["Fool", "Ironclad", "Silent", "Regent", "Defect", "Necrobinder"];
                                        Assert(characterGroups.Contains(entry.Group, StringComparer.Ordinal),
                                            $"{entry.EntityId} ({file.PatchVersion}) is an upgraded Starter relic, expected a character group (got '{entry.Group}')");
                                    }
                                    else if (expectedGroup == "Event")
                                    {
                                        Assert(entry.Group is "Event" or "Relic",
                                            $"{entry.EntityId} ({file.PatchVersion}) belongs to EventRelicPool (Rarity={relic.Rarity}), unexpected group '{entry.Group}'");
                                    }
                                    else
                                    {
                                        Assert(entry.Group == expectedGroup,
                                            $"{entry.EntityId} ({file.PatchVersion}) belongs to {expectedGroup} relic pool, but manifest group is '{entry.Group}'");
                                    }
                                }
                            }
                        }
                        else if (entry.EntityId.StartsWith("EVENT.", StringComparison.OrdinalIgnoreCase))
                        {
                            Type? evType = sts2.GetType($"MegaCrit.Sts2.Core.Models.Events.{entry.ClassName}");
                            Assert(evType != null && typeof(AncientEventModel).IsAssignableFrom(evType),
                                $"{entry.EntityId} ({file.PatchVersion}) marked Ancient must be AncientEventModel");
                            Assert(entry.Group == "Ancient",
                                $"{entry.EntityId} ({file.PatchVersion}) AncientEventModel must have group 'Ancient' (got '{entry.Group}')");
                        }
                        break;
                    }
                    case EntityKind.Monster:
                    {
                        Assert(monsterActs.TryGetValue(entry.ClassName, out var acts) && acts.Contains(entry.Group),
                            $"{entry.EntityId} ({file.PatchVersion}) has group '{entry.Group}', but sts2.dll places {entry.ClassName} in [{string.Join(", ", monsterActs.GetValueOrDefault(entry.ClassName) ?? [])}]");
                        break;
                    }
                    case EntityKind.Event:
                    {
                        Type? evType = sts2.GetType($"MegaCrit.Sts2.Core.Models.Events.{entry.ClassName}");
                        Assert(evType != null && !typeof(AncientEventModel).IsAssignableFrom(evType),
                            $"{entry.EntityId} ({file.PatchVersion}) marked Event must not be AncientEventModel");
                        if (eventActs.TryGetValue(entry.ClassName, out var acts) && acts.Count == 1)
                        {
                            string soleAct = acts.Single();
                            Assert(entry.Group == soleAct,
                                $"{entry.EntityId} ({file.PatchVersion}) only appears in {soleAct}, but manifest group is '{entry.Group}'");
                        }
                        else if (evType == typeof(MegaCrit.Sts2.Core.Models.Events.MuseumOfTorture))
                        {
                            // MuseumOfTorture is registered in ModelDb.AllSharedEvents but IsAllowed gates it strictly to CurrentActIndex == 1 (Act 2).
                            var liveAsm = new ArchivedGameAssembly(sts2);
                            var isAllowedBody = liveAsm.Body("Events.MuseumOfTorture", "IsAllowed");
                            Assert(isAllowedBody.Has("get_CurrentActIndex") && isAllowedBody.Integers.Contains(1),
                                "MuseumOfTorture.IsAllowed no longer gates to Act 2");
                            Assert(entry.Group == "Act2",
                                $"{entry.EntityId} ({file.PatchVersion}) is gated to Act 2 via IsAllowed, expected 'Act2' (got '{entry.Group}')");
                        }
                        else
                        {
                            Assert(entry.Group == "Event",
                                $"{entry.EntityId} ({file.PatchVersion}) is a shared/multi-act event, so group must be 'Event' (got '{entry.Group}')");
                        }
                        break;
                    }
                }
            }
        }

        // Verify exact Relic / Ancient counts after P1-5 classification fixes (25 Relics, 33 Ancients)
        int relicCount = registry.AllTimelines.Count(t => t.EntityKind == EntityKind.Relic);
        int ancientCount = registry.AllTimelines.Count(t => t.EntityKind == EntityKind.Ancient);
        Assert(relicCount == 25 && ancientCount == 33,
            $"Expected 25 Relics and 33 Ancients after classification audit, got {relicCount} Relics and {ancientCount} Ancients");

        // 3. Disadvantage presets must NOT walk across a FullRework snapshot without an explicit presetTargetVersion
        foreach (ChangeDirection mask in new[] { ChangeDirection.PlayerNerf, ChangeDirection.PlayerNerf | ChangeDirection.MixedLeansNerf })
        {
            Dictionary<string, string> preset = registry.BuildPresetByDirections(mask);
            foreach (var (entityId, chosenTarget) in preset)
            {
                EntityTimeline timeline = registry.GetTimeline(entityId)!;
                bool hasExplicitPin = timeline.Snapshots.Any(s => !string.IsNullOrWhiteSpace(s.Entry.PresetTargetVersion));
                if (hasExplicitPin) continue;

                // Walk from newest snapshot down to chosenTarget; ensure we didn't skip past an intermediate FullRework
                // whose own direction didn't match the preset mask (like EXPECT_A_FIGHT's Neutral FullRework).
                foreach (VersionSnapshot snap in timeline.Snapshots)
                {
                    if (string.Equals(snap.TargetVersion, chosenTarget, StringComparison.OrdinalIgnoreCase))
                        break;
                    Assert(snap.Tier != RollbackTier.FullRework || (snap.Directions & mask) != 0,
                        $"Preset ({mask}) walked past FullRework snapshot {entityId}@{snap.TargetVersion} to reach @{chosenTarget} without an explicit presetTargetVersion.");
                }
            }
        }

        // 4. TranslateGroup coverage for every distinct manifest group (+ Relic, Curse) & LocaleHelper third-party fallback
        var allGroups = registry.PatchFiles
            .SelectMany(f => f.Entries)
            .Select(e => e.Group)
            .Concat(["Relic", "Curse"])
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        foreach (string group in allGroups)
        {
            string zhs = TimeMachineScreenController.TranslateGroup(group, "zhs");
            Assert(!string.IsNullOrWhiteSpace(zhs) && !string.Equals(zhs, group, StringComparison.Ordinal),
                $"TranslateGroup('{group}', 'zhs') must return a localized Chinese label (got '{zhs}')");
            foreach (string nonZh in new[] { "eng", "jpn", "fra", "kor", "deu" })
            {
                Assert(TimeMachineScreenController.TranslateGroup(group, nonZh) == group,
                    $"TranslateGroup('{group}', '{nonZh}') must fall back to English group name");
            }
        }
        Assert(LocaleHelper.IsChineseLocale("zhs") && LocaleHelper.IsChineseLocale("zht") && LocaleHelper.IsChineseLocale("zh-CN") &&
               !LocaleHelper.IsChineseLocale("eng") && !LocaleHelper.IsChineseLocale("jpn") && !LocaleHelper.IsChineseLocale("fra") &&
               !LocaleHelper.IsChineseLocale(null) && !LocaleHelper.IsChineseLocale(""),
            "LocaleHelper.IsChineseLocale classification failed");

        PatchFile sampleFile = registry.PatchFiles[0];
        PatchEntry sampleEntry = sampleFile.Entries[0];
        Assert(sampleFile.GetLocalizedTitle("jpn") == sampleFile.Title["eng"] &&
               sampleFile.GetLocalizedTitle("fra") == sampleFile.Title["eng"] &&
               sampleFile.GetLocalizedTitle("zht") == sampleFile.Title["zhs"],
            "PatchFile.GetLocalizedTitle must fall back third-party locales to eng and zht to zhs");
        Assert(sampleEntry.GetLocalizedSummary("jpn") == sampleEntry.Summary["eng"] &&
               sampleEntry.GetLocalizedSummary("kor") == sampleEntry.Summary["eng"] &&
               sampleEntry.GetLocalizedSummary("zht") == sampleEntry.Summary["zhs"],
            "PatchEntry.GetLocalizedSummary must fall back third-party locales to eng and zht to zhs");
    }

    private static void TestAuditEngineRegressions(string patchesDir)
    {
        RollbackRegistry registry = LoadRealRegistry(patchesDir);
        var harmony = new Harmony("yu.SpireTimeMachine.Tests.AuditRegressions");
        DirectoryInfo tempDir = Directory.CreateTempSubdirectory("SpireTimeMachine-audit-");
        try
        {
            var profiles = new ProfileManager(registry, () => null, _ => { });
            var guard = new CompatibilityGuard();
            new DataMonsterPatcher().Install(harmony, registry, profiles, guard);
            new LocOverlayPatcher().Install(harmony, registry, profiles, guard);
            Assert(guard.IncompatibleCount == 0, $"Audit regression setup had {guard.IncompatibleCount} incompatible hooks");

            static T GetOrCreateMonster<T>() where T : MonsterModel, new()
                => ModelDb.GetByIdOrNull<MonsterModel>(ModelDb.GetId<T>()) as T ?? new T();

            // 1. Dread Delta regression: Vantom.SlipperyAmt (+2 in Dread) & TorchHeadAmalgam.StrongTackleDamage (+5 in Dread)
            var vantom = GetOrCreateMonster<Vantom>();
            MethodInfo vantomSlippery = AccessTools.PropertyGetter(typeof(Vantom), "SlipperyAmt")!;
            var torch = GetOrCreateMonster<TorchHeadAmalgam>();
            MethodInfo torchTackle = AccessTools.PropertyGetter(typeof(TorchHeadAmalgam), "StrongTackleDamage")!;

            int ReadMonsterInt(object monster, MethodInfo getter, bool asc, bool dread)
            {
                using (PreviewOverrideScope.EnterAscensionSimulation(asc))
                using (PreviewOverrideScope.EnterDreadSimulation(dread))
                    return (int)getter.Invoke(monster, null)!;
            }

            // Vanilla baselines (including Dread)
            Assert(ReadMonsterInt(vantom, vantomSlippery, asc: false, dread: false) == 8 &&
                   ReadMonsterInt(vantom, vantomSlippery, asc: true, dread: false) == 9 &&
                   ReadMonsterInt(vantom, vantomSlippery, asc: false, dread: true) == 10 &&
                   ReadMonsterInt(vantom, vantomSlippery, asc: true, dread: true) == 11,
                "Vanilla Vantom.SlipperyAmt values mismatch");
            Assert(ReadMonsterInt(torch, torchTackle, asc: false, dread: false) == 26 &&
                   ReadMonsterInt(torch, torchTackle, asc: true, dread: false) == 32 &&
                   ReadMonsterInt(torch, torchTackle, asc: false, dread: true) == 31 &&
                   ReadMonsterInt(torch, torchTackle, asc: true, dread: true) == 37,
                "Vanilla TorchHeadAmalgam.StrongTackleDamage values mismatch");

            // Historical rollbacks with Dread delta preserved
            Assert(profiles.SetEntityVersion("MONSTER.VANTOM", "0.103.2") == ProfileMutationStatus.Applied, "Enable Vantom@0.103.2");
            Assert(ReadMonsterInt(vantom, vantomSlippery, asc: false, dread: false) == 9 &&
                   ReadMonsterInt(vantom, vantomSlippery, asc: true, dread: false) == 9 &&
                   ReadMonsterInt(vantom, vantomSlippery, asc: false, dread: true) == 11 &&
                   ReadMonsterInt(vantom, vantomSlippery, asc: true, dread: true) == 11,
                "Vantom@0.103.2 must return 9 in Standard and 11 (+2 dreadDelta) in Dread");

            // Standard UI Ascension preview (no Dread simulation) must stay false for Dread
            using (PreviewOverrideScope.EnterAscensionSimulation(false))
                Assert((int)vantomSlippery.Invoke(vantom, null)! == 9, "UI Ascension preview without Dread simulation must not add Dread delta");

            Assert(profiles.SetEntityVersion("MONSTER.TORCH_HEAD_AMALGAM", "0.107.1") == ProfileMutationStatus.Applied, "Enable TorchHeadAmalgam@0.107.1");
            Assert(ReadMonsterInt(torch, torchTackle, asc: false, dread: false) == 18 &&
                   ReadMonsterInt(torch, torchTackle, asc: true, dread: false) == 19 &&
                   ReadMonsterInt(torch, torchTackle, asc: false, dread: true) == 23 &&
                   ReadMonsterInt(torch, torchTackle, asc: true, dread: true) == 24,
                "TorchHeadAmalgam@0.107.1 must return 18/19 in Standard and 23/24 (+5 dreadDelta) in Dread");

            // 2. Cross-monster preview isolation (P2-3)
            var tunneler = GetOrCreateMonster<Tunneler>();
            MethodInfo tunnelerFromBelowGetter = AccessTools.PropertyGetter(typeof(Tunneler), "FromBelowDamage")!;
            Assert(profiles.SetEntityVersion("MONSTER.TUNNELER", "0.99.1") == ProfileMutationStatus.Applied, "Enable Tunneler@0.99.1");
            Assert(ReadMonsterInt(tunneler, tunnelerFromBelowGetter, asc: false, dread: false) == 23 &&
                   ReadMonsterInt(tunneler, tunnelerFromBelowGetter, asc: true, dread: false) == 26,
                "Tunneler@0.99.1 active override must apply cumulative FromBelowDamage 23/26");
            VersionSnapshot vantomSnap = registry.GetTimeline("MONSTER.VANTOM")!.FindByTargetVersion("0.103.2")!;
            using (PreviewOverrideScope.EnterMonsterPreview(vantomSnap, forceVanilla: false))
            {
                Assert(PreviewOverrideScope.TryGetMonsterOverride("MONSTER.VANTOM", out var selfOv) && selfOv != null,
                    "TryGetMonsterOverride must match previewed monster EntityId");
                Assert(PreviewOverrideScope.TryGetMonsterOverride("MONSTER.TUNNELER", out var otherOv) && otherOv == null,
                    "TryGetMonsterOverride must return null for a different monster EntityId");
                // Reading Tunneler while previewing Vantom must return vanilla (24/28), not active Tunneler@0.99.1 (23/26) or Vantom's override!
                Assert(ReadMonsterInt(tunneler, tunnelerFromBelowGetter, asc: false, dread: false) == 24 &&
                       ReadMonsterInt(tunneler, tunnelerFromBelowGetter, asc: true, dread: false) == 28,
                    "Cross-monster preview leaked another monster's override into Tunneler");
            }

            // 3. DataMonsterPatcher DecimillipedeSegment shared abstract base + multi-subclass isolation (P2-11)
            Assert(profiles.SetEntityVersion("MONSTER.DECIMILLIPEDE_SEGMENT_FRONT", "0.99.1") == ProfileMutationStatus.Applied, "Enable Decimillipede@0.99.1");
            MonsterModel[] segments =
            [
                GetOrCreateMonster<DecimillipedeSegmentFront>(),
                GetOrCreateMonster<DecimillipedeSegmentMiddle>(),
                GetOrCreateMonster<DecimillipedeSegmentBack>()
            ];
            using (PreviewOverrideScope.EnterAscensionSimulation(false))
            {
                foreach (MonsterModel seg in segments)
                    Assert(seg.MinInitialHp == 42 && seg.MaxInitialHp == 48,
                        $"DataMonsterPatcher alone must override {seg.GetType().Name} to 42-48 (got {seg.MinInitialHp}-{seg.MaxInitialHp})");
            }
            // Verify DecimillipedeV0991Handler no longer patches MinInitialHp/MaxInitialHp redundantly
            var deciHandler = new DecimillipedeV0991Handler();
            Assert(deciHandler.CheckCompatibility(out string? deciErr) && deciErr == null, $"DecimillipedeV0991Handler compatibility failed: {deciErr}");
            var deciHarmony = new Harmony("yu.SpireTimeMachine.Tests.AuditRegressions/stm/deci-check");
            deciHandler.Install(deciHarmony, () => true);
            MethodInfo segMinHp = AccessTools.PropertyGetter(typeof(DecimillipedeSegment), nameof(DecimillipedeSegment.MinInitialHp))!;
            Assert(Harmony.GetPatchInfo(segMinHp)?.Postfixes.All(p => p.owner != deciHarmony.Id) == true,
                "DecimillipedeV0991Handler must not duplicate MinInitialHp patch already installed by DataMonsterPatcher");

            // Multi-subclass test on shared concrete getter: FlailKnight & MysteriousKnight : FlailKnight
            var subReg = new RollbackRegistry();
            subReg.LoadFromPatchFiles([new PatchFile
            {
                PatchVersion = "0.2.0", PreviousVersion = "0.1.0",
                Entries =
                [
                    new PatchEntry
                    {
                        EntityId = "MONSTER.FLAIL_KNIGHT", ClassName = "FlailKnight", EntityKind = EntityKind.Monster, Group = "Act2",
                        RollbackTo = new EntityRollbackPayload { Monster = new MonsterOverride { MinInitialHp = new MonsterIntValue { Base = 77 } } }
                    },
                    new PatchEntry
                    {
                        EntityId = "MONSTER.MYSTERIOUS_KNIGHT", ClassName = "MysteriousKnight", EntityKind = EntityKind.Monster, Group = "Act2",
                        RollbackTo = new EntityRollbackPayload { Monster = new MonsterOverride { MinInitialHp = new MonsterIntValue { Base = 88 } } }
                    }
                ]
            }]);
            var subProfiles = new ProfileManager(subReg, () => null, _ => { });
            var subHarmony = new Harmony("yu.SpireTimeMachine.Tests.AuditRegressions.MultiSub");
            FieldInfo monsterProfilesField = AccessTools.Field(typeof(DataMonsterPatcher), "_profiles")!;
            try
            {
                new DataMonsterPatcher().Install(subHarmony, subReg, subProfiles, new CompatibilityGuard());
                MethodInfo flailMinHp = AccessTools.PropertyGetter(typeof(FlailKnight), nameof(FlailKnight.MinInitialHp))!;
                int subPostfixCount = Harmony.GetPatchInfo(flailMinHp)!.Postfixes.Count(p =>
                    p.owner == subHarmony.Id || p.owner.StartsWith(subHarmony.Id + "/stm/", StringComparison.Ordinal));
                Assert(subPostfixCount == 1,
                    $"Shared base getter must attach exactly 1 DataMonsterPatcher postfix per owner tree, got {subPostfixCount}");

                var flail = GetOrCreateMonster<FlailKnight>();
                var mysterious = GetOrCreateMonster<MysteriousKnight>();

                // Only FlailKnight rolled back; MysteriousKnight stays vanilla (101)
                subProfiles.SetEntityVersion("MONSTER.FLAIL_KNIGHT", "0.1.0");
                subProfiles.SetEntityVersion("MONSTER.MYSTERIOUS_KNIGHT", "latest");
                using (PreviewOverrideScope.EnterAscensionSimulation(false))
                {
                    Assert(flail.MinInitialHp == 77 && mysterious.MinInitialHp == 101,
                        $"Partial multi-subclass rollback leaked across subclasses (Flail={flail.MinInitialHp}, Mysterious={mysterious.MinInitialHp})");
                }

                // Both rolled back independently
                subProfiles.SetEntityVersion("MONSTER.MYSTERIOUS_KNIGHT", "0.1.0");
                using (PreviewOverrideScope.EnterAscensionSimulation(false))
                {
                    Assert(flail.MinInitialHp == 77 && mysterious.MinInitialHp == 88,
                        $"Multi-subclass bindings on shared getter must resolve independently (Flail={flail.MinInitialHp}, Mysterious={mysterious.MinInitialHp})");
                }
            }
            finally
            {
                CompatibilityGuard.UninstallOwnerTree(subHarmony);
                monsterProfilesField.SetValue(null, profiles);
            }

            // 4. LocOverlayPatcher preview fallback to static CustomFallbackEntries while skipping dynamic providers (P2-7)
            //    + Chinese UI fallback for zht (non-zhs Chinese locales)
            const string customKey = "STM_AUDIT_STATIC_KEY";
            const string dynKey = "STM_AUDIT_DYNAMIC_KEY";
            LocOverlayPatcher.RegisterCustomEntry("powers", customKey, "静态中文", "Static English");
            LocOverlayPatcher.RegisterChineseUiFallback(new Dictionary<string, string>
            {
                ["SPIRE_TIME_MACHINE"] = "时光回溯",
                ["STM_SCREEN.TITLE_SHORT"] = "尖塔时光机"
            });
            Func<string, string, string, string?> dynProvider = (table, key, _) =>
                table == "powers" && key == dynKey ? "Dynamic Leak" : null;
            LocOverlayPatcher.RegisterDynamicProvider(dynProvider);
            try
            {
                var powersTable = new LocTable("powers", new Dictionary<string, string> { [dynKey] = "Vanilla Dyn" });
                Assert(powersTable.GetRawText(dynKey) == "Dynamic Leak", "Dynamic provider works outside preview");
                using (PreviewOverrideScope.EnterMonsterPreview(vantomSnap, forceVanilla: false))
                {
                    Assert(powersTable.HasEntry(customKey) && powersTable.GetRawText(customKey) == "静态中文",
                        "Preview branch must allow static CustomFallbackEntries fallback when snapshot misses");
                    Assert(powersTable.GetRawText(dynKey) == "Vanilla Dyn",
                        "Preview branch must continue skipping dynamic providers");
                }

                Assert(LocOverlayPatcher.ResolveChineseUiFallback("main_menu_ui", "SPIRE_TIME_MACHINE", "zht") == "时光回溯" &&
                       LocOverlayPatcher.ResolveChineseUiFallback("main_menu_ui", "STM_SCREEN.TITLE_SHORT", "zht") == "尖塔时光机" &&
                       LocOverlayPatcher.ResolveChineseUiFallback("main_menu_ui", "SETTINGS", "zht") == null &&
                       LocOverlayPatcher.ResolveChineseUiFallback("main_menu_ui", "SPIRE_TIME_MACHINE", "zhs") == null &&
                       LocOverlayPatcher.ResolveChineseUiFallback("main_menu_ui", "SPIRE_TIME_MACHINE", "eng") == null &&
                       LocOverlayPatcher.ResolveChineseUiFallback("main_menu_ui", "SPIRE_TIME_MACHINE", "jpn") == null,
                    "LocOverlayPatcher zht UI fallback must resolve mod main_menu_ui keys to zhs without touching vanilla keys or non-zht locales");
            }
            finally
            {
                LocOverlayPatcher.UnregisterDynamicProvider(dynProvider);
                LocOverlayPatcher.RegisterChineseUiFallback(null);
            }

            // 4b. Preview isolation verification for all 11 P2-6 metadata/availability handlers
            var handlerHarmony = new Harmony("yu.SpireTimeMachine.Tests.AuditRegressions.P26Handlers");
            try
            {
                bool globalFlag = true;
                IBalanceRollbackHandler[] p26Handlers =
                [
                    new TankV01071Handler(),
                    new WellLaidPlansV01071Handler(),
                    new BeaconOfHopeV0991Handler(),
                    new SwordSageV0991Handler(),
                    new SwordSageV01032Handler(),
                    new InfestedPrismV01032Handler(),
                    new PactsEndV01032Handler(),
                    new SicEmLegacyInstanceHandler(),
                    new MeatCleaverV01071Handler(),
                    new DiamondDiademV01071Handler(),
                    new EndlessConveyorV0991Handler(),
                    new WaterloggedScriptoriumV0991Handler(),
                    new WhisperingHollowV0991Handler()
                ];
                foreach (IBalanceRollbackHandler h in p26Handlers)
                {
                    Assert(h.CheckCompatibility(out string? err) && err == null, $"P2-6 handler {h.HandlerId} failed compatibility: {err}");
                    h.Install(handlerHarmony, () => globalFlag);
                }

                // TankPower.CanonicalVars
                MethodInfo tankVarsGetter = AccessTools.PropertyGetter(typeof(TankPower), "CanonicalVars")!;
                var tankPower = (TankPower)Activator.CreateInstance(typeof(TankPower))!;
                var tankCard = (Tank)Activator.CreateInstance(typeof(Tank))!;
                VersionSnapshot tankSnap = registry.GetTimeline("CARD.TANK")!.FindByTargetVersion("0.107.1")!;
                globalFlag = true;
                PreviewOverrideScope.BindVanilla(tankCard);
                using (PreviewOverrideScope.EnterPreviewContextFor(tankCard))
                {
                    var vars = ((IEnumerable<DynamicVar>)tankVarsGetter.Invoke(tankPower, null)!).ToDictionary(v => v.Name, v => v.BaseValue);
                    Assert(vars["DamageIncrease"] == 1.5m, $"Vanilla Tank preview leaked global 2.0x DamageIncrease (got {vars["DamageIncrease"]})");
                }
                globalFlag = false;
                PreviewOverrideScope.BindSnapshot(tankCard, tankSnap);
                using (PreviewOverrideScope.EnterPreviewContextFor(tankCard))
                {
                    var vars = ((IEnumerable<DynamicVar>)tankVarsGetter.Invoke(tankPower, null)!).ToDictionary(v => v.Name, v => v.BaseValue);
                    Assert(vars["DamageIncrease"] == 2m, $"Historical Tank@0.107.1 preview must expose 2.0x DamageIncrease (got {vars["DamageIncrease"]})");
                }

                // WellLaidPlansPower.StackType & BeaconOfHopePower.StackType
                var wlpPower = (WellLaidPlansPower)Activator.CreateInstance(typeof(WellLaidPlansPower))!;
                var wlpCard = (WellLaidPlans)Activator.CreateInstance(typeof(WellLaidPlans))!;
                VersionSnapshot wlpSnap = registry.GetTimeline("CARD.WELL_LAID_PLANS")!.FindByTargetVersion("0.107.1")!;
                globalFlag = true;
                PreviewOverrideScope.BindVanilla(wlpCard);
                using (PreviewOverrideScope.EnterPreviewContextFor(wlpCard))
                    Assert(wlpPower.StackType == PowerStackType.Single, "Vanilla WellLaidPlans preview leaked Counter StackType");
                globalFlag = false;
                PreviewOverrideScope.BindSnapshot(wlpCard, wlpSnap);
                using (PreviewOverrideScope.EnterPreviewContextFor(wlpCard))
                    Assert(wlpPower.StackType == PowerStackType.Counter, "Historical WellLaidPlans@0.107.1 preview must use Counter StackType");

                var beaconPower = (BeaconOfHopePower)Activator.CreateInstance(typeof(BeaconOfHopePower))!;
                var beaconCard = (BeaconOfHope)Activator.CreateInstance(typeof(BeaconOfHope))!;
                VersionSnapshot beaconSnap = registry.GetTimeline("CARD.BEACON_OF_HOPE")!.FindByTargetVersion("0.99.1")!;
                globalFlag = true;
                PreviewOverrideScope.BindVanilla(beaconCard);
                using (PreviewOverrideScope.EnterPreviewContextFor(beaconCard))
                    Assert(beaconPower.StackType == PowerStackType.Single, "Vanilla BeaconOfHope preview leaked Counter StackType");
                globalFlag = false;
                PreviewOverrideScope.BindSnapshot(beaconCard, beaconSnap);
                using (PreviewOverrideScope.EnterPreviewContextFor(beaconCard))
                    Assert(beaconPower.StackType == PowerStackType.Counter, "Historical BeaconOfHope@0.99.1 preview must use Counter StackType");

                // SwordSagePower.ExtraHoverTips (0.103.2 vs 0.99.1 vs vanilla)
                MethodInfo ssExtraTips = AccessTools.PropertyGetter(typeof(SwordSagePower), "ExtraHoverTips")!;
                var ssPower = (SwordSagePower)Activator.CreateInstance(typeof(SwordSagePower))!;
                var ssCard = (SwordSage)Activator.CreateInstance(typeof(SwordSage))!;
                VersionSnapshot ss103Snap = registry.GetTimeline("CARD.SWORD_SAGE")!.FindByTargetVersion("0.103.2")!;
                VersionSnapshot ss991Snap = registry.GetTimeline("CARD.SWORD_SAGE")!.FindByTargetVersion("0.99.1")!;
                globalFlag = false;
                PreviewOverrideScope.BindSnapshot(ssCard, ss103Snap);
                Assert(PreviewOverrideScope.IsVersionActiveForEntity(ssCard, "CARD.SWORD_SAGE", () => false, "0.103.2") &&
                       !PreviewOverrideScope.IsVersionActiveForEntity(ssCard, "CARD.SWORD_SAGE", () => true, "0.99.1"),
                    "SwordSage 0.103.2 preview must isolate from 0.99.1");
                PreviewOverrideScope.BindSnapshot(ssCard, ss991Snap);
                Assert(PreviewOverrideScope.IsVersionActiveForEntity(ssCard, "CARD.SWORD_SAGE", () => false, "0.99.1") &&
                       !PreviewOverrideScope.IsVersionActiveForEntity(ssCard, "CARD.SWORD_SAGE", () => true, "0.103.2"),
                    "SwordSage 0.99.1 preview must isolate from 0.103.2");
                Assert(ssExtraTips != null && ssPower != null, "SwordSagePower reflection ready");

                // InfestedPrism VitalSparkPower.CanonicalVars & ExtraHoverTips
                MethodInfo vsVarsGetter = AccessTools.PropertyGetter(typeof(VitalSparkPower), "CanonicalVars")!;
                MethodInfo vsTipsGetter = AccessTools.PropertyGetter(typeof(VitalSparkPower), "ExtraHoverTips")!;
                var vsPower = (VitalSparkPower)Activator.CreateInstance(typeof(VitalSparkPower))!;
                VersionSnapshot prism103Snap = registry.GetTimeline("MONSTER.INFESTED_PRISM")!.FindByTargetVersion("0.103.2")!;
                VersionSnapshot prism111Snap = registry.GetTimeline("MONSTER.INFESTED_PRISM")!.FindByTargetVersion("0.111.1")!;
                globalFlag = true;
                using (PreviewOverrideScope.EnterMonsterPreview(prism111Snap, forceVanilla: false))
                {
                    // Reaching vanilla VitalSparkPower.CanonicalVars (which looks up ModelDb.Affliction<Tainted>())
                    // proves the 0.103.2 EnergyVar prefix was bypassed for the 0.111.1 preview.
                    bool reachedVanillaTainted = false;
                    try
                    {
                        var vars = ((IEnumerable<DynamicVar>)vsVarsGetter.Invoke(vsPower, null)!).ToArray();
                        reachedVanillaTainted = vars.Any(v => v.Name == "AfflictionTitle");
                    }
                    catch (TargetInvocationException tie) when (tie.InnerException is KeyNotFoundException knf &&
                                                                knf.Message.Contains("AFFLICTION.TAINTED", StringComparison.Ordinal))
                    {
                        reachedVanillaTainted = true;
                    }
                    Assert(reachedVanillaTainted, "InfestedPrism@0.111.1 preview leaked 0.103.2 VitalSpark EnergyVar");
                }
                globalFlag = false;
                using (PreviewOverrideScope.EnterMonsterPreview(prism103Snap, forceVanilla: false))
                {
                    var vars = ((IEnumerable<DynamicVar>)vsVarsGetter.Invoke(vsPower, null)!).ToArray();
                    Assert(vars.Any(v => v is EnergyVar ev && ev.BaseValue == 1m),
                        "InfestedPrism@0.103.2 preview must expose EnergyVar(1)");
                    // BeforeVitalSparkExtraHoverTips builds HoverTipFactory.ForEnergy(__instance) (which looks up
                    // CARD_POOL.COLORLESS_CARD_POOL in uninitialized CLI ModelDb, unlike vanilla's AFFLICTION.TAINTED).
                    bool reachedHistoricalEnergyTip = false;
                    try
                    {
                        var tips = ((IEnumerable<IHoverTip>)vsTipsGetter.Invoke(vsPower, null)!).ToArray();
                        reachedHistoricalEnergyTip = tips.Length == 1;
                    }
                    catch (TargetInvocationException tie) when (tie.InnerException is KeyNotFoundException knf &&
                                                                knf.Message.Contains("COLORLESS_CARD_POOL", StringComparison.Ordinal))
                    {
                        reachedHistoricalEnergyTip = true;
                    }
                    Assert(reachedHistoricalEnergyTip, "InfestedPrism@0.103.2 preview must activate BeforeVitalSparkExtraHoverTips");
                }

                // SicEmPower.InstanceType across BOTH 0.111.1 AND 0.103.2 snapshots sharing CARD.SIC_EM@0.111.1 handler
                var sicPower = (SicEmPower)Activator.CreateInstance(typeof(SicEmPower))!;
                var sicCard = (SicEm)Activator.CreateInstance(typeof(SicEm))!;
                VersionSnapshot sic111Snap = registry.GetTimeline("CARD.SIC_EM")!.FindByTargetVersion("0.111.1")!;
                VersionSnapshot sic103Snap = registry.GetTimeline("CARD.SIC_EM")!.FindByTargetVersion("0.103.2")!;
                globalFlag = true;
                PreviewOverrideScope.BindVanilla(sicCard);
                using (PreviewOverrideScope.EnterPreviewContextFor(sicCard))
                    Assert(sicPower.InstanceType == PowerInstanceType.InstancedPerApplier, "Vanilla SicEm preview leaked PowerInstanceType.None");
                globalFlag = false;
                foreach (VersionSnapshot snap in new[] { sic111Snap, sic103Snap })
                {
                    PreviewOverrideScope.BindSnapshot(sicCard, snap);
                    using (PreviewOverrideScope.EnterPreviewContextFor(sicCard))
                        Assert(sicPower.InstanceType == PowerInstanceType.None, $"SicEm@{snap.TargetVersion} preview must activate shared SicEmLegacyInstanceHandler");
                }

                // PactsEnd ShouldGlowGoldInternal & DiamondDiadem ShowCounter/DisplayAmount
                var pactsCard = (PactsEnd)Activator.CreateInstance(typeof(PactsEnd))!;
                VersionSnapshot pactsSnap = registry.GetTimeline("CARD.PACTS_END")!.FindByTargetVersion("0.103.2")!;
                PreviewOverrideScope.BindVanilla(pactsCard);
                Assert(!PreviewOverrideScope.IsVersionActiveForEntity(pactsCard, "CARD.PACTS_END", () => true, "0.103.2"), "Vanilla PactsEnd preview must suppress handler");
                PreviewOverrideScope.BindSnapshot(pactsCard, pactsSnap);
                Assert(PreviewOverrideScope.IsVersionActiveForEntity(pactsCard, "CARD.PACTS_END", () => false, "0.103.2"), "Historical PactsEnd@0.103.2 preview must activate handler");

                var diadem = (DiamondDiadem)Activator.CreateInstance(typeof(DiamondDiadem))!;
                VersionSnapshot diademSnap = registry.GetTimeline("RELIC.DIAMOND_DIADEM")!.FindByTargetVersion("0.107.1")!;
                globalFlag = true;
                PreviewOverrideScope.BindVanilla(diadem);
                Assert(!diadem.ShowCounter, "Vanilla DiamondDiadem preview must not leak global ShowCounter override");
                globalFlag = false;
                PreviewOverrideScope.BindSnapshot(diadem, diademSnap);
                Assert(diadem.DisplayAmount == 0, "Historical DiamondDiadem@0.107.1 preview DisplayAmount readable cleanly");

                // MeatCleaver CookRestSiteOption.Description preview context isolation
                var meatCleaver = (MeatCleaver)Activator.CreateInstance(typeof(MeatCleaver))!;
                VersionSnapshot mcSnap = registry.GetTimeline("RELIC.MEAT_CLEAVER")!.FindByTargetVersion("0.107.1")!;
                PreviewOverrideScope.BindVanilla(meatCleaver);
                using (PreviewOverrideScope.EnterPreviewContextFor(meatCleaver))
                    Assert(!PreviewOverrideScope.IsVersionActiveForEntity(null, "RELIC.MEAT_CLEAVER", () => true, "0.107.1"),
                        "Vanilla MeatCleaver preview must suppress CookRestSiteOption +9 MaxHp override");
                PreviewOverrideScope.BindSnapshot(meatCleaver, mcSnap);
                using (PreviewOverrideScope.EnterPreviewContextFor(meatCleaver))
                    Assert(PreviewOverrideScope.IsVersionActiveForEntity(null, "RELIC.MEAT_CLEAVER", () => false, "0.107.1"),
                        "Historical MeatCleaver@0.107.1 preview must activate CookRestSiteOption +9 MaxHp override");

                // Event availability preview isolation: EndlessConveyor (105 vs 120), WaterloggedScriptorium (65 vs 55), WhisperingHollow (50 vs 44)
                var conveyor = (EndlessConveyor)Activator.CreateInstance(typeof(EndlessConveyor))!;
                var scriptorium = (WaterloggedScriptorium)Activator.CreateInstance(typeof(WaterloggedScriptorium))!;
                var hollow = (WhisperingHollow)Activator.CreateInstance(typeof(WhisperingHollow))!;
                VersionSnapshot conveyorSnap = registry.GetTimeline("EVENT.ENDLESS_CONVEYOR")!.FindByTargetVersion("0.99.1")!;
                VersionSnapshot scriptoriumSnap = registry.GetTimeline("EVENT.WATERLOGGED_SCRIPTORIUM")!.FindByTargetVersion("0.99.1")!;
                VersionSnapshot hollowSnap = registry.GetTimeline("EVENT.WHISPERING_HOLLOW")!.FindByTargetVersion("0.99.1")!;
                static IRunState MakeRunWithGold(int gold)
                {
                    var player = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
                    player.Gold = gold;
                    var state = (RunState)RuntimeHelpers.GetUninitializedObject(typeof(RunState));
                    AccessTools.Field(typeof(RunState), "_players")!.SetValue(state, new List<Player> { player });
                    return state;
                }
                var p110 = MakeRunWithGold(110); // >=105 (0.99.1), <120 (vanilla)
                var p60 = MakeRunWithGold(60);   // >=55 (vanilla), <65 (0.99.1)
                var p46 = MakeRunWithGold(46);   // >=44 (vanilla), <50 (0.99.1)

                globalFlag = true;
                PreviewOverrideScope.BindVanilla(conveyor);
                Assert(!conveyor.IsAllowed(p110), "Vanilla EndlessConveyor preview leaked 105 Gold threshold");
                PreviewOverrideScope.BindVanilla(scriptorium);
                Assert(scriptorium.IsAllowed(p60), "Vanilla WaterloggedScriptorium preview leaked 65 Gold threshold");
                PreviewOverrideScope.BindVanilla(hollow);
                Assert(hollow.IsAllowed(p46), "Vanilla WhisperingHollow preview leaked 50 Gold threshold");

                globalFlag = false;
                PreviewOverrideScope.BindSnapshot(conveyor, conveyorSnap);
                Assert(conveyor.IsAllowed(p110), "Historical EndlessConveyor@0.99.1 preview must allow 110 Gold (>=105)");
                PreviewOverrideScope.BindSnapshot(scriptorium, scriptoriumSnap);
                Assert(!scriptorium.IsAllowed(p60), "Historical WaterloggedScriptorium@0.99.1 preview must require 65 Gold");
                PreviewOverrideScope.BindSnapshot(hollow, hollowSnap);
                Assert(!hollow.IsAllowed(p46), "Historical WhisperingHollow@0.99.1 preview must require 50 Gold");
            }
            finally
            {
                CompatibilityGuard.UninstallOwnerTree(handlerHarmony);
            }

            // 5. CompatibilityGuard tooltip concise reason vs full stack trace log (P2-9)
            var tipGuard = new CompatibilityGuard();
            var tipHarmony = new Harmony("yu.SpireTimeMachine.Tests.AuditRegressions.TipGuard");
            var loggedMessages = new List<string>();
            EntityTimeline axebotTimeline = registry.GetTimeline("MONSTER.AXEBOT")!;
            tipGuard.InstallForSnapshots(tipHarmony, axebotTimeline, "TestComp", _ => true,
                _ => throw new InvalidOperationException("concise UI message"), loggedMessages.Add);
            Assert(loggedMessages.Count == 1 && loggedMessages[0].Contains("InvalidOperationException: concise UI message") &&
                   loggedMessages[0].Contains("at SpireTimeMachine.Tests"),
                "CompatibilityGuard log callback must receive full exception details with stack trace");
            foreach (VersionSnapshot snap in axebotTimeline.Snapshots)
            {
                string? uiMsg = tipGuard.GetStatus(axebotTimeline.EntityId, snap.TargetVersion).Message;
                Assert(uiMsg == "InvalidOperationException: concise UI message",
                    $"UI tooltip message for {axebotTimeline.EntityId}@{snap.TargetVersion} leaked stack trace or prefix: '{uiMsg}'");
            }
            CompatibilityGuard.UninstallOwnerTree(tipHarmony);

            // 6. RunBindingStore retention cap (P3-6)
            string capPath = Path.Combine(tempDir.FullName, "capped_bindings.json");
            var cappedStore = new RunBindingStore(capPath, _ => { }, maxRetainedBindings: 5);
            string baseGroup = RunBindingStore.Group("CAPSEED", false, 0, 0, [1]);
            for (long t = 100; t < 108; t++)
            {
                Assert(cappedStore.Record(RunBindingStore.Key(baseGroup, t), new Dictionary<string, string> { ["CARD.LULLABY"] = "0.113.0" }).GetAwaiter().GetResult(),
                    $"Record failed for startTime {t}");
            }
            cappedStore.WhenIdle.GetAwaiter().GetResult();
            Assert(cappedStore.Count == 5, $"Expected in-memory retention cap of 5, got {cappedStore.Count}");
            var reloadedCap = new RunBindingStore(capPath, _ => { }, maxRetainedBindings: 5);
            Assert(reloadedCap.Count == 5, $"Expected persisted retention cap of 5, got {reloadedCap.Count}");
            for (long t = 100; t < 103; t++)
                Assert(reloadedCap.Find(RunBindingStore.Key(baseGroup, t)) == null, $"Oldest binding {t} should have been pruned");
            for (long t = 103; t < 108; t++)
                Assert(reloadedCap.Find(RunBindingStore.Key(baseGroup, t)) != null, $"Recent binding {t} should have been retained");

            // 7. Doormaker coordinator NMapPointHistoryHoverTip + BossNodeSpineResource guard + third-party locale fallback
            Assert(DoormakerRollbackCoordinator.CheckCompatibility(out string? dmErr) && dmErr == null,
                $"DoormakerRollbackCoordinator compatibility failed: {dmErr}");
            var dmHarmony = new Harmony("yu.SpireTimeMachine.Tests.AuditRegressions.Doormaker");
            try
            {
                bool activeDm = true;
                DoormakerRollbackCoordinator.InstallForOwner(dmHarmony, DoormakerRollbackCoordinator.DoormakerMode.V1032ThreePhase, () => activeDm);
                MethodInfo hoverReady = AccessTools.Method(typeof(NMapPointHistoryHoverTip), nameof(NMapPointHistoryHoverTip._Ready), Type.EmptyTypes)!;
                Patches? hoverPatches = Harmony.GetPatchInfo(hoverReady);
                Assert(hoverPatches != null && hoverPatches.Prefixes.Count >= 1 && hoverPatches.Finalizers.Count >= 1,
                    "DoormakerRollbackCoordinator must patch NMapPointHistoryHoverTip._Ready with Prefix + Finalizer");
                MethodInfo spineGetter = AccessTools.PropertyGetter(typeof(AeonglassBoss), nameof(AeonglassBoss.BossNodeSpineResource))!;
                Assert(Harmony.GetPatchInfo(spineGetter)?.Prefixes.Count >= 1,
                    "DoormakerRollbackCoordinator must install defensive Prefix on AeonglassBoss.BossNodeSpineResource");
                DoormakerRollbackCoordinator.SetDreadOverrideForTests(() => false);
                AeonglassBoss bossEncounter = ModelDb.GetByIdOrNull<EncounterModel>(ModelDb.GetId<AeonglassBoss>()) as AeonglassBoss ?? new AeonglassBoss();
                Assert(bossEncounter.BossNodeSpineResource == null, "AeonglassBoss.BossNodeSpineResource must safely return null when Doormaker is active");
                Assert(LocOverlayPatcher.ResolveCustomOrDynamic("encounters", "AEONGLASS_BOSS.title", "jpn") == "The Doormaker" &&
                       LocOverlayPatcher.ResolveCustomOrDynamic("encounters", "AEONGLASS_BOSS.title", "fra") == "The Doormaker" &&
                       LocOverlayPatcher.ResolveCustomOrDynamic("encounters", "AEONGLASS_BOSS.title", "zht") == "门扉缔造者",
                    "Doormaker dynamic encounter localization must fall back third-party locales to English and zht to Chinese");
            }
            finally
            {
                DoormakerRollbackCoordinator.SetDreadOverrideForTests(null);
                CompatibilityGuard.UninstallOwnerTree(dmHarmony);
            }
        }
        finally
        {
            CompatibilityGuard.UninstallOwnerTree(harmony);
            tempDir.Delete(recursive: true);
        }
    }

    private static IEnumerable<Type> ExtractGenericModelTypes(MethodBase method, string modelDbMethodName)
    {
        MethodBody? body = method.GetMethodBody();
        byte[]? il = body?.GetILAsByteArray();
        if (il == null) yield break;

        Module module = method.Module;
        Type[] typeArgs = method.DeclaringType?.IsGenericType == true ? method.DeclaringType.GetGenericArguments() : Type.EmptyTypes;
        Type[] methodArgs = method.IsGenericMethod ? method.GetGenericArguments() : Type.EmptyTypes;

        int i = 0;
        while (i < il.Length)
        {
            OpCode op;
            byte code = il[i++];
            if (code == 0xFE)
            {
                if (i >= il.Length) break;
                op = MultiByteOpCodes[il[i++]];
            }
            else
            {
                op = SingleByteOpCodes[code];
            }

            switch (op.OperandType)
            {
                case OperandType.InlineNone:
                    break;
                case OperandType.ShortInlineBrTarget:
                case OperandType.ShortInlineI:
                case OperandType.ShortInlineVar:
                    i += 1;
                    break;
                case OperandType.InlineVar:
                    i += 2;
                    break;
                case OperandType.InlineI:
                case OperandType.InlineBrTarget:
                case OperandType.ShortInlineR:
                case OperandType.InlineSig:
                case OperandType.InlineString:
                case OperandType.InlineField:
                case OperandType.InlineType:
                case OperandType.InlineTok:
                    i += 4;
                    break;
                case OperandType.InlineMethod:
                    if (i + 4 <= il.Length)
                    {
                        int token = BitConverter.ToInt32(il, i);
                        i += 4;
                        MethodBase? resolved = null;
                        try { resolved = module.ResolveMethod(token, typeArgs, methodArgs); }
                        catch { }
                        if (resolved is MethodInfo mi &&
                            mi.DeclaringType == typeof(ModelDb) &&
                            mi.Name == modelDbMethodName &&
                            mi.IsGenericMethod)
                        {
                            yield return mi.GetGenericArguments()[0];
                        }
                    }
                    break;
                case OperandType.InlineI8:
                case OperandType.InlineR:
                    i += 8;
                    break;
                case OperandType.InlineSwitch:
                    if (i + 4 <= il.Length)
                    {
                        int count = BitConverter.ToInt32(il, i);
                        i += 4 + count * 4;
                    }
                    break;
            }
        }
    }

    private static readonly OpCode[] SingleByteOpCodes = BuildOpCodeTable(singleByte: true);
    private static readonly OpCode[] MultiByteOpCodes = BuildOpCodeTable(singleByte: false);

    private static OpCode[] BuildOpCodeTable(bool singleByte)
    {
        var table = new OpCode[256];
        foreach (FieldInfo field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.GetValue(null) is not OpCode op) continue;
            ushort val = unchecked((ushort)op.Value);
            if (singleByte && val < 0x100) table[val] = op;
            else if (!singleByte && (val & 0xFF00) == 0xFE00) table[val & 0xFF] = op;
        }
        return table;
    }
}
