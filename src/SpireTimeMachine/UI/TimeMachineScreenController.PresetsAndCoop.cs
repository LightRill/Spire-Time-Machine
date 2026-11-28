using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.ControllerInput;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Localization.Fonts;
using SpireTimeMachine.Core;
using SpireTimeMachine.Core.Models;
using SpireTimeMachine.Engine;

namespace SpireTimeMachine.UI;

public sealed partial class TimeMachineScreenController
{
    private const int PresetIdSaveCurrent = 100;
    private const int PresetIdManageCustom = 101;
    private const int PresetIdCustomBase = 1000;

    private readonly List<string> _menuCustomPresetNames = new();
    private Control? _modalOverlay;
    private Control? _focusBeforeModal;

    private void ConfigurePresetMenu(MenuButton menuButton)
    {
        PopupMenu popup = menuButton.GetPopup();
        popup.AddThemeFontSizeOverride("font_size", 15);
        Font? localeFont = menuButton.GetThemeFont("font");
        if (localeFont != null) popup.AddThemeFontOverride("font", localeFont);

        popup.IdPressed += OnPresetMenuIdPressed;
        RebuildPresetMenu();
    }

    private void RebuildPresetMenu()
    {
        if (_presetMenuButton == null || !GodotObject.IsInstanceValid(_presetMenuButton))
        {
            return;
        }

        PopupMenu popup = _presetMenuButton.GetPopup();
        popup.Clear();
        _menuCustomPresetNames.Clear();

        string lang = LocManager.Instance?.Language ?? "zhs";

        string defaultLabel = VersionComparer.Instance.Compare(LatestGameVersion, VersionRangeMatcher.TestedBaselineGameVersion) == 0
            ? Loc("STM_SCREEN.PRESET_DEFAULT", "恢复默认 (v0.114.0)")
            : (lang == "eng" ? $"Reset Default (v{LatestGameVersion})" : $"恢复默认 (v{LatestGameVersion})");
        popup.AddItem(defaultLabel, 0);
        popup.AddSeparator();
        popup.AddItem(Loc("STM_SCREEN.PRESET_ALL_NERFS", "撤回全部「不利」"), 1);
        popup.AddItem(Loc("STM_SCREEN.PRESET_ALL_NERFS_PLUS", "撤回全部「不利 + 较不利」"), 2);
        popup.AddSeparator();
        popup.AddItem(Loc("STM_SCREEN.PRESET_CARD_NERFS", "撤回卡牌「不利」"), 10);
        popup.AddItem(Loc("STM_SCREEN.PRESET_CARD_NERFS_PLUS", "撤回卡牌「不利 + 较不利」"), 11);
        popup.AddItem(Loc("STM_SCREEN.PRESET_MONSTER_NERFS", "撤回怪物「不利」"), 20);
        popup.AddItem(Loc("STM_SCREEN.PRESET_MONSTER_NERFS_PLUS", "撤回怪物「不利 + 较不利」"), 21);
        popup.AddItem(Loc("STM_SCREEN.PRESET_RELIC_NERFS", "撤回遗物/先古「不利」"), 30);
        popup.AddItem(Loc("STM_SCREEN.PRESET_RELIC_NERFS_PLUS", "撤回遗物/先古「不利 + 较不利」"), 31);
        popup.AddItem(Loc("STM_SCREEN.PRESET_EVENT_NERFS", "撤回事件「不利」"), 40);
        popup.AddItem(Loc("STM_SCREEN.PRESET_EVENT_NERFS_PLUS", "撤回事件「不利 + 较不利」"), 41);

        popup.AddSeparator();
        popup.AddItem(Loc("STM_SCREEN.PRESET_SAVE_CURRENT", "保存当前配置为预设…"), PresetIdSaveCurrent);

        IReadOnlyDictionary<string, Dictionary<string, string>> saved = PatchOrchestrator.Instance.Profiles.SavedPresets;
        if (saved.Count > 0)
        {
            popup.AddItem(Loc("STM_SCREEN.PRESET_MANAGE_CUSTOM", "管理自定义预设…"), PresetIdManageCustom);
            popup.AddSeparator();

            int idx = 0;
            foreach (KeyValuePair<string, Dictionary<string, string>> kvp in saved.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
            {
                _menuCustomPresetNames.Add(kvp.Key);
                string countText = lang == "eng" ? $"{kvp.Value.Count} item(s)" : $"{kvp.Value.Count} 项";
                popup.AddItem($"★ {kvp.Key} ({countText})", PresetIdCustomBase + idx);
                idx++;
            }
        }
    }

    private void OnPresetMenuIdPressed(long rawId)
    {
        const ChangeDirection nerfOnly = ChangeDirection.PlayerNerf;
        const ChangeDirection nerfPlusMixed = ChangeDirection.PlayerNerf | ChangeDirection.MixedLeansNerf;

        int id = (int)rawId;
        switch (id)
        {
            case 0:
                ApplyPreset(() => PatchOrchestrator.Instance.Profiles.ResetAllToLatest());
                return;
            case 1:
                ApplyPreset(() => PatchOrchestrator.Instance.Profiles.ApplySelection(
                    PatchOrchestrator.Instance.Registry.BuildPresetByDirections(nerfOnly)));
                return;
            case 2:
                ApplyPreset(() => PatchOrchestrator.Instance.Profiles.ApplySelection(
                    PatchOrchestrator.Instance.Registry.BuildPresetByDirections(nerfPlusMixed)));
                return;
            case 10:
                ApplyPreset(() => PatchOrchestrator.Instance.Profiles.ApplySelection(
                    PatchOrchestrator.Instance.Registry.BuildPresetByDirections(nerfOnly, entityFilter: t => MatchesCategory(t, CategoryFilter.Card))));
                return;
            case 11:
                ApplyPreset(() => PatchOrchestrator.Instance.Profiles.ApplySelection(
                    PatchOrchestrator.Instance.Registry.BuildPresetByDirections(nerfPlusMixed, entityFilter: t => MatchesCategory(t, CategoryFilter.Card))));
                return;
            case 20:
                ApplyPreset(() => PatchOrchestrator.Instance.Profiles.ApplySelection(
                    PatchOrchestrator.Instance.Registry.BuildPresetByDirections(nerfOnly, entityFilter: t => t.EntityKind == EntityKind.Monster)));
                return;
            case 21:
                ApplyPreset(() => PatchOrchestrator.Instance.Profiles.ApplySelection(
                    PatchOrchestrator.Instance.Registry.BuildPresetByDirections(nerfPlusMixed, entityFilter: t => t.EntityKind == EntityKind.Monster)));
                return;
            case 30:
                ApplyPreset(() => PatchOrchestrator.Instance.Profiles.ApplySelection(
                    PatchOrchestrator.Instance.Registry.BuildPresetByDirections(nerfOnly, entityFilter: t => t.EntityKind == EntityKind.Relic || t.EntityKind == EntityKind.Ancient)));
                return;
            case 31:
                ApplyPreset(() => PatchOrchestrator.Instance.Profiles.ApplySelection(
                    PatchOrchestrator.Instance.Registry.BuildPresetByDirections(nerfPlusMixed, entityFilter: t => t.EntityKind == EntityKind.Relic || t.EntityKind == EntityKind.Ancient)));
                return;
            case 40:
                ApplyPreset(() => PatchOrchestrator.Instance.Profiles.ApplySelection(
                    PatchOrchestrator.Instance.Registry.BuildPresetByDirections(nerfOnly, entityFilter: t => t.EntityKind == EntityKind.Event)));
                return;
            case 41:
                ApplyPreset(() => PatchOrchestrator.Instance.Profiles.ApplySelection(
                    PatchOrchestrator.Instance.Registry.BuildPresetByDirections(nerfPlusMixed, entityFilter: t => t.EntityKind == EntityKind.Event)));
                return;
            case PresetIdSaveCurrent:
                OpenSavePresetDialog();
                return;
            case PresetIdManageCustom:
                OpenManagePresetsDialog();
                return;
        }

        int customIdx = id - PresetIdCustomBase;
        if (customIdx >= 0 && customIdx < _menuCustomPresetNames.Count)
        {
            string presetName = _menuCustomPresetNames[customIdx];
            ApplyPreset(() => PatchOrchestrator.Instance.Profiles.LoadSavedPreset(presetName, out _), presetName);
        }
    }

    private void ConfigureShareMenu(MenuButton menuButton)
    {
        PopupMenu popup = menuButton.GetPopup();
        popup.Clear();
        popup.AddThemeFontSizeOverride("font_size", 15);
        Font? localeFont = menuButton.GetThemeFont("font");
        if (localeFont != null) popup.AddThemeFontOverride("font", localeFont);
        popup.AddItem(Loc("STM_SCREEN.COPY_CODE", "复制联机配置码"), 0);
        popup.AddItem(Loc("STM_SCREEN.COPY_LEGACY_CODE", "复制旧版兼容码 (STM1)"), 3);
        popup.AddItem(Loc("STM_SCREEN.IMPORT_CODE", "从剪贴板导入联机码"), 1);
        popup.AddItem(Loc("STM_SCREEN.COMPARE_CODE", "比对剪贴板联机码差异"), 2);
        popup.IdPressed += id =>
        {
            if (id == 0) OnCopyShareCode();
            else if (id == 3) OnCopyShareCode(legacy: true);
            else if (id == 1) OnImportShareCodeFromClipboard();
            else if (id == 2) OnCompareShareCodeFromClipboard();
        };
    }

    private void ApplyPreset(Func<ProfileMutationStatus> action, string? customPresetName = null)
    {
        ProfileMutationStatus status = action();
        string lang = LocManager.Instance?.Language ?? "zhs";

        if (status == ProfileMutationStatus.BlockedByActiveRun)
        {
            ShowToast(lang == "eng" ? "Locked during an active run." : "对局进行中已锁定配置修改。");
            return;
        }

        if (status != ProfileMutationStatus.Applied)
        {
            ShowToast(lang == "eng" ? "Failed to apply preset." : "应用预设失败。");
            return;
        }

        if (!string.IsNullOrEmpty(_selectedEntityId))
        {
            EntityTimeline? tl = PatchOrchestrator.Instance.Registry.GetTimeline(_selectedEntityId);
            if (tl != null)
            {
                _previewVersionToken = PickDefaultPreviewToken(tl, PatchOrchestrator.Instance.Profiles.GetActiveSnapshot(tl.EntityId));
            }
        }

        if (_directionFilter == DirectionFilter.ActiveOnly)
        {
            RebuildEntryList(preserveScroll: true);
        }
        else
        {
            RefreshRowActiveStatesInPlace();
            RebuildPreviewStage();
        }
        RefreshHeaderSummary();
        int active = PatchOrchestrator.Instance.Profiles.ActiveRollbackCount;
        if (!string.IsNullOrEmpty(customPresetName))
        {
            ShowToast(lang == "eng"
                ? $"Loaded preset '{customPresetName}': {active} rollback(s) active."
                : $"已加载自定义预设「{customPresetName}」：当前共启用 {active} 项回调");
        }
        else
        {
            ShowToast(lang == "eng"
                ? $"Preset applied: {active} rollback(s) active."
                : $"已应用预设：当前共启用 {active} 项回调（进入图鉴或开新局即刻生效）");
        }
    }

    private void OnCopyShareCode(bool legacy = false)
    {
        var profiles = PatchOrchestrator.Instance.Profiles;
        string code = legacy ? profiles.ExportLegacyShareCode() : profiles.ExportShareCode();
        DisplayServer.ClipboardSet(code);
        string lang = LocManager.Instance?.Language ?? "zhs";
        ShowToast(lang == "eng"
            ? $"Copied configuration. Local handshake #{PatchOrchestrator.Instance.Profiles.EffectiveFingerprint}."
            : $"已复制配置码。本地握手指纹 #{PatchOrchestrator.Instance.Profiles.EffectiveFingerprint}。");
    }

    private void OnImportShareCodeFromClipboard()
    {
        string clip = DisplayServer.ClipboardGet() ?? string.Empty;
        ApplyShareCode(clip);
    }

    private bool ApplyShareCode(string shareCode)
    {
        string lang = LocManager.Instance?.Language ?? "zhs";
        ProfileManager profiles = PatchOrchestrator.Instance.Profiles;
        ProfileMutationStatus status = profiles.ImportShareCode(shareCode, out ProfileImportResult result, out _, out var errorKind);
        if (status == ProfileMutationStatus.Applied)
        {
            if (!string.IsNullOrEmpty(_selectedEntityId))
            {
                EntityTimeline? tl = PatchOrchestrator.Instance.Registry.GetTimeline(_selectedEntityId);
                if (tl != null)
                {
                    _previewVersionToken = PickDefaultPreviewToken(tl, PatchOrchestrator.Instance.Profiles.GetActiveSnapshot(tl.EntityId));
                }
            }
            if (_directionFilter == DirectionFilter.ActiveOnly)
            {
                RebuildEntryList(preserveScroll: false);
            }
            else
            {
                RefreshRowActiveStatesInPlace();
                RebuildPreviewStage();
            }
            RefreshHeaderSummary();
            string summary = lang == "eng"
                ? $"Applied {result.AppliedCount}. Handshake #{profiles.EffectiveFingerprint}."
                : $"已应用 {result.AppliedCount} 项。握手指纹 #{profiles.EffectiveFingerprint}。";
            if (result.SkippedUnknown.Count > 0 || result.Isolated.Count > 0)
            {
                string sample = string.Join(", ", result.SkippedUnknown.Concat(result.Isolated).Take(2));
                summary += lang == "eng"
                    ? $" Unknown entries skipped: {result.SkippedUnknown.Count}. Incompatible: {result.Isolated.Count}. {sample}"
                    : $" 跳过未知项 {result.SkippedUnknown.Count} 项，隔离不兼容项 {result.Isolated.Count} 项。{sample}";
            }
            ShowToast(summary);
            return true;
        }

        ShowToast(ShareCodeErrorText(errorKind));
        return false;
    }

    private static string ShareCodeErrorText(ShareCodeErrorKind kind) => kind switch
    {
        ShareCodeErrorKind.Empty => Loc("STM_SCREEN.SHARE_ERROR_EMPTY", "The clipboard is empty. Copy a co-op code first."),
        ShareCodeErrorKind.TooLong => Loc("STM_SCREEN.SHARE_ERROR_TOO_LONG", "The clipboard text is too long. Copy just the co-op code."),
        ShareCodeErrorKind.InvalidFormat => Loc("STM_SCREEN.SHARE_ERROR_FORMAT", "Copy the full co-op code, including its STM2: or STM1: prefix."),
        ShareCodeErrorKind.ManifestMismatch => Loc("STM_SCREEN.SHARE_ERROR_MANIFEST", "This code uses a different patch manifest. Both players need to install the same Spire Time Machine package."),
        ShareCodeErrorKind.ChecksumMismatch => Loc("STM_SCREEN.SHARE_ERROR_CHECKSUM", "The code failed its checksum. Copy the full code again."),
        ShareCodeErrorKind.BudgetExceeded => Loc("STM_SCREEN.SHARE_ERROR_BUDGET", "This co-op configuration exceeds the supported data limits."),
        ShareCodeErrorKind.LockedInRun => Loc("STM_SCREEN.SHARE_ERROR_LOCKED", "Configuration is locked during a run. Return to the main menu to import a code."),
        _ => Loc("STM_SCREEN.SHARE_ERROR_PAYLOAD", "The code contains incomplete or invalid data. Ask the sender to copy it again.")
    };

    private void OnCompareShareCodeFromClipboard() => CompareShareCode(DisplayServer.ClipboardGet() ?? string.Empty);

    private void CompareShareCode(string clip)
    {
        string lang = LocManager.Instance?.Language ?? "zhs";
        ProfileManager profiles = PatchOrchestrator.Instance.Profiles;

        if (!profiles.CompareWithShareCode(clip, out string remoteFp, out List<ProfileDiffEntry> diffs, out _, out var errorKind))
        {
            ShowToast(ShareCodeErrorText(errorKind));
            return;
        }

        if (diffs.Count == 0)
        {
            ShowToast(lang == "eng"
                ? $"Share code selections match. Local handshake #{profiles.EffectiveFingerprint}."
                : $"分享码中的配置项相同。本地握手指纹 #{profiles.EffectiveFingerprint}。");
            return;
        }

        string title = Loc("STM_SCREEN.MODAL_COMPARE_TITLE", "联机配置差异对比");
        ShowOverlayModal(title, 620f, body =>
        {
            body.AddChild(CreateLabel(
                lang == "eng"
                    ? $"Local handshake #{profiles.EffectiveFingerprint} · Peer code checksum #{remoteFp} · {diffs.Count} difference(s)"
                    : $"本地握手指纹 #{profiles.EffectiveFingerprint} · 对端配置码校验值 #{remoteFp} · 共 {diffs.Count} 项差异",
                14,
                MutedCream));

            var scroll = new ScrollContainer
            {
                CustomMinimumSize = new Vector2(0f, MathF.Min(340f, MathF.Max(140f, diffs.Count * 42f + 12f))),
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
            };
            body.AddChild(scroll);

            var list = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            list.AddThemeConstantOverride("separation", 6);
            scroll.AddChild(list);

            RollbackRegistry registry = PatchOrchestrator.Instance.Registry;
            foreach (ProfileDiffEntry diff in diffs)
            {
                EntityTimeline? tl = registry.GetTimeline(diff.EntityId);
                string name = tl != null ? ResolveLocalizedEntityName(tl) : diff.EntityId;
                if (diff.IsUnknownLocally) name += lang == "eng" ? " (unknown locally)" : "（本地未知条目或版本）";
                else if (diff.IsIncompatibleLocally) name += lang == "eng" ? " (incompatible locally)" : "（本地不兼容）";
                string localVer = diff.LocalVersion == RollbackRegistry.LatestVersionToken ? $"v{LatestGameVersion}" : $"v{diff.LocalVersion}";
                string remoteVer = diff.RemoteVersion == RollbackRegistry.LatestVersionToken ? $"v{LatestGameVersion}" : $"v{diff.RemoteVersion}";

                var rowPanel = new PanelContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
                rowPanel.AddThemeStyleboxOverride("panel", CreateBoxStyle(new Color(0.10f, 0.14f, 0.20f, 0.85f), SubtleLine, 1, 6, 12, 7));

                var row = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
                row.AddThemeConstantOverride("separation", 10);
                rowPanel.AddChild(row);

                var nameLbl = CreateLabel(name, 14, SoftCream);
                nameLbl.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
                row.AddChild(nameLbl);

                string localPrefix = lang == "eng" ? "You: " : "你: ";
                string remotePrefix = lang == "eng" ? "Peer: " : "对方: ";
                row.AddChild(CreateLabel(localPrefix + localVer, 13, ActiveTeal));
                row.AddChild(CreateLabel("➔", 13, MutedCream));
                row.AddChild(CreateLabel(remotePrefix + remoteVer, 13, WarnGold));

                list.AddChild(rowPanel);
            }

            var btnRow = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End };
            btnRow.AddThemeConstantOverride("separation", 10);
            body.AddChild(btnRow);

            var syncBtn = CreateActionButton(Loc("STM_SCREEN.BTN_SYNC_TO_PEER", "一键同步为对方配置"), ApplyBtnBg);
            syncBtn.Disabled = profiles.IsLockedByActiveRun;
            if (!syncBtn.Disabled)
            {
                syncBtn.AddThemeColorOverride("font_color", Colors.White);
                StyleButton(syncBtn, ApplyBtnBg, ActiveTeal);
            }
            syncBtn.Pressed += () =>
            {
                if (ApplyShareCode(clip))
                {
                    CloseOverlayModal();
                }
            };
            btnRow.AddChild(syncBtn);

            var closeBtn = CreateActionButton(Loc("STM_SCREEN.BTN_CLOSE", "关闭"), PillBgNeutral);
            closeBtn.Pressed += CloseOverlayModal;
            btnRow.AddChild(closeBtn);
        });
    }

    private void OpenSavePresetDialog()
    {
        string lang = LocManager.Instance?.Language ?? "zhs";
        ProfileManager profiles = PatchOrchestrator.Instance.Profiles;

        ShowOverlayModal(Loc("STM_SCREEN.MODAL_SAVE_PRESET_TITLE", "保存当前配置为预设"), 480f, body =>
        {
            body.AddChild(CreateLabel(
                lang == "eng"
                    ? $"Current config: {profiles.ActiveRollbackCount} rollback(s) · Handshake #{profiles.EffectiveFingerprint}"
                    : $"当前配置：共启用 {profiles.ActiveRollbackCount} 项回调 · 握手指纹 #{profiles.EffectiveFingerprint}",
                14,
                MutedCream));

            var nameEdit = new LineEdit
            {
                PlaceholderText = Loc("STM_SCREEN.PRESET_NAME_PLACEHOLDER", "输入预设名称（如：开荒自用 / 联机怀旧）"),
                MaxLength = 40,
                ClearButtonEnabled = true,
                CustomMinimumSize = new Vector2(0f, 38f),
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
            };
            nameEdit.AddThemeFontSizeOverride("font_size", 15);
            nameEdit.ApplyLocaleFontSubstitution(FontType.Regular, ThemeConstants.Label.Font);
            nameEdit.AddThemeStyleboxOverride("normal", CreateBoxStyle(new Color(0.08f, 0.11f, 0.16f, 0.90f), PillBorderNeutral, 1, 6, 12, 6));
            nameEdit.AddThemeStyleboxOverride("focus", CreateBoxStyle(new Color(0.11f, 0.15f, 0.22f, 0.96f), StsColors.gold, 1, 6, 12, 6));
            body.AddChild(nameEdit);

            var hintLbl = CreateLabel(string.Empty, 13, WarnGold);
            body.AddChild(hintLbl);

            void TrySave()
            {
                string rawName = nameEdit.Text?.Trim() ?? string.Empty;
                ProfileMutationStatus status = profiles.SaveCurrentAsPreset(rawName, out string? err);
                if (status == ProfileMutationStatus.Applied)
                {
                    RebuildPresetMenu();
                    CloseOverlayModal();
                    ShowToast(lang == "eng"
                        ? $"Added custom preset '{rawName}'."
                        : $"已添加自定义预设「{rawName}」。");
                }
                else
                {
                    hintLbl.Text = lang == "eng" ? (err ?? "Invalid name.") : "请输入有效的预设名称（1–40 字）。";
                }
            }

            nameEdit.TextSubmitted += _ => TrySave();

            var btnRow = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End };
            btnRow.AddThemeConstantOverride("separation", 10);
            body.AddChild(btnRow);

            var cancelBtn = CreateActionButton(Loc("STM_SCREEN.BTN_CANCEL", "取消"), PillBgNeutral);
            cancelBtn.Pressed += CloseOverlayModal;
            btnRow.AddChild(cancelBtn);

            var saveBtn = CreateActionButton(Loc("STM_SCREEN.BTN_SAVE", "保存预设"), ApplyBtnBg);
            saveBtn.AddThemeColorOverride("font_color", Colors.White);
            StyleButton(saveBtn, ApplyBtnBg, ActiveTeal);
            saveBtn.Pressed += TrySave;
            btnRow.AddChild(saveBtn);


        });
    }

    private void OpenManagePresetsDialog()
    {
        string lang = LocManager.Instance?.Language ?? "zhs";
        ProfileManager profiles = PatchOrchestrator.Instance.Profiles;

        ShowOverlayModal(Loc("STM_SCREEN.MODAL_MANAGE_PRESETS_TITLE", "管理自定义预设"), 540f, body =>
        {
            List<KeyValuePair<string, Dictionary<string, string>>> items = profiles.SavedPresets
                .OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (items.Count == 0)
            {
                body.AddChild(CreateLabel(
                    lang == "eng" ? "No custom presets saved yet." : "尚未保存任何自定义预设。",
                    14,
                    MutedCream));
            }
            else
            {
                var scroll = new ScrollContainer
                {
                    CustomMinimumSize = new Vector2(0f, MathF.Min(320f, MathF.Max(120f, items.Count * 50f + 10f))),
                    SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                    HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
                };
                body.AddChild(scroll);

                var list = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
                list.AddThemeConstantOverride("separation", 8);
                scroll.AddChild(list);

                foreach (KeyValuePair<string, Dictionary<string, string>> kvp in items)
                {
                    string presetName = kvp.Key;
                    int count = kvp.Value.Count;

                    var rowPanel = new PanelContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
                    rowPanel.AddThemeStyleboxOverride("panel", CreateBoxStyle(new Color(0.10f, 0.14f, 0.20f, 0.85f), SubtleLine, 1, 8, 12, 8));

                    var row = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
                    row.AddThemeConstantOverride("separation", 10);
                    rowPanel.AddChild(row);

                    var infoCol = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
                    infoCol.AddThemeConstantOverride("separation", 2);
                    infoCol.AddChild(CreateLabel($"★ {presetName}", 15, StsColors.gold));
                    infoCol.AddChild(CreateLabel(
                        lang == "eng" ? $"{count} active rollback(s)" : $"包含 {count} 项回调",
                        12,
                        MutedCream));
                    row.AddChild(infoCol);

                    var loadBtn = CreateActionButton(Loc("STM_SCREEN.BTN_LOAD", "应用"), ApplyBtnBg);
                    loadBtn.Disabled = profiles.IsLockedByActiveRun;
                    if (!loadBtn.Disabled)
                    {
                        loadBtn.AddThemeColorOverride("font_color", Colors.White);
                        StyleButton(loadBtn, ApplyBtnBg, ActiveTeal);
                    }
                    loadBtn.Pressed += () =>
                    {
                        ApplyPreset(() => profiles.LoadSavedPreset(presetName, out _), presetName);
                        CloseOverlayModal();
                    };
                    row.AddChild(loadBtn);

                    var delBtn = CreateActionButton(Loc("STM_SCREEN.BTN_DELETE", "删除"), new Color(0.42f, 0.16f, 0.16f, 0.90f));
                    StyleButton(delBtn, new Color(0.42f, 0.16f, 0.16f, 0.90f), new Color(BadgeNerfColor.R, BadgeNerfColor.G, BadgeNerfColor.B, 0.65f));
                    delBtn.Pressed += () =>
                    {
                        profiles.DeleteSavedPreset(presetName);
                        RebuildPresetMenu();
                        ShowToast(lang == "eng" ? $"Deleted preset '{presetName}'." : $"已删除自定义预设「{presetName}」");
                        OpenManagePresetsDialog();
                    };
                    row.AddChild(delBtn);

                    list.AddChild(rowPanel);
                }
            }

            var btnRow = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End };
            btnRow.AddThemeConstantOverride("separation", 10);
            body.AddChild(btnRow);

            var closeBtn = CreateActionButton(Loc("STM_SCREEN.BTN_CLOSE", "关闭"), PillBgNeutral);
            closeBtn.Pressed += CloseOverlayModal;
            btnRow.AddChild(closeBtn);
        });
    }

    private void ShowOverlayModal(string title, float width, Action<VBoxContainer> buildBody)
    {
        CloseOverlayModal();

        var overlay = new Control
        {
            Name = "TimeMachineModalOverlay",
            MouseFilter = Control.MouseFilterEnum.Stop
        };
        overlay.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        overlay.SetOffsetsPreset(Control.LayoutPreset.FullRect);
        var viewport = _root.GetViewport();
        _focusBeforeModal = viewport.GuiGetFocusOwner();
        _root.AddChild(overlay);
        _modalOverlay = overlay;
        var previousFocusBehavior = _mainLayout.FocusBehaviorRecursive;
        _mainLayout.FocusBehaviorRecursive = Control.FocusBehaviorRecursiveEnum.Disabled;
        var previousBackFocus = _backButton?.FocusBehaviorRecursive;
        if (_backButton != null) _backButton.FocusBehaviorRecursive = Control.FocusBehaviorRecursiveEnum.Disabled;
        var hotkeys = NHotkeyManager.Instance;
        hotkeys?.AddBlockingScreen(overlay);
        string[] cancelActions = [MegaInput.cancel, MegaInput.back, MegaInput.pauseAndBack];
        foreach (string action in cancelActions)
            hotkeys?.PushHotkeyReleasedBinding(action, overlay, CloseOverlayModal);
        overlay.TreeExiting += () =>
        {
            foreach (string action in cancelActions)
                hotkeys?.RemoveHotkeyReleasedBinding(action, overlay, CloseOverlayModal);
            hotkeys?.RemoveBlockingScreen(overlay);
            _mainLayout.FocusBehaviorRecursive = previousFocusBehavior;
            if (_backButton != null && previousBackFocus.HasValue) _backButton.FocusBehaviorRecursive = previousBackFocus.Value;
        };

        var dim = new ColorRect
        {
            Color = new Color(0.01f, 0.02f, 0.04f, 0.68f),
            MouseFilter = Control.MouseFilterEnum.Stop
        };
        dim.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        dim.SetOffsetsPreset(Control.LayoutPreset.FullRect);
        dim.GuiInput += ev =>
        {
            if (ev is InputEventMouseButton mb && mb.Pressed && mb.ButtonIndex == MouseButton.Left)
            {
                CloseOverlayModal();
            }
        };
        overlay.AddChild(dim);

        var center = new CenterContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        center.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        center.SetOffsetsPreset(Control.LayoutPreset.FullRect);
        overlay.AddChild(center);

        var card = new PanelContainer
        {
            CustomMinimumSize = new Vector2(width, 0f),
            MouseFilter = Control.MouseFilterEnum.Stop
        };
        card.AddThemeStyleboxOverride(
            "panel",
            CreateBoxStyle(new Color(0.08f, 0.11f, 0.16f, 0.98f), new Color(StsColors.gold.R, StsColors.gold.G, StsColors.gold.B, 0.65f), 2, 12, 22, 18));
        center.AddChild(card);

        var col = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        col.AddThemeConstantOverride("separation", 12);
        card.AddChild(col);

        col.AddChild(CreateLabel(title, 20, StsColors.gold));
        col.AddChild(new HSeparator { Modulate = SubtleLine });

        buildBody(col);
        var stops = col.FindChildren("*", "Control", true, false).OfType<Control>()
            .Where(c => c.IsVisibleInTree() && c.GetFocusModeWithOverride() == Control.FocusModeEnum.All &&
                (c is LineEdit || c is BaseButton { Disabled: false })).ToArray();
        for (int i = 0; i < stops.Length; i++)
        {
            var stop = stops[i];
            var next = stop.GetPathTo(stops[(i + 1) % stops.Length]);
            var previous = stop.GetPathTo(stops[(i + stops.Length - 1) % stops.Length]);
            stop.FocusNext = stop.FocusNeighborBottom = stop.FocusNeighborRight = next;
            stop.FocusPrevious = stop.FocusNeighborTop = stop.FocusNeighborLeft = previous;
            bool selectPressed = false;
            stop.FocusExited += () => selectPressed = false;
            stop.GuiInput += input =>
            {
                // Native STS controls use ui_select. Godot buttons normally activate through ui_accept.
                if (stop is Button { Disabled: false } button && input.IsAction(MegaInput.select) && !input.IsAction("ui_accept"))
                {
                    stop.AcceptEvent();
                    if (input.IsActionPressed(MegaInput.select)) selectPressed = true;
                    if (input.IsActionReleased(MegaInput.select) && selectPressed)
                    {
                        selectPressed = false;
                        button.EmitSignal(BaseButton.SignalName.Pressed);
                    }
                    return;
                }
                if (input is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape }
                    || cancelActions.Any(action => InputMap.HasAction(action) && input.IsActionPressed(action)))
                {
                    stop.AcceptEvent();
                    CloseOverlayModal();
                }
            };
        }
        if (stops.Length > 0)
        {
            void KeepFocusInDialog(Control owner)
            {
                if (_modalOverlay == overlay && !overlay.IsAncestorOf(owner)) stops[0].GrabFocus();
            }
            viewport.GuiFocusChanged += KeepFocusInDialog;
            overlay.TreeExiting += () => viewport.GuiFocusChanged -= KeepFocusInDialog;
            stops[0].GrabFocus();
        }
    }

    private void CloseOverlayModal()
    {
        var overlay = _modalOverlay;
        if (overlay == null || !GodotObject.IsInstanceValid(overlay)) return;
        _modalOverlay = null;
        var previous = _focusBeforeModal;
        _focusBeforeModal = null;
        overlay.GetParent()?.RemoveChild(overlay);
        overlay.QueueFree();
        if (previous != null && GodotObject.IsInstanceValid(previous) && previous.IsVisibleInTree()
            && previous.GetFocusModeWithOverride() != Control.FocusModeEnum.None)
            previous.GrabFocus();
        else if (_root.IsVisibleInTree())
            _presetMenuButton.GrabFocus();
    }
}
