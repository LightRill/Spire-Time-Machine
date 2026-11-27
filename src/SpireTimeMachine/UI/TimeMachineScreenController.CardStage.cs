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
    private void BuildCardComparisonStage(
        EntityTimeline timeline,
        VersionSnapshot? activeSnapshot,
        VersionSnapshot? previewSnapshot,
        bool isSameVersion,
        string lang)
    {
        CardModel? activeCard = PreviewOverrideScope.CreatePreviewCard(
            timeline.EntityId, activeSnapshot, forceVanilla: activeSnapshot == null, upgraded: _showUpgradedPreview);
        CardModel? previewCard = PreviewOverrideScope.CreatePreviewCard(
            timeline.EntityId, previewSnapshot, forceVanilla: previewSnapshot == null, upgraded: _showUpgradedPreview);

        if (activeCard == null || previewCard == null)
        {
            BuildFallbackComparisonStage(timeline, previewSnapshot ?? activeSnapshot ?? timeline.Snapshots[0], lang);
            return;
        }

        bool canUpgrade = activeCard.MaxUpgradeLevel > 0 || previewCard.MaxUpgradeLevel > 0;

        var cardsCenter = new CenterContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill
        };
        _stageBody.AddChild(cardsCenter);

        var compareRow = new HBoxContainer();
        compareRow.AddThemeConstantOverride("separation", 26);
        cardsCenter.AddChild(compareRow);

        const float cardScale = 0.84f;
        Vector2 slotSize = new Vector2(NCard.defaultSize.X * cardScale + 12f, NCard.defaultSize.Y * cardScale + 14f);

        // Fixed column widths guarantee ZERO horizontal card shift when switching between short/long version strings!
        var leftCol = new VBoxContainer
        {
            Alignment = BoxContainer.AlignmentMode.Center,
            CustomMinimumSize = new Vector2(slotSize.X, 0f)
        };
        leftCol.AddThemeConstantOverride("separation", 10);
        compareRow.AddChild(leftCol);

        leftCol.AddChild(CreateActiveSideCaption(activeSnapshot, lang));
        AddLiveCardToParent(leftCol, activeCard, slotSize, cardScale, _showUpgradedPreview);

        // Fixed-width middle arrow column (72px) prevents "相同" vs "切换预览" from shifting cards horizontally.
        var arrowBox = new VBoxContainer
        {
            Alignment = BoxContainer.AlignmentMode.Center,
            CustomMinimumSize = new Vector2(72f, 0f)
        };
        var arrowLbl = CreateLabel(isSameVersion ? "=" : "➔", 30, isSameVersion ? MutedCream : StsColors.gold);
        arrowLbl.HorizontalAlignment = HorizontalAlignment.Center;
        arrowBox.AddChild(arrowLbl);
        var arrowSub = CreateLabel(
            isSameVersion ? (lang == "eng" ? "Same" : "相同") : (lang == "eng" ? "Preview" : "切换预览"),
            12,
            MutedCream);
        arrowSub.HorizontalAlignment = HorizontalAlignment.Center;
        arrowBox.AddChild(arrowSub);
        compareRow.AddChild(arrowBox);

        var rightCol = new VBoxContainer
        {
            Alignment = BoxContainer.AlignmentMode.Center,
            CustomMinimumSize = new Vector2(slotSize.X, 0f)
        };
        rightCol.AddThemeConstantOverride("separation", 10);
        compareRow.AddChild(rightCol);

        rightCol.AddChild(CreatePreviewSideCaption(previewSnapshot, isSameVersion, lang));
        AddLiveCardToParent(rightCol, previewCard, slotSize, cardScale, _showUpgradedPreview);

        // Bottom controls: Official NUpgradePreviewTickbox "查看升级" + tip
        var controlsCenter = new CenterContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        _stageBody.AddChild(controlsCenter);

        var controlsRow = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        controlsRow.AddThemeConstantOverride("separation", 12);
        controlsCenter.AddChild(controlsRow);

        if (canUpgrade)
        {
            string upgradeText = ResolveViewUpgradesLabel(lang);
            NTickbox? nativeUpgradeRow = TryInstantiateOfficialUpgradeTickbox(upgradeText);
            if (nativeUpgradeRow != null)
            {
                controlsRow.AddChild(nativeUpgradeRow);
                nativeUpgradeRow.IsTicked = _showUpgradedPreview;
                nativeUpgradeRow.Enable();
                nativeUpgradeRow.Connect(NTickbox.SignalName.Toggled, Callable.From<NTickbox>(tb =>
                {
                    _showUpgradedPreview = tb.IsTicked;
                    RebuildPreviewStage();
                }));
            }
            else
            {
                var fallbackToggle = new CheckBox
                {
                    Text = upgradeText,
                    ButtonPressed = _showUpgradedPreview
                };
                fallbackToggle.AddThemeFontSizeOverride("font_size", 24);
                fallbackToggle.AddThemeColorOverride("font_color", StsColors.gold);
                fallbackToggle.ApplyLocaleFontSubstitution(FontType.Regular, ThemeConstants.Label.Font);
                fallbackToggle.Toggled += pressed =>
                {
                    _showUpgradedPreview = pressed;
                    RebuildPreviewStage();
                };
                controlsRow.AddChild(fallbackToggle);
            }
        }

        _stageBody.AddChild(CreatePatchHistoryPanel(timeline, lang));

        var tipLbl = CreateLabel(
            lang == "eng"
                ? "Left = Active · Right = Preview · Hover cards for tooltips · Click Apply to switch"
                : "左卡为当前生效 · 右卡为预览 · 切换版本后点击「应用」立即生效",
            13,
            new Color(MutedCream.R, MutedCream.G, MutedCream.B, 0.72f));
        tipLbl.HorizontalAlignment = HorizontalAlignment.Center;
        _stageBody.AddChild(tipLbl);
    }

    /// <summary>
    /// Adds a sized slot directly into <paramref name="parent"/> FIRST so the slot is inside the active SceneTree
    /// before NCard enters the tree, guaranteeing <c>IsNodeReady() == true</c> and eliminating first-frame "Broken Card" placeholders.
    /// </summary>
    private void AddLiveCardToParent(Control parent, CardModel cardModel, Vector2 slotSize, float scale, bool upgradedPreview)
    {
        var slot = new Control
        {
            CustomMinimumSize = slotSize,
            MouseFilter = Control.MouseFilterEnum.Pass
        };
        parent.AddChild(slot);

        try
        {
            NCard? nCard = NCard.Create(cardModel, ModelVisibility.Visible);
            if (nCard != null)
            {
                NPreviewCardHolder? holder = NPreviewCardHolder.Create(nCard, showHoverTips: true, scaleOnHover: false);
                if (holder != null)
                {
                    holder.SetClickable(false);
                    holder.FocusMode = Control.FocusModeEnum.None;
                    holder.SetCardScale(Vector2.One * scale);
                    holder.Position = slotSize * 0.5f;
                    slot.AddChild(holder);
                    RefreshNCardVisualsNowAndDeferred(nCard, cardModel, upgradedPreview);
                    return;
                }

                nCard.Scale = Vector2.One * scale;
                nCard.Position = slotSize * 0.5f;
                slot.AddChild(nCard);
                RefreshNCardVisualsNowAndDeferred(nCard, cardModel, upgradedPreview);
                return;
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"[{ModEntry.ModId}] Native NCard preview failed for {cardModel.Id}, trying direct scene fallback: {ex.Message}");
        }

        try
        {
            PackedScene? scene = PreloadManager.Cache.GetScene(CardScenePath) ?? ResourceLoader.Load<PackedScene>(CardScenePath);
            if (scene != null)
            {
                NCard directCard = scene.Instantiate<NCard>(PackedScene.GenEditState.Disabled);
                directCard.Model = cardModel;
                directCard.Visibility = ModelVisibility.Visible;
                directCard.Scale = Vector2.One * scale;
                directCard.Position = slotSize * 0.5f;
                slot.AddChild(directCard);
                RefreshNCardVisualsNowAndDeferred(directCard, cardModel, upgradedPreview);
            }
        }
        catch (Exception ex)
        {
            Log.Error($"[{ModEntry.ModId}] Fallback card scene preview also failed for {cardModel.Id}: {ex.Message}");
        }
    }

    private static void RefreshNCardVisualsNowAndDeferred(NCard nCard, CardModel cardModel, bool upgradedPreview)
    {
        void Apply()
        {
            if (!GodotObject.IsInstanceValid(nCard) || !nCard.IsNodeReady() || nCard.Model == null)
            {
                return;
            }

            if (upgradedPreview && cardModel.IsUpgraded)
            {
                nCard.ShowUpgradePreview();
            }
            else
            {
                nCard.UpdateVisuals(PileType.None, CardPreviewMode.Normal);
            }

            TryApplyBigPortrait(nCard, cardModel);
        }

        Apply();
        // Safety deferred pass ensures even freshly instantiated pool cards on first frame refresh cleanly.
        Callable.From(Apply).CallDeferred();
    }

    private static void TryApplyBigPortrait(NCard nCard, CardModel cardModel)
    {
        try
        {
            Texture2D? big = cardModel.BigPortrait;
            if (big != null)
            {
                nCard.SetPortraitTexture(big);
            }
        }
        catch
        {
            // Keep default portrait if BigPortrait is unavailable.
        }
    }
}
