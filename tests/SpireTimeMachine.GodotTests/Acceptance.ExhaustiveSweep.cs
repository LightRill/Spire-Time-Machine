using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.Encounters;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Models.Potions;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Unlocks;
using SpireTimeMachine.Core;
using SpireTimeMachine.Core.Models;
using SpireTimeMachine.Engine;
using SpireTimeMachine.Engine.LegacyModels;

public partial class Acceptance
{
    private static readonly PropertyInfo? CardSelectionPromptProp =
        AccessTools.Property(typeof(CardModel), "SelectionScreenPrompt");
    private static readonly PropertyInfo? RelicSelectionPromptProp =
        AccessTools.Property(typeof(RelicModel), "SelectionScreenPrompt");
    private static readonly PropertyInfo? PowerSelectionPromptProp =
        AccessTools.Property(typeof(PowerModel), "SelectionScreenPrompt");
    private static readonly MethodInfo? EventSetOwnerProp =
        AccessTools.PropertySetter(typeof(EventModel), nameof(EventModel.Owner));
    private static readonly MethodInfo? EventSetRngProp =
        AccessTools.PropertySetter(typeof(EventModel), nameof(EventModel.Rng));
    private static readonly MethodInfo? PowerIconGetter =
        AccessTools.PropertyGetter(typeof(PowerModel), nameof(PowerModel.Icon));
    private static readonly HashSet<string> MissingFoolIcons = new(StringComparer.Ordinal)
    {
        "AIM_POWER", "ALL_IS_WELL_POWER", "ARCHERY_POWER", "CHO_BARBS_POWER",
        "EXPLOSIVE_ARROWS_POWER", "HONING_POWER", "IMPALED_POWER", "KI_VERSE_POWER",
        "LULLABY_POWER", "MOTIF_POWER", "MYTHIC_FORM_POWER", "QUIETUS_POWER",
        "SERRATED_ARROWS_POWER", "SHOW_OFF_POWER", "SIMPLETON_POWER", "SONG_PATH_POWER",
        "STRETCH_POWER", "TUNE_POWER", "VIOLENT_CHORD_POWER"
    };
    private static readonly HashSet<string> ObservedMissingIcons = new(StringComparer.Ordinal);

    private static bool BeforeVanillaMissingPowerIcon(PowerModel __instance, ref Texture2D? __result)
    {
        if (ResourceLoader.Exists(__instance.PackedIconPath)) return true;
        string id = __instance.Id.Entry;
        Check(MissingFoolIcons.Contains(id), $"Unexpected missing power icon {id}: {__instance.PackedIconPath}");
        ObservedMissingIcons.Add(id);
        __result = null;
        return false;
    }

    private static async Task VerifyExhaustiveCatalogSweep()
    {
        var runtime = PatchOrchestrator.Instance;
        var registry = runtime.Registry;
        var profiles = runtime.Profiles;
        string originalLanguage = LocManager.Instance.Language;
        var failures = new List<string>();
        int cardsChecked = 0;
        int relicsChecked = 0;
        int ancientsChecked = 0;
        int eventsChecked = 0;
        int monstersChecked = 0;
        int powersChecked = 0;
        int potionsChecked = 0;
        int dataAssertions = 0;

        static void CheckBestiaryMoveNames(MonsterModel monster, VersionSnapshot? snapshot, string lang, string tag, List<string> errors)
        {
            var names = monster.GenerateBestiaryMoveList(null).Select(move => move.displayName).ToArray();
            foreach (string name in names)
            {
                AssertCleanText(errors, $"{tag}.Move", name);
                if (name.EndsWith("_MOVE", StringComparison.Ordinal)) errors.Add($"{tag}: untranslated move {name}");
            }
            string[] required = monster switch
            {
                StmLegacyDoormakerV1032 => lang == "eng" ? ["Hunger", "Scrutiny", "Grasp"] : ["饥饿", "细看", "紧握"],
                SkulkingColony when snapshot?.TargetVersion == "0.103.2" => [lang == "eng" ? "Smash" : "重击"],
                _ => []
            };
            foreach (string name in required)
                if (!names.Contains(name)) errors.Add($"{tag}: expected bestiary move {name}");
        }

        static int ExpectedMonsterInt(MonsterModel monster, MonsterIntValue spec, bool asc)
        {
            int expected = asc && spec.Ascension.HasValue ? spec.Ascension.Value : spec.Base;
            if (!string.IsNullOrWhiteSpace(spec.AddInstanceProperty))
            {
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                if (monster.GetType().GetProperty(spec.AddInstanceProperty, flags)?.GetValue(monster) is int extra)
                    expected += extra;
            }
            return expected;
        }

        static void AssertCleanText(List<string> errors, string context, string? text, bool allowEmpty = false)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                if (!allowEmpty) errors.Add($"{context}: empty text");
                return;
            }
            if (text.Contains('{') || text.Contains('}'))
                errors.Add($"{context}: unresolved placeholder -> {text}");
            if (text.Contains("MISSING", StringComparison.Ordinal) || text.Contains("LOC_ERROR", StringComparison.OrdinalIgnoreCase))
                errors.Add($"{context}: missing loc marker -> {text}");
            foreach (string tag in new[] { "gold", "blue", "red", "green", "purple" })
            {
                int opens = 0, closes = 0, pos = 0;
                string openTok = "[" + tag + "]", closeTok = "[/" + tag + "]";
                while ((pos = text.IndexOf(openTok, pos, StringComparison.Ordinal)) >= 0) { opens++; pos += openTok.Length; }
                pos = 0;
                while ((pos = text.IndexOf(closeTok, pos, StringComparison.Ordinal)) >= 0) { closes++; pos += closeTok.Length; }
                if (opens != closes)
                    errors.Add($"{context}: unbalanced [{tag}] ({opens} open vs {closes} close) -> {text}");
            }
        }

        static void InspectHoverTips(List<string> errors, string context, IEnumerable<IHoverTip> tips, int depth = 0)
        {
            if (depth > 2) return;
            foreach (IHoverTip tip in tips)
            {
                if (tip is HoverTip ht)
                {
                    if (!string.IsNullOrEmpty(ht.Title)) AssertCleanText(errors, $"{context}.HoverTip.Title", ht.Title);
                    AssertCleanText(errors, $"{context}.HoverTip({ht.Id}).Desc", ht.Description, allowEmpty: true);
                }
                else if (tip is CardHoverTip cht)
                {
                    AssertCleanText(errors, $"{context}.CardTip({cht.Card.Id}).Title", cht.Card.Title);
                    AssertCleanText(errors, $"{context}.CardTip({cht.Card.Id}).Desc", cht.Card.GetDescriptionForPile(PileType.None));
                    if (depth == 0)
                        InspectHoverTips(errors, $"{context}.CardTip({cht.Card.Id})", cht.Card.HoverTips, depth + 1);
                }
            }
        }

        static (RunState Run, Player Solo, Player Ally) CreateRichRun(bool multiplayer, int actIndex = 0)
        {
            var solo = Player.CreateForNewRun<Ironclad>(UnlockState.all, 1);
            var ally = Player.CreateForNewRun<Silent>(UnlockState.all, 2);
            Player[] players = multiplayer ? [solo, ally] : [solo];
            var run = RunState.CreateForTest(players: players, seed: multiplayer ? "STM-SWEEP-MP" : "STM-SWEEP-SP");
            run.CurrentActIndex = actIndex;
            foreach (ActModel act in run.Acts)
                act.GenerateRooms(run.Rng.UpFront, UnlockState.all, isMultiplayer: multiplayer);
            foreach (Player p in players)
            {
                p.Gold = 350;
                p.Creature.SetCurrentHpInternal(Math.Max(1, p.Creature.MaxHp - 15));
                var deck = PileType.Deck.GetPile(p);
                deck.AddInternal(run.CreateCard<Inflame>(p), silent: true);
                deck.AddInternal(run.CreateCard<DemonForm>(p), silent: true);
                deck.AddInternal(run.CreateCard<Bash>(p), silent: true);
                deck.AddInternal(run.CreateCard<Discovery>(p), silent: true);
                p.AddRelicInternal(ModelDb.Relic<Lantern>().ToMutable(), silent: true);
                p.AddRelicInternal(ModelDb.Relic<BagOfPreparation>().ToMutable(), silent: true);
                p.AddPotionInternal(ModelDb.Potion<FirePotion>().ToMutable(), silent: true);
            }
            return (run, solo, ally);
        }

        var sweepHarmony = new Harmony("stm.acceptance.exhaustive_sweep");
        ObservedMissingIcons.Clear();
        sweepHarmony.Patch(PowerIconGetter ?? throw new MissingMemberException("PowerModel.Icon"),
            prefix: new HarmonyMethod(typeof(Acceptance), nameof(BeforeVanillaMissingPowerIcon)));

        try
        {
            foreach (string lang in new[] { "eng", "zhs" })
            {
                LocManager.Instance.SetLanguage(lang);

                // 1. ALL CARDS (all non-disabled snapshots + latest, base + upgraded, live + preview, + HoverTips)
                {
                    var (run, player, _) = CreateRichRun(multiplayer: false);
                    RunManager.Instance.SetUpTest(run, new NetSingleplayerGameService(), shouldSave: false);
                    var fight = new CombatState(ModelDb.Encounter<AeonglassBoss>().ToMutable(), run);
                    fight.AddPlayer(player);
                    var enemy = fight.CreateCreature(ModelDb.Monster<DampCultist>().ToMutable(), CombatSide.Enemy, null);
                    fight.AddCreature(enemy);
                    try
                    {
                        foreach (EntityTimeline tl in registry.AllTimelines.Where(t => t.EntityKind == EntityKind.Card))
                        {
                            var versions = new List<VersionSnapshot?> { null };
                            versions.AddRange(tl.Snapshots);
                            foreach (VersionSnapshot? snap in versions)
                            {
                                string tag = $"{lang} {tl.EntityId}@{snap?.TargetVersion ?? "latest"}";
                                try
                                {
                                    profiles.EnterRunOverride(snap == null
                                        ? new Dictionary<string, string>()
                                        : new Dictionary<string, string> { [tl.EntityId] = snap.TargetVersion });

                                    CardModel canonical = ModelDb.GetById<CardModel>(ModelId.Deserialize(tl.EntityId));
                                    if (snap?.IsDisabledInVersion == true)
                                    {
                                        // Disabled-in-version entities must still remain Compendium-safe
                                        var disabledCard = (CardModel)canonical.MutableClone();
                                        disabledCard.Owner = player;
                                        AssertCleanText(failures, $"{tag}(disabled).Title", disabledCard.Title);
                                        AssertCleanText(failures, $"{tag}(disabled).Desc", disabledCard.GetDescriptionForPile(PileType.None));
                                        cardsChecked++;
                                        continue;
                                    }

                                    CardOverride? co = snap?.Entry.RollbackTo.Card;
                                    foreach (bool upgraded in new[] { false, true })
                                    {
                                        var liveCard = (CardModel)canonical.MutableClone();
                                        liveCard.Owner = player;
                                        if (upgraded && liveCard.IsUpgradable)
                                        {
                                            liveCard.UpgradeInternal(silent: true);
                                            liveCard.FinalizeUpgradeInternal();
                                        }
                                        string suffix = upgraded ? "+" : "";
                                        AssertCleanText(failures, $"{tag}{suffix}.Title", liveCard.Title);
                                        AssertCleanText(failures, $"{tag}{suffix}.Desc", liveCard.GetDescriptionForPile(PileType.None));
                                        AssertCleanText(failures, $"{tag}{suffix}.CombatDesc", liveCard.GetDescriptionForPile(PileType.Hand, enemy));
                                        if (!upgraded && liveCard.IsUpgradable)
                                            AssertCleanText(failures, $"{tag}.UpgradePreview", liveCard.GetDescriptionForUpgradePreview());
                                        if (!upgraded && LocString.Exists("cards", liveCard.Id.Entry + ".selectionScreenPrompt") &&
                                            CardSelectionPromptProp?.GetValue(liveCard) is LocString prompt)
                                        {
                                            prompt.Add("Amount", 2m);
                                            AssertCleanText(failures, $"{tag}.Prompt", prompt.GetFormattedText());
                                        }
                                        InspectHoverTips(failures, $"{tag}{suffix}", liveCard.HoverTips);

                                        // Preview clone isolation check
                                        CardModel? previewCard = PreviewOverrideScope.CreatePreviewCard(
                                            tl.EntityId, snap, forceVanilla: snap == null, upgraded: upgraded);
                                        if (previewCard == null)
                                        {
                                            failures.Add($"{tag}{suffix}.PreviewCard: null");
                                        }
                                        else
                                        {
                                            AssertCleanText(failures, $"{tag}{suffix}.PreviewTitle", previewCard.Title);
                                            AssertCleanText(failures, $"{tag}{suffix}.PreviewDesc", previewCard.GetDescriptionForPile(PileType.None));
                                            InspectHoverTips(failures, $"{tag}{suffix}.Preview", previewCard.HoverTips);
                                        }

                                        // Runtime rollback data truth verification (once per snapshot in eng)
                                        if (lang == "eng" && co != null)
                                        {
                                            if (!upgraded)
                                            {
                                                if (co.EnergyCost.HasValue && liveCard.EnergyCost.Canonical != co.EnergyCost.Value)
                                                    failures.Add($"{tag}.EnergyCost: expected {co.EnergyCost.Value}, got {liveCard.EnergyCost.Canonical}");
                                                if (co.StarCost.HasValue && liveCard.CanonicalStarCost != co.StarCost.Value)
                                                    failures.Add($"{tag}.StarCost: expected {co.StarCost.Value}, got {liveCard.CanonicalStarCost}");
                                                if (!string.IsNullOrEmpty(co.Rarity) && !string.Equals(liveCard.Rarity.ToString(), co.Rarity, StringComparison.OrdinalIgnoreCase))
                                                    failures.Add($"{tag}.Rarity: expected {co.Rarity}, got {liveCard.Rarity}");
                                                if (co.CanonicalVars != null)
                                                {
                                                    foreach (var (k, v) in co.CanonicalVars)
                                                    {
                                                        if (!liveCard.DynamicVars.TryGetValue(k, out var dv))
                                                            failures.Add($"{tag}.DynamicVars[{k}]: missing");
                                                        else if (dv.BaseValue != v)
                                                            failures.Add($"{tag}.DynamicVars[{k}]: expected {v}, got {dv.BaseValue}");
                                                        dataAssertions++;
                                                    }
                                                }
                                                if (co.AddKeywords != null)
                                                {
                                                    foreach (string kw in co.AddKeywords)
                                                        if (Enum.TryParse<CardKeyword>(kw, true, out var parsed) && !liveCard.Keywords.Contains(parsed))
                                                            failures.Add($"{tag}.AddKeyword({kw}): missing on liveCard");
                                                }
                                                if (co.RemoveKeywords != null)
                                                {
                                                    foreach (string kw in co.RemoveKeywords)
                                                        if (Enum.TryParse<CardKeyword>(kw, true, out var parsed) && liveCard.Keywords.Contains(parsed))
                                                            failures.Add($"{tag}.RemoveKeyword({kw}): still present on liveCard");
                                                }
                                                if (!string.IsNullOrEmpty(co.PortraitResPath))
                                                {
                                                    if (liveCard.Portrait == null) failures.Add($"{tag}.Portrait: null");
                                                    if (previewCard != null && previewCard.Portrait == null) failures.Add($"{tag}.PreviewPortrait: null");
                                                }
                                                if (previewCard != null)
                                                {
                                                    if (co.EnergyCost.HasValue && previewCard.EnergyCost.Canonical != co.EnergyCost.Value)
                                                        failures.Add($"{tag}.PreviewEnergyCost: expected {co.EnergyCost.Value}, got {previewCard.EnergyCost.Canonical}");
                                                    if (!string.IsNullOrEmpty(co.Rarity) && !string.Equals(previewCard.Rarity.ToString(), co.Rarity, StringComparison.OrdinalIgnoreCase))
                                                        failures.Add($"{tag}.PreviewRarity: expected {co.Rarity}, got {previewCard.Rarity}");
                                                }
                                                dataAssertions++;
                                            }
                                            else if (liveCard.IsUpgradable)
                                            {
                                                if (co.UpgradeAddKeywords != null)
                                                {
                                                    foreach (string kw in co.UpgradeAddKeywords)
                                                        if (Enum.TryParse<CardKeyword>(kw, true, out var parsed) && !liveCard.Keywords.Contains(parsed))
                                                            failures.Add($"{tag}+.UpgradeAddKeyword({kw}): missing");
                                                }
                                                if (co.UpgradeRemoveKeywords != null)
                                                {
                                                    foreach (string kw in co.UpgradeRemoveKeywords)
                                                        if (Enum.TryParse<CardKeyword>(kw, true, out var parsed) && liveCard.Keywords.Contains(parsed))
                                                            failures.Add($"{tag}+.UpgradeRemoveKeyword({kw}): still present");
                                                }
                                                dataAssertions++;
                                            }
                                        }
                                    }
                                    cardsChecked++;
                                }
                                catch (Exception ex)
                                {
                                    failures.Add($"{tag}: {ex.GetType().Name}: {ex.Message}");
                                }
                            }
                        }
                    }
                    finally
                    {
                        profiles.ExitRunOverride();
                        RunManager.Instance.CleanUp(graceful: false);
                    }
                }

                // 2. ALL RELICS & ANCIENT BLESSINGS (Description + DynamicEventDescription + SelectionPrompt + HoverTips + Preview)
                {
                    var (run, player, _) = CreateRichRun(multiplayer: false);
                    RunManager.Instance.SetUpTest(run, new NetSingleplayerGameService(), shouldSave: false);
                    try
                    {
                        foreach (EntityTimeline tl in registry.AllTimelines.Where(t => t.EntityId.StartsWith("RELIC.", StringComparison.OrdinalIgnoreCase)))
                        {
                            var versions = new List<VersionSnapshot?> { null };
                            versions.AddRange(tl.Snapshots);
                            foreach (VersionSnapshot? snap in versions)
                            {
                                string tag = $"{lang} {tl.EntityId}@{snap?.TargetVersion ?? "latest"}";
                                try
                                {
                                    profiles.EnterRunOverride(snap == null
                                        ? new Dictionary<string, string>()
                                        : new Dictionary<string, string> { [tl.EntityId] = snap.TargetVersion });

                                    RelicModel relic = ModelDb.GetById<RelicModel>(ModelId.Deserialize(tl.EntityId)).ToMutable();
                                    relic.Owner = player;
                                    AssertCleanText(failures, $"{tag}.Title", relic.Title.GetFormattedText());
                                    AssertCleanText(failures, $"{tag}.Desc", relic.DynamicDescription.GetFormattedText());
                                    AssertCleanText(failures, $"{tag}.EventDesc", relic.DynamicEventDescription.GetFormattedText());
                                    if (snap?.IsDisabledInVersion == true)
                                    {
                                        relicsChecked++;
                                        continue;
                                    }
                                    if (LocString.Exists("relics", relic.Id.Entry + ".selectionScreenPrompt") &&
                                        RelicSelectionPromptProp?.GetValue(relic) is LocString prompt)
                                        AssertCleanText(failures, $"{tag}.Prompt", prompt.GetFormattedText());
                                    InspectHoverTips(failures, tag, relic.HoverTips);

                                    RelicModel? preview = PreviewOverrideScope.CreatePreviewRelic(tl.EntityId, snap, forceVanilla: snap == null);
                                    if (preview == null)
                                    {
                                        failures.Add($"{tag}.PreviewRelic: null");
                                    }
                                    else
                                    {
                                        AssertCleanText(failures, $"{tag}.PreviewDesc", preview.DynamicDescription.GetFormattedText());
                                        AssertCleanText(failures, $"{tag}.PreviewEventDesc", preview.DynamicEventDescription.GetFormattedText());
                                    }

                                    if (lang == "eng" && snap?.Entry.RollbackTo.Relic is { } ro)
                                    {
                                        if (!string.IsNullOrEmpty(ro.Rarity))
                                        {
                                            if (!string.Equals(relic.Rarity.ToString(), ro.Rarity, StringComparison.OrdinalIgnoreCase))
                                                failures.Add($"{tag}.Rarity: expected {ro.Rarity}, got {relic.Rarity}");
                                            if (preview != null && !string.Equals(preview.Rarity.ToString(), ro.Rarity, StringComparison.OrdinalIgnoreCase))
                                                failures.Add($"{tag}.PreviewRarity: expected {ro.Rarity}, got {preview.Rarity}");
                                            dataAssertions++;
                                        }
                                        if (ro.CanonicalVars != null)
                                        {
                                            foreach (var (k, v) in ro.CanonicalVars)
                                            {
                                                if (!relic.DynamicVars.TryGetValue(k, out var dv))
                                                    failures.Add($"{tag}.DynamicVars[{k}]: missing");
                                                else if (dv.BaseValue != v)
                                                    failures.Add($"{tag}.DynamicVars[{k}]: expected {v}, got {dv.BaseValue}");
                                                if (preview != null && (!preview.DynamicVars.TryGetValue(k, out var pdv) || pdv.BaseValue != v))
                                                    failures.Add($"{tag}.PreviewDynamicVars[{k}]: expected {v}");
                                                dataAssertions++;
                                            }
                                        }
                                    }
                                    relicsChecked++;
                                }
                                catch (Exception ex)
                                {
                                    failures.Add($"{tag}: {ex.GetType().Name}: {ex.Message}");
                                }
                            }
                        }
                    }
                    finally
                    {
                        profiles.ExitRunOverride();
                        RunManager.Instance.CleanUp(graceful: false);
                    }
                }

                // 3. ALL REAL ANCIENT ENCOUNTERS (ModelDb.AllAncients) across every historical era pin & all 3 Acts
                // Catches every Ancient event choice button (Neow, Vakuu, Orobas, Darv, Tezcatara, Pael, Tanx, etc.)!
                foreach (string pin in new[] { "latest", "0.113.0", "0.111.1", "0.107.1", "0.103.2", "0.99.1" })
                {
                    var selection = pin == "latest"
                        ? new Dictionary<string, string>()
                        : registry.BuildPresetPinToVersion(pin);
                    profiles.EnterRunOverride(selection);
                    try
                    {
                        foreach (int actIndex in new[] { 0, 1, 2 })
                        {
                            var (run, player, _) = CreateRichRun(multiplayer: false, actIndex: actIndex);
                            RunManager.Instance.SetUpTest(run, new NetSingleplayerGameService(), shouldSave: false);
                            try
                            {
                                foreach (AncientEventModel canonicalAncient in ModelDb.AllAncients)
                                {
                                    string tag = $"{lang} ANCIENT.{canonicalAncient.Id.Entry}@pin:{pin}:act{actIndex + 1}";
                                    try
                                    {
                                        if (actIndex == 0)
                                        {
                                            var ancient = (AncientEventModel)canonicalAncient.ToMutable();
                                            EventSetOwnerProp!.Invoke(ancient, [player]);
                                            EventSetRngProp!.Invoke(ancient, [new Rng(42)]);
                                            int optionIndex = 0;
                                            foreach (EventOption opt in ancient.AllPossibleOptions)
                                            {
                                                string oTag = $"{tag}.AllOpt[{optionIndex++}:{opt.Relic?.Id.Entry ?? opt.TextKey}]";
                                                AssertCleanText(failures, $"{oTag}.Title", opt.Title.GetFormattedText());
                                                AssertCleanText(failures, $"{oTag}.Desc", opt.Description.GetFormattedText());
                                                if (opt.Relic != null)
                                                    AssertCleanText(failures, $"{oTag}.RelicEventDesc", opt.Relic.DynamicEventDescription.GetFormattedText());
                                                InspectHoverTips(failures, oTag, opt.HoverTips);
                                            }
                                        }

                                        var liveAncient = (AncientEventModel)canonicalAncient.ToMutable();
                                        await liveAncient.BeginEvent(player, null, isPreFinished: false);
                                        int genIndex = 0;
                                        foreach (EventOption opt in liveAncient.CurrentOptions)
                                        {
                                            string oTag = $"{tag}.LiveOpt[{genIndex++}:{opt.Relic?.Id.Entry ?? opt.TextKey}]";
                                            AssertCleanText(failures, $"{oTag}.Title", opt.Title.GetFormattedText());
                                            AssertCleanText(failures, $"{oTag}.Desc", opt.Description.GetFormattedText());
                                            InspectHoverTips(failures, oTag, opt.HoverTips);
                                        }
                                        ancientsChecked++;
                                    }
                                    catch (Exception ex)
                                    {
                                        failures.Add($"{tag}: {ex.GetType().Name}: {ex.Message}");
                                    }
                                }
                            }
                            finally
                            {
                                RunManager.Instance.CleanUp(graceful: false);
                            }
                        }
                    }
                    finally
                    {
                        profiles.ExitRunOverride();
                    }
                }

                // 4. ALL EVENT TIMELINES (Solo + Co-op, real BeginEvent + CalculateVars + GenerateInitialOptions + IsAllowed + locOverride subpages)
                foreach (bool multiplayer in new[] { false, true })
                {
                    var (run, player, _) = CreateRichRun(multiplayer, actIndex: 1);
                    NetHostGameService? host = multiplayer ? await StartEventHost() : null;
                    RunManager.Instance.SetUpTest(run, host ?? (MegaCrit.Sts2.Core.Multiplayer.Game.INetGameService)new NetSingleplayerGameService(), shouldSave: false);
                    try
                    {
                        foreach (EntityTimeline tl in registry.AllTimelines.Where(t => t.EntityId.StartsWith("EVENT.", StringComparison.OrdinalIgnoreCase)))
                        {
                            var versions = new List<VersionSnapshot?> { null };
                            versions.AddRange(tl.Snapshots);
                            foreach (VersionSnapshot? snap in versions)
                            {
                                string tag = $"{lang} {(multiplayer ? "MP" : "SP")} {tl.EntityId}@{snap?.TargetVersion ?? "latest"}";
                                try
                                {
                                    profiles.EnterRunOverride(snap == null
                                        ? new Dictionary<string, string>()
                                        : new Dictionary<string, string> { [tl.EntityId] = snap.TargetVersion });

                                    EventModel ev = ModelDb.GetById<EventModel>(ModelId.Deserialize(tl.EntityId)).ToMutable();
                                    if (lang == "eng" && !multiplayer && snap != null && !snap.IsDisabledInVersion &&
                                        snap.Entry.RollbackTo.EventCanonicalVars is { Count: > 0 } evVars)
                                    {
                                        foreach (var (k, v) in evVars)
                                        {
                                            if (!ev.DynamicVars.TryGetValue(k, out var dv))
                                                failures.Add($"{tag}.DynamicVars[{k}]: missing");
                                            else if (dv.BaseValue != v)
                                                failures.Add($"{tag}.DynamicVars[{k}]: expected {v}, got {dv.BaseValue}");
                                            dataAssertions++;
                                        }
                                    }
                                    bool admitted = ev.IsAllowed(run);
                                    if (snap?.IsDisabledInVersion == true)
                                        Check(!admitted, $"{tag}: disabled event admitted");
                                    else if (ev is MegaCrit.Sts2.Core.Models.Events.RoundTeaParty or MegaCrit.Sts2.Core.Models.Events.ZenWeaver
                                        or MegaCrit.Sts2.Core.Models.Events.WaterloggedScriptorium or MegaCrit.Sts2.Core.Models.Events.WuppyInTrouble
                                        or MegaCrit.Sts2.Core.Models.Events.MorphicGrove)
                                        Check(admitted, $"{tag}: eligible rich party rejected");
                                    // Format every archived page, including choices belonging to unavailable events.
                                    await ev.BeginEvent(player, null, isPreFinished: false);
                                    void BindEventVars(LocString loc)
                                    {
                                        ev.DynamicVars.AddTo(loc);
                                        player.Character.AddDetailsTo(loc, ev.FoolPronounGuess);
                                        loc.Add("IsMultiplayer", multiplayer);
                                    }
                                    AssertCleanText(failures, $"{tag}.Title", ev.Title.GetFormattedText());
                                    if (ev.Description != null && ev.Description.Exists())
                                    {
                                        BindEventVars(ev.Description);
                                        AssertCleanText(failures, $"{tag}.Desc", ev.Description.GetFormattedText());
                                    }
                                    int idx = 0;
                                    foreach (EventOption opt in ev.CurrentOptions)
                                    {
                                        string oTag = $"{tag}.Opt[{idx++}:{opt.TextKey}]";
                                        BindEventVars(opt.Title);
                                        BindEventVars(opt.Description);
                                        AssertCleanText(failures, $"{oTag}.Title", opt.Title.GetFormattedText());
                                        bool vanillaEmpty = string.IsNullOrEmpty(opt.Description.GetRawText());
                                        AssertCleanText(failures, $"{oTag}.Desc", opt.Description.GetFormattedText(), allowEmpty: opt.IsProceed || vanillaEmpty);
                                        InspectHoverTips(failures, oTag, opt.HoverTips);
                                    }
                                    // Also verify every event locOverride template (including sub-pages / outcome pages)
                                    if (snap?.Entry.RollbackTo.LocOverrides != null &&
                                        snap.Entry.RollbackTo.LocOverrides.TryGetValue(lang, out var evLocMap))
                                    {
                                        foreach (string rawKey in evLocMap.Keys)
                                        {
                                            if (!rawKey.StartsWith("events/", StringComparison.OrdinalIgnoreCase)) continue;
                                            string entryKey = rawKey["events/".Length..];
                                            var subLoc = new LocString("events", entryKey);
                                            BindEventVars(subLoc);
                                            AssertCleanText(failures, $"{tag}.LocOverride({entryKey})", subLoc.GetFormattedText());
                                        }
                                    }
                                    eventsChecked++;
                                }
                                catch (Exception ex)
                                {
                                    failures.Add($"{tag}: {ex.GetType().Name}: {ex.Message}");
                                }
                            }
                        }
                        await VerifyEventOptionBoundaries(run, player, lang);
                        if (host != null) await VerifyHostEventChoices(run, host, lang);
                    }
                    finally
                    {
                        profiles.ExitRunOverride();
                        RunManager.Instance.CleanUp(graceful: false);
                    }
                }

                // 5. ALL MONSTERS (all snapshots + latest + 3 legacy Doormaker models: HP, IntProperties, SetUpForCombat, BestiaryMoveList, RollMove)
                {
                    var (run, player, _) = CreateRichRun(multiplayer: false);
                    RunManager.Instance.SetUpTest(run, new NetSingleplayerGameService(), shouldSave: false);
                    var fight = new CombatState(ModelDb.Encounter<AeonglassBoss>().ToMutable(), run);
                    fight.AddPlayer(player);
                    try
                    {
                        foreach (EntityTimeline tl in registry.AllTimelines.Where(t => t.EntityKind == EntityKind.Monster))
                        {
                            var versions = new List<VersionSnapshot?> { null };
                            versions.AddRange(tl.Snapshots.Where(s => !s.IsDisabledInVersion));
                            foreach (VersionSnapshot? snap in versions)
                            {
                                string tag = $"{lang} {tl.EntityId}@{snap?.TargetVersion ?? "latest"}";
                                try
                                {
                                    profiles.EnterRunOverride(snap == null
                                        ? new Dictionary<string, string>()
                                        : new Dictionary<string, string> { [tl.EntityId] = snap.TargetVersion });

                                    MonsterModel monster = ModelDb.GetById<MonsterModel>(ModelId.Deserialize(tl.EntityId)).ToMutable();
                                    fight.CreateCreature(monster, CombatSide.Enemy, "first");
                                    monster.SetUpForCombat();
                                    MonsterOverride? mo = snap?.Entry.RollbackTo.Monster;
                                    foreach (bool asc in new[] { false, true })
                                    {
                                        using (PreviewOverrideScope.EnterAscensionSimulation(asc))
                                        {
                                            int minHp = monster.MinInitialHp;
                                            int maxHp = monster.MaxInitialHp;
                                            if (minHp <= 0 || maxHp < minHp)
                                                failures.Add($"{tag} asc={asc}: invalid HP {minHp}-{maxHp}");

                                            if (lang == "eng" && mo != null)
                                            {
                                                if (mo.MinInitialHp != null)
                                                {
                                                    int exp = ExpectedMonsterInt(monster, mo.MinInitialHp, asc);
                                                    if (minHp != exp) failures.Add($"{tag} asc={asc}.MinInitialHp: expected {exp}, got {minHp}");
                                                    dataAssertions++;
                                                }
                                                if (mo.MaxInitialHp != null)
                                                {
                                                    int exp = ExpectedMonsterInt(monster, mo.MaxInitialHp, asc);
                                                    if (maxHp != exp) failures.Add($"{tag} asc={asc}.MaxInitialHp: expected {exp}, got {maxHp}");
                                                    dataAssertions++;
                                                }
                                                if (mo.IntProperties != null)
                                                {
                                                    foreach (var (propName, spec) in mo.IntProperties)
                                                    {
                                                        MethodInfo? getter = AccessTools.PropertyGetter(monster.GetType(), propName);
                                                        if (getter == null)
                                                        {
                                                            failures.Add($"{tag}.IntProp({propName}): getter missing");
                                                            continue;
                                                        }
                                                        int actual = (int)getter.Invoke(getter.IsStatic ? null : monster, null)!;
                                                        int exp = ExpectedMonsterInt(monster, spec, asc);
                                                        if (actual != exp)
                                                            failures.Add($"{tag} asc={asc}.IntProp({propName}): expected {exp}, got {actual}");
                                                        dataAssertions++;
                                                    }
                                                }
                                            }
                                        }
                                    }
                                    if (monster.Title.Exists())
                                        AssertCleanText(failures, $"{tag}.Title", monster.Title.GetFormattedText());
                                    CheckBestiaryMoveNames(monster, snap, lang, tag, failures);
                                    if (monster.MoveStateMachine != null)
                                        _ = monster.MoveStateMachine.RollMove([], monster.Creature, new Rng(19));
                                    monstersChecked++;
                                }
                                catch (Exception ex)
                                {
                                    failures.Add($"{tag}: {ex.GetType().Name}: {ex.Message}");
                                }
                            }
                        }

                        // Legacy Doormaker custom monsters
                        foreach (MonsterModel canonicalLegacy in new MonsterModel[]
                        {
                            ModelDb.Monster<StmLegacyDoor>(),
                            ModelDb.Monster<StmLegacyDoormakerV0991>(),
                            ModelDb.Monster<StmLegacyDoormakerV1032>()
                        })
                        {
                            string tag = $"{lang} {canonicalLegacy.Id}";
                            try
                            {
                                MonsterModel legacy = canonicalLegacy.ToMutable();
                                fight.CreateCreature(legacy, CombatSide.Enemy, "first");
                                legacy.SetUpForCombat();
                                AssertCleanText(failures, $"{tag}.Title", legacy.Title.GetFormattedText());
                                CheckBestiaryMoveNames(legacy, null, lang, tag, failures);
                                if (legacy.MoveStateMachine != null)
                                    _ = legacy.MoveStateMachine.RollMove([], legacy.Creature, new Rng(29));
                                monstersChecked++;
                            }
                            catch (Exception ex)
                            {
                                failures.Add($"{tag}: {ex.GetType().Name}: {ex.Message}");
                            }
                        }
                    }
                    finally
                    {
                        profiles.ExitRunOverride();
                        RunManager.Instance.CleanUp(graceful: false);
                    }
                }

                // 6. ALL POWERS (tracked timelines, localization overrides, linked powers and nine restored powers)
                //    AND ALL POTIONS
                {
                    var (run, player, ally) = CreateRichRun(multiplayer: true);
                    RunManager.Instance.SetUpTest(run, new NetSingleplayerGameService(), shouldSave: false);
                    var fight = new CombatState(ModelDb.Encounter<AeonglassBoss>().ToMutable(), run);
                    fight.AddPlayer(player);
                    fight.AddPlayer(ally);
                    var enemy = fight.CreateCreature(ModelDb.Monster<Exoskeleton>().ToMutable(), CombatSide.Enemy, "first");
                    fight.AddCreature(enemy);
                    try
                    {
                        void CheckPowerInstance(string tag, PowerModel canonicalPower, Creature host, Creature? applier)
                        {
                            Check(ResourceLoader.Exists(canonicalPower.PackedIconPath) || MissingFoolIcons.Contains(canonicalPower.Id.Entry),
                                $"{tag}: missing packed icon at {canonicalPower.PackedIconPath}");
                            foreach (int amount in new[] { 1, 3 })
                            {
                                PowerModel power = canonicalPower.ToMutable();
                                power.ApplyInternal(host, amount, silent: true);
                                if (applier != null)
                                    AccessTools.PropertySetter(typeof(PowerModel), nameof(PowerModel.Applier))?.Invoke(power, [applier]);
                                AssertCleanText(failures, $"{tag}(amt={amount}).Title", power.Title.GetFormattedText());
                                if (power.IsVisible)
                                    AssertCleanText(failures, $"{tag}(amt={amount}).DumbTip", power.DumbHoverTip.Description);
                                InspectHoverTips(failures, $"{tag}(amt={amount})", power.HoverTips);
                                if (LocString.Exists("powers", power.Id.Entry + ".selectionScreenPrompt") &&
                                    PowerSelectionPromptProp?.GetValue(power) is LocString prompt)
                                    AssertCleanText(failures, $"{tag}(amt={amount}).Prompt", prompt.GetFormattedText());
                                host.RemovePowerInternal(power);
                            }
                            powersChecked++;
                        }

                        // Every snapshot that either IS a Power, overrides powers/*, or has a linked <ENTRY>_POWER in ModelDb
                        foreach (EntityTimeline tl in registry.AllTimelines)
                        {
                            string ownEntry = ModelId.Deserialize(tl.EntityId).Entry;
                            string linkedPowerEntry = ownEntry + "_POWER";
                            bool hasLinkedPower = tl.EntityKind != EntityKind.Power &&
                                ModelDb.GetByIdOrNull<PowerModel>(new ModelId("POWER", linkedPowerEntry)) != null;

                            foreach (VersionSnapshot snap in tl.Snapshots.Where(s => !s.IsDisabledInVersion))
                            {
                                var powerKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                                if (tl.EntityKind == EntityKind.Power)
                                    powerKeys.Add(ownEntry);
                                if (hasLinkedPower)
                                    powerKeys.Add(linkedPowerEntry);
                                if (snap.Entry.RollbackTo.LocOverrides != null)
                                {
                                    foreach (var map in snap.Entry.RollbackTo.LocOverrides.Values)
                                    foreach (string rawKey in map.Keys)
                                    {
                                        if (rawKey.StartsWith("powers/", StringComparison.OrdinalIgnoreCase))
                                        {
                                            string rest = rawKey["powers/".Length..];
                                            int dot = rest.IndexOf('.');
                                            if (dot > 0) powerKeys.Add(rest[..dot]);
                                        }
                                    }
                                }
                                if (powerKeys.Count == 0) continue;

                                profiles.EnterRunOverride(new Dictionary<string, string> { [tl.EntityId] = snap.TargetVersion });
                                foreach (string powerEntry in powerKeys)
                                {
                                    string tag = $"{lang} {tl.EntityId}@{snap.TargetVersion}->POWER.{powerEntry}";
                                    try
                                    {
                                        PowerModel? canonicalPower = ModelDb.GetByIdOrNull<PowerModel>(new ModelId("POWER", powerEntry));
                                        if (canonicalPower == null)
                                        {
                                            failures.Add($"{tag}: PowerModel not found in ModelDb");
                                            continue;
                                        }
                                        Creature host = tl.EntityKind == EntityKind.Monster ? enemy : player.Creature;
                                        CheckPowerInstance(tag, canonicalPower, host, player.Creature);
                                    }
                                    catch (Exception ex)
                                    {
                                        failures.Add($"{tag}: {ex.GetType().Name}: {ex.Message}");
                                    }
                                }
                            }
                        }

                        profiles.ExitRunOverride();
                        var strength = ModelDb.Power<StrengthPower>();
                        Check(ResourceLoader.Exists(strength.PackedIconPath) && strength.Icon is { } strengthIcon && strengthIcon.GetWidth() > 0,
                            "Stock Strength icon did not load");
                        // All 9 mod-restored legacy powers
                        foreach (var (canonicalPower, host, applier) in new (PowerModel, Creature, Creature?)[]
                        {
                            (ModelDb.Power<StmLegacyGrapplePower>(), enemy, player.Creature),
                            (ModelDb.Power<StmLegacyGrapplePower>(), enemy, ally.Creature),
                            (ModelDb.Power<StmLegacyFreeCardPower>(), player.Creature, player.Creature),
                            (ModelDb.Power<StmLegacyBladeOfInkPower>(), player.Creature, player.Creature),
                            (ModelDb.Power<StmLegacyDrumOfBattlePower>(), player.Creature, player.Creature),
                            (ModelDb.Power<StmLegacyOutbreakPower>(), player.Creature, player.Creature),
                            (ModelDb.Power<StmHungerPower>(), enemy, enemy),
                            (ModelDb.Power<StmScrutinyPower>(), enemy, enemy),
                            (ModelDb.Power<StmGraspPower>(), enemy, enemy),
                            (ModelDb.Power<StmDoorRevivalPower>(), enemy, enemy)
                        })
                        {
                            string tag = $"{lang} {canonicalPower.Id}";
                            try
                            {
                                Check(ResourceLoader.Exists(canonicalPower.PackedIconPath), $"{tag}: missing packed icon fallback");
                                if (canonicalPower is not StmDoorRevivalPower)
                                    Check(canonicalPower.Icon is { } icon && icon.GetWidth() > 0, $"{tag}: missing visible power texture");
                                CheckPowerInstance(tag, canonicalPower, host, applier);
                            }
                            catch (Exception ex) { failures.Add($"{tag}: {ex.GetType().Name}: {ex.Message}"); }
                        }

                        await VerifyHistoricalPowerDescriptions(fight, player, lang);

                        // All Potions
                        foreach (EntityTimeline tl in registry.AllTimelines.Where(t => t.EntityKind == EntityKind.Potion))
                        {
                            var versions = new List<VersionSnapshot?> { null };
                            versions.AddRange(tl.Snapshots.Where(s => !s.IsDisabledInVersion));
                            foreach (VersionSnapshot? snap in versions)
                            {
                                string tag = $"{lang} {tl.EntityId}@{snap?.TargetVersion ?? "latest"}";
                                try
                                {
                                    profiles.EnterRunOverride(snap == null
                                        ? new Dictionary<string, string>()
                                        : new Dictionary<string, string> { [tl.EntityId] = snap.TargetVersion });
                                    PotionModel potion = ModelDb.GetById<PotionModel>(ModelId.Deserialize(tl.EntityId)).ToMutable();
                                    potion.Owner = player;
                                    AssertCleanText(failures, $"{tag}.Title", potion.Title.GetFormattedText());
                                    AssertCleanText(failures, $"{tag}.Desc", potion.DynamicDescription.GetFormattedText());
                                    if (potion.SelectionScreenPrompt.Exists())
                                        AssertCleanText(failures, $"{tag}.Prompt", potion.SelectionScreenPrompt.GetFormattedText());
                                    InspectHoverTips(failures, tag, potion.HoverTips);
                                    potionsChecked++;
                                }
                                catch (Exception ex)
                                {
                                    failures.Add($"{tag}: {ex.GetType().Name}: {ex.Message}");
                                }
                            }
                        }
                    }
                    finally
                    {
                        profiles.ExitRunOverride();
                        RunManager.Instance.CleanUp(graceful: false);
                    }
                }
            }
        }
        finally
        {
            sweepHarmony.UnpatchAll(sweepHarmony.Id);
            profiles.ExitRunOverride();
            LocManager.Instance.SetLanguage(originalLanguage);
        }

        Check(failures.Count == 0,
            $"Exhaustive sweep found {failures.Count} defect(s):\n" + string.Join("\n", failures.Take(30)));
        GD.Print($"PASS native power icons: {ObservedMissingIcons.Count}/{MissingFoolIcons.Count} known missing Fool icons encountered; " +
            $"Strength and all visible STM icons loaded. Observed: {string.Join(", ", ObservedMissingIcons.Order())}");
        GD.Print($"PASS native exhaustive bilingual sweep: {cardsChecked} card states, {relicsChecked} relic states, " +
                 $"{ancientsChecked} ancient encounter runs, {eventsChecked} event runs, {monstersChecked} monster states, " +
                 $"{powersChecked} power states, {potionsChecked} potion states, {dataAssertions} runtime data assertions — 0 unresolved placeholders, 0 errors");
    }
}
