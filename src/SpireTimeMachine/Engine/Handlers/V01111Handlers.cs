using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History.Entries;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.CardPools;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Enchantments;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;
using MegaCrit.Sts2.Core.MonsterMoves.MonsterMoveStateMachine;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Vfx;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.ValueProps;

namespace SpireTimeMachine.Engine.Handlers;

/// <summary>
/// v0.111.1 -> v0.107.1: Meat Cleaver's Cook rest site option grants +9 Max HP instead of +5.
/// </summary>
public sealed class MeatCleaverV01071Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;
    private static readonly MethodInfo? RestSiteOwnerGetter = AccessTools.PropertyGetter(typeof(RestSiteOption), "Owner");

    public string HandlerId => "RELIC.MEAT_CLEAVER@0.107.1";
    public string EntityId => "RELIC.MEAT_CLEAVER";
    public string TargetVersion => "0.107.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (RestSiteOwnerGetter == null)
        {
            reason = "Missing RestSiteOption.Owner getter.";
            return false;
        }
        if (AccessTools.PropertyGetter(typeof(CookRestSiteOption), nameof(CookRestSiteOption.Description)) == null)
        {
            reason = "Missing CookRestSiteOption.Description getter.";
            return false;
        }
        if (AccessTools.Method(typeof(CookRestSiteOption), nameof(CookRestSiteOption.OnSelect), Type.EmptyTypes) == null)
        {
            reason = "Missing CookRestSiteOption.OnSelect.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        MethodInfo descGetter = AccessTools.PropertyGetter(typeof(CookRestSiteOption), nameof(CookRestSiteOption.Description))!;
        harmony.Patch(descGetter, postfix: new HarmonyMethod(typeof(MeatCleaverV01071Handler), nameof(AfterGetDescription)));

        MethodInfo onSelect = AccessTools.Method(typeof(CookRestSiteOption), nameof(CookRestSiteOption.OnSelect), Type.EmptyTypes)!;
        harmony.Patch(onSelect, prefix: new HarmonyMethod(typeof(MeatCleaverV01071Handler), nameof(BeforeOnSelect)));
    }

    private static void AfterGetDescription(CookRestSiteOption __instance, LocString __result)
    {
        if (_isActive() && __instance.IsEnabled && __result != null)
        {
            __result.Add("MaxHp", 9m);
        }
    }

    private static bool BeforeOnSelect(CookRestSiteOption __instance, ref Task<bool> __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalOnSelect(__instance);
        return false;
    }

    private static async Task<bool> RunHistoricalOnSelect(CookRestSiteOption option)
    {
        var owner = (Player)RestSiteOwnerGetter!.Invoke(option, null)!;
        var prefs = new CardSelectorPrefs(CardSelectorPrefs.RemoveSelectionPrompt, 2)
        {
            Cancelable = true,
            RequireManualConfirmation = true
        };

        IEnumerable<CardModel> chosen = await CardSelectCmd.FromDeckForRemoval(owner, prefs);
        if (!chosen.Any())
        {
            return false;
        }

        foreach (CardModel card in chosen)
        {
            await CardPileCmd.RemoveFromDeck(card);
        }

        await CreatureCmd.GainMaxHp(owner.Creature, 9m);
        return true;
    }
}

/// <summary>
/// v0.111.1 -> v0.107.1: History Course repeats the last played Attack OR Skill from the previous turn
/// (instead of Attacks only).
/// </summary>
public sealed class HistoryCourseV01071Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "RELIC.HISTORY_COURSE@0.107.1";
    public string EntityId => "RELIC.HISTORY_COURSE";
    public string TargetVersion => "0.107.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(HistoryCourse), nameof(HistoryCourse.AfterAutoPrePlayPhaseEntered), new[] { typeof(PlayerChoiceContext), typeof(Player) }) == null)
        {
            reason = "Missing HistoryCourse.AfterAutoPrePlayPhaseEntered.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        MethodInfo method = AccessTools.Method(typeof(HistoryCourse), nameof(HistoryCourse.AfterAutoPrePlayPhaseEntered), new[] { typeof(PlayerChoiceContext), typeof(Player) })!;
        harmony.Patch(method, prefix: new HarmonyMethod(typeof(HistoryCourseV01071Handler), nameof(BeforeAfterAutoPrePlayPhaseEntered)));
    }

    private static bool BeforeAfterAutoPrePlayPhaseEntered(
        HistoryCourse __instance,
        PlayerChoiceContext choiceContext,
        Player player,
        ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalReplay(__instance, choiceContext, player);
        return false;
    }

    private static async Task RunHistoricalReplay(HistoryCourse relic, PlayerChoiceContext choiceContext, Player player)
    {
        if (player != relic.Owner || relic.Owner.PlayerCombatState == null || relic.Owner.PlayerCombatState.TurnNumber == 1)
        {
            return;
        }

        CardModel? lastCard = CombatManager.Instance.History.CardPlaysFinished
            .LastOrDefault(e =>
                e.CardPlay.Player == relic.Owner &&
                e.HappenedLastPlayerTurn(relic.Owner) &&
                (e.CardPlay.Card.Type == CardType.Attack || e.CardPlay.Card.Type == CardType.Skill) &&
                !e.CardPlay.Card.IsDupe)
            ?.CardPlay.Card;

        if (lastCard != null)
        {
            relic.Flash();
            await CardCmd.AutoPlay(choiceContext, lastCard.CreateDupe(player), null);
        }
    }
}

/// <summary>
/// v0.111.1 -> v0.107.1: Tracking applies 100 stacks of TrackingPower (double damage to Weak enemies)
/// instead of 50 (+50% damage).
/// </summary>
public sealed class TrackingV01071Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.TRACKING@0.107.1";
    public string EntityId => "CARD.TRACKING";
    public string TargetVersion => "0.107.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(Tracking), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null)
        {
            reason = "Missing Tracking.OnPlay.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        MethodInfo onPlay = AccessTools.Method(typeof(Tracking), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!;
        harmony.Patch(onPlay, prefix: new HarmonyMethod(typeof(TrackingV01071Handler), nameof(BeforeOnPlay)));
    }

    private static bool BeforeOnPlay(Tracking __instance, PlayerChoiceContext choiceContext, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalOnPlay(__instance, choiceContext);
        return false;
    }

    private static async Task RunHistoricalOnPlay(Tracking card, PlayerChoiceContext choiceContext)
    {
        await CreatureCmd.TriggerAnim(card.Owner.Creature, "PowerUp", card.Owner.Character.PowerUpAnimDelay);
        await PowerCmd.Apply<TrackingPower>(choiceContext, card.Owner.Creature, 100m, card.Owner.Creature, card);
    }
}

/// <summary>
/// v0.111.1 -> v0.107.1: Rocket Punch reduces its cost to 0 until played whenever you create a Status
/// (instead of reducing cost by 1).
/// </summary>
public sealed class RocketPunchV01071Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.ROCKET_PUNCH@0.107.1";
    public string EntityId => "CARD.ROCKET_PUNCH";
    public string TargetVersion => "0.107.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(RocketPunch), nameof(RocketPunch.AfterCardGeneratedForCombat), new[] { typeof(CardModel), typeof(Player) }) == null)
        {
            reason = "Missing RocketPunch.AfterCardGeneratedForCombat.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        MethodInfo method = AccessTools.Method(typeof(RocketPunch), nameof(RocketPunch.AfterCardGeneratedForCombat), new[] { typeof(CardModel), typeof(Player) })!;
        harmony.Patch(method, prefix: new HarmonyMethod(typeof(RocketPunchV01071Handler), nameof(BeforeAfterCardGeneratedForCombat)));
    }

    private static bool BeforeAfterCardGeneratedForCombat(RocketPunch __instance, CardModel card, Player? creator, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        if (creator == __instance.Owner && card.Owner == __instance.Owner && card.Type == CardType.Status)
        {
            __instance.EnergyCost.SetUntilPlayed(0);
        }

        __result = Task.CompletedTask;
        return false;
    }
}

/// <summary>
/// v0.111.1 -> v0.107.1: MechaKnight's Flamethrower move only adds 4 Burns to Hand
/// and deals no attack damage (intent displays only StatusIntent(4)).
/// </summary>
public sealed class MechaKnightV01071Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;
    private static readonly MethodInfo? MoveStateIntentsSetter = AccessTools.PropertySetter(typeof(MoveState), nameof(MoveState.Intents));

    public string HandlerId => "MONSTER.MECHA_KNIGHT@0.107.1";
    public string EntityId => "MONSTER.MECHA_KNIGHT";
    public string TargetVersion => "0.107.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (MoveStateIntentsSetter == null)
        {
            reason = "Missing MoveState.Intents setter.";
            return false;
        }
        if (AccessTools.Method(typeof(MechaKnight), "GenerateMoveStateMachine", Type.EmptyTypes) == null)
        {
            reason = "Missing MechaKnight.GenerateMoveStateMachine.";
            return false;
        }
        if (AccessTools.Method(typeof(MechaKnight), "FlamethrowerMove", new[] { typeof(IReadOnlyList<Creature>) }) == null)
        {
            reason = "Missing MechaKnight.FlamethrowerMove.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        MethodInfo genMachine = AccessTools.Method(typeof(MechaKnight), "GenerateMoveStateMachine", Type.EmptyTypes)!;
        harmony.Patch(genMachine, postfix: new HarmonyMethod(typeof(MechaKnightV01071Handler), nameof(AfterGenerateMoveStateMachine)));

        MethodInfo flameMove = AccessTools.Method(typeof(MechaKnight), "FlamethrowerMove", new[] { typeof(IReadOnlyList<Creature>) })!;
        harmony.Patch(flameMove, prefix: new HarmonyMethod(typeof(MechaKnightV01071Handler), nameof(BeforeFlamethrowerMove)));
    }

    private static void AfterGenerateMoveStateMachine(MonsterMoveStateMachine __result)
    {
        if (!_isActive())
        {
            return;
        }

        if (__result.States.TryGetValue("FLAMETHROWER_MOVE", out MonsterState? state) && state is MoveState moveState)
        {
            MoveStateIntentsSetter?.Invoke(moveState, new object[] { new AbstractIntent[] { new StatusIntent(4) } });
        }
    }

    private static bool BeforeFlamethrowerMove(MechaKnight __instance, IReadOnlyList<Creature> targets, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalFlamethrower(__instance, targets);
        return false;
    }

    private static async Task RunHistoricalFlamethrower(MechaKnight monster, IReadOnlyList<Creature> targets)
    {
        SfxCmd.Play("event:/sfx/enemy/enemy_attacks/mechaknight/mechaknight_flamethrower");
        await CreatureCmd.TriggerAnim(monster.Creature, "flamethrower", 1.5f);
        await CardPileCmd.AddToCombatAndPreview<Burn>(targets, PileType.Hand, 4, null);
    }
}

/// <summary>
/// v0.111.1 -> v0.107.1: Hyperbeam deals 28(36) AOE damage (via DataCardPatcher)
/// and permanently removes 3 Focus instead of applying temporary HyperbeamFocusDownPower.
/// </summary>
public sealed class HyperbeamV01071Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.HYPERBEAM@0.107.1";
    public string EntityId => "CARD.HYPERBEAM";
    public string TargetVersion => "0.107.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(Hyperbeam), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null)
        {
            reason = "Missing Hyperbeam.OnPlay.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        MethodInfo onPlay = AccessTools.Method(typeof(Hyperbeam), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!;
        harmony.Patch(onPlay, prefix: new HarmonyMethod(typeof(HyperbeamV01071Handler), nameof(BeforeOnPlay)));
    }

    private static bool BeforeOnPlay(Hyperbeam __instance, PlayerChoiceContext choiceContext, CardPlay cardPlay, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalOnPlay(__instance, choiceContext, cardPlay);
        return false;
    }

    private static async Task RunHistoricalOnPlay(Hyperbeam card, PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        await DamageCmd.Attack(card.DynamicVars.Damage.BaseValue)
            .FromCard(card, cardPlay)
            .TargetingAllOpponents(card.CombatState!)
            .WithAttackerAnim("Cast", 0.5f)
            .BeforeDamage(async () =>
            {
                List<Creature> enemies = card.CombatState!.Enemies.Where(e => e.IsAlive).ToList();
                if (enemies.Count == 0)
                {
                    return;
                }

                NHyperbeamVfx? beam = NHyperbeamVfx.Create(card.Owner.Creature, enemies.Last());
                if (beam != null)
                {
                    NCombatRoom.Instance?.CombatVfxContainer.AddChildSafely(beam);
                    await Cmd.Wait(0.5f);
                }

                foreach (Creature enemy in enemies)
                {
                    NHyperbeamImpactVfx? impact = NHyperbeamImpactVfx.Create(card.Owner.Creature, enemy);
                    if (impact != null)
                    {
                        NCombatRoom.Instance?.CombatVfxContainer.AddChildSafely(impact);
                    }
                }
            })
            .Execute(choiceContext);

        await PowerCmd.Apply<FocusPower>(
            choiceContext,
            card.Owner.Creature,
            -card.DynamicVars["FocusPower"].BaseValue,
            card.Owner.Creature,
            card);
    }
}

/// <summary>
/// v0.111.1 -> v0.107.1: Regalite grants 2 Block (via DataRelicPatcher) EVERY time you create a card,
/// removing the once-per-turn cap.
/// </summary>
public sealed class RegaliteV01071Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "RELIC.REGALITE@0.107.1";
    public string EntityId => "RELIC.REGALITE";
    public string TargetVersion => "0.107.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(Regalite), nameof(Regalite.AfterCardGeneratedForCombat), new[] { typeof(CardModel), typeof(Player) }) == null)
        {
            reason = "Missing Regalite.AfterCardGeneratedForCombat.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        MethodInfo method = AccessTools.Method(typeof(Regalite), nameof(Regalite.AfterCardGeneratedForCombat), new[] { typeof(CardModel), typeof(Player) })!;
        harmony.Patch(method, prefix: new HarmonyMethod(typeof(RegaliteV01071Handler), nameof(BeforeAfterCardGeneratedForCombat)));
    }

    private static bool BeforeAfterCardGeneratedForCombat(Regalite __instance, Player? creator, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalTrigger(__instance, creator);
        return false;
    }

    private static async Task RunHistoricalTrigger(Regalite relic, Player? creator)
    {
        if (creator != null && creator == relic.Owner)
        {
            relic.Flash();
            await CreatureCmd.GainBlock(relic.Owner.Creature, relic.DynamicVars.Block, null, fast: true);
        }
    }
}

/// <summary>
/// v0.111.1 -> v0.107.1: Blade of Ink's Inky enchantment grants +1 attack damage in addition to 1 Weak.
/// Verified line-for-line against decompiled v0.107.1 Inky.cs.
/// </summary>
public sealed class BladeOfInkV01071Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.BLADE_OF_INK@0.107.1";
    public string EntityId => "CARD.BLADE_OF_INK";
    public string TargetVersion => "0.107.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(Inky), "CanonicalVars") == null ||
            AccessTools.Method(typeof(EnchantmentModel), nameof(EnchantmentModel.EnchantDamageAdditive), new[] { typeof(decimal), typeof(ValueProp) }) == null)
        {
            reason = "Missing Inky.CanonicalVars or EnchantmentModel.EnchantDamageAdditive.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(Inky), "CanonicalVars")!,
            postfix: new HarmonyMethod(typeof(BladeOfInkV01071Handler), nameof(AfterInkyCanonicalVars)));
        harmony.Patch(
            AccessTools.Method(typeof(EnchantmentModel), nameof(EnchantmentModel.EnchantDamageAdditive), new[] { typeof(decimal), typeof(ValueProp) })!,
            postfix: new HarmonyMethod(typeof(BladeOfInkV01071Handler), nameof(AfterEnchantDamageAdditive)));
    }

    private static void AfterInkyCanonicalVars(Inky __instance, ref IEnumerable<DynamicVar> __result)
    {
        if (!PreviewOverrideScope.IsVersionActiveForEntity(__instance, "CARD.BLADE_OF_INK", _isActive, "0.107.1"))
        {
            return;
        }

        // Use ValueProp.Unpowered on the tooltip DamageVar so EnchantmentModel.DynamicDescription's
        // _card.UpdateDynamicVarPreview(...) does NOT feed Inky's own +1 EnchantDamageAdditive (or Strength/Weak)
        // back into the tooltip display, preventing the vanilla v0.107.1 "+2 damage" double-count bug.
        __result = new DynamicVar[]
        {
            new DamageVar(1m, ValueProp.Unpowered),
            new PowerVar<WeakPower>(1m)
        };
    }

    private static void AfterEnchantDamageAdditive(EnchantmentModel __instance, ValueProp props, ref decimal __result)
    {
        if (__instance is Inky inky &&
            PreviewOverrideScope.IsVersionActiveForEntity(inky, "CARD.BLADE_OF_INK", _isActive, "0.107.1") &&
            props.IsPoweredAttack())
        {
            __result += inky.DynamicVars.TryGetValue("Damage", out DynamicVar? dv) ? dv.BaseValue : 1m;
        }
    }
}

/// <summary>
/// v0.111.1 -> v0.107.1: Sacrifice grants Block equal to 2x (double) Osty's Max HP instead of 3x (triple).
/// Verified line-for-line against decompiled v0.107.1 Sacrifice.cs.
/// </summary>
public sealed class SacrificeV01071Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.SACRIFICE@0.107.1";
    public string EntityId => "CARD.SACRIFICE";
    public string TargetVersion => "0.107.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(Sacrifice), "CanonicalVars") == null)
        {
            reason = "Missing Sacrifice.CanonicalVars.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(Sacrifice), "CanonicalVars")!,
            postfix: new HarmonyMethod(typeof(SacrificeV01071Handler), nameof(AfterGetCanonicalVars)));
    }

    private static void AfterGetCanonicalVars(Sacrifice __instance, ref IEnumerable<DynamicVar> __result)
    {
        if (!PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.107.1"))
        {
            return;
        }

        __result = new DynamicVar[]
        {
            new CalculationBaseVar(0m),
            new CalculationExtraVar(1m),
            new CalculatedBlockVar(ValueProp.Move).WithMultiplier(
                (CardModel card, Creature? _) => card.Owner?.IsOstyAlive == true && card.Owner.Osty != null ? card.Owner.Osty.MaxHp * 2 : 0)
        };
    }
}

/// <summary>
/// v0.111.1 -> v0.107.1: TankPower causes the owner to take 2.0x (double) damage from enemies instead of 1.5x (+50%).
/// Verified line-for-line against decompiled v0.107.1 Tank.cs &amp; TankPower.cs.
/// </summary>
public sealed class TankV01071Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.TANK@0.107.1";
    public string EntityId => "CARD.TANK";
    public string TargetVersion => "0.107.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(TankPower), "CanonicalVars") == null)
        {
            reason = "Missing TankPower.CanonicalVars.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(TankPower), "CanonicalVars")!,
            postfix: new HarmonyMethod(typeof(TankV01071Handler), nameof(AfterTankPowerCanonicalVars)));
    }

    private static void AfterTankPowerCanonicalVars(ref IEnumerable<DynamicVar> __result)
    {
        if (!_isActive())
        {
            return;
        }

        __result = new DynamicVar[]
        {
            new DynamicVar("DamageIncrease", 2m),
            new DynamicVar("DamageDecrease", 0.5m)
        };
    }
}

/// <summary>
/// v0.111.1 -> v0.107.1: Guiding Star costs 2 Stars (via DataCardPatcher) and draws 2(3) cards IMMEDIATELY
/// instead of applying DrawCardsNextTurnPower.
/// Verified line-for-line against decompiled v0.107.1 GuidingStar.cs.
/// </summary>
public sealed class GuidingStarV01071Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.GUIDING_STAR@0.107.1";
    public string EntityId => "CARD.GUIDING_STAR";
    public string TargetVersion => "0.107.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(GuidingStar), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null)
        {
            reason = "Missing GuidingStar.OnPlay.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.Method(typeof(GuidingStar), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            prefix: new HarmonyMethod(typeof(GuidingStarV01071Handler), nameof(BeforeOnPlay)));
    }

    private static bool BeforeOnPlay(GuidingStar __instance, PlayerChoiceContext choiceContext, CardPlay cardPlay, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalOnPlay(__instance, choiceContext, cardPlay);
        return false;
    }

    private static async Task RunHistoricalOnPlay(GuidingStar card, PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        ArgumentNullException.ThrowIfNull(cardPlay.Target, "cardPlay.Target");
        await CreatureCmd.TriggerAnim(card.Owner.Creature, "Cast", card.Owner.Character.CastAnimDelay);
        NCreature? creatureNode = NCombatRoom.Instance?.GetCreatureNode(cardPlay.Target);
        if (creatureNode != null)
        {
            SfxCmd.Play("event:/sfx/characters/regent/regent_guiding_star");
            NSmallMagicMissileVfx? vfx = NSmallMagicMissileVfx.Create(creatureNode.GetBottomOfHitbox(), new Color("50b598"));
            if (vfx != null)
            {
                NCombatRoom.Instance?.CombatVfxContainer.AddChildSafely(vfx);
                await Cmd.Wait(vfx.WaitTime);
            }
        }

        await DamageCmd.Attack(card.DynamicVars.Damage.BaseValue)
            .WithNoAttackerAnim()
            .FromCard(card, cardPlay)
            .Targeting(cardPlay.Target)
            .Execute(choiceContext);
        await CardPileCmd.Draw(choiceContext, card.DynamicVars.Cards.BaseValue, card.Owner);
    }
}

/// <summary>
/// v0.111.1 -> v0.107.1: Eidolon does not Exhaust itself; it Exhausts your entire Hand and grants 1 Intangible
/// if 9 or more cards were Exhausted (glows gold when Hand has > 9 cards including itself).
/// Verified line-for-line against decompiled v0.107.1 Eidolon.cs.
/// </summary>
public sealed class EidolonV01071Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.EIDOLON@0.107.1";
    public string EntityId => "CARD.EIDOLON";
    public string TargetVersion => "0.107.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(Eidolon), "CanBeGeneratedInCombat") == null ||
            AccessTools.PropertyGetter(typeof(Eidolon), "ExtraHoverTips") == null ||
            AccessTools.PropertyGetter(typeof(CardModel), "ShouldGlowGoldInternal") == null ||
            AccessTools.Method(typeof(Eidolon), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null)
        {
            reason = "Missing Eidolon / CardModel members required for v0.107.1 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(Eidolon), "CanBeGeneratedInCombat")!,
            postfix: new HarmonyMethod(typeof(EidolonV01071Handler), nameof(AfterCanBeGeneratedInCombat)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(Eidolon), "ExtraHoverTips")!,
            postfix: new HarmonyMethod(typeof(EidolonV01071Handler), nameof(AfterExtraHoverTips)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(CardModel), "ShouldGlowGoldInternal")!,
            postfix: new HarmonyMethod(typeof(EidolonV01071Handler), nameof(AfterShouldGlowGoldInternal)));
        harmony.Patch(
            AccessTools.Method(typeof(Eidolon), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            prefix: new HarmonyMethod(typeof(EidolonV01071Handler), nameof(BeforeOnPlay)));
    }

    private static void AfterCanBeGeneratedInCombat(Eidolon __instance, ref bool __result)
    {
        if (PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.107.1"))
        {
            __result = true;
        }
    }

    private static void AfterExtraHoverTips(Eidolon __instance, ref IEnumerable<IHoverTip> __result)
    {
        if (PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.107.1"))
        {
            __result = new IHoverTip[]
            {
                HoverTipFactory.FromKeyword(CardKeyword.Exhaust),
                HoverTipFactory.FromPower<IntangiblePower>()
            };
        }
    }

    private static void AfterShouldGlowGoldInternal(CardModel __instance, ref bool __result)
    {
        if (__instance is Eidolon card &&
            PreviewOverrideScope.IsVersionActiveFor(card, _isActive, "0.107.1"))
        {
            __result = card.Owner?.PlayerCombatState?.Hand.Cards.Count > 9;
        }
    }

    private static bool BeforeOnPlay(Eidolon __instance, PlayerChoiceContext choiceContext, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalOnPlay(__instance, choiceContext);
        return false;
    }

    private static async Task RunHistoricalOnPlay(Eidolon card, PlayerChoiceContext choiceContext)
    {
        await CreatureCmd.TriggerAnim(card.Owner.Creature, "Cast", card.Owner.Character.CastAnimDelay);
        List<CardModel> handCards = card.Owner.PlayerCombatState!.Hand.Cards.ToList();
        int exhaustedCount = 0;
        foreach (CardModel item in handCards)
        {
            await CardCmd.Exhaust(choiceContext, item);
            exhaustedCount++;
        }

        if (exhaustedCount >= 9)
        {
            await PowerCmd.Apply<IntangiblePower>(choiceContext, card.Owner.Creature, 1m, card.Owner.Creature, card);
        }
    }
}

/// <summary>
/// v0.111.1 -> v0.107.1: Expect a Fight costs 2(1), does not gain Block, grants 1 Energy per Attack in Hand,
/// and applies NoEnergyGainPower for the rest of the turn.
/// Coexists cleanly with ExpectAFightV01111Handler in a 3-era timeline (0.107.1 / 0.111.1 / 0.114.0).
/// Verified line-for-line against decompiled v0.107.1 ExpectAFight.cs.
/// </summary>
public sealed class ExpectAFightV01071Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.EXPECT_A_FIGHT@0.107.1";
    public string EntityId => "CARD.EXPECT_A_FIGHT";
    public string TargetVersion => "0.107.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(ExpectAFight), "GainsBlock") == null ||
            AccessTools.PropertyGetter(typeof(ExpectAFight), "CanonicalVars") == null ||
            AccessTools.PropertyGetter(typeof(CardModel), "ExtraHoverTips") == null ||
            AccessTools.Method(typeof(ExpectAFight), "OnUpgrade", Type.EmptyTypes) == null ||
            AccessTools.Method(typeof(ExpectAFight), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null)
        {
            reason = "Missing ExpectAFight members required for v0.107.1 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(ExpectAFight), "GainsBlock")!,
            postfix: new HarmonyMethod(typeof(ExpectAFightV01071Handler), nameof(AfterGetGainsBlock)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(ExpectAFight), "CanonicalVars")!,
            postfix: new HarmonyMethod(typeof(ExpectAFightV01071Handler), nameof(AfterGetCanonicalVars)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(CardModel), "ExtraHoverTips")!,
            postfix: new HarmonyMethod(typeof(ExpectAFightV01071Handler), nameof(AfterCardExtraHoverTips)));
        harmony.Patch(
            AccessTools.Method(typeof(ExpectAFight), "OnUpgrade", Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(ExpectAFightV01071Handler), nameof(BeforeOnUpgrade)));
        harmony.Patch(
            AccessTools.Method(typeof(ExpectAFight), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            prefix: new HarmonyMethod(typeof(ExpectAFightV01071Handler), nameof(BeforeOnPlay)));
    }

    private static void AfterGetGainsBlock(ExpectAFight __instance, ref bool __result)
    {
        if (PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.107.1"))
        {
            __result = false;
        }
    }

    private static void AfterGetCanonicalVars(ExpectAFight __instance, ref IEnumerable<DynamicVar> __result)
    {
        if (!PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.107.1"))
        {
            return;
        }

        __result = new DynamicVar[]
        {
            new EnergyVar(0),
            new CalculationBaseVar(0m),
            new CalculationExtraVar(1m),
            new CalculatedVar("CalculatedEnergy").WithMultiplier(
                (CardModel card, Creature? _) => card.Owner != null
                    ? PileType.Hand.GetPile(card.Owner).Cards.Count(c => c.Type == CardType.Attack)
                    : 0)
        };
    }

    private static void AfterCardExtraHoverTips(CardModel __instance, ref IEnumerable<IHoverTip> __result)
    {
        if (__instance is ExpectAFight card && PreviewOverrideScope.IsVersionActiveFor(card, _isActive, "0.107.1"))
        {
            __result = new IHoverTip[] { HoverTipFactory.ForEnergy(card) };
        }
    }

    private static bool BeforeOnUpgrade(ExpectAFight __instance)
    {
        if (!PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.107.1"))
        {
            return true;
        }

        __instance.EnergyCost.UpgradeBy(-1);
        return false;
    }

    private static bool BeforeOnPlay(ExpectAFight __instance, PlayerChoiceContext choiceContext, CardPlay cardPlay, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalOnPlay(__instance, choiceContext, cardPlay);
        return false;
    }

    private static async Task RunHistoricalOnPlay(ExpectAFight card, PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        await CreatureCmd.TriggerAnim(card.Owner.Creature, "Cast", card.Owner.Character.CastAnimDelay);
        decimal energy = ((CalculatedVar)card.DynamicVars["CalculatedEnergy"]).Calculate(cardPlay.Target);
        await PlayerCmd.GainEnergy(energy, card.Owner);
        await PowerCmd.Apply<NoEnergyGainPower>(choiceContext, card.Owner.Creature, 1m, card.Owner.Creature, card);
    }
}

/// <summary>
/// v0.111.1 -> v0.107.1: Expertise draws cards until you have 6(7) cards in Hand (no Retain).
/// Coexists cleanly with ExpertiseV01111Handler in a 3-era timeline (0.107.1 / 0.111.1 / 0.114.0).
/// Verified line-for-line against decompiled v0.107.1 Expertise.cs.
/// </summary>
public sealed class ExpertiseV01071Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.EXPERTISE@0.107.1";
    public string EntityId => "CARD.EXPERTISE";
    public string TargetVersion => "0.107.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(Expertise), "ExtraHoverTips") == null ||
            AccessTools.Method(typeof(Expertise), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null)
        {
            reason = "Missing Expertise members required for v0.107.1 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(Expertise), "ExtraHoverTips")!,
            postfix: new HarmonyMethod(typeof(ExpertiseV01071Handler), nameof(AfterGetExtraHoverTips)));
        harmony.Patch(
            AccessTools.Method(typeof(Expertise), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            prefix: new HarmonyMethod(typeof(ExpertiseV01071Handler), nameof(BeforeOnPlay)));
    }

    private static void AfterGetExtraHoverTips(Expertise __instance, ref IEnumerable<IHoverTip> __result)
    {
        if (PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.107.1"))
        {
            __result = Array.Empty<IHoverTip>();
        }
    }

    private static bool BeforeOnPlay(Expertise __instance, PlayerChoiceContext choiceContext, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalOnPlay(__instance, choiceContext);
        return false;
    }

    private static async Task RunHistoricalOnPlay(Expertise card, PlayerChoiceContext choiceContext)
    {
        decimal targetHandSize = card.DynamicVars.Cards.BaseValue;
        int currentHandCount = card.Owner.PlayerCombatState!.Hand.Cards.Count;
        decimal drawCount = Math.Max(0m, targetHandSize - currentHandCount);
        await CardPileCmd.Draw(choiceContext, drawCount, card.Owner);
    }
}

/// <summary>
/// v0.111.1 -> v0.107.1: Fuel gains 1 Energy AND draws 1(2) cards; upgrading increases Draw by +1 instead of Energy.
/// Verified line-for-line against decompiled v0.107.1 Fuel.cs.
/// </summary>
public sealed class FuelV01071Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.FUEL@0.107.1";
    public string EntityId => "CARD.FUEL";
    public string TargetVersion => "0.107.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(Fuel), "CanonicalVars") == null ||
            AccessTools.Method(typeof(Fuel), "OnUpgrade", Type.EmptyTypes) == null ||
            AccessTools.Method(typeof(Fuel), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null)
        {
            reason = "Missing Fuel members required for v0.107.1 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(Fuel), "CanonicalVars")!,
            postfix: new HarmonyMethod(typeof(FuelV01071Handler), nameof(AfterGetCanonicalVars)));
        harmony.Patch(
            AccessTools.Method(typeof(Fuel), "OnUpgrade", Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(FuelV01071Handler), nameof(BeforeOnUpgrade)));
        harmony.Patch(
            AccessTools.Method(typeof(Fuel), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            prefix: new HarmonyMethod(typeof(FuelV01071Handler), nameof(BeforeOnPlay)));
    }

    private static void AfterGetCanonicalVars(Fuel __instance, ref IEnumerable<DynamicVar> __result)
    {
        if (PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.107.1"))
        {
            __result = new DynamicVar[]
            {
                new EnergyVar(1),
                new CardsVar(1)
            };
        }
    }

    private static bool BeforeOnUpgrade(Fuel __instance)
    {
        if (!PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.107.1"))
        {
            return true;
        }

        __instance.DynamicVars.Cards.UpgradeValueBy(1m);
        return false;
    }

    private static bool BeforeOnPlay(Fuel __instance, PlayerChoiceContext choiceContext, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalOnPlay(__instance, choiceContext);
        return false;
    }

    private static async Task RunHistoricalOnPlay(Fuel card, PlayerChoiceContext choiceContext)
    {
        await PlayerCmd.GainEnergy(card.DynamicVars.Energy.BaseValue, card.Owner);
        await CardPileCmd.Draw(choiceContext, card.DynamicVars.Cards.BaseValue, card.Owner);
    }
}

/// <summary>
/// v0.111.1 -> v0.107.1: Haze costs 3 with Sly (via DataCardPatcher) and applies ONLY 4(6) Poison to ALL enemies (no Weak).
/// Verified line-for-line against decompiled v0.107.1 Haze.cs.
/// </summary>
public sealed class HazeV01071Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;
    private static readonly MethodInfo? SpawnVfxMethod = AccessTools.Method(typeof(Haze), "SpawnVfx", Type.EmptyTypes);

    public string HandlerId => "CARD.HAZE@0.107.1";
    public string EntityId => "CARD.HAZE";
    public string TargetVersion => "0.107.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(Haze), "CanonicalVars") == null ||
            AccessTools.PropertyGetter(typeof(Haze), "ExtraHoverTips") == null ||
            AccessTools.Method(typeof(Haze), "OnUpgrade", Type.EmptyTypes) == null ||
            AccessTools.Method(typeof(Haze), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null)
        {
            reason = "Missing Haze members required for v0.107.1 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(Haze), "CanonicalVars")!,
            postfix: new HarmonyMethod(typeof(HazeV01071Handler), nameof(AfterGetCanonicalVars)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(Haze), "ExtraHoverTips")!,
            postfix: new HarmonyMethod(typeof(HazeV01071Handler), nameof(AfterGetExtraHoverTips)));
        harmony.Patch(
            AccessTools.Method(typeof(Haze), "OnUpgrade", Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(HazeV01071Handler), nameof(BeforeOnUpgrade)));
        harmony.Patch(
            AccessTools.Method(typeof(Haze), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            prefix: new HarmonyMethod(typeof(HazeV01071Handler), nameof(BeforeOnPlay)));
    }

    private static void AfterGetCanonicalVars(Haze __instance, ref IEnumerable<DynamicVar> __result)
    {
        if (PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.107.1"))
        {
            __result = new DynamicVar[] { new PowerVar<PoisonPower>(4m) };
        }
    }

    private static void AfterGetExtraHoverTips(Haze __instance, ref IEnumerable<IHoverTip> __result)
    {
        if (PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.107.1"))
        {
            __result = new IHoverTip[] { HoverTipFactory.FromPower<PoisonPower>() };
        }
    }

    private static bool BeforeOnUpgrade(Haze __instance)
    {
        if (!PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.107.1"))
        {
            return true;
        }

        __instance.DynamicVars.Poison.UpgradeValueBy(2m);
        return false;
    }

    private static bool BeforeOnPlay(Haze __instance, PlayerChoiceContext choiceContext, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalOnPlay(__instance, choiceContext);
        return false;
    }

    private static async Task RunHistoricalOnPlay(Haze card, PlayerChoiceContext choiceContext)
    {
        await CreatureCmd.TriggerAnim(card.Owner.Creature, "Cast", card.Owner.Character.CastAnimDelay);
        SpawnVfxMethod?.Invoke(card, null);
        await Cmd.CustomScaledWait(0.2f, 0.4f);
        await PowerCmd.Apply<PoisonPower>(choiceContext, card.CombatState!.HittableEnemies, card.DynamicVars.Poison.BaseValue, card.Owner.Creature, card);
    }
}

/// <summary>
/// v0.111.1 -> v0.107.1: Outbreak is a 1-cost Uncommon Power (TargetType.Self). Every 3 times you apply Poison,
/// deal 11(15) damage to ALL enemies (faithfully replicating removed OutbreakPower via Hook.AfterPowerAmountChanged).
/// Verified line-for-line against decompiled v0.107.1 Outbreak.cs &amp; OutbreakPower.cs.
/// </summary>
public sealed class OutbreakV01071Handler : IBalanceRollbackHandler
{
    private sealed class OutbreakState
    {
        public ICombatState? CombatState;
        public decimal DamageAmount;
        public int TimesPoisoned;
    }

    private static Func<bool> _isActive = static () => false;
    private static readonly ConditionalWeakTable<Creature, OutbreakState> States = new();

    public string HandlerId => "CARD.OUTBREAK@0.107.1";
    public string EntityId => "CARD.OUTBREAK";
    public string TargetVersion => "0.107.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(CardModel), "Type") == null ||
            AccessTools.PropertyGetter(typeof(CardModel), "TargetType") == null ||
            AccessTools.PropertyGetter(typeof(Outbreak), "CanonicalVars") == null ||
            AccessTools.Method(typeof(Outbreak), "OnUpgrade", Type.EmptyTypes) == null ||
            AccessTools.Method(typeof(Outbreak), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null ||
            AccessTools.Method(typeof(Hook), nameof(Hook.AfterPowerAmountChanged), new[]
            {
                typeof(ICombatState), typeof(PlayerChoiceContext), typeof(PowerModel),
                typeof(decimal), typeof(Creature), typeof(CardModel)
            }) == null)
        {
            reason = "Missing Outbreak / CardModel / Hook.AfterPowerAmountChanged members for v0.107.1 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(CardModel), "Type")!,
            postfix: new HarmonyMethod(typeof(OutbreakV01071Handler), nameof(AfterCardType)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(CardModel), "TargetType")!,
            postfix: new HarmonyMethod(typeof(OutbreakV01071Handler), nameof(AfterCardTargetType)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(Outbreak), "CanonicalVars")!,
            postfix: new HarmonyMethod(typeof(OutbreakV01071Handler), nameof(AfterGetCanonicalVars)));
        harmony.Patch(
            AccessTools.Method(typeof(Outbreak), "OnUpgrade", Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(OutbreakV01071Handler), nameof(BeforeOnUpgrade)));
        harmony.Patch(
            AccessTools.Method(typeof(Outbreak), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            prefix: new HarmonyMethod(typeof(OutbreakV01071Handler), nameof(BeforeOnPlay)));
        harmony.Patch(
            AccessTools.Method(typeof(Hook), nameof(Hook.AfterPowerAmountChanged), new[]
            {
                typeof(ICombatState), typeof(PlayerChoiceContext), typeof(PowerModel),
                typeof(decimal), typeof(Creature), typeof(CardModel)
            })!,
            postfix: new HarmonyMethod(typeof(OutbreakV01071Handler), nameof(AfterHookPowerAmountChanged)));
    }

    private static void AfterCardType(CardModel __instance, ref CardType __result)
    {
        if (__instance is Outbreak card && PreviewOverrideScope.IsVersionActiveFor(card, _isActive, "0.107.1"))
        {
            __result = CardType.Power;
        }
    }

    private static void AfterCardTargetType(CardModel __instance, ref TargetType __result)
    {
        if (__instance is Outbreak card && PreviewOverrideScope.IsVersionActiveFor(card, _isActive, "0.107.1"))
        {
            __result = TargetType.Self;
        }
    }

    private static void AfterGetCanonicalVars(Outbreak __instance, ref IEnumerable<DynamicVar> __result)
    {
        if (PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.107.1"))
        {
            __result = new DynamicVar[]
            {
                new DynamicVar("OutbreakPower", 11m),
                new RepeatVar(3)
            };
        }
    }

    private static bool BeforeOnUpgrade(Outbreak __instance)
    {
        if (!PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.107.1"))
        {
            return true;
        }

        __instance.DynamicVars["OutbreakPower"].UpgradeValueBy(4m);
        return false;
    }

    private static bool BeforeOnPlay(Outbreak __instance, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalOnPlay(__instance);
        return false;
    }

    private static async Task RunHistoricalOnPlay(Outbreak card)
    {
        await CreatureCmd.TriggerAnim(card.Owner.Creature, "PowerUp", card.Owner.Character.PowerUpAnimDelay);
        OutbreakState state = States.GetOrCreateValue(card.Owner.Creature);
        if (!ReferenceEquals(state.CombatState, card.CombatState))
        {
            state.CombatState = card.CombatState;
            state.DamageAmount = 0m;
            state.TimesPoisoned = 0;
        }
        state.DamageAmount += card.DynamicVars["OutbreakPower"].BaseValue;
    }

    private static void AfterHookPowerAmountChanged(
        ICombatState combatState,
        PlayerChoiceContext choiceContext,
        PowerModel power,
        decimal amount,
        Creature? applier,
        ref Task __result)
    {
        if (!_isActive() || applier == null || amount <= 0m || power is not PoisonPower)
        {
            return;
        }

        if (!States.TryGetValue(applier, out OutbreakState? state) ||
            !ReferenceEquals(state.CombatState, combatState) ||
            state.DamageAmount <= 0m)
        {
            return;
        }

        Task original = __result;
        __result = RunOutbreakTriggerAfter(original, combatState, choiceContext, applier, state);
    }

    private static async Task RunOutbreakTriggerAfter(
        Task original,
        ICombatState combatState,
        PlayerChoiceContext choiceContext,
        Creature applier,
        OutbreakState state)
    {
        await original;
        state.TimesPoisoned++;
        if (state.TimesPoisoned >= 3)
        {
            await CreatureCmd.Damage(choiceContext, combatState.HittableEnemies, state.DamageAmount, ValueProp.Unpowered, applier, null, null);
            state.TimesPoisoned %= 3;
        }
    }
}

/// <summary>
/// v0.111.1 -> v0.107.1: Well-Laid Plans is a 1-cost Uncommon singleplayer Power that lets you choose up to 1(2) cards
/// to Retain at the end of your turn instead of preventing Hand flush altogether.
/// Verified line-for-line against decompiled v0.107.1 WellLaidPlans.cs &amp; WellLaidPlansPower.cs.
/// </summary>
public sealed class WellLaidPlansV01071Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.WELL_LAID_PLANS@0.107.1";
    public string EntityId => "CARD.WELL_LAID_PLANS";
    public string TargetVersion => "0.107.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(CardModel), "CanonicalVars") == null ||
            AccessTools.PropertyGetter(typeof(CardModel), "ExtraHoverTips") == null ||
            AccessTools.PropertyGetter(typeof(CardModel), "MultiplayerConstraint") == null ||
            AccessTools.Method(typeof(WellLaidPlans), "OnUpgrade", Type.EmptyTypes) == null ||
            AccessTools.Method(typeof(WellLaidPlans), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null ||
            AccessTools.PropertyGetter(typeof(WellLaidPlansPower), nameof(WellLaidPlansPower.StackType)) == null ||
            AccessTools.Method(typeof(WellLaidPlansPower), nameof(WellLaidPlansPower.ShouldFlush), new[] { typeof(Player) }) == null ||
            AccessTools.Method(typeof(AbstractModel), nameof(AbstractModel.BeforeFlushLate), new[] { typeof(PlayerChoiceContext), typeof(Player) }) == null)
        {
            reason = "Missing WellLaidPlans / WellLaidPlansPower / AbstractModel members for v0.107.1 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(CardModel), "CanonicalVars")!,
            postfix: new HarmonyMethod(typeof(WellLaidPlansV01071Handler), nameof(AfterCardCanonicalVars)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(CardModel), "ExtraHoverTips")!,
            postfix: new HarmonyMethod(typeof(WellLaidPlansV01071Handler), nameof(AfterCardExtraHoverTips)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(CardModel), "MultiplayerConstraint")!,
            postfix: new HarmonyMethod(typeof(WellLaidPlansV01071Handler), nameof(AfterCardMultiplayerConstraint)));
        harmony.Patch(
            AccessTools.Method(typeof(WellLaidPlans), "OnUpgrade", Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(WellLaidPlansV01071Handler), nameof(BeforeOnUpgrade)));
        harmony.Patch(
            AccessTools.Method(typeof(WellLaidPlans), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            prefix: new HarmonyMethod(typeof(WellLaidPlansV01071Handler), nameof(BeforeOnPlay)));

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(WellLaidPlansPower), nameof(WellLaidPlansPower.StackType))!,
            postfix: new HarmonyMethod(typeof(WellLaidPlansV01071Handler), nameof(AfterPowerStackType)));
        harmony.Patch(
            AccessTools.Method(typeof(WellLaidPlansPower), nameof(WellLaidPlansPower.ShouldFlush), new[] { typeof(Player) })!,
            prefix: new HarmonyMethod(typeof(WellLaidPlansV01071Handler), nameof(BeforePowerShouldFlush)));
        harmony.Patch(
            AccessTools.Method(typeof(AbstractModel), nameof(AbstractModel.BeforeFlushLate), new[] { typeof(PlayerChoiceContext), typeof(Player) })!,
            prefix: new HarmonyMethod(typeof(WellLaidPlansV01071Handler), nameof(BeforeAbstractBeforeFlushLate)));
    }

    private static void AfterCardCanonicalVars(CardModel __instance, ref IEnumerable<DynamicVar> __result)
    {
        if (__instance is WellLaidPlans card && PreviewOverrideScope.IsVersionActiveFor(card, _isActive, "0.107.1"))
        {
            __result = new DynamicVar[] { new DynamicVar("RetainAmount", 1m) };
        }
    }

    private static void AfterCardExtraHoverTips(CardModel __instance, ref IEnumerable<IHoverTip> __result)
    {
        if (__instance is WellLaidPlans card && PreviewOverrideScope.IsVersionActiveFor(card, _isActive, "0.107.1"))
        {
            __result = new IHoverTip[] { HoverTipFactory.FromKeyword(CardKeyword.Retain) };
        }
    }

    private static void AfterCardMultiplayerConstraint(CardModel __instance, ref CardMultiplayerConstraint __result)
    {
        if (__instance is WellLaidPlans card && PreviewOverrideScope.IsVersionActiveFor(card, _isActive, "0.107.1"))
        {
            __result = CardMultiplayerConstraint.SingleplayerOnly;
        }
    }

    private static bool BeforeOnUpgrade(WellLaidPlans __instance)
    {
        if (!PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.107.1"))
        {
            return true;
        }

        __instance.DynamicVars["RetainAmount"].UpgradeValueBy(1m);
        return false;
    }

    private static bool BeforeOnPlay(WellLaidPlans __instance, PlayerChoiceContext choiceContext, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalOnPlay(__instance, choiceContext);
        return false;
    }

    private static async Task RunHistoricalOnPlay(WellLaidPlans card, PlayerChoiceContext choiceContext)
    {
        await CreatureCmd.TriggerAnim(card.Owner.Creature, "PowerUp", card.Owner.Character.PowerUpAnimDelay);
        await PowerCmd.Apply<WellLaidPlansPower>(choiceContext, card.Owner.Creature, card.DynamicVars["RetainAmount"].BaseValue, card.Owner.Creature, card);
    }

    private static void AfterPowerStackType(ref PowerStackType __result)
    {
        if (_isActive())
        {
            __result = PowerStackType.Counter;
        }
    }

    private static bool BeforePowerShouldFlush(ref bool __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = true;
        return false;
    }

    private static bool BeforeAbstractBeforeFlushLate(AbstractModel __instance, PlayerChoiceContext choiceContext, Player player, ref Task __result)
    {
        if (__instance is not WellLaidPlansPower wlp || !_isActive())
        {
            return true;
        }

        __result = RunHistoricalRetainChoice(wlp, choiceContext, player);
        return false;
    }

    private static async Task RunHistoricalRetainChoice(WellLaidPlansPower power, PlayerChoiceContext choiceContext, Player player)
    {
        if (player != power.Owner.Player || !Hook.ShouldFlush(player.Creature.CombatState!, player))
        {
            return;
        }

        var prompt = new LocString("powers", "WELL_LAID_PLANS_POWER.selectionScreenPrompt");
        prompt.Add("Amount", power.Amount);
        var prefs = new CardSelectorPrefs(prompt, 0, power.Amount);

        List<CardModel> chosen = (await CardSelectCmd.FromHand(
            context: choiceContext,
            player: power.Owner.Player,
            prefs: prefs,
            filter: static c => !c.ShouldRetainThisTurn,
            source: power)).ToList();

        foreach (CardModel card in chosen)
        {
            card.GiveSingleTurnRetain();
        }
    }
}

/// <summary>
/// v0.111.1 -> v0.107.1: Beautiful Bracelet lets you CHOOSE 3 cards from your Deck to Enchant with Swift 3
/// (instead of randomly enchanting 4 cards with Swift 2).
/// Verified line-for-line against decompiled v0.107.1 BeautifulBracelet.cs.
/// </summary>
public sealed class BeautifulBraceletV01071Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "RELIC.BEAUTIFUL_BRACELET@0.107.1";
    public string EntityId => "RELIC.BEAUTIFUL_BRACELET";
    public string TargetVersion => "0.107.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(BeautifulBracelet), nameof(BeautifulBracelet.AfterObtained), Type.EmptyTypes) == null)
        {
            reason = "Missing BeautifulBracelet.AfterObtained.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.Method(typeof(BeautifulBracelet), nameof(BeautifulBracelet.AfterObtained), Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(BeautifulBraceletV01071Handler), nameof(BeforeAfterObtained)));
    }

    private static bool BeforeAfterObtained(BeautifulBracelet __instance, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalAfterObtained(__instance);
        return false;
    }

    private static async Task RunHistoricalAfterObtained(BeautifulBracelet relic)
    {
        var prefs = new CardSelectorPrefs(CardSelectorPrefs.EnchantSelectionPrompt, relic.DynamicVars.Cards.IntValue);
        IEnumerable<CardModel> chosen = await CardSelectCmd.FromDeckForEnchantment(
            relic.Owner,
            ModelDb.Enchantment<Swift>(),
            relic.DynamicVars["Swift"].IntValue,
            prefs);

        foreach (CardModel card in chosen)
        {
            CardCmd.Enchant<Swift>(card, relic.DynamicVars["Swift"].BaseValue);
            NCardEnchantVfx? vfx = NCardEnchantVfx.Create(card);
            if (vfx != null)
            {
                NRun.Instance?.GlobalUi.CardPreviewContainer.AddChildSafely(vfx);
            }
        }
    }
}

/// <summary>
/// v0.111.1 -> v0.107.1: Diamond Diadem tracks cards played each turn; if &lt;= 2 cards are played when your turn ends,
/// you take half damage from enemy powered attacks until the end of the enemy turn (faithfully replicating
/// removed DiamondDiademPower directly on the DiamondDiadem relic).
/// Verified line-for-line against decompiled v0.107.1 DiamondDiadem.cs &amp; DiamondDiademPower.cs.
/// </summary>
public sealed class DiamondDiademV01071Handler : IBalanceRollbackHandler
{
    private sealed class DiademState
    {
        public int CardsPlayedThisTurn;
        public bool HalfDamageActive;
    }

    private static Func<bool> _isActive = static () => false;
    private static readonly ConditionalWeakTable<DiamondDiadem, DiademState> States = new();
    private static readonly MethodInfo? InvokeDisplayAmountChangedMethod = AccessTools.Method(typeof(RelicModel), "InvokeDisplayAmountChanged", Type.EmptyTypes);

    public string HandlerId => "RELIC.DIAMOND_DIADEM@0.107.1";
    public string EntityId => "RELIC.DIAMOND_DIADEM";
    public string TargetVersion => "0.107.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(DiamondDiadem), "CanonicalVars") == null ||
            AccessTools.PropertyGetter(typeof(DiamondDiadem), "ExtraHoverTips") == null ||
            AccessTools.Method(typeof(DiamondDiadem), nameof(DiamondDiadem.AfterSideTurnStart), new[] { typeof(CombatSide), typeof(IReadOnlyList<Creature>), typeof(ICombatState) }) == null ||
            AccessTools.PropertyGetter(typeof(RelicModel), nameof(RelicModel.ShowCounter)) == null ||
            AccessTools.PropertyGetter(typeof(RelicModel), nameof(RelicModel.DisplayAmount)) == null ||
            AccessTools.Method(typeof(AbstractModel), nameof(AbstractModel.AfterCardPlayed), new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null ||
            AccessTools.Method(typeof(AbstractModel), nameof(AbstractModel.BeforeSideTurnEnd), new[] { typeof(PlayerChoiceContext), typeof(CombatSide), typeof(IEnumerable<Creature>) }) == null ||
            AccessTools.Method(typeof(AbstractModel), nameof(AbstractModel.ModifyDamageMultiplicative), new[] { typeof(Creature), typeof(decimal), typeof(ValueProp), typeof(Creature), typeof(CardModel), typeof(CardPlay) }) == null ||
            AccessTools.Method(typeof(AbstractModel), nameof(AbstractModel.AfterSideTurnEnd), new[] { typeof(PlayerChoiceContext), typeof(CombatSide), typeof(IEnumerable<Creature>) }) == null ||
            AccessTools.Method(typeof(AbstractModel), nameof(AbstractModel.AfterCombatEnd), new[] { typeof(CombatRoom) }) == null)
        {
            reason = "Missing DiamondDiadem / RelicModel / AbstractModel members for v0.107.1 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(DiamondDiadem), "CanonicalVars")!,
            postfix: new HarmonyMethod(typeof(DiamondDiademV01071Handler), nameof(AfterGetCanonicalVars)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(DiamondDiadem), "ExtraHoverTips")!,
            postfix: new HarmonyMethod(typeof(DiamondDiademV01071Handler), nameof(AfterGetExtraHoverTips)));
        harmony.Patch(
            AccessTools.Method(typeof(DiamondDiadem), nameof(DiamondDiadem.AfterSideTurnStart), new[] { typeof(CombatSide), typeof(IReadOnlyList<Creature>), typeof(ICombatState) })!,
            prefix: new HarmonyMethod(typeof(DiamondDiademV01071Handler), nameof(BeforeAfterSideTurnStart)));

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(RelicModel), nameof(RelicModel.ShowCounter))!,
            postfix: new HarmonyMethod(typeof(DiamondDiademV01071Handler), nameof(AfterRelicShowCounter)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(RelicModel), nameof(RelicModel.DisplayAmount))!,
            postfix: new HarmonyMethod(typeof(DiamondDiademV01071Handler), nameof(AfterRelicDisplayAmount)));

        harmony.Patch(
            AccessTools.Method(typeof(AbstractModel), nameof(AbstractModel.AfterCardPlayed), new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            prefix: new HarmonyMethod(typeof(DiamondDiademV01071Handler), nameof(BeforeAbstractAfterCardPlayed)));
        harmony.Patch(
            AccessTools.Method(typeof(AbstractModel), nameof(AbstractModel.BeforeSideTurnEnd), new[] { typeof(PlayerChoiceContext), typeof(CombatSide), typeof(IEnumerable<Creature>) })!,
            prefix: new HarmonyMethod(typeof(DiamondDiademV01071Handler), nameof(BeforeAbstractBeforeSideTurnEnd)));
        harmony.Patch(
            AccessTools.Method(typeof(AbstractModel), nameof(AbstractModel.ModifyDamageMultiplicative), new[] { typeof(Creature), typeof(decimal), typeof(ValueProp), typeof(Creature), typeof(CardModel), typeof(CardPlay) })!,
            prefix: new HarmonyMethod(typeof(DiamondDiademV01071Handler), nameof(BeforeAbstractModifyDamageMultiplicative)));
        harmony.Patch(
            AccessTools.Method(typeof(AbstractModel), nameof(AbstractModel.AfterSideTurnEnd), new[] { typeof(PlayerChoiceContext), typeof(CombatSide), typeof(IEnumerable<Creature>) })!,
            prefix: new HarmonyMethod(typeof(DiamondDiademV01071Handler), nameof(BeforeAbstractAfterSideTurnEnd)));
        harmony.Patch(
            AccessTools.Method(typeof(AbstractModel), nameof(AbstractModel.AfterCombatEnd), new[] { typeof(CombatRoom) })!,
            prefix: new HarmonyMethod(typeof(DiamondDiademV01071Handler), nameof(BeforeAbstractAfterCombatEnd)));
    }

    private static void AfterGetCanonicalVars(DiamondDiadem __instance, ref IEnumerable<DynamicVar> __result)
    {
        if (PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.107.1"))
        {
            __result = new DynamicVar[] { new DynamicVar("CardThreshold", 2m) };
        }
    }

    private static void AfterGetExtraHoverTips(DiamondDiadem __instance, ref IEnumerable<IHoverTip> __result)
    {
        if (PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.107.1"))
        {
            __result = Array.Empty<IHoverTip>();
        }
    }

    private static bool BeforeAfterSideTurnStart(ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        // Disable v0.111.1 Turn-1 20 Block + Blur
        __result = Task.CompletedTask;
        return false;
    }

    private static void AfterRelicShowCounter(RelicModel __instance, ref bool __result)
    {
        if (__instance is DiamondDiadem && _isActive())
        {
            __result = CombatManager.Instance.IsInProgress;
        }
    }

    private static void AfterRelicDisplayAmount(RelicModel __instance, ref int __result)
    {
        if (__instance is DiamondDiadem diadem && _isActive())
        {
            __result = States.TryGetValue(diadem, out DiademState? state) ? state.CardsPlayedThisTurn : 0;
        }
    }

    private static bool BeforeAbstractAfterCardPlayed(AbstractModel __instance, CardPlay cardPlay, ref Task __result)
    {
        if (__instance is not DiamondDiadem diadem || !_isActive())
        {
            return true;
        }

        if (cardPlay.Card.Owner == diadem.Owner && CombatManager.Instance.IsInProgress)
        {
            DiademState state = States.GetOrCreateValue(diadem);
            state.CardsPlayedThisTurn++;
            RefreshCounter(diadem, state);
        }

        __result = Task.CompletedTask;
        return false;
    }

    private static bool BeforeAbstractBeforeSideTurnEnd(AbstractModel __instance, IEnumerable<Creature> participants, ref Task __result)
    {
        if (__instance is not DiamondDiadem diadem || !_isActive())
        {
            return true;
        }

        if (participants.Contains(diadem.Owner.Creature))
        {
            DiademState state = States.GetOrCreateValue(diadem);
            if (state.CardsPlayedThisTurn <= diadem.DynamicVars["CardThreshold"].BaseValue)
            {
                diadem.Flash();
                state.HalfDamageActive = true;
            }
            state.CardsPlayedThisTurn = 0;
            RefreshCounter(diadem, state);
        }

        __result = Task.CompletedTask;
        return false;
    }

    private static bool BeforeAbstractModifyDamageMultiplicative(
        AbstractModel __instance,
        Creature? target,
        ValueProp props,
        ref decimal __result)
    {
        if (__instance is not DiamondDiadem diadem || !_isActive())
        {
            return true;
        }

        if (target == diadem.Owner.Creature &&
            props.IsPoweredAttack() &&
            States.TryGetValue(diadem, out DiademState? state) &&
            state.HalfDamageActive)
        {
            __result = 0.5m;
            return false;
        }

        __result = 1m;
        return false;
    }

    private static bool BeforeAbstractAfterSideTurnEnd(AbstractModel __instance, CombatSide side, ref Task __result)
    {
        if (__instance is not DiamondDiadem diadem || !_isActive())
        {
            return true;
        }

        if (side == CombatSide.Enemy && States.TryGetValue(diadem, out DiademState? state))
        {
            state.HalfDamageActive = false;
        }

        __result = Task.CompletedTask;
        return false;
    }

    private static bool BeforeAbstractAfterCombatEnd(AbstractModel __instance, ref Task __result)
    {
        if (__instance is not DiamondDiadem diadem || !_isActive())
        {
            return true;
        }

        DiademState state = States.GetOrCreateValue(diadem);
        state.CardsPlayedThisTurn = 0;
        state.HalfDamageActive = false;
        diadem.Status = RelicStatus.Normal;
        InvokeDisplayAmountChangedMethod?.Invoke(diadem, null);

        __result = Task.CompletedTask;
        return false;
    }

    private static void RefreshCounter(DiamondDiadem diadem, DiademState state)
    {
        diadem.Status = state.CardsPlayedThisTurn <= diadem.DynamicVars["CardThreshold"].BaseValue
            ? RelicStatus.Active
            : RelicStatus.Normal;
        InvokeDisplayAmountChangedMethod?.Invoke(diadem, null);
    }
}

/// <summary>
/// v0.111.1 -> v0.107.1: Distinguished Cape causes you to lose 9 Max HP and gain 3 Apparitions (no Curses).
/// Verified line-for-line against decompiled v0.107.1 DistinguishedCape.cs.
/// </summary>
public sealed class DistinguishedCapeV01071Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "RELIC.DISTINGUISHED_CAPE@0.107.1";
    public string EntityId => "RELIC.DISTINGUISHED_CAPE";
    public string TargetVersion => "0.107.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(DistinguishedCape), "CanonicalVars") == null ||
            AccessTools.Method(typeof(DistinguishedCape), nameof(DistinguishedCape.AfterObtained), Type.EmptyTypes) == null ||
            AccessTools.PropertyGetter(typeof(Vakuu), "Pool2") == null)
        {
            reason = "Missing DistinguishedCape / Vakuu.Pool2 members for v0.107.1 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(DistinguishedCape), "CanonicalVars")!,
            postfix: new HarmonyMethod(typeof(DistinguishedCapeV01071Handler), nameof(AfterGetCanonicalVars)));
        harmony.Patch(
            AccessTools.Method(typeof(DistinguishedCape), nameof(DistinguishedCape.AfterObtained), Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(DistinguishedCapeV01071Handler), nameof(BeforeAfterObtained)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(Vakuu), "Pool2")!,
            postfix: new HarmonyMethod(typeof(DistinguishedCapeV01071Handler), nameof(AfterGetVakuuPool2)));
    }

    private static void AfterGetVakuuPool2(ref List<EventOption> __result)
    {
        if (!_isActive() || __result == null)
        {
            return;
        }

        foreach (EventOption opt in __result)
        {
            if (opt.Relic is DistinguishedCape)
            {
                opt.ThatDecreasesMaxHp(9m);
            }
        }
    }

    private static void AfterGetCanonicalVars(DistinguishedCape __instance, ref IEnumerable<DynamicVar> __result)
    {
        if (PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.107.1"))
        {
            __result = new DynamicVar[]
            {
                new HpLossVar(9m),
                new CardsVar(3)
            };
        }
    }

    private static bool BeforeAfterObtained(DistinguishedCape __instance, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalAfterObtained(__instance);
        return false;
    }

    private static async Task RunHistoricalAfterObtained(DistinguishedCape relic)
    {
        await CreatureCmd.LoseMaxHp(new ThrowingPlayerChoiceContext(), relic.Owner.Creature, relic.DynamicVars.HpLoss.BaseValue, null);
        var results = new List<CardPileAddResult>();
        for (int i = 0; i < relic.DynamicVars.Cards.IntValue; i++)
        {
            CardModel card = relic.Owner.RunState.CreateCard<Apparition>(relic.Owner);
            results.Add(await CardPileCmd.Add(card, PileType.Deck));
        }
        CardCmd.PreviewCardPileAdd(results, 2f);
    }
}

/// <summary>
/// v0.111.1 -> v0.107.1: Sere Talon adds 2 random Curses and 3 Wishes to your Deck (no -9 Max HP).
/// Verified line-for-line against decompiled v0.107.1 SereTalon.cs.
/// </summary>
public sealed class SereTalonV01071Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;
    private static readonly MethodInfo? EventOptionWillKillPlayerSetter =
        AccessTools.PropertySetter(typeof(EventOption), nameof(EventOption.WillKillPlayer));

    public string HandlerId => "RELIC.SERE_TALON@0.107.1";
    public string EntityId => "RELIC.SERE_TALON";
    public string TargetVersion => "0.107.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(SereTalon), "CanonicalVars") == null ||
            AccessTools.Method(typeof(SereTalon), nameof(SereTalon.AfterObtained), Type.EmptyTypes) == null ||
            AccessTools.PropertyGetter(typeof(Vakuu), "Pool2") == null ||
            EventOptionWillKillPlayerSetter == null)
        {
            reason = "Missing SereTalon / Vakuu.Pool2 / EventOption.WillKillPlayer members for v0.107.1 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(SereTalon), "CanonicalVars")!,
            postfix: new HarmonyMethod(typeof(SereTalonV01071Handler), nameof(AfterGetCanonicalVars)));
        harmony.Patch(
            AccessTools.Method(typeof(SereTalon), nameof(SereTalon.AfterObtained), Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(SereTalonV01071Handler), nameof(BeforeAfterObtained)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(Vakuu), "Pool2")!,
            postfix: new HarmonyMethod(typeof(SereTalonV01071Handler), nameof(AfterGetVakuuPool2)));
    }

    private static void AfterGetVakuuPool2(ref List<EventOption> __result)
    {
        if (!_isActive() || __result == null)
        {
            return;
        }

        foreach (EventOption opt in __result)
        {
            if (opt.Relic is SereTalon)
            {
                EventOptionWillKillPlayerSetter?.Invoke(opt, new object?[] { null });
            }
        }
    }

    private static void AfterGetCanonicalVars(SereTalon __instance, ref IEnumerable<DynamicVar> __result)
    {
        if (PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.107.1"))
        {
            __result = new DynamicVar[]
            {
                new DynamicVar("Curses", 2m),
                new DynamicVar("Wishes", 3m)
            };
        }
    }

    private static bool BeforeAfterObtained(SereTalon __instance, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalAfterObtained(__instance);
        return false;
    }

    private static async Task RunHistoricalAfterObtained(SereTalon relic)
    {
        List<CardModel> availableCurses = ModelDb.CardPool<CurseCardPool>()
            .GetUnlockedCards(relic.Owner.UnlockState, relic.Owner.RunState.CardMultiplayerConstraint)
            .Where(c => c.CanBeGeneratedByModifiers)
            .OrderBy(c => c.Id)
            .ToList();

        var curseResults = new List<CardPileAddResult>();
        for (int i = 0; i < relic.DynamicVars["Curses"].IntValue && availableCurses.Count > 0; i++)
        {
            CardModel picked = relic.Owner.PlayerRng.NonCombatGeneration.NextItem(availableCurses)!;
            availableCurses.Remove(picked);
            CardModel card = relic.Owner.RunState.CreateCard(picked, relic.Owner);
            curseResults.Add(await CardPileCmd.Add(card, PileType.Deck));
        }

        CardCmd.PreviewCardPileAdd(curseResults, 2f);
        await Cmd.Wait(0.75f);

        var wishResults = new List<CardPileAddResult>();
        for (int i = 0; i < relic.DynamicVars["Wishes"].IntValue; i++)
        {
            CardModel wish = relic.Owner.RunState.CreateCard(ModelDb.Card<Wish>(), relic.Owner);
            wishResults.Add(await CardPileCmd.Add(wish, PileType.Deck));
        }

        CardCmd.PreviewCardPileAdd(wishResults, 2f);
        await Cmd.Wait(0.75f);
    }
}

/// <summary>
/// v0.111.1 -> v0.107.1: Toasty Mittens Exhausts the top card of your Draw Pile (before hand draw, skipping Innate on Turn 1)
/// and grants 1 Strength instead of choosing 1 card from Hand after draw.
/// Verified line-for-line against decompiled v0.107.1 ToastyMittens.cs.
/// </summary>
public sealed class ToastyMittensV01071Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "RELIC.TOASTY_MITTENS@0.107.1";
    public string EntityId => "RELIC.TOASTY_MITTENS";
    public string TargetVersion => "0.107.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(ToastyMittens), nameof(ToastyMittens.AfterPlayerTurnStart), new[] { typeof(PlayerChoiceContext), typeof(Player) }) == null ||
            AccessTools.Method(typeof(AbstractModel), nameof(AbstractModel.BeforeHandDraw), new[] { typeof(Player), typeof(PlayerChoiceContext), typeof(ICombatState) }) == null)
        {
            reason = "Missing ToastyMittens / AbstractModel.BeforeHandDraw members for v0.107.1 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.Method(typeof(ToastyMittens), nameof(ToastyMittens.AfterPlayerTurnStart), new[] { typeof(PlayerChoiceContext), typeof(Player) })!,
            prefix: new HarmonyMethod(typeof(ToastyMittensV01071Handler), nameof(BeforeAfterPlayerTurnStart)));
        harmony.Patch(
            AccessTools.Method(typeof(AbstractModel), nameof(AbstractModel.BeforeHandDraw), new[] { typeof(Player), typeof(PlayerChoiceContext), typeof(ICombatState) })!,
            prefix: new HarmonyMethod(typeof(ToastyMittensV01071Handler), nameof(BeforeAbstractBeforeHandDraw)));
    }

    private static bool BeforeAfterPlayerTurnStart(ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = Task.CompletedTask;
        return false;
    }

    private static bool BeforeAbstractBeforeHandDraw(AbstractModel __instance, Player player, PlayerChoiceContext choiceContext, ref Task __result)
    {
        if (__instance is not ToastyMittens relic || !_isActive())
        {
            return true;
        }

        if (player != relic.Owner)
        {
            __result = Task.CompletedTask;
            return false;
        }

        __result = RunHistoricalBeforeHandDraw(relic, player, choiceContext);
        return false;
    }

    private static async Task RunHistoricalBeforeHandDraw(ToastyMittens relic, Player player, PlayerChoiceContext choiceContext)
    {
        relic.Flash();
        await CardPileCmd.ShuffleIfNecessary(choiceContext, relic.Owner);
        IReadOnlyList<CardModel> drawCards = PileType.Draw.GetPile(player).Cards;
        CardModel? target = null;
        if (relic.Owner.PlayerCombatState!.TurnNumber == 1)
        {
            target = drawCards.FirstOrDefault(c => !c.Keywords.Contains(CardKeyword.Innate));
        }
        target ??= drawCards.FirstOrDefault();

        if (target != null)
        {
            await CardCmd.Exhaust(choiceContext, target);
        }

        await PowerCmd.Apply<StrengthPower>(choiceContext, player.Creature, relic.DynamicVars.Strength.BaseValue, player.Creature, null);
    }
}
