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

/// <summary>
/// Borderless native-styled dual-pane Time Machine manager for Slay the Spire 2.
/// Unified Active-vs-Preview mental model across Cards, Relics, Ancients, and Monsters:
/// - Left list: scannable catalog showing currently active status per entity.
/// - Right stage: Left card = Currently Active version | Right card = Selected Preview version
///   controlled by a clean version dropdown + prominent [Apply] button.
/// </summary>
public sealed class TimeMachineScreenController
{
    private const string ScreenNodeName = "SpireTimeMachineScreen";
    private const string LatestGameVersion = "0.114.0";
    private const string BackButtonScenePath = "res://scenes/ui/back_button.tscn";
    private const string InspectCardScenePath = "res://scenes/screens/inspect_card_screen.tscn";
    private const string CardScenePath = "res://scenes/cards/card.tscn";
    private const string InspectRelicScenePath = "res://scenes/screens/inspect_relic_screen/inspect_relic_screen.tscn";

    private enum CategoryFilter { All, Card, Monster, Relic, Ancient, Event }
    private enum DirectionFilter { All, PlayerNerf, MixedLeansNerf, MixedNeutral, MixedLeansBuff, PlayerBuff, ActiveOnly }

    private static readonly Color BackdropVeil = new(0.03f, 0.05f, 0.08f, 0.42f);
    private static readonly Color StageVeil = new(0.05f, 0.07f, 0.11f, 0.56f);
    private static readonly Color RowBgNormal = new(0.08f, 0.11f, 0.16f, 0.58f);
    private static readonly Color RowBgSelected = new(0.14f, 0.19f, 0.27f, 0.88f);
    private static readonly Color RowBgActive = new(0.08f, 0.16f, 0.18f, 0.74f);
    private static readonly Color RowBgActiveSelected = new(0.11f, 0.23f, 0.25f, 0.92f);
    private static readonly Color SubtleLine = new(0.75f, 0.68f, 0.48f, 0.22f);
    private static readonly Color PillBgNeutral = new(0.13f, 0.17f, 0.23f, 0.85f);
    private static readonly Color PillBgActive = new(0.10f, 0.34f, 0.30f, 0.92f);
    private static readonly Color ApplyBtnBg = new(0.13f, 0.42f, 0.34f, 0.96f);
    private static readonly Color PillBorderNeutral = new(0.42f, 0.47f, 0.54f, 0.48f);
    private static readonly Color ActiveTeal = new(0.42f, 0.94f, 0.80f);
    private static readonly Color MutedCream = new(0.88f, 0.85f, 0.78f, 0.78f);
    private static readonly Color SoftCream = new(0.95f, 0.93f, 0.86f, 0.94f);

    private static readonly Color BadgeNerfColor = new(0.98f, 0.47f, 0.39f);
    private static readonly Color BadgeLeansNerfColor = new(0.98f, 0.65f, 0.32f);
    private static readonly Color BadgeNeutralColor = new(0.95f, 0.82f, 0.38f);
    private static readonly Color BadgeLeansBuffColor = new(0.38f, 0.86f, 0.82f);
    private static readonly Color BadgeBuffColor = new(0.40f, 0.88f, 0.62f);
    private static readonly Color WarnGold = new(0.96f, 0.76f, 0.28f);

    private static readonly StringName ShaderParamH = new("h");
    private static readonly StringName ShaderParamS = new("s");
    private static readonly StringName ShaderParamV = new("v");

    private static readonly Dictionary<string, (string Zhs, string Eng)> MonsterPropertyLabels = new(StringComparer.Ordinal)
    {
        ["MinInitialHp"] = ("最小初始生命", "Min Initial HP"),
        ["MaxInitialHp"] = ("最大初始生命", "Max Initial HP"),
        ["HammerUppercutDamage"] = ("上勾锤击伤害", "Hammer Uppercut Damage"),
        ["OneTwoDamage"] = ("两连击伤害", "One-Two Damage"),
        ["RespawnMaxHpBonus"] = ("复活最大生命加成", "Respawn Max HP Bonus"),
        ["FromBelowDamage"] = ("潜伏攻击伤害", "From Below Damage"),
        ["GalvanicPowerAmount"] = ("流电层数", "Galvanic Power"),
        ["GrowStrength"] = ("力量成长层数", "Grow Strength"),
        ["DeGasDamage"] = ("排气伤害", "De-Gas Damage"),
        ["WeakTackleDamage"] = ("弱冲撞伤害", "Weak Tackle Damage"),
        ["TackleDamage"] = ("冲撞伤害", "Tackle Damage"),
        ["StrongTackleDamage"] = ("强力冲撞伤害", "Strong Tackle Damage"),
        ["EbbDamage"] = ("消退伤害", "Ebb Damage"),
        ["FlamethrowerDamage"] = ("喷火器伤害", "Flamethrower Damage"),
        ["InfestedPrismTurn2Move"] = ("第 2 回合招式", "Turn 2 Move"),
        ["InfestedPrismTurn4Move"] = ("第 4 回合招式", "Turn 4 Move")
    };

    private sealed class RowHandle
    {
        public string EntityId { get; init; } = string.Empty;
        public PanelContainer Panel { get; init; } = null!;
        public bool IsActive { get; init; }
        public bool IsIncompatible { get; init; }
    }

    private sealed class MonsterStatBundle
    {
        public int? BaseMinHp { get; set; }
        public int? BaseMaxHp { get; set; }
        public int? AscMinHp { get; set; }
        public int? AscMaxHp { get; set; }
        public Dictionary<string, (int? BaseVal, int? AscVal, string? CustomText)> Props { get; } = new(StringComparer.Ordinal);
    }

    private readonly NMainMenu _mainMenu;
    private readonly Control _root;
    private readonly NBackButton? _backButton;

    private readonly ScrollContainer _listScroll;
    private readonly VBoxContainer _listContainer;
    private readonly VBoxContainer _stageBody;
    private readonly Label _headerSummaryLabel;
    private readonly Label _toastLabel;
    private readonly LineEdit _searchEdit;
    private readonly OptionButton _patchFilter;
    private readonly OptionButton _directionFilterPicker;
    private readonly MenuButton _presetMenuButton;
    private readonly MenuButton _shareMenuButton;

    private readonly Dictionary<CategoryFilter, Button> _categoryButtons = new();
    private readonly List<RowHandle> _rowHandles = new();

    private CategoryFilter _categoryFilter = CategoryFilter.All;
    private DirectionFilter _directionFilter = DirectionFilter.All;
    private string? _selectedPatchVersion;
    private string _searchQuery = string.Empty;

    private string? _selectedEntityId;
    /// <summary>Version token shown in the Right preview slot ("latest" or e.g. "0.113.0").</summary>
    private string? _previewVersionToken;
    private bool _showUpgradedPreview;

    private static TimeMachineScreenController? _activeInstance;

    private TimeMachineScreenController(NMainMenu mainMenu)
    {
        _mainMenu = mainMenu;

        _root = new Control
        {
            Name = ScreenNodeName,
            Visible = false,
            MouseFilter = Control.MouseFilterEnum.Stop
        };
        _root.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _root.SetOffsetsPreset(Control.LayoutPreset.FullRect);
        _mainMenu.SubmenuStack.AddChild(_root);

        var veil = new ColorRect
        {
            Color = BackdropVeil,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        veil.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        veil.SetOffsetsPreset(Control.LayoutPreset.FullRect);
        _root.AddChild(veil);

        var outerMargin = new MarginContainer();
        outerMargin.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        outerMargin.SetOffsetsPreset(Control.LayoutPreset.FullRect);
        outerMargin.AddThemeConstantOverride("margin_left", 185);
        outerMargin.AddThemeConstantOverride("margin_right", 68);
        outerMargin.AddThemeConstantOverride("margin_top", 34);
        outerMargin.AddThemeConstantOverride("margin_bottom", 26);
        _root.AddChild(outerMargin);

        var mainLayout = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill
        };
        mainLayout.AddThemeConstantOverride("separation", 10);
        outerMargin.AddChild(mainLayout);

        // --- Row 1: Streamlined Borderless Header ---
        var headerRow = new HBoxContainer();
        headerRow.AddThemeConstantOverride("separation", 16);
        mainLayout.AddChild(headerRow);

        var titleGroup = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        titleGroup.AddThemeConstantOverride("separation", 16);
        headerRow.AddChild(titleGroup);

        var titleLbl = CreateLabel(Loc("STM_SCREEN.TITLE_SHORT", "尖塔时光机"), 32, StsColors.gold);
        titleLbl.VerticalAlignment = VerticalAlignment.Center;
        titleGroup.AddChild(titleLbl);

        _headerSummaryLabel = CreateLabel(string.Empty, 15, MutedCream);
        _headerSummaryLabel.VerticalAlignment = VerticalAlignment.Center;
        titleGroup.AddChild(_headerSummaryLabel);

        _presetMenuButton = CreateCompactMenuButton(Loc("STM_SCREEN.MENU_PRESETS", "一键预设 ▾"), new Color(0.24f, 0.20f, 0.14f, 0.88f), new Color(StsColors.gold.R, StsColors.gold.G, StsColors.gold.B, 0.60f));
        ConfigurePresetMenu(_presetMenuButton);
        headerRow.AddChild(_presetMenuButton);

        _shareMenuButton = CreateCompactMenuButton(Loc("STM_SCREEN.MENU_COOP", "联机码 ▾"), PillBgNeutral, PillBorderNeutral);
        ConfigureShareMenu(_shareMenuButton);
        headerRow.AddChild(_shareMenuButton);

        // --- Row 2: Borderless Category Tabs + Compact Dropdown Filters + Search ---
        var navRow = new HBoxContainer();
        navRow.AddThemeConstantOverride("separation", 10);
        mainLayout.AddChild(navRow);

        var tabBar = new HBoxContainer();
        tabBar.AddThemeConstantOverride("separation", 4);
        navRow.AddChild(tabBar);

        AddCategoryTab(tabBar, CategoryFilter.All, Loc("STM_SCREEN.TAB_ALL", "全部"));
        AddCategoryTab(tabBar, CategoryFilter.Card, Loc("STM_SCREEN.TAB_CARD", "卡牌"));
        AddCategoryTab(tabBar, CategoryFilter.Monster, Loc("STM_SCREEN.TAB_MONSTER", "怪物"));
        AddCategoryTab(tabBar, CategoryFilter.Relic, Loc("STM_SCREEN.TAB_RELIC", "遗物"));
        AddCategoryTab(tabBar, CategoryFilter.Ancient, Loc("STM_SCREEN.TAB_ANCIENT", "先古"));
        AddCategoryTab(tabBar, CategoryFilter.Event, Loc("STM_SCREEN.TAB_EVENT", "事件"));

        navRow.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });

        _patchFilter = CreateCompactOptionButton(150f);
        _patchFilter.ItemSelected += OnPatchFilterSelected;
        navRow.AddChild(_patchFilter);

        _directionFilterPicker = CreateCompactOptionButton(148f);
        PopulateDirectionFilterOptions();
        _directionFilterPicker.ItemSelected += OnDirectionFilterSelected;
        navRow.AddChild(_directionFilterPicker);

        _searchEdit = new LineEdit
        {
            PlaceholderText = Loc("STM_SCREEN.SEARCH_PLACEHOLDER", "搜索名称、角色或改动..."),
            ClearButtonEnabled = true,
            CustomMinimumSize = new Vector2(230f, 36f)
        };
        _searchEdit.AddThemeFontSizeOverride("font_size", 15);
        _searchEdit.ApplyLocaleFontSubstitution(FontType.Regular, ThemeConstants.Label.Font);
        _searchEdit.AddThemeStyleboxOverride("normal", CreateBoxStyle(new Color(0.08f, 0.11f, 0.16f, 0.72f), PillBorderNeutral, 1, 6, 12, 4));
        _searchEdit.AddThemeStyleboxOverride("focus", CreateBoxStyle(new Color(0.11f, 0.15f, 0.22f, 0.88f), StsColors.gold, 1, 6, 12, 4));
        _searchEdit.TextChanged += text =>
        {
            _searchQuery = text?.Trim() ?? string.Empty;
            RebuildEntryList(preserveScroll: false);
        };
        navRow.AddChild(_searchEdit);

        mainLayout.AddChild(new HSeparator { Modulate = SubtleLine });

        // --- Main Dual-Pane Split ---
        var splitBody = new HBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill
        };
        splitBody.AddThemeConstantOverride("separation", 20);
        mainLayout.AddChild(splitBody);

        _listScroll = new ScrollContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = 0.42f,
            CustomMinimumSize = Vector2.Zero,
            ClipContents = true,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        };
        splitBody.AddChild(_listScroll);

        _listContainer = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = Vector2.Zero
        };
        _listContainer.AddThemeConstantOverride("separation", 6);
        _listScroll.AddChild(_listContainer);

        splitBody.AddChild(new VSeparator { Modulate = SubtleLine });

        var stagePanel = new PanelContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = 0.58f,
            CustomMinimumSize = Vector2.Zero,
            ClipContents = true
        };
        stagePanel.AddThemeStyleboxOverride("panel", CreateBoxStyle(StageVeil, new Color(1f, 1f, 1f, 0.06f), 1, 10, 24, 18));
        splitBody.AddChild(stagePanel);

        _stageBody = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = Vector2.Zero
        };
        _stageBody.AddThemeConstantOverride("separation", 12);
        stagePanel.AddChild(_stageBody);

        _toastLabel = CreateLabel(string.Empty, 14, ActiveTeal);
        _toastLabel.HorizontalAlignment = HorizontalAlignment.Right;
        _toastLabel.CustomMinimumSize = new Vector2(0f, 22f);
        mainLayout.AddChild(_toastLabel);

        _backButton = TryInstantiateFreshNativeBackButton();
        if (_backButton != null)
        {
            _root.AddChild(_backButton);
            _backButton.Connect(NClickableControl.SignalName.Released, Callable.From<NButton>(_ => Close()));
            _backButton.Disable();
        }
        else
        {
            var fallback = CreateActionButton("返回 / Back", new Color(0.45f, 0.16f, 0.16f));
            fallback.Pressed += Close;
            mainLayout.AddChild(fallback);
        }

        _root.TreeExiting += () =>
        {
            NHoverTipSet.Clear();
            if (_activeInstance == this)
            {
                _activeInstance = null;
            }
        };
    }

    public static void Open(NMainMenu mainMenu)
    {
        try
        {
            if (_activeInstance == null || !GodotObject.IsInstanceValid(_activeInstance._root) || _activeInstance._mainMenu != mainMenu)
            {
                _activeInstance = new TimeMachineScreenController(mainMenu);
            }

            _activeInstance.Show();
        }
        catch (Exception ex)
        {
            Log.Error($"[{ModEntry.ModId}] Failed to open Time Machine screen: {ex}");
        }
    }

    private void Show()
    {
        PopulatePatchFilterOptions();
        PopulateDirectionFilterOptions();
        UpdateCategoryTabVisuals();
        RefreshHeaderSummary();
        _toastLabel.Text = string.Empty;

        // Make screen visible BEFORE building NCard previews so every newly added NCard enters a visible tree immediately.
        SetMainMenuChromeVisible(false);
        _mainMenu.EnableBackstop();
        _root.Visible = true;

        RebuildEntryList(preserveScroll: false);

        if (_backButton != null && GodotObject.IsInstanceValid(_backButton))
        {
            _backButton.MoveToHidePosition();
            _backButton.Enable();
        }
    }

    private void Close()
    {
        NHoverTipSet.Clear();
        if (_backButton != null && GodotObject.IsInstanceValid(_backButton))
        {
            _backButton.Disable();
        }

        _root.Visible = false;
        _mainMenu.DisableBackstop();
        SetMainMenuChromeVisible(true);
    }

    private void ConfigurePresetMenu(MenuButton menuButton)
    {
        PopupMenu popup = menuButton.GetPopup();
        popup.Clear();
        popup.AddThemeFontSizeOverride("font_size", 15);
        Font? localeFont = menuButton.GetThemeFont("font");
        if (localeFont != null) popup.AddThemeFontOverride("font", localeFont);
        popup.AddItem(Loc("STM_SCREEN.PRESET_DEFAULT", "恢复默认 (v0.114.0)"), 0);
        popup.AddItem(Loc("STM_SCREEN.PRESET_ALL_NERFS", "仅撤回「不利」"), 1);
        popup.AddItem(Loc("STM_SCREEN.PRESET_NERFS_PLUS_MIXED", "撤回「不利 + 较不利」"), 2);
        popup.AddItem(Loc("STM_SCREEN.PRESET_PLAYER_ONLY", "仅撤回卡牌/遗物/先古「不利」"), 3);
        popup.AddItem(Loc("STM_SCREEN.PRESET_MONSTER_ONLY", "仅撤回怪物增强"), 4);
        popup.AddItem(Loc("STM_SCREEN.PRESET_LATEST_PATCH_NERFS", "仅撤回 v0.114.0「不利」"), 5);
        popup.IdPressed += id =>
        {
            switch (id)
            {
                case 0:
                    ApplyPreset(() => PatchOrchestrator.Instance.Profiles.ResetAllToLatest());
                    break;
                case 1:
                    ApplyPreset(() => PatchOrchestrator.Instance.Profiles.ApplySelection(
                        PatchOrchestrator.Instance.Registry.BuildPresetByDirections(ChangeDirection.PlayerNerf)));
                    break;
                case 2:
                    ApplyPreset(() => PatchOrchestrator.Instance.Profiles.ApplySelection(
                        PatchOrchestrator.Instance.Registry.BuildPresetByDirections(ChangeDirection.PlayerNerf | ChangeDirection.MixedLeansNerf)));
                    break;
                case 3:
                    ApplyPreset(() => PatchOrchestrator.Instance.Profiles.ApplySelection(
                        PatchOrchestrator.Instance.Registry.BuildPresetByDirections(ChangeDirection.PlayerNerf, entityFilter: t => t.EntityKind != EntityKind.Monster)));
                    break;
                case 4:
                    ApplyPreset(() => PatchOrchestrator.Instance.Profiles.ApplySelection(
                        PatchOrchestrator.Instance.Registry.BuildPresetByDirections(ChangeDirection.PlayerNerf, entityFilter: t => t.EntityKind == EntityKind.Monster)));
                    break;
                case 5:
                    ApplyPreset(() => PatchOrchestrator.Instance.Profiles.ApplySelection(
                        PatchOrchestrator.Instance.Registry.BuildPresetByDirections(ChangeDirection.PlayerNerf, onlyFromPatchVersion: "0.114.0")));
                    break;
            }
        };
    }

    private void ConfigureShareMenu(MenuButton menuButton)
    {
        PopupMenu popup = menuButton.GetPopup();
        popup.Clear();
        popup.AddThemeFontSizeOverride("font_size", 15);
        Font? localeFont = menuButton.GetThemeFont("font");
        if (localeFont != null) popup.AddThemeFontOverride("font", localeFont);
        popup.AddItem(Loc("STM_SCREEN.COPY_CODE", "复制联机配置码"), 0);
        popup.AddItem(Loc("STM_SCREEN.IMPORT_CODE", "从剪贴板导入联机码"), 1);
        popup.IdPressed += id =>
        {
            if (id == 0) OnCopyShareCode();
            else if (id == 1) OnImportShareCodeFromClipboard();
        };
    }

    private void PopulatePatchFilterOptions()
    {
        _patchFilter.Clear();
        _patchFilter.AddItem(Loc("STM_SCREEN.ALL_PATCHES", "全部版本"), 0);
        int idx = 1;
        foreach (PatchFile pf in PatchOrchestrator.Instance.Registry.PatchFiles)
        {
            _patchFilter.AddItem($"v{pf.PatchVersion}", idx);
            _patchFilter.SetItemMetadata(idx, pf.PatchVersion);
            idx++;
        }

        _selectedPatchVersion = null;
        _patchFilter.Select(0);
    }

    private void PopulateDirectionFilterOptions()
    {
        _directionFilterPicker.Clear();
        _directionFilterPicker.AddItem(Loc("STM_SCREEN.DIR_ALL", "全部变动"), (int)DirectionFilter.All);
        _directionFilterPicker.AddItem(Loc("STM_SCREEN.DIR_PLAYER_NERF", "不利"), (int)DirectionFilter.PlayerNerf);
        _directionFilterPicker.AddItem(Loc("STM_SCREEN.DIR_MIXED_NERF", "较不利"), (int)DirectionFilter.MixedLeansNerf);
        _directionFilterPicker.AddItem(Loc("STM_SCREEN.DIR_MIXED_NEUTRAL", "中性"), (int)DirectionFilter.MixedNeutral);
        _directionFilterPicker.AddItem(Loc("STM_SCREEN.DIR_MIXED_BUFF", "较有利"), (int)DirectionFilter.MixedLeansBuff);
        _directionFilterPicker.AddItem(Loc("STM_SCREEN.DIR_PLAYER_BUFF", "有利"), (int)DirectionFilter.PlayerBuff);
        _directionFilterPicker.AddItem(Loc("STM_SCREEN.DIR_ACTIVE_ONLY", "仅看已启用"), (int)DirectionFilter.ActiveOnly);
        _directionFilterPicker.Select((int)_directionFilter);
    }

    private void OnPatchFilterSelected(long index)
    {
        if (index <= 0)
        {
            _selectedPatchVersion = null;
        }
        else
        {
            Variant meta = _patchFilter.GetItemMetadata((int)index);
            _selectedPatchVersion = meta.VariantType == Variant.Type.String ? meta.AsString() : null;
        }

        RebuildEntryList(preserveScroll: false);
    }

    private void OnDirectionFilterSelected(long index)
    {
        int id = _directionFilterPicker.GetItemId((int)index);
        _directionFilter = Enum.IsDefined(typeof(DirectionFilter), id) ? (DirectionFilter)id : DirectionFilter.All;
        RebuildEntryList(preserveScroll: false);
    }

    private void RebuildEntryList(bool preserveScroll)
    {
        int savedScroll = preserveScroll ? _listScroll.ScrollVertical : 0;

        _rowHandles.Clear();
        foreach (Node child in _listContainer.GetChildren())
        {
            child.QueueFree();
        }

        RollbackRegistry registry = PatchOrchestrator.Instance.Registry;
        ProfileManager profiles = PatchOrchestrator.Instance.Profiles;
        CompatibilityGuard guard = PatchOrchestrator.Instance.Guard;
        string lang = LocManager.Instance?.Language ?? "zhs";

        IEnumerable<EntityTimeline> items = registry.AllTimelines
            .Where(t => MatchesCategory(t, _categoryFilter))
            .Where(t => MatchesPatchFilter(t, _selectedPatchVersion))
            .Where(t => MatchesDirectionFilter(t, _directionFilter, profiles));

        var resolvedList = items
            .Select(t => new
            {
                Timeline = t,
                DisplayName = ResolveLocalizedEntityName(t),
                ActiveSnapshot = profiles.GetActiveSnapshot(t.EntityId)
            })
            .Where(x => MatchesSearch(x.Timeline, x.DisplayName, _searchQuery, lang))
            .OrderByDescending(x => x.ActiveSnapshot != null)
            .ThenBy(x => x.Timeline.EntityKind)
            .ThenBy(x => x.Timeline.Group, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        if (resolvedList.Count == 0)
        {
            var emptyLbl = CreateLabel(
                lang == "eng" ? "No balance entries match the current filters." : "当前筛选条件下没有匹配的平衡改动条目。",
                16,
                MutedCream);
            emptyLbl.HorizontalAlignment = HorizontalAlignment.Center;
            _listContainer.AddChild(emptyLbl);
            _selectedEntityId = null;
            _previewVersionToken = null;
            RebuildPreviewStage();
            return;
        }

        if (_selectedEntityId == null || !resolvedList.Any(x => string.Equals(x.Timeline.EntityId, _selectedEntityId, StringComparison.OrdinalIgnoreCase)))
        {
            _selectedEntityId = resolvedList[0].Timeline.EntityId;
            _previewVersionToken = PickDefaultPreviewToken(resolvedList[0].Timeline, resolvedList[0].ActiveSnapshot);
        }

        foreach (var item in resolvedList)
        {
            Control row = CreateEntityRow(item.Timeline, item.DisplayName, item.ActiveSnapshot, guard.GetStatus(item.Timeline.EntityId), lang);
            _listContainer.AddChild(row);
        }

        if (preserveScroll)
        {
            Callable.From(() =>
            {
                if (GodotObject.IsInstanceValid(_listScroll))
                {
                    _listScroll.ScrollVertical = savedScroll;
                }
            }).CallDeferred();
        }

        RebuildPreviewStage();
    }

    private static string PickDefaultPreviewToken(EntityTimeline timeline, VersionSnapshot? activeSnapshot)
    {
        if (timeline.Snapshots.Count == 0)
        {
            return RollbackRegistry.LatestVersionToken;
        }

        // If currently running Official Latest, pre-select the primary historical rollback version for instant diff preview.
        // If currently running a historical rollback, pre-select Official Latest so the player immediately sees what changed.
        if (activeSnapshot == null)
        {
            // For multi-version entities (e.g. Axebot), default to the oldest full-rollback version (v0.107.1)
            // or the newest snapshot if single-version.
            return timeline.Snapshots[^1].TargetVersion;
        }

        return RollbackRegistry.LatestVersionToken;
    }

    private Control CreateEntityRow(
        EntityTimeline timeline,
        string displayName,
        VersionSnapshot? activeSnapshot,
        CompatibilityRecord compat,
        string lang)
    {
        bool isActive = activeSnapshot != null;
        bool isIncompatible = compat.State == CompatibilityState.Incompatible;
        bool isSelected = string.Equals(_selectedEntityId, timeline.EntityId, StringComparison.OrdinalIgnoreCase);

        var rowPanel = new PanelContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            MouseFilter = Control.MouseFilterEnum.Stop,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand
        };
        rowPanel.AddThemeStyleboxOverride("panel", CreateRowStyle(isSelected, isActive, isIncompatible));
        rowPanel.GuiInput += inputEvent =>
        {
            if (inputEvent is InputEventMouseButton mb && mb.Pressed && mb.ButtonIndex == MouseButton.Left)
            {
                SelectEntity(timeline.EntityId);
            }
        };

        _rowHandles.Add(new RowHandle
        {
            EntityId = timeline.EntityId,
            Panel = rowPanel,
            IsActive = isActive,
            IsIncompatible = isIncompatible
        });

        // Plan C decluttered left catalog row: pure entity name + group (+ optional multi-version hint)
        // on the left, clean current-active status pill on the right. Five-tier impact badges now live
        // unambiguously alongside each specific `vA -> vB` transition in the right stage's patch timeline.
        var rowBox = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        rowBox.AddThemeConstantOverride("separation", 10);
        rowPanel.AddChild(rowBox);

        var leftLine = new HBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = Vector2.Zero,
            ClipContents = true,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        leftLine.AddThemeConstantOverride("separation", 8);
        rowBox.AddChild(leftLine);

        var nameLbl = CreateLabel(displayName, 18, isActive ? ActiveTeal : SoftCream);
        nameLbl.VerticalAlignment = VerticalAlignment.Center;
        nameLbl.MouseFilter = Control.MouseFilterEnum.Ignore;
        leftLine.AddChild(nameLbl);

        var groupLbl = CreateLabel(TranslateGroup(timeline.Group, lang), 13, new Color(StsColors.gold.R, StsColors.gold.G, StsColors.gold.B, 0.78f));
        groupLbl.VerticalAlignment = VerticalAlignment.Center;
        groupLbl.MouseFilter = Control.MouseFilterEnum.Ignore;
        leftLine.AddChild(groupLbl);

        if (timeline.Snapshots.Count > 1)
        {
            string multiHint = lang == "eng"
                ? $"· {timeline.Snapshots.Count} versions"
                : $"· {timeline.Snapshots.Count}个版本";
            var multiLbl = CreateLabel(multiHint, 12, MutedCream);
            multiLbl.VerticalAlignment = VerticalAlignment.Center;
            multiLbl.MouseFilter = Control.MouseFilterEnum.Ignore;
            leftLine.AddChild(multiLbl);
        }

        if (isIncompatible)
        {
            var warnLbl = CreateLabel($"⚠ {Loc("STM_SCREEN.BADGE_INCOMPATIBLE", "不兼容")}", 12, WarnGold);
            warnLbl.VerticalAlignment = VerticalAlignment.Center;
            warnLbl.MouseFilter = Control.MouseFilterEnum.Ignore;
            leftLine.AddChild(warnLbl);
        }

        string statusText = isActive
            ? $"✓ v{activeSnapshot!.TargetVersion}"
            : $"v{LatestGameVersion}";

        var statusBadge = new PanelContainer
        {
            CustomMinimumSize = new Vector2(102f, 30f),
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        statusBadge.AddThemeStyleboxOverride("panel", CreateBoxStyle(
            isActive ? PillBgActive : PillBgNeutral,
            isActive ? ActiveTeal : PillBorderNeutral,
            1, 6, 10, 4));
        var badgeLbl = CreateLabel(statusText, 13, isActive ? ActiveTeal : MutedCream);
        badgeLbl.HorizontalAlignment = HorizontalAlignment.Center;
        badgeLbl.VerticalAlignment = VerticalAlignment.Center;
        badgeLbl.MouseFilter = Control.MouseFilterEnum.Ignore;
        statusBadge.AddChild(badgeLbl);
        rowBox.AddChild(statusBadge);

        return rowPanel;
    }

    private void SelectEntity(string entityId)
    {
        if (string.Equals(_selectedEntityId, entityId, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _selectedEntityId = entityId;
        EntityTimeline? timeline = PatchOrchestrator.Instance.Registry.GetTimeline(entityId);
        VersionSnapshot? active = timeline != null ? PatchOrchestrator.Instance.Profiles.GetActiveSnapshot(entityId) : null;
        _previewVersionToken = timeline != null ? PickDefaultPreviewToken(timeline, active) : RollbackRegistry.LatestVersionToken;

        RefreshRowHighlightStates();
        RebuildPreviewStage();
    }

    private void RefreshRowHighlightStates()
    {
        foreach (RowHandle handle in _rowHandles)
        {
            if (!GodotObject.IsInstanceValid(handle.Panel)) continue;
            bool selected = string.Equals(handle.EntityId, _selectedEntityId, StringComparison.OrdinalIgnoreCase);
            handle.Panel.AddThemeStyleboxOverride("panel", CreateRowStyle(selected, handle.IsActive, handle.IsIncompatible));
        }
    }

    private void ApplyEntityVersionChange(EntityTimeline timeline, string displayName, string targetVersion, string lang)
    {
        ProfileMutationStatus status = PatchOrchestrator.Instance.Profiles.SetEntityVersion(timeline.EntityId, targetVersion);
        if (status == ProfileMutationStatus.BlockedByActiveRun)
        {
            ShowToast(lang == "eng" ? "Locked during an active run." : "对局进行中已锁定，请结束对局或返回主菜单后再调整。");
            RebuildEntryList(preserveScroll: true);
            return;
        }

        // Keep user's preview dropdown on the applied version (or flip naturally) — keeping it on the applied version
        // immediately shows Left = Applied Version and button = "✓ 当前已生效".
        _previewVersionToken = targetVersion;

        RebuildEntryList(preserveScroll: true);
        RefreshHeaderSummary();
        string appliedVer = targetVersion == RollbackRegistry.LatestVersionToken ? LatestGameVersion : targetVersion;
        ShowToast(lang == "eng"
            ? $"Switched {displayName} to v{appliedVer}."
            : $"已将 {displayName} 切换为 v{appliedVer}");
    }

    // =========================================================================
    // Right Pane: Unified Active (Left) vs Preview (Right) Comparison Stage
    // =========================================================================

    private void RebuildPreviewStage()
    {
        NHoverTipSet.Clear();
        foreach (Node child in _stageBody.GetChildren())
        {
            child.QueueFreeSafely();
        }

        string lang = LocManager.Instance?.Language ?? "zhs";
        if (string.IsNullOrEmpty(_selectedEntityId))
        {
            var hint = CreateLabel(
                lang == "eng" ? "Select any entry on the left to compare Active vs Preview versions." : "点击左侧任意条目，在此对比「当前生效版本」与「预览目标版本」并应用切换。",
                18,
                MutedCream);
            hint.HorizontalAlignment = HorizontalAlignment.Center;
            hint.VerticalAlignment = VerticalAlignment.Center;
            hint.SizeFlagsVertical = Control.SizeFlags.ExpandFill;
            _stageBody.AddChild(hint);
            return;
        }

        EntityTimeline? timeline = PatchOrchestrator.Instance.Registry.GetTimeline(_selectedEntityId);
        if (timeline == null || timeline.Snapshots.Count == 0)
        {
            return;
        }

        ProfileManager profiles = PatchOrchestrator.Instance.Profiles;
        CompatibilityRecord compat = PatchOrchestrator.Instance.Guard.GetStatus(timeline.EntityId);
        VersionSnapshot? activeSnapshot = profiles.GetActiveSnapshot(timeline.EntityId);
        string activeToken = activeSnapshot?.TargetVersion ?? RollbackRegistry.LatestVersionToken;

        // Validate current preview token
        if (string.IsNullOrEmpty(_previewVersionToken) ||
            (_previewVersionToken != RollbackRegistry.LatestVersionToken && timeline.FindByTargetVersion(_previewVersionToken) == null))
        {
            _previewVersionToken = PickDefaultPreviewToken(timeline, activeSnapshot);
        }

        VersionSnapshot? previewSnapshot = _previewVersionToken == RollbackRegistry.LatestVersionToken
            ? null
            : timeline.FindByTargetVersion(_previewVersionToken);
        string previewToken = previewSnapshot?.TargetVersion ?? RollbackRegistry.LatestVersionToken;

        bool isSameVersion = string.Equals(activeToken, previewToken, StringComparison.OrdinalIgnoreCase);
        bool isIncompatible = compat.State == CompatibilityState.Incompatible;
        string displayName = ResolveLocalizedEntityName(timeline);

        // Snapshot used for direction badge & summary text in header
        VersionSnapshot headerSnap = previewSnapshot ?? activeSnapshot ?? timeline.Snapshots[0];

        // --- Clean Stage Header: Entity Name + Group on Left | Preview Dropdown + [Apply] CTA on Right ---
        // NoTrimming on entityNameLbl inside ClipContents nameRow fixes the 0px collapse bug while
        // still keeping the 42:58 split strictly locked regardless of name length.
        var stageHeader = new HBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = Vector2.Zero
        };
        stageHeader.AddThemeConstantOverride("separation", 12);
        _stageBody.AddChild(stageHeader);

        var nameRow = new HBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = Vector2.Zero,
            ClipContents = true
        };
        nameRow.AddThemeConstantOverride("separation", 10);
        stageHeader.AddChild(nameRow);

        var entityNameLbl = CreateLabel(displayName, 26, StsColors.gold);
        entityNameLbl.VerticalAlignment = VerticalAlignment.Center;
        nameRow.AddChild(entityNameLbl);

        var groupTag = CreateLabel(TranslateGroup(timeline.Group, lang), 14, MutedCream);
        groupTag.VerticalAlignment = VerticalAlignment.Center;
        nameRow.AddChild(groupTag);

        // Right Control Group: [预览版本 ▾] + [应用此版本] (fixed widths so switching never shifts header!)
        var actionCol = new HBoxContainer { SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
        actionCol.AddThemeConstantOverride("separation", 8);
        stageHeader.AddChild(actionCol);

        var pickerLbl = CreateLabel(Loc("STM_SCREEN.PREVIEW_PICKER_LABEL", "预览:"), 14, MutedCream);
        pickerLbl.VerticalAlignment = VerticalAlignment.Center;
        actionCol.AddChild(pickerLbl);

        var versionPicker = CreateCompactOptionButton(132f);
        versionPicker.ClipText = true;
        versionPicker.AddItem($"v{LatestGameVersion}", 0);
        versionPicker.SetItemMetadata(0, RollbackRegistry.LatestVersionToken);
        int selectedPickerIdx = 0;

        for (int i = 0; i < timeline.Snapshots.Count; i++)
        {
            VersionSnapshot snap = timeline.Snapshots[i];
            int itemIdx = i + 1;
            versionPicker.AddItem($"v{snap.TargetVersion}", itemIdx);
            versionPicker.SetItemMetadata(itemIdx, snap.TargetVersion);
            if (string.Equals(previewToken, snap.TargetVersion, StringComparison.OrdinalIgnoreCase))
            {
                selectedPickerIdx = itemIdx;
            }
        }
        versionPicker.Select(selectedPickerIdx);
        versionPicker.ItemSelected += idx =>
        {
            _previewVersionToken = versionPicker.GetItemMetadata((int)idx).AsString();
            RebuildPreviewStage();
        };
        actionCol.AddChild(versionPicker);

        string previewVersionNumber = previewToken == RollbackRegistry.LatestVersionToken
            ? LatestGameVersion
            : previewToken;
        string applyText = isSameVersion
            ? Loc("STM_SCREEN.BTN_APPLIED", "✓ 已生效")
            : Loc("STM_SCREEN.BTN_APPLY_PREFIX", "应用 v") + previewVersionNumber;

        var applyBtn = CreateActionButton(applyText, isSameVersion ? PillBgNeutral : ApplyBtnBg);
        applyBtn.CustomMinimumSize = new Vector2(118f, 36f);
        applyBtn.ClipText = true;
        applyBtn.Disabled = isSameVersion || isIncompatible;
        if (isSameVersion)
        {
            applyBtn.AddThemeColorOverride("font_disabled_color", ActiveTeal);
            StyleButton(applyBtn, new Color(0.10f, 0.22f, 0.21f, 0.72f), new Color(ActiveTeal.R, ActiveTeal.G, ActiveTeal.B, 0.45f));
        }
        else
        {
            applyBtn.AddThemeColorOverride("font_color", Colors.White);
            StyleButton(applyBtn, ApplyBtnBg, ActiveTeal);
        }
        applyBtn.Pressed += () => ApplyEntityVersionChange(timeline, displayName, previewToken, lang);
        actionCol.AddChild(applyBtn);

        _stageBody.AddChild(new HSeparator { Modulate = SubtleLine });

        // --- Stage Visual Comparison Content (Left = Currently Active | Right = Preview Target) ---
        if (timeline.EntityId.StartsWith("CARD.", StringComparison.OrdinalIgnoreCase))
        {
            BuildCardComparisonStage(timeline, activeSnapshot, previewSnapshot, isSameVersion, lang);
        }
        else if (timeline.EntityId.StartsWith("RELIC.", StringComparison.OrdinalIgnoreCase))
        {
            BuildRelicComparisonStage(timeline, activeSnapshot, previewSnapshot, isSameVersion, lang);
        }
        else if (timeline.EntityId.StartsWith("MONSTER.", StringComparison.OrdinalIgnoreCase))
        {
            BuildMonsterComparisonStage(timeline, activeSnapshot, previewSnapshot, isSameVersion, lang);
        }
        else if (timeline.EntityId.StartsWith("EVENT.", StringComparison.OrdinalIgnoreCase))
        {
            BuildEventComparisonStage(timeline, activeSnapshot, previewSnapshot, isSameVersion, lang);
        }
        else
        {
            BuildFallbackComparisonStage(timeline, headerSnap, lang);
        }
    }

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

    private void BuildRelicComparisonStage(
        EntityTimeline timeline,
        VersionSnapshot? activeSnapshot,
        VersionSnapshot? previewSnapshot,
        bool isSameVersion,
        string lang)
    {
        RelicModel? activeRelic = PreviewOverrideScope.CreatePreviewRelic(timeline.EntityId, activeSnapshot, forceVanilla: activeSnapshot == null);
        RelicModel? previewRelic = PreviewOverrideScope.CreatePreviewRelic(timeline.EntityId, previewSnapshot, forceVanilla: previewSnapshot == null);

        if (activeRelic == null || previewRelic == null)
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

        var leftCol = new VBoxContainer
        {
            Alignment = BoxContainer.AlignmentMode.Center,
            CustomMinimumSize = new Vector2(tabletWidth, 0f)
        };
        leftCol.AddThemeConstantOverride("separation", 10);
        compareRow.AddChild(leftCol);
        leftCol.AddChild(CreateActiveSideCaption(activeSnapshot, lang));
        leftCol.AddChild(CreateNativeRelicTablet(activeRelic, relicScale));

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
        rightCol.AddChild(CreateNativeRelicTablet(previewRelic, relicScale));

        _stageBody.AddChild(CreatePatchHistoryPanel(timeline, lang));

        var tipLbl = CreateLabel(
            lang == "eng"
                ? "Left = Active · Right = Preview · Click Apply to switch"
                : "左侧为当前生效 · 右侧为预览 · 切换版本后点击「应用」立即生效",
            13,
            new Color(MutedCream.R, MutedCream.G, MutedCream.B, 0.72f));
        tipLbl.HorizontalAlignment = HorizontalAlignment.Center;
        _stageBody.AddChild(tipLbl);
    }

    private Control CreateNativeRelicTablet(RelicModel relic, float scale)
    {
        Vector2 slotSize = new Vector2(864f * scale, 864f * scale);
        var slot = new Control { CustomMinimumSize = slotSize };

        try
        {
            PackedScene? scene = PreloadManager.Cache.GetScene(InspectRelicScenePath) ?? ResourceLoader.Load<PackedScene>(InspectRelicScenePath);
            if (scene != null)
            {
                Node screen = scene.Instantiate(PackedScene.GenEditState.Disabled);
                Control? popup = screen.GetNodeOrNull<Control>("%Popup") ?? screen.GetNodeOrNull<Control>("Popup");
                if (popup != null)
                {
                    popup.GetParent()?.RemoveChild(popup);
                    screen.Free();

                    popup.SetAnchorsPreset(Control.LayoutPreset.TopLeft);
                    popup.Position = Vector2.Zero;
                    popup.Scale = Vector2.One * scale;
                    slot.AddChild(popup);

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
                        var uniqueMat = (ShaderMaterial)mat.Duplicate();
                        frame.Material = uniqueMat;
                        Vector3 hsv = GetRelicRarityFrameHsv(relic.Rarity);
                        uniqueMat.SetShaderParameter(ShaderParamH, hsv.X);
                        uniqueMat.SetShaderParameter(ShaderParamS, hsv.Y);
                        uniqueMat.SetShaderParameter(ShaderParamV, hsv.Z);
                    }
                    descLabel?.SetTextAutoSize(relic.DynamicDescription.GetFormattedText());
                    flavorLabel?.SetTextAutoSize(relic.Flavor.Exists() ? relic.Flavor.GetFormattedText() : string.Empty);

                    return slot;
                }

                screen.Free();
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"[{ModEntry.ModId}] Native Relic tablet preview failed for {relic.Id}, using styled fallback: {ex.Message}");
        }

        var fallbackPanel = new PanelContainer { CustomMinimumSize = slotSize };
        fallbackPanel.AddThemeStyleboxOverride("panel", CreateBoxStyle(new Color(0.11f, 0.16f, 0.21f, 0.92f), new Color(StsColors.gold.R, StsColors.gold.G, StsColors.gold.B, 0.45f), 1, 10, 18, 18));
        var box = new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        box.AddThemeConstantOverride("separation", 10);
        fallbackPanel.AddChild(box);

        var title = CreateLabel(relic.Title.GetFormattedText(), 22, StsColors.gold);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        box.AddChild(title);

        if (relic.BigIcon != null)
        {
            box.AddChild(new TextureRect
            {
                Texture = relic.BigIcon,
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
            Text = relic.DynamicDescription.GetFormattedText(),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        desc.AddThemeFontSizeOverride("normal_font_size", 16);
        desc.ApplyLocaleFontSubstitution(FontType.Regular, ThemeConstants.RichTextLabel.NormalFont);
        box.AddChild(desc);

        return fallbackPanel;
    }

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

        if (string.Equals(timeline.ClassName, "InfestedPrism", StringComparison.Ordinal))
        {
            allTrackedProps.Add("InfestedPrismTurn2Move");
            allTrackedProps.Add("InfestedPrismTurn4Move");
        }

        MonsterStatBundle activeStats = EvaluateMonsterStats(timeline.ClassName, activeSnapshot, allTrackedProps, lang);
        MonsterStatBundle previewStats = EvaluateMonsterStats(timeline.ClassName, previewSnapshot, allTrackedProps, lang);

        var scroll = new ScrollContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        };
        _stageBody.AddChild(scroll);

        var content = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        content.AddThemeConstantOverride("separation", 14);
        scroll.AddChild(content);

        // Live animated Bestiary monster showcase banner (same native NCreature pipeline as the Compendium)
        TryAddMonsterVisualShowcase(content, timeline, lang);

        // Two side-by-side Monster Dossier Cards: Left = Currently Active | Right = Preview Target
        var cardsRow = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        cardsRow.AddThemeConstantOverride("separation", 16);
        content.AddChild(cardsRow);

        var leftCol = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = Vector2.Zero
        };
        leftCol.AddThemeConstantOverride("separation", 8);
        cardsRow.AddChild(leftCol);
        leftCol.AddChild(CreateActiveSideCaption(activeSnapshot, lang));
        leftCol.AddChild(CreateMonsterDossierCard(timeline, activeStats, compareAgainst: null, allTrackedProps, hasHpChanges, isActiveSide: true, lang));

        var midArrow = new VBoxContainer
        {
            Alignment = BoxContainer.AlignmentMode.Center,
            CustomMinimumSize = new Vector2(44f, 0f)
        };
        var monArrow = CreateLabel(isSameVersion ? "=" : "➔", 26, isSameVersion ? MutedCream : StsColors.gold);
        monArrow.HorizontalAlignment = HorizontalAlignment.Center;
        midArrow.AddChild(monArrow);
        cardsRow.AddChild(midArrow);

        var rightCol = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = Vector2.Zero
        };
        rightCol.AddThemeConstantOverride("separation", 8);
        cardsRow.AddChild(rightCol);
        rightCol.AddChild(CreatePreviewSideCaption(previewSnapshot, isSameVersion, lang));
        rightCol.AddChild(CreateMonsterDossierCard(timeline, previewStats, compareAgainst: activeStats, allTrackedProps, hasHpChanges, isActiveSide: false, lang));

        // Unified Patch History Timeline Box (with unambiguous per-transition 5-tier badges!)
        content.AddChild(CreatePatchHistoryPanel(timeline, lang));

        var tipLbl = CreateLabel(
            lang == "eng"
                ? "Green = lower monster stat · Red = higher monster stat · Applies on next run"
                : "绿字 = 怪物数值降低 · 红字 = 怪物数值提高 · 下一局生效",
            13,
            new Color(MutedCream.R, MutedCream.G, MutedCream.B, 0.72f));
        tipLbl.HorizontalAlignment = HorizontalAlignment.Center;
        _stageBody.AddChild(tipLbl);
    }

    /// <summary>
    /// Renders the unified Patch History Timeline box used across Cards, Relics, Ancients, and Monsters.
    /// Every 5-tier impact badge sits right next to the exact <c>vOld ➔ vNew</c> transition it describes,
    /// eliminating ambiguity on multi-version entities.
    /// </summary>
    private static Control CreatePatchHistoryPanel(EntityTimeline timeline, string lang)
    {
        var historyPanel = new PanelContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = Vector2.Zero
        };
        historyPanel.AddThemeStyleboxOverride("panel", CreateBoxStyle(new Color(0.09f, 0.12f, 0.17f, 0.76f), SubtleLine, 1, 8, 16, 10));

        var histCol = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        histCol.AddThemeConstantOverride("separation", 5);
        historyPanel.AddChild(histCol);

        histCol.AddChild(CreateLabel(
            lang == "eng" ? "Change Log" : "改动记录",
            13,
            StsColors.gold));

        foreach (VersionSnapshot snap in timeline.Snapshots)
        {
            var lineRow = new HBoxContainer
            {
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                CustomMinimumSize = Vector2.Zero
            };
            lineRow.AddThemeConstantOverride("separation", 8);

            var verTag = CreateLabel($"v{snap.TargetVersion} ➔ v{snap.IntroducedInPatch}", 13, ActiveTeal);
            verTag.CustomMinimumSize = new Vector2(142f, 0f);
            verTag.VerticalAlignment = VerticalAlignment.Center;
            lineRow.AddChild(verTag);

            var badgeHolder = new HBoxContainer
            {
                CustomMinimumSize = new Vector2(60f, 0f)
            };
            AddDirectionBadges(badgeHolder, snap.Directions);
            lineRow.AddChild(badgeHolder);

            var desc = CreateLabel(snap.Entry.GetLocalizedSummary(lang), 13, SoftCream);
            desc.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            desc.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            desc.CustomMinimumSize = Vector2.Zero;
            lineRow.AddChild(desc);

            histCol.AddChild(lineRow);
        }

        return historyPanel;
    }

    private Control CreateMonsterDossierCard(
        EntityTimeline timeline,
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

        var card = new PanelContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        card.AddThemeStyleboxOverride("panel", CreateBoxStyle(new Color(0.08f, 0.10f, 0.15f, 0.86f), borderColor, 1, 10, 16, 14));

        var col = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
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

        col.AddChild(CreateDossierStatLine(lang == "eng" ? "Base HP" : "普通初始生命", baseHpText, baseHpColor, highlightHp));
        col.AddChild(CreateDossierStatLine(lang == "eng" ? "Ascension A8 HP" : "进阶 A8 生命", ascHpText, ascHpColor, highlightHp));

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
                string valueText = cur.CustomText ?? FormatBaseAndAsc(cur.BaseVal, cur.AscVal);

                Color valColor = SoftCream;
                if (compareAgainst != null && compareAgainst.Props.TryGetValue(propName, out var prev))
                {
                    if (cur.BaseVal != prev.BaseVal)
                    {
                        valColor = PickMonsterDiffColor(cur.BaseVal, prev.BaseVal, lowerIsBetterForPlayer: true);
                    }
                    else if (cur.AscVal != prev.AscVal)
                    {
                        valColor = PickMonsterDiffColor(cur.AscVal, prev.AscVal, lowerIsBetterForPlayer: true);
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
        var row = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        row.AddThemeConstantOverride("separation", 8);

        var lbl = CreateLabel(label, 14, highlight ? MutedCream : new Color(MutedCream.R, MutedCream.G, MutedCream.B, 0.65f));
        lbl.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        row.AddChild(lbl);

        var val = CreateLabel(value, 16, valueColor);
        val.HorizontalAlignment = HorizontalAlignment.Right;
        row.AddChild(val);

        return row;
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

            MonsterOverride? ov = snapshot?.Entry.RollbackTo.Monster;

            foreach (string propName in propNames)
            {
                // Special clarity for Axebot.RespawnMaxHpBonus: on initial spawn RespawnCount == 0,
                // so vanilla computes 0 * 10 = 0 even though each respawn actually adds +10 Max HP!
                if (string.Equals(propName, "RespawnMaxHpBonus", StringComparison.Ordinal))
                {
                    bool zeroed = ov?.IntProperties != null &&
                                  ov.IntProperties.TryGetValue("RespawnMaxHpBonus", out MonsterIntValue? spec) &&
                                  spec.Base == 0;
                    bundle.Props[propName] = zeroed
                        ? (0, 0, lang == "eng" ? "0 (Disabled)" : "0（复活不加血）")
                        : (10, 10, lang == "eng" ? "+10 / Respawn" : "每次复活 +10");
                    continue;
                }

                if (string.Equals(propName, "InfestedPrismTurn2Move", StringComparison.Ordinal))
                {
                    bool isHistorical111 = string.Equals(snapshot?.TargetVersion, "0.111.1", StringComparison.OrdinalIgnoreCase);
                    bundle.Props[propName] = isHistorical111
                        ? (null, null, lang == "eng" ? "Radiate 11(A9:13) + 11(13) Blk" : "辐射 11(A9:13)伤 + 11(13)格挡")
                        : (null, null, lang == "eng" ? "Jab 15(A9:17) dmg" : "刺击 15(A9:17)伤");
                    continue;
                }

                if (string.Equals(propName, "InfestedPrismTurn4Move", StringComparison.Ordinal))
                {
                    bool isHistorical111 = string.Equals(snapshot?.TargetVersion, "0.111.1", StringComparison.OrdinalIgnoreCase);
                    bundle.Props[propName] = isHistorical111
                        ? (null, null, lang == "eng" ? "Pulsate 8(10) + 20(22) Blk" : "脉动 8(10)伤 + 20(A8:22)格挡")
                        : (null, null, lang == "eng" ? "Pulsate 8(10) + 1 Vuln" : "脉动 8(10)伤 + 1 易伤");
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
    private static void TryAddMonsterVisualShowcase(VBoxContainer parent, EntityTimeline timeline, string lang)
    {
        if (string.IsNullOrWhiteSpace(timeline.ClassName))
        {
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

            var showcasePanel = new PanelContainer
            {
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(0f, 224f),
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

            const float canvasW = 380f;
            const float canvasH = 204f;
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
            Log.Warn($"[{ModEntry.ModId}] Could not render monster visual for {timeline.EntityId}: {ex.Message}");
        }
    }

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
        EventModel? activeEvent = PreviewOverrideScope.CreatePreviewEvent(
            timeline.EntityId, activeSnapshot, forceVanilla: activeSnapshot == null);
        EventModel? previewEvent = PreviewOverrideScope.CreatePreviewEvent(
            timeline.EntityId, previewSnapshot, forceVanilla: previewSnapshot == null);

        if (activeEvent == null || previewEvent == null)
        {
            BuildFallbackComparisonStage(timeline, previewSnapshot ?? activeSnapshot ?? timeline.Snapshots[0], lang);
            return;
        }

        List<EventOptionPreviewItem> activeOptions = EvaluateEventInitialOptions(activeEvent);
        List<EventOptionPreviewItem> previewOptions = EvaluateEventInitialOptions(previewEvent);

        var scroll = new ScrollContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        };
        _stageBody.AddChild(scroll);

        var content = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        content.AddThemeConstantOverride("separation", 14);
        scroll.AddChild(content);

        // Optional atmospheric Event Portrait + Initial Prompt Strip
        Control? banner = TryCreateEventHeaderBanner(activeEvent, timeline, lang);
        if (banner != null)
        {
            content.AddChild(banner);
        }

        // Side-by-side Event Option Cards: Left = Currently Active | Right = Preview Target
        var cardsRow = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        cardsRow.AddThemeConstantOverride("separation", 14);
        content.AddChild(cardsRow);

        var leftCol = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = Vector2.Zero
        };
        leftCol.AddThemeConstantOverride("separation", 8);
        cardsRow.AddChild(leftCol);
        leftCol.AddChild(CreateActiveSideCaption(activeSnapshot, lang));
        leftCol.AddChild(CreateEventOptionsCard(activeOptions, compareAgainst: null, isActiveSide: true, lang));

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
            CustomMinimumSize = Vector2.Zero
        };
        rightCol.AddThemeConstantOverride("separation", 8);
        cardsRow.AddChild(rightCol);
        rightCol.AddChild(CreatePreviewSideCaption(previewSnapshot, isSameVersion, lang));
        rightCol.AddChild(CreateEventOptionsCard(previewOptions, compareAgainst: activeOptions, isActiveSide: false, lang));

        content.AddChild(CreatePatchHistoryPanel(timeline, lang));

        var tipLbl = CreateLabel(
            lang == "eng"
                ? "Left = Active · Right = Preview · Highlighted options differ between versions · Applies on next run"
                : "左侧为当前生效 · 右侧为预览 · 高亮选项表示版本差异 · 下一局生效",
            13,
            new Color(MutedCream.R, MutedCream.G, MutedCream.B, 0.72f));
        tipLbl.HorizontalAlignment = HorizontalAlignment.Center;
        _stageBody.AddChild(tipLbl);
    }

    private static Control? TryCreateEventHeaderBanner(EventModel ev, EntityTimeline timeline, string lang)
    {
        string entryLower = ev.Id.Entry.ToLowerInvariant();
        string portraitPath = ImageHelper.GetImagePath($"events/{entryLower}.png");
        Texture2D? portraitTex = null;
        try
        {
            if (ResourceLoader.Exists(portraitPath))
            {
                portraitTex = PreloadManager.Cache.GetTexture2D(portraitPath) ?? ResourceLoader.Load<Texture2D>(portraitPath);
            }
        }
        catch
        {
            portraitTex = null;
        }

        string introText = string.Empty;
        try
        {
            using (PreviewOverrideScope.EnterPreviewContextFor(ev))
            {
                LocString intro = ev.InitialDescription;
                if (intro.Exists())
                {
                    ev.DynamicVars.AddTo(intro);
                    introText = intro.GetFormattedText().Replace("\n\n", "\n");
                }
            }
        }
        catch
        {
            introText = string.Empty;
        }

        if (portraitTex == null && string.IsNullOrWhiteSpace(introText))
        {
            return null;
        }

        var panel = new PanelContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        panel.AddThemeStyleboxOverride("panel", CreateBoxStyle(new Color(0.08f, 0.11f, 0.16f, 0.78f), SubtleLine, 1, 10, 16, 14));

        var row = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        row.AddThemeConstantOverride("separation", 18);
        panel.AddChild(row);

        if (portraitTex != null)
        {
            const float targetH = 210f;
            Vector2 texSize = portraitTex.GetSize();
            float targetW = texSize.Y > 1f
                ? Mathf.Clamp(targetH * (texSize.X / texSize.Y), 160f, 300f)
                : targetH;

            var thumbFrame = new PanelContainer
            {
                CustomMinimumSize = new Vector2(targetW, targetH),
                SizeFlagsVertical = Control.SizeFlags.ShrinkCenter
            };
            thumbFrame.AddThemeStyleboxOverride("panel", CreateBoxStyle(new Color(0.04f, 0.06f, 0.09f, 0.92f), new Color(StsColors.gold.R, StsColors.gold.G, StsColors.gold.B, 0.42f), 1, 10, 4, 4));
            thumbFrame.AddChild(new TextureRect
            {
                Texture = portraitTex,
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                SizeFlagsVertical = Control.SizeFlags.ExpandFill
            });
            row.AddChild(thumbFrame);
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
            lang == "eng" ? $"Event Scene · {groupName}" : $"事件场景 · {groupName}",
            13,
            StsColors.gold));

        if (!string.IsNullOrWhiteSpace(introText))
        {
            var introRich = CreateStsRichText(introText, 15, new Color(MutedCream.R, MutedCream.G, MutedCream.B, 0.92f));
            textCol.AddChild(introRich);
        }

        return panel;
    }

    private static List<EventOptionPreviewItem> EvaluateEventInitialOptions(EventModel ev)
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

                    string titleText = titleLoc.Exists() ? titleLoc.GetFormattedText() : optionId;
                    string descText = descLoc.Exists() ? descLoc.GetFormattedText() : string.Empty;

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

    private static Control CreateEventOptionsCard(
        List<EventOptionPreviewItem> options,
        List<EventOptionPreviewItem>? compareAgainst,
        bool isActiveSide,
        string lang)
    {
        Color borderColor = isActiveSide
            ? new Color(ActiveTeal.R, ActiveTeal.G, ActiveTeal.B, 0.42f)
            : new Color(StsColors.gold.R, StsColors.gold.G, StsColors.gold.B, 0.36f);

        var card = new PanelContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        card.AddThemeStyleboxOverride("panel", CreateBoxStyle(new Color(0.08f, 0.10f, 0.15f, 0.86f), borderColor, 1, 10, 14, 12));

        var col = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        col.AddThemeConstantOverride("separation", 8);
        card.AddChild(col);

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
            titleRow.AddChild(titleLbl);

            if (changed)
            {
                titleRow.AddChild(CreateLabel(lang == "eng" ? "Changed" : "有变动", 12, WarnGold));
            }

            if (!string.IsNullOrWhiteSpace(opt.Description))
            {
                optCol.AddChild(CreateStsRichText(opt.Description, 14, SoftCream));
            }

            col.AddChild(optPanel);
        }

        if (options.Count == 0)
        {
            col.AddChild(CreateLabel(lang == "eng" ? "(No initial options available)" : "（无可预览的初始选项）", 13, MutedCream));
        }

        return card;
    }

    private static Control CreateStsRichText(string bbcodeText, int fontSize, Color defaultColor)
    {
        try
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
            rich.AddThemeFontSizeOverride("normal_font_size", fontSize);
            rich.AddThemeColorOverride("default_color", defaultColor);
            rich.ApplyLocaleFontSubstitution(FontType.Regular, ThemeConstants.RichTextLabel.NormalFont);
            return rich;
        }
        catch
        {
            var fallback = new RichTextLabel
            {
                BbcodeEnabled = true,
                FitContent = true,
                ScrollActive = false,
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                MouseFilter = Control.MouseFilterEnum.Ignore,
                Text = bbcodeText
            };
            fallback.AddThemeFontSizeOverride("normal_font_size", fontSize);
            fallback.AddThemeColorOverride("default_color", defaultColor);
            fallback.ApplyLocaleFontSubstitution(FontType.Regular, ThemeConstants.RichTextLabel.NormalFont);
            return fallback;
        }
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

    private static Control CreateActiveSideCaption(VersionSnapshot? activeSnapshot, string lang)
    {
        bool isRolledBack = activeSnapshot != null;
        Color accent = isRolledBack ? ActiveTeal : StsColors.gold;
        string verText = isRolledBack
            ? $"v{activeSnapshot!.TargetVersion}"
            : $"v{LatestGameVersion}";

        var row = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        row.AddThemeConstantOverride("separation", 8);

        var badge = new PanelContainer();
        badge.AddThemeStyleboxOverride("panel", CreateBoxStyle(new Color(accent.R, accent.G, accent.B, 0.18f), accent, 1, 10, 8, 2));
        badge.AddChild(CreateLabel(lang == "eng" ? "ACTIVE" : "当前生效", 12, accent));
        row.AddChild(badge);

        row.AddChild(CreateLabel(verText, 16, accent));
        return row;
    }

    private static Control CreatePreviewSideCaption(VersionSnapshot? previewSnapshot, bool isSameVersion, string lang)
    {
        string verText = previewSnapshot != null
            ? $"v{previewSnapshot.TargetVersion}"
            : $"v{LatestGameVersion}";

        var row = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        row.AddThemeConstantOverride("separation", 8);

        var badge = new PanelContainer();
        Color badgeColor = isSameVersion ? MutedCream : StsColors.gold;
        badge.AddThemeStyleboxOverride("panel", CreateBoxStyle(new Color(badgeColor.R, badgeColor.G, badgeColor.B, 0.14f), badgeColor, 1, 10, 8, 2));
        badge.AddChild(CreateLabel(lang == "eng" ? "PREVIEW" : "预览", 12, badgeColor));
        row.AddChild(badge);

        row.AddChild(CreateLabel(verText, 16, SoftCream));
        return row;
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

    private static string FormatBaseAndAsc(int? baseVal, int? ascVal)
    {
        if (!baseVal.HasValue && !ascVal.HasValue) return "—";
        if (baseVal.HasValue && ascVal.HasValue && baseVal.Value != ascVal.Value)
        {
            return $"{baseVal.Value}  (A9: {ascVal.Value})";
        }
        return $"{baseVal ?? ascVal}";
    }

    private static string TranslateMonsterProperty(string propName, string lang)
    {
        if (MonsterPropertyLabels.TryGetValue(propName, out (string Zhs, string Eng) pair))
        {
            return lang == "eng" ? pair.Eng : pair.Zhs;
        }
        return propName;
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

    // =========================================================================
    // Presets, Co-op Share Codes, Filters & Helpers
    // =========================================================================

    private void ApplyPreset(Func<ProfileMutationStatus> action)
    {
        ProfileMutationStatus status = action();
        string lang = LocManager.Instance?.Language ?? "zhs";

        if (status == ProfileMutationStatus.BlockedByActiveRun)
        {
            ShowToast(lang == "eng" ? "Locked during an active run." : "对局进行中已锁定配置修改。");
            return;
        }

        // Refresh preview target for currently selected entity so Left/Right stay informative after preset switch
        if (!string.IsNullOrEmpty(_selectedEntityId))
        {
            EntityTimeline? tl = PatchOrchestrator.Instance.Registry.GetTimeline(_selectedEntityId);
            if (tl != null)
            {
                _previewVersionToken = PickDefaultPreviewToken(tl, PatchOrchestrator.Instance.Profiles.GetActiveSnapshot(tl.EntityId));
            }
        }

        RebuildEntryList(preserveScroll: true);
        RefreshHeaderSummary();
        int active = PatchOrchestrator.Instance.Profiles.ActiveRollbackCount;
        ShowToast(lang == "eng"
            ? $"Preset applied: {active} rollback(s) active."
            : $"已应用预设：当前共启用 {active} 项回调（进入图鉴或开新局即刻生效）");
    }

    private void OnCopyShareCode()
    {
        string code = PatchOrchestrator.Instance.Profiles.ExportShareCode();
        DisplayServer.ClipboardSet(code);
        string lang = LocManager.Instance?.Language ?? "zhs";
        ShowToast(lang == "eng"
            ? $"Copied co-op code (#{PatchOrchestrator.Instance.Profiles.Fingerprint}) to clipboard!"
            : $"已复制联机配置码（指纹 #{PatchOrchestrator.Instance.Profiles.Fingerprint}）到剪贴板！");
    }

    private void OnImportShareCodeFromClipboard()
    {
        string clip = DisplayServer.ClipboardGet() ?? string.Empty;
        string lang = LocManager.Instance?.Language ?? "zhs";
        ProfileMutationStatus status = PatchOrchestrator.Instance.Profiles.ImportShareCode(clip, out string? error);
        if (status == ProfileMutationStatus.Applied)
        {
            RebuildEntryList(preserveScroll: false);
            RefreshHeaderSummary();
            ShowToast(lang == "eng"
                ? $"Imported co-op code (#{PatchOrchestrator.Instance.Profiles.Fingerprint})!"
                : $"已导入联机配置（指纹 #{PatchOrchestrator.Instance.Profiles.Fingerprint}，共 {PatchOrchestrator.Instance.Profiles.ActiveRollbackCount} 项）！");
        }
        else
        {
            ShowToast(lang == "eng"
                ? $"Import failed: {error}"
                : $"导入失败（请先复制 STM1:... 联机码）：{error}");
        }
    }

    private void RefreshHeaderSummary()
    {
        ProfileManager profiles = PatchOrchestrator.Instance.Profiles;
        RollbackRegistry registry = PatchOrchestrator.Instance.Registry;
        string lang = LocManager.Instance?.Language ?? "zhs";
        _headerSummaryLabel.Text = lang == "eng"
            ? $"{profiles.ActiveRollbackCount} / {registry.TimelinesByEntity.Count} active · Co-op #{profiles.Fingerprint}"
            : $"已启用 {profiles.ActiveRollbackCount} / {registry.TimelinesByEntity.Count} 项回调 · 联机指纹 #{profiles.Fingerprint}";
    }

    private void ShowToast(string message)
    {
        _toastLabel.Text = message;
    }

    private void AddCategoryTab(HBoxContainer parent, CategoryFilter filter, string label)
    {
        var btn = new Button
        {
            Text = label,
            CustomMinimumSize = new Vector2(0f, 36f),
            MouseDefaultCursorShape = Control.CursorShape.PointingHand
        };
        btn.AddThemeFontSizeOverride("font_size", 16);
        btn.ApplyLocaleFontSubstitution(FontType.Regular, ThemeConstants.Label.Font);
        btn.Pressed += () =>
        {
            _categoryFilter = filter;
            UpdateCategoryTabVisuals();
            RebuildEntryList(preserveScroll: false);
        };
        _categoryButtons[filter] = btn;
        parent.AddChild(btn);
    }

    private void UpdateCategoryTabVisuals()
    {
        foreach (KeyValuePair<CategoryFilter, Button> kvp in _categoryButtons)
        {
            bool selected = kvp.Key == _categoryFilter;
            Button btn = kvp.Value;
            btn.AddThemeColorOverride("font_color", selected ? StsColors.gold : MutedCream);
            btn.AddThemeColorOverride("font_hover_color", StsColors.gold);

            var normal = new StyleBoxFlat
            {
                BgColor = selected ? new Color(StsColors.gold.R, StsColors.gold.G, StsColors.gold.B, 0.10f) : Colors.Transparent,
                BorderColor = selected ? StsColors.gold : Colors.Transparent,
                BorderWidthBottom = selected ? 3 : 0,
                ContentMarginLeft = 14,
                ContentMarginRight = 14,
                ContentMarginTop = 6,
                ContentMarginBottom = 6
            };
            var hover = new StyleBoxFlat
            {
                BgColor = new Color(1f, 1f, 1f, 0.06f),
                BorderColor = selected ? StsColors.gold : new Color(StsColors.gold.R, StsColors.gold.G, StsColors.gold.B, 0.45f),
                BorderWidthBottom = selected ? 3 : 2,
                ContentMarginLeft = 14,
                ContentMarginRight = 14,
                ContentMarginTop = 6,
                ContentMarginBottom = 6
            };

            btn.AddThemeStyleboxOverride("normal", normal);
            btn.AddThemeStyleboxOverride("hover", hover);
            btn.AddThemeStyleboxOverride("pressed", normal);
            btn.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
        }
    }

    private static bool MatchesCategory(EntityTimeline timeline, CategoryFilter filter)
    {
        return filter switch
        {
            CategoryFilter.All => true,
            CategoryFilter.Card => timeline.EntityKind == EntityKind.Card,
            CategoryFilter.Monster => timeline.EntityKind == EntityKind.Monster,
            CategoryFilter.Relic => timeline.EntityKind == EntityKind.Relic || timeline.EntityKind == EntityKind.Ancient,
            CategoryFilter.Ancient => timeline.EntityKind == EntityKind.Ancient ||
                                      string.Equals(timeline.Group, "Ancient", StringComparison.OrdinalIgnoreCase),
            CategoryFilter.Event => timeline.EntityKind == EntityKind.Event,
            _ => true
        };
    }

    private static bool MatchesPatchFilter(EntityTimeline timeline, string? patchVersion)
    {
        if (string.IsNullOrEmpty(patchVersion)) return true;
        return timeline.Snapshots.Any(s => string.Equals(s.IntroducedInPatch, patchVersion, StringComparison.OrdinalIgnoreCase));
    }

    private static bool MatchesDirectionFilter(EntityTimeline timeline, DirectionFilter filter, ProfileManager profiles)
    {
        return filter switch
        {
            DirectionFilter.All => true,
            DirectionFilter.PlayerNerf => timeline.Snapshots.Any(s => (s.Directions & ChangeDirection.PlayerNerf) != 0),
            DirectionFilter.MixedLeansNerf => timeline.Snapshots.Any(s => (s.Directions & ChangeDirection.MixedLeansNerf) != 0),
            DirectionFilter.MixedNeutral => timeline.Snapshots.Any(s => (s.Directions & ChangeDirection.MixedNeutral) != 0),
            DirectionFilter.MixedLeansBuff => timeline.Snapshots.Any(s => (s.Directions & ChangeDirection.MixedLeansBuff) != 0),
            DirectionFilter.PlayerBuff => timeline.Snapshots.Any(s => (s.Directions & ChangeDirection.PlayerBuff) != 0),
            DirectionFilter.ActiveOnly => profiles.GetActiveSnapshot(timeline.EntityId) != null,
            _ => true
        };
    }

    private static bool MatchesSearch(EntityTimeline timeline, string displayName, string query, string lang)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;
        if (displayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            timeline.ClassName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            timeline.Group.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            TranslateGroup(timeline.Group, lang).Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        return timeline.Snapshots.Any(s => s.Entry.GetLocalizedSummary(lang).Contains(query, StringComparison.OrdinalIgnoreCase));
    }

    private static string ResolveLocalizedEntityName(EntityTimeline timeline)
    {
        try
        {
            int dot = timeline.EntityId.IndexOf('.');
            if (dot > 0 && dot < timeline.EntityId.Length - 1)
            {
                string category = timeline.EntityId[..dot];
                string entry = timeline.EntityId[(dot + 1)..];
                (string table, string suffix) = category switch
                {
                    "CARD" => ("cards", ".title"),
                    "MONSTER" => ("monsters", ".name"),
                    "RELIC" => ("relics", ".title"),
                    "EVENT" => (timeline.EntityKind == EntityKind.Ancient ? "ancients" : "events", ".title"),
                    _ => (string.Empty, string.Empty)
                };

                if (!string.IsNullOrEmpty(table))
                {
                    var loc = new LocString(table, entry + suffix);
                    if (loc.Exists())
                    {
                        return loc.GetFormattedText();
                    }
                    if (category == "EVENT")
                    {
                        string altTable = table == "events" ? "ancients" : "events";
                        var altLoc = new LocString(altTable, entry + suffix);
                        if (altLoc.Exists())
                        {
                            return altLoc.GetFormattedText();
                        }
                    }
                }
            }
        }
        catch
        {
            // Fall through to ClassName.
        }

        return string.IsNullOrWhiteSpace(timeline.ClassName) ? timeline.EntityId : timeline.ClassName;
    }

    private static string ResolveViewUpgradesLabel(string lang)
    {
        try
        {
            var loc = new LocString("card_selection", "VIEW_UPGRADES");
            if (loc.Exists())
            {
                return loc.GetFormattedText();
            }
        }
        catch
        {
            // Fall through.
        }
        return lang == "eng" ? "View Upgrade" : "查看升级";
    }

    private static string TranslateGroup(string group, string lang)
    {
        // Always read character display names directly from the game's official characters.json localization table!
        string? charLocKey = group switch
        {
            "Fool" => "FOOL.title",
            "Ironclad" => "IRONCLAD.title",
            "Silent" => "SILENT.title",
            "Regent" => "REGENT.title",
            "Defect" => "DEFECT.title",
            "Necrobinder" => "NECROBINDER.title",
            _ => null
        };
        if (charLocKey != null)
        {
            try
            {
                var loc = new LocString("characters", charLocKey);
                if (loc.Exists())
                {
                    return loc.GetFormattedText();
                }
            }
            catch
            {
                // Fall back to static map below.
            }
        }

        if (string.Equals(group, "Ancient", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var loc = new LocString("gameplay_ui", "CARD_RARITY.ANCIENT");
                if (loc.Exists())
                {
                    return loc.GetFormattedText();
                }
            }
            catch
            {
                // Fall back below.
            }
        }

        if (lang == "eng") return group;
        return group switch
        {
            "Fool" => "愚者",
            "Ironclad" => "铁甲战士",
            "Silent" => "静默猎手",
            "Regent" => "储君",
            "Defect" => "故障机器人",
            "Necrobinder" => "亡灵契约师",
            "Colorless" => "无色",
            "Ancient" => "先古",
            "Event" => "事件",
            "Act1" => "第一幕",
            "Act2" => "第二幕",
            "Act3" => "第三幕",
            _ => group
        };
    }

    private static void AddDirectionBadges(HBoxContainer parent, ChangeDirection mask)
    {
        AddDirectionBadgeIfPresent(parent, mask, ChangeDirection.PlayerNerf, Loc("STM_SCREEN.BADGE_NERF", "不利"), BadgeNerfColor);
        AddDirectionBadgeIfPresent(parent, mask, ChangeDirection.MixedLeansNerf, Loc("STM_SCREEN.BADGE_MIXED_NERF", "较不利"), BadgeLeansNerfColor);
        AddDirectionBadgeIfPresent(parent, mask, ChangeDirection.MixedNeutral, Loc("STM_SCREEN.BADGE_MIXED_NEUTRAL", "中性"), BadgeNeutralColor);
        AddDirectionBadgeIfPresent(parent, mask, ChangeDirection.MixedLeansBuff, Loc("STM_SCREEN.BADGE_MIXED_BUFF", "较有利"), BadgeLeansBuffColor);
        AddDirectionBadgeIfPresent(parent, mask, ChangeDirection.PlayerBuff, Loc("STM_SCREEN.BADGE_BUFF", "有利"), BadgeBuffColor);
    }

    private static void AddDirectionBadgeIfPresent(HBoxContainer parent, ChangeDirection mask, ChangeDirection flag, string text, Color color)
    {
        if ((mask & flag) == 0) return;
        var lbl = CreateLabel($"[{text}]", 12, color);
        lbl.VerticalAlignment = VerticalAlignment.Center;
        lbl.MouseFilter = Control.MouseFilterEnum.Ignore;
        parent.AddChild(lbl);
    }

    private void SetMainMenuChromeVisible(bool visible)
    {
        Control? buttons = _mainMenu.GetNodeOrNull<Control>("MainMenuTextButtons");
        if (buttons != null) buttons.Visible = visible;

        Control? patchNotes = _mainMenu.GetNodeOrNull<Control>("%PatchNotesButton");
        if (patchNotes != null) patchNotes.Visible = visible;

        Control? profileButton = _mainMenu.GetNodeOrNull<Control>("%ChangeProfileButton");
        if (profileButton != null) profileButton.Visible = visible;
    }

    private static NBackButton? TryInstantiateFreshNativeBackButton()
    {
        try
        {
            PackedScene? scene = PreloadManager.Cache.GetScene(BackButtonScenePath) ?? ResourceLoader.Load<PackedScene>(BackButtonScenePath);
            if (scene != null)
            {
                NBackButton button = scene.Instantiate<NBackButton>(PackedScene.GenEditState.Disabled);
                button.Name = "BackButton";
                return button;
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"[{ModEntry.ModId}] Failed to instantiate fresh native NBackButton: {ex.Message}");
        }

        return null;
    }

    private static NTickbox? TryInstantiateOfficialUpgradeTickbox(string labelText)
    {
        try
        {
            PackedScene? scene = PreloadManager.Cache.GetScene(InspectCardScenePath) ?? ResourceLoader.Load<PackedScene>(InspectCardScenePath);
            if (scene != null)
            {
                Node screen = scene.Instantiate(PackedScene.GenEditState.Disabled);
                NTickbox? upgrade = screen.GetNodeOrNull<NTickbox>("%Upgrade") ?? screen.GetNodeOrNull<NTickbox>("Upgrade");
                if (upgrade != null)
                {
                    upgrade.GetParent()?.RemoveChild(upgrade);
                    screen.Free();

                    AssignOwnerRecursive(upgrade, upgrade);

                    upgrade.SetAnchorsPreset(Control.LayoutPreset.TopLeft);
                    upgrade.Position = Vector2.Zero;
                    upgrade.Scale = Vector2.One;

                    Control? hotkeyIcon = upgrade.GetNodeOrNull<Control>("HotkeyIcon");
                    if (hotkeyIcon != null)
                    {
                        hotkeyIcon.Visible = false;
                    }

                    MegaLabel? showLbl = upgrade.GetNodeOrNull<MegaLabel>("ShowUpgradeLabel");
                    if (showLbl != null)
                    {
                        showLbl.SetTextAutoSize(labelText);
                    }

                    return upgrade;
                }

                screen.Free();
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"[{ModEntry.ModId}] Failed to detach official Upgrade NTickbox from InspectCardScreen: {ex.Message}");
        }

        return null;
    }

    private static void AssignOwnerRecursive(Node node, Node newOwner)
    {
        foreach (Node child in node.GetChildren())
        {
            bool wasUnique = child.UniqueNameInOwner;
            child.Owner = newOwner;
            if (wasUnique)
            {
                child.UniqueNameInOwner = false;
                child.UniqueNameInOwner = true;
            }
            AssignOwnerRecursive(child, newOwner);
        }
    }

    private static StyleBoxFlat CreateRowStyle(bool isSelected, bool isActive, bool isIncompatible)
    {
        Color bg = (isSelected, isActive) switch
        {
            (true, true) => RowBgActiveSelected,
            (true, false) => RowBgSelected,
            (false, true) => RowBgActive,
            _ => RowBgNormal
        };

        Color leftAccent = isIncompatible
            ? WarnGold
            : (isActive ? ActiveTeal : (isSelected ? StsColors.gold : new Color(1f, 1f, 1f, 0.08f)));

        Color subtleEdge = isSelected
            ? new Color(StsColors.gold.R, StsColors.gold.G, StsColors.gold.B, 0.45f)
            : new Color(1f, 1f, 1f, 0.05f);

        return new StyleBoxFlat
        {
            BgColor = bg,
            BorderColor = leftAccent,
            BorderWidthLeft = (isActive || isSelected || isIncompatible) ? 4 : 2,
            BorderWidthTop = 1,
            BorderWidthRight = 1,
            BorderWidthBottom = 1,
            CornerRadiusTopLeft = 6,
            CornerRadiusTopRight = 6,
            CornerRadiusBottomLeft = 6,
            CornerRadiusBottomRight = 6,
            ContentMarginLeft = 14,
            ContentMarginRight = 12,
            ContentMarginTop = 9,
            ContentMarginBottom = 9,
            ShadowColor = isSelected ? subtleEdge : Colors.Transparent,
            ShadowSize = isSelected ? 2 : 0
        };
    }

    private static Label CreateLabel(string text, int fontSize, Color color)
    {
        var label = new Label { Text = text };
        label.AddThemeFontSizeOverride("font_size", fontSize);
        label.AddThemeColorOverride("font_color", color);
        label.ApplyLocaleFontSubstitution(FontType.Regular, ThemeConstants.Label.Font);
        return label;
    }

    private static Button CreateActionButton(string text, Color bgColor)
    {
        var btn = new Button
        {
            Text = text,
            CustomMinimumSize = new Vector2(0f, 34f),
            MouseDefaultCursorShape = Control.CursorShape.PointingHand
        };
        btn.AddThemeFontSizeOverride("font_size", 14);
        btn.AddThemeColorOverride("font_color", SoftCream);
        btn.AddThemeColorOverride("font_hover_color", StsColors.gold);
        btn.ApplyLocaleFontSubstitution(FontType.Regular, ThemeConstants.Label.Font);
        StyleButton(btn, bgColor, PillBorderNeutral);
        return btn;
    }

    private static MenuButton CreateCompactMenuButton(string text, Color bgColor, Color borderColor)
    {
        var btn = new MenuButton
        {
            Text = text,
            Flat = false,
            CustomMinimumSize = new Vector2(118f, 36f),
            MouseDefaultCursorShape = Control.CursorShape.PointingHand
        };
        btn.AddThemeFontSizeOverride("font_size", 15);
        btn.AddThemeColorOverride("font_color", SoftCream);
        btn.AddThemeColorOverride("font_hover_color", StsColors.gold);
        btn.ApplyLocaleFontSubstitution(FontType.Regular, ThemeConstants.Label.Font);
        StyleButton(btn, bgColor, borderColor);
        return btn;
    }

    private static OptionButton CreateCompactOptionButton(float minWidth)
    {
        var opt = new OptionButton
        {
            CustomMinimumSize = new Vector2(minWidth, 36f),
            MouseDefaultCursorShape = Control.CursorShape.PointingHand
        };
        opt.AddThemeFontSizeOverride("font_size", 14);
        opt.AddThemeColorOverride("font_color", SoftCream);
        opt.AddThemeColorOverride("font_hover_color", StsColors.gold);
        opt.ApplyLocaleFontSubstitution(FontType.Regular, ThemeConstants.Label.Font);
        StyleButton(opt, PillBgNeutral, PillBorderNeutral);
        return opt;
    }

    private static void StyleButton(Button btn, Color bgColor, Color borderColor)
    {
        btn.AddThemeStyleboxOverride("normal", CreateBoxStyle(bgColor, borderColor, 1, 6, 12, 5));
        btn.AddThemeStyleboxOverride("hover", CreateBoxStyle(bgColor.Lightened(0.14f), StsColors.gold, 1, 6, 12, 5));
        btn.AddThemeStyleboxOverride("pressed", CreateBoxStyle(bgColor.Darkened(0.14f), StsColors.gold, 1, 6, 12, 5));
        btn.AddThemeStyleboxOverride("disabled", CreateBoxStyle(bgColor, borderColor, 1, 6, 12, 5));
        btn.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
    }

    private static StyleBoxFlat CreateBoxStyle(Color bg, Color border, int borderWidth, int radius, int padX, int padY)
    {
        return new StyleBoxFlat
        {
            BgColor = bg,
            BorderColor = border,
            BorderWidthLeft = borderWidth,
            BorderWidthTop = borderWidth,
            BorderWidthRight = borderWidth,
            BorderWidthBottom = borderWidth,
            CornerRadiusTopLeft = radius,
            CornerRadiusTopRight = radius,
            CornerRadiusBottomLeft = radius,
            CornerRadiusBottomRight = radius,
            ContentMarginLeft = padX,
            ContentMarginRight = padX,
            ContentMarginTop = padY,
            ContentMarginBottom = padY
        };
    }

    private static string Loc(string key, string fallback)
    {
        try
        {
            var loc = new LocString("main_menu_ui", key);
            if (loc.Exists())
            {
                return loc.GetFormattedText();
            }
        }
        catch
        {
            // Ignore when running outside LocManager.
        }
        return fallback;
    }
}
