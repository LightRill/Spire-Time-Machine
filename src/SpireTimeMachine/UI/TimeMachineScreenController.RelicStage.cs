using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Godot;
using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.Entities.UI;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Localization.Fonts;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.HoverTips;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Runs;
using SpireTimeMachine.Core;
using SpireTimeMachine.Core.Models;
using SpireTimeMachine.Engine;

namespace SpireTimeMachine.UI;

public sealed partial class TimeMachineScreenController
{
    private void BuildRelicComparisonStage(
        EntityTimeline timeline,
        VersionSnapshot? activeSnapshot,
        VersionSnapshot? previewSnapshot,
        bool isSameVersion,
        string lang)
    {
        bool activeDisabled = activeSnapshot?.IsDisabledInVersion == true;
        bool previewDisabled = previewSnapshot?.IsDisabledInVersion == true;

        RelicModel? activeRelic = activeDisabled
            ? null
            : PreviewOverrideScope.CreatePreviewRelic(timeline.EntityId, activeSnapshot, forceVanilla: activeSnapshot == null);
        RelicModel? previewRelic = previewDisabled
            ? null
            : PreviewOverrideScope.CreatePreviewRelic(timeline.EntityId, previewSnapshot, forceVanilla: previewSnapshot == null);

        if ((!activeDisabled && activeRelic == null) || (!previewDisabled && previewRelic == null))
        {
            BuildFallbackComparisonStage(timeline, previewSnapshot ?? activeSnapshot ?? timeline.Snapshots[0], lang);
            return;
        }

        var center = new CenterContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill
        };
        _stageBody.AddChild(center);

        var compareRow = new HBoxContainer();
        compareRow.AddThemeConstantOverride("separation", 20);
        center.AddChild(compareRow);

        const float relicScale = 0.43f;
        float tabletWidth = 864f * relicScale;
        Vector2 tabletSize = new Vector2(tabletWidth, tabletWidth);

        var leftCol = new VBoxContainer
        {
            Alignment = BoxContainer.AlignmentMode.Center,
            CustomMinimumSize = new Vector2(tabletWidth, 0f)
        };
        leftCol.AddThemeConstantOverride("separation", 10);
        compareRow.AddChild(leftCol);
        leftCol.AddChild(CreateActiveSideCaption(activeSnapshot, lang));
        leftCol.AddChild(activeDisabled
            ? CreateDisabledContentPlaceholder(timeline, activeSnapshot!, tabletSize, lang)
            : CreateNativeRelicTablet(activeRelic!, relicScale, isActiveSide: true));

        var arrowBox = new VBoxContainer
        {
            Alignment = BoxContainer.AlignmentMode.Center,
            CustomMinimumSize = new Vector2(56f, 0f)
        };
        var relicArrow = CreateLabel(isSameVersion ? "=" : "➔", 28, isSameVersion ? MutedCream : StsColors.gold);
        relicArrow.HorizontalAlignment = HorizontalAlignment.Center;
        arrowBox.AddChild(relicArrow);
        compareRow.AddChild(arrowBox);

        var rightCol = new VBoxContainer
        {
            Alignment = BoxContainer.AlignmentMode.Center,
            CustomMinimumSize = new Vector2(tabletWidth, 0f)
        };
        rightCol.AddThemeConstantOverride("separation", 10);
        compareRow.AddChild(rightCol);
        rightCol.AddChild(CreatePreviewSideCaption(previewSnapshot, isSameVersion, lang));
        rightCol.AddChild(previewDisabled
            ? CreateDisabledContentPlaceholder(timeline, previewSnapshot!, tabletSize, lang)
            : CreateNativeRelicTablet(previewRelic!, relicScale, isActiveSide: false));

        _stageBody.AddChild(CreatePatchHistoryPanel(timeline, lang));

        var tipLbl = CreateLabel(
            IsEnglish(lang)
                ? "Left = Active · Right = Preview · Click Apply to switch"
                : "左侧为当前生效 · 右侧为预览 · 切换版本后点击「应用」立即生效",
            13,
            new Color(MutedCream.R, MutedCream.G, MutedCream.B, 0.72f));
        tipLbl.HorizontalAlignment = HorizontalAlignment.Center;
        _stageBody.AddChild(tipLbl);
    }

    private Control CreateNativeRelicTablet(RelicModel relic, float scale, bool isActiveSide)
    {
        Vector2 slotSize = new Vector2(864f * scale, 864f * scale);
        Control? popup = null;
        Control? slot = null;

        try
        {
            popup = GetOrCreateReusableRelicPopup(isActiveSide);
            if (popup != null)
            {
                popup.GetParent()?.RemoveChild(popup);
                popup.SetAnchorsPreset(Control.LayoutPreset.TopLeft);
                popup.Position = Vector2.Zero;
                popup.Scale = Vector2.One * scale;
                MegaLabel? nameLabel = popup.GetNodeOrNull<MegaLabel>("RelicName");
                MegaLabel? rarityLabel = popup.GetNodeOrNull<MegaLabel>("Rarity");
                TextureRect? relicImage = popup.GetNodeOrNull<TextureRect>("RelicFrame/RelicImage");
                TextureRect? frame = popup.GetNodeOrNull<TextureRect>("RelicFrame/Frame");
                MegaRichTextLabel? descLabel = popup.GetNodeOrNull<MegaRichTextLabel>("VBoxContainer/RelicDescription");
                MegaRichTextLabel? flavorLabel = popup.GetNodeOrNull<MegaRichTextLabel>("VBoxContainer/HBoxContainer/FlavorText");

                nameLabel?.SetTextAutoSize(relic.Title.GetFormattedText());
                if (rarityLabel != null)
                {
                    var rarityLoc = new LocString("gameplay_ui", "RELIC_RARITY." + relic.Rarity.ToString().ToUpperInvariant());
                    rarityLabel.SetTextAutoSize(rarityLoc.Exists() ? rarityLoc.GetFormattedText() : relic.Rarity.ToString());
                    rarityLabel.Modulate = GetRelicRarityColor(relic.Rarity);
                }
                if (relicImage != null)
                {
                    relicImage.SelfModulate = Colors.White;
                    relicImage.Texture = relic.BigIcon;
                }
                if (frame?.Material is ShaderMaterial mat)
                {
                    Vector3 hsv = GetRelicRarityFrameHsv(relic.Rarity);
                    mat.SetShaderParameter(ShaderParamH, hsv.X);
                    mat.SetShaderParameter(ShaderParamS, hsv.Y);
                    mat.SetShaderParameter(ShaderParamV, hsv.Z);
                }
                descLabel?.SetTextAutoSize(relic.DynamicDescription.GetFormattedText());
                flavorLabel?.SetTextAutoSize(relic.Flavor.Exists() ? relic.Flavor.GetFormattedText() : string.Empty);

                slot = new Control { CustomMinimumSize = slotSize };
                slot.AddChild(popup);
                return slot;
            }
        }
        catch (Exception ex)
        {
            if (slot != null && GodotObject.IsInstanceValid(slot))
            {
                if (popup != null && GodotObject.IsInstanceValid(popup) && popup.GetParent() == slot)
                    slot.RemoveChild(popup);
                slot.Free();
            }
            Log.Warn($"[{ModEntry.ModId}] Native Relic tablet preview failed for {relic.Id}, using styled fallback: {ex.Message}");
        }

        // A failing native asset/getter also has to be safe on the fallback path.
        T? Read<T>(Func<T?> getter) where T : class
        {
            try { return getter(); } catch (Exception) { return null; }
        }
        string fallbackTitle = Read(() => relic.Title.GetFormattedText()) ?? relic.Id.Entry;
        Texture2D? fallbackIcon = Read(() => relic.BigIcon);
        string fallbackDescription = Read(() => relic.DynamicDescription.GetFormattedText()) ?? string.Empty;
        var fallbackPanel = new PanelContainer { CustomMinimumSize = slotSize };
        fallbackPanel.AddThemeStyleboxOverride("panel", CreateBoxStyle(new Color(0.11f, 0.16f, 0.21f, 0.92f), new Color(StsColors.gold.R, StsColors.gold.G, StsColors.gold.B, 0.45f), 1, 10, 18, 18));
        var box = new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        box.AddThemeConstantOverride("separation", 10);
        fallbackPanel.AddChild(box);

        var title = CreateLabel(fallbackTitle, 22, StsColors.gold);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        box.AddChild(title);

        if (fallbackIcon != null)
        {
            box.AddChild(new TextureRect
            {
                Texture = fallbackIcon,
                CustomMinimumSize = new Vector2(110f, 110f),
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                SizeFlagsHorizontal = Control.SizeFlags.ShrinkCenter
            });
        }

        var desc = new RichTextLabel
        {
            BbcodeEnabled = true,
            FitContent = true,
            Text = fallbackDescription,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        desc.AddThemeFontSizeOverride("normal_font_size", 16);
        desc.ApplyLocaleFontSubstitution(FontType.Regular, ThemeConstants.RichTextLabel.NormalFont);
        box.AddChild(desc);

        return fallbackPanel;
    }


    private static Color GetRelicRarityColor(RelicRarity rarity)
    {
        return rarity switch
        {
            RelicRarity.Uncommon => StsColors.blue,
            RelicRarity.Rare => StsColors.gold,
            RelicRarity.Shop => StsColors.blue,
            RelicRarity.Event => StsColors.green,
            RelicRarity.Ancient => StsColors.red,
            _ => StsColors.cream
        };
    }

    private static Vector3 GetRelicRarityFrameHsv(RelicRarity rarity)
    {
        return rarity switch
        {
            RelicRarity.Uncommon => new Vector3(0.426f, 0.8f, 1.1f),
            RelicRarity.Rare => new Vector3(1f, 0.8f, 1.15f),
            RelicRarity.Shop => new Vector3(0.525f, 2.5f, 0.85f),
            RelicRarity.Event => new Vector3(0.23f, 0.75f, 0.9f),
            RelicRarity.Ancient => new Vector3(0.875f, 3f, 0.9f),
            _ => new Vector3(0.95f, 0.25f, 0.9f)
        };
    }
}
