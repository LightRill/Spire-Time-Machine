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
public sealed partial class TimeMachineScreenController
{
    private const string ScreenNodeName = "SpireTimeMachineScreen";
    private static string LatestGameVersion => PatchOrchestrator.Instance.VersionReport.DisplayVersion;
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
        ["ScreamDamage"] = ("尖叫伤害", "Scream Damage"),
        ["KillshotDamage"] = ("致命射击伤害", "Killshot Damage"),
        ["SlipperyAmt"] = ("滑溜层数", "Slippery Stacks"),
        ["DismemberDamage"] = ("肢解伤害", "Dismember Damage"),
        ["SiphonHeal"] = ("虹吸回复生命", "Siphon Heal"),
        ["InertiaStrengthGain"] = ("惯性获得力量", "Inertia Strength"),
        ["JabDamage"] = ("刺击伤害", "Jab Damage"),
        ["WhirlwindDamage"] = ("旋风单段伤害", "Whirlwind Hit Damage"),
        ["AdaptStrengthGain"] = ("适应获得力量", "Adapt Strength"),
        ["ChargeUpStrengthGain"] = ("蓄力获得力量", "Charge Up Strength"),
        ["CrashDamage"] = ("猛撞伤害", "Crash Damage"),
        ["HissStrengthGain"] = ("嘶鸣获得力量", "Hiss Strength"),
        ["SeaKickDamage"] = ("海踢伤害", "Sea Kick Damage"),
        ["SlashDamage"] = ("斩击伤害", "Slash Damage"),
        ["SliceBlock"] = ("切击格挡", "Slice Block"),
        ["SliceDamage"] = ("切击伤害", "Slice Damage"),
        ["SwoopDamage"] = ("俯冲伤害", "Swoop Damage"),
        ["AxebotEncounterMode"] = ("遭遇形态与 AI", "Encounter & AI"),
        ["InfestedPrismVitalSpark"] = ("活力火花机制", "Vital Spark"),
        ["InfestedPrismTurn2Move"] = ("第 2 回合招式", "Turn 2 Move"),
        ["InfestedPrismTurn4Move"] = ("第 4 回合招式", "Turn 4 Move"),
        ["SkulkingColonyHardenedShell"] = ("硬化外壳上限", "Hardened Shell Cap"),
        ["SkulkingColonyMoves"] = ("招式循环", "Move Cycle"),
        ["HauntedShipMoves"] = ("招式模式", "Move Pattern"),
        ["PunchConstructMoves"] = ("出招顺序与负面", "Cycle & Debuff"),
        ["FossilStalkerSuck"] = ("多人吮吸力量", "Multiplayer Suck"),
        ["CrabRageStrength"] = ("蟹怒力量增益", "Crab Rage Strength"),
        ["DecimillipedeSegmentHp"] = ("全 3 节生命同步", "All 3 Segments HP"),
        ["LivingFogBloat"] = ("膨胀召唤数量", "Bloat Gas Bombs"),
        ["TerrorEelVigor"] = ("痛打活力层数", "Thrash Vigor"),
        ["TestSubjectPhase2"] = ("二阶段招式循环", "Phase 2 Cycle"),
        ["TheForgottenDread"] = ("恐惧伤害公式", "Dread Formula"),
        ["AeonglassBossIdentity"] = ("第三幕 Boss 形态", "Act 3 Boss Form"),
        ["AeonglassBossMechanics"] = ("核心机制", "Core Mechanics"),
        ["AeonglassBossMoves"] = ("招式与循环", "Move Cycle"),
        ["AeonglassDreadNote"] = ("适用模式", "Mode Scope"),
        ["SeapunkEncounter"] = ("钙化邪教徒搭档", "Calcified Cultist Pair"),
        ["TunnelerEncounter"] = ("常规遭遇搭档", "Encounter Partner")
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
    private readonly PanelContainer _versionNoticeBanner;
    private readonly Label _versionNoticeLabel;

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

        // Optional non-blocking future-version / compatibility warning strip (hidden when fully compatible)
        _versionNoticeBanner = new PanelContainer
        {
            Visible = false,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        _versionNoticeBanner.AddThemeStyleboxOverride(
            "panel",
            CreateBoxStyle(new Color(0.22f, 0.17f, 0.08f, 0.88f), new Color(WarnGold.R, WarnGold.G, WarnGold.B, 0.65f), 1, 6, 14, 6));
        _versionNoticeLabel = CreateLabel(string.Empty, 13, WarnGold);
        _versionNoticeLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _versionNoticeBanner.AddChild(_versionNoticeLabel);
        mainLayout.AddChild(_versionNoticeBanner);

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
        CloseOverlayModal();
        RebuildPresetMenu();
        PopulatePatchFilterOptions();
        PopulateDirectionFilterOptions();
        UpdateCategoryTabVisuals();
        RefreshHeaderSummary();
        RefreshVersionNoticeBanner();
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
        CloseOverlayModal();
        NHoverTipSet.Clear();
        if (_backButton != null && GodotObject.IsInstanceValid(_backButton))
        {
            _backButton.Disable();
        }

        _root.Visible = false;
        _mainMenu.DisableBackstop();
        SetMainMenuChromeVisible(true);
    }

    private void PopulatePatchFilterOptions()
    {
        _patchFilter.Clear();
        _patchFilter.AddItem(Loc("STM_SCREEN.ALL_PATCHES", "全部版本"), 0);
        int idx = 1;
        var seenVersions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (PatchFile pf in PatchOrchestrator.Instance.Registry.PatchFiles)
        {
            if (!seenVersions.Add(pf.PatchVersion))
            {
                continue;
            }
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

        // Plan C decluttered left catalog row: pure entity name + group on the left,
        // clean current-active status pill on the right. Five-tier impact badges now live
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

        if (timeline.Snapshots.Any(s => s.Tier == RollbackTier.LegacyRemoved))
        {
            var legacyPill = new PanelContainer { SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
            legacyPill.AddThemeStyleboxOverride(
                "panel",
                CreateBoxStyle(new Color(BadgeLegacyColor.R, BadgeLegacyColor.G, BadgeLegacyColor.B, 0.18f), BadgeLegacyColor, 1, 8, 8, 2));
            legacyPill.AddChild(CreateLabel(Loc("STM_SCREEN.BADGE_LEGACY", "经典还原"), 12, BadgeLegacyColor));
            nameRow.AddChild(legacyPill);
        }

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
        bool isLockedByRun = profiles.IsLockedByActiveRun;
        string applyText = isLockedByRun
            ? Loc("STM_SCREEN.LOCKED_IN_RUN", "对局中已锁定")
            : isSameVersion
                ? Loc("STM_SCREEN.BTN_APPLIED", "✓ 已生效")
                : Loc("STM_SCREEN.BTN_APPLY_PREFIX", "应用 v") + previewVersionNumber;

        var applyBtn = CreateActionButton(applyText, (isSameVersion || isLockedByRun) ? PillBgNeutral : ApplyBtnBg);
        applyBtn.CustomMinimumSize = new Vector2(118f, 36f);
        applyBtn.ClipText = true;
        applyBtn.Disabled = isSameVersion || isIncompatible || isLockedByRun;
        if (isLockedByRun)
        {
            applyBtn.AddThemeColorOverride("font_disabled_color", WarnGold);
            StyleButton(applyBtn, new Color(0.18f, 0.15f, 0.10f, 0.78f), new Color(WarnGold.R, WarnGold.G, WarnGold.B, 0.55f));
        }
        else if (isSameVersion)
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


    // =========================================================================
    // Header Summary, Filters & Shared UI Helpers
    // =========================================================================

    private void RefreshHeaderSummary()
    {
        ProfileManager profiles = PatchOrchestrator.Instance.Profiles;
        RollbackRegistry registry = PatchOrchestrator.Instance.Registry;
        string lang = LocManager.Instance?.Language ?? "zhs";
        string lockSuffix = profiles.IsLockedByActiveRun
            ? (lang == "eng" ? " · 🔒 Read-Only (In Run)" : " · 🔒 对局中只读")
            : string.Empty;
        _headerSummaryLabel.AddThemeColorOverride("font_color", profiles.IsLockedByActiveRun ? WarnGold : MutedCream);
        _headerSummaryLabel.Text = (lang == "eng"
            ? $"{profiles.ActiveRollbackCount} / {registry.TimelinesByEntity.Count} active · Co-op #{profiles.Fingerprint}"
            : $"已启用 {profiles.ActiveRollbackCount} / {registry.TimelinesByEntity.Count} 项回调 · 联机指纹 #{profiles.Fingerprint}") + lockSuffix;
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
        string lang = LocManager.Instance?.Language ?? "zhs";
        string baseName = string.IsNullOrWhiteSpace(timeline.ClassName) ? timeline.EntityId : timeline.ClassName;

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
                    using (PreviewOverrideScope.EnterVanillaBypass())
                    {
                        var loc = new LocString(table, entry + suffix);
                        if (loc.Exists())
                        {
                            baseName = loc.GetFormattedText();
                        }
                        else if (category == "EVENT")
                        {
                            string altTable = table == "events" ? "ancients" : "events";
                            var altLoc = new LocString(altTable, entry + suffix);
                            if (altLoc.Exists())
                            {
                                baseName = altLoc.GetFormattedText();
                            }
                        }
                    }
                }
            }
        }
        catch
        {
            // Fall through to ClassName.
        }

        string? historicalAlias = ResolveHistoricalAliasTitle(timeline, baseName, lang);
        return string.IsNullOrEmpty(historicalAlias)
            ? baseName
            : $"{baseName} / {historicalAlias}";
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
