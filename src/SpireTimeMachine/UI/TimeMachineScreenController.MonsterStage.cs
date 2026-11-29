using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Godot;
using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Ascension;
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
using MegaCrit.Sts2.Core.Nodes.Vfx.Backgrounds;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Runs;
using SpireTimeMachine.Core;
using SpireTimeMachine.Core.Models;
using SpireTimeMachine.Engine;
using SpireTimeMachine.Engine.Handlers;
using SpireTimeMachine.Engine.LegacyModels;

namespace SpireTimeMachine.UI;

public sealed partial class TimeMachineScreenController
{
    // =========================================================================
    // Monster Two-Dossier Side-by-Side Comparison Stage (Matches Cards & Relics!)
    // =========================================================================

    private void BuildMonsterComparisonStage(
        EntityTimeline timeline,
        VersionSnapshot? activeSnapshot,
        VersionSnapshot? previewSnapshot,
        bool isSameVersion,
        string lang)
    {
        // Collect ALL properties touched across ANY snapshot in this monster's timeline
        bool hasHpChanges = timeline.Snapshots.Any(s => s.Entry.RollbackTo.Monster?.MinInitialHp != null || s.Entry.RollbackTo.Monster?.MaxInitialHp != null);
        var allTrackedProps = new List<string>();
        foreach (VersionSnapshot snap in timeline.Snapshots)
        {
            if (snap.Entry.RollbackTo.Monster?.IntProperties != null)
            {
                foreach (string key in snap.Entry.RollbackTo.Monster.IntProperties.Keys)
                {
                    if (!allTrackedProps.Contains(key))
                    {
                        allTrackedProps.Add(key);
                    }
                }
            }
        }

        if (string.Equals(timeline.ClassName, "Axebot", StringComparison.Ordinal))
        {
            allTrackedProps.Add("AxebotEncounterMode");
        }
        else if (string.Equals(timeline.ClassName, "Exoskeleton", StringComparison.Ordinal))
        {
            allTrackedProps.Add("ExoskeletonHardToKill");
        }
        else if (string.Equals(timeline.ClassName, "InfestedPrism", StringComparison.Ordinal))
        {
            allTrackedProps.Add("InfestedPrismVitalSpark");
            allTrackedProps.Add("InfestedPrismTurn2Move");
            allTrackedProps.Add("InfestedPrismTurn4Move");
        }
        else if (string.Equals(timeline.ClassName, "SkulkingColony", StringComparison.Ordinal))
        {
            allTrackedProps.Add("SkulkingColonyHardenedShell");
            allTrackedProps.Add("SkulkingColonyMoves");
        }
        else if (string.Equals(timeline.ClassName, "HauntedShip", StringComparison.Ordinal))
        {
            allTrackedProps.Add("HauntedShipMoves");
        }
        else if (string.Equals(timeline.ClassName, "PunchConstruct", StringComparison.Ordinal))
        {
            allTrackedProps.Add("PunchConstructMoves");
        }
        else if (string.Equals(timeline.ClassName, "FossilStalker", StringComparison.Ordinal))
        {
            allTrackedProps.Add("FossilStalkerSuck");
        }
        else if (string.Equals(timeline.ClassName, "Crusher", StringComparison.Ordinal) ||
                 string.Equals(timeline.ClassName, "Rocket", StringComparison.Ordinal))
        {
            allTrackedProps.Add("CrabRageStrength");
        }
        else if (string.Equals(timeline.ClassName, "DecimillipedeSegmentFront", StringComparison.Ordinal))
        {
            allTrackedProps.Add("DecimillipedeSegmentHp");
        }
        else if (string.Equals(timeline.ClassName, "LivingFog", StringComparison.Ordinal))
        {
            allTrackedProps.Add("LivingFogBloat");
        }
        else if (string.Equals(timeline.ClassName, "TerrorEel", StringComparison.Ordinal))
        {
            allTrackedProps.Add("TerrorEelVigor");
        }
        else if (string.Equals(timeline.ClassName, "TestSubject", StringComparison.Ordinal))
        {
            allTrackedProps.Add("TestSubjectPhase2");
        }
        else if (string.Equals(timeline.ClassName, "TheForgotten", StringComparison.Ordinal))
        {
            allTrackedProps.Add("TheForgottenDread");
        }
        else if (string.Equals(timeline.ClassName, "Aeonglass", StringComparison.Ordinal))
        {
            allTrackedProps.Insert(0, "AeonglassBossIdentity");
            allTrackedProps.Add("AeonglassBossMechanics");
            allTrackedProps.Add("AeonglassBossMoves");
            allTrackedProps.Add("AeonglassDreadNote");
        }
        else if (string.Equals(timeline.ClassName, "Seapunk", StringComparison.Ordinal))
        {
            allTrackedProps.Add("SeapunkEncounter");
        }
        else if (string.Equals(timeline.ClassName, "Tunneler", StringComparison.Ordinal))
        {
            allTrackedProps.Add("TunnelerEncounter");
        }

        MonsterStatBundle activeStats = EvaluateMonsterStats(timeline.ClassName, activeSnapshot, allTrackedProps, lang);
        MonsterStatBundle previewStats = EvaluateMonsterStats(timeline.ClassName, previewSnapshot, allTrackedProps, lang);

        var scroll = new ScrollContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = Vector2.Zero,
            ClipContents = true,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        };
        _stageBody.AddChild(scroll);

        var content = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = Vector2.Zero
        };
        content.AddThemeConstantOverride("separation", 12);
        scroll.AddChild(content);

        // Live animated Bestiary monster showcase banner (or official Doormaker legacy showcase when previewing Doormaker eras)
        TryAddMonsterVisualShowcase(content, timeline, previewSnapshot, lang);

        // Two side-by-side Monster Dossier Cards: Left = Currently Active | Right = Preview Target
        var cardsRow = new HBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = Vector2.Zero
        };
        cardsRow.AddThemeConstantOverride("separation", 12);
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
        leftCol.AddChild(CreateMonsterDossierCard(timeline, activeSnapshot, activeStats, compareAgainst: null, allTrackedProps, hasHpChanges, isActiveSide: true, lang));

        var midArrow = new VBoxContainer
        {
            Alignment = BoxContainer.AlignmentMode.Center,
            CustomMinimumSize = new Vector2(32f, 0f)
        };
        var monArrow = CreateLabel(isSameVersion ? "=" : "➔", 24, isSameVersion ? MutedCream : StsColors.gold);
        monArrow.HorizontalAlignment = HorizontalAlignment.Center;
        midArrow.AddChild(monArrow);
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
        rightCol.AddChild(CreateMonsterDossierCard(timeline, previewSnapshot, previewStats, compareAgainst: activeStats, allTrackedProps, hasHpChanges, isActiveSide: false, lang));

        // Unified Patch History Timeline Box (with unambiguous per-transition 5-tier badges!)
        content.AddChild(CreatePatchHistoryPanel(timeline, lang));

        var tipLbl = CreateLabel(
            IsEnglish(lang)
                ? "Green = lower monster stat · Red = higher monster stat · Applies on next run"
                : "绿字 = 怪物数值降低 · 红字 = 怪物数值提高 · 下一局生效",
            13,
            new Color(MutedCream.R, MutedCream.G, MutedCream.B, 0.72f));
        tipLbl.HorizontalAlignment = HorizontalAlignment.Center;
        _stageBody.AddChild(tipLbl);
    }


    private Control CreateMonsterDossierCard(
        EntityTimeline timeline,
        VersionSnapshot? snapshot,
        MonsterStatBundle stats,
        MonsterStatBundle? compareAgainst,
        List<string> trackedProps,
        bool highlightHp,
        bool isActiveSide,
        string lang)
    {
        Color borderColor = isActiveSide
            ? new Color(ActiveTeal.R, ActiveTeal.G, ActiveTeal.B, 0.42f)
            : new Color(StsColors.gold.R, StsColors.gold.G, StsColors.gold.B, 0.36f);

        var card = new PanelContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = Vector2.Zero,
            ClipContents = true
        };
        card.AddThemeStyleboxOverride("panel", CreateBoxStyle(new Color(0.08f, 0.10f, 0.15f, 0.86f), borderColor, 1, 10, 14, 12));

        var col = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = Vector2.Zero
        };
        col.AddThemeConstantOverride("separation", 8);
        card.AddChild(col);

        // HP Section (always show real Base & A8 HP!)
        string baseHpText = FormatHpRange(stats.BaseMinHp, stats.BaseMaxHp);
        string ascHpText = FormatHpRange(stats.AscMinHp, stats.AscMaxHp);

        Color baseHpColor = PickMonsterDiffColor(stats.BaseMaxHp, compareAgainst?.BaseMaxHp, lowerIsBetterForPlayer: true);
        Color ascHpColor = PickMonsterDiffColor(stats.AscMaxHp, compareAgainst?.AscMaxHp, lowerIsBetterForPlayer: true);
        if (compareAgainst != null && stats.BaseMinHp != compareAgainst.BaseMinHp && baseHpColor == SoftCream)
        {
            baseHpColor = PickMonsterDiffColor(stats.BaseMinHp, compareAgainst.BaseMinHp, lowerIsBetterForPlayer: true);
        }
        if (compareAgainst != null && stats.AscMinHp != compareAgainst.AscMinHp && ascHpColor == SoftCream)
        {
            ascHpColor = PickMonsterDiffColor(stats.AscMinHp, compareAgainst.AscMinHp, lowerIsBetterForPlayer: true);
        }

        col.AddChild(CreateDossierStatLine(IsEnglish(lang) ? "Base HP" : "普通初始生命", baseHpText, baseHpColor, highlightHp));
        col.AddChild(CreateDossierStatLine(IsEnglish(lang) ? "Ascension A8 HP" : "进阶 A8 生命", ascHpText, ascHpColor, highlightHp));

        if (trackedProps.Count > 0)
        {
            col.AddChild(new HSeparator { Modulate = new Color(1f, 1f, 1f, 0.10f) });
            foreach (string propName in trackedProps)
            {
                if (!stats.Props.TryGetValue(propName, out (int? BaseVal, int? AscVal, string? CustomText) cur))
                {
                    continue;
                }

                string label = TranslateMonsterProperty(propName, lang);
                string valueText = cur.CustomText ?? FormatBaseAndAsc(cur.BaseVal, cur.AscVal, timeline, snapshot, propName);

                Color valColor = SoftCream;
                if (compareAgainst != null && compareAgainst.Props.TryGetValue(propName, out var prev))
                {
                    bool lowerIsBetterForPlayer = !string.Equals(propName, "SkulkingColonyHardenedShell", StringComparison.Ordinal);
                    if (cur.BaseVal != prev.BaseVal)
                    {
                        valColor = PickMonsterDiffColor(cur.BaseVal, prev.BaseVal, lowerIsBetterForPlayer);
                    }
                    else if (cur.AscVal != prev.AscVal)
                    {
                        valColor = PickMonsterDiffColor(cur.AscVal, prev.AscVal, lowerIsBetterForPlayer);
                    }
                    else if (!string.Equals(cur.CustomText, prev.CustomText, StringComparison.Ordinal))
                    {
                        valColor = WarnGold;
                    }
                }

                col.AddChild(CreateDossierStatLine(label, valueText, valColor, highlight: true));
            }
        }

        return card;
    }

    private static Control CreateDossierStatLine(string label, string value, Color valueColor, bool highlight)
    {
        Color labelColor = highlight ? MutedCream : new Color(MutedCream.R, MutedCream.G, MutedCream.B, 0.65f);

        // Long or multi-line descriptive values stack cleanly underneath a compact label header
        // so both side-by-side cards stay strictly locked to 50% width with zero horizontal overflow.
        if (value.Contains('\n') || EstimateDisplayWidth(value) > 22)
        {
            var block = new VBoxContainer
            {
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                CustomMinimumSize = Vector2.Zero
            };
            block.AddThemeConstantOverride("separation", 2);

            var lbl = CreateLabel(label, 13, labelColor);
            lbl.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            lbl.CustomMinimumSize = Vector2.Zero;
            lbl.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            block.AddChild(lbl);

            var val = CreateLabel(value, 14, valueColor);
            val.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            val.CustomMinimumSize = Vector2.Zero;
            val.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            block.AddChild(val);

            return block;
        }

        var row = new HBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = Vector2.Zero
        };
        row.AddThemeConstantOverride("separation", 8);

        var inlineLbl = CreateLabel(label, 14, labelColor);
        inlineLbl.SizeFlagsHorizontal = Control.SizeFlags.ShrinkBegin;
        inlineLbl.VerticalAlignment = VerticalAlignment.Center;
        row.AddChild(inlineLbl);

        var inlineVal = CreateLabel(value, 15, valueColor);
        inlineVal.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        inlineVal.CustomMinimumSize = Vector2.Zero;
        inlineVal.HorizontalAlignment = HorizontalAlignment.Right;
        inlineVal.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        row.AddChild(inlineVal);

        return row;
    }

    private static int EstimateDisplayWidth(string text)
    {
        int width = 0;
        for (int i = 0; i < text.Length; i++)
        {
            width += text[i] > 127 ? 2 : 1;
        }
        return width;
    }

    private static Color PickMonsterDiffColor(int? previewVal, int? activeVal, bool lowerIsBetterForPlayer)
    {
        if (!previewVal.HasValue || !activeVal.HasValue || previewVal.Value == activeVal.Value)
        {
            return SoftCream;
        }
        bool betterForPlayer = lowerIsBetterForPlayer ? previewVal.Value < activeVal.Value : previewVal.Value > activeVal.Value;
        return betterForPlayer ? BadgeBuffColor : BadgeNerfColor;
    }

    private static MonsterStatBundle EvaluateMonsterStats(string className, VersionSnapshot? snapshot, List<string> propNames, string lang)
    {
        var bundle = new MonsterStatBundle();
        if (string.IsNullOrWhiteSpace(className))
        {
            return bundle;
        }

        try
        {
            Type? monsterType = typeof(MonsterModel).Assembly.GetType($"MegaCrit.Sts2.Core.Models.Monsters.{className}");
            if (monsterType == null) return bundle;

            // IMPORTANT: Always fetch canonical instance from ModelDb first — calling Activator.CreateInstance
            // when ModelDb is already initialized throws DuplicateModelException!
            object? instance = ModelDb.GetByIdOrNull<MonsterModel>(ModelDb.GetId(monsterType))
                ?? Activator.CreateInstance(monsterType);
            if (instance == null) return bundle;

            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

            int? ReadInt(string propName, bool hasAscension)
            {
                try
                {
                    using (PreviewOverrideScope.EnterMonsterPreview(snapshot, forceVanilla: snapshot == null))
                    using (PreviewOverrideScope.EnterAscensionSimulation(hasAscension))
                    {
                        PropertyInfo? prop = monsterType.GetProperty(propName, flags);
                        MethodInfo? getter = prop?.GetGetMethod(nonPublic: true);
                        if (getter == null || prop!.PropertyType != typeof(int)) return null;
                        object? val = getter.IsStatic ? getter.Invoke(null, null) : getter.Invoke(instance, null);
                        return val is int iv ? iv : null;
                    }
                }
                catch
                {
                    return null;
                }
            }

            bundle.BaseMinHp = ReadInt("MinInitialHp", hasAscension: false);
            bundle.BaseMaxHp = ReadInt("MaxInitialHp", hasAscension: false);
            bundle.AscMinHp = ReadInt("MinInitialHp", hasAscension: true);
            bundle.AscMaxHp = ReadInt("MaxInitialHp", hasAscension: true);

            // For Aeonglass -> Doormaker eras (v0.103.2 / v0.99.1), show authentic Doormaker HP (489 / A8: 512)
            // without touching vanilla Aeonglass stats used in Dread mode.
            bool isDoormaker1032 = string.Equals(className, "Aeonglass", StringComparison.Ordinal) &&
                string.Equals(snapshot?.TargetVersion, "0.103.2", StringComparison.OrdinalIgnoreCase);
            bool isDoormaker991 = string.Equals(className, "Aeonglass", StringComparison.Ordinal) &&
                string.Equals(snapshot?.TargetVersion, "0.99.1", StringComparison.OrdinalIgnoreCase);
            if (isDoormaker1032 || isDoormaker991)
            {
                bundle.BaseMinHp = 489;
                bundle.BaseMaxHp = 489;
                bundle.AscMinHp = 512;
                bundle.AscMaxHp = 512;
            }

            MonsterOverride? ov = snapshot?.Entry.RollbackTo.Monster;

            foreach (string propName in propNames)
            {
                if (propName == "ExoskeletonHardToKill")
                {
                    bool beforeBlock = snapshot?.Entry.RollbackTo.HandlerId == HistoricalPowerHandlers.ExoskeletonDamageCapHandlerId;
                    string cap = beforeBlock
                        ? (IsEnglish(lang) ? "Damage capped at 9 before Block" : "格挡前伤害上限 9")
                        : (IsEnglish(lang) ? "HP loss capped at 9 after Block" : "格挡后生命损失上限 9");
                    bundle.Props[propName] = (null, null, cap);
                    continue;
                }

                // Special clarity for Axebot.RespawnMaxHpBonus: on initial spawn RespawnCount == 0,
                // so vanilla computes 0 * 10 = 0 even though each respawn actually adds +10 Max HP!
                if (string.Equals(propName, "RespawnMaxHpBonus", StringComparison.Ordinal))
                {
                    bool zeroed = ov?.IntProperties != null &&
                                  ov.IntProperties.TryGetValue("RespawnMaxHpBonus", out MonsterIntValue? spec) &&
                                  spec.Base == 0;
                    bundle.Props[propName] = zeroed
                        ? (0, 0, IsEnglish(lang) ? "0 (Disabled)" : "0（复活不加血）")
                        : (10, 10, IsEnglish(lang) ? "+10 / Respawn" : "每次复活 +10");
                    continue;
                }

                if (string.Equals(propName, "AxebotEncounterMode", StringComparison.Ordinal))
                {
                    bool is103 = string.Equals(snapshot?.TargetVersion, "0.103.2", StringComparison.OrdinalIgnoreCase);
                    bundle.Props[propName] = is103
                        ? (null, null, IsEnglish(lang) ? "2 Axebots · Random AI (+4 Str Sharpen, 1 Wk/Fr)" : "两台机器人 · 随机AI（打磨+4力、1弱1脆）")
                        : (null, null, IsEnglish(lang) ? "1 Axebot · Alternating (2 Weak / 2 Frail)" : "单台机器人 · 固定交替（2弱2脆）");
                    continue;
                }

                if (string.Equals(propName, "InfestedPrismVitalSpark", StringComparison.Ordinal))
                {
                    bool is103 = string.Equals(snapshot?.TargetVersion, "0.103.2", StringComparison.OrdinalIgnoreCase);
                    bundle.Props[propName] = is103
                        ? (null, null, IsEnglish(lang) ? "1st hit/turn gives attacker +1 Energy" : "每回合首击给攻击者 +1 能量")
                        : (null, null, IsEnglish(lang) ? "Afflicts Skills with Tainted (2 / A9:3)" : "技能牌附加污秽（2 / A9:3）");
                    continue;
                }

                if (string.Equals(propName, "InfestedPrismTurn2Move", StringComparison.Ordinal))
                {
                    string? ver = snapshot?.TargetVersion;
                    if (string.Equals(ver, "0.103.2", StringComparison.OrdinalIgnoreCase))
                    {
                        bundle.Props[propName] = (null, null, IsEnglish(lang) ? "Radiate 16(A9:18) + 16(18) Blk" : "辐射 16(A9:18)伤 + 16(18)格挡");
                    }
                    else if (string.Equals(ver, "0.111.1", StringComparison.OrdinalIgnoreCase))
                    {
                        bundle.Props[propName] = (null, null, IsEnglish(lang) ? "Radiate 11(A9:13) + 11(13) Blk" : "辐射 11(A9:13)伤 + 11(13)格挡");
                    }
                    else
                    {
                        bundle.Props[propName] = (null, null, IsEnglish(lang) ? "Jab 15(A9:17) dmg" : "刺击 15(A9:17)伤");
                    }
                    continue;
                }

                if (string.Equals(propName, "InfestedPrismTurn4Move", StringComparison.Ordinal))
                {
                    string? ver = snapshot?.TargetVersion;
                    if (string.Equals(ver, "0.103.2", StringComparison.OrdinalIgnoreCase))
                    {
                        bundle.Props[propName] = (null, null, IsEnglish(lang) ? "Pulsate 20(22) Blk + 4(5) Str" : "脉动 20(A8:22)格挡 + 4(A9:5)力量");
                    }
                    else if (string.Equals(ver, "0.111.1", StringComparison.OrdinalIgnoreCase))
                    {
                        bundle.Props[propName] = (null, null, IsEnglish(lang) ? "Pulsate 8(10) + 20(22) Blk" : "脉动 8(10)伤 + 20(A8:22)格挡");
                    }
                    else
                    {
                        bundle.Props[propName] = (null, null, IsEnglish(lang) ? "Pulsate 8(10) + 1 Vuln" : "脉动 8(10)伤 + 1 易伤");
                    }
                    continue;
                }

                if (string.Equals(propName, "SkulkingColonyHardenedShell", StringComparison.Ordinal))
                {
                    bool is103 = string.Equals(snapshot?.TargetVersion, "0.103.2", StringComparison.OrdinalIgnoreCase);
                    bundle.Props[propName] = is103
                        ? (15, 15, IsEnglish(lang) ? "15 dmg / turn" : "每回合最多 15 伤")
                        : (20, 20, IsEnglish(lang) ? "20 dmg / turn" : "每回合最多 20 伤");
                    continue;
                }

                if (string.Equals(propName, "SkulkingColonyMoves", StringComparison.Ordinal))
                {
                    string? ver = snapshot?.TargetVersion;
                    if (string.Equals(ver, "0.99.1", StringComparison.OrdinalIgnoreCase))
                    {
                        bundle.Props[propName] = (null, null, IsEnglish(lang)
                            ? "Smash 9(11)+4 Dazed → Zoom 16(17) → Inertia 10(13) Blk+3 Str → Super Crab 6(7)×2"
                            : "重击 9(11)+4晕眩 → 猛冲 16(17) → 惯性 10(13)挡+3力 → 超级蟹 6(7)×2");
                    }
                    else if (string.Equals(ver, "0.103.2", StringComparison.OrdinalIgnoreCase))
                    {
                        bundle.Props[propName] = (null, null, IsEnglish(lang)
                            ? "T1 Smash 12(13) → T2 Zoom + 10(13) Blk → Inertia → Stabs"
                            : "T1 重击 12(13) → T2 猛冲 + 10(13)格挡 → 惯性 → 刺击");
                    }
                    else
                    {
                        bundle.Props[propName] = (null, null, IsEnglish(lang)
                            ? "T1/T2 Zoom 14(16) (no Block) → Inertia → Stabs"
                            : "T1/T2 连续猛冲 14(16)（无格挡）→ 惯性 → 刺击");
                    }
                    continue;
                }

                if (string.Equals(propName, "HauntedShipMoves", StringComparison.Ordinal))
                {
                    string? ver = snapshot?.TargetVersion;
                    if (string.Equals(ver, "0.99.1", StringComparison.OrdinalIgnoreCase))
                    {
                        bundle.Props[propName] = (null, null, IsEnglish(lang)
                            ? "T1 Ram 10(11)+2 Wound → Even Haunt (2 Wk/Fr/Vuln) · Odd Random"
                            : "T1 撞击速度 10(11)+2伤口 → 偶数回合闹鬼(2弱/脆/易) · 奇数随机");
                    }
                    else if (string.Equals(ver, "0.103.2", StringComparison.OrdinalIgnoreCase))
                    {
                        bundle.Props[propName] = (null, null, IsEnglish(lang)
                            ? "T1 5 Dazed → Random (Ram 10/11+1 Wk, Swipe, Stomp)"
                            : "T1 5晕眩 → 随机（撞击速度10/11+1弱、扫击、践踏）");
                    }
                    else
                    {
                        bundle.Props[propName] = (null, null, IsEnglish(lang)
                            ? "T1 3 Weak + 5 Dazed → Swipe / Stomp loop"
                            : "T1 3虚弱 + 5晕眩 → 严格交替扫击/践踏");
                    }
                    continue;
                }

                if (string.Equals(propName, "PunchConstructMoves", StringComparison.Ordinal))
                {
                    bool is103 = string.Equals(snapshot?.TargetVersion, "0.103.2", StringComparison.OrdinalIgnoreCase);
                    bundle.Props[propName] = is103
                        ? (null, null, IsEnglish(lang) ? "Ready → Strong → Fast (1 Weak)" : "准备 → 强力拳 → 快速拳（1 虚弱）")
                        : (null, null, IsEnglish(lang) ? "Ready → Fast (1 Frail) → Strong" : "准备 → 快速拳（1 脆弱）→ 强力拳");
                    continue;
                }

                if (string.Equals(propName, "FossilStalkerSuck", StringComparison.Ordinal))
                {
                    bool is103 = string.Equals(snapshot?.TargetVersion, "0.103.2", StringComparison.OrdinalIgnoreCase);
                    bundle.Props[propName] = is103
                        ? (null, null, IsEnglish(lang) ? "+3 Str per player hit" : "每命中 1 名玩家获得 +3 力量")
                        : (null, null, IsEnglish(lang) ? "Flat +3 Str per hit wave" : "每次攻击最多获得 +3 力量");
                    continue;
                }

                if (string.Equals(propName, "CrabRageStrength", StringComparison.Ordinal))
                {
                    bool is991 = string.Equals(snapshot?.TargetVersion, "0.99.1", StringComparison.OrdinalIgnoreCase);
                    bundle.Props[propName] = is991
                        ? (5, 5, IsEnglish(lang) ? "+5 Str + 99 Block" : "+5 力量 + 99 格挡")
                        : (6, 6, IsEnglish(lang) ? "+6 Str + 99 Block" : "+6 力量 + 99 格挡");
                    continue;
                }

                if (string.Equals(propName, "DecimillipedeSegmentHp", StringComparison.Ordinal))
                {
                    bool is991 = string.Equals(snapshot?.TargetVersion, "0.99.1", StringComparison.OrdinalIgnoreCase);
                    bundle.Props[propName] = is991
                        ? (48, 56, IsEnglish(lang) ? "Front/Mid/Back: 42-48 (A8: 48-56)" : "前/中/后三节同步：42-48 (A8: 48-56)")
                        : (46, 52, IsEnglish(lang) ? "Front/Mid/Back: 40-46 (A8: 46-52)" : "前/中/后三节同步：40-46 (A8: 46-52)");
                    continue;
                }

                if (string.Equals(propName, "LivingFogBloat", StringComparison.Ordinal))
                {
                    bool is991 = string.Equals(snapshot?.TargetVersion, "0.99.1", StringComparison.OrdinalIgnoreCase);
                    bundle.Props[propName] = is991
                        ? (5, 5, IsEnglish(lang) ? "Escalates 1 → 2 → 3 → 4 → 5 Gas Bombs" : "递增召唤 1 → 2 → 3 → 4 → 5 只瓦斯弹")
                        : (1, 1, IsEnglish(lang) ? "Always 1 Gas Bomb" : "固定召唤 1 只瓦斯弹");
                    continue;
                }

                if (string.Equals(propName, "TerrorEelVigor", StringComparison.Ordinal))
                {
                    bool is991 = string.Equals(snapshot?.TargetVersion, "0.99.1", StringComparison.OrdinalIgnoreCase);
                    bundle.Props[propName] = is991
                        ? (7, 7, IsEnglish(lang) ? "7 Vigor" : "7 层活力")
                        : (6, 6, IsEnglish(lang) ? "6 Vigor" : "6 层活力");
                    continue;
                }

                if (string.Equals(propName, "TestSubjectPhase2", StringComparison.Ordinal))
                {
                    bool is991 = string.Equals(snapshot?.TargetVersion, "0.99.1", StringComparison.OrdinalIgnoreCase);
                    bundle.Props[propName] = is991
                        ? (null, null, IsEnglish(lang) ? "Alternates Multi-Claw ↔ Pounce 30(A9:32)" : "多爪与猛扑 30(A9:32) 交替")
                        : (null, null, IsEnglish(lang) ? "Loops escalating Multi-Claw every turn" : "每回合连续释放递增多爪");
                    continue;
                }

                if (string.Equals(propName, "TheForgottenDread", StringComparison.Ordinal))
                {
                    bool is991 = string.Equals(snapshot?.TargetVersion, "0.99.1", StringComparison.OrdinalIgnoreCase);
                    bundle.Props[propName] = is991
                        ? (15, 17, IsEnglish(lang) ? "Flat 15 (A9: 17)" : "固定 15 (A9: 17)")
                        : (13, 15, IsEnglish(lang) ? "13 (A9: 15) + own Dexterity" : "13 (A9: 15) + 自身敏捷");
                    continue;
                }

                if (string.Equals(propName, "EbbDamage", StringComparison.Ordinal) && (isDoormaker1032 || isDoormaker991))
                {
                    bundle.Props[propName] = (null, null, IsEnglish(lang) ? "— (N/A)" : "—（不适用）");
                    continue;
                }

                if (string.Equals(propName, "AeonglassBossIdentity", StringComparison.Ordinal))
                {
                    if (isDoormaker991)
                    {
                        bundle.Props[propName] = (null, null, IsEnglish(lang)
                            ? "Door + Doormaker"
                            : "门扉 + 门扉缔造者");
                    }
                    else if (isDoormaker1032)
                    {
                        bundle.Props[propName] = (null, null, IsEnglish(lang)
                            ? "Doormaker (3-Phase)"
                            : "门扉缔造者（三阶段）");
                    }
                    else
                    {
                        bundle.Props[propName] = (null, null, IsEnglish(lang) ? "Aeonglass" : "永世沙漏");
                    }
                    continue;
                }

                if (string.Equals(propName, "AeonglassBossMechanics", StringComparison.Ordinal))
                {
                    if (isDoormaker991)
                    {
                        bundle.Props[propName] = (null, null, IsEnglish(lang)
                            ? "Break Door (155/165) → Boss emerges 3 turns → revives Door (+20/25 HP, +3/4 Str)"
                            : "门扉 155(A8:165) 破门后本体现身 3 回合；退回时复活门扉（每轮 +20/25 血、+3/4 力）");
                    }
                    else if (isDoormaker1032)
                    {
                        bundle.Props[propName] = (null, null, IsEnglish(lang)
                            ? "T1 Invincible Door → cycles Hunger (Exhaust), Scrutiny (No extra draw), Grasp (-1E)"
                            : "T1 闭门无敌，随后循环 饥饿(吞噬消耗) / 细看(禁额外抽) / 紧握(沉重-1能)");
                    }
                    else
                    {
                        bundle.Props[propName] = (null, null, IsEnglish(lang)
                            ? "3 Artifact · Withering Presence · escalating Wither"
                            : "3 层人工制品 · 凋萎光环 · 递增凋萎牌");
                    }
                    continue;
                }

                if (string.Equals(propName, "AeonglassBossMoves", StringComparison.Ordinal))
                {
                    if (isDoormaker991)
                    {
                        bundle.Props[propName] = (null, null, IsEnglish(lang)
                            ? "Door: 25(28) → 15×2 → 20+3(4) Str\nBoss: Shout → 31(34) → 40(45)+5 Str"
                            : "门扉：25(28) → 15×2 → 20+3(4)力\n本体：喊话 → 激光 31(34) → 回去 40(45)+5力");
                    }
                    else if (isDoormaker1032)
                    {
                        bundle.Props[propName] = (null, null, IsEnglish(lang)
                            ? "Open → Hunger 30(35) → Scrutiny 24(26) → Grasp 10(11)×2 + 3(4) Str"
                            : "开启 → 饥饿 30(35) → 细看 24(26) → 紧握 10(11)×2 + 3(4)力");
                    }
                    else
                    {
                        string ebbStr = string.Equals(snapshot?.TargetVersion, "0.107.1", StringComparison.OrdinalIgnoreCase) ? "26(32)" : "22(26)";
                        bundle.Props[propName] = (null, null, IsEnglish(lang)
                            ? $"Ebb {ebbStr}+33 Blk → Lasers 11(12)×2 → Wither + Str"
                            : $"消退 {ebbStr}+33挡 → 激光 11(12)×2 → 凋萎+加力");
                    }
                    continue;
                }

                if (string.Equals(propName, "AeonglassDreadNote", StringComparison.Ordinal))
                {
                    if (isDoormaker1032 || isDoormaker991)
                    {
                        bundle.Props[propName] = (null, null, IsEnglish(lang)
                            ? "Standard only (1/3 Act 3 pool); Dread keeps Aeonglass"
                            : "仅普通模式（1/3 概率）；恐惧模式保留永世沙漏");
                    }
                    else
                    {
                        bundle.Props[propName] = (null, null, IsEnglish(lang)
                            ? "Standard & Dread (with Aeonglass Dominion)"
                            : "普通模式 & 恐惧模式（附带永世沙漏支配）");
                    }
                    continue;
                }

                if (string.Equals(propName, "SeapunkEncounter", StringComparison.Ordinal))
                {
                    bool is991 = string.Equals(snapshot?.TargetVersion, "0.99.1", StringComparison.OrdinalIgnoreCase);
                    bundle.Props[propName] = is991
                        ? (null, null, IsEnglish(lang) ? "Calcified Cultist + Toadpole" : "钙化邪教徒 + 棘蝌蚪")
                        : (null, null, IsEnglish(lang) ? "Calcified Cultist + Seapunk" : "钙化邪教徒 + 海洋朋克");
                    continue;
                }

                if (string.Equals(propName, "TunnelerEncounter", StringComparison.Ordinal))
                {
                    bool is991 = string.Equals(snapshot?.TargetVersion, "0.99.1", StringComparison.OrdinalIgnoreCase);
                    bundle.Props[propName] = is991
                        ? (null, null, IsEnglish(lang) ? "Tunneler + Bowlbug (Egg / Silk)" : "钻地虫 + 碗虫（卵 / 丝）")
                        : (null, null, IsEnglish(lang) ? "Tunneler + Chomper (T1 Dazed)" : "钻地虫 + 咬虫（首回合晕眩）");
                    continue;
                }

                int? bVal = ReadInt(propName, hasAscension: false);
                int? aVal = ReadInt(propName, hasAscension: true);
                bundle.Props[propName] = (bVal, aVal, null);
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"[{ModEntry.ModId}] Failed evaluating monster stats for {className}: {ex.Message}");
        }

        return bundle;
    }

    /// <summary>
    /// Spawns the monster's native animated Bestiary visual (<see cref="NCreature"/>) inside a
    /// clipped, auto-scaled showcase banner above the monster stat dossiers so players can
    /// immediately recognize each enemy at a glance.
    /// </summary>
    private const string KaiserCrabSetupScenePath = "res://scenes/creature_visuals/kaiser_crab_boss_setup.tscn";

    private static readonly PropertyInfo? MonsterVisualsPathProp =
        typeof(MonsterModel).GetProperty("VisualsPath", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

    internal static bool IsKaiserCrabClawMonster(string? className) =>
        string.Equals(className, "Rocket", StringComparison.Ordinal) ||
        string.Equals(className, "Crusher", StringComparison.Ordinal);

    internal static string? ResolveMonsterShowcaseScenePath(MonsterModel canonical, string? className) =>
        IsKaiserCrabClawMonster(className)
            ? KaiserCrabSetupScenePath
            : MonsterVisualsPathProp?.GetValue(canonical) as string;

    private static bool RequiresSpine(string scenePath)
    {
        // Imported dependencies may contain a resource UID and a fallback path separated by "::".
        foreach (string dependency in ResourceLoader.GetDependencies(scenePath))
        foreach (string part in dependency.Split("::", StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.Equals("SpineSkeletonDataResource", StringComparison.OrdinalIgnoreCase) ||
                part.EndsWith("_skel_data.tres", StringComparison.OrdinalIgnoreCase) ||
                part.EndsWith("_skeleton_data.tres", StringComparison.OrdinalIgnoreCase) ||
                part.EndsWith("_skel.tres", StringComparison.OrdinalIgnoreCase) ||
                part.EndsWith("_spine_data.tres", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private void TryAddMonsterVisualShowcase(VBoxContainer parent, EntityTimeline timeline, VersionSnapshot? previewSnapshot, string lang)
    {
        if (string.IsNullOrWhiteSpace(timeline.ClassName))
        {
            return;
        }

        _cachedMonsterShowcaseEntityId = timeline.EntityId;
        _cachedMonsterShowcaseLanguage = lang;
        // Authentic multi-form official showcase when previewing historical Doormaker eras on MONSTER.AEONGLASS!
        if (string.Equals(timeline.ClassName, "Aeonglass", StringComparison.Ordinal) &&
            (string.Equals(previewSnapshot?.TargetVersion, "0.103.2", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(previewSnapshot?.TargetVersion, "0.99.1", StringComparison.OrdinalIgnoreCase)))
        {
            bool isV0991 = string.Equals(previewSnapshot?.TargetVersion, "0.99.1", StringComparison.OrdinalIgnoreCase);
            ref PanelContainer? cachedPanel = ref (isV0991 ? ref _cachedDoormaker0991Panel : ref _cachedDoormaker1032Panel);
            if (cachedPanel != null && GodotObject.IsInstanceValid(cachedPanel))
            {
                cachedPanel.GetParent()?.RemoveChild(cachedPanel);
                parent.AddChild(cachedPanel);
            }
            else
            {
                cachedPanel = BuildDoormakerLegacyShowcase(isV0991);
                parent.AddChild(cachedPanel);
            }
            return;
        }

        // Reuse the already-instantiated Spine showcase when toggling preview versions on the same monster!
        if (_cachedMonsterShowcasePanel != null && GodotObject.IsInstanceValid(_cachedMonsterShowcasePanel))
        {
            _cachedMonsterShowcasePanel.GetParent()?.RemoveChild(_cachedMonsterShowcasePanel);
            parent.AddChild(_cachedMonsterShowcasePanel);
            _resumeMonsterShowcaseLoad?.Invoke();
            return;
        }

        try
        {
            Type? monsterType = typeof(MonsterModel).Assembly.GetType($"MegaCrit.Sts2.Core.Models.Monsters.{timeline.ClassName}");
            if (monsterType == null)
            {
                return;
            }

            MonsterModel? canonical = ModelDb.GetByIdOrNull<MonsterModel>(ModelDb.GetId(monsterType));
            if (canonical == null)
            {
                return;
            }

            bool isKaiserCrab = IsKaiserCrabClawMonster(timeline.ClassName);
            bool isRocket = string.Equals(timeline.ClassName, "Rocket", StringComparison.Ordinal);
            string? visualsPath = ResolveMonsterShowcaseScenePath(canonical, timeline.ClassName);
            // The stock Mono editor can display dossiers and sprite scenes without the game's Spine extension.
            if (!ClassDB.ClassExists("SpineSkeletonDataResource") && !string.IsNullOrEmpty(visualsPath) &&
                (isKaiserCrab || RequiresSpine(visualsPath)))
            {
                return;
            }

            var showcasePanel = new PanelContainer
            {
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(0f, 210f),
                ClipContents = true
            };
            showcasePanel.AddThemeStyleboxOverride(
                "panel",
                CreateBoxStyle(new Color(0.06f, 0.08f, 0.13f, 0.84f), SubtleLine, 1, 10, 14, 10));
            parent.AddChild(showcasePanel);

            var center = new CenterContainer
            {
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                SizeFlagsVertical = Control.SizeFlags.ExpandFill,
                MouseFilter = Control.MouseFilterEnum.Ignore
            };
            showcasePanel.AddChild(center);

            _cachedMonsterShowcasePanel = showcasePanel;

            if (!string.IsNullOrWhiteSpace(visualsPath) && !PreloadManager.Cache.ContainsKey(visualsPath))
            {
                var loadingLbl = CreateLabel(IsEnglish(lang) ? "Loading visual..." : "加载模型中...", 13, MutedCream);
                center.AddChild(loadingLbl);

                void Complete(PackedScene? scene)
                {
                    if (GodotObject.IsInstanceValid(loadingLbl) && !loadingLbl.IsQueuedForDeletion()) loadingLbl.QueueFree();
                    // NCreature.SetupForBestiary and the crab's Spine tracks require _Ready to have run.
                    if (scene != null && !showcasePanel.IsInsideTree()) return;
                    _resumeMonsterShowcaseLoad = null;
                    if (scene == null) return;
                    if (isKaiserCrab) MountKaiserCrabIntoCenter(center, scene, isRocket, timeline.EntityId);
                    else MountMonsterCreatureIntoCenter(center, canonical, timeline.EntityId);
                }
                bool IsPending() => _resumeMonsterShowcaseLoad != null &&
                    _cachedMonsterShowcasePanel == showcasePanel && GodotObject.IsInstanceValid(center);
                void Request()
                {
                    if (PreloadManager.Cache.ContainsKey(visualsPath)) Complete(PreloadManager.Cache.GetScene(visualsPath));
                    else _assetLoader.RequestResource<PackedScene>(visualsPath, IsPending, Complete);
                }
                _resumeMonsterShowcaseLoad = Request;
                Request();
                return;
            }

            if (isKaiserCrab)
            {
                PackedScene? setupScene = !string.IsNullOrWhiteSpace(visualsPath) && PreloadManager.Cache.ContainsKey(visualsPath)
                    ? PreloadManager.Cache.GetScene(visualsPath)
                    : ResourceLoader.Load<PackedScene>(KaiserCrabSetupScenePath);
                if (setupScene != null)
                {
                    MountKaiserCrabIntoCenter(center, setupScene, isRocket, timeline.EntityId);
                }
                return;
            }

            MountMonsterCreatureIntoCenter(center, canonical, timeline.EntityId);
        }
        catch (Exception ex)
        {
            Log.Warn($"[{ModEntry.ModId}] Could not render monster visual for {timeline.EntityId}: {ex.Message}");
        }
    }

    private static void MountKaiserCrabIntoCenter(CenterContainer center, PackedScene setupScene, bool isRocket, string entityId)
    {
        try
        {
            // Rocket and Crusher have empty hidden NCreature scenes because both claws share
            // KaiserCrabBoss's Spine background scene (just like NBestiaryLayoutKaiserCrab).
            var bg = setupScene.Instantiate<NKaiserCrabBossBackground>(PackedScene.GenEditState.Disabled);
            if (bg == null)
            {
                return;
            }

            const float canvasW = 540f;
            const float canvasH = 190f;
            const float fitScale = 0.20f;
            var canvas = new Control
            {
                CustomMinimumSize = new Vector2(canvasW, canvasH),
                ClipContents = false,
                MouseFilter = Control.MouseFilterEnum.Ignore
            };
            center.AddChild(canvas);

            // Add into tree first so NKaiserCrabBossBackground._Ready() starts idle_loop tracks,
            // then unhide it (since _Ready() calls SetVisible(false) by default).
            canvas.AddChild(bg);
            bg.SetVisible(true);
            bg.Scale = Vector2.One * fitScale;

            // Frame the crab carapace together with the matching giant claw (Rocket = right arm, Crusher = left arm).
            Vector2 focusLocal = isRocket ? new Vector2(1550f, 300f) : new Vector2(360f, 300f);
            bg.Position = new Vector2(canvasW * 0.5f, canvasH * 0.5f) - focusLocal * fitScale;
        }
        catch (Exception ex)
        {
            Log.Warn($"[{ModEntry.ModId}] Could not mount Kaiser Crab visual for {entityId}: {ex.Message}");
        }
    }

    private static void MountMonsterCreatureIntoCenter(CenterContainer center, MonsterModel canonical, string entityId)
    {
        try
        {
            MonsterModel mutable = canonical.ToMutable();
            mutable.Rng = Rng.Chaotic;
            mutable.RunRng = new RunRngSet(Rng.Chaotic);
            mutable.SetUpForCombat();

            var entity = new Creature(mutable, CombatSide.Enemy, null)
            {
                CombatState = NullCombatState.Instance
            };

            NCreature? creature = NCreature.Create(entity);
            if (creature == null)
            {
                return;
            }

            const float canvasW = 360f;
            const float canvasH = 190f;
            var canvas = new Control
            {
                CustomMinimumSize = new Vector2(canvasW, canvasH),
                ClipContents = false,
                MouseFilter = Control.MouseFilterEnum.Ignore
            };
            center.AddChild(canvas);

            // Add into the active scene tree so NCreature._Ready() builds Visuals & Bounds cleanly.
            canvas.AddChild(creature);
            creature.SetupForBestiary();
            creature.MouseFilter = Control.MouseFilterEnum.Ignore;
            if (creature.Hitbox != null)
            {
                creature.Hitbox.MouseFilter = Control.MouseFilterEnum.Ignore;
                creature.Hitbox.FocusMode = Control.FocusModeEnum.None;
            }

            // Compute exact visual bounds and uniformly scale & dead-center the monster inside the showcase.
            Vector2 boundsPos = Vector2.Zero;
            Vector2 boundsSize = new Vector2(200f, 200f);
            if (creature.Visuals?.Bounds != null)
            {
                boundsPos = creature.Visuals.Bounds.Position * creature.Visuals.Scale;
                boundsSize = creature.Visuals.Bounds.Size * creature.Visuals.Scale;
            }
            else if (creature.Hitbox != null)
            {
                boundsPos = creature.Hitbox.Position;
                boundsSize = creature.Hitbox.Size;
            }

            float bw = MathF.Max(60f, MathF.Abs(boundsSize.X));
            float bh = MathF.Max(60f, MathF.Abs(boundsSize.Y));
            float fitScale = Mathf.Clamp(MathF.Min((canvasW - 36f) / bw, (canvasH - 20f) / bh), 0.28f, 1.15f);
            creature.Scale = Vector2.One * fitScale;

            Vector2 canvasCenter = new Vector2(canvasW * 0.5f, canvasH * 0.5f);
            Vector2 boundsCenterLocal = (boundsPos + boundsSize * 0.5f) * fitScale;
            creature.Position = canvasCenter - boundsCenterLocal;
        }
        catch (Exception ex)
        {
            Log.Warn($"[{ModEntry.ModId}] Could not mount monster visual for {entityId}: {ex.Message}");
        }
    }

    private static PanelContainer BuildDoormakerLegacyShowcase(bool isV0991)
    {
        var showcasePanel = new PanelContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0f, 210f),
            ClipContents = true
        };
        showcasePanel.AddThemeStyleboxOverride(
            "panel",
            CreateBoxStyle(new Color(0.06f, 0.08f, 0.13f, 0.88f), new Color(StsColors.gold.R, StsColors.gold.G, StsColors.gold.B, 0.36f), 1, 10, 12, 10));

        var row = new HBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = Vector2.Zero
        };
        row.AddThemeConstantOverride("separation", 10);
        showcasePanel.AddChild(row);

        string[] portraitPaths = isV0991
            ? new[]
            {
                LegacyDoormakerAssets.DoorClosedResPath,
                LegacyDoormakerAssets.DoormakerScrutinyResPath,
                LegacyDoormakerAssets.DoormakerHungerResPath,
                LegacyDoormakerAssets.DoormakerGraspResPath
            }
            : new[]
            {
                LegacyDoormakerAssets.DoorClosedResPath,
                LegacyDoormakerAssets.DoormakerHungerResPath,
                LegacyDoormakerAssets.DoormakerScrutinyResPath,
                LegacyDoormakerAssets.DoormakerGraspResPath
            };

        foreach (string path in portraitPaths)
        {
            var texRect = new TextureRect
            {
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                SizeFlagsVertical = Control.SizeFlags.ExpandFill,
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                CustomMinimumSize = new Vector2(0f, 180f),
                MouseFilter = Control.MouseFilterEnum.Ignore
            };
            CardPortraitOverlay.AssignTextureAsync(texRect, path);
            row.AddChild(texRect);
        }

        return showcasePanel;
    }


    private static string FormatHpRange(int? min, int? max)
    {
        if (min.HasValue && max.HasValue)
        {
            return min.Value == max.Value ? $"{min.Value}" : $"{min.Value} – {max.Value}";
        }
        if (min.HasValue) return $"{min.Value}";
        if (max.HasValue) return $"{max.Value}";
        return "—";
    }

    private static string FormatBaseAndAsc(int? baseVal, int? ascVal, EntityTimeline timeline, VersionSnapshot? snapshot, string property)
    {
        if (!baseVal.HasValue && !ascVal.HasValue) return "—";
        if (baseVal.HasValue && ascVal.HasValue && baseVal.Value != ascVal.Value)
        {
            string? Threshold(VersionSnapshot? row) => row?.Entry.RollbackTo.Monster?.IntProperties?.GetValueOrDefault(property)?.AscensionLevel;
            string? level = Threshold(snapshot) ?? timeline.Snapshots.Select(Threshold).FirstOrDefault(name => name != null);
            return Enum.TryParse(level, out AscensionLevel threshold)
                ? $"{baseVal.Value}  (A{(int)threshold}: {ascVal.Value})"
                : $"{baseVal.Value}  ({ascVal.Value})";
        }
        return $"{baseVal ?? ascVal}";
    }

    private static string TranslateMonsterProperty(string propName, string lang)
    {
        if (MonsterPropertyLabels.TryGetValue(propName, out (string Zhs, string Eng) pair))
        {
            return IsEnglish(lang) ? pair.Eng : pair.Zhs;
        }
        return propName;
    }
}
