using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History.Entries;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Extensions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Enchantments;
using MegaCrit.Sts2.Core.Models.Orbs;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Vfx;
using MegaCrit.Sts2.Core.ValueProps;

namespace SpireTimeMachine.Engine.Handlers;

/// <summary>
/// v0.107.1 -> v0.103.2: Blade of Ink's Inky enchantment grants +2 attack damage in addition to 1 Weak.
/// Verified line-for-line against decompiled v0.103.2 Inky.cs.
/// </summary>
public sealed class BladeOfInkV01032Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.BLADE_OF_INK@0.103.2";
    public string EntityId => "CARD.BLADE_OF_INK";
    public string TargetVersion => "0.103.2";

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
            postfix: new HarmonyMethod(typeof(BladeOfInkV01032Handler), nameof(AfterInkyCanonicalVars)));
        harmony.Patch(
            AccessTools.Method(typeof(EnchantmentModel), nameof(EnchantmentModel.EnchantDamageAdditive), new[] { typeof(decimal), typeof(ValueProp) })!,
            postfix: new HarmonyMethod(typeof(BladeOfInkV01032Handler), nameof(AfterEnchantDamageAdditive)));
    }

    private static void AfterInkyCanonicalVars(Inky __instance, ref IEnumerable<DynamicVar> __result)
    {
        if (!PreviewOverrideScope.IsVersionActiveForEntity(__instance, "CARD.BLADE_OF_INK", _isActive, "0.103.2"))
        {
            return;
        }

        __result = new DynamicVar[]
        {
            new DamageVar(2m, ValueProp.Unpowered),
            new PowerVar<WeakPower>(1m)
        };
    }

    private static void AfterEnchantDamageAdditive(EnchantmentModel __instance, ValueProp props, ref decimal __result)
    {
        if (__instance is Inky inky &&
            PreviewOverrideScope.IsVersionActiveForEntity(inky, "CARD.BLADE_OF_INK", _isActive, "0.103.2") &&
            props.IsPoweredAttack())
        {
            __result += inky.DynamicVars.TryGetValue("Damage", out DynamicVar? dv) ? dv.BaseValue : 2m;
        }
    }
}

/// <summary>
/// v0.107.1 -> v0.103.2: Hyperbeam deals 26(34) AOE damage (via DataCardPatcher)
/// and permanently removes 3 Focus instead of applying temporary HyperbeamFocusDownPower.
/// </summary>
public sealed class HyperbeamV01032Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.HYPERBEAM@0.103.2";
    public string EntityId => "CARD.HYPERBEAM";
    public string TargetVersion => "0.103.2";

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

        harmony.Patch(
            AccessTools.Method(typeof(Hyperbeam), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            prefix: new HarmonyMethod(typeof(HyperbeamV01032Handler), nameof(BeforeOnPlay)));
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
/// v0.107.1 -> v0.103.2: Howl From Beyond deals 16(21) damage (via DataCardPatcher) and auto-plays
/// from the Exhaust Pile at the start of the owner's turn (BeforeHandDraw) instead of end of turn.
/// Verified line-for-line against decompiled v0.103.2 HowlFromBeyond.cs.
/// </summary>
public sealed class HowlFromBeyondV01032Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.HOWL_FROM_BEYOND@0.103.2";
    public string EntityId => "CARD.HOWL_FROM_BEYOND";
    public string TargetVersion => "0.103.2";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(HowlFromBeyond), nameof(HowlFromBeyond.AfterAutoPostPlayPhaseEntered), new[] { typeof(PlayerChoiceContext), typeof(Player) }) == null ||
            AccessTools.Method(typeof(AbstractModel), nameof(AbstractModel.BeforeHandDraw), new[] { typeof(Player), typeof(PlayerChoiceContext), typeof(ICombatState) }) == null)
        {
            reason = "Missing HowlFromBeyond.AfterAutoPostPlayPhaseEntered or AbstractModel.BeforeHandDraw.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.Method(typeof(HowlFromBeyond), nameof(HowlFromBeyond.AfterAutoPostPlayPhaseEntered), new[] { typeof(PlayerChoiceContext), typeof(Player) })!,
            prefix: new HarmonyMethod(typeof(HowlFromBeyondV01032Handler), nameof(BeforeAfterAutoPostPlayPhaseEntered)));
        harmony.Patch(
            AccessTools.Method(typeof(AbstractModel), nameof(AbstractModel.BeforeHandDraw), new[] { typeof(Player), typeof(PlayerChoiceContext), typeof(ICombatState) })!,
            prefix: new HarmonyMethod(typeof(HowlFromBeyondV01032Handler), nameof(BeforeAbstractBeforeHandDraw)));
    }

    private static bool BeforeAfterAutoPostPlayPhaseEntered(ref Task __result)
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
        if (__instance is not HowlFromBeyond card || !_isActive())
        {
            return true;
        }

        CardPile? pile = card.Pile;
        if (pile != null && pile.Type == PileType.Exhaust && player == card.Owner)
        {
            __result = CardCmd.AutoPlay(choiceContext, card, null);
            return false;
        }

        return true;
    }
}

/// <summary>
/// v0.107.1 -> v0.103.2: Pact's End deals 17(23) damage (via DataCardPatcher) and can only be played
/// if the owner has at least 3 cards in their Exhaust Pile.
/// Verified line-for-line against decompiled v0.103.2 PactsEnd.cs.
/// </summary>
public sealed class PactsEndV01032Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.PACTS_END@0.103.2";
    public string EntityId => "CARD.PACTS_END";
    public string TargetVersion => "0.103.2";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(CardModel), "IsPlayable") == null ||
            AccessTools.PropertyGetter(typeof(PactsEnd), "ShouldGlowGoldInternal") == null)
        {
            reason = "Missing CardModel.IsPlayable or PactsEnd.ShouldGlowGoldInternal.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(CardModel), "IsPlayable")!,
            postfix: new HarmonyMethod(typeof(PactsEndV01032Handler), nameof(AfterIsPlayable)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(PactsEnd), "ShouldGlowGoldInternal")!,
            postfix: new HarmonyMethod(typeof(PactsEndV01032Handler), nameof(AfterShouldGlowGold)));
    }

    private static void AfterIsPlayable(CardModel __instance, ref bool __result)
    {
        if (__instance is PactsEnd card && _isActive() && card.Owner != null && card.CombatState != null)
        {
            __result = CardPile.GetCards(card.Owner, PileType.Exhaust).Count() >= card.DynamicVars.Cards.IntValue;
        }
    }

    private static void AfterShouldGlowGold(ref bool __result)
    {
        if (_isActive())
        {
            __result = false;
        }
    }
}

/// <summary>
/// v0.107.1 -> v0.103.2: Conflagration deals 8(9) AOE damage plus 2(3) additional damage
/// for each other Attack played this turn (instead of 2 damage 4(5) times).
/// Verified line-for-line against decompiled v0.103.2 Conflagration.cs.
/// </summary>
public sealed class ConflagrationV01032Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.CONFLAGRATION@0.103.2";
    public string EntityId => "CARD.CONFLAGRATION";
    public string TargetVersion => "0.103.2";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(Conflagration), "CanonicalVars") == null ||
            AccessTools.Method(typeof(Conflagration), "OnUpgrade", Type.EmptyTypes) == null ||
            AccessTools.Method(typeof(Conflagration), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null)
        {
            reason = "Missing Conflagration members required for v0.103.2 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(Conflagration), "CanonicalVars")!,
            postfix: new HarmonyMethod(typeof(ConflagrationV01032Handler), nameof(AfterGetCanonicalVars)));
        harmony.Patch(
            AccessTools.Method(typeof(Conflagration), "OnUpgrade", Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(ConflagrationV01032Handler), nameof(BeforeOnUpgrade)));
        harmony.Patch(
            AccessTools.Method(typeof(Conflagration), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            prefix: new HarmonyMethod(typeof(ConflagrationV01032Handler), nameof(BeforeOnPlay)));
    }

    private static void AfterGetCanonicalVars(Conflagration __instance, ref IEnumerable<DynamicVar> __result)
    {
        if (!PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.103.2"))
        {
            return;
        }

        __result = new DynamicVar[]
        {
            new CalculationBaseVar(8m),
            new ExtraDamageVar(2m),
            new CalculatedDamageVar(ValueProp.Move).WithMultiplier(CountAttacksPlayedThisTurn)
        };
    }

    private static decimal CountAttacksPlayedThisTurn(CardModel card, Creature? _)
    {
        if (card.Owner == null || card.CombatState == null)
        {
            return 0m;
        }

        return CombatManager.Instance.History.CardPlaysFinished.Count(e =>
            e.HappenedThisTurn(card.CombatState) &&
            e.CardPlay.Card.Type == CardType.Attack &&
            e.CardPlay.Card.Owner == card.Owner);
    }

    private static bool BeforeOnUpgrade(Conflagration __instance)
    {
        if (!PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.103.2"))
        {
            return true;
        }

        __instance.DynamicVars.CalculationBase.UpgradeValueBy(1m);
        __instance.DynamicVars.ExtraDamage.UpgradeValueBy(1m);
        return false;
    }

    private static bool BeforeOnPlay(Conflagration __instance, PlayerChoiceContext choiceContext, CardPlay cardPlay, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalOnPlay(__instance, choiceContext, cardPlay);
        return false;
    }

    private static async Task RunHistoricalOnPlay(Conflagration card, PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        IReadOnlyList<Creature> hittableEnemies = card.CombatState!.HittableEnemies;
        foreach (Creature enemy in hittableEnemies)
        {
            NCombatRoom.Instance?.CombatVfxContainer.AddChildSafely(NGroundFireVfx.Create(enemy));
        }

        await DamageCmd.Attack(card.DynamicVars.CalculatedDamage)
            .FromCard(card, cardPlay)
            .TargetingAllOpponents(card.CombatState)
            .WithHitFx("vfx/vfx_attack_blunt", null, "heavy_attack.mp3")
            .Execute(choiceContext);
    }
}

/// <summary>
/// v0.107.1 -> v0.103.2: Drum of Battle is a 0-cost Power that draws 2(3) cards and exhausts
/// the top card of your Draw Pile at the start of each turn (replicating removed DrumOfBattlePower).
/// Verified line-for-line against decompiled v0.103.2 DrumOfBattle.cs &amp; DrumOfBattlePower.cs.
/// </summary>
public sealed class DrumOfBattleV01032Handler : IBalanceRollbackHandler
{
    private sealed class DrumState
    {
        public ICombatState? CombatState;
        public int Stacks;
    }

    private static Func<bool> _isActive = static () => false;
    private static readonly ConditionalWeakTable<Creature, DrumState> States = new();

    public string HandlerId => "CARD.DRUM_OF_BATTLE@0.103.2";
    public string EntityId => "CARD.DRUM_OF_BATTLE";
    public string TargetVersion => "0.103.2";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(CardModel), nameof(CardModel.Type)) == null ||
            AccessTools.PropertyGetter(typeof(DrumOfBattle), "CanonicalVars") == null ||
            AccessTools.Method(typeof(DrumOfBattle), "OnUpgrade", Type.EmptyTypes) == null ||
            AccessTools.Method(typeof(DrumOfBattle), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null ||
            AccessTools.Method(typeof(DrumOfBattle), nameof(DrumOfBattle.AfterCardExhausted), new[] { typeof(PlayerChoiceContext), typeof(CardModel), typeof(bool) }) == null ||
            AccessTools.Method(typeof(Hook), nameof(Hook.BeforeHandDraw), new[] { typeof(ICombatState), typeof(Player), typeof(PlayerChoiceContext) }) == null)
        {
            reason = "Missing DrumOfBattle / CardModel / Hook.BeforeHandDraw members for v0.103.2 rollback.";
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
            postfix: new HarmonyMethod(typeof(DrumOfBattleV01032Handler), nameof(AfterCardType)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(DrumOfBattle), "CanonicalVars")!,
            postfix: new HarmonyMethod(typeof(DrumOfBattleV01032Handler), nameof(AfterGetCanonicalVars)));
        harmony.Patch(
            AccessTools.Method(typeof(DrumOfBattle), "OnUpgrade", Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(DrumOfBattleV01032Handler), nameof(BeforeOnUpgrade)));
        harmony.Patch(
            AccessTools.Method(typeof(DrumOfBattle), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            prefix: new HarmonyMethod(typeof(DrumOfBattleV01032Handler), nameof(BeforeOnPlay)));
        harmony.Patch(
            AccessTools.Method(typeof(DrumOfBattle), nameof(DrumOfBattle.AfterCardExhausted), new[] { typeof(PlayerChoiceContext), typeof(CardModel), typeof(bool) })!,
            prefix: new HarmonyMethod(typeof(DrumOfBattleV01032Handler), nameof(BeforeAfterCardExhausted)));
        harmony.Patch(
            AccessTools.Method(typeof(Hook), nameof(Hook.BeforeHandDraw), new[] { typeof(ICombatState), typeof(Player), typeof(PlayerChoiceContext) })!,
            postfix: new HarmonyMethod(typeof(DrumOfBattleV01032Handler), nameof(AfterHookBeforeHandDraw)));
    }

    private static void AfterCardType(CardModel __instance, ref CardType __result)
    {
        if (__instance is DrumOfBattle card && PreviewOverrideScope.IsVersionActiveFor(card, _isActive, "0.103.2"))
        {
            __result = CardType.Power;
        }
    }

    private static void AfterGetCanonicalVars(DrumOfBattle __instance, ref IEnumerable<DynamicVar> __result)
    {
        if (PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.103.2"))
        {
            __result = new DynamicVar[]
            {
                new CardsVar(2),
                new DynamicVar("DrumOfBattlePower", 1m)
            };
        }
    }

    private static bool BeforeOnUpgrade(DrumOfBattle __instance)
    {
        if (!PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.103.2"))
        {
            return true;
        }

        __instance.DynamicVars.Cards.UpgradeValueBy(1m);
        return false;
    }

    private static bool BeforeOnPlay(DrumOfBattle __instance, PlayerChoiceContext choiceContext, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalOnPlay(__instance, choiceContext);
        return false;
    }

    private static async Task RunHistoricalOnPlay(DrumOfBattle card, PlayerChoiceContext choiceContext)
    {
        await CardPileCmd.Draw(choiceContext, card.DynamicVars.Cards.BaseValue, card.Owner);
        DrumState state = States.GetOrCreateValue(card.Owner.Creature);
        if (!ReferenceEquals(state.CombatState, card.CombatState))
        {
            state.CombatState = card.CombatState;
            state.Stacks = 0;
        }
        state.Stacks += card.DynamicVars["DrumOfBattlePower"].IntValue;
    }

    private static bool BeforeAfterCardExhausted(ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = Task.CompletedTask;
        return false;
    }

    private static void AfterHookBeforeHandDraw(ICombatState combatState, Player player, PlayerChoiceContext playerChoiceContext, ref Task __result)
    {
        if (!_isActive() || player?.Creature == null)
        {
            return;
        }

        if (!States.TryGetValue(player.Creature, out DrumState? state) ||
            !ReferenceEquals(state.CombatState, combatState) ||
            state.Stacks <= 0)
        {
            return;
        }

        Task original = __result;
        __result = RunDrumExhaustAfter(original, player, playerChoiceContext, state.Stacks);
    }

    private static async Task RunDrumExhaustAfter(Task original, Player player, PlayerChoiceContext choiceContext, int stacks)
    {
        await original;
        CardPile drawPile = PileType.Draw.GetPile(player);
        for (int i = 0; i < stacks; i++)
        {
            await CardPileCmd.ShuffleIfNecessary(choiceContext, player);
            CardModel? topCard = drawPile.Cards.FirstOrDefault();
            if (topCard != null)
            {
                await CardCmd.Exhaust(choiceContext, topCard);
            }
        }
    }
}

/// <summary>
/// v0.107.1 -> v0.103.2: Restores removed/renamed card Follow Through ("跟进") on Sidestep ("侧步"):
/// 1-cost Common Silent Attack, AnyEnemy target, deals 7(9) damage; if you have 5 or more other cards
/// in Hand, hits an additional time, with authentic v0.103.2 portrait.
/// Verified line-for-line against decompiled v0.103.2 FollowThrough.cs.
/// </summary>
public sealed class SidestepFollowThroughV01032Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.SIDESTEP@0.103.2";
    public string EntityId => "CARD.SIDESTEP";
    public string TargetVersion => "0.103.2";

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
            reason = "Missing Sidestep/CardModel members required for v0.103.2 Follow Through rollback.";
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
            postfix: new HarmonyMethod(typeof(SidestepFollowThroughV01032Handler), nameof(AfterGetCardType)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(CardModel), nameof(CardModel.TargetType))!,
            postfix: new HarmonyMethod(typeof(SidestepFollowThroughV01032Handler), nameof(AfterGetTargetType)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(CardModel), "ShouldGlowGoldInternal")!,
            postfix: new HarmonyMethod(typeof(SidestepFollowThroughV01032Handler), nameof(AfterShouldGlowGold)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(Sidestep), "CanonicalVars")!,
            postfix: new HarmonyMethod(typeof(SidestepFollowThroughV01032Handler), nameof(AfterGetCanonicalVars)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(Sidestep), "ExtraHoverTips")!,
            prefix: new HarmonyMethod(typeof(SidestepFollowThroughV01032Handler), nameof(BeforeExtraHoverTips)));
        harmony.Patch(
            AccessTools.Method(typeof(Sidestep), "OnUpgrade", Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(SidestepFollowThroughV01032Handler), nameof(BeforeOnUpgrade)));
        harmony.Patch(
            AccessTools.Method(typeof(Sidestep), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            prefix: new HarmonyMethod(typeof(SidestepFollowThroughV01032Handler), nameof(BeforeOnPlay)));
    }

    private static bool IsFollowThroughContext(CardModel instance)
        => instance is Sidestep && PreviewOverrideScope.IsVersionActiveFor(instance, _isActive, "0.103.2");

    private static bool HasEnoughOtherHandCards(Sidestep card)
    {
        PlayerCombatState? pcs = card.Owner?.PlayerCombatState;
        if (pcs == null)
        {
            return false;
        }

        int otherCards = pcs.Hand.Cards.Count(c => c != card);
        return otherCards >= card.DynamicVars["CardCount"].BaseValue;
    }

    private static void AfterGetCardType(CardModel __instance, ref CardType __result)
    {
        if (IsFollowThroughContext(__instance))
        {
            __result = CardType.Attack;
        }
    }

    private static void AfterGetTargetType(CardModel __instance, ref TargetType __result)
    {
        if (IsFollowThroughContext(__instance))
        {
            __result = TargetType.AnyEnemy;
        }
    }

    private static void AfterShouldGlowGold(CardModel __instance, ref bool __result)
    {
        if (__instance is Sidestep card && IsFollowThroughContext(card))
        {
            __result = HasEnoughOtherHandCards(card);
        }
    }

    private static void AfterGetCanonicalVars(Sidestep __instance, ref IEnumerable<DynamicVar> __result)
    {
        if (IsFollowThroughContext(__instance))
        {
            __result = new DynamicVar[]
            {
                new DamageVar(7m, ValueProp.Move),
                new DynamicVar("CardCount", 5m)
            };
        }
    }

    private static bool BeforeExtraHoverTips(Sidestep __instance, ref IEnumerable<IHoverTip> __result)
    {
        if (!IsFollowThroughContext(__instance))
        {
            return true;
        }

        __result = Array.Empty<IHoverTip>();
        return false;
    }

    private static bool BeforeOnUpgrade(Sidestep __instance)
    {
        if (!IsFollowThroughContext(__instance))
        {
            return true;
        }

        __instance.DynamicVars.Damage.UpgradeValueBy(2m);
        return false;
    }

    private static bool BeforeOnPlay(Sidestep __instance, PlayerChoiceContext choiceContext, CardPlay cardPlay, ref Task __result)
    {
        if (!IsFollowThroughContext(__instance))
        {
            return true;
        }

        __result = RunHistoricalFollowThroughOnPlay(__instance, choiceContext, cardPlay);
        return false;
    }

    private static async Task RunHistoricalFollowThroughOnPlay(Sidestep card, PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        ArgumentNullException.ThrowIfNull(cardPlay.Target, "cardPlay.Target");
        await DamageCmd.Attack(card.DynamicVars.Damage.BaseValue)
            .FromCard(card, cardPlay)
            .Targeting(cardPlay.Target)
            .WithHitCount(HasEnoughOtherHandCards(card) ? 2 : 1)
            .WithHitFx("vfx/vfx_attack_slash")
            .Execute(choiceContext);
    }
}

/// <summary>
/// v0.107.1 -> v0.103.2: Parry grants flat unpowered Block via ParryPower after Sovereign Blade is played,
/// instead of giving Sovereign Blade powered Block directly.
/// Verified line-for-line against decompiled v0.103.2 SovereignBlade.cs &amp; ParryPower.cs.
/// </summary>
public sealed class ParryV01032Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.PARRY@0.103.2";
    public string EntityId => "CARD.PARRY";
    public string TargetVersion => "0.103.2";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(SovereignBlade), "GetOwnerParryAmount", new[] { typeof(CardModel) }) == null ||
            AccessTools.Method(typeof(SovereignBlade), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null)
        {
            reason = "Missing SovereignBlade.GetOwnerParryAmount or SovereignBlade.OnPlay for Parry v0.103.2 rollback.";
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
            prefix: new HarmonyMethod(typeof(ParryV01032Handler), nameof(BeforeGetOwnerParryAmount)));
        harmony.Patch(
            AccessTools.Method(typeof(SovereignBlade), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            postfix: new HarmonyMethod(typeof(ParryV01032Handler), nameof(AfterSovereignBladeOnPlay)));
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
/// v0.107.1 -> v0.103.2: Sword Sage causes Sovereign Blade to hit an additional time (SetRepeats)
/// instead of gaining Replay 1 (BaseReplayCount).
/// Verified line-for-line against decompiled v0.103.2 SwordSage.cs &amp; SwordSagePower.cs.
/// </summary>
public sealed class SwordSageV01032Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.SWORD_SAGE@0.103.2";
    public string EntityId => "CARD.SWORD_SAGE";
    public string TargetVersion => "0.103.2";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(SwordSage), "ExtraHoverTips") == null ||
            AccessTools.PropertyGetter(typeof(SwordSagePower), "ExtraHoverTips") == null ||
            AccessTools.Method(typeof(SwordSagePower), nameof(SwordSagePower.AfterPowerAmountChanged), new[] { typeof(PlayerChoiceContext), typeof(PowerModel), typeof(decimal), typeof(Creature), typeof(CardModel) }) == null ||
            AccessTools.Method(typeof(SwordSagePower), nameof(SwordSagePower.AfterCardEnteredCombat), new[] { typeof(CardModel) }) == null ||
            AccessTools.Method(typeof(SwordSagePower), nameof(SwordSagePower.AfterRemoved), new[] { typeof(Creature) }) == null)
        {
            reason = "Missing SwordSage / SwordSagePower members for v0.103.2 rollback.";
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
            prefix: new HarmonyMethod(typeof(SwordSageV01032Handler), nameof(BeforeCardExtraHoverTips)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(SwordSagePower), "ExtraHoverTips")!,
            prefix: new HarmonyMethod(typeof(SwordSageV01032Handler), nameof(BeforePowerExtraHoverTips)));
        harmony.Patch(
            AccessTools.Method(typeof(SwordSagePower), nameof(SwordSagePower.AfterPowerAmountChanged), new[] { typeof(PlayerChoiceContext), typeof(PowerModel), typeof(decimal), typeof(Creature), typeof(CardModel) })!,
            prefix: new HarmonyMethod(typeof(SwordSageV01032Handler), nameof(BeforeAfterPowerAmountChanged)));
        harmony.Patch(
            AccessTools.Method(typeof(SwordSagePower), nameof(SwordSagePower.AfterCardEnteredCombat), new[] { typeof(CardModel) })!,
            prefix: new HarmonyMethod(typeof(SwordSageV01032Handler), nameof(BeforeAfterCardEnteredCombat)));
        harmony.Patch(
            AccessTools.Method(typeof(SwordSagePower), nameof(SwordSagePower.AfterRemoved), new[] { typeof(Creature) })!,
            prefix: new HarmonyMethod(typeof(SwordSageV01032Handler), nameof(BeforeAfterRemoved)));
    }

    private static bool BeforeCardExtraHoverTips(SwordSage __instance, ref IEnumerable<IHoverTip> __result)
    {
        if (!PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.103.2"))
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
}

/// <summary>
/// v0.107.1 -> v0.103.2: Shatter deals 11(15) AOE damage without Exhaust (via DataCardPatcher)
/// and Evokes all Orbs ONCE instead of twice.
/// Verified line-for-line against decompiled v0.103.2 Shatter.cs.
/// </summary>
public sealed class ShatterV01032Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.SHATTER@0.103.2";
    public string EntityId => "CARD.SHATTER";
    public string TargetVersion => "0.103.2";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(Shatter), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null)
        {
            reason = "Missing Shatter.OnPlay.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.Method(typeof(Shatter), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            prefix: new HarmonyMethod(typeof(ShatterV01032Handler), nameof(BeforeOnPlay)));
    }

    private static bool BeforeOnPlay(Shatter __instance, PlayerChoiceContext choiceContext, CardPlay cardPlay, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalOnPlay(__instance, choiceContext, cardPlay);
        return false;
    }

    private static async Task RunHistoricalOnPlay(Shatter card, PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        await DamageCmd.Attack(card.DynamicVars.Damage.BaseValue)
            .FromCard(card, cardPlay)
            .TargetingAllOpponents(card.CombatState!)
            .WithHitFx("vfx/vfx_attack_slash")
            .Execute(choiceContext);

        int orbCount = card.Owner.PlayerCombatState!.OrbQueue.Orbs.Count;
        for (int i = 0; i < orbCount; i++)
        {
            await OrbCmd.EvokeNext(choiceContext, card.Owner);
        }
    }
}

/// <summary>
/// v0.107.1 -> v0.103.2: Tesla Coil+ deals 6 damage (via DataCardPatcher) and triggers all
/// Lightning passive effects ONCE instead of twice.
/// Verified line-for-line against decompiled v0.103.2 TeslaCoil.cs.
/// </summary>
public sealed class TeslaCoilV01032Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.TESLA_COIL@0.103.2";
    public string EntityId => "CARD.TESLA_COIL";
    public string TargetVersion => "0.103.2";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(TeslaCoil), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null)
        {
            reason = "Missing TeslaCoil.OnPlay.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.Method(typeof(TeslaCoil), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            prefix: new HarmonyMethod(typeof(TeslaCoilV01032Handler), nameof(BeforeOnPlay)));
    }

    private static bool BeforeOnPlay(TeslaCoil __instance, PlayerChoiceContext choiceContext, CardPlay cardPlay, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalOnPlay(__instance, choiceContext, cardPlay);
        return false;
    }

    private static async Task RunHistoricalOnPlay(TeslaCoil card, PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        ArgumentNullException.ThrowIfNull(cardPlay.Target, "cardPlay.Target");
        await DamageCmd.Attack(card.DynamicVars.Damage.BaseValue)
            .FromCard(card, cardPlay)
            .Targeting(cardPlay.Target)
            .WithHitFx("vfx/vfx_attack_slash")
            .Execute(choiceContext);

        List<LightningOrb> orbs = card.Owner.PlayerCombatState!.OrbQueue.Orbs.OfType<LightningOrb>().ToList();
        foreach (LightningOrb orb in orbs)
        {
            await OrbCmd.Passive(choiceContext, orb, cardPlay.Target);
        }
    }
}

/// <summary>
/// v0.107.1 -> v0.103.2: Entrench (which gains Unpowered Block) does not receive extra Block
/// from Nimble or Goopy enchantments.
/// Verified line-for-line against decompiled v0.103.2 Nimble.cs &amp; Goopy.cs.
/// </summary>
public sealed class EntrenchV01032Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.ENTRENCH@0.103.2";
    public string EntityId => "CARD.ENTRENCH";
    public string TargetVersion => "0.103.2";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(Nimble), nameof(Nimble.EnchantBlockAdditive), new[] { typeof(decimal) }) == null ||
            AccessTools.Method(typeof(Goopy), nameof(Goopy.EnchantBlockAdditive), new[] { typeof(decimal) }) == null)
        {
            reason = "Missing Nimble/Goopy.EnchantBlockAdditive.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.Method(typeof(Nimble), nameof(Nimble.EnchantBlockAdditive), new[] { typeof(decimal) })!,
            prefix: new HarmonyMethod(typeof(EntrenchV01032Handler), nameof(BeforeEnchantBlockAdditive)));
        harmony.Patch(
            AccessTools.Method(typeof(Goopy), nameof(Goopy.EnchantBlockAdditive), new[] { typeof(decimal) })!,
            prefix: new HarmonyMethod(typeof(EntrenchV01032Handler), nameof(BeforeEnchantBlockAdditive)));
    }

    private static bool BeforeEnchantBlockAdditive(EnchantmentModel __instance, ref decimal __result)
    {
        if (!_isActive() || __instance.Card is not Entrench)
        {
            return true;
        }

        __result = 0m;
        return false;
    }
}

/// <summary>
/// v0.107.1 -> v0.103.2: Neow's Fury returns 2(3) random cards from Discard Pile to Hand
/// instead of letting the player choose up to 2(3) cards.
/// Verified line-for-line against decompiled v0.103.2 NeowsFury.cs.
/// </summary>
public sealed class NeowsFuryV01032Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.NEOWS_FURY@0.103.2";
    public string EntityId => "CARD.NEOWS_FURY";
    public string TargetVersion => "0.103.2";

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
            prefix: new HarmonyMethod(typeof(NeowsFuryV01032Handler), nameof(BeforeOnPlay)));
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
/// v0.107.1 -> v0.103.2: Nightmare does not clear Afflictions from the card cloned into NightmarePower.
/// Verified line-for-line against decompiled v0.103.2 NightmarePower.cs.
/// </summary>
public sealed class NightmareV01032Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;
    private static readonly FieldInfo? InternalDataField = AccessTools.Field(typeof(PowerModel), "_internalData");
    private static readonly Type? DataType = AccessTools.Inner(typeof(NightmarePower), "Data");
    private static readonly FieldInfo? SelectedCard = DataType?.GetField("selectedCard", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
    private static readonly MethodInfo? InitializeData = AccessTools.DeclaredMethod(typeof(NightmarePower), "InitInternalData", Type.EmptyTypes);
    private static readonly MethodInfo? SetCard = AccessTools.DeclaredMethod(typeof(NightmarePower), nameof(NightmarePower.SetSelectedCard), [typeof(CardModel)]);

    public string HandlerId => "CARD.NIGHTMARE@0.103.2";
    public string EntityId => "CARD.NIGHTMARE";
    public string TargetVersion => "0.103.2";

    public bool CheckCompatibility(out string? reason)
    {
        if (SetCard?.ReturnType != typeof(void) || InitializeData?.ReturnType != typeof(object) ||
            InternalDataField?.FieldType != typeof(object) || InternalDataField.IsInitOnly || InternalDataField.IsStatic ||
            SelectedCard?.FieldType != typeof(CardModel) || SelectedCard.IsInitOnly)
        {
            reason = "NightmarePower.SetSelectedCard, InitInternalData, _internalData or Data.selectedCard is incompatible.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            SetCard!,
            prefix: new HarmonyMethod(typeof(NightmareV01032Handler), nameof(BeforeSetSelectedCard)));
    }

    private static bool BeforeSetSelectedCard(NightmarePower __instance, CardModel card)
    {
        if (!_isActive())
        {
            return true;
        }

        object? data = InternalDataField!.GetValue(__instance);
        if (data == null)
        {
            data = InitializeData!.Invoke(__instance, null);
            if (!DataType!.IsInstanceOfType(data)) throw new InvalidOperationException("Invalid NightmarePower data initializer.");
            InternalDataField.SetValue(__instance, data);
        }
        if (!DataType!.IsInstanceOfType(data) || !__instance.DynamicVars.TryGetValue("Card", out var variable) || variable is not StringVar title)
        {
            throw new InvalidOperationException("Invalid NightmarePower selection data.");
        }
        // CreateClone registers with the combat state. Resolve all fallible targets first.
        string cardTitle = card.Title;
        SelectedCard!.SetValue(data, card.CreateClone());
        title.StringValue = cardTitle;
        return false;
    }
}

/// <summary>
/// v0.107.1 -> v0.103.2: Gold Axe only counts cards played by its owner (not all players in multiplayer).
/// Verified line-for-line against decompiled v0.103.2 GoldAxe.cs.
/// </summary>
public sealed class GoldAxeV01032Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.GOLD_AXE@0.103.2";
    public string EntityId => "CARD.GOLD_AXE";
    public string TargetVersion => "0.103.2";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(GoldAxe), "CanonicalVars") == null)
        {
            reason = "Missing GoldAxe.CanonicalVars.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(GoldAxe), "CanonicalVars")!,
            postfix: new HarmonyMethod(typeof(GoldAxeV01032Handler), nameof(AfterGetCanonicalVars)));
    }

    private static void AfterGetCanonicalVars(GoldAxe __instance, ref IEnumerable<DynamicVar> __result)
    {
        if (!PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.103.2"))
        {
            return;
        }

        __result = new DynamicVar[]
        {
            new CalculationBaseVar(0m),
            new ExtraDamageVar(1m),
            new CalculatedDamageVar(ValueProp.Move).WithMultiplier(
                (CardModel card, Creature? _) => CombatManager.Instance.History.CardPlaysFinished
                    .Count(e => e.CardPlay.Card.Owner == card.Owner))
        };
    }
}

/// <summary>
/// v0.107.1 -> v0.103.2: Stratagem is restricted to singleplayer only.
/// Verified line-for-line against decompiled v0.103.2 Stratagem.cs.
/// </summary>
public sealed class StratagemV01032Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.STRATAGEM@0.103.2";
    public string EntityId => "CARD.STRATAGEM";
    public string TargetVersion => "0.103.2";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(CardModel), nameof(CardModel.MultiplayerConstraint)) == null)
        {
            reason = "Missing CardModel.MultiplayerConstraint.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(CardModel), nameof(CardModel.MultiplayerConstraint))!,
            postfix: new HarmonyMethod(typeof(StratagemV01032Handler), nameof(AfterGetMultiplayerConstraint)));
    }

    private static void AfterGetMultiplayerConstraint(CardModel __instance, ref CardMultiplayerConstraint __result)
    {
        if (__instance is Stratagem card && PreviewOverrideScope.IsVersionActiveFor(card, _isActive, "0.103.2"))
        {
            __result = CardMultiplayerConstraint.SingleplayerOnly;
        }
    }
}

/// <summary>
/// v0.107.1 -> v0.103.2: Tag Team's Replay only triggers on single-target attacks targeting the marked enemy
/// (does not trigger on AllEnemies AOE attacks).
/// Verified line-for-line against decompiled v0.103.2 TagTeamPower.cs.
/// </summary>
public sealed class TagTeamV01032Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.TAG_TEAM@0.103.2";
    public string EntityId => "CARD.TAG_TEAM";
    public string TargetVersion => "0.103.2";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(TagTeamPower), nameof(TagTeamPower.ModifyCardPlayCount), new[] { typeof(CardModel), typeof(Creature), typeof(int) }) == null)
        {
            reason = "Missing TagTeamPower.ModifyCardPlayCount.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.Method(typeof(TagTeamPower), nameof(TagTeamPower.ModifyCardPlayCount), new[] { typeof(CardModel), typeof(Creature), typeof(int) })!,
            prefix: new HarmonyMethod(typeof(TagTeamV01032Handler), nameof(BeforeModifyCardPlayCount)));
    }

    private static bool BeforeModifyCardPlayCount(TagTeamPower __instance, CardModel card, Creature? target, int playCount, ref int __result)
    {
        if (!_isActive())
        {
            return true;
        }

        if (card.Type != CardType.Attack || card.Owner.Creature == __instance.Applier || target != __instance.Owner)
        {
            __result = playCount;
            return false;
        }

        __result = playCount + __instance.Amount;
        return false;
    }
}
