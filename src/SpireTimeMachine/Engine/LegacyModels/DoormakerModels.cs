using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Audio;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Ascension;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;
using MegaCrit.Sts2.Core.MonsterMoves.MonsterMoveStateMachine;
using MegaCrit.Sts2.Core.Nodes.Audio;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Vfx;

namespace SpireTimeMachine.Engine.LegacyModels;

/// <summary>
/// Shared official extracted asset paths, programmatic Godot visual builders, shader overlay builders,
/// and official v0.99.1 / v0.103.2 localization registration for the removed Act 3 Boss: The Doormaker.
/// </summary>
public static class LegacyDoormakerAssets
{
    public const string DoorClosedResPath = "res://SpireTimeMachine/assets/legacy/monsters/doormaker/door_closed.png";
    public const string DoormakerScrutinyResPath = "res://SpireTimeMachine/assets/legacy/monsters/doormaker/doormaker_scrutiny.png";
    public const string DoormakerHungerResPath = "res://SpireTimeMachine/assets/legacy/monsters/doormaker/doormaker_hunger.png";
    public const string DoormakerGraspResPath = "res://SpireTimeMachine/assets/legacy/monsters/doormaker/doormaker_grasp.png";
    public const string DoormakerBossIconResPath = "res://SpireTimeMachine/assets/legacy/monsters/doormaker/doormaker_boss_icon.png";
    public const string DoormakerBossIconOutlineResPath = "res://SpireTimeMachine/assets/legacy/monsters/doormaker/doormaker_boss_icon_outline.png";
    public const string DoormakerRoomIconResPath = "res://images/ui/run_history/doormaker_boss.png";
    public const string DoormakerRoomIconOutlineResPath = "res://images/ui/run_history/doormaker_boss_outline.png";

    public const string HungerPowerIconResPath = "res://SpireTimeMachine/assets/legacy/powers/hunger_power.png";
    public const string ScrutinyPowerIconResPath = "res://SpireTimeMachine/assets/legacy/powers/scrutiny_power.png";
    public const string GraspPowerIconResPath = "res://SpireTimeMachine/assets/legacy/powers/grasp_power.png";

    public const string DevouredShaderResPath = "res://shaders/afflictions/devoured.gdshader";

    private static bool _locRegistered;

    public static void EnsureLocalizationRegistered()
    {
        if (_locRegistered)
        {
            return;
        }
        // Monsters: StmLegacyDoor (v0.99.1 Door)
        LocOverlayPatcher.RegisterCustomEntry("monsters", "STM_LEGACY_DOOR.name", "门扉", "Door");
        LocOverlayPatcher.RegisterCustomEntry("monsters", "STM_LEGACY_DOOR.moves.DRAMATIC_OPEN.title", "戏剧性打开", "Dramatic Open");
        LocOverlayPatcher.RegisterCustomEntry("monsters", "STM_LEGACY_DOOR.moves.DOOR_SLAM.title", "摔门", "Door Slam");
        LocOverlayPatcher.RegisterCustomEntry("monsters", "STM_LEGACY_DOOR.moves.ENFORCE.title", "强制执行", "Enforce");
        LocOverlayPatcher.RegisterCustomEntry("monsters", "STM_LEGACY_DOOR.moves.DEAD.title", "死亡", "Dead");

        // Monsters: StmLegacyDoormakerV0991 (v0.99.1 Doormaker)
        LocOverlayPatcher.RegisterCustomEntry("monsters", "STM_LEGACY_DOORMAKER_V0991.name", "门扉缔造者", "Doormaker");
        LocOverlayPatcher.RegisterCustomEntry("monsters", "STM_LEGACY_DOORMAKER_V0991.moves.WHAT_IS_IT.title", "什么事", "What is it");
        LocOverlayPatcher.RegisterCustomEntry("monsters", "STM_LEGACY_DOORMAKER_V0991.moves.WHAT_IS_IT.speakLineInitial", "谁在那里！？！", "Who's there!?!");
        LocOverlayPatcher.RegisterCustomEntry("monsters", "STM_LEGACY_DOORMAKER_V0991.moves.WHAT_IS_IT.speakLine1", "什么！又是你！？", "What! You again!?");
        LocOverlayPatcher.RegisterCustomEntry("monsters", "STM_LEGACY_DOORMAKER_V0991.moves.WHAT_IS_IT.speakLine2", "你还在这里做什么！！", "What are you still doing here!!");
        LocOverlayPatcher.RegisterCustomEntry("monsters", "STM_LEGACY_DOORMAKER_V0991.moves.WHAT_IS_IT.deadDoorSpeakLine", "我的门！！！！！！", "MY DOOR!!!!!!");
        LocOverlayPatcher.RegisterCustomEntry("monsters", "STM_LEGACY_DOORMAKER_V0991.moves.GET_BACK_IN.title", "回去", "Get Back In");
        LocOverlayPatcher.RegisterCustomEntry("monsters", "STM_LEGACY_DOORMAKER_V0991.moves.BEAM.title", "光束", "Beam");
        LocOverlayPatcher.RegisterCustomEntry("monsters", "STM_LEGACY_DOORMAKER_V0991.moves.GET_BACK_IN.deadDoorSpeakLine", "你给我等着瞧……", "I'll get you someday...");

        // Monsters: StmLegacyDoormakerV1032 (v0.103.2 3-Phase Doormaker)
        LocOverlayPatcher.RegisterCustomEntry("monsters", "STM_LEGACY_DOORMAKER_V1032.name", "门扉缔造者", "Doormaker");
        LocOverlayPatcher.RegisterCustomEntry("monsters", "STM_LEGACY_DOORMAKER_V1032.moves.DRAMATIC_OPEN.title", "戏剧性开启", "Dramatic Open");
        LocOverlayPatcher.RegisterCustomEntry("monsters", "STM_LEGACY_DOORMAKER_V1032.moves.DRAMATIC_OPEN.speakLine", "我饥饿……", "I hunger...");
        LocOverlayPatcher.RegisterCustomEntry("monsters", "STM_LEGACY_DOORMAKER_V1032.moves.HUNGER.title", "饥饿", "Hunger");
        LocOverlayPatcher.RegisterCustomEntry("monsters", "STM_LEGACY_DOORMAKER_V1032.moves.SCRUTINY.title", "细看", "Scrutiny");
        LocOverlayPatcher.RegisterCustomEntry("monsters", "STM_LEGACY_DOORMAKER_V1032.moves.GRASP.title", "紧握", "Grasp");

        // Powers (official v0.103.2 + v0.99.1 text verbatim)
        LocOverlayPatcher.RegisterCustomEntry("powers", "STM_HUNGER_POWER.title", "饥饿", "Hunger");
        LocOverlayPatcher.RegisterCustomEntry("powers", "STM_HUNGER_POWER.description",
            "当你打出攻击牌或技能牌时，将其[gold]消耗[/gold]。",
            "Whenever you play an Attack or Skill, it is [gold]Exhausted[/gold].");
        LocOverlayPatcher.RegisterCustomEntry("powers", "STM_HUNGER_POWER.smartDescription",
            "当你打出攻击牌或技能牌时，将其[gold]消耗[/gold]。",
            "Whenever you play an Attack or Skill, it is [gold]Exhausted[/gold].");

        LocOverlayPatcher.RegisterCustomEntry("powers", "STM_SCRUTINY_POWER.title", "细看", "Scrutiny");
        LocOverlayPatcher.RegisterCustomEntry("powers", "STM_SCRUTINY_POWER.description",
            "在你的回合内你无法额外抽牌。",
            "You cannot draw additional cards during your turn.");
        LocOverlayPatcher.RegisterCustomEntry("powers", "STM_SCRUTINY_POWER.smartDescription",
            "在你的回合内你无法额外抽牌。",
            "You cannot draw additional cards during your turn.");

        LocOverlayPatcher.RegisterCustomEntry("powers", "STM_GRASP_POWER.title", "紧握", "Grasp");
        LocOverlayPatcher.RegisterCustomEntry("powers", "STM_GRASP_POWER.description",
            "每当你打出一张牌时，失去 [blue]1[/blue]点能量。",
            "Whenever you play a card, lose [blue]1[/blue] Energy.");
        LocOverlayPatcher.RegisterCustomEntry("powers", "STM_GRASP_POWER.smartDescription",
            "每当你打出一张牌，就失去{Amount:energyIcons()}。",
            "Whenever you play a card, lose {Amount:energyIcons()}.");

        LocOverlayPatcher.RegisterCustomEntry("powers", "STM_DOOR_REVIVAL_POWER.title", "门扉复活", "Door Revival");
        LocOverlayPatcher.RegisterCustomEntry("powers", "STM_DOOR_REVIVAL_POWER.description",
            "门扉复活机制的内置能力。",
            "Internal power for Door revival mechanics.");

        // Afflictions (official v0.103.2 text verbatim)
        LocOverlayPatcher.RegisterCustomEntry("afflictions", "STM_DEVOURED_AFFLICTION.title", "吞噬", "Devoured");
        LocOverlayPatcher.RegisterCustomEntry("afflictions", "STM_DEVOURED_AFFLICTION.description",
            "为这张牌添加[gold]消耗[/gold]。",
            "Add [gold]Exhaust[/gold] to this card.");

        LocOverlayPatcher.RegisterCustomEntry("afflictions", "STM_WEIGHTED_AFFLICTION.title", "沉重", "Weighted");
        LocOverlayPatcher.RegisterCustomEntry("afflictions", "STM_WEIGHTED_AFFLICTION.description",
            "打出这张牌时失去{Amount:energyIcons()}。",
            "Lose {Amount:energyIcons()} when this card is played.");
        LocOverlayPatcher.RegisterCustomEntry("afflictions", "STM_WEIGHTED_AFFLICTION.extraCardText",
            "失去{Amount:energyIcons()}。",
            "Lose {Amount:energyIcons()}.");
        _locRegistered = true;
    }

    /// <summary>
    /// Builds an exact programmatic <see cref="NCreatureVisuals"/> matching official v0.99.1 / v0.103.2
    /// <c>doormaker.tscn</c> or <c>door.tscn</c> layout without external .tscn/.ctex import dependencies.
    /// </summary>
    public static NCreatureVisuals CreateCreatureVisuals(string pngResPath, bool isDoor)
    {
        var visuals = new NCreatureVisuals
        {
            Name = isDoor ? "Door" : "Doormaker"
        };

        // Assets are stored at crisp 0.5x of raw 2K source (~490-936px, still >1.35x combat size),
        // so Sprite2D scales are doubled relative to original .tscn values to preserve exact combat dimensions.
        var sprite = new Sprite2D
        {
            Name = "Visuals",
            Position = isDoor ? new Vector2(22f, -217f) : new Vector2(1f, -278f),
            Scale = isDoor ? new Vector2(0.36940756f * 2f, 0.36940756f * 2f) : new Vector2(0.29032356f * 2f, 0.29043055f * 2f),
            Texture = CardPortraitOverlay.TryLoadTexture(pngResPath)
        };
        visuals.AddChild(sprite);
        sprite.Owner = visuals;
        sprite.UniqueNameInOwner = true;

        var bounds = new Control
        {
            Name = "Bounds",
            Position = isDoor ? new Vector2(-170f, -488f) : new Vector2(-256f, -574f),
            Size = isDoor ? new Vector2(357f, 484f) : new Vector2(524f, 579f),
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        visuals.AddChild(bounds);
        bounds.Owner = visuals;
        bounds.UniqueNameInOwner = true;

        var centerPos = new Marker2D
        {
            Name = "CenterPos",
            Position = isDoor ? new Vector2(3f, -274f) : new Vector2(5f, -304f)
        };
        visuals.AddChild(centerPos);
        centerPos.Owner = visuals;
        centerPos.UniqueNameInOwner = true;

        var intentPos = new Marker2D
        {
            Name = "IntentPos",
            Position = isDoor ? new Vector2(29f, -598f) : new Vector2(4f, -673f)
        };
        visuals.AddChild(intentPos);
        intentPos.Owner = visuals;
        intentPos.UniqueNameInOwner = true;

        return visuals;
    }

    /// <summary>
    /// Builds the official animated void card overlay (<c>devoured.tscn</c> or <c>weighted.tscn</c>)
    /// using the live game's built-in <c>res://shaders/afflictions/devoured.gdshader</c>.
    /// </summary>
    public static Control CreateAfflictionOverlay(bool isWeighted)
    {
        var root = new Control
        {
            Name = isWeighted ? "Weighted" : "Devoured",
            MouseFilter = Control.MouseFilterEnum.Ignore
        };

        var rect = new ColorRect
        {
            Name = "VoidOverlay",
            Position = new Vector2(-150f, -211f),
            Size = new Vector2(300f, 422f),
            MouseFilter = Control.MouseFilterEnum.Ignore
        };

        if (ResourceLoader.Exists(DevouredShaderResPath))
        {
            Shader? shader = ResourceLoader.Load<Shader>(DevouredShaderResPath, null, ResourceLoader.CacheMode.Reuse);
            if (shader != null)
            {
                var mat = new ShaderMaterial { Shader = shader };
                mat.SetShaderParameter("edge_intensity", 0.8f);
                mat.SetShaderParameter("pulse_speed", isWeighted ? 1.436f : 0.7f);
                mat.SetShaderParameter("void_width", 0.175f);
                mat.SetShaderParameter("noise_scale", 5.0f);
                mat.SetShaderParameter("void_stretch", 3.0f);
                mat.SetShaderParameter("void_color", isWeighted
                    ? new Color(0.68235296f, 0.21960784f, 0.12156863f, 1.0f)
                    : new Color(0.08f, 0.0f, 0.12f, 1.0f));
                mat.SetShaderParameter("void_edge_color", isWeighted
                    ? new Color(0.7137255f, 0.019607844f, 0.24313726f, 1.0f)
                    : new Color(0.25f, 0.02f, 0.35f, 1.0f));
                mat.SetShaderParameter("corner_radius", 0.055f);
                rect.Material = mat;
            }
        }
        else
        {
            rect.Color = isWeighted
                ? new Color(0.68f, 0.16f, 0.12f, 0.28f)
                : new Color(0.16f, 0.02f, 0.24f, 0.32f);
        }

        root.AddChild(rect);
        return root;
    }

    /// <summary>
    /// Builds the official v0.99.1 <c>doormaker_boss.tscn</c> encounter slot layout
    /// (<c>doormaker</c> and <c>door</c> markers both at (1417, 739)).
    /// </summary>
    public static Control CreateV0991EncounterScene()
    {
        var root = new Control
        {
            Name = "Encounter",
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        root.SetAnchorsPreset(Control.LayoutPreset.FullRect);

        var doormakerSlot = new Marker2D
        {
            Name = "doormaker",
            Position = new Vector2(1417f, 739f)
        };
        root.AddChild(doormakerSlot);

        var doorSlot = new Marker2D
        {
            Name = "door",
            Position = new Vector2(1417f, 739f)
        };
        root.AddChild(doorSlot);

        return root;
    }
}

/// <summary>
/// Faithful restoration of v0.103.2 <c>Devoured</c> affliction (used by Doormaker's Hunger phase).
/// </summary>
public sealed class StmDevouredAffliction : AfflictionModel
{
    private bool _appliedExhaust;

    public bool AppliedExhaust
    {
        get => _appliedExhaust;
        set
        {
            AssertMutable();
            _appliedExhaust = value;
        }
    }

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new[] { HoverTipFactory.FromKeyword(CardKeyword.Exhaust) };

    public override bool CanAfflictCardType(CardType cardType)
    {
        return cardType == CardType.Attack || cardType == CardType.Skill;
    }
}

/// <summary>
/// Faithful restoration of v0.103.2 <c>Weighted</c> affliction (used by Doormaker's Grasp phase).
/// </summary>
public sealed class StmWeightedAffliction : AfflictionModel
{
    public override bool HasExtraCardText => true;

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new[] { HoverTipFactory.ForEnergy(Card) };

    public override async Task OnPlay(PlayerChoiceContext choiceContext, Creature? target)
    {
        await PlayerCmd.LoseEnergy(Amount, Card.Owner);
    }
}

/// <summary>
/// Faithful restoration of v0.103.2 <c>HungerPower</c>:
/// Afflicts all Attacks and Skills with Devoured (adding Exhaust) while active.
/// </summary>
public sealed class StmHungerPower : PowerModel
{
    public override PowerType Type => PowerType.Buff;
    public override PowerStackType StackType => PowerStackType.Single;

    protected override IEnumerable<IHoverTip> ExtraHoverTips => HoverTipFactory.FromAffliction<StmDevouredAffliction>(Amount);

    public override async Task AfterApplied(Creature? applier, CardModel? cardSource)
    {
        if (Owner.CombatState == null)
        {
            return;
        }
        foreach (Creature ally in Owner.CombatState.Allies.ToList())
        {
            if (!ally.IsPlayer || ally.Player?.PlayerCombatState == null)
            {
                continue;
            }
            List<CardModel> targets = ally.Player.PlayerCombatState.AllCards
                .Where(c => c.Type == CardType.Attack || c.Type == CardType.Skill)
                .ToList();
            foreach (CardModel card in targets)
            {
                await AfflictCard(card);
            }
        }
    }

    public override async Task AfterCardEnteredCombat(CardModel card)
    {
        if (card.Affliction == null && (card.Type == CardType.Attack || card.Type == CardType.Skill))
        {
            await AfflictCard(card);
        }
    }

    public override Task AfterRemoved(Creature oldOwner)
    {
        if (oldOwner.CombatState == null)
        {
            return Task.CompletedTask;
        }
        foreach (Creature ally in oldOwner.CombatState.Allies.ToList())
        {
            if (!ally.IsPlayer || ally.Player?.PlayerCombatState == null)
            {
                continue;
            }
            List<CardModel> afflicted = ally.Player.PlayerCombatState.AllCards
                .Where(c => c.Affliction is StmDevouredAffliction)
                .ToList();
            foreach (CardModel card in afflicted)
            {
                if (card.Affliction is StmDevouredAffliction devoured && devoured.AppliedExhaust)
                {
                    CardCmd.RemoveKeyword(card, CardKeyword.Exhaust);
                }
                CardCmd.ClearAffliction(card);
            }
        }
        return Task.CompletedTask;
    }

    private async Task AfflictCard(CardModel card)
    {
        if (card.Affliction == null)
        {
            StmDevouredAffliction? devoured = await CardCmd.Afflict<StmDevouredAffliction>(card, Amount);
            if (devoured != null && !card.Keywords.Contains(CardKeyword.Exhaust))
            {
                CardCmd.ApplyKeyword(card, CardKeyword.Exhaust);
                devoured.AppliedExhaust = true;
            }
        }
    }
}

/// <summary>
/// Faithful restoration of v0.103.2 <c>ScrutinyPower</c>:
/// Prevents drawing additional cards during your turn (allows normal start-of-turn hand draw).
/// </summary>
public sealed class StmScrutinyPower : PowerModel
{
    public override PowerType Type => PowerType.Buff;
    public override PowerStackType StackType => PowerStackType.Single;

    public override bool ShouldDraw(Player player, bool fromHandDraw)
    {
        if (fromHandDraw)
        {
            return true;
        }
        Flash();
        return false;
    }
}

/// <summary>
/// Faithful restoration of v0.103.2 <c>GraspPower</c>:
/// Afflicts all cards with Weighted (lose 1 Energy whenever played) while active.
/// </summary>
public sealed class StmGraspPower : PowerModel
{
    public override PowerType Type => PowerType.Buff;
    public override PowerStackType StackType => PowerStackType.Single;

    protected override IEnumerable<IHoverTip> ExtraHoverTips => new[] { HoverTipFactory.ForEnergy(this) };

    public override async Task AfterApplied(Creature? applier, CardModel? cardSource)
    {
        if (Owner.CombatState == null)
        {
            return;
        }
        foreach (Creature ally in Owner.CombatState.Allies.ToList())
        {
            if (!ally.IsPlayer || ally.Player?.PlayerCombatState == null)
            {
                continue;
            }
            foreach (CardModel card in ally.Player.PlayerCombatState.AllCards.ToList())
            {
                await AfflictCard(card);
            }
        }
    }

    public override async Task AfterCardEnteredCombat(CardModel card)
    {
        if (card.Affliction == null)
        {
            await AfflictCard(card);
        }
    }

    public override Task AfterRemoved(Creature oldOwner)
    {
        if (oldOwner.CombatState == null)
        {
            return Task.CompletedTask;
        }
        foreach (Creature ally in oldOwner.CombatState.Allies.ToList())
        {
            if (!ally.IsPlayer || ally.Player?.PlayerCombatState == null)
            {
                continue;
            }
            List<CardModel> afflicted = ally.Player.PlayerCombatState.AllCards
                .Where(c => c.Affliction is StmWeightedAffliction)
                .ToList();
            foreach (CardModel card in afflicted)
            {
                CardCmd.ClearAffliction(card);
            }
        }
        return Task.CompletedTask;
    }

    private async Task AfflictCard(CardModel card)
    {
        if (card.Affliction == null)
        {
            await CardCmd.Afflict<StmWeightedAffliction>(card, Amount);
        }
    }
}

/// <summary>
/// Faithful restoration of v0.99.1 <c>DoorRevivalPower</c>:
/// Keeps the Door half-dead while spawning The Doormaker, then revives and closes the Door on retreat.
/// </summary>
public sealed class StmDoorRevivalPower : PowerModel
{
    private sealed class Data
    {
        public bool IsHalfDead;
    }

    public override PowerType Type => PowerType.Buff;
    public override PowerStackType StackType => PowerStackType.Single;
    protected override bool IsVisibleInternal => false;

    public bool IsHalfDead => GetInternalData<Data>().IsHalfDead;

    protected override object InitInternalData() => new Data();

    public override Task BeforeDeath(Creature creature)
    {
        if (creature != Owner)
        {
            return Task.CompletedTask;
        }
        GetInternalData<Data>().IsHalfDead = true;
        return Task.CompletedTask;
    }

    public override async Task AfterDeath(
        PlayerChoiceContext choiceContext,
        Creature creature,
        CardModel? source,
        bool wasRemovalPrevented,
        float deathAnimLength)
    {
        if (creature != Owner)
        {
            return;
        }
        if (wasRemovalPrevented)
        {
            GetInternalData<Data>().IsHalfDead = false;
            return;
        }

        var door = (StmLegacyDoor)Owner.Monster!;
        door.PrepareForDeath();
        door.SetMoveImmediate(door.DeadState);
        door.Open();
        await CreatureCmd.Add(door.Doormaker);
        var doormaker = (StmLegacyDoormakerV0991)door.Doormaker.Monster!;
        await doormaker.AnimIn();
    }

    public async Task DoRevive()
    {
        GetInternalData<Data>().IsHalfDead = false;
        var door = (StmLegacyDoor)Owner.Monster!;
        int playerCount = CombatState.Players.Count;
        int currentActIndex = CombatState.RunState.CurrentActIndex;
        decimal amount = Creature.ScaleHpForMultiplayer(Owner.Monster!.MinInitialHp, CombatState.Encounter, playerCount, currentActIndex);
        await CreatureCmd.SetMaxHp(Owner, amount);
        await CreatureCmd.Heal(Owner, Owner.MaxHp);
        door.PrepareForRevival();
        door.Close();
    }

    public override bool ShouldAllowHitting(Creature creature)
    {
        return creature != Owner || !IsHalfDead;
    }

    public override bool ShouldStopCombatFromEnding()
    {
        if (!IsHalfDead)
        {
            return false;
        }
        var door = (StmLegacyDoor)Owner.Monster!;
        return door.Doormaker.IsAlive;
    }

    public override bool ShouldCreatureBeRemovedFromCombatAfterDeath(Creature creature)
    {
        if (creature == Owner)
        {
            return false;
        }
        var door = (StmLegacyDoor)Owner.Monster!;
        if (creature == door.Doormaker && !Owner.CombatState!.ContainsCreature(creature))
        {
            return false;
        }
        return true;
    }

    public override bool ShouldPowerBeRemovedAfterOwnerDeath() => false;
}

/// <summary>
/// Faithful restoration of v0.103.2 3-Phase Act 3 Boss <c>Doormaker</c>:
/// Starts as closed Door (infinite HP), opens on Turn 1 into Hunger -> Scrutiny -> Grasp cycling phases.
/// Verified line-for-line against decompiled v0.103.2 Doormaker.cs.
/// </summary>
public sealed class StmLegacyDoormakerV1032 : MonsterModel
{
    private const string MusicTrackName = "queen_progress";
    private const int GraspHitCount = 2;

    private int _originalHp;
    private bool _isPortalOpen;

    public override bool ShouldShowInCompendium => false;

    public override IEnumerable<string> AssetPaths => Array.Empty<string>();

    public override LocString Title => !IsPortalOpen
        ? L10NMonsterLookup("STM_LEGACY_DOOR.name")
        : L10NMonsterLookup("STM_LEGACY_DOORMAKER_V1032.name");

    public override int MinInitialHp => AscensionHelper.GetValueIfAscension(AscensionLevel.ToughEnemies, 512, 489);
    public override int MaxInitialHp => MinInitialHp;

    public int HungerDamage => AscensionHelper.GetValueIfAscension(AscensionLevel.DeadlyEnemies, 35, 30);
    public int ScrutinyDamage => AscensionHelper.GetValueIfAscension(AscensionLevel.DeadlyEnemies, 26, 24);
    public int GraspDamage => AscensionHelper.GetValueIfAscension(AscensionLevel.DeadlyEnemies, 11, 10);
    public int GraspStrengthGain => AscensionHelper.GetValueIfAscension(AscensionLevel.DeadlyEnemies, 4, 3);

    public override DamageSfxType TakeDamageSfxType => DamageSfxType.Armor;

    private int OriginalHp
    {
        get => _originalHp;
        set
        {
            AssertMutable();
            _originalHp = value;
        }
    }

    private bool IsPortalOpen
    {
        get => _isPortalOpen;
        set
        {
            AssertMutable();
            _isPortalOpen = value;
        }
    }

    public override async Task AfterAddedToRoom()
    {
        await base.AfterAddedToRoom();
        OriginalHp = Creature.MaxHp;
        await CreatureCmd.SetMaxAndCurrentHp(Creature, 999999999m);
        Creature.HpDisplay = HpDisplay.InfiniteWithoutNumbers;
    }

    protected override MonsterMoveStateMachine GenerateMoveStateMachine()
    {
        var openMove = new MoveState("DRAMATIC_OPEN_MOVE", DramaticOpenMove, new SummonIntent());
        var hungerMove = new MoveState("HUNGER_MOVE", HungerMove, new SingleAttackIntent(HungerDamage));
        var scrutinyMove = new MoveState("SCRUTINY_MOVE", ScrutinyMove, new SingleAttackIntent(ScrutinyDamage));
        var graspMove = new MoveState("GRASP_MOVE", GraspMove, new MultiAttackIntent(GraspDamage, GraspHitCount), new BuffIntent());

        openMove.FollowUpState = hungerMove;
        hungerMove.FollowUpState = scrutinyMove;
        scrutinyMove.FollowUpState = graspMove;
        graspMove.FollowUpState = hungerMove;

        return new MonsterMoveStateMachine(new MonsterState[] { openMove, hungerMove, scrutinyMove, graspMove }, openMove);
    }

    private async Task DramaticOpenMove(IReadOnlyList<Creature> targets)
    {
        IsPortalOpen = true;
        await CreatureCmd.SetMaxAndCurrentHp(Creature, OriginalHp);
        foreach (PowerModel power in Creature.Powers.ToList())
        {
            await PowerCmd.Remove(power);
        }
        Creature.HpDisplay = HpDisplay.Normal;
        await SwapPhasePower<StmHungerPower>();
        UpdateVisual(LegacyDoormakerAssets.DoormakerHungerResPath);
        await Cmd.CustomScaledWait(0.2f, 0.6f);
        TalkCmd.Play(L10NMonsterLookup("STM_LEGACY_DOORMAKER_V1032.moves.DRAMATIC_OPEN.speakLine"), Creature, VfxColor.Purple);
        await Cmd.CustomScaledWait(0.2f, 0.6f);
        NRunMusicController.Instance?.UpdateMusicParameter(MusicTrackName, 1f);
    }

    private async Task HungerMove(IReadOnlyList<Creature> targets)
    {
        await DamageCmd.Attack(HungerDamage).FromMonster(this).WithAttackerAnim("Attack", 0.15f)
            .WithHitFx("vfx/vfx_attack_blunt")
            .Execute(null);
        await SwapPhasePower<StmScrutinyPower>();
        await Cmd.Wait(0.2f);
        UpdateVisual(LegacyDoormakerAssets.DoormakerScrutinyResPath);
    }

    private async Task ScrutinyMove(IReadOnlyList<Creature> targets)
    {
        await DamageCmd.Attack(ScrutinyDamage).FromMonster(this).WithAttackerAnim("Attack", 0.15f)
            .WithHitFx("vfx/vfx_bite")
            .Execute(null);
        await SwapPhasePower<StmGraspPower>();
        await Cmd.Wait(0.2f);
        UpdateVisual(LegacyDoormakerAssets.DoormakerGraspResPath);
    }

    private async Task GraspMove(IReadOnlyList<Creature> targets)
    {
        await DamageCmd.Attack(GraspDamage).WithHitCount(GraspHitCount).FromMonster(this)
            .WithAttackerAnim("Attack", 0.15f)
            .WithHitFx("vfx/vfx_attack_blunt")
            .Execute(null);
        await PowerCmd.Apply<StrengthPower>(new ThrowingPlayerChoiceContext(), Creature, GraspStrengthGain, Creature, null);
        await SwapPhasePower<StmHungerPower>();
        await Cmd.Wait(0.2f);
        UpdateVisual(LegacyDoormakerAssets.DoormakerHungerResPath);
    }

    private async Task SwapPhasePower<T>() where T : PowerModel
    {
        if (Creature.HasPower<StmHungerPower>())
        {
            await PowerCmd.Remove<StmHungerPower>(Creature);
        }
        if (Creature.HasPower<StmScrutinyPower>())
        {
            await PowerCmd.Remove<StmScrutinyPower>(Creature);
        }
        if (Creature.HasPower<StmGraspPower>())
        {
            await PowerCmd.Remove<StmGraspPower>(Creature);
        }
        await PowerCmd.Apply<T>(new ThrowingPlayerChoiceContext(), Creature, 1m, Creature, null);
    }

    private void UpdateVisual(string resPath)
    {
        NCreature? nCreature = NCombatRoom.Instance?.GetCreatureNode(Creature);
        if (nCreature?.Visuals?.GetCurrentBody() is Sprite2D sprite)
        {
            Texture2D? tex = CardPortraitOverlay.TryLoadTexture(resPath);
            if (tex != null)
            {
                sprite.Texture = tex;
            }
            Vector2 scale = sprite.Scale;
            Tween tween = nCreature.CreateTween();
            tween.TweenProperty(sprite, "scale", scale, 1.2).From(scale * 0.5f)
                .SetEase(Tween.EaseType.Out).SetTrans(Tween.TransitionType.Sine);
            tween.Parallel().TweenProperty(sprite, "modulate", Colors.White, 0.5).From(Colors.Black);
        }
    }

    public override Task AfterDeath(
        PlayerChoiceContext choiceContext,
        Creature creature,
        CardModel? source,
        bool wasRemovalPrevented,
        float deathAnimLength)
    {
        if (creature == Creature)
        {
            NRunMusicController.Instance?.UpdateMusicParameter(MusicTrackName, 5f);
        }
        return Task.CompletedTask;
    }
}

/// <summary>
/// Faithful restoration of v0.99.1 <c>Door</c> companion monster for EA Launch Doormaker fight.
/// Verified line-for-line against decompiled v0.99.1 Door.cs.
/// </summary>
public sealed class StmLegacyDoor : MonsterModel
{
    private MoveState? _dramaticOpenMove;
    private MoveState _deadState = null!;
    private Creature? _doormaker;

    public override bool ShouldShowInCompendium => false;
    public override IEnumerable<string> AssetPaths => Array.Empty<string>();

    public override int MinInitialHp => AscensionHelper.GetValueIfAscension(AscensionLevel.ToughEnemies, 165, 155);
    public override int MaxInitialHp => MinInitialHp;

    public int DramaticOpenDamage => AscensionHelper.GetValueIfAscension(AscensionLevel.DeadlyEnemies, 28, 25);
    public int EnforceDamage => 20;
    public int EnforceStrength => AscensionHelper.GetValueIfAscension(AscensionLevel.DeadlyEnemies, 4, 3);
    public int DoorSlamDamage => 15;
    public int DoorSlamRepeat => 2;

    public override DamageSfxType TakeDamageSfxType => DamageSfxType.ArmorBig;
    public override bool ShouldDisappearFromDoom => false;

    public MoveState DeadState
    {
        get => _deadState;
        private set
        {
            AssertMutable();
            _deadState = value;
        }
    }

    public Creature Doormaker
    {
        get => _doormaker ?? throw new InvalidOperationException("Doormaker creature was accessed before initialization.");
        private set
        {
            AssertMutable();
            _doormaker = value;
        }
    }

    public override async Task AfterAddedToRoom()
    {
        await base.AfterAddedToRoom();
        await PowerCmd.Apply<StmDoorRevivalPower>(new ThrowingPlayerChoiceContext(), Creature, 1m, Creature, null);
        var doormakerModel = (StmLegacyDoormakerV0991)ModelDb.Monster<StmLegacyDoormakerV0991>().ToMutable();
        Doormaker = CombatState.CreateCreature(doormakerModel, CombatSide.Enemy, "doormaker");
    }

    public void PrepareForRevival()
    {
        if (_dramaticOpenMove != null)
        {
            DeadState.FollowUpState = _dramaticOpenMove;
        }
    }

    public void PrepareForDeath()
    {
        DeadState.FollowUpState = DeadState;
    }

    protected override MonsterMoveStateMachine GenerateMoveStateMachine()
    {
        _dramaticOpenMove = new MoveState("DRAMATIC_OPEN_MOVE", DramaticOpenMove, new SingleAttackIntent(DramaticOpenDamage));
        var enforceMove = new MoveState("ENFORCE_MOVE", EnforceMove, new SingleAttackIntent(EnforceDamage), new BuffIntent());
        var slamMove = new MoveState("DOOR_SLAM_MOVE", DoorSlamMove, new MultiAttackIntent(DoorSlamDamage, DoorSlamRepeat));
        DeadState = new MoveState("DEAD_MOVE", DeadMove);
        DeadState.FollowUpState = DeadState;

        _dramaticOpenMove.FollowUpState = slamMove;
        slamMove.FollowUpState = enforceMove;
        enforceMove.FollowUpState = _dramaticOpenMove;

        return new MonsterMoveStateMachine(new MonsterState[] { _dramaticOpenMove, enforceMove, slamMove, DeadState }, _dramaticOpenMove);
    }

    private static Task DeadMove(IReadOnlyList<Creature> targets) => Task.CompletedTask;

    private async Task DramaticOpenMove(IReadOnlyList<Creature> targets)
    {
        await DamageCmd.Attack(DramaticOpenDamage).FromMonster(this).WithAttackerAnim("Attack", 0.15f)
            .WithHitFx("vfx/vfx_attack_blunt")
            .Execute(null);
    }

    private async Task EnforceMove(IReadOnlyList<Creature> targets)
    {
        await DamageCmd.Attack(EnforceDamage).FromMonster(this).WithAttackerAnim("Attack", 0.15f)
            .WithHitFx("vfx/vfx_attack_blunt")
            .Execute(null);
        await PowerCmd.Apply<StrengthPower>(new ThrowingPlayerChoiceContext(), Creature, EnforceStrength, Creature, null);
    }

    private async Task DoorSlamMove(IReadOnlyList<Creature> targets)
    {
        await DamageCmd.Attack(DoorSlamDamage).WithHitCount(DoorSlamRepeat).FromMonster(this)
            .WithAttackerAnim("Attack", 0.15f)
            .WithHitFx("vfx/vfx_attack_blunt")
            .Execute(null);
    }

    public void Close()
    {
        NCombatRoom.Instance?.GetCreatureNode(Creature)?.SetVisible(true);
    }

    public void Open()
    {
        NCombatRoom.Instance?.GetCreatureNode(Creature)?.SetVisible(false);
    }
}

/// <summary>
/// Faithful restoration of v0.99.1 EA Launch <c>Doormaker</c> emerging when <see cref="StmLegacyDoor"/> breaks.
/// Verified line-for-line against decompiled v0.99.1 Doormaker.cs.
/// </summary>
public sealed class StmLegacyDoormakerV0991 : MonsterModel
{
    private const string MusicTrackName = "queen_progress";

    private static readonly string[] VisualPaths =
    {
        LegacyDoormakerAssets.DoormakerScrutinyResPath,
        LegacyDoormakerAssets.DoormakerHungerResPath,
        LegacyDoormakerAssets.DoormakerGraspResPath
    };

    private static readonly List<string> WhatIsItLines = new()
    {
        "STM_LEGACY_DOORMAKER_V0991.moves.WHAT_IS_IT.speakLine1",
        "STM_LEGACY_DOORMAKER_V0991.moves.WHAT_IS_IT.speakLine2"
    };

    private int _timesGotBackIn;

    public override bool ShouldShowInCompendium => false;
    public override IEnumerable<string> AssetPaths => Array.Empty<string>();

    public override int MinInitialHp => AscensionHelper.GetValueIfAscension(AscensionLevel.ToughEnemies, 512, 489);
    public override int MaxInitialHp => MinInitialHp;

    internal int LaserBeamDamage => AscensionHelper.GetValueIfAscension(AscensionLevel.DeadlyEnemies, 34, 31);
    internal int GetBackInMoveDamage => AscensionHelper.GetValueIfAscension(AscensionLevel.DeadlyEnemies, 45, 40);
    internal int StrengthScale => AscensionHelper.GetValueIfAscension(AscensionLevel.DeadlyEnemies, 4, 3);
    internal int DoorHpScale => AscensionHelper.GetValueIfAscension(AscensionLevel.ToughEnemies, 25, 20);

    public override DamageSfxType TakeDamageSfxType => DamageSfxType.Armor;

    public int TimesGotBackIn
    {
        get => _timesGotBackIn;
        private set
        {
            AssertMutable();
            _timesGotBackIn = value;
        }
    }

    protected override MonsterMoveStateMachine GenerateMoveStateMachine()
    {
        var whatIsIt = new MoveState("WHAT_IS_IT_MOVE", WhatIsItMove, new StunIntent());
        var beam = new MoveState("BEAM_MOVE", BeamMove, new SingleAttackIntent(LaserBeamDamage));
        var getBackIn = new MoveState("GET_BACK_IN_MOVE", GetBackInMove, new SingleAttackIntent(GetBackInMoveDamage), new BuffIntent(), new EscapeIntent());

        whatIsIt.FollowUpState = beam;
        beam.FollowUpState = getBackIn;
        getBackIn.FollowUpState = getBackIn;

        return new MonsterMoveStateMachine(new MonsterState[] { whatIsIt, beam, getBackIn }, whatIsIt);
    }

    private Task WhatIsItMove(IReadOnlyList<Creature> targets)
    {
        Creature? door = Creature.CombatState?.GetTeammatesOf(Creature).FirstOrDefault(c => c.Monster is StmLegacyDoor);
        bool doorAliveOrHalfDead = door != null && (!door.IsDead || (door.GetPower<StmDoorRevivalPower>()?.IsHalfDead ?? false));
        LocString line = doorAliveOrHalfDead
            ? L10NMonsterLookup(Rng.NextItem(WhatIsItLines) ?? WhatIsItLines[0])
            : L10NMonsterLookup("STM_LEGACY_DOORMAKER_V0991.moves.WHAT_IS_IT.deadDoorSpeakLine");
        TalkCmd.Play(line, Creature, VfxColor.White);
        return Task.CompletedTask;
    }

    private async Task BeamMove(IReadOnlyList<Creature> targets)
    {
        await DamageCmd.Attack(LaserBeamDamage).FromMonster(this).WithAttackerAnim("Attack", 0.15f)
            .WithHitFx("vfx/vfx_attack_blunt")
            .Execute(null);
    }

    private async Task GetBackInMove(IReadOnlyList<Creature> targets)
    {
        await DamageCmd.Attack(GetBackInMoveDamage).FromMonster(this).WithAttackerAnim("Attack", 0.15f)
            .WithHitFx("vfx/vfx_attack_blunt")
            .Execute(null);
        if (Creature.IsDead)
        {
            return;
        }

        await PowerCmd.Apply<StrengthPower>(new ThrowingPlayerChoiceContext(), Creature, 5m, Creature, null);
        TimesGotBackIn++;

        Creature? door = Creature.CombatState?.GetTeammatesOf(Creature).FirstOrDefault(c => c.Monster is StmLegacyDoor);
        if (door != null)
        {
            StmDoorRevivalPower? revival = door.GetPower<StmDoorRevivalPower>();
            if (revival != null)
            {
                await revival.DoRevive();
            }

            // Faithful equivalent of v0.99.1 PowerCmd.SetAmount<StrengthPower>(door, StrengthScale * TimesGotBackIn, Creature, null)
            int targetStrength = StrengthScale * TimesGotBackIn;
            int currentStrength = door.GetPowerAmount<StrengthPower>();
            int delta = targetStrength - currentStrength;
            if (delta != 0)
            {
                await PowerCmd.Apply<StrengthPower>(new ThrowingPlayerChoiceContext(), door, delta, Creature, null);
            }

            await CreatureCmd.SetMaxAndCurrentHp(door, door.MaxHp + DoorHpScale * TimesGotBackIn);
            await Cmd.Wait(0.25f);
            await AnimOut();
            CombatManager.Instance.RemoveCreature(Creature);
            CombatState.RemoveCreature(Creature, unattach: false);
            await Cmd.Wait(0.25f);
        }
        else
        {
            TalkCmd.Play(L10NMonsterLookup("STM_LEGACY_DOORMAKER_V0991.moves.GET_BACK_IN.deadDoorSpeakLine"), Creature, VfxColor.White);
            await AnimOut();
            await CreatureCmd.Escape(Creature, removeCreatureNode: false);
        }
    }

    internal static async Task<bool> FinishedInRoom(Tween tween, Node owner, Node room)
    {
        return await tween.AwaitFinished(owner) == TweenOutcome.Finished &&
            GodotObject.IsInstanceValid(owner) && !owner.IsQueuedForDeletion() &&
            GodotObject.IsInstanceValid(room) && !room.IsQueuedForDeletion() && room.IsAncestorOf(owner);
    }

    private static async Task<bool> FinishedInCombat(Tween tween, NCreature owner, NCombatRoom room) =>
        await FinishedInRoom(tween, owner, room) && room == NCombatRoom.Instance && room.GetCreatureNode(owner.Entity) == owner;

    private static async Task RemoveCreatureWhenDone(NCombatRoom room, NCreature creatureNode, Tween tween)
    {
        if (!await FinishedInCombat(tween, creatureNode, room)) return;
        room.RemoveCreatureNode(creatureNode);
        creatureNode.QueueFreeSafely();
    }

    private async Task AnimOut()
    {
        var room = NCombatRoom.Instance;
        if (room?.GetCreatureNode(Creature) is { } nCreature)
        {
            Vector2 scale = nCreature.Visuals.Body.Scale;
            nCreature.SetIsInteractable(false, changeVisibilityImmediately: false);
            Tween tween = nCreature.CreateTween();
            tween.TweenProperty(nCreature.Visuals.Body, "scale", scale * 0.5f, 1.2)
                .SetEase(Tween.EaseType.Out).SetTrans(Tween.TransitionType.Sine);
            tween.Parallel().TweenProperty(nCreature.Visuals.Body, "modulate", Colors.Black, 0.25).From(Colors.White);
            tween.Parallel().TweenProperty(nCreature.Visuals.Body, "modulate", Colors.Transparent, 0.25).From(Colors.Black)
                .SetDelay(0.25);
            _ = TaskHelper.RunSafely(RemoveCreatureWhenDone(room, nCreature, tween));
            await Cmd.CustomScaledWait(0.2f, 0.6f);
        }
    }

    public override Task AfterDeath(
        PlayerChoiceContext choiceContext,
        Creature creature,
        CardModel? source,
        bool wasRemovalPrevented,
        float deathAnimLength)
    {
        if (creature == Creature)
        {
            NRunMusicController.Instance?.UpdateMusicParameter(MusicTrackName, 5f);
        }
        return Task.CompletedTask;
    }

    public async Task AnimIn()
    {
        var room = NCombatRoom.Instance;
        NRunMusicController.Instance?.UpdateMusicParameter(MusicTrackName, 1f);
        if (room?.GetCreatureNode(Creature) is { } nCreature)
        {
            Vector2 scale = nCreature.Visuals.Body.Scale;
            if (nCreature.Visuals.Body is Sprite2D sprite)
            {
                Texture2D? tex = CardPortraitOverlay.TryLoadTexture(VisualPaths[TimesGotBackIn % VisualPaths.Length]);
                if (tex != null)
                {
                    sprite.Texture = tex;
                }
            }
            Tween tween = nCreature.CreateTween();
            tween.TweenProperty(nCreature.Visuals.Body, "scale", scale, 1.2).From(scale * 0.5f)
                .SetEase(Tween.EaseType.Out).SetTrans(Tween.TransitionType.Sine);
            tween.Parallel().TweenProperty(nCreature.Visuals.Body, "modulate", Colors.Black, 0.25).From(Colors.Transparent);
            tween.Parallel().TweenProperty(nCreature.Visuals.Body, "modulate", Colors.White, 0.25).From(Colors.Black)
                .SetDelay(0.25);
            _ = TaskHelper.RunSafely(PlayLineAfterAnimIn(room, nCreature, tween));
            await Cmd.CustomScaledWait(0.2f, 0.6f);
        }
    }

    private async Task PlayLineAfterAnimIn(NCombatRoom room, NCreature creatureNode, Tween tween)
    {
        if (!await FinishedInCombat(tween, creatureNode, room) || Creature.CombatState == null)
        {
            return;
        }
        Creature? door = Creature.CombatState.GetTeammatesOf(Creature).FirstOrDefault(c => c.Monster is StmLegacyDoor);
        bool doorMissing = door == null || (door.IsDead && !(door.GetPower<StmDoorRevivalPower>()?.IsHalfDead ?? false));
        LocString line = doorMissing
            ? L10NMonsterLookup("STM_LEGACY_DOORMAKER_V0991.moves.WHAT_IS_IT.deadDoorSpeakLine")
            : TimesGotBackIn == 0
                ? L10NMonsterLookup("STM_LEGACY_DOORMAKER_V0991.moves.WHAT_IS_IT.speakLineInitial")
                : L10NMonsterLookup(Rng.NextItem(WhatIsItLines) ?? WhatIsItLines[0]);
        TalkCmd.Play(line, Creature, VfxColor.White);
    }
}
