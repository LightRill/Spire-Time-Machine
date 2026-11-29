using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Audio.Debug;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Gold;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.Factories;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Enchantments;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.ValueProps;

namespace SpireTimeMachine.Engine.Handlers;

/// <summary>
/// v0.103.2 -> v0.99.1: Amethyst Aubergine grants 10 Gold (via DataRelicPatcher) and can appear in Shops.
/// Verified line-for-line against decompiled v0.99.1 AmethystAubergine.cs.
/// </summary>
public sealed class AmethystAubergineV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "RELIC.AMETHYST_AUBERGINE@0.99.1";
    public string EntityId => "RELIC.AMETHYST_AUBERGINE";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(AmethystAubergine), nameof(AmethystAubergine.IsAllowedInShops)) == null)
        {
            reason = "Missing AmethystAubergine.IsAllowedInShops.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(AmethystAubergine), nameof(AmethystAubergine.IsAllowedInShops))!,
            postfix: new HarmonyMethod(typeof(AmethystAubergineV0991Handler), nameof(AfterIsAllowedInShops)));
    }

    private static void AfterIsAllowedInShops(AmethystAubergine __instance, ref bool __result)
    {
        if (PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.99.1"))
        {
            __result = true;
        }
    }
}

/// <summary>
/// v0.99.1 grants the floored 20% bonus as a separate gold event and allows shop offers.
/// </summary>
public sealed class BowlerHatV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;
    private sealed class BonusState
    {
        public decimal Pending;
        public bool Applying;
    }
    private static readonly ConditionalWeakTable<BowlerHat, BonusState> Bonuses = new();
    private static readonly MethodInfo? ModifyGold = AccessTools.DeclaredMethod(typeof(BowlerHat), nameof(BowlerHat.ModifyGoldGained), [typeof(Player), typeof(decimal)]);
    private static readonly MethodInfo? AfterGold = AccessTools.DeclaredMethod(typeof(BowlerHat), nameof(BowlerHat.AfterGoldGained), [typeof(Player)])
        ?? AccessTools.DeclaredMethod(typeof(AbstractModel), nameof(AbstractModel.AfterGoldGained), [typeof(Player)]);

    public string HandlerId => "RELIC.BOWLER_HAT@0.99.1";
    public string EntityId => "RELIC.BOWLER_HAT";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(BowlerHat), nameof(BowlerHat.IsAllowedInShops)) == null ||
            ModifyGold == null || AfterGold?.ReturnType != typeof(Task))
        {
            reason = "Missing BowlerHat gold hooks or shop availability.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(BowlerHat), nameof(BowlerHat.IsAllowedInShops))!,
            postfix: new HarmonyMethod(typeof(BowlerHatV0991Handler), nameof(AfterIsAllowedInShops)));
        harmony.Patch(ModifyGold!, prefix: new HarmonyMethod(typeof(BowlerHatV0991Handler), nameof(BeforeModifyGold)));
        harmony.Patch(AfterGold!, prefix: new HarmonyMethod(typeof(BowlerHatV0991Handler), nameof(BeforeAfterGold)));
    }

    private static bool BeforeModifyGold(BowlerHat __instance, Player player, decimal amount, ref decimal __result)
    {
        if (!_isActive()) return true;
        __result = amount;
        if (__instance.IsMutable && __instance.Owner == player)
        {
            var state = Bonuses.GetOrCreateValue(__instance);
            if (!state.Applying) state.Pending = Math.Floor(amount * 0.2m);
        }
        return false;
    }

    private static bool BeforeAfterGold(AbstractModel __instance, Player player, ref Task __result)
    {
        // Current BowlerHat inherits this virtual hook from AbstractModel.
        if (__instance is not BowlerHat hat || !_isActive() || !hat.IsMutable || hat.Owner != player ||
            !Bonuses.TryGetValue(hat, out var state) || state.Applying || state.Pending <= 0m) return true;
        __result = ApplyBonus(hat, state, player);
        return false;
    }

    private static async Task ApplyBonus(BowlerHat hat, BonusState state, Player player)
    {
        decimal bonus = state.Pending;
        state.Pending = 0m;
        state.Applying = true;
        try
        {
            hat.Flash();
            await PlayerCmd.GainGold(bonus, player);
        }
        finally { state.Applying = false; }
    }

    private static void AfterIsAllowedInShops(BowlerHat __instance, ref bool __result)
    {
        if (PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.99.1"))
        {
            __result = true;
        }
    }
}

/// <summary>
/// v0.103.2 -> v0.99.1: Lucky Fysh can appear in Shops.
/// Verified line-for-line against decompiled v0.99.1 LuckyFysh.cs.
/// </summary>
public sealed class LuckyFyshV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "RELIC.LUCKY_FYSH@0.99.1";
    public string EntityId => "RELIC.LUCKY_FYSH";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(LuckyFysh), nameof(LuckyFysh.IsAllowedInShops)) == null)
        {
            reason = "Missing LuckyFysh.IsAllowedInShops.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(LuckyFysh), nameof(LuckyFysh.IsAllowedInShops))!,
            postfix: new HarmonyMethod(typeof(LuckyFyshV0991Handler), nameof(AfterIsAllowedInShops)));
    }

    private static void AfterIsAllowedInShops(LuckyFysh __instance, ref bool __result)
    {
        if (PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.99.1"))
        {
            __result = true;
        }
    }
}

/// <summary>
/// v0.103.2 -> v0.99.1: Old Coin can appear in Shops.
/// Verified line-for-line against decompiled v0.99.1 OldCoin.cs.
/// </summary>
public sealed class OldCoinV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "RELIC.OLD_COIN@0.99.1";
    public string EntityId => "RELIC.OLD_COIN";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(OldCoin), nameof(OldCoin.IsAllowedInShops)) == null)
        {
            reason = "Missing OldCoin.IsAllowedInShops.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(OldCoin), nameof(OldCoin.IsAllowedInShops))!,
            postfix: new HarmonyMethod(typeof(OldCoinV0991Handler), nameof(AfterIsAllowedInShops)));
    }

    private static void AfterIsAllowedInShops(OldCoin __instance, ref bool __result)
    {
        if (PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.99.1"))
        {
            __result = true;
        }
    }
}

/// <summary>
/// v0.103.2 -> v0.99.1: The Courier can appear in Shops.
/// Verified line-for-line against decompiled v0.99.1 TheCourier.cs.
/// </summary>
public sealed class TheCourierV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "RELIC.THE_COURIER@0.99.1";
    public string EntityId => "RELIC.THE_COURIER";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(TheCourier), nameof(TheCourier.IsAllowedInShops)) == null)
        {
            reason = "Missing TheCourier.IsAllowedInShops.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(TheCourier), nameof(TheCourier.IsAllowedInShops))!,
            postfix: new HarmonyMethod(typeof(TheCourierV0991Handler), nameof(AfterIsAllowedInShops)));
    }

    private static void AfterIsAllowedInShops(TheCourier __instance, ref bool __result)
    {
        if (PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.99.1"))
        {
            __result = true;
        }
    }
}

/// <summary>
/// v0.103.2 -> v0.99.1: Pendulum draws 1 card whenever you shuffle your Draw Pile
/// (hiding the 3-turn counter and replacing BeforeHandDraw/ModifyHandDraw with AfterShuffle).
/// Verified line-for-line against decompiled v0.99.1 Pendulum.cs.
/// </summary>
public sealed class PendulumV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "RELIC.PENDULUM@0.99.1";
    public string EntityId => "RELIC.PENDULUM";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(Pendulum), nameof(Pendulum.ShowCounter)) == null ||
            AccessTools.PropertyGetter(typeof(Pendulum), "CanonicalVars") == null ||
            AccessTools.Method(typeof(Pendulum), nameof(Pendulum.BeforeHandDraw), new[] { typeof(Player), typeof(PlayerChoiceContext), typeof(MegaCrit.Sts2.Core.Combat.ICombatState) }) == null ||
            AccessTools.Method(typeof(Pendulum), nameof(Pendulum.ModifyHandDraw), new[] { typeof(Player), typeof(decimal) }) == null ||
            AccessTools.Method(typeof(AbstractModel), nameof(AbstractModel.AfterShuffle), new[] { typeof(PlayerChoiceContext), typeof(Player) }) == null)
        {
            reason = "Missing Pendulum / AbstractModel.AfterShuffle members for v0.99.1 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(Pendulum), nameof(Pendulum.ShowCounter))!,
            postfix: new HarmonyMethod(typeof(PendulumV0991Handler), nameof(AfterShowCounter)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(Pendulum), "CanonicalVars")!,
            postfix: new HarmonyMethod(typeof(PendulumV0991Handler), nameof(AfterCanonicalVars)));
        harmony.Patch(
            AccessTools.Method(typeof(Pendulum), nameof(Pendulum.BeforeHandDraw), new[] { typeof(Player), typeof(PlayerChoiceContext), typeof(MegaCrit.Sts2.Core.Combat.ICombatState) })!,
            prefix: new HarmonyMethod(typeof(PendulumV0991Handler), nameof(BeforeBeforeHandDraw)));
        harmony.Patch(
            AccessTools.Method(typeof(Pendulum), nameof(Pendulum.ModifyHandDraw), new[] { typeof(Player), typeof(decimal) })!,
            prefix: new HarmonyMethod(typeof(PendulumV0991Handler), nameof(BeforeModifyHandDraw)));
        harmony.Patch(
            AccessTools.Method(typeof(AbstractModel), nameof(AbstractModel.AfterShuffle), new[] { typeof(PlayerChoiceContext), typeof(Player) })!,
            prefix: new HarmonyMethod(typeof(PendulumV0991Handler), nameof(BeforeAbstractAfterShuffle)));
    }

    private static void AfterShowCounter(Pendulum __instance, ref bool __result)
    {
        if (PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.99.1"))
        {
            __result = false;
        }
    }

    private static void AfterCanonicalVars(Pendulum __instance, ref IEnumerable<DynamicVar> __result)
    {
        if (PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.99.1"))
        {
            __result = Array.Empty<DynamicVar>();
        }
    }

    private static bool BeforeBeforeHandDraw(ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = Task.CompletedTask;
        return false;
    }

    private static bool BeforeModifyHandDraw(decimal count, ref decimal __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = count;
        return false;
    }

    private static bool BeforeAbstractAfterShuffle(AbstractModel __instance, PlayerChoiceContext choiceContext, Player shuffler, ref Task __result)
    {
        if (__instance is not Pendulum relic || !_isActive())
        {
            return true;
        }

        __result = RunHistoricalAfterShuffle(relic, choiceContext, shuffler);
        return false;
    }

    private static async Task RunHistoricalAfterShuffle(Pendulum relic, PlayerChoiceContext choiceContext, Player shuffler)
    {
        if (shuffler == relic.Owner)
        {
            relic.Flash();
            await CardPileCmd.Draw(choiceContext, 1m, shuffler);
        }
    }
}

/// <summary>
/// v0.103.2 -> v0.99.1: Regalite grants 2 Block (via DataRelicPatcher) whenever a Colorless card
/// enters combat for you (AfterCardEnteredCombat, no once-per-turn cap), instead of any created card.
/// Coexists cleanly with RegaliteV01071Handler in a 3-era timeline.
/// Verified line-for-line against decompiled v0.99.1 Regalite.cs.
/// </summary>
public sealed class RegaliteV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "RELIC.REGALITE@0.99.1";
    public string EntityId => "RELIC.REGALITE";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(Regalite), nameof(Regalite.AfterCardGeneratedForCombat), new[] { typeof(CardModel), typeof(Player) }) == null ||
            AccessTools.Method(typeof(AbstractModel), nameof(AbstractModel.AfterCardEnteredCombat), new[] { typeof(CardModel) }) == null)
        {
            reason = "Missing Regalite.AfterCardGeneratedForCombat or AbstractModel.AfterCardEnteredCombat.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.Method(typeof(Regalite), nameof(Regalite.AfterCardGeneratedForCombat), new[] { typeof(CardModel), typeof(Player) })!,
            prefix: new HarmonyMethod(typeof(RegaliteV0991Handler), nameof(BeforeAfterCardGeneratedForCombat)));
        harmony.Patch(
            AccessTools.Method(typeof(AbstractModel), nameof(AbstractModel.AfterCardEnteredCombat), new[] { typeof(CardModel) })!,
            prefix: new HarmonyMethod(typeof(RegaliteV0991Handler), nameof(BeforeAbstractAfterCardEnteredCombat)));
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

    private static bool BeforeAbstractAfterCardEnteredCombat(AbstractModel __instance, CardModel card, ref Task __result)
    {
        if (__instance is not Regalite relic || !_isActive())
        {
            return true;
        }

        __result = RunHistoricalTrigger(relic, card);
        return false;
    }

    private static async Task RunHistoricalTrigger(Regalite relic, CardModel card)
    {
        if (card.Owner == relic.Owner && card.VisualCardPool.IsColorless)
        {
            relic.Flash();
            await CreatureCmd.GainBlock(relic.Owner.Creature, relic.DynamicVars.Block, null, fast: true);
        }
    }
}

/// <summary>
/// v0.103.2 -> v0.99.1: Stone Cracker upgrades 3 random cards (via DataRelicPatcher) ONLY upon entering
/// a Boss room (instead of 2 random cards in every CombatRoom).
/// Verified line-for-line against decompiled v0.99.1 StoneCracker.cs.
/// </summary>
public sealed class StoneCrackerV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "RELIC.STONE_CRACKER@0.99.1";
    public string EntityId => "RELIC.STONE_CRACKER";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(StoneCracker), nameof(StoneCracker.AfterRoomEntered), new[] { typeof(AbstractRoom) }) == null)
        {
            reason = "Missing StoneCracker.AfterRoomEntered.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.Method(typeof(StoneCracker), nameof(StoneCracker.AfterRoomEntered), new[] { typeof(AbstractRoom) })!,
            prefix: new HarmonyMethod(typeof(StoneCrackerV0991Handler), nameof(BeforeAfterRoomEntered)));
    }

    private static bool BeforeAfterRoomEntered(AbstractRoom room, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        if (room.RoomType != RoomType.Boss)
        {
            __result = Task.CompletedTask;
            return false;
        }

        return true;
    }
}

/// <summary>
/// v0.103.2 -> v0.99.1: Tiny Mailbox is Common (via DataRelicPatcher) and adds 1 Potion reward
/// when Resting at a Rest Site (instead of 2 Potion rewards).
/// Verified line-for-line against decompiled v0.99.1 TinyMailbox.cs.
/// </summary>
public sealed class TinyMailboxV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "RELIC.TINY_MAILBOX@0.99.1";
    public string EntityId => "RELIC.TINY_MAILBOX";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(TinyMailbox), nameof(TinyMailbox.TryModifyRestSiteHealRewards), new[] { typeof(Player), typeof(List<Reward>), typeof(bool) }) == null)
        {
            reason = "Missing TinyMailbox.TryModifyRestSiteHealRewards.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.Method(typeof(TinyMailbox), nameof(TinyMailbox.TryModifyRestSiteHealRewards), new[] { typeof(Player), typeof(List<Reward>), typeof(bool) })!,
            prefix: new HarmonyMethod(typeof(TinyMailboxV0991Handler), nameof(BeforeTryModifyRestSiteHealRewards)));
    }

    private static bool BeforeTryModifyRestSiteHealRewards(TinyMailbox __instance, Player player, List<Reward> rewards, ref bool __result)
    {
        if (!_isActive())
        {
            return true;
        }

        if (player != __instance.Owner)
        {
            __result = false;
            return false;
        }

        rewards.Add(new PotionReward(player));
        __instance.Flash();
        __result = true;
        return false;
    }
}

/// <summary>
/// v0.103.2 -> v0.99.1: Tri-Boomerang's Instinct enchantment only enchants Attacks with base cost &gt; 0
/// (not Unplayable, not X-cost) and permanently reduces their Energy cost by 1 instead of doubling damage.
/// Verified line-for-line against decompiled v0.99.1 Instinct.cs.
/// </summary>
public sealed class TriBoomerangV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "RELIC.TRI_BOOMERANG@0.99.1";
    public string EntityId => "RELIC.TRI_BOOMERANG";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(EnchantmentModel), nameof(EnchantmentModel.CanEnchant), new[] { typeof(CardModel) }) == null ||
            AccessTools.Method(typeof(EnchantmentModel), "OnEnchant", Type.EmptyTypes) == null ||
            AccessTools.Method(typeof(Instinct), nameof(Instinct.EnchantDamageMultiplicative), new[] { typeof(decimal), typeof(ValueProp) }) == null)
        {
            reason = "Missing EnchantmentModel / Instinct members required for TriBoomerang v0.99.1 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.Method(typeof(EnchantmentModel), nameof(EnchantmentModel.CanEnchant), new[] { typeof(CardModel) })!,
            postfix: new HarmonyMethod(typeof(TriBoomerangV0991Handler), nameof(AfterCanEnchant)));
        harmony.Patch(
            AccessTools.Method(typeof(EnchantmentModel), "OnEnchant", Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(TriBoomerangV0991Handler), nameof(BeforeOnEnchant)));
        harmony.Patch(
            AccessTools.Method(typeof(Instinct), nameof(Instinct.EnchantDamageMultiplicative), new[] { typeof(decimal), typeof(ValueProp) })!,
            prefix: new HarmonyMethod(typeof(TriBoomerangV0991Handler), nameof(BeforeEnchantDamageMultiplicative)));
    }

    private static void AfterCanEnchant(EnchantmentModel __instance, CardModel card, ref bool __result)
    {
        if (!__result || __instance is not Instinct instinct)
        {
            return;
        }

        if (!PreviewOverrideScope.IsVersionActiveForEntity(instinct, "RELIC.TRI_BOOMERANG", _isActive, "0.99.1"))
        {
            return;
        }

        if (card.Keywords.Contains(CardKeyword.Unplayable) ||
            card.EnergyCost.CostsX ||
            card.EnergyCost.GetWithModifiers(CostModifiers.None) <= 0)
        {
            __result = false;
        }
    }

    private static bool BeforeOnEnchant(EnchantmentModel __instance)
    {
        if (__instance is not Instinct instinct ||
            !PreviewOverrideScope.IsVersionActiveForEntity(instinct, "RELIC.TRI_BOOMERANG", _isActive, "0.99.1"))
        {
            return true;
        }

        instinct.Card.EnergyCost.UpgradeBy(-1);
        return false;
    }

    private static bool BeforeEnchantDamageMultiplicative(Instinct __instance, ref decimal __result)
    {
        if (!PreviewOverrideScope.IsVersionActiveForEntity(__instance, "RELIC.TRI_BOOMERANG", _isActive, "0.99.1"))
        {
            return true;
        }

        __result = 1m;
        return false;
    }
}

/// <summary>
/// v0.103.2 -> v0.99.1: Vexing Puzzlebox sets the generated Turn 1 card's cost to 0 for the ENTIRE COMBAT
/// (SetThisCombat(0)) instead of only for this turn (SetToFreeThisTurn()).
/// Verified line-for-line against decompiled v0.99.1 VexingPuzzlebox.cs.
/// </summary>
public sealed class VexingPuzzleboxV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "RELIC.VEXING_PUZZLEBOX@0.99.1";
    public string EntityId => "RELIC.VEXING_PUZZLEBOX";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(VexingPuzzlebox), nameof(VexingPuzzlebox.AfterPlayerTurnStart), new[] { typeof(PlayerChoiceContext), typeof(Player) }) == null)
        {
            reason = "Missing VexingPuzzlebox.AfterPlayerTurnStart.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.Method(typeof(VexingPuzzlebox), nameof(VexingPuzzlebox.AfterPlayerTurnStart), new[] { typeof(PlayerChoiceContext), typeof(Player) })!,
            prefix: new HarmonyMethod(typeof(VexingPuzzleboxV0991Handler), nameof(BeforeAfterPlayerTurnStart)));
    }

    private static bool BeforeAfterPlayerTurnStart(VexingPuzzlebox __instance, Player player, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalAfterPlayerTurnStart(__instance, player);
        return false;
    }

    private static async Task RunHistoricalAfterPlayerTurnStart(VexingPuzzlebox relic, Player player)
    {
        if (player == relic.Owner && relic.Owner.PlayerCombatState!.TurnNumber == 1)
        {
            relic.Flash();
            CardModel card = CardFactory.GetDistinctForCombat(
                relic.Owner,
                relic.Owner.Character.CardPool.GetUnlockedCards(relic.Owner.UnlockState, relic.Owner.RunState.CardMultiplayerConstraint),
                1,
                relic.Owner.RunState.Rng.CombatCardGeneration).First();
            card.EnergyCost.SetThisCombat(0);
            await CardPileCmd.AddGeneratedCardToCombat(card, PileType.Hand, player);
        }
    }
}

/// <summary>
/// v0.103.2 -> v0.99.1: Dense Vegetation's Trudge On removes 1 card from your Deck and deals 11 HP loss
/// (via DataAncientPatcher HpLoss=11) instead of granting random Gold for 8 HP loss.
/// Verified line-for-line against decompiled v0.99.1 DenseVegetation.cs.
/// </summary>
public sealed class DenseVegetationV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;
    private static readonly MethodInfo? SetEventFinishedMethod = AccessTools.Method(typeof(EventModel), "SetEventFinished", new[] { typeof(LocString) });
    private static readonly MethodInfo? L10NLookupMethod = AccessTools.Method(typeof(EventModel), "L10NLookup", new[] { typeof(string) });

    public string HandlerId => "EVENT.DENSE_VEGETATION@0.99.1";
    public string EntityId => "EVENT.DENSE_VEGETATION";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(DenseVegetation), "TrudgeOn", Type.EmptyTypes) == null ||
            SetEventFinishedMethod == null || L10NLookupMethod == null)
        {
            reason = "Missing DenseVegetation / EventModel members required for v0.99.1 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.Method(typeof(DenseVegetation), "TrudgeOn", Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(DenseVegetationV0991Handler), nameof(BeforeTrudgeOn)));
    }

    private static bool BeforeTrudgeOn(DenseVegetation __instance, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalTrudgeOn(__instance);
        return false;
    }

    private static async Task RunHistoricalTrudgeOn(DenseVegetation ev)
    {
        List<CardModel> cards = (await CardSelectCmd.FromDeckForRemoval(
            prefs: new CardSelectorPrefs(CardSelectorPrefs.RemoveSelectionPrompt, 1),
            player: ev.Owner!)).ToList();
        await CardPileCmd.RemoveFromDeck(cards);

        Control? container = NEventRoom.Instance?.VfxContainer;
        if (LocalContext.IsMe(ev.Owner) && container != null)
        {
            for (int i = 0; i < 3; i++)
            {
                Vector2 origin = new(container.Size.X * 0.25f, container.Size.Y * 0.6f);
                Vector2 offset = new(Rng.Chaotic.NextFloat(-100f, 100f), Rng.Chaotic.NextFloat(-200f, 200f));
                Node2D? vfx1 = VfxCmd.PlayNonCombatVfx(container, origin + offset, "vfx/vfx_attack_slash");
                Node2D? vfx2 = VfxCmd.PlayNonCombatVfx(container, origin + offset, "vfx/events/dense_vegetation_slice_vfx");
                NDebugAudioManager.Instance?.Play("slash_attack.mp3", 0.8f, PitchVariance.Medium);
                if (vfx1 != null) vfx1.RotationDegrees = -Rng.Chaotic.NextFloat() * 180f;
                if (vfx2 != null) vfx2.RotationDegrees = -Rng.Chaotic.NextFloat() * 180f;
                await Cmd.CustomScaledWait(0.2f, 0.4f);
            }
        }

        await CreatureCmd.Damage(new ThrowingPlayerChoiceContext(), ev.Owner!.Creature, ev.DynamicVars.HpLoss.BaseValue, ValueProp.Unblockable | ValueProp.Unpowered, null, null);
        object desc = L10NLookupMethod!.Invoke(ev, new object[] { "DENSE_VEGETATION.pages.TRUDGE_ON.description" })!;
        SetEventFinishedMethod!.Invoke(ev, new[] { desc });
    }
}

/// <summary>
/// v0.103.2 -> v0.99.1: Endless Conveyor costs 35 Gold per dish (via DataAncientPatcher)
/// and requires 105 Gold to spawn (instead of 120 Gold).
/// Verified line-for-line against decompiled v0.99.1 EndlessConveyor.cs.
/// </summary>
public sealed class EndlessConveyorV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;
    private const int HistoricalGold = 105;
    internal static int RequiredGold(string? targetVersion) => targetVersion == "0.99.1" ? HistoricalGold : 120;

    public string HandlerId => "EVENT.ENDLESS_CONVEYOR@0.99.1";
    public string EntityId => "EVENT.ENDLESS_CONVEYOR";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(EndlessConveyor), nameof(EndlessConveyor.IsAllowed), new[] { typeof(IRunState) }) == null)
        {
            reason = "Missing EndlessConveyor.IsAllowed.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.Method(typeof(EndlessConveyor), nameof(EndlessConveyor.IsAllowed), new[] { typeof(IRunState) })!,
            prefix: new HarmonyMethod(typeof(EndlessConveyorV0991Handler), nameof(BeforeIsAllowed)));
    }

    private static bool BeforeIsAllowed(EndlessConveyor __instance, IRunState runState, ref bool __result)
    {
        if (!PreviewOverrideScope.IsVersionActiveForEntity(__instance, "EVENT.ENDLESS_CONVEYOR", _isActive, "0.99.1"))
        {
            return true;
        }

        __result = runState.Players.All(p => p.Gold >= HistoricalGold);
        return false;
    }
}

/// <summary>
/// v0.103.2 -> v0.99.1: Morphic Grove's Group option costs a flat 100 Gold (instead of ALL Gold)
/// to Transform 2 cards.
/// Verified line-for-line against decompiled v0.99.1 MorphicGrove.cs.
/// </summary>
public sealed class MorphicGroveV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;
    private static readonly MethodInfo? SetEventFinishedMethod = AccessTools.Method(typeof(EventModel), "SetEventFinished", new[] { typeof(LocString) });
    private static readonly MethodInfo? L10NLookupMethod = AccessTools.Method(typeof(EventModel), "L10NLookup", new[] { typeof(string) });

    public string HandlerId => "EVENT.MORPHIC_GROVE@0.99.1";
    public string EntityId => "EVENT.MORPHIC_GROVE";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(MorphicGrove), "CanonicalVars") == null ||
            AccessTools.DeclaredMethod(typeof(MorphicGrove), nameof(MorphicGrove.IsAllowed), [typeof(IRunState)]) == null ||
            AccessTools.DeclaredPropertyGetter(typeof(MorphicGrove), nameof(MorphicGrove.IsShared)) == null ||
            AccessTools.Method(typeof(MorphicGrove), "Group", Type.EmptyTypes) == null ||
            SetEventFinishedMethod == null || L10NLookupMethod == null)
        {
            reason = "Missing MorphicGrove / EventModel members required for v0.99.1 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(MorphicGrove), "CanonicalVars")!,
            postfix: new HarmonyMethod(typeof(MorphicGroveV0991Handler), nameof(AfterCanonicalVars)));
        harmony.Patch(
            AccessTools.Method(typeof(MorphicGrove), "Group", Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(MorphicGroveV0991Handler), nameof(BeforeGroup)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(MorphicGrove), nameof(MorphicGrove.IsAllowed), [typeof(IRunState)])!,
            prefix: new HarmonyMethod(typeof(MorphicGroveV0991Handler), nameof(BeforeIsAllowed)));
        harmony.Patch(AccessTools.DeclaredPropertyGetter(typeof(MorphicGrove), nameof(MorphicGrove.IsShared))!,
            postfix: new HarmonyMethod(typeof(MorphicGroveV0991Handler), nameof(AfterIsShared)));
    }

    private static bool BeforeIsAllowed(MorphicGrove __instance, IRunState runState, ref bool __result)
    {
        if (!PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.99.1")) return true;
        __result = runState.Players.All(p => p.Gold >= __instance.DynamicVars.Gold.BaseValue);
        return false;
    }

    private static void AfterIsShared(MorphicGrove __instance, ref bool __result)
    {
        if (PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.99.1")) __result = false;
    }

    private static void AfterCanonicalVars(MorphicGrove __instance, ref IEnumerable<DynamicVar> __result)
    {
        if (PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.99.1"))
        {
            __result = new DynamicVar[]
            {
                new GoldVar(100),
                new MaxHpVar(5m)
            };
        }
    }

    private static bool BeforeGroup(MorphicGrove __instance, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalGroup(__instance);
        return false;
    }

    private static async Task RunHistoricalGroup(MorphicGrove ev)
    {
        decimal goldCost = ev.DynamicVars.ContainsKey("Gold") ? ev.DynamicVars.Gold.BaseValue : 100m;
        await PlayerCmd.LoseGold(goldCost, ev.Owner!, GoldLossType.Stolen);
        List<CardModel> cards = (await CardSelectCmd.FromDeckForTransformation(
            prefs: new CardSelectorPrefs(CardSelectorPrefs.TransformSelectionPrompt, 2),
            player: ev.Owner!)).ToList();
        foreach (CardModel card in cards)
        {
            await CardCmd.TransformToRandom(card, ev.Owner!.RunState.Rng.Niche, CardPreviewStyle.EventLayout);
        }

        object desc = L10NLookupMethod!.Invoke(ev, new object[] { "MORPHIC_GROVE.pages.GROUP.description" })!;
        SetEventFinishedMethod!.Invoke(ev, new[] { desc });
    }
}

/// <summary>
/// v0.103.2 -> v0.99.1: Spirit Grafter's Rejection option removes 1 card from your Deck for 9 HP loss
/// (via DataAncientPatcher RejectionHpLoss=9) instead of upgrading 1 card for 10 HP loss.
/// Verified line-for-line against decompiled v0.99.1 SpiritGrafter.cs.
/// </summary>
public sealed class SpiritGrafterV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;
    private static readonly MethodInfo? SetEventFinishedMethod = AccessTools.Method(typeof(EventModel), "SetEventFinished", new[] { typeof(LocString) });
    private static readonly MethodInfo? L10NLookupMethod = AccessTools.Method(typeof(EventModel), "L10NLookup", new[] { typeof(string) });

    public string HandlerId => "EVENT.SPIRIT_GRAFTER@0.99.1";
    public string EntityId => "EVENT.SPIRIT_GRAFTER";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(SpiritGrafter), "Rejection", Type.EmptyTypes) == null ||
            SetEventFinishedMethod == null || L10NLookupMethod == null)
        {
            reason = "Missing SpiritGrafter / EventModel members required for v0.99.1 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.Method(typeof(SpiritGrafter), "Rejection", Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(SpiritGrafterV0991Handler), nameof(BeforeRejection)));
    }

    private static bool BeforeRejection(SpiritGrafter __instance, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalRejection(__instance);
        return false;
    }

    private static async Task RunHistoricalRejection(SpiritGrafter ev)
    {
        List<CardModel> cards = (await CardSelectCmd.FromDeckForRemoval(
            prefs: new CardSelectorPrefs(CardSelectorPrefs.RemoveSelectionPrompt, 1),
            player: ev.Owner!)).ToList();
        await CardPileCmd.RemoveFromDeck(cards);
        await CreatureCmd.Damage(new ThrowingPlayerChoiceContext(), ev.Owner!.Creature, ev.DynamicVars["RejectionHpLoss"].BaseValue, ValueProp.Unblockable | ValueProp.Unpowered, null, null);
        object desc = L10NLookupMethod!.Invoke(ev, new object[] { "SPIRIT_GRAFTER.pages.REJECTION.description" })!;
        SetEventFinishedMethod!.Invoke(ev, new[] { desc });
    }
}

/// <summary>
/// v0.103.2 -> v0.99.1: Waterlogged Scriptorium requires 65 Gold to spawn (instead of 55),
/// with Gold=65 and PricklySpongeGold=155 (via DataAncientPatcher).
/// Verified line-for-line against decompiled v0.99.1 WaterloggedScriptorium.cs.
/// </summary>
public sealed class WaterloggedScriptoriumV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;
    private const int HistoricalGold = 65;
    internal static int RequiredGold(string? targetVersion) => targetVersion == "0.99.1" ? HistoricalGold : 55;

    public string HandlerId => "EVENT.WATERLOGGED_SCRIPTORIUM@0.99.1";
    public string EntityId => "EVENT.WATERLOGGED_SCRIPTORIUM";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(WaterloggedScriptorium), nameof(WaterloggedScriptorium.IsAllowed), new[] { typeof(IRunState) }) == null)
        {
            reason = "Missing WaterloggedScriptorium.IsAllowed.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.Method(typeof(WaterloggedScriptorium), nameof(WaterloggedScriptorium.IsAllowed), new[] { typeof(IRunState) })!,
            prefix: new HarmonyMethod(typeof(WaterloggedScriptoriumV0991Handler), nameof(BeforeIsAllowed)));
    }

    private static bool BeforeIsAllowed(WaterloggedScriptorium __instance, IRunState runState, ref bool __result)
    {
        if (!PreviewOverrideScope.IsVersionActiveForEntity(__instance, "EVENT.WATERLOGGED_SCRIPTORIUM", _isActive, "0.99.1"))
        {
            return true;
        }

        __result = runState.Players.All(p => p.Gold >= HistoricalGold);
        return false;
    }
}

/// <summary>
/// v0.103.2 -> v0.99.1: Whispering Hollow's Gold option costs a flat 50 Gold (via DataAncientPatcher,
/// suppressing random variance in CalculateVars) and requires 50 Gold to spawn (instead of 44).
/// Verified line-for-line against decompiled v0.99.1 WhisperingHollow.cs.
/// </summary>
public sealed class WhisperingHollowV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;
    private const int HistoricalGold = 50;
    internal static int RequiredGold(string? targetVersion) => targetVersion == "0.99.1" ? HistoricalGold : 44;

    public string HandlerId => "EVENT.WHISPERING_HOLLOW@0.99.1";
    public string EntityId => "EVENT.WHISPERING_HOLLOW";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(WhisperingHollow), nameof(WhisperingHollow.IsAllowed), new[] { typeof(IRunState) }) == null ||
            AccessTools.Method(typeof(WhisperingHollow), nameof(WhisperingHollow.CalculateVars), Type.EmptyTypes) == null)
        {
            reason = "Missing WhisperingHollow.IsAllowed or CalculateVars.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.Method(typeof(WhisperingHollow), nameof(WhisperingHollow.IsAllowed), new[] { typeof(IRunState) })!,
            prefix: new HarmonyMethod(typeof(WhisperingHollowV0991Handler), nameof(BeforeIsAllowed)));
        harmony.Patch(
            AccessTools.Method(typeof(WhisperingHollow), nameof(WhisperingHollow.CalculateVars), Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(WhisperingHollowV0991Handler), nameof(BeforeCalculateVars)));
    }

    private static bool BeforeIsAllowed(WhisperingHollow __instance, IRunState runState, ref bool __result)
    {
        if (!PreviewOverrideScope.IsVersionActiveForEntity(__instance, "EVENT.WHISPERING_HOLLOW", _isActive, "0.99.1"))
        {
            return true;
        }

        __result = runState.Players.All(p => p.Gold >= HistoricalGold);
        return false;
    }

    private static bool BeforeCalculateVars(WhisperingHollow __instance)
    {
        return !PreviewOverrideScope.IsVersionActiveForEntity(__instance, "EVENT.WHISPERING_HOLLOW", _isActive, "0.99.1");
    }
}
