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
        if (PreviewOverrideScope.IsVersionActiveForEntity(null, "RELIC.MEAT_CLEAVER", _isActive, "0.107.1") &&
            __instance.IsEnabled &&
            __result != null)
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
        if (__instance is DiamondDiadem diadem &&
            PreviewOverrideScope.IsVersionActiveForEntity(diadem, "RELIC.DIAMOND_DIADEM", _isActive, "0.107.1"))
        {
            __result = CombatManager.Instance.IsInProgress;
        }
    }

    private static void AfterRelicDisplayAmount(RelicModel __instance, ref int __result)
    {
        if (__instance is DiamondDiadem diadem &&
            PreviewOverrideScope.IsVersionActiveForEntity(diadem, "RELIC.DIAMOND_DIADEM", _isActive, "0.107.1"))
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
