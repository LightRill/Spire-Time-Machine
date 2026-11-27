using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.UI;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Screens.CardLibrary;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Timeline;
using SpireTimeMachine.Core;
using SpireTimeMachine.Core.Models;
using SpireTimeMachine.Engine;
using SpireTimeMachine.UI;

public partial class Acceptance
{
    private static void VerifyMechanicsAndVisibility()
    {
        var orchestrator = PatchOrchestrator.Instance;
        var profiles = orchestrator.Profiles;
        var original = new Dictionary<string, string>(profiles.SelectedVersions);
        string originalLanguage = LocManager.Instance.Language;
        try
        {
            profiles.ResetAllToLatest();
            foreach (string language in new[] { "eng", "zhs" })
            {
                LocManager.Instance.SetLanguage(language);
                Check(LocManager.Instance.GetTable("main_menu_ui").GetRawText("STM_SCREEN.TAB_MECHANICS")
                    == (language == "eng" ? "Mechanics" : "机制"), "Missing localized Mechanics tab");
                var mechanics = orchestrator.Registry.AllTimelines.Where(t => t.EntityKind is EntityKind.Potion or EntityKind.Power).ToList();
                Check(mechanics.Count == 5, "The five mechanics must be registered");
                foreach (var timeline in mechanics) VerifyMechanicsPanels(timeline, language);
                VerifyCrossbowPreview(orchestrator.Registry, language);
                VerifyHistoricalBestiary(profiles);
            }
            VerifyLibraryVisibility(orchestrator);
        }
        finally
        {
            profiles.ApplySelection(original);
            LocManager.Instance.SetLanguage(originalLanguage);
        }
        GD.Print("PASS native bilingual mechanics panels and icons, historical bestiary and card-library visibility");
    }

    private static void VerifyCrossbowPreview(RollbackRegistry registry, string language)
    {
        const string id = "RELIC.CROSSBOW";
        var snapshot = registry.GetTimeline(id)!.Snapshots.Single();
        var current = PreviewOverrideScope.CreatePreviewRelic(id, null, true)!;
        var historical = PreviewOverrideScope.CreatePreviewRelic(id, snapshot, false)!;
        string key = "CROSSBOW.description";
        string vanilla = LocManager.Instance.GetTable("relics").GetRawText(key);
        string old = snapshot.Entry.RollbackTo.LocOverrides![language]["relics/" + key];
        Check(current.Id.ToString() == id && historical.Id == current.Id && current.BigIcon.GetWidth() > 0,
            "Crossbow preview must load the real relic and its icon");
        Check(vanilla != old && current.DynamicDescription.GetRawText() == vanilla
            && historical.DynamicDescription.GetRawText() == old, $"Crossbow previews did not isolate the two {language} descriptions");
    }

    private static void VerifyMechanicsPanels(EntityTimeline timeline, string language)
    {
        var build = AccessTools.Method(typeof(TimeMachineScreenController), "BuildMechanicsComparisonStage");
        string id = ModelId.Deserialize(timeline.EntityId).Entry;
        var ruleTable = LocManager.Instance.GetTable("main_menu_ui");
        string title = LocManager.Instance.GetTable(timeline.EntityKind == EntityKind.Potion ? "potions" : "powers").GetRawText(id + ".title");
        foreach (var history in timeline.Snapshots)
        foreach (bool reversed in new[] { false, true })
        {
            var active = reversed ? history : null;
            var preview = reversed ? null : history;
            var stage = (Control)build.Invoke(null, [timeline, active, preview, language])!;
            try
            {
                var left = stage.GetChild(0).GetChild(0).GetChild(0);
                var right = stage.GetChild(0).GetChild(0).GetChild(1);
                foreach (var (card, snapshot, badge) in new[] {
                    (left, active, language == "eng" ? "ACTIVE" : "当前生效"),
                    (right, preview, language == "eng" ? "PREVIEW" : "预览") })
                {
                    var labels = card.FindChildren("*", "Label", true, false).OfType<Label>().Select(l => l.Text).ToList();
                    string rule = ruleTable.GetRawText($"STM_SCREEN.RULE.{id}.{snapshot?.TargetVersion ?? "latest"}");
                    Check(labels.Contains(rule) && labels.Contains(title), $"Missing {language} rule or title for {id}");
                    string version = snapshot?.TargetVersion ?? PatchOrchestrator.Instance.VersionReport.DisplayVersion;
                    Check(labels.Contains(badge) && labels.Contains("v" + version), $"Missing {language} {badge} version for {id}");
                    Check(card.FindChildren("*", "TextureRect", true, false).OfType<TextureRect>().Any(t => t.Texture?.GetWidth() > 0), $"Missing real icon for {id}");
                }
            }
            finally { stage.Free(); }
        }
    }

    private static void VerifyHistoricalBestiary(ProfileManager profiles)
    {
        var table = LocManager.Instance.GetTable("monsters");
        foreach (var (entity, target, move) in new[] {
            ("HAUNTED_SHIP", "0.103.2", "RAMMING_SPEED"), ("INFESTED_PRISM", "0.111.1", "RADIATE"),
            ("SKULKING_COLONY", "0.99.1", "SUPER_CRAB"), ("TEST_SUBJECT", "0.99.1", "POUNCE") })
        {
            string id = "MONSTER." + entity;
            string key = $"{entity}.moves.{move}.title";
            string? vanillaText = table.HasEntry(key) ? table.GetRawText(key) : null;
            if (move != "POUNCE") Check(vanillaText == null, $"Expected a historical-only key: {key}");
            void CheckVanilla()
            {
                Check(table.HasEntry(key) == (vanillaText != null), $"Vanilla visibility changed for {key}");
                if (vanillaText != null) Check(table.GetRawText(key) == vanillaText, $"Vanilla title changed for {key}");
            }
            Check(profiles.SetEntityVersion(id, target) == ProfileMutationStatus.Applied, $"Unavailable historical monster {id}@{target}");
            Check(table.HasEntry(key), $"Historical key absent from real LocTable: {key}");
            string expected = table.GetRawText(key);
            var snapshot = profiles.GetActiveSnapshot(id)!;
            var monster = ModelDb.GetById<MonsterModel>(ModelId.Deserialize(id)).ToMutable();
            monster.SetUpForCombat();
            Check(monster.GenerateBestiaryMoveList(null).Any(m => m.displayName == expected), $"Bestiary did not render {expected} for {id}");
            using (PreviewOverrideScope.EnterVanillaBypass()) CheckVanilla();
            profiles.SetEntityVersion(id, "latest");
            CheckVanilla();
            using (PreviewOverrideScope.EnterMonsterPreview(snapshot, false))
                Check(table.HasEntry(key) && table.GetRawText(key) == expected, $"Historical preview lost {key}");
            CheckVanilla();
        }
    }

    private static void VerifyLibraryVisibility(PatchOrchestrator orchestrator)
    {
        var grid = new NCardLibraryGrid();
        var previous = SaveManager.Instance.Progress;
        var visibility = AccessTools.Method(typeof(NCardLibraryGrid), "GetCardVisibility");
        ModelVisibility View(CardModel card) => (ModelVisibility)visibility.Invoke(grid, [card])!;
        var disabled = orchestrator.Registry.AllTimelines.Where(t => t.EntityKind == EntityKind.Card && t.HasDisabledVersion)
            .Select(t => (card: ModelDb.GetById<CardModel>(ModelId.Deserialize(t.EntityId)), version: t.Snapshots.First(s => s.IsDisabledInVersion).TargetVersion)).ToList();
        try
        {
            var progress = ProgressState.CreateDefault();
            SaveManager.Instance.Progress = progress;
            grid.RefreshVisibility();
            Check(disabled.Count == 18, "Expected 18 newly added cards");
            var locked = ModelDb.AllCards.First(c => View(c) == ModelVisibility.Locked);
            foreach (var entry in disabled) orchestrator.Profiles.SetEntityVersion(entry.card.Id.ToString(), entry.version);
            grid.RefreshVisibility();
            Check(View(locked) == ModelVisibility.Locked, $"The collection unlocked {locked.Id} on a fresh save");
            orchestrator.Profiles.ResetAllToLatest();
            foreach (string id in EpochModel.AllEpochIds) progress.ObtainEpochOverride(id, EpochState.Revealed);
            foreach (var entry in disabled.Skip(1)) progress.MarkCardAsSeen(entry.card.Id);
            grid.RefreshVisibility();
            var expected = disabled.Select(e => View(e.card)).ToArray();
            Check(expected.Contains(ModelVisibility.Visible) && expected.Contains(ModelVisibility.NotSeen), "Expected discovered and unseen cards in vanilla");
            foreach (var entry in disabled) orchestrator.Profiles.SetEntityVersion(entry.card.Id.ToString(), entry.version);
            grid.RefreshVisibility();
            Check(!PreviewOverrideScope.IsBypassedForCurrentThread && disabled.Select(e => View(e.card)).SequenceEqual(expected), "Disabled gameplay cards changed collection visibility");
            var available = ModelDb.AllCardPools.SelectMany(p => p.GetUnlockedCards(SaveManager.Instance.GenerateUnlockStateFromProgress(),
                CardMultiplayerConstraint.None)).Select(c => c.Id).ToHashSet();
            Check(disabled.All(e => !available.Contains(e.card.Id)), "Library bypass leaked into gameplay pools");
        }
        finally
        {
            grid.Free();
            SaveManager.Instance.Progress = previous;
        }
    }
}
