using System;
using Godot;
using MegaCrit.Sts2.Core.Localization;
using SpireTimeMachine.Core;
using SpireTimeMachine.Core.Models;
using SpireTimeMachine.Engine;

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

        var aliases = new System.Collections.Generic.List<string>();
        foreach (VersionSnapshot snap in timeline.Snapshots)
        {
            string? hist = LocOverlayPatcher.ResolveSnapshotOverride(snap, table, key, lang);
            if (string.IsNullOrWhiteSpace(hist))
            {
                continue;
            }

            string trimmed = hist.Trim();
            if (!string.Equals(trimmed, vanillaName.Trim(), StringComparison.OrdinalIgnoreCase) &&
                !aliases.Exists(existing => string.Equals(existing, trimmed, StringComparison.OrdinalIgnoreCase)))
            {
                aliases.Add(trimmed);
            }
        }

        return aliases.Count > 0 ? string.Join(" / ", aliases) : null;
    }
}
