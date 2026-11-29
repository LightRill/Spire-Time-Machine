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
using MegaCrit.Sts2.Core.Models.Events;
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
using SpireTimeMachine.Engine.Handlers;

namespace SpireTimeMachine.UI;

public sealed partial class TimeMachineScreenController
{
    // =========================================================================
    // Event Two-Column Option Comparison Stage (Native Artwork + StS2 BBCode!)
    // =========================================================================

    private sealed class EventOptionPreviewItem
    {
        public string Key { get; init; } = string.Empty;
        public string Title { get; init; } = string.Empty;
        public string Description { get; init; } = string.Empty;
    }

    private void BuildEventComparisonStage(
        EntityTimeline timeline,
        VersionSnapshot? activeSnapshot,
        VersionSnapshot? previewSnapshot,
        bool isSameVersion,
        string lang)
    {
        bool activeDisabled = activeSnapshot?.IsDisabledInVersion == true;
        bool previewDisabled = previewSnapshot?.IsDisabledInVersion == true;

        EventModel? activeEvent = activeDisabled
            ? null
            : PreviewOverrideScope.CreatePreviewEvent(
                timeline.EntityId, activeSnapshot, forceVanilla: activeSnapshot == null);
        EventModel? previewEvent = previewDisabled
            ? null
            : PreviewOverrideScope.CreatePreviewEvent(
                timeline.EntityId, previewSnapshot, forceVanilla: previewSnapshot == null);

        // Always have a vanilla EventModel reference for the atmospheric header banner even if one side is disabled.
        EventModel? bannerEvent = activeEvent ?? previewEvent ?? PreviewOverrideScope.CreatePreviewEvent(
            timeline.EntityId, null, forceVanilla: true);

        if ((!activeDisabled && activeEvent == null) || (!previewDisabled && previewEvent == null))
        {
            BuildFallbackComparisonStage(timeline, previewSnapshot ?? activeSnapshot ?? timeline.Snapshots[0], lang);
            return;
        }

        List<EventOptionPreviewItem> activeOptions = activeEvent != null ? EvaluateEventInitialOptions(activeEvent, lang) : new();
        List<EventOptionPreviewItem> previewOptions = previewEvent != null ? EvaluateEventInitialOptions(previewEvent, lang) : new();

        var scroll = new ScrollContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            ClipContents = true,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        };
        _stageBody.AddChild(scroll);

        var content = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = Vector2.Zero
        };
        content.AddThemeConstantOverride("separation", 14);
        scroll.AddChild(content);

        // Optional atmospheric Event Portrait + Initial Prompt Strip (portrait loaded asynchronously off main thread!)
        if (bannerEvent != null)
        {
            Control? banner = TryCreateEventHeaderBanner(bannerEvent, timeline, lang);
            if (banner != null)
            {
                content.AddChild(banner);
            }
        }

        // Side-by-side Event Option Cards: Left = Currently Active | Right = Preview Target
        var cardsRow = new HBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = Vector2.Zero
        };
        cardsRow.AddThemeConstantOverride("separation", 14);
        content.AddChild(cardsRow);

        var leftCol = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = 1f,
            CustomMinimumSize = Vector2.Zero,
            ClipContents = true
        };
        leftCol.AddThemeConstantOverride("separation", 8);
        cardsRow.AddChild(leftCol);
        leftCol.AddChild(CreateActiveSideCaption(activeSnapshot, lang));
        leftCol.AddChild(activeDisabled
            ? CreateDisabledContentPlaceholder(timeline, activeSnapshot!, new Vector2(0f, 180f), lang)
            : CreateEventOptionsCard(activeOptions, compareAgainst: null, isActiveSide: true, lang, EventAvailability(activeEvent!, activeSnapshot, lang)));

        var midArrow = new VBoxContainer
        {
            Alignment = BoxContainer.AlignmentMode.Center,
            CustomMinimumSize = new Vector2(36f, 0f)
        };
        var evArrow = CreateLabel(isSameVersion ? "=" : "➔", 24, isSameVersion ? MutedCream : StsColors.gold);
        evArrow.HorizontalAlignment = HorizontalAlignment.Center;
        midArrow.AddChild(evArrow);
        cardsRow.AddChild(midArrow);

        var rightCol = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = 1f,
            CustomMinimumSize = Vector2.Zero,
            ClipContents = true
        };
        rightCol.AddThemeConstantOverride("separation", 8);
        cardsRow.AddChild(rightCol);
        rightCol.AddChild(CreatePreviewSideCaption(previewSnapshot, isSameVersion, lang));
        rightCol.AddChild(previewDisabled
            ? CreateDisabledContentPlaceholder(timeline, previewSnapshot!, new Vector2(0f, 180f), lang)
            : CreateEventOptionsCard(previewOptions, compareAgainst: activeDisabled ? null : activeOptions, isActiveSide: false, lang, EventAvailability(previewEvent!, previewSnapshot, lang)));

        content.AddChild(CreatePatchHistoryPanel(timeline, lang));

        var tipLbl = CreateLabel(
            IsEnglish(lang)
                ? "Left = Active · Right = Preview · Highlighted options differ between versions · Applies on next run"
                : "左侧为当前生效 · 右侧为预览 · 高亮选项表示版本差异 · 下一局生效",
            13,
            new Color(MutedCream.R, MutedCream.G, MutedCream.B, 0.72f));
        tipLbl.HorizontalAlignment = HorizontalAlignment.Center;
        _stageBody.AddChild(tipLbl);
    }

    private Control? TryCreateEventHeaderBanner(EventModel ev, EntityTimeline timeline, string lang)
    {
        string entryLower = ev.Id.Entry.ToLowerInvariant();
        string portraitPath = ImageHelper.GetImagePath($"events/{entryLower}.png");
        bool hasPortrait = ResourceLoader.Exists(portraitPath);

        string introText = string.Empty;
        try
        {
            using (PreviewOverrideScope.EnterPreviewContextFor(ev))
            {
                LocString intro = ev.InitialDescription;
                if (intro.Exists())
                {
                    ev.DynamicVars.AddTo(intro);
                    intro.Add("IsMultiplayer", false);
                    introText = intro.GetFormattedText().Replace("\n\n", "\n");
                }
            }
        }
        catch
        {
            introText = string.Empty;
        }

        if (!hasPortrait && string.IsNullOrWhiteSpace(introText))
        {
            return null;
        }

        var panel = new PanelContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = Vector2.Zero,
            ClipContents = true
        };
        panel.AddThemeStyleboxOverride("panel", CreateBoxStyle(new Color(0.08f, 0.11f, 0.16f, 0.78f), SubtleLine, 1, 10, 16, 14));

        var row = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        row.AddThemeConstantOverride("separation", 18);
        panel.AddChild(row);

        if (hasPortrait)
        {
            const float targetH = 210f;
            var thumbFrame = new PanelContainer
            {
                CustomMinimumSize = new Vector2(210f, targetH),
                SizeFlagsVertical = Control.SizeFlags.ShrinkCenter
            };
            thumbFrame.AddThemeStyleboxOverride("panel", CreateBoxStyle(new Color(0.04f, 0.06f, 0.09f, 0.92f), new Color(StsColors.gold.R, StsColors.gold.G, StsColors.gold.B, 0.42f), 1, 10, 4, 4));
            var texRect = new TextureRect
            {
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                SizeFlagsVertical = Control.SizeFlags.ExpandFill
            };
            thumbFrame.AddChild(texRect);
            row.AddChild(thumbFrame);

            int capturedRev = _stageRevision;
            _assetLoader.RequestResource<Texture2D>(
                portraitPath,
                () => _stageRevision == capturedRev && GodotObject.IsInstanceValid(texRect) && GodotObject.IsInstanceValid(thumbFrame),
                portraitTex =>
                {
                    if (portraitTex == null || !GodotObject.IsInstanceValid(texRect) || !GodotObject.IsInstanceValid(thumbFrame))
                    {
                        return;
                    }
                    texRect.Texture = portraitTex;
                    Vector2 texSize = portraitTex.GetSize();
                    if (texSize.Y > 1f)
                    {
                        float targetW = Mathf.Clamp(targetH * (texSize.X / texSize.Y), 160f, 300f);
                        thumbFrame.CustomMinimumSize = new Vector2(targetW, targetH);
                    }
                });
        }

        var textCol = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter
        };
        textCol.AddThemeConstantOverride("separation", 8);
        row.AddChild(textCol);

        string groupName = TranslateGroup(timeline.Group, lang);
        textCol.AddChild(CreateLabel(
            IsEnglish(lang) ? $"Event Scene · {groupName}" : $"事件场景 · {groupName}",
            13,
            StsColors.gold));

        if (!string.IsNullOrWhiteSpace(introText))
        {
            var introRich = CreateStsRichText(introText, 15, new Color(MutedCream.R, MutedCream.G, MutedCream.B, 0.92f));
            textCol.AddChild(introRich);
        }

        return panel;
    }

    private static List<EventOptionPreviewItem> EvaluateEventInitialOptions(EventModel ev, string lang)
    {
        var items = new List<EventOptionPreviewItem>();
        try
        {
            LocTable? table = LocManager.Instance?.GetTable(ev.LocTable);
            if (table == null)
            {
                return items;
            }

            string prefix = ev.Id.Entry + ".pages.INITIAL.options.";
            var seenOptionIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            using (PreviewOverrideScope.EnterPreviewContextFor(ev))
            {
                foreach (string key in table.Keys)
                {
                    if (!key.StartsWith(prefix, StringComparison.Ordinal) ||
                        !key.EndsWith(".title", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    string optionId = key[prefix.Length..^".title".Length];
                    if (string.IsNullOrEmpty(optionId) ||
                        optionId.Contains('.') ||
                        optionId.Equals("LOCKED", StringComparison.OrdinalIgnoreCase) ||
                        optionId.EndsWith("_LOCKED", StringComparison.OrdinalIgnoreCase) ||
                        !seenOptionIds.Add(optionId))
                    {
                        continue;
                    }

                    string optBaseKey = prefix + optionId;
                    var titleLoc = new LocString(ev.LocTable, optBaseKey + ".title");
                    var descLoc = new LocString(ev.LocTable, optBaseKey + ".description");
                    ev.DynamicVars.AddTo(titleLoc);
                    ev.DynamicVars.AddTo(descLoc);
                    titleLoc.Add("IsMultiplayer", false);
                    descLoc.Add("IsMultiplayer", false);

                    bool dynamicHp = ev is WuppyInTrouble && optionId == "BE_CAUTIOUS";
                    const int exampleHp = 80;
                    if (dynamicHp) descLoc.Add("HpLoss", exampleHp * 0.05m);
                    string titleText = titleLoc.Exists() ? titleLoc.GetFormattedText() : optionId;
                    string descText = descLoc.Exists() ? descLoc.GetFormattedText() : string.Empty;
                    if (dynamicHp)
                    {
                        descText += IsEnglish(lang)
                            ? $"\nExample at {exampleHp} current HP. The loss is 5% of current HP."
                            : $"\n示例按当前生命 {exampleHp} 点计算，实际损失为当前生命的 5%。";
                    }
                    string? costKey = (ev, optionId) switch
                    {
                        (ZenWeaver, "EMOTIONAL_AWARENESS") => "EmotionalAwarenessCost",
                        (ZenWeaver, "ARACHNID_ACUPUNCTURE") => "ArachnidAcupunctureCost",
                        (WaterloggedScriptorium, "TENTACLE_QUILL") => "Gold",
                        (WaterloggedScriptorium, "PRICKLY_SPONGE") => "PricklySpongeGold",
                        _ => null
                    };
                    if (costKey != null && ev.DynamicVars.TryGetValue(costKey, out var price))
                        descText += IsEnglish(lang) ? $"\nLocked below {price.IntValue} Gold." : $"\n金币低于 {price.IntValue} 时锁定。";

                    items.Add(new EventOptionPreviewItem
                    {
                        Key = optionId,
                        Title = titleText,
                        Description = descText
                    });
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"[{ModEntry.ModId}] Failed evaluating event options for {ev.Id}: {ex.Message}");
        }

        return items;
    }

    private static string? EventAvailability(EventModel ev, VersionSnapshot? snapshot, string lang)
    {
        using var scope = PreviewOverrideScope.EnterPreviewContextFor(ev);
        bool english = IsEnglish(lang);
        return ev switch
        {
            WuppyInTrouble => english ? "Appears only if no player has an event pet and every player can survive the HP loss."
                : "出现条件：所有玩家均无事件宠物，且当前生命高于本事件的生命损失。",
            ZenWeaver => english ? $"Each player needs at least {ev.DynamicVars["EmotionalAwarenessCost"].IntValue} Gold for this event to appear."
                : $"出现条件：每名玩家至少有 {ev.DynamicVars["EmotionalAwarenessCost"].IntValue} 金币。",
            EndlessConveyor => english
                ? $"Each player needs at least {EndlessConveyorV0991Handler.RequiredGold(snapshot?.TargetVersion)} Gold for this event to appear."
                : $"出现条件：每名玩家至少有 {EndlessConveyorV0991Handler.RequiredGold(snapshot?.TargetVersion)} 金币。",
            WaterloggedScriptorium => english
                ? $"Each player needs at least {WaterloggedScriptoriumV0991Handler.RequiredGold(snapshot?.TargetVersion)} Gold for this event to appear."
                : $"出现条件：每名玩家至少有 {WaterloggedScriptoriumV0991Handler.RequiredGold(snapshot?.TargetVersion)} 金币。",
            WhisperingHollow => english
                ? $"Each player needs at least {WhisperingHollowV0991Handler.RequiredGold(snapshot?.TargetVersion)} Gold for this event to appear."
                : $"出现条件：每名玩家至少有 {WhisperingHollowV0991Handler.RequiredGold(snapshot?.TargetVersion)} 金币。",
            MorphicGrove when snapshot?.TargetVersion == "0.99.1" => english
                ? "Each player needs at least 100 Gold. Players choose independently."
                : "每名玩家至少有 100 金币。玩家各自选择。",
            MorphicGrove => english
                ? "Each player needs at least 100 Gold and two transformable cards. The party votes together."
                : "每名玩家至少有 100 金币和两张可变化的牌。全队投票选择。",
            RoundTeaParty when snapshot?.TargetVersion == "0.99.1" => english ? "This event has no minimum HP requirement." : "此版本没有最低生命要求。",
            RoundTeaParty => english ? "Each player needs at least 12 HP for this event to appear." : "出现条件：每名玩家至少有 12 点生命。",
            _ => null
        };
    }

    private Control CreateEventOptionsCard(
        List<EventOptionPreviewItem> options,
        List<EventOptionPreviewItem>? compareAgainst,
        bool isActiveSide,
        string lang,
        string? availability)
    {
        Color borderColor = isActiveSide
            ? new Color(ActiveTeal.R, ActiveTeal.G, ActiveTeal.B, 0.42f)
            : new Color(StsColors.gold.R, StsColors.gold.G, StsColors.gold.B, 0.36f);

        var card = new PanelContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        card.AddThemeStyleboxOverride("panel", CreateBoxStyle(new Color(0.08f, 0.10f, 0.15f, 0.86f), borderColor, 1, 10, 14, 12));

        var col = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        col.AddThemeConstantOverride("separation", 8);
        card.AddChild(col);
        if (availability != null) col.AddChild(CreateStsRichText(availability, 13, MutedCream));

        Dictionary<string, EventOptionPreviewItem>? compareMap = compareAgainst?.ToDictionary(o => o.Key, StringComparer.OrdinalIgnoreCase);

        foreach (EventOptionPreviewItem opt in options)
        {
            bool changed = compareMap != null &&
                           compareMap.TryGetValue(opt.Key, out EventOptionPreviewItem? other) &&
                           (!string.Equals(opt.Description, other.Description, StringComparison.Ordinal) ||
                            !string.Equals(opt.Title, other.Title, StringComparison.Ordinal));

            Color optBg = changed
                ? new Color(0.14f, 0.18f, 0.24f, 0.94f)
                : new Color(0.10f, 0.13f, 0.19f, 0.78f);
            Color optBorder = changed
                ? new Color(WarnGold.R, WarnGold.G, WarnGold.B, 0.72f)
                : new Color(1f, 1f, 1f, 0.08f);

            var optPanel = new PanelContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            optPanel.AddThemeStyleboxOverride("panel", CreateBoxStyle(optBg, optBorder, changed ? 2 : 1, 8, 12, 9));

            var optCol = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            optCol.AddThemeConstantOverride("separation", 4);
            optPanel.AddChild(optCol);

            var titleRow = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            titleRow.AddThemeConstantOverride("separation", 8);
            optCol.AddChild(titleRow);

            var titleLbl = CreateLabel($"[{opt.Title}]", 14, changed ? WarnGold : StsColors.gold);
            titleLbl.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            titleLbl.CustomMinimumSize = Vector2.Zero;
            titleLbl.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            titleRow.AddChild(titleLbl);

            if (changed)
            {
                titleRow.AddChild(CreateLabel(IsEnglish(lang) ? "Changed" : "有变动", 12, WarnGold));
            }

            if (!string.IsNullOrWhiteSpace(opt.Description))
            {
                optCol.AddChild(CreateStsRichText(opt.Description, 14, SoftCream));
            }

            col.AddChild(optPanel);
        }

        if (options.Count == 0)
        {
            col.AddChild(CreateLabel(IsEnglish(lang) ? "(No initial options available)" : "（无可预览的初始选项）", 13, MutedCream));
        }

        return card;
    }

    private Control CreateStsRichText(string bbcodeText, int fontSize, Color defaultColor)
    {
        var rich = new MegaRichTextLabel
        {
            BbcodeEnabled = true,
            FitContent = true,
            AutoSizeEnabled = false,
            ScrollActive = false,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            Text = bbcodeText
        };
        var fontKey = ThemeConstants.RichTextLabel.NormalFont;
        rich.AddThemeFontOverride(fontKey, _root.GetThemeFont(fontKey, "RichTextLabel") ?? ThemeDB.FallbackFont);
        rich.AddThemeFontSizeOverride("normal_font_size", fontSize);
        rich.AddThemeColorOverride("default_color", defaultColor);
        rich.ApplyLocaleFontSubstitution(FontType.Regular, ThemeConstants.RichTextLabel.NormalFont);
        return rich;
    }

    private void BuildFallbackComparisonStage(EntityTimeline timeline, VersionSnapshot targetSnap, string lang)
    {
        var box = new PanelContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill
        };
        box.AddThemeStyleboxOverride("panel", CreateBoxStyle(new Color(0.10f, 0.13f, 0.19f, 0.75f), SubtleLine, 1, 8, 20, 16));
        var v = new VBoxContainer();
        v.AddThemeConstantOverride("separation", 10);
        box.AddChild(v);

        v.AddChild(CreateLabel($"ID: {timeline.EntityId} ({timeline.ClassName})", 15, MutedCream));
        var sum = CreateLabel(targetSnap.Entry.GetLocalizedSummary(lang), 18, SoftCream);
        sum.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        v.AddChild(sum);
        _stageBody.AddChild(box);
    }
}
