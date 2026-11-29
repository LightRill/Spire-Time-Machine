using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using SpireTimeMachine.Engine;
using SpireTimeMachine.UI;

public partial class Acceptance
{
    private static T ScreenField<T>(TimeMachineScreenController screen, string name) =>
        (T)AccessTools.Field(typeof(TimeMachineScreenController), name).GetValue(screen)!;

    private static void SetScreenField(TimeMachineScreenController screen, string name, object value) =>
        AccessTools.Field(typeof(TimeMachineScreenController), name).SetValue(screen, value);

    private static void ScreenCall(TimeMachineScreenController screen, string name, params object[] args) =>
        AccessTools.Method(typeof(TimeMachineScreenController), name).Invoke(screen, args);

    private async Task WaitUiFrames(int count = 3)
    {
        for (int frame = 0; frame < count; frame++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private static void VerifyScopedEventRefresh()
    {
        var untouchedCard = ModelDb.Card<Rend>().DynamicVars;
        var scene = ModelDb.Event<WuppyInTrouble>();
        var ancient = ModelDb.Event<Darv>();
        var eventVars = scene.DynamicVars;
        var ancientVars = ancient.DynamicVars;
        var runtime = PatchOrchestrator.Instance;
        runtime.RefreshCanonicalCachesForScope(scene.Id.ToString());
        Check(!ReferenceEquals(eventVars, scene.DynamicVars) && ReferenceEquals(ancientVars, ancient.DynamicVars) &&
            ReferenceEquals(untouchedCard, ModelDb.Card<Rend>().DynamicVars), "Refreshing an ordinary event invalidated unrelated canonical models");
        eventVars = scene.DynamicVars;
        runtime.RefreshCanonicalCachesForScope(ancient.Id.ToString());
        Check(!ReferenceEquals(ancientVars, ancient.DynamicVars) && ReferenceEquals(eventVars, scene.DynamicVars) &&
            ReferenceEquals(untouchedCard, ModelDb.Card<Rend>().DynamicVars), "Refreshing an ancient invalidated unrelated models");
        GD.Print("PASS native scoped ordinary/ancient event cache invalidation and unrelated card identity");
    }

    private async Task VerifyNativeScreen()
    {
        VerifyScopedEventRefresh();
        var hotkeys = new NHotkeyManager();
        var singleton = AccessTools.Property(typeof(NHotkeyManager), "InstanceForTest");
        var previousManager = singleton.GetValue(null);
        string language = LocManager.Instance.Language;
        singleton.SetValue(null, hotkeys);
        AddChild(hotkeys);
        try
        {
            foreach (var lang in new[] { "eng", "zhs" })
            {
                LocManager.Instance.SetLanguage(lang);
                await CheckLocalizedScreen(lang);
            }
            await VerifyHotLanguageSwitchAndThirdPartyFallback();
        }
        finally
        {
            singleton.SetValue(null, previousManager);
            hotkeys.Free();
            LocManager.Instance.SetLanguage(language);
        }
        GD.Print("PASS native screen in English and Chinese at 1280x720, 1920x1080, 2560x1440 and 3440x1440");
    }

    private static bool SkipTestMainMenuBackstop() => false;

    private async Task VerifyHotLanguageSwitchAndThirdPartyFallback()
    {
        var menu = new NMainMenu();
        var stack = new NMainMenuSubmenuStack();
        AccessTools.Property(typeof(NMainMenu), "SubmenuStack").SetValue(menu, stack);
        var viewport = new SubViewport { Disable3D = true, Size = new Vector2I(1920, 1080), Size2DOverride = new Vector2I(1920, 1080), Size2DOverrideStretch = true };
        AddChild(viewport);
        var harmony = new Harmony("yu.SpireTimeMachine.GodotTests.HotLangSwitch");
        bool previousTestMode = MegaCrit.Sts2.Core.TestSupport.TestMode.IsOn;
        var profiles = PatchOrchestrator.Instance.Profiles;
        const string tempPreset = "__STM_LANG_TEST__";
        try
        {
            harmony.Patch(AccessTools.Method(typeof(NMainMenu), nameof(NMainMenu.EnableBackstop)),
                prefix: new HarmonyMethod(typeof(Acceptance), nameof(SkipTestMainMenuBackstop)));
            profiles.SaveCurrentAsPreset(tempPreset, out _);

            // Disable TestMode during this check so FontControlUtils.ApplyLocaleFontSubstitution
            // actually exercises real Godot FontManager substitutions and override removals.
            MegaCrit.Sts2.Core.TestSupport.TestMode.IsOn = false;

            LocManager.Instance.SetLanguage("zhs");
            var screen = (TimeMachineScreenController)AccessTools.Constructor(typeof(TimeMachineScreenController), [typeof(NMainMenu)]).Invoke([menu]);
            var root = ScreenField<Control>(screen, "_root");
            stack.RemoveChild(root);
            viewport.AddChild(root);
            ScreenCall(screen, "Show");
            await WaitUiFrames();

            var titleLbl = ScreenField<Label>(screen, "_titleLabel");
            var presetBtn = ScreenField<MenuButton>(screen, "_presetMenuButton");
            var shareBtn = ScreenField<MenuButton>(screen, "_shareMenuButton");
            var searchEdit = ScreenField<LineEdit>(screen, "_searchEdit");
            var patchFilter = ScreenField<OptionButton>(screen, "_patchFilter");
            var dirFilter = ScreenField<OptionButton>(screen, "_directionFilterPicker");
            var versionPicker = ScreenField<OptionButton>(screen, "_stageVersionPicker");
            var applyBtn = ScreenField<Button>(screen, "_stageApplyButton");
            var stagePickerLbl = ScreenField<Label>(screen, "_stagePickerLabel");
            var tabButtons = ScreenField<System.Collections.Generic.Dictionary<TimeMachineScreenController.CategoryFilter, Button>>(screen, "_categoryButtons");
            var headerSummary = ScreenField<Label>(screen, "_headerSummaryLabel");
            var listContainer = ScreenField<VBoxContainer>(screen, "_listContainer");

            Control[] allFontControls =
            [
                titleLbl, headerSummary, stagePickerLbl, presetBtn, shareBtn, searchEdit,
                patchFilter, dirFilter, versionPicker, applyBtn,
                .. tabButtons.Values
            ];
            PopupMenu[] allPopups =
            [
                presetBtn.GetPopup(), shareBtn.GetPopup(),
                patchFilter.GetPopup(), dirFilter.GetPopup(), versionPicker.GetPopup()
            ];

            string PresetItemsText()
            {
                var p = presetBtn.GetPopup();
                return string.Join(" | ", Enumerable.Range(0, p.ItemCount).Select(i => p.GetItemText(i)));
            }

            // 1. Initial zhs: Chinese chrome + real zhs font overrides on ALL controls AND OptionButton/MenuButton popups
            Check(titleLbl.Text == "尖塔时光机" &&
                  tabButtons[TimeMachineScreenController.CategoryFilter.Card].Text == "卡牌" &&
                  presetBtn.Text == "一键预设 ▾" &&
                  shareBtn.Text == "联机码 ▾" &&
                  shareBtn.GetPopup().GetItemText(0) == "复制联机配置码" &&
                  patchFilter.GetItemText(0) == "全部版本" &&
                  searchEdit.PlaceholderText.Contains("搜索", StringComparison.Ordinal) &&
                  headerSummary.Text.Contains("已启用", StringComparison.Ordinal) &&
                  PresetItemsText().Contains($"{tempPreset} (0 项)", StringComparison.Ordinal),
                $"Initial zhs chrome mismatch: title='{titleLbl.Text}', share0='{shareBtn.GetPopup().GetItemText(0)}'");
            Check(allFontControls.All(c => c.HasThemeFontOverride("font")) &&
                  allPopups.All(p => p.HasThemeFontOverride("font")),
                "Initial zhs must apply locale font overrides to all static controls and dropdown popups");
            Font zhsFont = titleLbl.GetThemeFont("font");

            // Open a modal overlay and type a search filter before hot-switching to zht
            ScreenCall(screen, "OpenSavePresetDialog");
            await WaitUiFrames();
            Check(ScreenField<Control?>(screen, "_modalOverlay") != null, "Expected save-preset modal to open");
            searchEdit.Text = "Axebot";

            // 2. Hot-switch zhs -> zht: 100% consistent Chinese mod UI (no half-English mix!) + modal closed + zht font
            LocManager.Instance.SetLanguage("zht");
            ScreenCall(screen, "Show");
            await WaitUiFrames();
            Check(ScreenField<Control?>(screen, "_modalOverlay") == null, "Hot language switch must close open modal overlay");
            Check(new LocString("main_menu_ui", "SPIRE_TIME_MACHINE").GetFormattedText() == "时光回溯" &&
                  titleLbl.Text == "尖塔时光机" &&
                  tabButtons[TimeMachineScreenController.CategoryFilter.Card].Text == "卡牌" &&
                  presetBtn.Text == "一键预设 ▾" &&
                  shareBtn.Text == "联机码 ▾" &&
                  shareBtn.GetPopup().GetItemText(0) == "复制联机配置码" &&
                  patchFilter.GetItemText(0) == "全部版本" &&
                  headerSummary.Text.Contains("已启用", StringComparison.Ordinal) &&
                  PresetItemsText().Contains($"{tempPreset} (0 项)", StringComparison.Ordinal) &&
                  listContainer.GetChildCount() == 1,
                $"Hot-switched zht chrome mismatch: btn='{new LocString("main_menu_ui", "SPIRE_TIME_MACHINE").GetFormattedText()}', title='{titleLbl.Text}', tab='{tabButtons[TimeMachineScreenController.CategoryFilter.Card].Text}'");
            Check(allFontControls.All(c => c.HasThemeFontOverride("font")) &&
                  allPopups.All(p => p.HasThemeFontOverride("font")),
                "zht must apply locale font overrides to all controls and popups");

            // 3. Hot-switch zht -> eng: English chrome AND zero stale CJK font overrides on controls, popups, or new labels
            searchEdit.Text = string.Empty;
            LocManager.Instance.SetLanguage("eng");
            ScreenCall(screen, "Show");
            await WaitUiFrames();
            Check(titleLbl.Text == "Spire Time Machine" &&
                  tabButtons[TimeMachineScreenController.CategoryFilter.Card].Text == "Cards" &&
                  presetBtn.Text == "Presets ▾" &&
                  shareBtn.Text == "Co-op ▾" &&
                  shareBtn.GetPopup().GetItemText(0) == "Copy Co-op Code" &&
                  patchFilter.GetItemText(0) == "All Patches" &&
                  stagePickerLbl.Text == "Preview:" &&
                  searchEdit.PlaceholderText.Contains("Search", StringComparison.Ordinal) &&
                  headerSummary.Text.Contains("active", StringComparison.Ordinal) &&
                  PresetItemsText().Contains($"{tempPreset} (0 item(s))", StringComparison.Ordinal),
                $"Hot-switched eng chrome mismatch: title='{titleLbl.Text}', tab='{tabButtons[TimeMachineScreenController.CategoryFilter.Card].Text}', share0='{shareBtn.GetPopup().GetItemText(0)}'");
            Label? firstRowLabel = listContainer.FindChildren("*", "Label", true, false).OfType<Label>().FirstOrDefault();
            Check(allFontControls.All(c => !c.HasThemeFontOverride("font")) &&
                  allPopups.All(p => !p.HasThemeFontOverride("font")) &&
                  firstRowLabel != null && !firstRowLabel.HasThemeFontOverride("font"),
                "Hot-switching from CJK (zhs/zht) to eng must clear stale locale font overrides on all controls, popups, and newly created labels");

            // 4. Hot-switch eng -> jpn: third-party locale falls back to English mod UI AND applies jpn font substitution
            LocManager.Instance.SetLanguage("jpn");
            ScreenCall(screen, "Show");
            await WaitUiFrames();
            Check(titleLbl.Text == "Spire Time Machine" &&
                  tabButtons[TimeMachineScreenController.CategoryFilter.Card].Text == "Cards" &&
                  presetBtn.Text == "Presets ▾" &&
                  shareBtn.Text == "Co-op ▾" &&
                  shareBtn.GetPopup().GetItemText(0) == "Copy Co-op Code" &&
                  searchEdit.PlaceholderText.Contains("Search", StringComparison.Ordinal) &&
                  headerSummary.Text.Contains("active", StringComparison.Ordinal) &&
                  !headerSummary.Text.Contains("已启用", StringComparison.Ordinal),
                $"Third-party locale jpn fallback mismatch: title='{titleLbl.Text}', summary='{headerSummary.Text}'");
            Check(allFontControls.All(c => c.HasThemeFontOverride("font")) &&
                  allPopups.All(p => p.HasThemeFontOverride("font")) &&
                  titleLbl.GetThemeFont("font") != zhsFont,
                "Third-party locale jpn must apply jpn locale font substitution (distinct from zhs)");

            // 5. Hot-switch back jpn -> zhs on the same instance
            LocManager.Instance.SetLanguage("zhs");
            ScreenCall(screen, "Show");
            await WaitUiFrames();
            Check(titleLbl.Text == "尖塔时光机" &&
                  tabButtons[TimeMachineScreenController.CategoryFilter.Card].Text == "卡牌" &&
                  shareBtn.GetPopup().GetItemText(0) == "复制联机配置码" &&
                  allFontControls.All(c => c.HasThemeFontOverride("font")) &&
                  allPopups.All(p => p.HasThemeFontOverride("font")),
                $"Hot-switched back to zhs chrome/font mismatch: title='{titleLbl.Text}'");

            GD.Print("PASS native hot language switch (zhs -> zht -> eng -> jpn -> zhs) with real font swap/clear, modal close, search & custom presets");
        }
        finally
        {
            MegaCrit.Sts2.Core.TestSupport.TestMode.IsOn = previousTestMode;
            profiles.DeleteSavedPreset(tempPreset);
            harmony.UnpatchAll(harmony.Id);
            viewport.QueueFree();
            await WaitUiFrames();
            menu.Free();
            stack.Free();
        }
    }

    private async Task CheckLocalizedScreen(string lang)
    {
        var menu = new NMainMenu();
        var stack = new NMainMenuSubmenuStack();
        AccessTools.Property(typeof(NMainMenu), "SubmenuStack").SetValue(menu, stack);
        var viewport = new SubViewport { Disable3D = true, Size2DOverrideStretch = true };
        AddChild(viewport);
        try
        {
            var screen = (TimeMachineScreenController)AccessTools.Constructor(typeof(TimeMachineScreenController), [typeof(NMainMenu)]).Invoke([menu]);
            var root = ScreenField<Control>(screen, "_root");
            stack.RemoveChild(root);
            viewport.AddChild(root);
            root.Visible = true;
            var shareMenu = ScreenField<MenuButton>(screen, "_shareMenuButton").GetPopup();
            Check(shareMenu.ItemCount == 3 && shareMenu.GetItemId(0) == 0 && shareMenu.GetItemIndex(3) == -1,
                $"{lang}: unexpected co-op menu layout (count={shareMenu.ItemCount})");
            var back = ScreenField<NBackButton>(screen, "_backButton");
            Check(back.IsNodeReady(), "The native menu back button did not enter the scene tree");
            back.Enable();
            SetScreenField(screen, "_selectedEntityId", "EVENT.WUPPY_IN_TROUBLE");
            SetScreenField(screen, "_previewVersionToken", "latest");
            ScreenCall(screen, "RebuildEntryList", false);
            await WaitUiFrames();
            foreach (var size in new[] { new Vector2I(1280,720), new Vector2I(1920,1080), new Vector2I(2560,1440), new Vector2I(3440,1440) })
            {
                viewport.Size = size;
                viewport.Size2DOverride = new Vector2I((int)Math.Round(1080d * size.X / size.Y), 1080);
                foreach (string entity in new[] { "EVENT.WUPPY_IN_TROUBLE", "RELIC.MEAT_CLEAVER" })
                {
                    SetScreenField(screen, "_selectedEntityId", entity);
                    SetScreenField(screen, "_previewVersionToken", "latest");
                    ScreenCall(screen, "RebuildPreviewStage");
                    await WaitUiFrames();
                    var body = ScreenField<Control>(screen, "_stageBody");
                    var bounds = viewport.GetVisibleRect().Grow(3);
                    foreach (string field in new[] { "_stageHeader", "_stageBody", "_searchEdit", "_stageEntityNameLabel", "_stageApplyButton" })
                    {
                        var widget = ScreenField<Control>(screen, field);
                        var rect = widget.GetGlobalRect();
                        Check(widget.IsVisibleInTree() && rect.HasArea() && bounds.Encloses(rect), $"{lang}/{size}/{entity}/{field} outside viewport: {rect} in {bounds}");
                    }
                    if (entity.StartsWith("EVENT.", StringComparison.Ordinal))
                    {
                        var rich = body.FindChildren("*", "RichTextLabel", true, false).OfType<MegaRichTextLabel>().ToArray();
                        Check(rich.Length >= 4 && rich.All(x => x.IsNodeReady() && x.HasThemeFontOverride("normal_font")
                            && x.GetThemeFont("normal_font") != null && x.GetParsedText().Length > 0), $"{lang}/{size}: native rich text failed to render");
                        Check(rich.Any(label => label.GetParsedText().Contains("5%", StringComparison.Ordinal)),
                            $"{lang}/{size}: Wuppy preview lost its current-HP formula");
                    }
                    else
                    {
                        Check(ScreenField<Control>(screen, "_cachedRelicPopupLeft").IsInsideTree() && ScreenField<Control>(screen, "_cachedRelicPopupRight").IsInsideTree(), "Relic comparison did not mount both official popups");
                    }
                }
            }
            await VerifyStageVisuals(screen, viewport, lang);
            SetScreenField(screen, "_searchQuery", "__NO_ENTITY_MATCHES__");
            ScreenCall(screen, "RebuildEntryList", false);
            await WaitUiFrames();
            Check(!ScreenField<Control>(screen, "_stageHeader").IsVisibleInTree() && ScreenField<Control>(screen, "_listContainer").GetChildCount() == 1, "Empty search did not clear both panels");
            await VerifyNavigation(screen, viewport, lang);
        }
        finally
        {
            viewport.QueueFree();
            await WaitUiFrames();
            menu.Free();
            stack.Free();
        }
    }
}
