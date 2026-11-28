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
        }
        finally
        {
            singleton.SetValue(null, previousManager);
            hotkeys.Free();
            LocManager.Instance.SetLanguage(language);
        }
        GD.Print("PASS native screen in English and Chinese at 1280x720, 1920x1080, 2560x1440 and 3440x1440");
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
            int legacyIndex = shareMenu.GetItemIndex(3);
            Check(shareMenu.GetItemId(0) == 0 && legacyIndex > 0 &&
                shareMenu.GetItemText(legacyIndex) == (lang == "eng" ? "Copy Legacy Code (STM1)" : "复制旧版兼容码 (STM1)"),
                $"{lang}: missing localized legacy export or incorrect default co-op action");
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
