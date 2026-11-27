using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History.Entries;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.ValueProps;

namespace SpireTimeMachine.Engine.Handlers;

/// <summary>
/// v0.113.0 -> v0.111.1: Forgotten Ritual no longer requires a card to have been Exhausted this turn.
/// </summary>
public sealed class ForgottenRitualV01111Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.FORGOTTEN_RITUAL@0.111.1";
    public string EntityId => "CARD.FORGOTTEN_RITUAL";
    public string TargetVersion => "0.111.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(ForgottenRitual), "WasCardExhaustedThisTurn") == null)
        {
            reason = "Missing ForgottenRitual.WasCardExhaustedThisTurn getter.";
            return false;
        }
        if (AccessTools.PropertyGetter(typeof(ForgottenRitual), "ShouldGlowGoldInternal") == null)
        {
            reason = "Missing ForgottenRitual.ShouldGlowGoldInternal getter.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        MethodInfo exhaustedGetter = AccessTools.PropertyGetter(typeof(ForgottenRitual), "WasCardExhaustedThisTurn")!;
        harmony.Patch(exhaustedGetter, postfix: new HarmonyMethod(typeof(ForgottenRitualV01111Handler), nameof(AfterWasCardExhaustedThisTurn)));

        MethodInfo glowGetter = AccessTools.PropertyGetter(typeof(ForgottenRitual), "ShouldGlowGoldInternal")!;
        harmony.Patch(glowGetter, postfix: new HarmonyMethod(typeof(ForgottenRitualV01111Handler), nameof(AfterShouldGlowGoldInternal)));
    }

    private static void AfterWasCardExhaustedThisTurn(ForgottenRitual __instance, ref bool __result)
    {
        if (PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.111.1"))
        {
            __result = true;
        }
    }

    private static void AfterShouldGlowGoldInternal(ForgottenRitual __instance, ref bool __result)
    {
        if (PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.111.1"))
        {
            __result = false;
        }
    }
}

/// <summary>
/// v0.113.0 -> v0.111.1: Expertise draws 2(3) cards and only grants Single-Turn Retain to those drawn cards
/// instead of applying RetainHandPower to the entire hand.
/// Verified line-for-line against decompiled v0.111.1 Expertise.cs.
/// </summary>
public sealed class ExpertiseV01111Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.EXPERTISE@0.111.1";
    public string EntityId => "CARD.EXPERTISE";
    public string TargetVersion => "0.111.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(Expertise), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null)
        {
            reason = "Missing Expertise.OnPlay.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        MethodInfo onPlay = AccessTools.Method(typeof(Expertise), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!;
        harmony.Patch(onPlay, prefix: new HarmonyMethod(typeof(ExpertiseV01111Handler), nameof(BeforeOnPlay)));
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
        foreach (CardModel drawn in await CardPileCmd.Draw(choiceContext, card.DynamicVars.Cards.IntValue, card.Owner))
        {
            CardCmd.ApplySingleTurnRetain(drawn);
        }
    }
}

/// <summary>
/// v0.113.0 -> v0.111.1: Expect a Fight gains 15(16) Block + 5(8) extra Block per Strength
/// instead of 15(20) Block + reducing Attack costs in Hand by 1.
/// Verified line-for-line against decompiled v0.111.1 ExpectAFight.cs.
/// </summary>
public sealed class ExpectAFightV01111Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.EXPECT_A_FIGHT@0.111.1";
    public string EntityId => "CARD.EXPECT_A_FIGHT";
    public string TargetVersion => "0.111.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(ExpectAFight), "CanonicalVars") == null ||
            AccessTools.PropertyGetter(typeof(CardModel), "ExtraHoverTips") == null ||
            AccessTools.Method(typeof(ExpectAFight), "OnUpgrade", Type.EmptyTypes) == null ||
            AccessTools.Method(typeof(ExpectAFight), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null)
        {
            reason = "Missing ExpectAFight members required for v0.111.1 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(ExpectAFight), "CanonicalVars")!,
            postfix: new HarmonyMethod(typeof(ExpectAFightV01111Handler), nameof(AfterGetCanonicalVars)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(CardModel), "ExtraHoverTips")!,
            postfix: new HarmonyMethod(typeof(ExpectAFightV01111Handler), nameof(AfterCardExtraHoverTips)));
        harmony.Patch(
            AccessTools.Method(typeof(ExpectAFight), "OnUpgrade", Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(ExpectAFightV01111Handler), nameof(BeforeOnUpgrade)));
        harmony.Patch(
            AccessTools.Method(typeof(ExpectAFight), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            prefix: new HarmonyMethod(typeof(ExpectAFightV01111Handler), nameof(BeforeOnPlay)));
    }

    private static void AfterGetCanonicalVars(ExpectAFight __instance, ref IEnumerable<DynamicVar> __result)
    {
        if (!PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.111.1"))
        {
            return;
        }

        __result = new DynamicVar[]
        {
            new CalculationBaseVar(15m),
            new CalculationExtraVar(5m),
            new CalculatedBlockVar(ValueProp.Move).WithMultiplier(
                (CardModel card, Creature? _) => card.Owner?.Creature != null
                    ? Math.Max(0, card.Owner.Creature.GetPowerAmount<StrengthPower>())
                    : 0)
        };
    }

    private static void AfterCardExtraHoverTips(CardModel __instance, ref IEnumerable<IHoverTip> __result)
    {
        if (__instance is ExpectAFight card && PreviewOverrideScope.IsVersionActiveFor(card, _isActive, "0.111.1"))
        {
            __result = new IHoverTip[] { HoverTipFactory.FromPower<StrengthPower>() };
        }
    }

    private static bool BeforeOnUpgrade(ExpectAFight __instance)
    {
        if (!PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.111.1"))
        {
            return true;
        }

        __instance.DynamicVars.CalculationBase.UpgradeValueBy(1m);
        __instance.DynamicVars.CalculationExtra.UpgradeValueBy(3m);
        return false;
    }

    private static bool BeforeOnPlay(ExpectAFight __instance, CardPlay cardPlay, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalOnPlay(__instance, cardPlay);
        return false;
    }

    private static async Task RunHistoricalOnPlay(ExpectAFight card, CardPlay cardPlay)
    {
        await CreatureCmd.TriggerAnim(card.Owner.Creature, "Cast", card.Owner.Character.CastAnimDelay);
        await CreatureCmd.GainBlock(
            card.Owner.Creature,
            card.DynamicVars.CalculatedBlock.Calculate(cardPlay.Target),
            card.DynamicVars.CalculatedBlock.Props,
            cardPlay);
    }
}

/// <summary>
/// v0.113.0 -> v0.111.1: Memento Mori costs 1 without Sly, targets AnyEnemy, and deals 9(11) damage
/// + 4(5) extra damage per card discarded this turn (instead of 3-cost Sly 19(23) to lowest HP enemy).
/// Verified line-for-line against decompiled v0.111.1 MementoMori.cs.
/// </summary>
public sealed class MementoMoriV01111Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.MEMENTO_MORI@0.111.1";
    public string EntityId => "CARD.MEMENTO_MORI";
    public string TargetVersion => "0.111.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(CardModel), "TargetType") == null ||
            AccessTools.PropertyGetter(typeof(MementoMori), "CanonicalVars") == null ||
            AccessTools.Method(typeof(MementoMori), "OnUpgrade", Type.EmptyTypes) == null ||
            AccessTools.Method(typeof(MementoMori), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null)
        {
            reason = "Missing MementoMori / CardModel members required for v0.111.1 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(CardModel), "TargetType")!,
            postfix: new HarmonyMethod(typeof(MementoMoriV01111Handler), nameof(AfterGetTargetType)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(MementoMori), "CanonicalVars")!,
            postfix: new HarmonyMethod(typeof(MementoMoriV01111Handler), nameof(AfterGetCanonicalVars)));
        harmony.Patch(
            AccessTools.Method(typeof(MementoMori), "OnUpgrade", Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(MementoMoriV01111Handler), nameof(BeforeOnUpgrade)));
        harmony.Patch(
            AccessTools.Method(typeof(MementoMori), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            prefix: new HarmonyMethod(typeof(MementoMoriV01111Handler), nameof(BeforeOnPlay)));
    }

    private static void AfterGetTargetType(CardModel __instance, ref TargetType __result)
    {
        if (__instance is MementoMori card && PreviewOverrideScope.IsVersionActiveFor(card, _isActive, "0.111.1"))
        {
            __result = TargetType.AnyEnemy;
        }
    }

    private static void AfterGetCanonicalVars(MementoMori __instance, ref IEnumerable<DynamicVar> __result)
    {
        if (!PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.111.1"))
        {
            return;
        }

        __result = new DynamicVar[]
        {
            new CalculationBaseVar(9m),
            new ExtraDamageVar(4m),
            new CalculatedDamageVar(ValueProp.Move).WithMultiplier(CountDiscardsThisTurn)
        };
    }

    private static decimal CountDiscardsThisTurn(CardModel card, Creature? _)
    {
        if (card.Owner?.Creature == null || card.CombatState == null)
        {
            return 0m;
        }

        return CombatManager.Instance.History.Entries
            .OfType<CardDiscardedEntry>()
            .Count(e => e.HappenedThisTurn(card.CombatState) && e.Actor == card.Owner.Creature);
    }

    private static bool BeforeOnUpgrade(MementoMori __instance)
    {
        if (!PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.111.1"))
        {
            return true;
        }

        __instance.DynamicVars.CalculationBase.UpgradeValueBy(2m);
        __instance.DynamicVars.ExtraDamage.UpgradeValueBy(1m);
        return false;
    }

    private static bool BeforeOnPlay(MementoMori __instance, PlayerChoiceContext choiceContext, CardPlay cardPlay, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalOnPlay(__instance, choiceContext, cardPlay);
        return false;
    }

    private static async Task RunHistoricalOnPlay(MementoMori card, PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        ArgumentNullException.ThrowIfNull(cardPlay.Target, "cardPlay.Target");
        await DamageCmd.Attack(card.DynamicVars.CalculatedDamage)
            .FromCard(card, cardPlay)
            .Targeting(cardPlay.Target)
            .WithHitFx("vfx/vfx_attack_slash")
            .Execute(choiceContext);
    }
}
