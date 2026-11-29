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

    internal enum CategoryFilter { All, Card, Monster, Relic, Ancient, Event, Mechanics }
    internal enum DirectionFilter { All, PlayerNerf, MixedLeansNerf, MixedNeutral, MixedLeansBuff, PlayerBuff, AddedContent, ActiveOnly }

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
        ["ExoskeletonHardToKill"] = ("难以杀灭", "Hard to Kill"),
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
        public Label NameLabel { get; init; } = null!;
        public PanelContainer BadgePanel { get; init; } = null!;
        public Label BadgeLabel { get; init; } = null!;
        public bool IsActive { get; set; }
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
    private readonly VBoxContainer _mainLayout;
    private readonly Godot.Timer _searchTimer;
    private readonly NBackButton? _backButton;

    private readonly ScrollContainer _listScroll;
    private readonly VBoxContainer _listContainer;
    private readonly HBoxContainer _stageHeader;
    private readonly HSeparator _stageHeaderSeparator;
    private readonly Label _stageEntityNameLabel;
    private readonly Label _stageGroupTagLabel;
    private readonly Label _stagePickerLabel;
    private readonly OptionButton _stageVersionPicker;
    private readonly Button _stageApplyButton;
    private readonly VBoxContainer _stageBody;
    private readonly UiAsyncAssetLoader _assetLoader;
    private readonly Label _titleLabel;
    private readonly Label _headerSummaryLabel;
    private readonly Label _toastLabel;
    private string _toastMessage = string.Empty;
    private readonly LineEdit _searchEdit;
    private readonly OptionButton _patchFilter;
    private readonly OptionButton _directionFilterPicker;
    private readonly MenuButton _presetMenuButton;
    private readonly MenuButton _shareMenuButton;
    private readonly PanelContainer _versionNoticeBanner;
    private readonly Label _versionNoticeLabel;
    private string _builtLanguage;

    private readonly Dictionary<CategoryFilter, Button> _categoryButtons = new();
    private readonly Dictionary<string, RowHandle> _rowHandles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(bool Selected, bool Active, bool Incompatible), StyleBoxFlat> _rowStyles = new();
    private readonly Dictionary<(bool Active, bool Disabled), StyleBoxFlat> _badgeStyles = new();

    private CategoryFilter _categoryFilter = CategoryFilter.All;
    private DirectionFilter _directionFilter = DirectionFilter.All;
    private string? _selectedPatchVersion;
    private string _searchQuery = string.Empty;

    private string? _selectedEntityId;
    /// <summary>Version token shown in the Right preview slot ("latest" or e.g. "0.113.0").</summary>
    private string? _previewVersionToken;
    private bool _showUpgradedPreview;

    // Reusable stage visuals preserved across preview switches to avoid main-thread scene/Spine re-instantiation hitches.
    private int _stageRevision;
    private bool _suppressVersionPickerEvent;
    private string? _stagePickerEntityId;
    private string? _stagePickerLang;
    private EntityTimeline? _stageApplyTimeline;
    private string _stageApplyDisplayName = string.Empty;
    private string _stageApplyTargetToken = RollbackRegistry.LatestVersionToken;
    private string _stageApplyLang = "zhs";

    private string? _cachedMonsterShowcaseEntityId;
    private string? _cachedMonsterShowcaseLanguage;
    private PanelContainer? _cachedMonsterShowcasePanel;
    private Action? _resumeMonsterShowcaseLoad;
    private PanelContainer? _cachedDoormaker1032Panel;
    private PanelContainer? _cachedDoormaker0991Panel;
    private NTickbox? _cachedUpgradeTickbox;
    private bool _suppressUpgradeToggleEvent;
    private Control? _cachedRelicPopupLeft;
    private Control? _cachedRelicPopupRight;

    private static string? _cachedFontLang;
    private static bool _cachedFontTestMode;
    private static Font? _cachedRegularLocaleFont;
    private static string? _localizedNameCacheLang;
    private static readonly Dictionary<string, string> LocalizedEntityNameCache = new(StringComparer.OrdinalIgnoreCase);

    private static TimeMachineScreenController? _activeInstance;

    private TimeMachineScreenController(NMainMenu mainMenu)
    {
        _mainMenu = mainMenu;
        _builtLanguage = GetCurrentLanguage();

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

        _mainLayout = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill
        };
        var mainLayout = _mainLayout;
        mainLayout.AddThemeConstantOverride("separation", 10);
        outerMargin.AddChild(mainLayout);

        // --- Row 1: Streamlined Borderless Header ---
        var headerRow = new HBoxContainer();
        headerRow.AddThemeConstantOverride("separation", 16);
        mainLayout.AddChild(headerRow);

        var titleGroup = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        titleGroup.AddThemeConstantOverride("separation", 16);
        headerRow.AddChild(titleGroup);

        _titleLabel = CreateLabel(Loc("STM_SCREEN.TITLE_SHORT", "尖塔时光机"), 32, StsColors.gold);
        _titleLabel.VerticalAlignment = VerticalAlignment.Center;
        titleGroup.AddChild(_titleLabel);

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
        AddCategoryTab(tabBar, CategoryFilter.Mechanics, Loc("STM_SCREEN.TAB_MECHANICS", "机制"));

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
        ApplyCachedLocaleFont(_searchEdit);
        _searchEdit.AddThemeStyleboxOverride("normal", CreateBoxStyle(new Color(0.08f, 0.11f, 0.16f, 0.72f), PillBorderNeutral, 1, 6, 12, 4));
        _searchEdit.AddThemeStyleboxOverride("focus", CreateBoxStyle(new Color(0.11f, 0.15f, 0.22f, 0.88f), StsColors.gold, 1, 6, 12, 4));
        _searchTimer = new Godot.Timer { WaitTime = 0.12, OneShot = true, IgnoreTimeScale = true };
        _root.AddChild(_searchTimer);
        _searchTimer.Timeout += () =>
        {
            if (!_root.IsVisibleInTree()) return;
            _searchQuery = _searchEdit.Text.Trim();
            RebuildEntryList(preserveScroll: false);
        };
        _searchEdit.TextChanged += _ => _searchTimer.Start();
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

        var stageRoot = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = Vector2.Zero
        };
        stageRoot.AddThemeConstantOverride("separation", 12);
        stagePanel.AddChild(stageRoot);

        // Persistent Stage Header kept outside _stageBody so changing preview versions NEVER destroys/recreates
        // the OptionButton + PopupMenu while closing, eliminating dropdown teardown hitches.
        _stageHeader = new HBoxContainer
        {
            Visible = false,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = Vector2.Zero
        };
        _stageHeader.AddThemeConstantOverride("separation", 12);
        stageRoot.AddChild(_stageHeader);

        var nameRow = new HBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = Vector2.Zero,
            ClipContents = true
        };
        nameRow.AddThemeConstantOverride("separation", 10);
        _stageHeader.AddChild(nameRow);

        _stageEntityNameLabel = CreateLabel(string.Empty, 26, StsColors.gold);
        _stageEntityNameLabel.VerticalAlignment = VerticalAlignment.Center;
        nameRow.AddChild(_stageEntityNameLabel);

        _stageGroupTagLabel = CreateLabel(string.Empty, 14, MutedCream);
        _stageGroupTagLabel.VerticalAlignment = VerticalAlignment.Center;
        nameRow.AddChild(_stageGroupTagLabel);

        var actionCol = new HBoxContainer { SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
        actionCol.AddThemeConstantOverride("separation", 8);
        _stageHeader.AddChild(actionCol);

        _stagePickerLabel = CreateLabel(Loc("STM_SCREEN.PREVIEW_PICKER_LABEL", "预览:"), 14, MutedCream);
        _stagePickerLabel.VerticalAlignment = VerticalAlignment.Center;
        actionCol.AddChild(_stagePickerLabel);

        _stageVersionPicker = CreateCompactOptionButton(156f);
        _stageVersionPicker.ClipText = true;
        _stageVersionPicker.ItemSelected += idx =>
        {
            if (_suppressVersionPickerEvent)
            {
                return;
            }

            _previewVersionToken = _stageVersionPicker.GetItemMetadata((int)idx).AsString();
            Callable.From(RebuildPreviewStage).CallDeferred();
        };
        actionCol.AddChild(_stageVersionPicker);

        _stageApplyButton = CreateActionButton(string.Empty, ApplyBtnBg);
        _stageApplyButton.CustomMinimumSize = new Vector2(124f, 36f);
        _stageApplyButton.ClipText = true;
        _stageApplyButton.Pressed += () =>
        {
            if (_stageApplyTimeline != null)
            {
                ApplyEntityVersionChange(_stageApplyTimeline, _stageApplyDisplayName, _stageApplyTargetToken, _stageApplyLang);
            }
        };
        actionCol.AddChild(_stageApplyButton);

        _stageHeaderSeparator = new HSeparator { Visible = false, Modulate = SubtleLine };
        stageRoot.AddChild(_stageHeaderSeparator);

        _stageBody = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = Vector2.Zero
        };
        _stageBody.AddThemeConstantOverride("separation", 12);
        stageRoot.AddChild(_stageBody);

        _assetLoader = new UiAsyncAssetLoader(_root);

        _toastLabel = CreateLabel(string.Empty, 14, ActiveTeal);
        _toastLabel.HorizontalAlignment = HorizontalAlignment.Right;
        _toastLabel.CustomMinimumSize = new Vector2(0f, 22f);
        mainLayout.AddChild(_toastLabel);

        _backButton = TryInstantiateFreshNativeBackButton();
        if (_backButton != null)
        {
            _root.AddChild(_backButton);
            _backButton.Connect(NClickableControl.SignalName.Released, Callable.From<NButton>(_ => Back()));
            _backButton.Disable();
        }
        else
        {
            var fallback = CreateActionButton("返回 / Back", new Color(0.45f, 0.16f, 0.16f));
            fallback.Pressed += Back;
            mainLayout.AddChild(fallback);
        }

        ProfileManager profiles = PatchOrchestrator.Instance.Profiles;
        void OnStorageErrorChanged() => Callable.From(() =>
        {
            if (GodotObject.IsInstanceValid(_root) && _root.IsInsideTree())
                RefreshHeaderSummary();
        }).CallDeferred();
        profiles.StorageErrorChanged += OnStorageErrorChanged;
        _root.TreeExiting += () =>
        {
            profiles.StorageErrorChanged -= OnStorageErrorChanged;
            NHoverTipSet.Clear();
            DisposeCachedStageVisuals();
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
        string currentLang = GetCurrentLanguage();
        if (!string.Equals(_builtLanguage, currentLang, StringComparison.OrdinalIgnoreCase))
        {
            RefreshStaticLanguageChrome(currentLang);
        }
        RebuildPresetMenu();
        PopulatePatchFilterOptions();
        PopulateDirectionFilterOptions();
        UpdateCategoryTabVisuals();
        _toastMessage = string.Empty;
        RefreshHeaderSummary();
        RefreshVersionNoticeBanner();

        // Make screen visible BEFORE building NCard previews so every newly added NCard enters a visible tree immediately.
        SetMainMenuChromeVisible(false);
        _mainMenu.EnableBackstop();
        _root.Visible = true;

        _searchQuery = _searchEdit.Text.Trim();
        RebuildEntryList(preserveScroll: false);

        if (_backButton != null && GodotObject.IsInstanceValid(_backButton))
        {
            _backButton.MoveToHidePosition();
            _backButton.Enable();
        }
        FocusSelectedRow();
    }

    private void RefreshStaticLanguageChrome(string currentLang)
    {
        _builtLanguage = currentLang;
        _stagePickerLang = null;
        DisposeCachedStageVisuals();

        _titleLabel.Text = Loc("STM_SCREEN.TITLE_SHORT", "尖塔时光机");
        ApplyCachedLocaleFont(_titleLabel);
        ApplyCachedLocaleFont(_headerSummaryLabel);
        ApplyCachedLocaleFont(_versionNoticeLabel);
        ApplyCachedLocaleFont(_stageEntityNameLabel);
        ApplyCachedLocaleFont(_stageGroupTagLabel);
        _stagePickerLabel.Text = Loc("STM_SCREEN.PREVIEW_PICKER_LABEL", "预览:");
        ApplyCachedLocaleFont(_stagePickerLabel);
        ApplyCachedLocaleFont(_toastLabel);

        _presetMenuButton.Text = Loc("STM_SCREEN.MENU_PRESETS", "一键预设 ▾");
        ApplyCachedLocaleFont(_presetMenuButton);
        SyncPopupLocaleFont(_presetMenuButton.GetPopup(), _presetMenuButton);

        _shareMenuButton.Text = Loc("STM_SCREEN.MENU_COOP", "联机码 ▾");
        ApplyCachedLocaleFont(_shareMenuButton);
        RebuildShareMenu();

        var tabLocs = new (CategoryFilter Filter, string Key, string Fallback)[]
        {
            (CategoryFilter.All, "STM_SCREEN.TAB_ALL", "全部"),
            (CategoryFilter.Card, "STM_SCREEN.TAB_CARD", "卡牌"),
            (CategoryFilter.Monster, "STM_SCREEN.TAB_MONSTER", "怪物"),
            (CategoryFilter.Relic, "STM_SCREEN.TAB_RELIC", "遗物"),
            (CategoryFilter.Ancient, "STM_SCREEN.TAB_ANCIENT", "先古"),
            (CategoryFilter.Event, "STM_SCREEN.TAB_EVENT", "事件"),
            (CategoryFilter.Mechanics, "STM_SCREEN.TAB_MECHANICS", "机制")
        };
        foreach (var (filter, key, fallback) in tabLocs)
        {
            if (_categoryButtons.TryGetValue(filter, out Button? tabBtn) && GodotObject.IsInstanceValid(tabBtn))
            {
                tabBtn.Text = Loc(key, fallback);
                ApplyCachedLocaleFont(tabBtn);
            }
        }

        _searchEdit.PlaceholderText = Loc("STM_SCREEN.SEARCH_PLACEHOLDER", "搜索名称、角色或改动...");
        ApplyCachedLocaleFont(_searchEdit);

        ApplyCachedLocaleFont(_patchFilter);
        SyncPopupLocaleFont(_patchFilter.GetPopup(), _patchFilter);
        ApplyCachedLocaleFont(_directionFilterPicker);
        SyncPopupLocaleFont(_directionFilterPicker.GetPopup(), _directionFilterPicker);
        ApplyCachedLocaleFont(_stageVersionPicker);
        SyncPopupLocaleFont(_stageVersionPicker.GetPopup(), _stageVersionPicker);
        ApplyCachedLocaleFont(_stageApplyButton);
    }

    private static void SyncPopupLocaleFont(PopupMenu popup, Control sourceControl)
    {
        if (sourceControl.HasThemeFontOverride(ThemeConstants.Label.Font))
        {
            Font? localeFont = sourceControl.GetThemeFont(ThemeConstants.Label.Font);
            if (localeFont != null)
            {
                popup.AddThemeFontOverride("font", localeFont);
                return;
            }
        }

        if (popup.HasThemeFontOverride("font"))
        {
            popup.RemoveThemeFontOverride("font");
        }
    }

    private void Back()
    {
        if (_modalOverlay != null) CloseOverlayModal();
        else Close();
    }

    private void Close()
    {
        _searchTimer.Stop();
        CloseOverlayModal();
        NHoverTipSet.Clear();
        DisposeCachedMonsterShowcase();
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
        _directionFilterPicker.AddItem(Loc("STM_SCREEN.DIR_ADDED_TOGGLE", "新增"), (int)DirectionFilter.AddedContent);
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
        bool hadRowFocus = _listContainer.GetViewport()?.GuiGetFocusOwner() is Control focused && _listContainer.IsAncestorOf(focused);

        _rowHandles.Clear();
        foreach (Node child in _listContainer.GetChildren())
        {
            _listContainer.RemoveChild(child);
            child.QueueFree();
        }

        RollbackRegistry registry = PatchOrchestrator.Instance.Registry;
        ProfileManager profiles = PatchOrchestrator.Instance.Profiles;
        CompatibilityGuard guard = PatchOrchestrator.Instance.Guard;
        string lang = LocManager.Instance?.Language ?? "zhs";

        IEnumerable<EntityTimeline> items = registry.AllTimelines
            .Where(t => MatchesCategory(t, _categoryFilter))
            .Where(t => MatchesFilters(t, _selectedPatchVersion, _directionFilter, profiles));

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
                IsEnglish(lang) ? "No balance entries match the current filters." : "当前筛选条件下没有匹配的平衡改动条目。",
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
        if (hadRowFocus) FocusSelectedRow();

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

    private void FocusSelectedRow()
    {
        if (_selectedEntityId != null && _rowHandles.TryGetValue(_selectedEntityId, out var row))
            row.Panel.GrabFocus();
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
        rowPanel.FocusMode = Control.FocusModeEnum.All;
        rowPanel.AddThemeStyleboxOverride("panel", GetRowStyle(isSelected, isActive, isIncompatible));
        rowPanel.Draw += () =>
        {
            if (rowPanel.HasFocus()) rowPanel.DrawRect(new Rect2(Vector2.One, rowPanel.Size - Vector2.One * 2), StsColors.gold, false, 2);
        };
        rowPanel.FocusEntered += () => { _listScroll.EnsureControlVisible(rowPanel); rowPanel.QueueRedraw(); };
        rowPanel.FocusExited += rowPanel.QueueRedraw;
        rowPanel.GuiInput += inputEvent =>
        {
            if (inputEvent is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left }
                || inputEvent.IsActionPressed("ui_accept")
                || inputEvent.IsActionPressed("ui_select")
                || inputEvent is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Enter or Key.KpEnter or Key.Space })
            {
                SelectEntity(timeline.EntityId);
                rowPanel.AcceptEvent();
            }
        };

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

        bool isDisabledActive = activeSnapshot?.IsDisabledInVersion == true;
        var nameLbl = CreateLabel(displayName, 18, isDisabledActive ? BadgeLeansNerfColor : (isActive ? ActiveTeal : SoftCream));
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
            ? (isDisabledActive
                ? (IsEnglish(lang) ? "✕ Disabled" : "✕ 未启用")
                : $"✓ v{activeSnapshot!.TargetVersion}")
            : $"v{LatestGameVersion}";

        var statusBadge = new PanelContainer
        {
            CustomMinimumSize = new Vector2(102f, 30f),
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        Color badgeTextColor = isDisabledActive
            ? BadgeNerfColor
            : (isActive ? ActiveTeal : MutedCream);
        statusBadge.AddThemeStyleboxOverride("panel", GetBadgeStyle(isActive, isDisabledActive));
        var badgeLbl = CreateLabel(statusText, 13, badgeTextColor);
        badgeLbl.HorizontalAlignment = HorizontalAlignment.Center;
        badgeLbl.VerticalAlignment = VerticalAlignment.Center;
        badgeLbl.MouseFilter = Control.MouseFilterEnum.Ignore;
        statusBadge.AddChild(badgeLbl);
        rowBox.AddChild(statusBadge);

        _rowHandles.Add(timeline.EntityId, new RowHandle
        {
            EntityId = timeline.EntityId,
            Panel = rowPanel,
            NameLabel = nameLbl,
            BadgePanel = statusBadge,
            BadgeLabel = badgeLbl,
            IsActive = isActive,
            IsIncompatible = isIncompatible
        });

        return rowPanel;
    }

    private void SelectEntity(string entityId)
    {
        if (string.Equals(_selectedEntityId, entityId, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        string? previous = _selectedEntityId;
        _selectedEntityId = entityId;
        EntityTimeline? timeline = PatchOrchestrator.Instance.Registry.GetTimeline(entityId);
        VersionSnapshot? active = timeline != null ? PatchOrchestrator.Instance.Profiles.GetActiveSnapshot(entityId) : null;
        _previewVersionToken = timeline != null ? PickDefaultPreviewToken(timeline, active) : RollbackRegistry.LatestVersionToken;

        RefreshRowHighlight(previous, false);
        RefreshRowHighlight(entityId, true);
        RebuildPreviewStage();
    }

    private void RefreshRowHighlight(string? entityId, bool selected)
    {
        if (entityId != null && _rowHandles.TryGetValue(entityId, out var row))
            row.Panel.AddThemeStyleboxOverride("panel", GetRowStyle(selected, row.IsActive, row.IsIncompatible));
    }

    private void RefreshRowActiveStatesInPlace(string? onlyEntityId = null)
    {
        ProfileManager profiles = PatchOrchestrator.Instance.Profiles;
        IEnumerable<RowHandle> rows = onlyEntityId == null ? _rowHandles.Values
            : _rowHandles.TryGetValue(onlyEntityId, out var single) ? [single] : [];
        foreach (RowHandle handle in rows)
        {

            if (!GodotObject.IsInstanceValid(handle.Panel))
            {
                continue;
            }

            VersionSnapshot? activeSnap = profiles.GetActiveSnapshot(handle.EntityId);
            bool isActive = activeSnap != null;
            bool isDisabledActive = activeSnap?.IsDisabledInVersion == true;
            handle.IsActive = isActive;
            string lang = LocManager.Instance?.Language ?? "zhs";

            bool selected = string.Equals(handle.EntityId, _selectedEntityId, StringComparison.OrdinalIgnoreCase);
            handle.Panel.AddThemeStyleboxOverride("panel", GetRowStyle(selected, isActive, handle.IsIncompatible));

            if (GodotObject.IsInstanceValid(handle.NameLabel))
            {
                handle.NameLabel.AddThemeColorOverride("font_color", isDisabledActive ? BadgeLeansNerfColor : (isActive ? ActiveTeal : SoftCream));
            }

            if (GodotObject.IsInstanceValid(handle.BadgePanel))
            {
                handle.BadgePanel.AddThemeStyleboxOverride("panel", GetBadgeStyle(isActive, isDisabledActive));
            }

            if (GodotObject.IsInstanceValid(handle.BadgeLabel))
            {
                handle.BadgeLabel.Text = isActive
                    ? (isDisabledActive
                        ? (IsEnglish(lang) ? "✕ Disabled" : "✕ 未启用")
                        : $"✓ v{activeSnap!.TargetVersion}")
                    : $"v{LatestGameVersion}";
                handle.BadgeLabel.AddThemeColorOverride("font_color", isDisabledActive ? BadgeNerfColor : (isActive ? ActiveTeal : MutedCream));
            }
        }
    }

    private void ApplyEntityVersionChange(EntityTimeline timeline, string displayName, string targetVersion, string lang)
    {
        ProfileMutationStatus status = PatchOrchestrator.Instance.Profiles.SetEntityVersion(timeline.EntityId, targetVersion);
        if (status == ProfileMutationStatus.BlockedByActiveRun)
        {
            ShowToast(IsEnglish(lang) ? "Locked during an active run." : "对局进行中已锁定，请结束对局或返回主菜单后再调整。");
            RebuildPreviewStage();
            return;
        }
        if (status != ProfileMutationStatus.Applied)
        {
            ShowToast(IsEnglish(lang) ? "This version is unavailable." : "该版本当前不可用。");
            RebuildPreviewStage();
            return;
        }

        // Keep user's preview dropdown on the applied version so Left = Applied Version and button = "✓ 已生效".
        _previewVersionToken = targetVersion;

        if (_directionFilter == DirectionFilter.ActiveOnly)
        {
            RebuildEntryList(preserveScroll: true);
        }
        else
        {
            // Fast O(1) in-place badge update instead of destroying & recreating 296 list rows (~1,500 nodes)
            // in one frame, preventing main-thread audio/BGM hitches on every version toggle.
            RefreshRowActiveStatesInPlace(timeline.EntityId);
            RebuildPreviewStage();
        }
        RefreshHeaderSummary();
        string appliedVer = targetVersion == RollbackRegistry.LatestVersionToken ? LatestGameVersion : targetVersion;
        ShowToast(IsEnglish(lang)
            ? $"Switched {displayName} to v{appliedVer}."
            : $"已将 {displayName} 切换为 v{appliedVer}");
    }

    // =========================================================================
    // Right Pane: Unified Active (Left) vs Preview (Right) Comparison Stage
    // =========================================================================

    private void RebuildPreviewStage()
    {
        _stageRevision++;
        NHoverTipSet.Clear();
        DetachReusableStageControls();
        string lang = LocManager.Instance?.Language ?? "zhs";
        if (!string.Equals(_selectedEntityId, _cachedMonsterShowcaseEntityId, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(lang, _cachedMonsterShowcaseLanguage, StringComparison.Ordinal))
        {
            DisposeCachedMonsterShowcase();
        }

        foreach (Node child in _stageBody.GetChildren())
        {
            child.QueueFreeSafely();
        }

        if (string.IsNullOrEmpty(_selectedEntityId))
        {
            _stageHeader.Visible = false;
            _stageHeaderSeparator.Visible = false;
            _stageApplyTimeline = null;
            var hint = CreateLabel(
                IsEnglish(lang) ? "Select any entry on the left to compare Active vs Preview versions." : "点击左侧任意条目，在此对比「当前生效版本」与「预览目标版本」并应用切换。",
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
            _stageHeader.Visible = false;
            _stageHeaderSeparator.Visible = false;
            _stageApplyTimeline = null;
            return;
        }

        ProfileManager profiles = PatchOrchestrator.Instance.Profiles;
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

        bool clearingIsolated = previewSnapshot == null && activeSnapshot == null && profiles.SelectedVersions.ContainsKey(timeline.EntityId);
        bool isSameVersion = !clearingIsolated && string.Equals(activeToken, previewToken, StringComparison.OrdinalIgnoreCase);
        CompatibilityRecord compat = PatchOrchestrator.Instance.Guard.GetStatus(timeline.EntityId, previewToken);
        bool isIncompatible = previewSnapshot != null && compat.State != CompatibilityState.Healthy;
        string displayName = ResolveLocalizedEntityName(timeline);

        // Snapshot used for fallback text
        VersionSnapshot headerSnap = previewSnapshot ?? activeSnapshot ?? timeline.Snapshots[0];

        // --- Update Persistent Stage Header in-place (NEVER destroys OptionButton/PopupMenu during selection) ---
        _stageHeader.Visible = true;
        _stageHeaderSeparator.Visible = true;
        _stageEntityNameLabel.Text = displayName;
        _stageGroupTagLabel.Text = TranslateGroup(timeline.Group, lang);
        _stagePickerLabel.Text = Loc("STM_SCREEN.PREVIEW_PICKER_LABEL", "预览:");

        bool needsPickerRepopulate =
            !string.Equals(_stagePickerEntityId, timeline.EntityId, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(_stagePickerLang, lang, StringComparison.OrdinalIgnoreCase);

        _suppressVersionPickerEvent = true;
        try
        {
            int selectedPickerIdx = 0;
            if (needsPickerRepopulate)
            {
                _stagePickerEntityId = timeline.EntityId;
                _stagePickerLang = lang;
                _stageVersionPicker.Clear();
                string latestLabel = timeline.IsPureAddedContentTimeline
                    ? (IsEnglish(lang) ? $"v{LatestGameVersion} (On)" : $"v{LatestGameVersion}（启用）")
                    : $"v{LatestGameVersion}";
                _stageVersionPicker.AddItem(latestLabel, 0);
                _stageVersionPicker.SetItemMetadata(0, RollbackRegistry.LatestVersionToken);

                for (int i = 0; i < timeline.Snapshots.Count; i++)
                {
                    VersionSnapshot snap = timeline.Snapshots[i];
                    int itemIdx = i + 1;
                    string itemLabel = snap.IsDisabledInVersion
                        ? (IsEnglish(lang) ? $"v{snap.TargetVersion} (Off)" : $"v{snap.TargetVersion}（未启用）")
                        : $"v{snap.TargetVersion}";
                    _stageVersionPicker.AddItem(itemLabel, itemIdx);
                    _stageVersionPicker.SetItemMetadata(itemIdx, snap.TargetVersion);
                    if (string.Equals(previewToken, snap.TargetVersion, StringComparison.OrdinalIgnoreCase))
                    {
                        selectedPickerIdx = itemIdx;
                    }
                }
            }
            else
            {
                for (int i = 0; i < timeline.Snapshots.Count; i++)
                {
                    if (string.Equals(previewToken, timeline.Snapshots[i].TargetVersion, StringComparison.OrdinalIgnoreCase))
                    {
                        selectedPickerIdx = i + 1;
                        break;
                    }
                }
            }

            _stageVersionPicker.Select(selectedPickerIdx);
        }
        finally
        {
            _suppressVersionPickerEvent = false;
        }

        string previewVersionNumber = previewToken == RollbackRegistry.LatestVersionToken
            ? LatestGameVersion
            : previewToken;
        bool isLockedByRun = profiles.IsLockedByActiveRun;
        bool previewIsDisabled = previewSnapshot?.IsDisabledInVersion == true;
        bool switchingDisabledToEnabled = activeSnapshot?.IsDisabledInVersion == true && previewSnapshot == null;

        string applyText;
        if (isLockedByRun) applyText = Loc("STM_SCREEN.LOCKED_IN_RUN", "对局中已锁定");
        else if (isIncompatible) applyText = IsEnglish(lang) ? "Unavailable on this build" : "此版本当前不兼容";
        else if (clearingIsolated) applyText = IsEnglish(lang) ? "Clear unavailable selection" : "清除未生效选择，恢复最新版";
        else if (isSameVersion) applyText = Loc("STM_SCREEN.BTN_APPLIED", "✓ 已生效");
        else if (previewIsDisabled) applyText = IsEnglish(lang) ? $"Disable (v{previewVersionNumber})" : $"禁用 (v{previewVersionNumber})";
        else if (switchingDisabledToEnabled) applyText = IsEnglish(lang) ? $"Enable (v{previewVersionNumber})" : $"启用 (v{previewVersionNumber})";
        else applyText = Loc("STM_SCREEN.BTN_APPLY_PREFIX", "应用 v") + previewVersionNumber;

        _stageApplyTimeline = timeline;
        _stageApplyDisplayName = displayName;
        _stageApplyTargetToken = previewToken;
        _stageApplyLang = lang;
        _stageApplyButton.Text = applyText;
        _stageApplyButton.TooltipText = isIncompatible ? compat.Message ?? string.Empty : string.Empty;
        _stageApplyButton.Disabled = isSameVersion || isIncompatible || isLockedByRun;
        if (isLockedByRun || isIncompatible)
        {
            _stageApplyButton.AddThemeColorOverride("font_disabled_color", WarnGold);
            StyleButton(_stageApplyButton, new Color(0.18f, 0.15f, 0.10f, 0.78f), new Color(WarnGold.R, WarnGold.G, WarnGold.B, 0.55f));
        }
        else if (isSameVersion)
        {
            _stageApplyButton.AddThemeColorOverride("font_disabled_color", ActiveTeal);
            StyleButton(_stageApplyButton, new Color(0.10f, 0.22f, 0.21f, 0.72f), new Color(ActiveTeal.R, ActiveTeal.G, ActiveTeal.B, 0.45f));
        }
        else if (previewIsDisabled)
        {
            _stageApplyButton.AddThemeColorOverride("font_color", Colors.White);
            StyleButton(_stageApplyButton, new Color(0.46f, 0.19f, 0.16f, 0.96f), BadgeNerfColor);
        }
        else
        {
            _stageApplyButton.AddThemeColorOverride("font_color", Colors.White);
            StyleButton(_stageApplyButton, ApplyBtnBg, ActiveTeal);
        }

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
        else if (timeline.EntityKind is EntityKind.Potion or EntityKind.Power)
        {
            _stageBody.AddChild(BuildMechanicsComparisonStage(timeline, activeSnapshot, previewSnapshot, lang));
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
            IsEnglish(lang) ? "Change Log" : "改动记录",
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
        bool isDisabled = activeSnapshot?.IsDisabledInVersion == true;
        Color accent = isDisabled ? BadgeNerfColor : (isRolledBack ? ActiveTeal : StsColors.gold);
        string verText = isRolledBack
            ? (isDisabled
                ? (IsEnglish(lang) ? $"v{activeSnapshot!.TargetVersion} · Off" : $"v{activeSnapshot!.TargetVersion} · 未启用")
                : $"v{activeSnapshot!.TargetVersion}")
            : $"v{LatestGameVersion}";

        var row = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        row.AddThemeConstantOverride("separation", 8);

        var badge = new PanelContainer();
        badge.AddThemeStyleboxOverride("panel", CreateBoxStyle(new Color(accent.R, accent.G, accent.B, 0.18f), accent, 1, 10, 8, 2));
        badge.AddChild(CreateLabel(IsEnglish(lang) ? "ACTIVE" : "当前生效", 12, accent));
        row.AddChild(badge);

        row.AddChild(CreateLabel(verText, 16, accent));
        return row;
    }

    private static Control CreatePreviewSideCaption(VersionSnapshot? previewSnapshot, bool isSameVersion, string lang)
    {
        bool isDisabled = previewSnapshot?.IsDisabledInVersion == true;
        string verText = previewSnapshot != null
            ? (isDisabled
                ? (IsEnglish(lang) ? $"v{previewSnapshot.TargetVersion} · Off" : $"v{previewSnapshot.TargetVersion} · 未启用")
                : $"v{previewSnapshot.TargetVersion}")
            : $"v{LatestGameVersion}";

        var row = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        row.AddThemeConstantOverride("separation", 8);

        var badge = new PanelContainer();
        Color badgeColor = isDisabled ? BadgeNerfColor : (isSameVersion ? MutedCream : StsColors.gold);
        badge.AddThemeStyleboxOverride("panel", CreateBoxStyle(new Color(badgeColor.R, badgeColor.G, badgeColor.B, 0.14f), badgeColor, 1, 10, 8, 2));
        badge.AddChild(CreateLabel(IsEnglish(lang) ? "PREVIEW" : "预览", 12, badgeColor));
        row.AddChild(badge);

        row.AddChild(CreateLabel(verText, 16, isDisabled ? BadgeNerfColor : SoftCream));
        return row;
    }

    private static Control CreateDisabledContentPlaceholder(
        EntityTimeline timeline,
        VersionSnapshot disabledSnapshot,
        Vector2 minSize,
        string lang)
    {
        var panel = new PanelContainer
        {
            CustomMinimumSize = minSize,
            SizeFlagsHorizontal = minSize.X > 0f ? Control.SizeFlags.ShrinkCenter : Control.SizeFlags.ExpandFill,
            ClipContents = true
        };
        panel.AddThemeStyleboxOverride(
            "panel",
            CreateBoxStyle(new Color(0.11f, 0.09f, 0.11f, 0.86f), new Color(BadgeNerfColor.R, BadgeNerfColor.G, BadgeNerfColor.B, 0.42f), 2, 12, 18, 18));

        var center = new CenterContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill
        };
        panel.AddChild(center);

        var box = new VBoxContainer
        {
            Alignment = BoxContainer.AlignmentMode.Center,
            CustomMinimumSize = new Vector2(minSize.X > 60f ? minSize.X - 44f : 220f, 0f)
        };
        box.AddThemeConstantOverride("separation", 10);
        center.AddChild(box);

        var icon = CreateLabel("⊘", 36, new Color(BadgeNerfColor.R, BadgeNerfColor.G, BadgeNerfColor.B, 0.85f));
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        box.AddChild(icon);

        var title = CreateLabel(
            IsEnglish(lang) ? $"Not in v{disabledSnapshot.TargetVersion}" : $"v{disabledSnapshot.TargetVersion} 未加入",
            19,
            BadgeNerfColor);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        title.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        box.AddChild(title);

        string detail = timeline.EntityKind switch
        {
            EntityKind.Card => IsEnglish(lang)
                ? $"Added in v{disabledSnapshot.IntroducedInPatch}.\nExcluded from rewards, shops, transforms, and random card generation when disabled."
                : $"此卡牌于 v{disabledSnapshot.IntroducedInPatch} 新增。\n选择此版本后，将从战斗奖励、商店、变化与随机生成牌池中禁用。",
            EntityKind.Ancient or EntityKind.Relic => IsEnglish(lang)
                ? $"Added in v{disabledSnapshot.IntroducedInPatch}.\nExcluded from Neow's Ancient blessing choices when disabled."
                : $"此祝福于 v{disabledSnapshot.IntroducedInPatch} 新增。\n选择此版本后，涅奥开局祝福中将不再提供此选项。",
            EntityKind.Event => IsEnglish(lang)
                ? $"Added in v{disabledSnapshot.IntroducedInPatch}.\nDisabled from spawning in runs when reverted."
                : $"此事件于 v{disabledSnapshot.IntroducedInPatch} 新增。\n选择此版本后，对局中将不再触发此事件。",
            _ => disabledSnapshot.Entry.GetLocalizedSummary(lang)
        };

        var body = CreateLabel(detail, 13, MutedCream);
        body.HorizontalAlignment = HorizontalAlignment.Center;
        body.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        body.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        body.CustomMinimumSize = Vector2.Zero;
        box.AddChild(body);

        return panel;
    }


    // =========================================================================
    // Header Summary, Filters & Shared UI Helpers
    // =========================================================================

    private void RefreshHeaderSummary()
    {
        ProfileManager profiles = PatchOrchestrator.Instance.Profiles;
        RollbackRegistry registry = PatchOrchestrator.Instance.Registry;
        string lang = GetCurrentLanguage();
        string lockSuffix = profiles.IsLockedByActiveRun
            ? (IsEnglish(lang) ? " · 🔒 Read-Only (In Run)" : " · 🔒 对局中只读")
            : string.Empty;
        bool saveFailed = profiles.LastStorageError != null;
        _headerSummaryLabel.AddThemeColorOverride("font_color", saveFailed || profiles.IsLockedByActiveRun ? WarnGold : MutedCream);
        _headerSummaryLabel.Text = (IsEnglish(lang)
            ? $"{profiles.ActiveRollbackCount} / {registry.TimelinesByEntity.Count} active · Co-op #{profiles.EffectiveFingerprint}"
            : $"已启用 {profiles.ActiveRollbackCount} / {registry.TimelinesByEntity.Count} 项回调 · 联机指纹 #{profiles.EffectiveFingerprint}") + lockSuffix;
        _headerSummaryLabel.TooltipText = profiles.LastStorageError ?? string.Empty;
        if (saveFailed)
            _headerSummaryLabel.Text += IsEnglish(lang) ? " · Save failed" : " · 写盘失败";
        RefreshToast();
    }

    private void ShowToast(string message)
    {
        _toastMessage = message;
        RefreshToast();
    }

    private void RefreshToast()
    {
        string notice = PatchOrchestrator.Instance.Profiles.LastStorageError == null ? string.Empty
            : IsEnglish(GetCurrentLanguage()) ? "Changes could not be saved to disk." : "配置写盘失败，当前修改尚未保存。";
        _toastLabel.Text = _toastMessage.Length == 0 || notice.Length == 0
            ? _toastMessage + notice : _toastMessage + " · " + notice;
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
        ApplyCachedLocaleFont(btn);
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

    internal static bool MatchesCategory(EntityTimeline timeline, CategoryFilter filter)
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
            CategoryFilter.Mechanics => timeline.EntityKind is EntityKind.Power or EntityKind.Potion,
            _ => true
        };
    }

    internal static bool MatchesFilters(EntityTimeline timeline, string? patchVersion, DirectionFilter filter, ProfileManager profiles)
    {
        if (filter == DirectionFilter.ActiveOnly && profiles.GetActiveSnapshot(timeline.EntityId) == null) return false;
        if (filter == DirectionFilter.AddedContent && !timeline.HasDisabledVersion) return false;
        ChangeDirection direction = filter switch
        {
            DirectionFilter.PlayerNerf => ChangeDirection.PlayerNerf,
            DirectionFilter.MixedLeansNerf => ChangeDirection.MixedLeansNerf,
            DirectionFilter.MixedNeutral => ChangeDirection.MixedNeutral,
            DirectionFilter.MixedLeansBuff => ChangeDirection.MixedLeansBuff,
            DirectionFilter.PlayerBuff => ChangeDirection.PlayerBuff,
            _ => 0
        };
        return timeline.Snapshots.Any(s => (string.IsNullOrEmpty(patchVersion) ||
            string.Equals(s.IntroducedInPatch, patchVersion, StringComparison.OrdinalIgnoreCase))
            && (direction == 0 || (s.Directions & direction) != 0));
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
        if (!string.Equals(_localizedNameCacheLang, lang, StringComparison.OrdinalIgnoreCase))
        {
            _localizedNameCacheLang = lang;
            LocalizedEntityNameCache.Clear();
        }

        if (LocalizedEntityNameCache.TryGetValue(timeline.EntityId, out string? cachedName))
        {
            return cachedName;
        }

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
                    "POWER" => ("powers", ".title"),
                    "POTION" => ("potions", ".title"),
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
                        else if (category == "MONSTER")
                        {
                            // Handles shared-title monsters like DecimillipedeSegmentFront -> DECIMILLIPEDE_SEGMENT.name.
                            MonsterModel? monster = ModelDb.GetByIdOrNull<MonsterModel>(ModelId.Deserialize(timeline.EntityId));
                            if (monster != null && monster.Title.Exists())
                            {
                                baseName = monster.Title.GetFormattedText();
                            }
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
        string resolved = string.IsNullOrEmpty(historicalAlias)
            ? baseName
            : $"{baseName} / {historicalAlias}";

        LocalizedEntityNameCache[timeline.EntityId] = resolved;
        return resolved;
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
        return IsEnglish(lang) ? "View Upgrade" : "查看升级";
    }

    internal static string TranslateGroup(string group, string lang)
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

        if (IsEnglish(lang)) return group;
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
            "Relic" => "遗物",
            "Curse" => "诅咒",
            "Event" => "事件",
            "Power" => "能力",
            "Potion" => "药水",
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

    private void DetachReusableStageControls()
    {
        if (_cachedMonsterShowcasePanel != null && GodotObject.IsInstanceValid(_cachedMonsterShowcasePanel))
        {
            _cachedMonsterShowcasePanel.GetParent()?.RemoveChild(_cachedMonsterShowcasePanel);
        }

        if (_cachedDoormaker1032Panel != null && GodotObject.IsInstanceValid(_cachedDoormaker1032Panel))
        {
            _cachedDoormaker1032Panel.GetParent()?.RemoveChild(_cachedDoormaker1032Panel);
        }

        if (_cachedDoormaker0991Panel != null && GodotObject.IsInstanceValid(_cachedDoormaker0991Panel))
        {
            _cachedDoormaker0991Panel.GetParent()?.RemoveChild(_cachedDoormaker0991Panel);
        }

        if (_cachedUpgradeTickbox != null && GodotObject.IsInstanceValid(_cachedUpgradeTickbox))
        {
            _cachedUpgradeTickbox.GetParent()?.RemoveChild(_cachedUpgradeTickbox);
        }

        if (_cachedRelicPopupLeft != null && GodotObject.IsInstanceValid(_cachedRelicPopupLeft))
        {
            _cachedRelicPopupLeft.GetParent()?.RemoveChild(_cachedRelicPopupLeft);
        }

        if (_cachedRelicPopupRight != null && GodotObject.IsInstanceValid(_cachedRelicPopupRight))
        {
            _cachedRelicPopupRight.GetParent()?.RemoveChild(_cachedRelicPopupRight);
        }
    }

    private void DisposeCachedMonsterShowcase()
    {
        if (_cachedMonsterShowcasePanel != null && GodotObject.IsInstanceValid(_cachedMonsterShowcasePanel))
        {
            _cachedMonsterShowcasePanel.GetParent()?.RemoveChild(_cachedMonsterShowcasePanel);
            _cachedMonsterShowcasePanel.QueueFreeSafely();
        }
        _resumeMonsterShowcaseLoad = null;
        _cachedMonsterShowcasePanel = null;
        _cachedMonsterShowcaseEntityId = null;
        _cachedMonsterShowcaseLanguage = null;

        if (_cachedDoormaker1032Panel != null && GodotObject.IsInstanceValid(_cachedDoormaker1032Panel))
        {
            _cachedDoormaker1032Panel.GetParent()?.RemoveChild(_cachedDoormaker1032Panel);
            _cachedDoormaker1032Panel.QueueFreeSafely();
        }
        _cachedDoormaker1032Panel = null;

        if (_cachedDoormaker0991Panel != null && GodotObject.IsInstanceValid(_cachedDoormaker0991Panel))
        {
            _cachedDoormaker0991Panel.GetParent()?.RemoveChild(_cachedDoormaker0991Panel);
            _cachedDoormaker0991Panel.QueueFreeSafely();
        }
        _cachedDoormaker0991Panel = null;
    }

    private void DisposeCachedStageVisuals()
    {
        DisposeCachedMonsterShowcase();

        if (_cachedUpgradeTickbox != null && GodotObject.IsInstanceValid(_cachedUpgradeTickbox))
        {
            _cachedUpgradeTickbox.GetParent()?.RemoveChild(_cachedUpgradeTickbox);
            _cachedUpgradeTickbox.QueueFreeSafely();
        }
        _cachedUpgradeTickbox = null;

        if (_cachedRelicPopupLeft != null && GodotObject.IsInstanceValid(_cachedRelicPopupLeft))
        {
            _cachedRelicPopupLeft.GetParent()?.RemoveChild(_cachedRelicPopupLeft);
            _cachedRelicPopupLeft.QueueFreeSafely();
        }
        _cachedRelicPopupLeft = null;

        if (_cachedRelicPopupRight != null && GodotObject.IsInstanceValid(_cachedRelicPopupRight))
        {
            _cachedRelicPopupRight.GetParent()?.RemoveChild(_cachedRelicPopupRight);
            _cachedRelicPopupRight.QueueFreeSafely();
        }
        _cachedRelicPopupRight = null;
    }

    private NTickbox? GetOrCreateOfficialUpgradeTickbox(string labelText)
    {
        if (_cachedUpgradeTickbox == null || !GodotObject.IsInstanceValid(_cachedUpgradeTickbox))
        {
            _cachedUpgradeTickbox = TryInstantiateOfficialUpgradeTickbox(labelText);
            if (_cachedUpgradeTickbox != null)
            {
                _cachedUpgradeTickbox.Connect(NTickbox.SignalName.Toggled, Callable.From<NTickbox>(tb =>
                {
                    if (_suppressUpgradeToggleEvent)
                    {
                        return;
                    }
                    _showUpgradedPreview = tb.IsTicked;
                    RebuildPreviewStage();
                }));
            }
        }
        else
        {
            _cachedUpgradeTickbox.GetParent()?.RemoveChild(_cachedUpgradeTickbox);
            MegaLabel? showLbl = _cachedUpgradeTickbox.GetNodeOrNull<MegaLabel>("ShowUpgradeLabel");
            showLbl?.SetTextAutoSize(labelText);
        }

        return _cachedUpgradeTickbox;
    }

    private Control? GetOrCreateReusableRelicPopup(bool isActiveSide)
    {
        ref Control? slot = ref (isActiveSide ? ref _cachedRelicPopupLeft : ref _cachedRelicPopupRight);
        if (slot != null && GodotObject.IsInstanceValid(slot))
        {
            slot.GetParent()?.RemoveChild(slot);
            return slot;
        }

        PackedScene? scene = PreloadManager.Cache.GetScene(InspectRelicScenePath) ?? ResourceLoader.Load<PackedScene>(InspectRelicScenePath);
        if (scene == null)
        {
            return null;
        }

        Node screen = scene.Instantiate(PackedScene.GenEditState.Disabled);
        Control? popup = screen.GetNodeOrNull<Control>("%Popup") ?? screen.GetNodeOrNull<Control>("Popup");
        if (popup != null)
        {
            popup.GetParent()?.RemoveChild(popup);
            screen.Free();

            TextureRect? frame = popup.GetNodeOrNull<TextureRect>("RelicFrame/Frame");
            if (frame?.Material is ShaderMaterial mat)
            {
                frame.Material = (ShaderMaterial)mat.Duplicate();
            }

            slot = popup;
            return slot;
        }

        screen.Free();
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

    private StyleBoxFlat GetBadgeStyle(bool active, bool disabled)
    {
        if (_badgeStyles.TryGetValue((active, disabled), out var style)) return style;
        var background = disabled ? new Color(0.32f, 0.16f, 0.14f, 0.90f) : (active ? PillBgActive : PillBgNeutral);
        var border = disabled ? BadgeNerfColor : (active ? ActiveTeal : PillBorderNeutral);
        return _badgeStyles[(active, disabled)] = CreateBoxStyle(background, border, 1, 6, 10, 4);
    }

    private StyleBoxFlat GetRowStyle(bool isSelected, bool isActive, bool isIncompatible)
    {
        isActive &= !isIncompatible;
        var key = (isSelected, isActive, isIncompatible);
        if (_rowStyles.TryGetValue(key, out var shared)) return shared;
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

        return _rowStyles[key] = new StyleBoxFlat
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
        ApplyCachedLocaleFont(label);
        return label;
    }

    private static void ApplyCachedLocaleFont(Control control)
    {
        if (control.HasThemeFontOverride(ThemeConstants.Label.Font))
        {
            control.RemoveThemeFontOverride(ThemeConstants.Label.Font);
        }

        string lang = GetCurrentLanguage();
        bool testMode = MegaCrit.Sts2.Core.TestSupport.TestMode.IsOn;
        if (!string.Equals(_cachedFontLang, lang, StringComparison.OrdinalIgnoreCase) ||
            _cachedFontTestMode != testMode ||
            (_cachedRegularLocaleFont != null && !GodotObject.IsInstanceValid(_cachedRegularLocaleFont)))
        {
            control.ApplyLocaleFontSubstitution(FontType.Regular, ThemeConstants.Label.Font);
            _cachedFontLang = lang;
            _cachedFontTestMode = testMode;
            _cachedRegularLocaleFont = control.HasThemeFontOverride(ThemeConstants.Label.Font)
                ? control.GetThemeFont(ThemeConstants.Label.Font)
                : null;
            return;
        }

        if (_cachedRegularLocaleFont != null)
        {
            control.AddThemeFontOverride(ThemeConstants.Label.Font, _cachedRegularLocaleFont);
        }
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
        ApplyCachedLocaleFont(btn);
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
        ApplyCachedLocaleFont(btn);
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
        ApplyCachedLocaleFont(opt);
        SyncPopupLocaleFont(opt.GetPopup(), opt);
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

    private static bool IsEnglish(string? lang) => !LocaleHelper.IsChineseLocale(lang);

    private static string GetCurrentLanguage()
    {
        try
        {
            return LocManager.Instance?.Language ?? "zhs";
        }
        catch
        {
            return "zhs";
        }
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
