using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Localization.Fonts;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Relics;
using SpireTimeMachine.Engine;
using SpireTimeMachine.UI;

public partial class Acceptance
{
    private static RelicModel? _unavailableDescription;

    private static bool MissingPopup(ref Control? __result) { __result = null; return false; }

    private static void RejectDescription(RelicModel __instance)
    {
        if (ReferenceEquals(_unavailableDescription, __instance))
            throw new InvalidOperationException("native preview description unavailable");
    }

    private async Task VerifyStageVisuals(TimeMachineScreenController screen, SubViewport viewport, string lang)
    {
        var body = ScreenField<Control>(screen, "_stageBody");
        async Task Show(string entity, string version = "latest")
        {
            SetScreenField(screen, "_selectedEntityId", entity);
            SetScreenField(screen, "_previewVersionToken", version);
            ScreenCall(screen, "RebuildPreviewStage");
            await WaitUiFrames();
        }
        string[] Texts() => body.FindChildren("*", "RichTextLabel", true, false).OfType<MegaRichTextLabel>()
            .Where(r => r.IsVisibleInTree()).Select(r => r.GetParsedText()).ToArray();
        bool en = lang == "eng";
        await Show("EVENT.WUPPY_IN_TROUBLE");
        var hp = Texts().FirstOrDefault(t => t.Contains("5%"));
        Check(hp != null && hp.Contains("80") && hp.Contains("4") && !hp.Contains(en ? "Lose 0" : "失去0"),
            "Wuppy must show the current HP formula and a nonzero example");
        var rich = body.FindChildren("*", "RichTextLabel", true, false).OfType<MegaRichTextLabel>().First();
        var expectedFont = FontManager.GetSubstituteFont(lang, FontType.Regular) ??
            ScreenField<Control>(screen, "_root").GetThemeFont("normal_font", "RichTextLabel");
        Check(rich.IsNodeReady() && rich.GetThemeFont("normal_font").GetRid() == expectedFont.GetRid(), "Incorrect localized rich text font");
        await Show("EVENT.ZEN_WEAVER");
        Check(Texts().Any(t => t.Contains(en ? "Locked below 125" : "低于 125")) &&
            Texts().Any(t => t.Contains(en ? "Locked below 250" : "低于 250")), "Zen Weaver option thresholds");
        await Show("EVENT.WATERLOGGED_SCRIPTORIUM", "0.111.1");
        Check(Texts().Any(t => t.Contains(en ? "Locked below 99" : "低于 99")) &&
            Texts().Any(t => t.Contains(en ? "Locked below 120" : "低于 120")), "Scriptorium thresholds must follow each pane's historical variables");
        const string scriptorium = "EVENT.WATERLOGGED_SCRIPTORIUM";
        const string version = "0.111.1";
        const string component = "test-missing-component";
        var apply = ScreenField<Button>(screen, "_stageApplyButton");
        var available = ((StyleBoxFlat)apply.GetThemeStylebox("normal")).BgColor;
        Check(!apply.Disabled, "Healthy historical selection should be available");
        var guard = PatchOrchestrator.Instance.Guard;
        guard.MarkPendingHandler(scriptorium, component, version);
        try
        {
            await Show(scriptorium, version);
            var disabledStyle = (StyleBoxFlat)apply.GetThemeStylebox("disabled");
            Check(apply.Disabled && apply.Text == (en ? "Unavailable on this build" : "此版本当前不兼容") &&
                apply.TooltipText.Contains(component) && disabledStyle.BgColor != available &&
                disabledStyle.BorderColor.R > disabledStyle.BorderColor.B,
                "Unavailable selection must show the reason and the disabled warning style");
        }
        finally { guard.ResolvePendingHandler(scriptorium, version, component); }
        await Show(scriptorium, version);
        Check(!apply.Disabled && apply.TooltipText.Length == 0 && ((StyleBoxFlat)apply.GetThemeStylebox("normal")).BgColor == available,
            "Resolving compatibility must restore the available action");
        await Show("EVENT.ROUND_TEA_PARTY", "0.99.1");
        Check(Texts().Any(t => t.Contains(en ? "at least 12 HP" : "至少有 12 点生命")) &&
            Texts().Any(t => t.Contains(en ? "no minimum HP" : "没有最低生命")), "Tea Party HP gate must follow its era");

        await VerifyExoskeletonDossiers(body, lang, targetVersion => Show("MONSTER.EXOSKELETON", targetVersion));
        await Show("MONSTER.AEONGLASS", "0.103.2");
        var first = ScreenField<PanelContainer>(screen, "_cachedDoormaker1032Panel");
        var firstRid = first.GetCanvasItem();
        await Show("MONSTER.AEONGLASS", "0.99.1");
        var second = ScreenField<PanelContainer>(screen, "_cachedDoormaker0991Panel");
        Check(GodotObject.IsInstanceValid(first) && first.GetParent() == null && second.GetCanvasItem() != firstRid, "Historical Door era caches must coexist");
        await Show("MONSTER.AEONGLASS", "0.103.2");
        Check(first.IsInsideTree() && first.GetCanvasItem() == firstRid, "Historical Door panel and canvas RID must be reused");
        try
        {
            LocManager.Instance.SetLanguage(en ? "zhs" : "eng");
            await Show("MONSTER.AEONGLASS", "0.103.2");
            var translated = ScreenField<PanelContainer>(screen, "_cachedDoormaker1032Panel");
            Check(!GodotObject.IsInstanceValid(first) && !GodotObject.IsInstanceValid(second) && translated.GetCanvasItem() != firstRid,
                "Changing language must release both cached Door panels");
            Check(translated.FindChildren("*", "Label", true, false).OfType<Label>().Any(l => l.Text.Contains(en ? "闭门" : "Door")),
                "Door captions did not change language");
        }
        finally { LocManager.Instance.SetLanguage(lang); }
        await Show("RELIC.MEAT_CLEAVER");
        var popup = ScreenField<Control>(screen, "_cachedRelicPopupLeft");
        var popupRid = popup.GetCanvasItem();
        ScreenCall(screen, "DetachReusableStageControls");
        var relic = ModelDb.Relic<MeatCleaver>().ToMutable();
        var make = AccessTools.DeclaredMethod(typeof(TimeMachineScreenController), "CreateNativeRelicTablet");
        var owner = new Harmony("SpireTimeMachine.Tests.MissingRelicPreview");
        try
        {
            foreach (bool missing in new[] { true, false })
            {
                if (missing)
                    owner.Patch(AccessTools.DeclaredMethod(typeof(TimeMachineScreenController), "GetOrCreateReusableRelicPopup"),
                        prefix: new HarmonyMethod(typeof(Acceptance), nameof(MissingPopup)));
                else
                {
                    _unavailableDescription = relic;
                    owner.Patch(AccessTools.DeclaredPropertyGetter(typeof(RelicModel), nameof(RelicModel.DynamicDescription)),
                        prefix: new HarmonyMethod(typeof(Acceptance), nameof(RejectDescription)));
                }
                var before = Node.GetOrphanNodeIds().ToHashSet();
                for (int i = 0; i < 3; i++)
                {
                    var fallback = (Control)make.Invoke(screen, [relic, 0.43f, true])!;
                    Check(fallback is PanelContainer && fallback.GetCanvasItem().IsValid, "Relic error path did not produce a usable fallback");
                    viewport.AddChild(fallback);
                    fallback.Free();
                }
                Check(!Node.GetOrphanNodeIds().Except(before).Any(), "Relic preview leaked orphan nodes");
                Check(GodotObject.IsInstanceValid(popup) && popup.GetParent() == null && popup.GetCanvasItem() == popupRid,
                    "Relic failure lost the reusable native popup");
                owner.UnpatchAll(owner.Id);
            }
        }
        finally
        {
            _unavailableDescription = null;
            owner.UnpatchAll(owner.Id);
        }
        await Show("RELIC.MEAT_CLEAVER");
        Check(popup.IsInsideTree() && popup.GetCanvasItem() == popupRid, "Relic popup was not reusable after failure");
        await Show("EVENT.WUPPY_IN_TROUBLE");
        GD.Print($"PASS native {lang} event HP/lock conditions, rich text font, Door language/cache RIDs and repeated missing/throwing relic popups");
    }

    private static async Task VerifyExoskeletonDossiers(Control body, string lang, Func<string, Task> show)
    {
        const string entity = "MONSTER.EXOSKELETON";
        var profiles = PatchOrchestrator.Instance.Profiles;
        string original = profiles.GetSelectedVersionOrLatest(entity);
        bool en = lang == "eng";
        string capLabel = en ? "Hard to Kill" : "难以杀灭";
        string latest = en ? "HP loss capped at 9 after Block" : "格挡后生命损失上限 9";
        string legacy = en ? "Damage capped at 9 before Block" : "格挡前伤害上限 9";
        void CheckRow(string property, string active, string preview)
        {
            var labels = body.FindChildren("*", "Label", true, false).OfType<Label>()
                .Where(label => label.IsVisibleInTree() && label.Text == property).OrderBy(label => label.GlobalPosition.X).ToArray();
            Check(labels.Length == 2 && labels[0].GlobalPosition.X < labels[1].GlobalPosition.X,
                $"{lang}: expected a {property} row in both Exoskeleton dossiers");
            var values = labels.Select(label => label.GetParent().GetChild<Label>(1).Text).ToArray();
            Check(values.SequenceEqual(new[] { active, preview }), $"{lang}/{property}: expected {active} | {preview}, got {string.Join(" | ", values)}");
        }
        try
        {
            profiles.SetEntityVersion(entity, "latest");
            foreach (var (version, a8) in new[] { ("0.113.0", "26 – 30"), ("0.107.1", "25 – 29") })
            {
                await show(version);
                CheckRow(capLabel, latest, legacy);
                CheckRow(en ? "Ascension A8 HP" : "进阶 A8 生命", "26 – 30", a8);
            }
            profiles.SetEntityVersion(entity, "0.107.1");
            await show("0.113.0");
            CheckRow(capLabel, legacy, legacy);
            await show("latest");
            CheckRow(capLabel, legacy, latest);
            profiles.SetEntityVersion(entity, "latest");
            await show("latest");
            CheckRow(capLabel, latest, latest);
        }
        finally { profiles.SetEntityVersion(entity, original); }
        GD.Print($"PASS native {lang} Exoskeleton dossiers: 0.107.1/0.113.0 before Block, latest after Block and historical A8 HP");
    }
}
