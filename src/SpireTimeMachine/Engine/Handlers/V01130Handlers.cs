using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History.Entries;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Ascension;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Gold;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.Extensions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;
using MegaCrit.Sts2.Core.MonsterMoves.MonsterMoveStateMachine;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.ValueProps;
using ByrdpipRelic = MegaCrit.Sts2.Core.Models.Relics.Byrdpip;

namespace SpireTimeMachine.Engine.Handlers;

public sealed class SicEmLegacyInstanceHandler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;
    private static readonly MethodInfo? Getter = AccessTools.DeclaredPropertyGetter(typeof(SicEmPower), nameof(SicEmPower.InstanceType));

    public string HandlerId => "CARD.SIC_EM@0.111.1";
    public string EntityId => "CARD.SIC_EM";
    public string TargetVersion => "0.111.1";

    public bool CheckCompatibility(out string? reason)
    {
        reason = Getter?.ReturnType == typeof(PowerInstanceType) ? null : "Missing SicEmPower.InstanceType getter.";
        return reason == null;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;
        harmony.Patch(Getter, postfix: new HarmonyMethod(typeof(SicEmLegacyInstanceHandler), nameof(AfterInstanceType)));
    }

    private static void AfterInstanceType(SicEmPower __instance, ref PowerInstanceType __result)
    {
        if (PreviewOverrideScope.IsHandlerActiveForEntity(__instance, "CARD.SIC_EM", "CARD.SIC_EM@0.111.1", _isActive, "0.111.1"))
        {
            __result = PowerInstanceType.None;
        }
    }
}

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

/// <summary>
/// v0.113.0 -> v0.111.1: Dowsing requires entering 5 '?' rooms (instead of 4) to transform into Abundance,
/// and does not filter Monster/Elite rooms out of '?' rooms once 3 rooms have been entered.
/// Verified line-for-line against decompiled v0.111.1 Dowsing.cs.
/// </summary>
public sealed class DowsingV01111Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.DOWSING@0.111.1";
    public string EntityId => "CARD.DOWSING";
    public string TargetVersion => "0.111.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(Dowsing), "CanonicalVars") == null ||
            AccessTools.PropertySetter(typeof(Dowsing), nameof(Dowsing.RoomsEntered)) == null ||
            AccessTools.Method(typeof(Dowsing), nameof(Dowsing.BeforeRoomEntered), new[] { typeof(AbstractRoom) }) == null ||
            AccessTools.Method(typeof(Dowsing), nameof(Dowsing.ModifyUnknownMapPointRoomTypes), new[] { typeof(IReadOnlySet<RoomType>) }) == null)
        {
            reason = "Missing Dowsing members required for v0.111.1 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(Dowsing), "CanonicalVars")!,
            postfix: new HarmonyMethod(typeof(DowsingV01111Handler), nameof(AfterGetCanonicalVars)));
        harmony.Patch(
            AccessTools.PropertySetter(typeof(Dowsing), nameof(Dowsing.RoomsEntered))!,
            postfix: new HarmonyMethod(typeof(DowsingV01111Handler), nameof(AfterSetRoomsEntered)));
        harmony.Patch(
            AccessTools.Method(typeof(Dowsing), nameof(Dowsing.BeforeRoomEntered), new[] { typeof(AbstractRoom) })!,
            prefix: new HarmonyMethod(typeof(DowsingV01111Handler), nameof(BeforeBeforeRoomEntered)));
        harmony.Patch(
            AccessTools.Method(typeof(Dowsing), nameof(Dowsing.ModifyUnknownMapPointRoomTypes), new[] { typeof(IReadOnlySet<RoomType>) })!,
            prefix: new HarmonyMethod(typeof(DowsingV01111Handler), nameof(BeforeModifyUnknownMapPointRoomTypes)));
    }

    private static void AfterGetCanonicalVars(Dowsing __instance, ref IEnumerable<DynamicVar> __result)
    {
        if (PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.111.1"))
        {
            __result = new DynamicVar[] { new DynamicVar("Rooms", 5m) };
        }
    }

    private static void AfterSetRoomsEntered(Dowsing __instance)
    {
        if (PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.111.1"))
        {
            __instance.DynamicVars["Rooms"].BaseValue = 5 - __instance.RoomsEntered;
        }
    }

    private static bool BeforeBeforeRoomEntered(Dowsing __instance, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalBeforeRoomEntered(__instance);
        return false;
    }

    private static async Task RunHistoricalBeforeRoomEntered(Dowsing card)
    {
        CardPile? pile = card.Pile;
        if (pile == null || pile.Type != PileType.Deck || card.Owner.RunState.CurrentRoomCount > 1)
        {
            return;
        }

        MapPoint? currentMapPoint = card.Owner.RunState.CurrentMapPoint;
        if (currentMapPoint != null && currentMapPoint.PointType == MapPointType.Unknown)
        {
            card.RoomsEntered++;
            if (card.RoomsEntered >= 5)
            {
                PlayerCmd.CompleteQuest(card);
                await CardCmd.TransformTo<Abundance>(card);
            }
        }
    }

    private static bool BeforeModifyUnknownMapPointRoomTypes(
        IReadOnlySet<RoomType> roomTypes,
        ref IReadOnlySet<RoomType> __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = roomTypes;
        return false;
    }
}

/// <summary>
/// v0.113.0 -> v0.111.1: Byrdpip does not track Byrd Swoop plays or offer the Evolve option at Rest Sites.
/// Verified line-for-line against decompiled v0.111.1 Byrdpip.cs.
/// </summary>
public sealed class ByrdpipV01111Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "RELIC.BYRDPIP@0.111.1";
    public string EntityId => "RELIC.BYRDPIP";
    public string TargetVersion => "0.111.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(ByrdpipRelic), nameof(ByrdpipRelic.ShowCounter)) == null ||
            AccessTools.PropertyGetter(typeof(ByrdpipRelic), "CanonicalVars") == null ||
            AccessTools.Method(typeof(ByrdpipRelic), nameof(ByrdpipRelic.AfterCardPlayed), new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null ||
            AccessTools.Method(typeof(ByrdpipRelic), nameof(ByrdpipRelic.TryModifyRestSiteOptions), new[] { typeof(Player), typeof(ICollection<RestSiteOption>) }) == null)
        {
            reason = "Missing Byrdpip members required for v0.111.1 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(ByrdpipRelic), nameof(ByrdpipRelic.ShowCounter))!,
            postfix: new HarmonyMethod(typeof(ByrdpipV01111Handler), nameof(AfterGetShowCounter)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(ByrdpipRelic), "CanonicalVars")!,
            postfix: new HarmonyMethod(typeof(ByrdpipV01111Handler), nameof(AfterGetCanonicalVars)));
        harmony.Patch(
            AccessTools.Method(typeof(ByrdpipRelic), nameof(ByrdpipRelic.AfterCardPlayed), new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            prefix: new HarmonyMethod(typeof(ByrdpipV01111Handler), nameof(BeforeAfterCardPlayed)));
        harmony.Patch(
            AccessTools.Method(typeof(ByrdpipRelic), nameof(ByrdpipRelic.TryModifyRestSiteOptions), new[] { typeof(Player), typeof(ICollection<RestSiteOption>) })!,
            prefix: new HarmonyMethod(typeof(ByrdpipV01111Handler), nameof(BeforeTryModifyRestSiteOptions)));
    }

    private static void AfterGetShowCounter(ByrdpipRelic __instance, ref bool __result)
    {
        if (PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.111.1"))
        {
            __result = false;
        }
    }

    private static void AfterGetCanonicalVars(ByrdpipRelic __instance, ref IEnumerable<DynamicVar> __result)
    {
        if (PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.111.1"))
        {
            __result = Array.Empty<DynamicVar>();
        }
    }

    private static bool BeforeAfterCardPlayed(ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = Task.CompletedTask;
        return false;
    }

    private static bool BeforeTryModifyRestSiteOptions(ref bool __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = false;
        return false;
    }
}

/// <summary>
/// v0.113.0 -> v0.111.1: Infested Prism's Turn 2 move is Radiate (11/A9:13 damage + 11/A9:13 Block)
/// instead of Jab 2 (15/A9:17 damage), and Turn 4 Pulsate grants 20/A8:22 Block + Vital Spark
/// instead of applying 1 Vulnerable + Vital Spark.
/// Verified line-for-line against decompiled v0.111.1 InfestedPrism.cs.
/// </summary>
public sealed class InfestedPrismV01111Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    private static readonly MethodInfo? JabDamageGetter = AccessTools.PropertyGetter(typeof(InfestedPrism), "JabDamage");
    private static readonly MethodInfo? VitalSparkAmountGetter = AccessTools.PropertyGetter(typeof(InfestedPrism), "VitalSparkAmount");
    private static readonly MethodInfo? PulsateDamageGetter = AccessTools.PropertyGetter(typeof(InfestedPrism), "PulsateDamage");
    private static readonly MethodInfo? WhirlwindDamageGetter = AccessTools.PropertyGetter(typeof(InfestedPrism), "WhirlwindDamage");
    private static readonly MethodInfo? WhirlwindRepeatGetter = AccessTools.PropertyGetter(typeof(InfestedPrism), "WhirlwindRepeat");
    private static readonly MethodInfo? JabMoveMethod = AccessTools.Method(typeof(InfestedPrism), "JabMove", new[] { typeof(IReadOnlyList<Creature>) });
    private static readonly MethodInfo? WhirlwindMoveMethod = AccessTools.Method(typeof(InfestedPrism), "WhirlwindMove", new[] { typeof(IReadOnlyList<Creature>) });

    public string HandlerId => "MONSTER.INFESTED_PRISM@0.111.1";
    public string EntityId => "MONSTER.INFESTED_PRISM";
    public string TargetVersion => "0.111.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(InfestedPrism), "GenerateMoveStateMachine", Type.EmptyTypes) == null ||
            JabDamageGetter == null ||
            VitalSparkAmountGetter == null ||
            PulsateDamageGetter == null ||
            WhirlwindDamageGetter == null ||
            WhirlwindRepeatGetter == null ||
            JabMoveMethod == null ||
            WhirlwindMoveMethod == null)
        {
            reason = "Missing InfestedPrism members required for v0.111.1 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.Method(typeof(InfestedPrism), "GenerateMoveStateMachine", Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(InfestedPrismV01111Handler), nameof(BeforeGenerateMoveStateMachine)));
    }

    private static int GetRadiateDamage() => AscensionHelper.GetValueIfAscension(AscensionLevel.DeadlyEnemies, 13, 11);
    private static int GetRadiateBlock() => AscensionHelper.GetValueIfAscension(AscensionLevel.DeadlyEnemies, 13, 11);
    private static int GetPulsateBlock() => AscensionHelper.GetValueIfAscension(AscensionLevel.ToughEnemies, 22, 20);

    private static bool BeforeGenerateMoveStateMachine(InfestedPrism __instance, ref MonsterMoveStateMachine __result)
    {
        if (!_isActive())
        {
            return true;
        }

        int jabDamage = (int)JabDamageGetter!.Invoke(__instance, null)!;
        int radiateDamage = GetRadiateDamage();
        int whirlwindDamage = (int)WhirlwindDamageGetter!.Invoke(__instance, null)!;
        int whirlwindRepeat = (int)WhirlwindRepeatGetter!.Invoke(__instance, null)!;
        int pulsateDamage = (int)PulsateDamageGetter!.Invoke(__instance, null)!;

        var jabState = new MoveState(
            "JAB_MOVE",
            targets => (Task)JabMoveMethod!.Invoke(__instance, new object[] { targets })!,
            new SingleAttackIntent(jabDamage));
        var radiateState = new MoveState(
            "RADIATE_MOVE",
            targets => RunRadiateMove(__instance, targets),
            new SingleAttackIntent(radiateDamage),
            new DefendIntent());
        var whirlwindState = new MoveState(
            "WHIRLWIND_MOVE",
            targets => (Task)WhirlwindMoveMethod!.Invoke(__instance, new object[] { targets })!,
            new MultiAttackIntent(whirlwindDamage, whirlwindRepeat));
        var pulsateState = new MoveState(
            "PULSATE_MOVE",
            targets => RunHistoricalPulsateMove(__instance, targets),
            new SingleAttackIntent(pulsateDamage),
            new BuffIntent(),
            new DefendIntent());

        jabState.FollowUpState = radiateState;
        radiateState.FollowUpState = whirlwindState;
        whirlwindState.FollowUpState = pulsateState;
        pulsateState.FollowUpState = jabState;

        __result = new MonsterMoveStateMachine(
            new MonsterState[] { jabState, radiateState, whirlwindState, pulsateState },
            jabState);
        return false;
    }

    private static async Task RunRadiateMove(InfestedPrism monster, IReadOnlyList<Creature> targets)
    {
        await DamageCmd.Attack(GetRadiateDamage())
            .FromMonster(monster)
            .WithAttackerAnim("AttackBlock", 0.25f)
            .WithAttackerFx(null, "event:/sfx/enemy/enemy_attacks/infested_prisms/infested_prisms_attack_defend")
            .WithHitFx("vfx/vfx_attack_slash")
            .Execute(null);
        await CreatureCmd.GainBlock(monster.Creature, GetRadiateBlock(), ValueProp.Move, null);
    }

    private static async Task RunHistoricalPulsateMove(InfestedPrism monster, IReadOnlyList<Creature> targets)
    {
        int pulsateDamage = (int)PulsateDamageGetter!.Invoke(monster, null)!;
        int vitalSparkAmount = (int)VitalSparkAmountGetter!.Invoke(monster, null)!;

        await DamageCmd.Attack(pulsateDamage)
            .FromMonster(monster)
            .WithAttackerAnim("AttackBlock", 0.25f)
            .WithAttackerFx(null, "event:/sfx/enemy/enemy_attacks/infested_prisms/infested_prisms_attack_defend")
            .WithHitFx("vfx/vfx_attack_slash")
            .Execute(null);
        await CreatureCmd.GainBlock(monster.Creature, GetPulsateBlock(), ValueProp.Move, null);
        await PowerCmd.Apply<VitalSparkPower>(new ThrowingPlayerChoiceContext(), monster.Creature, vitalSparkAmount, monster.Creature, null);
    }
}

/// <summary>
/// v0.113.0 -> v0.111.1: Doors of Light and Dark's Light option upgrades 2 random cards
/// instead of letting the player choose 1 card to upgrade.
/// Verified line-for-line against decompiled v0.111.1 DoorsOfLightAndDark.cs.
/// </summary>
public sealed class DoorsOfLightAndDarkV01111Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;
    private static readonly MethodInfo? SetEventFinishedMethod =
        AccessTools.Method(typeof(EventModel), "SetEventFinished", new[] { typeof(LocString) });
    private static readonly MethodInfo? L10NLookupMethod =
        AccessTools.Method(typeof(EventModel), "L10NLookup", new[] { typeof(string) });

    public string HandlerId => "EVENT.DOORS_OF_LIGHT_AND_DARK@0.111.1";
    public string EntityId => "EVENT.DOORS_OF_LIGHT_AND_DARK";
    public string TargetVersion => "0.111.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(EventModel), "CanonicalVars") == null ||
            AccessTools.Method(typeof(DoorsOfLightAndDark), "Light", Type.EmptyTypes) == null ||
            SetEventFinishedMethod == null ||
            L10NLookupMethod == null)
        {
            reason = "Missing DoorsOfLightAndDark / EventModel members required for v0.111.1 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(EventModel), "CanonicalVars")!,
            postfix: new HarmonyMethod(typeof(DoorsOfLightAndDarkV01111Handler), nameof(AfterEventCanonicalVars)));
        harmony.Patch(
            AccessTools.Method(typeof(DoorsOfLightAndDark), "Light", Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(DoorsOfLightAndDarkV01111Handler), nameof(BeforeLight)));
    }

    private static void AfterEventCanonicalVars(EventModel __instance, ref IEnumerable<DynamicVar> __result)
    {
        if (__instance is DoorsOfLightAndDark ev &&
            PreviewOverrideScope.IsVersionActiveFor(ev, _isActive, "0.111.1"))
        {
            __result = new DynamicVar[] { new CardsVar(2) };
        }
    }

    private static bool BeforeLight(DoorsOfLightAndDark __instance, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        int upgradeCount = __instance.DynamicVars.ContainsKey("Cards")
            ? __instance.DynamicVars.Cards.IntValue
            : 2;

        IEnumerable<CardModel> cards = PileType.Deck.GetPile(__instance.Owner!).Cards
            .Where(c => c?.IsUpgradable ?? false)
            .ToList()
            .StableShuffle(__instance.Rng)
            .Take(upgradeCount);

        foreach (CardModel card in cards)
        {
            CardCmd.Upgrade(card);
        }

        object finishedDesc = L10NLookupMethod!.Invoke(__instance, new object[] { "DOORS_OF_LIGHT_AND_DARK.pages.LIGHT.description" })!;
        SetEventFinishedMethod!.Invoke(__instance, new[] { finishedDesc });
        __result = Task.CompletedTask;
        return false;
    }
}

/// <summary>
/// v0.113.0 -> v0.111.1: Zen Weaver's Breathing Techniques option costs 50 Gold (via DataAncientPatcher)
/// and adds 2 copies of Enlightenment to your Deck (instead of 25 Gold for 1 copy).
/// Verified line-for-line against decompiled v0.111.1 ZenWeaver.cs.
/// </summary>
public sealed class ZenWeaverV01111Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;
    private static readonly MethodInfo? SetEventFinishedMethod =
        AccessTools.Method(typeof(EventModel), "SetEventFinished", new[] { typeof(LocString) });
    private static readonly MethodInfo? L10NLookupMethod =
        AccessTools.Method(typeof(EventModel), "L10NLookup", new[] { typeof(string) });

    public string HandlerId => "EVENT.ZEN_WEAVER@0.111.1";
    public string EntityId => "EVENT.ZEN_WEAVER";
    public string TargetVersion => "0.111.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(ZenWeaver), "BreathingTechniques", Type.EmptyTypes) == null ||
            SetEventFinishedMethod == null ||
            L10NLookupMethod == null)
        {
            reason = "Missing ZenWeaver / EventModel members required for v0.111.1 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.Method(typeof(ZenWeaver), "BreathingTechniques", Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(ZenWeaverV01111Handler), nameof(BeforeBreathingTechniques)));
    }

    private static bool BeforeBreathingTechniques(ZenWeaver __instance, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalBreathingTechniques(__instance);
        return false;
    }

    private static async Task RunHistoricalBreathingTechniques(ZenWeaver ev)
    {
        await PlayerCmd.LoseGold(ev.DynamicVars["BreathingTechniquesCost"].IntValue, ev.Owner!, GoldLossType.Spent);
        var cards = new CardModel[2];
        for (int i = 0; i < cards.Length; i++)
        {
            cards[i] = ev.Owner!.RunState.CreateCard<Enlightenment>(ev.Owner);
        }
        CardCmd.PreviewCardPileAdd(await CardPileCmd.Add(cards, PileType.Deck));
        object finishedDesc = L10NLookupMethod!.Invoke(ev, new object[] { "ZEN_WEAVER.pages.BREATHING_TECHNIQUES.description" })!;
        SetEventFinishedMethod!.Invoke(ev, new[] { finishedDesc });
    }
}
