using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History.Entries;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.Extensions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Nodes.Vfx;
using MegaCrit.Sts2.Core.ValueProps;

namespace SpireTimeMachine.Engine.Handlers;

/// <summary>
/// v0.103.2 -> v0.99.1: ArsenalPower grants Strength whenever you PLAY a Colorless card
/// (instead of whenever you create any card in combat). Card upgrade increases ArsenalPower by +1
/// instead of adding Innate (handled by DataCardPatcher).
/// Verified line-for-line against decompiled v0.99.1 Arsenal.cs &amp; ArsenalPower.cs.
/// </summary>
public sealed class ArsenalV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.ARSENAL@0.99.1";
    public string EntityId => "CARD.ARSENAL";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(ArsenalPower), nameof(ArsenalPower.AfterCardGeneratedForCombat), new[] { typeof(CardModel), typeof(Player) }) == null ||
            AccessTools.Method(typeof(AbstractModel), nameof(AbstractModel.AfterCardPlayed), new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null)
        {
            reason = "Missing ArsenalPower.AfterCardGeneratedForCombat or AbstractModel.AfterCardPlayed.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.Method(typeof(ArsenalPower), nameof(ArsenalPower.AfterCardGeneratedForCombat), new[] { typeof(CardModel), typeof(Player) })!,
            prefix: new HarmonyMethod(typeof(ArsenalV0991Handler), nameof(BeforeAfterCardGeneratedForCombat)));
        harmony.Patch(
            AccessTools.Method(typeof(AbstractModel), nameof(AbstractModel.AfterCardPlayed), new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            prefix: new HarmonyMethod(typeof(ArsenalV0991Handler), nameof(BeforeAbstractAfterCardPlayed)));
    }

    private static bool BeforeAfterCardGeneratedForCombat(ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = Task.CompletedTask;
        return false;
    }

    private static bool BeforeAbstractAfterCardPlayed(AbstractModel __instance, PlayerChoiceContext choiceContext, CardPlay cardPlay, ref Task __result)
    {
        if (__instance is not ArsenalPower power || !_isActive())
        {
            return true;
        }

        __result = RunHistoricalAfterCardPlayed(power, choiceContext, cardPlay);
        return false;
    }

    private static async Task RunHistoricalAfterCardPlayed(ArsenalPower power, PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        if (cardPlay.Card.Owner == power.Owner.Player && cardPlay.Card.VisualCardPool.IsColorless)
        {
            AccessTools.Method(typeof(PowerModel), "Flash", Type.EmptyTypes)?.Invoke(power, null);
            await PowerCmd.Apply<StrengthPower>(choiceContext, power.Owner, power.Amount, power.Owner, null);
        }
    }
}

/// <summary>
/// v0.103.2 -> v0.99.1: Beacon of Hope costs 1 (via DataCardPatcher) and its BeaconOfHopePower
/// stacks as Counter (granting 50% * Amount Block to teammates instead of Single non-stacking 50%).
/// Verified line-for-line against decompiled v0.99.1 BeaconOfHope.cs &amp; BeaconOfHopePower.cs.
/// </summary>
public sealed class BeaconOfHopeV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;
    private static readonly PropertyInfo? HasGivenBlockProp = AccessTools.Property(typeof(BeaconOfHopePower), "HasAlreadyBeenGivenBlock");

    public string HandlerId => "CARD.BEACON_OF_HOPE@0.99.1";
    public string EntityId => "CARD.BEACON_OF_HOPE";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(BeaconOfHopePower), nameof(BeaconOfHopePower.StackType)) == null ||
            AccessTools.Method(typeof(BeaconOfHopePower), nameof(BeaconOfHopePower.AfterBlockGained), new[] { typeof(Creature), typeof(decimal), typeof(ValueProp), typeof(CardModel) }) == null ||
            HasGivenBlockProp == null)
        {
            reason = "Missing BeaconOfHopePower members required for v0.99.1 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(BeaconOfHopePower), nameof(BeaconOfHopePower.StackType))!,
            postfix: new HarmonyMethod(typeof(BeaconOfHopeV0991Handler), nameof(AfterStackType)));
        harmony.Patch(
            AccessTools.Method(typeof(BeaconOfHopePower), nameof(BeaconOfHopePower.AfterBlockGained), new[] { typeof(Creature), typeof(decimal), typeof(ValueProp), typeof(CardModel) })!,
            prefix: new HarmonyMethod(typeof(BeaconOfHopeV0991Handler), nameof(BeforeAfterBlockGained)));
    }

    private static void AfterStackType(ref PowerStackType __result)
    {
        if (_isActive())
        {
            __result = PowerStackType.Counter;
        }
    }

    private static bool BeforeAfterBlockGained(
        BeaconOfHopePower __instance,
        Creature creature,
        decimal amount,
        ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalAfterBlockGained(__instance, creature, amount);
        return false;
    }

    private static async Task RunHistoricalAfterBlockGained(BeaconOfHopePower power, Creature creature, decimal amount)
    {
        bool alreadyGiven = (bool)(HasGivenBlockProp!.GetValue(power) ?? false);
        if (amount < 1m || creature != power.Owner || power.CombatState!.CurrentSide != power.Owner.Side || alreadyGiven)
        {
            return;
        }

        decimal amountToGive = amount * 0.5m * power.Amount;
        if (amountToGive < 1m)
        {
            return;
        }

        List<Creature> teammates = power.CombatState.GetTeammatesOf(power.Owner)
            .Where(c => c != null && c.IsAlive && c.IsPlayer && c.Player!.Creature != power.Owner)
            .ToList();

        HasGivenBlockProp.SetValue(power, true);
        try
        {
            foreach (Creature ally in teammates)
            {
                await CreatureCmd.GainBlock(ally, amountToGive, ValueProp.Unpowered, null);
            }
        }
        finally
        {
            HasGivenBlockProp.SetValue(power, false);
        }
    }
}

/// <summary>
/// v0.103.2 -> v0.99.1: Begone! is a 1-cost Common Attack targeting AnyEnemy that deals 4(5) damage
/// and Transforms a card in Hand into Minion Dive Bomb (instead of a Skill transforming into Minion Strike).
/// Verified line-for-line against decompiled v0.99.1 Begone.cs.
/// </summary>
public sealed class BegoneV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.BEGONE@0.99.1";
    public string EntityId => "CARD.BEGONE";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(CardModel), nameof(CardModel.Type)) == null ||
            AccessTools.PropertyGetter(typeof(CardModel), nameof(CardModel.TargetType)) == null ||
            AccessTools.PropertyGetter(typeof(CardModel), "CanonicalVars") == null ||
            AccessTools.PropertyGetter(typeof(Begone), "ExtraHoverTips") == null ||
            AccessTools.Method(typeof(CardModel), "OnUpgrade", Type.EmptyTypes) == null ||
            AccessTools.Method(typeof(Begone), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null)
        {
            reason = "Missing Begone / CardModel members required for v0.99.1 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(CardModel), nameof(CardModel.Type))!,
            postfix: new HarmonyMethod(typeof(BegoneV0991Handler), nameof(AfterCardType)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(CardModel), nameof(CardModel.TargetType))!,
            postfix: new HarmonyMethod(typeof(BegoneV0991Handler), nameof(AfterTargetType)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(CardModel), "CanonicalVars")!,
            postfix: new HarmonyMethod(typeof(BegoneV0991Handler), nameof(AfterCanonicalVars)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(Begone), "ExtraHoverTips")!,
            prefix: new HarmonyMethod(typeof(BegoneV0991Handler), nameof(BeforeExtraHoverTips)));
        harmony.Patch(
            AccessTools.Method(typeof(CardModel), "OnUpgrade", Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(BegoneV0991Handler), nameof(BeforeOnUpgrade)));
        harmony.Patch(
            AccessTools.Method(typeof(Begone), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            prefix: new HarmonyMethod(typeof(BegoneV0991Handler), nameof(BeforeOnPlay)));
    }

    private static void AfterCardType(CardModel __instance, ref CardType __result)
    {
        if (__instance is Begone card && PreviewOverrideScope.IsVersionActiveFor(card, _isActive, "0.99.1"))
        {
            __result = CardType.Attack;
        }
    }

    private static void AfterTargetType(CardModel __instance, ref TargetType __result)
    {
        if (__instance is Begone card && PreviewOverrideScope.IsVersionActiveFor(card, _isActive, "0.99.1"))
        {
            __result = TargetType.AnyEnemy;
        }
    }

    private static void AfterCanonicalVars(CardModel __instance, ref IEnumerable<DynamicVar> __result)
    {
        if (__instance is Begone card && PreviewOverrideScope.IsVersionActiveFor(card, _isActive, "0.99.1"))
        {
            __result = new DynamicVar[] { new DamageVar(4m, ValueProp.Move) };
        }
    }

    private static bool BeforeExtraHoverTips(Begone __instance, ref IEnumerable<IHoverTip> __result)
    {
        if (!PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.99.1"))
        {
            return true;
        }

        __result = new IHoverTip[] { HoverTipFactory.FromCard<MinionDiveBomb>(__instance.IsUpgraded) };
        return false;
    }

    private static bool BeforeOnUpgrade(CardModel __instance)
    {
        if (__instance is not Begone card || !PreviewOverrideScope.IsVersionActiveFor(card, _isActive, "0.99.1"))
        {
            return true;
        }

        card.DynamicVars.Damage.UpgradeValueBy(1m);
        return false;
    }

    private static bool BeforeOnPlay(Begone __instance, PlayerChoiceContext choiceContext, CardPlay cardPlay, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalOnPlay(__instance, choiceContext, cardPlay);
        return false;
    }

    private static async Task RunHistoricalOnPlay(Begone card, PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        ArgumentNullException.ThrowIfNull(cardPlay.Target, "cardPlay.Target");
        await DamageCmd.Attack(card.DynamicVars.Damage.BaseValue)
            .FromCard(card, cardPlay)
            .Targeting(cardPlay.Target)
            .WithHitFx("vfx/vfx_attack_slash")
            .Execute(choiceContext);

        CardModel? selected = (await CardSelectCmd.FromHand(
            prefs: new CardSelectorPrefs(CardSelectorPrefs.TransformSelectionPrompt, 1),
            context: choiceContext,
            player: card.Owner,
            filter: null,
            source: card)).FirstOrDefault();

        if (selected != null)
        {
            CardModel transformed = card.CombatState!.CreateCard<MinionDiveBomb>(card.Owner);
            if (card.IsUpgraded)
            {
                CardCmd.Upgrade(transformed);
            }
            await CardCmd.Transform(selected, transformed);
        }
    }
}

/// <summary>
/// v0.103.2 -> v0.99.1: Blade of Ink grants +2(3) Strength for the rest of the turn whenever you play
/// an Attack this turn (faithfully replicating removed BladeOfInkPower), instead of creating Inky Shivs.
/// Coexists cleanly with BladeOfInkV01032Handler and BladeOfInkV01071Handler in a 4-era timeline.
/// Verified line-for-line against decompiled v0.99.1 BladeOfInk.cs &amp; BladeOfInkPower.cs.
/// </summary>
public sealed class BladeOfInkV0991Handler : IBalanceRollbackHandler
{
    private sealed class BladeOfInkState
    {
        public ICombatState? CombatState;
        public int StrengthPerAttack;
        public int StrengthApplied;
    }

    private static Func<bool> _isActive = static () => false;
    private static readonly ConditionalWeakTable<Creature, BladeOfInkState> States = new();

    public string HandlerId => "CARD.BLADE_OF_INK@0.99.1";
    public string EntityId => "CARD.BLADE_OF_INK";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(BladeOfInk), "CanonicalVars") == null ||
            AccessTools.PropertyGetter(typeof(BladeOfInk), "ExtraHoverTips") == null ||
            AccessTools.Method(typeof(BladeOfInk), "OnUpgrade", Type.EmptyTypes) == null ||
            AccessTools.Method(typeof(BladeOfInk), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null ||
            AccessTools.Method(typeof(Hook), nameof(Hook.AfterCardPlayed), new[] { typeof(ICombatState), typeof(PlayerChoiceContext), typeof(CardPlay) }) == null ||
            AccessTools.Method(typeof(Hook), nameof(Hook.AfterSideTurnEnd), new[] { typeof(ICombatState), typeof(CombatSide), typeof(IEnumerable<Creature>) }) == null)
        {
            reason = "Missing BladeOfInk / Hook members required for v0.99.1 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(BladeOfInk), "CanonicalVars")!,
            postfix: new HarmonyMethod(typeof(BladeOfInkV0991Handler), nameof(AfterCanonicalVars)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(BladeOfInk), "ExtraHoverTips")!,
            prefix: new HarmonyMethod(typeof(BladeOfInkV0991Handler), nameof(BeforeExtraHoverTips)));
        harmony.Patch(
            AccessTools.Method(typeof(BladeOfInk), "OnUpgrade", Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(BladeOfInkV0991Handler), nameof(BeforeOnUpgrade)));
        harmony.Patch(
            AccessTools.Method(typeof(BladeOfInk), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            prefix: new HarmonyMethod(typeof(BladeOfInkV0991Handler), nameof(BeforeOnPlay)));
        harmony.Patch(
            AccessTools.Method(typeof(Hook), nameof(Hook.AfterCardPlayed), new[] { typeof(ICombatState), typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            postfix: new HarmonyMethod(typeof(BladeOfInkV0991Handler), nameof(AfterHookCardPlayed)));
        harmony.Patch(
            AccessTools.Method(typeof(Hook), nameof(Hook.AfterSideTurnEnd), new[] { typeof(ICombatState), typeof(CombatSide), typeof(IEnumerable<Creature>) })!,
            postfix: new HarmonyMethod(typeof(BladeOfInkV0991Handler), nameof(AfterHookSideTurnEnd)));
    }

    private static void AfterCanonicalVars(BladeOfInk __instance, ref IEnumerable<DynamicVar> __result)
    {
        if (PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.99.1"))
        {
            __result = new DynamicVar[] { new PowerVar<StrengthPower>(2m) };
        }
    }

    private static bool BeforeExtraHoverTips(BladeOfInk __instance, ref IEnumerable<IHoverTip> __result)
    {
        if (!PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.99.1"))
        {
            return true;
        }

        __result = new IHoverTip[] { HoverTipFactory.FromPower<StrengthPower>() };
        return false;
    }

    private static bool BeforeOnUpgrade(BladeOfInk __instance)
    {
        if (!PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.99.1"))
        {
            return true;
        }

        __instance.DynamicVars.Strength.UpgradeValueBy(1m);
        return false;
    }

    private static bool BeforeOnPlay(BladeOfInk __instance, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalOnPlay(__instance);
        return false;
    }

    private static async Task RunHistoricalOnPlay(BladeOfInk card)
    {
        await CreatureCmd.TriggerAnim(card.Owner.Creature, "Cast", card.Owner.Character.CastAnimDelay);
        BladeOfInkState state = States.GetOrCreateValue(card.Owner.Creature);
        if (!ReferenceEquals(state.CombatState, card.CombatState))
        {
            state.CombatState = card.CombatState;
            state.StrengthPerAttack = 0;
            state.StrengthApplied = 0;
        }
        state.StrengthPerAttack += card.DynamicVars.Strength.IntValue;
    }

    private static void AfterHookCardPlayed(ICombatState combatState, PlayerChoiceContext choiceContext, CardPlay cardPlay, ref Task __result)
    {
        if (!_isActive() || cardPlay?.Card?.Owner?.Creature == null || cardPlay.Card.Type != CardType.Attack)
        {
            return;
        }

        Creature owner = cardPlay.Card.Owner.Creature;
        if (!States.TryGetValue(owner, out BladeOfInkState? state) ||
            !ReferenceEquals(state.CombatState, combatState) ||
            state.StrengthPerAttack <= 0)
        {
            return;
        }

        Task original = __result;
        __result = GrantBladeOfInkStrengthAfter(original, choiceContext, owner, state);
    }

    private static async Task GrantBladeOfInkStrengthAfter(Task original, PlayerChoiceContext choiceContext, Creature owner, BladeOfInkState state)
    {
        await original;
        int gain = state.StrengthPerAttack;
        if (gain > 0)
        {
            await PowerCmd.Apply<StrengthPower>(choiceContext, owner, gain, owner, null, silent: true);
            state.StrengthApplied += gain;
        }
    }

    private static void AfterHookSideTurnEnd(ICombatState combatState, CombatSide side, IEnumerable<Creature> participants, ref Task __result)
    {
        if (!_isActive() || participants == null)
        {
            return;
        }

        List<(Creature Owner, BladeOfInkState State)> toRevert = new();
        foreach (Creature c in participants)
        {
            if (c != null && c.Side == side &&
                States.TryGetValue(c, out BladeOfInkState? state) &&
                ReferenceEquals(state.CombatState, combatState) &&
                (state.StrengthPerAttack > 0 || state.StrengthApplied > 0))
            {
                toRevert.Add((c, state));
            }
        }

        if (toRevert.Count == 0)
        {
            return;
        }

        Task original = __result;
        __result = RevertBladeOfInkAfter(original, toRevert);
    }

    private static async Task RevertBladeOfInkAfter(Task original, List<(Creature Owner, BladeOfInkState State)> entries)
    {
        await original;
        foreach ((Creature owner, BladeOfInkState state) in entries)
        {
            int applied = state.StrengthApplied;
            state.StrengthPerAttack = 0;
            state.StrengthApplied = 0;
            if (applied > 0 && owner.IsAlive)
            {
                await PowerCmd.Apply<StrengthPower>(new ThrowingPlayerChoiceContext(), owner, -applied, owner, null, silent: true);
            }
        }
    }
}

/// <summary>
/// v0.103.2 -> v0.99.1: Borrowed Time costs 0 (via DataCardPatcher), applies 3 Doom to yourself,
/// and gains 1(2) Energy (instead of 1-cost +4(6) Energy &amp; BorrowedTimePower).
/// Verified line-for-line against decompiled v0.99.1 BorrowedTime.cs.
/// </summary>
public sealed class BorrowedTimeV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.BORROWED_TIME@0.99.1";
    public string EntityId => "CARD.BORROWED_TIME";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(BorrowedTime), "CanonicalVars") == null ||
            AccessTools.PropertyGetter(typeof(BorrowedTime), "ExtraHoverTips") == null ||
            AccessTools.Method(typeof(BorrowedTime), "OnUpgrade", Type.EmptyTypes) == null ||
            AccessTools.Method(typeof(BorrowedTime), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null)
        {
            reason = "Missing BorrowedTime members required for v0.99.1 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(BorrowedTime), "CanonicalVars")!,
            postfix: new HarmonyMethod(typeof(BorrowedTimeV0991Handler), nameof(AfterCanonicalVars)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(BorrowedTime), "ExtraHoverTips")!,
            prefix: new HarmonyMethod(typeof(BorrowedTimeV0991Handler), nameof(BeforeExtraHoverTips)));
        harmony.Patch(
            AccessTools.Method(typeof(BorrowedTime), "OnUpgrade", Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(BorrowedTimeV0991Handler), nameof(BeforeOnUpgrade)));
        harmony.Patch(
            AccessTools.Method(typeof(BorrowedTime), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            prefix: new HarmonyMethod(typeof(BorrowedTimeV0991Handler), nameof(BeforeOnPlay)));
    }

    private static void AfterCanonicalVars(BorrowedTime __instance, ref IEnumerable<DynamicVar> __result)
    {
        if (PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.99.1"))
        {
            __result = new DynamicVar[]
            {
                new PowerVar<DoomPower>(3m),
                new EnergyVar(1)
            };
        }
    }

    private static bool BeforeExtraHoverTips(BorrowedTime __instance, ref IEnumerable<IHoverTip> __result)
    {
        if (!PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.99.1"))
        {
            return true;
        }

        __result = new IHoverTip[]
        {
            HoverTipFactory.FromPower<DoomPower>(),
            HoverTipFactory.ForEnergy(__instance)
        };
        return false;
    }

    private static bool BeforeOnUpgrade(BorrowedTime __instance)
    {
        if (!PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.99.1"))
        {
            return true;
        }

        __instance.DynamicVars.Energy.UpgradeValueBy(1m);
        return false;
    }

    private static bool BeforeOnPlay(BorrowedTime __instance, PlayerChoiceContext choiceContext, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalOnPlay(__instance, choiceContext);
        return false;
    }

    private static async Task RunHistoricalOnPlay(BorrowedTime card, PlayerChoiceContext choiceContext)
    {
        await CreatureCmd.TriggerAnim(card.Owner.Creature, "Cast", card.Owner.Character.CastAnimDelay);
        await PowerCmd.Apply<DoomPower>(choiceContext, card.Owner.Creature, card.DynamicVars.Doom.BaseValue, card.Owner.Creature, card);
        await PlayerCmd.GainEnergy(card.DynamicVars.Energy.BaseValue, card.Owner);
    }
}

/// <summary>
/// v0.103.2 -> v0.99.1: Charge!! Transforms 2 cards in your Draw Pile into Minion Strike
/// (instead of Minion Dive Bomb).
/// Verified line-for-line against decompiled v0.99.1 Charge.cs.
/// </summary>
public sealed class ChargeV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.CHARGE@0.99.1";
    public string EntityId => "CARD.CHARGE";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(Charge), "ExtraHoverTips") == null ||
            AccessTools.Method(typeof(Charge), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null)
        {
            reason = "Missing Charge members required for v0.99.1 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(Charge), "ExtraHoverTips")!,
            prefix: new HarmonyMethod(typeof(ChargeV0991Handler), nameof(BeforeExtraHoverTips)));
        harmony.Patch(
            AccessTools.Method(typeof(Charge), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            prefix: new HarmonyMethod(typeof(ChargeV0991Handler), nameof(BeforeOnPlay)));
    }

    private static bool BeforeExtraHoverTips(Charge __instance, ref IEnumerable<IHoverTip> __result)
    {
        if (!PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.99.1"))
        {
            return true;
        }

        __result = new IHoverTip[] { HoverTipFactory.FromCard<MinionStrike>(__instance.IsUpgraded) };
        return false;
    }

    private static bool BeforeOnPlay(Charge __instance, PlayerChoiceContext choiceContext, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalOnPlay(__instance, choiceContext);
        return false;
    }

    private static async Task RunHistoricalOnPlay(Charge card, PlayerChoiceContext choiceContext)
    {
        List<CardModel> selection = (await CardSelectCmd.FromCombatPile(
            choiceContext,
            PileType.Draw.GetPile(card.Owner),
            card.Owner,
            new CardSelectorPrefs(CardSelectorPrefs.TransformSelectionPrompt, card.DynamicVars.Cards.IntValue))).ToList();

        await CreatureCmd.TriggerAnim(card.Owner.Creature, "Cast", card.Owner.Character.CastAnimDelay);
        foreach (CardModel item in selection)
        {
            CardPileAddResult? result = await CardCmd.TransformTo<MinionStrike>(item);
            if (card.IsUpgraded && result.HasValue)
            {
                CardCmd.Upgrade(result.Value.cardAdded);
            }
        }
    }
}

/// <summary>
/// v0.103.2 -> v0.99.1: Cinder deals 17(22) damage (via DataCardPatcher) and Exhausts
/// the top card of your Draw Pile instead of a random card in Hand.
/// Verified line-for-line against decompiled v0.99.1 Cinder.cs.
/// </summary>
public sealed class CinderV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.CINDER@0.99.1";
    public string EntityId => "CARD.CINDER";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(Cinder), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null)
        {
            reason = "Missing Cinder.OnPlay.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.Method(typeof(Cinder), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            prefix: new HarmonyMethod(typeof(CinderV0991Handler), nameof(BeforeOnPlay)));
    }

    private static bool BeforeOnPlay(Cinder __instance, PlayerChoiceContext choiceContext, CardPlay cardPlay, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalOnPlay(__instance, choiceContext, cardPlay);
        return false;
    }

    private static async Task RunHistoricalOnPlay(Cinder card, PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        ArgumentNullException.ThrowIfNull(cardPlay.Target, "cardPlay.Target");
        await DamageCmd.Attack(card.DynamicVars.Damage.BaseValue)
            .FromCard(card, cardPlay)
            .Targeting(cardPlay.Target)
            .WithHitVfxNode(t => NFireBurstVfx.Create(t, 0.75f))
            .Execute(choiceContext);

        CardPile drawPile = PileType.Draw.GetPile(card.Owner);
        await CardPileCmd.ShuffleIfNecessary(choiceContext, card.Owner);
        CardModel? topCard = drawPile.Cards.FirstOrDefault();
        if (topCard != null)
        {
            await CardCmd.Exhaust(choiceContext, topCard);
        }
    }
}

/// <summary>
/// v0.103.2 -> v0.99.1: Dominate is Uncommon, removes Exhaust on upgrade (via DataCardPatcher),
/// and does NOT apply Vulnerable before granting Strength equal to target's Vulnerable (glows gold if any enemy is Vulnerable).
/// Verified line-for-line against decompiled v0.99.1 Dominate.cs.
/// </summary>
public sealed class DominateV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.DOMINATE@0.99.1";
    public string EntityId => "CARD.DOMINATE";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(CardModel), "ShouldGlowGoldInternal") == null ||
            AccessTools.PropertyGetter(typeof(Dominate), "CanonicalVars") == null ||
            AccessTools.Method(typeof(Dominate), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null)
        {
            reason = "Missing Dominate / CardModel members required for v0.99.1 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(CardModel), "ShouldGlowGoldInternal")!,
            postfix: new HarmonyMethod(typeof(DominateV0991Handler), nameof(AfterShouldGlowGold)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(Dominate), "CanonicalVars")!,
            postfix: new HarmonyMethod(typeof(DominateV0991Handler), nameof(AfterCanonicalVars)));
        harmony.Patch(
            AccessTools.Method(typeof(Dominate), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            prefix: new HarmonyMethod(typeof(DominateV0991Handler), nameof(BeforeOnPlay)));
    }

    private static void AfterShouldGlowGold(CardModel __instance, ref bool __result)
    {
        if (__instance is Dominate card && PreviewOverrideScope.IsVersionActiveFor(card, _isActive, "0.99.1"))
        {
            __result = card.IsMutable && (card.CombatState?.HittableEnemies.Any(e => e.HasPower<VulnerablePower>()) ?? false);
        }
    }

    private static void AfterCanonicalVars(Dominate __instance, ref IEnumerable<DynamicVar> __result)
    {
        if (PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.99.1"))
        {
            __result = new DynamicVar[] { new DynamicVar("StrengthPerVulnerable", 1m) };
        }
    }

    private static bool BeforeOnPlay(Dominate __instance, PlayerChoiceContext choiceContext, CardPlay cardPlay, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalOnPlay(__instance, choiceContext, cardPlay);
        return false;
    }

    private static async Task RunHistoricalOnPlay(Dominate card, PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        ArgumentNullException.ThrowIfNull(cardPlay.Target, "cardPlay.Target");
        int strengthToApply = cardPlay.Target.GetPower<VulnerablePower>()?.Amount ?? 0;
        await CreatureCmd.TriggerAnim(card.Owner.Creature, "Cast", card.Owner.Character.CastAnimDelay);
        await PowerCmd.Apply<StrengthPower>(choiceContext, card.Owner.Creature, strengthToApply, card.Owner.Creature, card);
    }
}

/// <summary>
/// v0.103.2 -> v0.99.1: Expect a Fight costs 2(1), does not gain Block, and grants 1 Energy per
/// Attack in Hand WITHOUT applying NoEnergyGainPower.
/// Coexists cleanly with ExpectAFightV01071Handler and ExpectAFightV01111Handler in a 4-era timeline.
/// Verified line-for-line against decompiled v0.99.1 ExpectAFight.cs.
/// </summary>
public sealed class ExpectAFightV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.EXPECT_A_FIGHT@0.99.1";
    public string EntityId => "CARD.EXPECT_A_FIGHT";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(ExpectAFight), "GainsBlock") == null ||
            AccessTools.PropertyGetter(typeof(ExpectAFight), "CanonicalVars") == null ||
            AccessTools.PropertyGetter(typeof(CardModel), "ExtraHoverTips") == null ||
            AccessTools.Method(typeof(ExpectAFight), "OnUpgrade", Type.EmptyTypes) == null ||
            AccessTools.Method(typeof(ExpectAFight), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null)
        {
            reason = "Missing ExpectAFight members required for v0.99.1 rollback.";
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
            postfix: new HarmonyMethod(typeof(ExpectAFightV0991Handler), nameof(AfterGetGainsBlock)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(ExpectAFight), "CanonicalVars")!,
            postfix: new HarmonyMethod(typeof(ExpectAFightV0991Handler), nameof(AfterGetCanonicalVars)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(CardModel), "ExtraHoverTips")!,
            postfix: new HarmonyMethod(typeof(ExpectAFightV0991Handler), nameof(AfterCardExtraHoverTips)));
        harmony.Patch(
            AccessTools.Method(typeof(ExpectAFight), "OnUpgrade", Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(ExpectAFightV0991Handler), nameof(BeforeOnUpgrade)));
        harmony.Patch(
            AccessTools.Method(typeof(ExpectAFight), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            prefix: new HarmonyMethod(typeof(ExpectAFightV0991Handler), nameof(BeforeOnPlay)));
    }

    private static void AfterGetGainsBlock(ExpectAFight __instance, ref bool __result)
    {
        if (PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.99.1"))
        {
            __result = false;
        }
    }

    private static void AfterGetCanonicalVars(ExpectAFight __instance, ref IEnumerable<DynamicVar> __result)
    {
        if (!PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.99.1"))
        {
            return;
        }

        __result = new DynamicVar[]
        {
            new EnergyVar(0),
            new CalculationBaseVar(0m),
            new CalculationExtraVar(1m),
            new CalculatedVar("CalculatedEnergy").WithMultiplier(
                (CardModel card, Creature? _) => card.IsMutable && card.Owner != null
                    ? PileType.Hand.GetPile(card.Owner).Cards.Count(c => c.Type == CardType.Attack)
                    : 0)
        };
    }

    private static void AfterCardExtraHoverTips(CardModel __instance, ref IEnumerable<IHoverTip> __result)
    {
        if (__instance is ExpectAFight card && PreviewOverrideScope.IsVersionActiveFor(card, _isActive, "0.99.1"))
        {
            __result = new IHoverTip[] { HoverTipFactory.ForEnergy(card) };
        }
    }

    private static bool BeforeOnUpgrade(ExpectAFight __instance)
    {
        if (!PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.99.1"))
        {
            return true;
        }

        __instance.EnergyCost.UpgradeBy(-1);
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
        decimal energy = ((CalculatedVar)card.DynamicVars["CalculatedEnergy"]).Calculate(cardPlay.Target);
        await PlayerCmd.GainEnergy(energy, card.Owner);
    }
}

/// <summary>
/// v0.103.2 -> v0.99.1: Restores original v0.99.1 Follow Through ("跟进") on Sidestep ("侧步"):
/// 1-cost Uncommon Silent Attack, AllEnemies target, deals 6(8) AOE damage; if the last card played
/// this turn was a Skill, applies 1(2) Weak to ALL enemies.
/// Coexists cleanly with SidestepFollowThroughV01032Handler &amp; SidestepScareV01071Handler (4-era timeline).
/// Verified line-for-line against decompiled v0.99.1 FollowThrough.cs.
/// </summary>
public sealed class SidestepFollowThroughV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.SIDESTEP@0.99.1";
    public string EntityId => "CARD.SIDESTEP";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(CardModel), nameof(CardModel.Type)) == null ||
            AccessTools.PropertyGetter(typeof(CardModel), nameof(CardModel.TargetType)) == null ||
            AccessTools.PropertyGetter(typeof(CardModel), "ShouldGlowGoldInternal") == null ||
            AccessTools.PropertyGetter(typeof(Sidestep), "CanonicalVars") == null ||
            AccessTools.PropertyGetter(typeof(Sidestep), "ExtraHoverTips") == null ||
            AccessTools.Method(typeof(Sidestep), "OnUpgrade", Type.EmptyTypes) == null ||
            AccessTools.Method(typeof(Sidestep), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null)
        {
            reason = "Missing Sidestep / CardModel members required for v0.99.1 Follow Through rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(CardModel), nameof(CardModel.Type))!,
            postfix: new HarmonyMethod(typeof(SidestepFollowThroughV0991Handler), nameof(AfterGetCardType)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(CardModel), nameof(CardModel.TargetType))!,
            postfix: new HarmonyMethod(typeof(SidestepFollowThroughV0991Handler), nameof(AfterGetTargetType)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(CardModel), "ShouldGlowGoldInternal")!,
            postfix: new HarmonyMethod(typeof(SidestepFollowThroughV0991Handler), nameof(AfterShouldGlowGold)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(Sidestep), "CanonicalVars")!,
            postfix: new HarmonyMethod(typeof(SidestepFollowThroughV0991Handler), nameof(AfterGetCanonicalVars)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(Sidestep), "ExtraHoverTips")!,
            prefix: new HarmonyMethod(typeof(SidestepFollowThroughV0991Handler), nameof(BeforeExtraHoverTips)));
        harmony.Patch(
            AccessTools.Method(typeof(Sidestep), "OnUpgrade", Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(SidestepFollowThroughV0991Handler), nameof(BeforeOnUpgrade)));
        harmony.Patch(
            AccessTools.Method(typeof(Sidestep), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            prefix: new HarmonyMethod(typeof(SidestepFollowThroughV0991Handler), nameof(BeforeOnPlay)));
    }

    private static bool IsFollowThrough991Context(CardModel instance)
        => instance is Sidestep && PreviewOverrideScope.IsVersionActiveFor(instance, _isActive, "0.99.1");

    private static bool WasLastCardPlayedSkill(Sidestep card)
    {
        if (!card.IsMutable || card.Owner == null || card.CombatState == null)
        {
            return false;
        }

        CardPlayStartedEntry? entry = CombatManager.Instance.History.CardPlaysStarted.LastOrDefault(e =>
            e.CardPlay.Card.Owner == card.Owner &&
            e.HappenedThisTurn(card.CombatState) &&
            e.CardPlay.Card != card);

        return entry != null && entry.CardPlay.Card.Type == CardType.Skill;
    }

    private static void AfterGetCardType(CardModel __instance, ref CardType __result)
    {
        if (IsFollowThrough991Context(__instance))
        {
            __result = CardType.Attack;
        }
    }

    private static void AfterGetTargetType(CardModel __instance, ref TargetType __result)
    {
        if (IsFollowThrough991Context(__instance))
        {
            __result = TargetType.AllEnemies;
        }
    }

    private static void AfterShouldGlowGold(CardModel __instance, ref bool __result)
    {
        if (__instance is Sidestep card && IsFollowThrough991Context(card))
        {
            __result = WasLastCardPlayedSkill(card);
        }
    }

    private static void AfterGetCanonicalVars(Sidestep __instance, ref IEnumerable<DynamicVar> __result)
    {
        if (IsFollowThrough991Context(__instance))
        {
            __result = new DynamicVar[]
            {
                new DamageVar(6m, ValueProp.Move),
                new PowerVar<WeakPower>(1m)
            };
        }
    }

    private static bool BeforeExtraHoverTips(Sidestep __instance, ref IEnumerable<IHoverTip> __result)
    {
        if (!IsFollowThrough991Context(__instance))
        {
            return true;
        }

        __result = new IHoverTip[] { HoverTipFactory.FromPower<WeakPower>() };
        return false;
    }

    private static bool BeforeOnUpgrade(Sidestep __instance)
    {
        if (!IsFollowThrough991Context(__instance))
        {
            return true;
        }

        __instance.DynamicVars.Damage.UpgradeValueBy(2m);
        __instance.DynamicVars.Weak.UpgradeValueBy(1m);
        return false;
    }

    private static bool BeforeOnPlay(Sidestep __instance, PlayerChoiceContext choiceContext, CardPlay cardPlay, ref Task __result)
    {
        if (!IsFollowThrough991Context(__instance))
        {
            return true;
        }

        __result = RunHistoricalOnPlay(__instance, choiceContext, cardPlay);
        return false;
    }

    private static async Task RunHistoricalOnPlay(Sidestep card, PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        await DamageCmd.Attack(card.DynamicVars.Damage.BaseValue)
            .FromCard(card, cardPlay)
            .TargetingAllOpponents(card.CombatState!)
            .WithHitFx("vfx/vfx_attack_slash")
            .Execute(choiceContext);

        if (WasLastCardPlayedSkill(card))
        {
            await PowerCmd.Apply<WeakPower>(choiceContext, card.CombatState!.HittableEnemies, card.DynamicVars.Weak.BaseValue, card.Owner.Creature, card);
        }
    }
}

/// <summary>
/// v0.103.2 -> v0.99.1: Glow gains 1(2) Star and draws 2 cards IMMEDIATELY (via DataCardPatcher Cards=2)
/// instead of drawing 1 card now and 1 card next turn.
/// Verified line-for-line against decompiled v0.99.1 Glow.cs.
/// </summary>
public sealed class GlowV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.GLOW@0.99.1";
    public string EntityId => "CARD.GLOW";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(Glow), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null)
        {
            reason = "Missing Glow.OnPlay.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.Method(typeof(Glow), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            prefix: new HarmonyMethod(typeof(GlowV0991Handler), nameof(BeforeOnPlay)));
    }

    private static bool BeforeOnPlay(Glow __instance, PlayerChoiceContext choiceContext, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalOnPlay(__instance, choiceContext);
        return false;
    }

    private static async Task RunHistoricalOnPlay(Glow card, PlayerChoiceContext choiceContext)
    {
        await CreatureCmd.TriggerAnim(card.Owner.Creature, "Cast", card.Owner.Character.CastAnimDelay);
        await PlayerCmd.GainStars(card.DynamicVars.Stars.BaseValue, card.Owner);
        await CardPileCmd.Draw(choiceContext, card.DynamicVars.Cards.BaseValue, card.Owner);
    }
}

/// <summary>
/// v0.103.2 -> v0.99.1: Grave Warden gains 8(10) Block (via DataCardPatcher) and when Upgraded,
/// the Soul shuffled into your Draw Pile is ALSO Upgraded (Soul+).
/// Verified line-for-line against decompiled v0.99.1 GraveWarden.cs.
/// </summary>
public sealed class GraveWardenV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.GRAVE_WARDEN@0.99.1";
    public string EntityId => "CARD.GRAVE_WARDEN";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(GraveWarden), "ExtraHoverTips") == null ||
            AccessTools.Method(typeof(GraveWarden), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null)
        {
            reason = "Missing GraveWarden members required for v0.99.1 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(GraveWarden), "ExtraHoverTips")!,
            prefix: new HarmonyMethod(typeof(GraveWardenV0991Handler), nameof(BeforeExtraHoverTips)));
        harmony.Patch(
            AccessTools.Method(typeof(GraveWarden), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            prefix: new HarmonyMethod(typeof(GraveWardenV0991Handler), nameof(BeforeOnPlay)));
    }

    private static bool BeforeExtraHoverTips(GraveWarden __instance, ref IEnumerable<IHoverTip> __result)
    {
        if (!PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.99.1"))
        {
            return true;
        }

        __result = new IHoverTip[] { HoverTipFactory.FromCard<Soul>(__instance.IsUpgraded) };
        return false;
    }

    private static bool BeforeOnPlay(GraveWarden __instance, CardPlay cardPlay, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalOnPlay(__instance, cardPlay);
        return false;
    }

    private static async Task RunHistoricalOnPlay(GraveWarden card, CardPlay cardPlay)
    {
        await CreatureCmd.TriggerAnim(card.Owner.Creature, "Cast", card.Owner.Character.CastAnimDelay);
        await CreatureCmd.GainBlock(card.Owner.Creature, card.DynamicVars.Block, cardPlay);

        List<Soul> souls = Soul.Create(card.Owner, card.DynamicVars.Cards.IntValue, card.CombatState!).ToList();
        if (card.IsUpgraded)
        {
            foreach (Soul soul in souls)
            {
                CardCmd.Upgrade(soul);
            }
        }

        CardCmd.PreviewCardPileAdd(
            await CardPileCmd.AddGeneratedCardsToCombat(souls, PileType.Draw, card.Owner, CardPilePosition.Random));
    }
}

/// <summary>
/// v0.103.2 -> v0.99.1: Hidden Gem can be randomly generated in combat (CanBeGeneratedInCombat = true)
/// and can target cards in your Draw Pile that already have enchanted Replay.
/// Verified line-for-line against decompiled v0.99.1 HiddenGem.cs.
/// </summary>
public sealed class HiddenGemV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.HIDDEN_GEM@0.99.1";
    public string EntityId => "CARD.HIDDEN_GEM";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(HiddenGem), nameof(HiddenGem.CanBeGeneratedInCombat)) == null ||
            AccessTools.Method(typeof(HiddenGem), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null)
        {
            reason = "Missing HiddenGem members required for v0.99.1 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(HiddenGem), nameof(HiddenGem.CanBeGeneratedInCombat))!,
            postfix: new HarmonyMethod(typeof(HiddenGemV0991Handler), nameof(AfterCanBeGeneratedInCombat)));
        harmony.Patch(
            AccessTools.Method(typeof(HiddenGem), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            prefix: new HarmonyMethod(typeof(HiddenGemV0991Handler), nameof(BeforeOnPlay)));
    }

    private static void AfterCanBeGeneratedInCombat(HiddenGem __instance, ref bool __result)
    {
        if (PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.99.1"))
        {
            __result = true;
        }
    }

    private static bool BeforeOnPlay(HiddenGem __instance, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalOnPlay(__instance);
        return false;
    }

    private static async Task RunHistoricalOnPlay(HiddenGem card)
    {
        await CreatureCmd.TriggerAnim(card.Owner.Creature, "Cast", card.Owner.Character.CastAnimDelay);
        List<CardModel> drawCards = PileType.Draw.GetPile(card.Owner).Cards.ToList();
        if (drawCards.Count == 0)
        {
            return;
        }

        List<CardModel> eligible = drawCards.Where(c =>
            !c.Keywords.Contains(CardKeyword.Unplayable) &&
            c.Type != CardType.Status &&
            c.Type != CardType.Curse).ToList();

        List<CardModel> preferred = eligible.Where(c =>
            c.Type == CardType.Attack || c.Type == CardType.Skill).ToList();

        IEnumerable<CardModel> pool = preferred.Count == 0 ? eligible : preferred;
        CardModel? picked = card.Owner.RunState.Rng.CombatCardSelection.NextItem(pool);
        if (picked != null)
        {
            picked.BaseReplayCount += card.DynamicVars["Replay"].IntValue;
            CardCmd.Preview(picked);
        }
    }
}

/// <summary>
/// v0.103.2 -> v0.99.1: Memento Mori costs 1 without Sly, targets AnyEnemy, and deals 8(10) damage
/// + 4(5) extra damage per card discarded this turn (instead of 9(11) in v0.111.1 or 3-cost Sly in v0.114.0).
/// Coexists cleanly with MementoMoriV01111Handler in a 3-era timeline.
/// Verified line-for-line against decompiled v0.99.1 MementoMori.cs.
/// </summary>
public sealed class MementoMoriV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.MEMENTO_MORI@0.99.1";
    public string EntityId => "CARD.MEMENTO_MORI";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(CardModel), nameof(CardModel.TargetType)) == null ||
            AccessTools.PropertyGetter(typeof(MementoMori), "CanonicalVars") == null ||
            AccessTools.Method(typeof(MementoMori), "OnUpgrade", Type.EmptyTypes) == null ||
            AccessTools.Method(typeof(MementoMori), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null)
        {
            reason = "Missing MementoMori / CardModel members required for v0.99.1 rollback.";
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
            postfix: new HarmonyMethod(typeof(MementoMoriV0991Handler), nameof(AfterGetTargetType)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(MementoMori), "CanonicalVars")!,
            postfix: new HarmonyMethod(typeof(MementoMoriV0991Handler), nameof(AfterGetCanonicalVars)));
        harmony.Patch(
            AccessTools.Method(typeof(MementoMori), "OnUpgrade", Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(MementoMoriV0991Handler), nameof(BeforeOnUpgrade)));
        harmony.Patch(
            AccessTools.Method(typeof(MementoMori), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            prefix: new HarmonyMethod(typeof(MementoMoriV0991Handler), nameof(BeforeOnPlay)));
    }

    private static void AfterGetTargetType(CardModel __instance, ref TargetType __result)
    {
        if (__instance is MementoMori card && PreviewOverrideScope.IsVersionActiveFor(card, _isActive, "0.99.1"))
        {
            __result = TargetType.AnyEnemy;
        }
    }

    private static void AfterGetCanonicalVars(MementoMori __instance, ref IEnumerable<DynamicVar> __result)
    {
        if (!PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.99.1"))
        {
            return;
        }

        __result = new DynamicVar[]
        {
            new CalculationBaseVar(8m),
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
        if (!PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.99.1"))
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
/// v0.103.2 -> v0.99.1: Neow's Fury returns 2 random cards from Discard Pile to Hand
/// (and upgrading only increases Damage by +4, via DataCardPatcher, not Cards).
/// Verified line-for-line against decompiled v0.99.1 NeowsFury.cs.
/// </summary>
public sealed class NeowsFuryV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.NEOWS_FURY@0.99.1";
    public string EntityId => "CARD.NEOWS_FURY";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(NeowsFury), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null)
        {
            reason = "Missing NeowsFury.OnPlay.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.Method(typeof(NeowsFury), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            prefix: new HarmonyMethod(typeof(NeowsFuryV0991Handler), nameof(BeforeOnPlay)));
    }

    private static bool BeforeOnPlay(NeowsFury __instance, PlayerChoiceContext choiceContext, CardPlay cardPlay, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalOnPlay(__instance, choiceContext, cardPlay);
        return false;
    }

    private static async Task RunHistoricalOnPlay(NeowsFury card, PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        ArgumentNullException.ThrowIfNull(cardPlay.Target, "cardPlay.Target");
        await DamageCmd.Attack(card.DynamicVars.Damage.BaseValue)
            .FromCard(card, cardPlay)
            .Targeting(cardPlay.Target)
            .WithHitFx("vfx/vfx_attack_slash")
            .Execute(choiceContext);

        IEnumerable<CardModel> chosen = PileType.Discard.GetPile(card.Owner).Cards
            .TakeRandom(card.DynamicVars.Cards.IntValue, card.Owner.RunState.Rng.CombatCardSelection);
        foreach (CardModel item in chosen)
        {
            await CardPileCmd.Add(item, PileType.Hand);
        }
    }
}

/// <summary>
/// v0.103.2 -> v0.99.1: Restores removed classic card Grapple ("擒拿") on Not Yet ("尚不可死"):
/// 1-cost Uncommon Ironclad Attack targeting AnyEnemy, deals 7(9) damage, and whenever you gain Block
/// this turn the target takes 5(7) unpowered damage (faithfully replicating removed GrapplePower),
/// with authentic v0.99.1 grapple.png artwork.
/// Verified line-for-line against decompiled v0.99.1 Grapple.cs &amp; GrapplePower.cs.
/// </summary>
public sealed class NotYetGrappleV0991Handler : IBalanceRollbackHandler
{
    private sealed class GrappleEntry
    {
        public ICombatState? CombatState;
        public Creature Target = null!;
        public int DamagePerBlock;
    }

    private static Func<bool> _isActive = static () => false;
    private static readonly ConditionalWeakTable<Creature, List<GrappleEntry>> ActiveGrapplesByApplier = new();

    public string HandlerId => "CARD.NOT_YET@0.99.1";
    public string EntityId => "CARD.NOT_YET";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(CardModel), nameof(CardModel.Type)) == null ||
            AccessTools.PropertyGetter(typeof(CardModel), nameof(CardModel.TargetType)) == null ||
            AccessTools.PropertyGetter(typeof(NotYet), nameof(NotYet.CanBeGeneratedInCombat)) == null ||
            AccessTools.PropertyGetter(typeof(NotYet), "CanonicalVars") == null ||
            AccessTools.Method(typeof(NotYet), "OnUpgrade", Type.EmptyTypes) == null ||
            AccessTools.Method(typeof(NotYet), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null ||
            AccessTools.Method(typeof(Hook), nameof(Hook.AfterBlockGained), new[] { typeof(ICombatState), typeof(Creature), typeof(decimal), typeof(ValueProp), typeof(CardModel) }) == null ||
            AccessTools.Method(typeof(Hook), nameof(Hook.AfterSideTurnEnd), new[] { typeof(ICombatState), typeof(CombatSide), typeof(IEnumerable<Creature>) }) == null)
        {
            reason = "Missing NotYet / CardModel / Hook members required for v0.99.1 Grapple rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(CardModel), nameof(CardModel.Type))!,
            postfix: new HarmonyMethod(typeof(NotYetGrappleV0991Handler), nameof(AfterCardType)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(CardModel), nameof(CardModel.TargetType))!,
            postfix: new HarmonyMethod(typeof(NotYetGrappleV0991Handler), nameof(AfterTargetType)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(NotYet), nameof(NotYet.CanBeGeneratedInCombat))!,
            postfix: new HarmonyMethod(typeof(NotYetGrappleV0991Handler), nameof(AfterCanBeGeneratedInCombat)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(NotYet), "CanonicalVars")!,
            postfix: new HarmonyMethod(typeof(NotYetGrappleV0991Handler), nameof(AfterCanonicalVars)));
        harmony.Patch(
            AccessTools.Method(typeof(NotYet), "OnUpgrade", Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(NotYetGrappleV0991Handler), nameof(BeforeOnUpgrade)));
        harmony.Patch(
            AccessTools.Method(typeof(NotYet), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            prefix: new HarmonyMethod(typeof(NotYetGrappleV0991Handler), nameof(BeforeOnPlay)));
        harmony.Patch(
            AccessTools.Method(typeof(Hook), nameof(Hook.AfterBlockGained), new[] { typeof(ICombatState), typeof(Creature), typeof(decimal), typeof(ValueProp), typeof(CardModel) })!,
            postfix: new HarmonyMethod(typeof(NotYetGrappleV0991Handler), nameof(AfterHookBlockGained)));
        harmony.Patch(
            AccessTools.Method(typeof(Hook), nameof(Hook.AfterSideTurnEnd), new[] { typeof(ICombatState), typeof(CombatSide), typeof(IEnumerable<Creature>) })!,
            postfix: new HarmonyMethod(typeof(NotYetGrappleV0991Handler), nameof(AfterHookSideTurnEnd)));
    }

    private static bool IsGrappleContext(CardModel instance)
        => instance is NotYet && PreviewOverrideScope.IsVersionActiveFor(instance, _isActive, "0.99.1");

    private static void AfterCardType(CardModel __instance, ref CardType __result)
    {
        if (IsGrappleContext(__instance))
        {
            __result = CardType.Attack;
        }
    }

    private static void AfterTargetType(CardModel __instance, ref TargetType __result)
    {
        if (IsGrappleContext(__instance))
        {
            __result = TargetType.AnyEnemy;
        }
    }

    private static void AfterCanBeGeneratedInCombat(NotYet __instance, ref bool __result)
    {
        if (IsGrappleContext(__instance))
        {
            __result = true;
        }
    }

    private static void AfterCanonicalVars(NotYet __instance, ref IEnumerable<DynamicVar> __result)
    {
        if (IsGrappleContext(__instance))
        {
            __result = new DynamicVar[]
            {
                new DamageVar(7m, ValueProp.Move),
                new DynamicVar("GrapplePower", 5m)
            };
        }
    }

    private static bool BeforeOnUpgrade(NotYet __instance)
    {
        if (!IsGrappleContext(__instance))
        {
            return true;
        }

        __instance.DynamicVars.Damage.UpgradeValueBy(2m);
        __instance.DynamicVars["GrapplePower"].UpgradeValueBy(2m);
        return false;
    }

    private static bool BeforeOnPlay(NotYet __instance, PlayerChoiceContext choiceContext, CardPlay cardPlay, ref Task __result)
    {
        if (!IsGrappleContext(__instance))
        {
            return true;
        }

        __result = RunHistoricalOnPlay(__instance, choiceContext, cardPlay);
        return false;
    }

    private static async Task RunHistoricalOnPlay(NotYet card, PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        ArgumentNullException.ThrowIfNull(cardPlay.Target, "cardPlay.Target");
        await DamageCmd.Attack(card.DynamicVars.Damage.BaseValue)
            .FromCard(card, cardPlay)
            .Targeting(cardPlay.Target)
            .WithHitFx("vfx/vfx_attack_slash")
            .Execute(choiceContext);

        List<GrappleEntry> list = ActiveGrapplesByApplier.GetOrCreateValue(card.Owner.Creature);
        list.RemoveAll(e => !ReferenceEquals(e.CombatState, card.CombatState));
        list.Add(new GrappleEntry
        {
            CombatState = card.CombatState,
            Target = cardPlay.Target,
            DamagePerBlock = card.DynamicVars["GrapplePower"].IntValue
        });
    }

    private static void AfterHookBlockGained(ICombatState combatState, Creature creature, decimal amount, ref Task __result)
    {
        if (!_isActive() || amount <= 0m || creature == null)
        {
            return;
        }

        if (!ActiveGrapplesByApplier.TryGetValue(creature, out List<GrappleEntry>? list))
        {
            return;
        }

        List<GrappleEntry> matching = list.Where(e => ReferenceEquals(e.CombatState, combatState) && e.Target.IsAlive && e.DamagePerBlock > 0).ToList();
        if (matching.Count == 0)
        {
            return;
        }

        Task original = __result;
        __result = ApplyGrappleDamageAfter(original, matching);
    }

    private static async Task ApplyGrappleDamageAfter(Task original, List<GrappleEntry> entries)
    {
        await original;
        foreach (GrappleEntry entry in entries)
        {
            if (entry.Target.IsAlive)
            {
                await CreatureCmd.Damage(
                    new ThrowingPlayerChoiceContext(),
                    entry.Target,
                    entry.DamagePerBlock,
                    ValueProp.Unpowered,
                    entry.Target);
            }
        }
    }

    private static void AfterHookSideTurnEnd(ICombatState combatState, IEnumerable<Creature> participants)
    {
        if (!_isActive() || participants == null)
        {
            return;
        }

        foreach (Creature c in participants)
        {
            if (c != null && ActiveGrapplesByApplier.TryGetValue(c, out List<GrappleEntry>? list))
            {
                list.RemoveAll(e => ReferenceEquals(e.CombatState, combatState));
            }
        }
    }
}

/// <summary>
/// v0.103.2 -> v0.99.1: Parry grants 6(9) flat unpowered Block via ParryPower after Sovereign Blade is played
/// (via DataCardPatcher ParryPower=6, +3), instead of giving Sovereign Blade powered Block directly.
/// Coexists cleanly with ParryV01032Handler in a 3-era timeline.
/// Verified line-for-line against decompiled v0.99.1 Parry.cs, ParryPower.cs &amp; SovereignBlade.cs.
/// </summary>
public sealed class ParryV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.PARRY@0.99.1";
    public string EntityId => "CARD.PARRY";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(SovereignBlade), "GetOwnerParryAmount", new[] { typeof(CardModel) }) == null ||
            AccessTools.Method(typeof(SovereignBlade), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null)
        {
            reason = "Missing SovereignBlade.GetOwnerParryAmount or SovereignBlade.OnPlay for Parry v0.99.1 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.Method(typeof(SovereignBlade), "GetOwnerParryAmount", new[] { typeof(CardModel) })!,
            prefix: new HarmonyMethod(typeof(ParryV0991Handler), nameof(BeforeGetOwnerParryAmount)));
        harmony.Patch(
            AccessTools.Method(typeof(SovereignBlade), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            postfix: new HarmonyMethod(typeof(ParryV0991Handler), nameof(AfterSovereignBladeOnPlay)));
    }

    private static bool BeforeGetOwnerParryAmount(ref decimal __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = 0m;
        return false;
    }

    private static void AfterSovereignBladeOnPlay(SovereignBlade __instance, ref Task __result)
    {
        if (!_isActive())
        {
            return;
        }

        Task original = __result;
        __result = GrantHistoricalParryBlockAfter(original, __instance);
    }

    private static async Task GrantHistoricalParryBlockAfter(Task original, SovereignBlade card)
    {
        await original;
        ParryPower? power = card.Owner?.Creature?.GetPower<ParryPower>();
        if (power != null && power.Amount > 0)
        {
            AccessTools.Method(typeof(PowerModel), "Flash", Type.EmptyTypes)?.Invoke(power, null);
            await CreatureCmd.GainBlock(card.Owner!.Creature, power.Amount, ValueProp.Unpowered, null);
        }
    }
}

/// <summary>
/// v0.103.2 -> v0.99.1: Rocket Punch sets its cost to 0 for the turn/until played whenever ANY Status card
/// is created for its owner (even by enemies), instead of only player-created Statuses.
/// Coexists cleanly with RocketPunchV01071Handler in a 3-era timeline.
/// Verified line-for-line against decompiled v0.99.1 RocketPunch.cs.
/// </summary>
public sealed class RocketPunchV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.ROCKET_PUNCH@0.99.1";
    public string EntityId => "CARD.ROCKET_PUNCH";
    public string TargetVersion => "0.99.1";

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

        harmony.Patch(
            AccessTools.Method(typeof(RocketPunch), nameof(RocketPunch.AfterCardGeneratedForCombat), new[] { typeof(CardModel), typeof(Player) })!,
            prefix: new HarmonyMethod(typeof(RocketPunchV0991Handler), nameof(BeforeAfterCardGeneratedForCombat)));
    }

    private static bool BeforeAfterCardGeneratedForCombat(RocketPunch __instance, CardModel card, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        if (card.Owner == __instance.Owner && card.Type == CardType.Status)
        {
            __instance.EnergyCost.SetThisTurnOrUntilPlayed(0);
        }

        __result = Task.CompletedTask;
        return false;
    }
}

/// <summary>
/// v0.103.2 -> v0.99.1: Seance costs 0 (via DataCardPatcher) and upgrading it upgrades the
/// transformed Soul into Soul+ instead of reducing Energy cost from 1 to 0.
/// Verified line-for-line against decompiled v0.99.1 Seance.cs.
/// </summary>
public sealed class SeanceV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.SEANCE@0.99.1";
    public string EntityId => "CARD.SEANCE";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(Seance), "ExtraHoverTips") == null ||
            AccessTools.Method(typeof(Seance), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null)
        {
            reason = "Missing Seance members required for v0.99.1 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(Seance), "ExtraHoverTips")!,
            prefix: new HarmonyMethod(typeof(SeanceV0991Handler), nameof(BeforeExtraHoverTips)));
        harmony.Patch(
            AccessTools.Method(typeof(Seance), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            prefix: new HarmonyMethod(typeof(SeanceV0991Handler), nameof(BeforeOnPlay)));
    }

    private static bool BeforeExtraHoverTips(Seance __instance, ref IEnumerable<IHoverTip> __result)
    {
        if (!PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.99.1"))
        {
            return true;
        }

        __result = new IHoverTip[] { HoverTipFactory.FromCard<Soul>(__instance.IsUpgraded) };
        return false;
    }

    private static bool BeforeOnPlay(Seance __instance, PlayerChoiceContext choiceContext, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalOnPlay(__instance, choiceContext);
        return false;
    }

    private static async Task RunHistoricalOnPlay(Seance card, PlayerChoiceContext choiceContext)
    {
        List<CardModel> selection = (await CardSelectCmd.FromCombatPile(
            choiceContext,
            PileType.Draw.GetPile(card.Owner),
            card.Owner,
            new CardSelectorPrefs(CardSelectorPrefs.TransformSelectionPrompt, card.DynamicVars.Cards.IntValue))).ToList();

        await CreatureCmd.TriggerAnim(card.Owner.Creature, "Cast", card.Owner.Character.CastAnimDelay);
        foreach (CardModel item in selection)
        {
            CardPileAddResult? result = await CardCmd.TransformTo<Soul>(item);
            if (card.IsUpgraded && result.HasValue)
            {
                CardCmd.Upgrade(result.Value.cardAdded);
            }
        }
    }
}

/// <summary>
/// v0.103.2 -> v0.99.1: Spite deals 6(9) damage and draws 1 card if you took unblocked HP damage
/// during the Player turn (instead of hitting 2(3) times for 5 damage).
/// Verified line-for-line against decompiled v0.99.1 Spite.cs.
/// </summary>
public sealed class SpiteV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.SPITE@0.99.1";
    public string EntityId => "CARD.SPITE";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(Spite), "ShouldGlowGoldInternal") == null ||
            AccessTools.PropertyGetter(typeof(Spite), "CanonicalVars") == null ||
            AccessTools.Method(typeof(Spite), "OnUpgrade", Type.EmptyTypes) == null ||
            AccessTools.Method(typeof(Spite), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null)
        {
            reason = "Missing Spite members required for v0.99.1 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(Spite), "ShouldGlowGoldInternal")!,
            prefix: new HarmonyMethod(typeof(SpiteV0991Handler), nameof(BeforeShouldGlowGold)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(Spite), "CanonicalVars")!,
            postfix: new HarmonyMethod(typeof(SpiteV0991Handler), nameof(AfterCanonicalVars)));
        harmony.Patch(
            AccessTools.Method(typeof(Spite), "OnUpgrade", Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(SpiteV0991Handler), nameof(BeforeOnUpgrade)));
        harmony.Patch(
            AccessTools.Method(typeof(Spite), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            prefix: new HarmonyMethod(typeof(SpiteV0991Handler), nameof(BeforeOnPlay)));
    }

    private static bool TookDamageThisPlayerTurn(Spite card)
    {
        if (!card.IsMutable || card.Owner?.Creature == null || card.CombatState == null || card.CombatState.CurrentSide != CombatSide.Player)
        {
            return false;
        }

        return CombatManager.Instance.History.Entries
            .OfType<DamageReceivedEntry>()
            .Any(e =>
                e.HappenedThisTurn(card.CombatState) &&
                e.Receiver == card.Owner.Creature &&
                e.Result.UnblockedDamage > 0);
    }

    private static bool BeforeShouldGlowGold(Spite __instance, ref bool __result)
    {
        if (!PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.99.1"))
        {
            return true;
        }

        __result = TookDamageThisPlayerTurn(__instance);
        return false;
    }

    private static void AfterCanonicalVars(Spite __instance, ref IEnumerable<DynamicVar> __result)
    {
        if (PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.99.1"))
        {
            __result = new DynamicVar[]
            {
                new DamageVar(6m, ValueProp.Move),
                new CardsVar(1)
            };
        }
    }

    private static bool BeforeOnUpgrade(Spite __instance)
    {
        if (!PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.99.1"))
        {
            return true;
        }

        __instance.DynamicVars.Damage.UpgradeValueBy(3m);
        return false;
    }

    private static bool BeforeOnPlay(Spite __instance, PlayerChoiceContext choiceContext, CardPlay cardPlay, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalOnPlay(__instance, choiceContext, cardPlay);
        return false;
    }

    private static async Task RunHistoricalOnPlay(Spite card, PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        ArgumentNullException.ThrowIfNull(cardPlay.Target, "cardPlay.Target");
        await DamageCmd.Attack(card.DynamicVars.Damage.BaseValue)
            .FromCard(card, cardPlay)
            .Targeting(cardPlay.Target)
            .WithHitFx("vfx/vfx_attack_slash")
            .Execute(choiceContext);

        if (TookDamageThisPlayerTurn(card))
        {
            await CardPileCmd.Draw(choiceContext, card.DynamicVars.Cards.IntValue, card.Owner);
        }
    }
}

/// <summary>
/// v0.103.2 -> v0.99.1: Spoils of Battle only Forges 10(15) (does NOT draw 2 cards).
/// Verified line-for-line against decompiled v0.99.1 SpoilsOfBattle.cs.
/// </summary>
public sealed class SpoilsOfBattleV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.SPOILS_OF_BATTLE@0.99.1";
    public string EntityId => "CARD.SPOILS_OF_BATTLE";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(SpoilsOfBattle), "CanonicalVars") == null ||
            AccessTools.Method(typeof(SpoilsOfBattle), "OnUpgrade", Type.EmptyTypes) == null ||
            AccessTools.Method(typeof(SpoilsOfBattle), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null)
        {
            reason = "Missing SpoilsOfBattle members required for v0.99.1 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(SpoilsOfBattle), "CanonicalVars")!,
            postfix: new HarmonyMethod(typeof(SpoilsOfBattleV0991Handler), nameof(AfterCanonicalVars)));
        harmony.Patch(
            AccessTools.Method(typeof(SpoilsOfBattle), "OnUpgrade", Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(SpoilsOfBattleV0991Handler), nameof(BeforeOnUpgrade)));
        harmony.Patch(
            AccessTools.Method(typeof(SpoilsOfBattle), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            prefix: new HarmonyMethod(typeof(SpoilsOfBattleV0991Handler), nameof(BeforeOnPlay)));
    }

    private static void AfterCanonicalVars(SpoilsOfBattle __instance, ref IEnumerable<DynamicVar> __result)
    {
        if (PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.99.1"))
        {
            __result = new DynamicVar[] { new ForgeVar(10) };
        }
    }

    private static bool BeforeOnUpgrade(SpoilsOfBattle __instance)
    {
        if (!PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.99.1"))
        {
            return true;
        }

        __instance.DynamicVars.Forge.UpgradeValueBy(5m);
        return false;
    }

    private static bool BeforeOnPlay(SpoilsOfBattle __instance, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = ForgeCmd.Forge(__instance.DynamicVars.Forge.IntValue, __instance.Owner, __instance);
        return false;
    }
}

/// <summary>
/// v0.103.2 -> v0.99.1: Stoke has Exhaust and upgrades to 0 cost (via DataCardPatcher),
/// Exhausting your Hand and DRAWING that many cards from your Draw Pile (instead of creating random cards).
/// Verified line-for-line against decompiled v0.99.1 Stoke.cs.
/// </summary>
public sealed class StokeV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.STOKE@0.99.1";
    public string EntityId => "CARD.STOKE";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(Stoke), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null)
        {
            reason = "Missing Stoke.OnPlay.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.Method(typeof(Stoke), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            prefix: new HarmonyMethod(typeof(StokeV0991Handler), nameof(BeforeOnPlay)));
    }

    private static bool BeforeOnPlay(Stoke __instance, PlayerChoiceContext choiceContext, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalOnPlay(__instance, choiceContext);
        return false;
    }

    private static async Task RunHistoricalOnPlay(Stoke card, PlayerChoiceContext choiceContext)
    {
        await CreatureCmd.TriggerAnim(card.Owner.Creature, "Cast", card.Owner.Character.CastAnimDelay);
        List<CardModel> handCards = PileType.Hand.GetPile(card.Owner).Cards.ToList();
        int count = handCards.Count;
        foreach (CardModel item in handCards)
        {
            await CardCmd.Exhaust(choiceContext, item);
        }

        await CardPileCmd.Draw(choiceContext, count, card.Owner);
    }
}

/// <summary>
/// v0.103.2 -> v0.99.1: Sword Sage causes Sovereign Blade to hit an additional time (SetRepeats)
/// AND increases Sovereign Blade's Energy cost by +1 per stack (TryModifyEnergyCostInCombat).
/// Coexists cleanly with SwordSageV01032Handler in a 3-era timeline.
/// Verified line-for-line against decompiled v0.99.1 SwordSage.cs &amp; SwordSagePower.cs.
/// </summary>
public sealed class SwordSageV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.SWORD_SAGE@0.99.1";
    public string EntityId => "CARD.SWORD_SAGE";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(SwordSage), "ExtraHoverTips") == null ||
            AccessTools.PropertyGetter(typeof(SwordSagePower), "ExtraHoverTips") == null ||
            AccessTools.Method(typeof(SwordSagePower), nameof(SwordSagePower.AfterPowerAmountChanged), new[] { typeof(PlayerChoiceContext), typeof(PowerModel), typeof(decimal), typeof(Creature), typeof(CardModel) }) == null ||
            AccessTools.Method(typeof(SwordSagePower), nameof(SwordSagePower.AfterCardEnteredCombat), new[] { typeof(CardModel) }) == null ||
            AccessTools.Method(typeof(SwordSagePower), nameof(SwordSagePower.AfterRemoved), new[] { typeof(Creature) }) == null ||
            AccessTools.Method(typeof(AbstractModel), nameof(AbstractModel.TryModifyEnergyCostInCombat), new[] { typeof(CardModel), typeof(decimal), typeof(decimal).MakeByRefType() }) == null)
        {
            reason = "Missing SwordSage / SwordSagePower / AbstractModel members for v0.99.1 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(SwordSage), "ExtraHoverTips")!,
            prefix: new HarmonyMethod(typeof(SwordSageV0991Handler), nameof(BeforeCardExtraHoverTips)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(SwordSagePower), "ExtraHoverTips")!,
            prefix: new HarmonyMethod(typeof(SwordSageV0991Handler), nameof(BeforePowerExtraHoverTips)));
        harmony.Patch(
            AccessTools.Method(typeof(SwordSagePower), nameof(SwordSagePower.AfterPowerAmountChanged), new[] { typeof(PlayerChoiceContext), typeof(PowerModel), typeof(decimal), typeof(Creature), typeof(CardModel) })!,
            prefix: new HarmonyMethod(typeof(SwordSageV0991Handler), nameof(BeforeAfterPowerAmountChanged)));
        harmony.Patch(
            AccessTools.Method(typeof(SwordSagePower), nameof(SwordSagePower.AfterCardEnteredCombat), new[] { typeof(CardModel) })!,
            prefix: new HarmonyMethod(typeof(SwordSageV0991Handler), nameof(BeforeAfterCardEnteredCombat)));
        harmony.Patch(
            AccessTools.Method(typeof(SwordSagePower), nameof(SwordSagePower.AfterRemoved), new[] { typeof(Creature) })!,
            prefix: new HarmonyMethod(typeof(SwordSageV0991Handler), nameof(BeforeAfterRemoved)));
        harmony.Patch(
            AccessTools.Method(typeof(AbstractModel), nameof(AbstractModel.TryModifyEnergyCostInCombat), new[] { typeof(CardModel), typeof(decimal), typeof(decimal).MakeByRefType() })!,
            prefix: new HarmonyMethod(typeof(SwordSageV0991Handler), nameof(BeforeTryModifyEnergyCostInCombat)));
    }

    private static bool BeforeCardExtraHoverTips(SwordSage __instance, ref IEnumerable<IHoverTip> __result)
    {
        if (!PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.99.1"))
        {
            return true;
        }

        __result = HoverTipFactory.FromCardWithCardHoverTips<SovereignBlade>();
        return false;
    }

    private static bool BeforePowerExtraHoverTips(ref IEnumerable<IHoverTip> __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = HoverTipFactory.FromCardWithCardHoverTips<SovereignBlade>();
        return false;
    }

    private static bool BeforeAfterPowerAmountChanged(SwordSagePower __instance, PowerModel power, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        if (power is SwordSagePower && power.Owner == __instance.Owner)
        {
            IEnumerable<CardModel> cards = __instance.Owner.Player?.PlayerCombatState?.AllCards ?? Array.Empty<CardModel>();
            foreach (CardModel card in cards)
            {
                if (card is SovereignBlade blade)
                {
                    blade.SetRepeats(__instance.Amount + 1);
                }
            }
        }

        __result = Task.CompletedTask;
        return false;
    }

    private static bool BeforeAfterCardEnteredCombat(SwordSagePower __instance, CardModel card, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        if (card.Owner == __instance.Owner.Player && card is SovereignBlade blade)
        {
            blade.SetRepeats(__instance.Amount + 1);
        }

        __result = Task.CompletedTask;
        return false;
    }

    private static bool BeforeAfterRemoved(Creature oldOwner, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        IEnumerable<CardModel> cards = oldOwner.Player?.PlayerCombatState?.AllCards ?? Array.Empty<CardModel>();
        foreach (CardModel card in cards)
        {
            if (card is SovereignBlade blade)
            {
                blade.SetRepeats(1m);
            }
        }

        __result = Task.CompletedTask;
        return false;
    }

    private static bool BeforeTryModifyEnergyCostInCombat(
        AbstractModel __instance,
        CardModel card,
        decimal originalCost,
        ref decimal modifiedCost,
        ref bool __result)
    {
        if (__instance is not SwordSagePower power || !_isActive())
        {
            return true;
        }

        modifiedCost = originalCost;
        if (card.Owner?.Creature != power.Owner || card is not SovereignBlade)
        {
            __result = false;
            return false;
        }

        modifiedCost = originalCost + power.Amount;
        __result = true;
        return false;
    }
}
