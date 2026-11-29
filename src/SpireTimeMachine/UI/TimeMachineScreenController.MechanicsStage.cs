using Godot;
using MegaCrit.Sts2.Core.Models;
using SpireTimeMachine.Core;
using SpireTimeMachine.Core.Models;

namespace SpireTimeMachine.UI;

public sealed partial class TimeMachineScreenController
{
    private static Control BuildMechanicsComparisonStage(EntityTimeline timeline, VersionSnapshot? active, VersionSnapshot? preview, string lang)
    {
        var scroll = new ScrollContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        };
        var content = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        content.AddThemeConstantOverride("separation", 14);
        scroll.AddChild(content);
        var row = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        row.AddThemeConstantOverride("separation", 14);
        content.AddChild(row);

        ModelId id = ModelId.Deserialize(timeline.EntityId);
        Texture2D? icon = timeline.EntityKind == EntityKind.Potion
            ? ModelDb.GetByIdOrNull<PotionModel>(id)?.Image : ModelDb.GetByIdOrNull<PowerModel>(id)?.Icon;
        row.AddChild(CreateMechanicCard(timeline, id, icon, active, CreateActiveSideCaption(active, lang), ActiveTeal, lang));
        row.AddChild(CreateMechanicCard(timeline, id, icon, preview, CreatePreviewSideCaption(preview, active == preview, lang), WarnGold, lang));
        content.AddChild(CreatePatchHistoryPanel(timeline, lang));
        return scroll;
    }

    private static Control CreateMechanicCard(EntityTimeline timeline, ModelId id, Texture2D? icon, VersionSnapshot? snapshot,
        Control caption, Color accent, string lang)
    {
        var panel = new PanelContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        panel.AddThemeStyleboxOverride("panel", CreateBoxStyle(new Color(0.08f, 0.11f, 0.16f, 0.85f), accent, 1, 10, 16, 14));
        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 12);
        panel.AddChild(column);
        column.AddChild(caption);
        if (icon != null)
            column.AddChild(new TextureRect { Texture = icon, CustomMinimumSize = new Vector2(64, 64),
                SizeFlagsHorizontal = Control.SizeFlags.ShrinkCenter, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, MouseFilter = Control.MouseFilterEnum.Ignore });
        var title = CreateLabel(ResolveLocalizedEntityName(timeline), 19, SoftCream);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        column.AddChild(title);
        string ruleKey = $"STM_SCREEN.RULE.{id.Entry}.{snapshot?.TargetVersion ?? "latest"}";
        string fallback = snapshot?.Entry.GetLocalizedSummary(lang) ?? (IsEnglish(lang) ? "Current game rule" : "当前游戏规则");
        var rule = CreateLabel(Loc(ruleKey, fallback), 17, SoftCream);
        rule.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        column.AddChild(rule);
        return panel;
    }
}
