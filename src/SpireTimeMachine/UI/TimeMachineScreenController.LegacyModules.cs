using System;
using System.Collections.Generic;
using Godot;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Localization;
using SpireTimeMachine.Core;
using SpireTimeMachine.Core.Models;
using SpireTimeMachine.Engine;
using SpireTimeMachine.Engine.Legacy;

namespace SpireTimeMachine.UI;

public sealed partial class TimeMachineScreenController
{
    private static readonly Color BadgeLegacyColor = new(0.76f, 0.60f, 0.98f);

    private void RefreshVersionNoticeBanner()
    {
        if (_versionNoticeBanner == null || !GodotObject.IsInstanceValid(_versionNoticeBanner))
        {
            return;
        }

        GameVersionReport ver = PatchOrchestrator.Instance.VersionReport;
        CompatibilityGuard guard = PatchOrchestrator.Instance.Guard;
        string lang = LocManager.Instance?.Language ?? "zhs";

        if (ver.IsAheadOfTestedBaseline)
        {
            _versionNoticeLabel.Text = lang == "eng"
                ? $"⚠ Game updated to v{ver.DisplayVersion} (mod tested through v{ver.TestedBaselineVersion}). CompatibilityGuard is active — {guard.IncompatibleCount} incompatible item(s) isolated."
                : $"⚠ 检测到游戏已更新至 v{ver.DisplayVersion}（当前 Mod 已验证至 v{ver.TestedBaselineVersion}）。已启用兼容保护，自动隔离 {guard.IncompatibleCount} 项不兼容条目。";
            _versionNoticeBanner.Visible = true;
            return;
        }

        if (guard.IncompatibleCount > 0)
        {
            _versionNoticeLabel.Text = lang == "eng"
                ? $"⚠ CompatibilityGuard isolated {guard.IncompatibleCount} incompatible hook(s) on v{ver.DisplayVersion}. Other rollbacks remain safe to use."
                : $"⚠ 兼容保护在 v{ver.DisplayVersion} 下隔离了 {guard.IncompatibleCount} 项异常条目，其余回调仍可安全使用。";
            _versionNoticeBanner.Visible = true;
            return;
        }

        _versionNoticeBanner.Visible = false;
    }

    private void OpenLegacyModulesDialog()
    {
        string lang = LocManager.Instance?.Language ?? "zhs";
        GameVersionReport ver = PatchOrchestrator.Instance.VersionReport;
        CompatibilityGuard guard = PatchOrchestrator.Instance.Guard;
        LegacyModuleHost host = PatchOrchestrator.Instance.LegacyModules;

        ShowOverlayModal(Loc("STM_SCREEN.MODAL_MODULES_TITLE", "M5 经典扩展包与版本状态"), 660f, body =>
        {
            // Section 1: Game version & CompatibilityGuard health
            var healthPanel = new PanelContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            Color healthBorder = ver.IsAheadOfTestedBaseline || guard.IncompatibleCount > 0 ? WarnGold : ActiveTeal;
            healthPanel.AddThemeStyleboxOverride(
                "panel",
                CreateBoxStyle(new Color(0.09f, 0.13f, 0.18f, 0.88f), new Color(healthBorder.R, healthBorder.G, healthBorder.B, 0.55f), 1, 8, 14, 10));

            var healthCol = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            healthCol.AddThemeConstantOverride("separation", 4);
            healthPanel.AddChild(healthCol);

            string statusSummary = ver.IsAheadOfTestedBaseline
                ? (lang == "eng" ? "Newer Game Version (Guard Active)" : "新版本兼容保护中")
                : (guard.IncompatibleCount > 0
                    ? (lang == "eng" ? $"{guard.IncompatibleCount} Isolated" : $"已隔离 {guard.IncompatibleCount} 项异常")
                    : (lang == "eng" ? "Fully Compatible" : "完全兼容"));

            healthCol.AddChild(CreateLabel(
                lang == "eng"
                    ? $"Game Version: v{ver.DisplayVersion}  ·  Tested Baseline: v{ver.TestedBaselineVersion}  ·  Status: {statusSummary}"
                    : $"当前游戏版本：v{ver.DisplayVersion}  ·  已验证基线：v{ver.TestedBaselineVersion}  ·  状态：{statusSummary}",
                14,
                healthBorder));

            healthCol.AddChild(CreateLabel(
                lang == "eng"
                    ? $"Tracked Entities: {PatchOrchestrator.Instance.Registry.TimelinesByEntity.Count}  ·  Active M5 Packs: {host.LoadedModuleCount} / {host.Records.Count}"
                    : $"已收录条目：{PatchOrchestrator.Instance.Registry.TimelinesByEntity.Count} 项  ·  已加载 M5 扩展包：{host.LoadedModuleCount} / {host.Records.Count}",
                13,
                MutedCream));

            body.AddChild(healthPanel);

            // Section 2: Loaded & discovered M5 ILegacyContentModule packs
            var scroll = new ScrollContainer
            {
                CustomMinimumSize = new Vector2(0f, 250f),
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
            };
            body.AddChild(scroll);

            var list = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            list.AddThemeConstantOverride("separation", 8);
            scroll.AddChild(list);

            if (host.Records.Count == 0)
            {
                list.AddChild(CreateLabel(
                    lang == "eng" ? "No M5 legacy content packs registered." : "暂未加载任何 M5 经典扩展包。",
                    14,
                    MutedCream));
            }
            else
            {
                foreach (LegacyModuleRecord rec in host.Records)
                {
                    var cardPanel = new PanelContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
                    Color stateColor = rec.State switch
                    {
                        LegacyModuleState.Loaded => ActiveTeal,
                        LegacyModuleState.VersionMismatch => WarnGold,
                        _ => BadgeNerfColor
                    };
                    cardPanel.AddThemeStyleboxOverride(
                        "panel",
                        CreateBoxStyle(new Color(0.11f, 0.14f, 0.20f, 0.86f), new Color(stateColor.R, stateColor.G, stateColor.B, 0.45f), 1, 8, 14, 10));

                    var cardCol = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
                    cardCol.AddThemeConstantOverride("separation", 4);
                    cardPanel.AddChild(cardCol);

                    var topRow = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
                    topRow.AddThemeConstantOverride("separation", 8);
                    cardCol.AddChild(topRow);

                    var nameLbl = CreateLabel($"{rec.GetDisplayName(lang)}  v{rec.Version}", 15, SoftCream);
                    nameLbl.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
                    topRow.AddChild(nameLbl);

                    string originText = rec.IsBuiltIn
                        ? Loc("STM_SCREEN.MODULE_BUILTIN", "内置")
                        : Loc("STM_SCREEN.MODULE_EXTERNAL", "外部扩展");
                    var originBadge = new PanelContainer();
                    originBadge.AddThemeStyleboxOverride("panel", CreateBoxStyle(PillBgNeutral, PillBorderNeutral, 1, 8, 8, 2));
                    originBadge.AddChild(CreateLabel(originText, 12, MutedCream));
                    topRow.AddChild(originBadge);

                    string stateText = rec.State switch
                    {
                        LegacyModuleState.Loaded => Loc("STM_SCREEN.MODULE_LOADED", "已加载"),
                        LegacyModuleState.VersionMismatch => Loc("STM_SCREEN.MODULE_VERSION_MISMATCH", "版本不匹配"),
                        _ => Loc("STM_SCREEN.MODULE_FAILED", "加载失败")
                    };
                    var stateBadge = new PanelContainer();
                    stateBadge.AddThemeStyleboxOverride("panel", CreateBoxStyle(new Color(stateColor.R, stateColor.G, stateColor.B, 0.18f), stateColor, 1, 8, 8, 2));
                    stateBadge.AddChild(CreateLabel(stateText, 12, stateColor));
                    topRow.AddChild(stateBadge);

                    string desc = rec.GetDescription(lang);
                    if (!string.IsNullOrWhiteSpace(desc))
                    {
                        var descLbl = CreateLabel(desc, 13, MutedCream);
                        descLbl.AutowrapMode = TextServer.AutowrapMode.WordSmart;
                        cardCol.AddChild(descLbl);
                    }

                    var metaLbl = CreateLabel(
                        lang == "eng"
                            ? $"ID: {rec.ModuleId}  ·  Requires: {rec.RequiredGameVersionRange}  ·  Entries: {rec.EntryCount}"
                            : $"标识：{rec.ModuleId}  ·  支持范围：{rec.RequiredGameVersionRange}  ·  条目数：{rec.EntryCount}",
                        12,
                        new Color(MutedCream.R, MutedCream.G, MutedCream.B, 0.72f));
                    cardCol.AddChild(metaLbl);

                    if (rec.State != LegacyModuleState.Loaded && !string.IsNullOrWhiteSpace(rec.StatusMessage))
                    {
                        var errLbl = CreateLabel(rec.StatusMessage, 12, stateColor);
                        errLbl.AutowrapMode = TextServer.AutowrapMode.WordSmart;
                        cardCol.AddChild(errLbl);
                    }

                    list.AddChild(cardPanel);
                }
            }

            var hintLbl = CreateLabel(
                lang == "eng"
                    ? "Tip: External addon mods implementing ILegacyContentModule in mods/ are discovered automatically at startup."
                    : "提示：放入 mods/ 目录且实现 ILegacyContentModule 接口的第三方经典内容扩展包将在启动时自动识别挂载。",
                12,
                new Color(MutedCream.R, MutedCream.G, MutedCream.B, 0.75f));
            hintLbl.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            body.AddChild(hintLbl);

            var btnRow = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End };
            btnRow.AddThemeConstantOverride("separation", 10);
            body.AddChild(btnRow);

            var closeBtn = CreateActionButton(Loc("STM_SCREEN.BTN_CLOSE", "关闭"), PillBgNeutral);
            closeBtn.Pressed += CloseOverlayModal;
            btnRow.AddChild(closeBtn);
        });
    }

    /// <summary>
    /// Checks whether any snapshot on <paramref name="timeline"/> defines a historical renamed title
    /// (e.g. <c>cards/SIDESTEP.title = "恫吓"</c> or <c>cards/TWIN_SHOT.title = "迅捷射击"</c>)
    /// distinct from <paramref name="vanillaName"/>, so the catalog list displays <c>侧步 / 恫吓</c>
    /// without jumping sort order when toggling versions.
    /// </summary>
    private static string? ResolveHistoricalAliasTitle(EntityTimeline timeline, string vanillaName, string lang)
    {
        int dot = timeline.EntityId.IndexOf('.');
        if (dot <= 0 || dot >= timeline.EntityId.Length - 1)
        {
            return null;
        }

        string category = timeline.EntityId[..dot];
        string entry = timeline.EntityId[(dot + 1)..];
        (string table, string key) = category switch
        {
            "CARD" => ("cards", entry + ".title"),
            "RELIC" => ("relics", entry + ".title"),
            "MONSTER" => ("monsters", entry + ".name"),
            "EVENT" => (timeline.EntityKind == EntityKind.Ancient ? "ancients" : "events", entry + ".title"),
            _ => (string.Empty, string.Empty)
        };

        if (string.IsNullOrEmpty(table))
        {
            return null;
        }

        foreach (VersionSnapshot snap in timeline.Snapshots)
        {
            string? hist = LocOverlayPatcher.ResolveSnapshotOverride(snap, table, key, lang);
            if (!string.IsNullOrWhiteSpace(hist) &&
                !string.Equals(hist.Trim(), vanillaName.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return hist.Trim();
            }
        }

        return null;
    }
}
