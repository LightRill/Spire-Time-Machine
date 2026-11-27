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
/// v0.111.1 -> v0.107.1: Restores removed/renamed card Scare ("恫吓") on Sidestep ("侧步"):
/// 0-cost Uncommon Silent Skill, AllEnemies target, Exhaust (removed on upgrade via DataCardPatcher),
/// applies 1 Weak to ALL hittable enemies with Weak hovertip and authentic v0.107.1 portrait.
/// Verified line-for-line against decompiled v0.107.1 Scare.cs.
/// </summary>
public sealed class SidestepScareV01071Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.SIDESTEP@0.107.1";
    public string EntityId => "CARD.SIDESTEP";
    public string TargetVersion => "0.107.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(CardModel), nameof(CardModel.TargetType)) == null ||
            AccessTools.PropertyGetter(typeof(Sidestep), "ExtraHoverTips") == null ||
            AccessTools.Method(typeof(Sidestep), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null)
        {
            reason = "Missing Sidestep/CardModel members required for v0.107.1 Scare rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(CardModel), nameof(CardModel.TargetType))!,
            postfix: new HarmonyMethod(typeof(SidestepScareV01071Handler), nameof(AfterGetTargetType)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(Sidestep), "ExtraHoverTips")!,
            prefix: new HarmonyMethod(typeof(SidestepScareV01071Handler), nameof(BeforeExtraHoverTips)));
        harmony.Patch(
            AccessTools.Method(typeof(Sidestep), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            prefix: new HarmonyMethod(typeof(SidestepScareV01071Handler), nameof(BeforeOnPlay)));
    }

    private static bool IsScareContext(CardModel instance)
        => instance is Sidestep && PreviewOverrideScope.IsVersionActiveFor(instance, _isActive, "0.107.1");

    private static void AfterGetTargetType(CardModel __instance, ref TargetType __result)
    {
        if (IsScareContext(__instance))
        {
            __result = TargetType.AllEnemies;
        }
    }

    private static bool BeforeExtraHoverTips(Sidestep __instance, ref IEnumerable<IHoverTip> __result)
    {
        if (!IsScareContext(__instance))
        {
            return true;
        }

        __result = new[] { HoverTipFactory.FromPower<WeakPower>() };
        return false;
    }

    private static bool BeforeOnPlay(Sidestep __instance, PlayerChoiceContext choiceContext, ref Task __result)
    {
        if (!IsScareContext(__instance))
        {
            return true;
        }

        __result = RunHistoricalScareOnPlay(__instance, choiceContext);
        return false;
    }

    private static async Task RunHistoricalScareOnPlay(Sidestep card, PlayerChoiceContext choiceContext)
    {
        await CreatureCmd.TriggerAnim(card.Owner.Creature, "Cast", card.Owner.Character.CastAnimDelay);
        foreach (Creature hittableEnemy in card.CombatState!.HittableEnemies)
        {
            await PowerCmd.Apply<WeakPower>(choiceContext, hittableEnemy, 1m, card.Owner.Creature, card);
        }
    }
}
