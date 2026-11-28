using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Commands.Builders;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Factories;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.CardPools;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.ValueProps;
using SpireTimeMachine.Engine.LegacyModels;

namespace SpireTimeMachine.Engine.Handlers;

/// <summary>
/// v0.114.0 -> v0.113.0: Mythic Form loses Ethereal (via DataCardPatcher) and upgrading it
/// causes generated Tarot cards from MythicFormPower to be Upgraded instead.
/// </summary>
public sealed class MythicFormV01130Handler : IBalanceRollbackHandler
{
    private static readonly MethodInfo? GenerationGetter =
        AccessTools.DeclaredPropertyGetter(typeof(MythicForm), nameof(CardModel.CanBeGeneratedInCombat)) ??
        AccessTools.DeclaredPropertyGetter(typeof(CardModel), nameof(CardModel.CanBeGeneratedInCombat));
    private static Func<bool> _isActive = static () => false;
    private static readonly ConditionalWeakTable<MythicFormPower, StrongBox<int>> UpgradedStacks = new();
    private static readonly MethodInfo? PowerFlashMethod = AccessTools.Method(typeof(PowerModel), "Flash", Type.EmptyTypes);

    public string HandlerId => "CARD.MYTHIC_FORM@0.113.0";
    public string EntityId => "CARD.MYTHIC_FORM";
    public string TargetVersion => "0.113.0";

    public bool CheckCompatibility(out string? reason)
    {
        if (GenerationGetter == null || AccessTools.Method(typeof(MythicForm), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null)
        {
            reason = "Missing MythicForm.OnPlay or CanBeGeneratedInCombat.";
            return false;
        }
        if (AccessTools.Method(typeof(MythicFormPower), nameof(MythicFormPower.BeforeHandDraw), new[] { typeof(Player), typeof(PlayerChoiceContext), typeof(ICombatState) }) == null)
        {
            reason = "Missing MythicFormPower.BeforeHandDraw.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        MethodInfo onPlay = AccessTools.Method(typeof(MythicForm), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!;
        harmony.Patch(onPlay, prefix: new HarmonyMethod(typeof(MythicFormV01130Handler), nameof(BeforeOnPlay)));
        harmony.Patch(GenerationGetter!, postfix: new HarmonyMethod(typeof(MythicFormV01130Handler), nameof(AfterGeneration)));

        MethodInfo beforeDraw = AccessTools.Method(typeof(MythicFormPower), nameof(MythicFormPower.BeforeHandDraw), new[] { typeof(Player), typeof(PlayerChoiceContext), typeof(ICombatState) })!;
        harmony.Patch(beforeDraw, prefix: new HarmonyMethod(typeof(MythicFormV01130Handler), nameof(BeforeHandDraw)));
    }

    private static void AfterGeneration(CardModel __instance, ref bool __result)
    {
        if (__instance is MythicForm && PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.113.0"))
            __result = false;
    }

    private static bool BeforeOnPlay(MythicForm __instance, PlayerChoiceContext choiceContext, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalOnPlay(__instance, choiceContext);
        return false;
    }

    private static async Task RunHistoricalOnPlay(MythicForm card, PlayerChoiceContext choiceContext)
    {
        await CreatureCmd.TriggerAnim(card.Owner.Creature, "PowerUp", card.Owner.Character.PowerUpAnimDelay);
        MythicFormPower? power = await PowerCmd.Apply<MythicFormPower>(choiceContext, card.Owner.Creature, 1m, card.Owner.Creature, card);
        if (power != null && card.IsUpgraded)
        {
            StrongBox<int> box = UpgradedStacks.GetOrCreateValue(power);
            box.Value++;
        }
    }

    private static bool BeforeHandDraw(
        MythicFormPower __instance,
        Player player,
        PlayerChoiceContext choiceContext,
        ICombatState combatState,
        ref Task __result)
    {
        if (!_isActive() || !UpgradedStacks.TryGetValue(__instance, out StrongBox<int>? upgradedBox) || upgradedBox.Value <= 0)
        {
            return true;
        }

        __result = RunHistoricalBeforeHandDraw(__instance, player, choiceContext, combatState, upgradedBox.Value);
        return false;
    }

    private static async Task RunHistoricalBeforeHandDraw(
        MythicFormPower power,
        Player player,
        PlayerChoiceContext choiceContext,
        ICombatState combatState,
        int upgradedCount)
    {
        if (player != power.Owner.Player)
        {
            return;
        }

        PowerFlashMethod?.Invoke(power, null);
        for (int i = 0; i < power.Amount; i++)
        {
            CardModel? template = player.RunState.Rng.CombatCardSelection.NextItem(
                TarotCards.All.Where(c => c.IsAllowedInRun(player.RunState)));
            if (template != null)
            {
                CardModel created = combatState.CreateCard(template, player);
                if (i < upgradedCount && created.IsUpgradable)
                {
                    CardCmd.Upgrade(created);
                }
                await CardPileCmd.AddGeneratedCardToCombat(created, PileType.Hand, player);
            }
        }
    }
}

public sealed class WahChoKiV01130Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;
    private static readonly MethodInfo? OnPlay = AccessTools.DeclaredMethod(typeof(WahChoKi), "OnPlay",
        [typeof(PlayerChoiceContext), typeof(CardPlay)]);

    public string HandlerId => "CARD.WAH_CHO_KI@0.113.0";
    public string EntityId => "CARD.WAH_CHO_KI";
    public string TargetVersion => "0.113.0";

    public bool CheckCompatibility(out string? reason)
    {
        reason = OnPlay?.ReturnType == typeof(Task) ? null : "Missing WahChoKi.OnPlay(PlayerChoiceContext, CardPlay).";
        return reason == null;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;
        harmony.Patch(OnPlay, prefix: new HarmonyMethod(typeof(WahChoKiV01130Handler), nameof(BeforePlay)));
    }

    private static bool BeforePlay(WahChoKi __instance, PlayerChoiceContext choiceContext, CardPlay cardPlay, ref Task __result)
    {
        if (!_isActive()) return true;
        __result = Play(__instance, choiceContext, cardPlay);
        return false;
    }

    private static async Task Play(WahChoKi card, PlayerChoiceContext context, CardPlay play)
    {
        ArgumentNullException.ThrowIfNull(play.Target);
        await MelodyCmd.PlayMelodyVfx(card.Owner.Creature, CardTag.Wah);
        await MelodyCmd.PlayMelodyVfx(card.Owner.Creature, CardTag.Cho);
        await MelodyCmd.PlayMelodyVfx(card.Owner.Creature, CardTag.Ki);
        await CreatureCmd.GainBlock(card.Owner.Creature, card.DynamicVars.Block, play);
        await DamageCmd.Attack(card.DynamicVars.Damage.BaseValue).FromCard(card, play).Targeting(play.Target)
            .WithHitFx("vfx/vfx_attack_blunt").Execute(context);
        await CardPileCmd.Draw(context, card.DynamicVars.Cards.BaseValue, card.Owner);
    }
}

/// <summary>
/// v0.114.0 -> v0.113.0: Wah Symphony also counts cards containing the "Wah" tag
/// in addition to "Cho" and "Ki".
/// </summary>
public sealed class WahSymphonyV01130Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.WAH_SYMPHONY@0.113.0";
    public string EntityId => "CARD.WAH_SYMPHONY";
    public string TargetVersion => "0.113.0";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(WahSymphony), "CanonicalVars") == null)
        {
            reason = "Missing WahSymphony.CanonicalVars getter.";
            return false;
        }
        if (AccessTools.PropertyGetter(typeof(WahSymphony), "ExtraHoverTips") == null)
        {
            reason = "Missing WahSymphony.ExtraHoverTips getter.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        MethodInfo varsGetter = AccessTools.PropertyGetter(typeof(WahSymphony), "CanonicalVars")!;
        harmony.Patch(varsGetter, postfix: new HarmonyMethod(typeof(WahSymphonyV01130Handler), nameof(AfterGetCanonicalVars)));

        MethodInfo tipsGetter = AccessTools.PropertyGetter(typeof(WahSymphony), "ExtraHoverTips")!;
        harmony.Patch(tipsGetter, postfix: new HarmonyMethod(typeof(WahSymphonyV01130Handler), nameof(AfterGetExtraHoverTips)));
    }

    private static void AfterGetCanonicalVars(WahSymphony __instance, ref IEnumerable<DynamicVar> __result)
    {
        if (!PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.113.0"))
        {
            return;
        }

        __result = new DynamicVar[]
        {
            new CalculationBaseVar(6m),
            new ExtraDamageVar(4m),
            new CalculatedDamageVar(ValueProp.Move).WithMultiplier(CountWahChoKiCards)
        };
    }

    private static decimal CountWahChoKiCards(CardModel card, Creature? _)
    {
        return card.Owner.PlayerCombatState?.AllCards.Count(c =>
            c.Tags.Contains(CardTag.Wah) ||
            c.Tags.Contains(CardTag.Cho) ||
            c.Tags.Contains(CardTag.Ki)) ?? 0;
    }

    private static void AfterGetExtraHoverTips(WahSymphony __instance, ref IEnumerable<IHoverTip> __result)
    {
        if (!PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.113.0"))
        {
            return;
        }

        __result = new IHoverTip[]
        {
            HoverTipFactory.Static(StaticHoverTip.WahMelody),
            HoverTipFactory.Static(StaticHoverTip.ChoMelody),
            HoverTipFactory.Static(StaticHoverTip.KiMelody)
        };
    }
}

/// <summary>
/// v0.114.0 -> v0.113.0: Ki Verse also replays "Ki" cards in addition to "Wah" and "Cho" cards.
/// </summary>
public sealed class KiVerseV01130Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.KI_VERSE@0.113.0";
    public string EntityId => "CARD.KI_VERSE";
    public string TargetVersion => "0.113.0";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(KiVersePower), nameof(KiVersePower.ModifyCardPlayCount), new[] { typeof(CardModel), typeof(Creature), typeof(int) }) == null)
        {
            reason = "Missing KiVersePower.ModifyCardPlayCount.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        MethodInfo method = AccessTools.Method(typeof(KiVersePower), nameof(KiVersePower.ModifyCardPlayCount), new[] { typeof(CardModel), typeof(Creature), typeof(int) })!;
        harmony.Patch(method, postfix: new HarmonyMethod(typeof(KiVerseV01130Handler), nameof(AfterModifyCardPlayCount)));
    }

    private static void AfterModifyCardPlayCount(KiVersePower __instance, CardModel card, int playCount, ref int __result)
    {
        if (!_isActive())
        {
            return;
        }

        if (card.Owner.Creature != __instance.Owner)
        {
            return;
        }

        // Vanilla already handled Wah and Cho; restore Ki inclusion when active.
        if (!card.Tags.Contains(CardTag.Wah) && !card.Tags.Contains(CardTag.Cho) && card.Tags.Contains(CardTag.Ki))
        {
            __result = playCount + 1;
        }
    }
}

/// <summary>
/// v0.114.0 -> v0.113.0: The Hierophant reduces the cost of the generated Colorless cards by 1 this turn.
/// </summary>
public sealed class TheHierophantV01130Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.THE_HIEROPHANT@0.113.0";
    public string EntityId => "CARD.THE_HIEROPHANT";
    public string TargetVersion => "0.113.0";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(TheHierophant), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null)
        {
            reason = "Missing TheHierophant.OnPlay.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        MethodInfo onPlay = AccessTools.Method(typeof(TheHierophant), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!;
        harmony.Patch(onPlay, prefix: new HarmonyMethod(typeof(TheHierophantV01130Handler), nameof(BeforeOnPlay)));
    }

    private static bool BeforeOnPlay(TheHierophant __instance, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalOnPlay(__instance);
        return false;
    }

    private static async Task RunHistoricalOnPlay(TheHierophant card)
    {
        List<CardModel> cards = CardFactory.GetDistinctForCombat(
            card.Owner,
            ModelDb.CardPool<ColorlessCardPool>().GetUnlockedCards(card.Owner.UnlockState, card.RunState!.CardMultiplayerConstraint),
            card.DynamicVars.Cards.IntValue,
            card.Owner.RunState.Rng.CombatCardGeneration).ToList();

        foreach (CardModel generated in cards)
        {
            generated.EnergyCost.AddThisTurnOrUntilPlayed(-1);
        }

        await CardPileCmd.AddGeneratedCardsToCombat(cards, PileType.Hand, card.Owner);
    }
}

/// <summary>
/// v0.114.0 -> v0.113.0: The Sun adds 1 Soot to Discard Pile instead of 2 Soot to Draw Pile.
/// </summary>
public sealed class TheSunV01130Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.THE_SUN@0.113.0";
    public string EntityId => "CARD.THE_SUN";
    public string TargetVersion => "0.113.0";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(TheSun), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null)
        {
            reason = "Missing TheSun.OnPlay.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        MethodInfo onPlay = AccessTools.Method(typeof(TheSun), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!;
        harmony.Patch(onPlay, prefix: new HarmonyMethod(typeof(TheSunV01130Handler), nameof(BeforeOnPlay)));
    }

    private static bool BeforeOnPlay(TheSun __instance, PlayerChoiceContext choiceContext, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalOnPlay(__instance, choiceContext);
        return false;
    }

    private static async Task RunHistoricalOnPlay(TheSun card, PlayerChoiceContext choiceContext)
    {
        await CardPileCmd.Draw(choiceContext, card.DynamicVars.Cards.BaseValue, card.Owner);
        await PlayerCmd.GainEnergy(card.DynamicVars.Energy.IntValue, card.Owner);
        await CardPileCmd.AddToCombatAndPreview<Soot>(card.Owner.Creature, PileType.Discard, 1, card.Owner, CardPilePosition.Bottom);
    }
}

/// <summary>
/// v0.114.0 -> v0.113.0: Arrow Stab costs 1, deals 9(12) damage, glows gold when you have an Arrow,
/// and puts a card that can Shoot from your Discard Pile into your Hand (instead of granting Aim).
/// Verified line-for-line against decompiled v0.113.1 ArrowStab.cs.
/// </summary>
public sealed class ArrowStabV01130Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.ARROW_STAB@0.113.0";
    public string EntityId => "CARD.ARROW_STAB";
    public string TargetVersion => "0.113.0";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(ArrowStab), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null)
        {
            reason = "Missing ArrowStab.OnPlay.";
            return false;
        }
        if (AccessTools.PropertyGetter(typeof(ArrowStab), "ExtraHoverTips") == null)
        {
            reason = "Missing ArrowStab.ExtraHoverTips getter.";
            return false;
        }
        if (AccessTools.PropertyGetter(typeof(CardModel), "ShouldGlowGoldInternal") == null)
        {
            reason = "Missing CardModel.ShouldGlowGoldInternal getter.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        MethodInfo tipsGetter = AccessTools.PropertyGetter(typeof(ArrowStab), "ExtraHoverTips")!;
        harmony.Patch(tipsGetter, postfix: new HarmonyMethod(typeof(ArrowStabV01130Handler), nameof(AfterGetExtraHoverTips)));

        MethodInfo glowGetter = AccessTools.PropertyGetter(typeof(CardModel), "ShouldGlowGoldInternal")!;
        harmony.Patch(glowGetter, postfix: new HarmonyMethod(typeof(ArrowStabV01130Handler), nameof(AfterShouldGlowGoldInternal)));

        MethodInfo onPlay = AccessTools.Method(typeof(ArrowStab), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!;
        harmony.Patch(onPlay, prefix: new HarmonyMethod(typeof(ArrowStabV01130Handler), nameof(BeforeOnPlay)));
    }

    private static void AfterGetExtraHoverTips(ArrowStab __instance, ref IEnumerable<IHoverTip> __result)
    {
        if (!PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.113.0"))
        {
            return;
        }

        Player? ownerForTip = __instance.IsMutable && __instance.Pile is { IsCombatPile: true } ? __instance.Owner : null;
        __result = new IHoverTip[] { HoverTipFactory.ForArrow(ownerForTip) };
    }

    private static void AfterShouldGlowGoldInternal(CardModel __instance, ref bool __result)
    {
        if (__instance is ArrowStab stab &&
            PreviewOverrideScope.IsVersionActiveFor(stab, _isActive, "0.113.0") &&
            stab.Owner != null)
        {
            __result = ArrowCmd.PlayerHasAnyArrows(stab.Owner);
        }
    }

    private static bool BeforeOnPlay(ArrowStab __instance, PlayerChoiceContext choiceContext, CardPlay cardPlay, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalOnPlay(__instance, choiceContext, cardPlay);
        return false;
    }

    private static async Task RunHistoricalOnPlay(ArrowStab card, PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        ArgumentNullException.ThrowIfNull(cardPlay.Target, "cardPlay.Target");
        await DamageCmd.Attack(card.DynamicVars.Damage.BaseValue)
            .FromCard(card, cardPlay)
            .Targeting(cardPlay.Target)
            .WithHitFx("vfx/vfx_attack_blunt", null, "blunt_attack.mp3")
            .Execute(choiceContext);

        if (ArrowCmd.PlayerHasAnyArrows(card.Owner) && PileType.Hand.GetPile(card.Owner).Cards.Count < CardPile.MaxCardsInHand)
        {
            var prefs = new CardSelectorPrefs(new LocString("cards", "HOLOGRAM.selectionScreenPrompt"), 1);
            CardModel? chosen = (await CardSelectCmd.FromCombatPile(
                choiceContext,
                PileType.Discard.GetPile(card.Owner),
                card.Owner,
                prefs,
                c => c.Tags.Contains(CardTag.Shoot))).FirstOrDefault();

            if (chosen != null)
            {
                await CardPileCmd.Add(chosen, PileType.Hand);
            }
        }
    }
}

/// <summary>
/// v0.114.0 -> v0.113.0: Trick Shot shoots an Arrow for 12(15) damage and overrides
/// GetResultLocationForCardPlay() to return itself to Hand (instead of drawing 2(3) cards).
/// Verified line-for-line against decompiled v0.113.1 TrickShot.cs.
/// </summary>
public sealed class TrickShotV01130Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.TRICK_SHOT@0.113.0";
    public string EntityId => "CARD.TRICK_SHOT";
    public string TargetVersion => "0.113.0";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(TrickShot), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null)
        {
            reason = "Missing TrickShot.OnPlay.";
            return false;
        }
        if (AccessTools.Method(typeof(CardModel), "GetResultLocationForCardPlay", Type.EmptyTypes) == null)
        {
            reason = "Missing CardModel.GetResultLocationForCardPlay.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        MethodInfo onPlay = AccessTools.Method(typeof(TrickShot), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!;
        harmony.Patch(onPlay, prefix: new HarmonyMethod(typeof(TrickShotV01130Handler), nameof(BeforeOnPlay)));

        MethodInfo resultLoc = AccessTools.Method(typeof(CardModel), "GetResultLocationForCardPlay", Type.EmptyTypes)!;
        harmony.Patch(resultLoc, postfix: new HarmonyMethod(typeof(TrickShotV01130Handler), nameof(AfterGetResultLocationForCardPlay)));
    }

    private static void AfterGetResultLocationForCardPlay(CardModel __instance, ref CardLocation __result)
    {
        if (__instance is TrickShot trick &&
            _isActive() &&
            __result.pileType == PileType.Discard &&
            trick.Owner != null &&
            ArrowCmd.PlayerHasAnyArrows(trick.Owner))
        {
            __result.pileType = PileType.Hand;
        }
    }

    private static bool BeforeOnPlay(TrickShot __instance, PlayerChoiceContext choiceContext, CardPlay cardPlay, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalOnPlay(__instance, choiceContext, cardPlay);
        return false;
    }

    private static async Task RunHistoricalOnPlay(TrickShot card, PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        ArgumentNullException.ThrowIfNull(cardPlay.Target, "cardPlay.Target");
        AttackCommand attackCommand = DamageCmd.Attack(card.DynamicVars.Damage.BaseValue)
            .FromArrow()
            .FromCard(card, cardPlay)
            .WithAttackerAnim(Fool.GetShootBowAnimIfApplicable(card.Owner.Character), Fool.GetShootBowDelayIfApplicable(card.Owner.Character))
            .WithAttackerFx(null, "event:/sfx/characters/fool/fool_shot")
            .Targeting(cardPlay.Target)
            .WithHitFx("vfx/vfx_attack_slash");

        await ArrowCmd.ShootArrowAtTarget(cardPlay.Target, card.Owner, attackCommand, choiceContext);
    }
}

/// <summary>
/// v0.114.0 -> v0.113.0: Florescence costs 0, Exhausts itself and ALL your Shoot cards, and creates The Shot(+),
/// while synchronizing The Shot to its v0.113.0 state (1 cost, no Exhaust, 10(13) damage per card Exhausted by Florescence).
/// Verified line-for-line against decompiled v0.113.1 Florescence.cs & TheShot.cs.
/// </summary>
public sealed class FlorescenceV01130Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;
    internal const string ExhaustedCountVar = "CardsExhaustedByFlorescence";

    public string HandlerId => "CARD.FLORESCENCE@0.113.0";
    public string EntityId => "CARD.FLORESCENCE";
    public string TargetVersion => "0.113.0";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(Florescence), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null)
        {
            reason = "Missing Florescence.OnPlay.";
            return false;
        }
        if (AccessTools.PropertyGetter(typeof(Florescence), "ExtraHoverTips") == null)
        {
            reason = "Missing Florescence.ExtraHoverTips getter.";
            return false;
        }
        if (AccessTools.Method(typeof(TheShot), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null ||
            AccessTools.Method(typeof(TheShot), "OnUpgrade", Type.EmptyTypes) == null ||
            AccessTools.PropertyGetter(typeof(TheShot), "CanonicalVars") == null ||
            AccessTools.PropertyGetter(typeof(TheShot), "CanonicalKeywords") == null ||
            AccessTools.PropertyGetter(typeof(TheShot), "ExtraHoverTips") == null ||
            AccessTools.PropertyGetter(typeof(CardModel), "CanonicalEnergyCost") == null)
        {
            reason = "Missing TheShot / CardModel members required for Florescence v0.113.0.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(Florescence), "ExtraHoverTips")!,
            postfix: new HarmonyMethod(typeof(FlorescenceV01130Handler), nameof(AfterFlorescenceHoverTips)));
        harmony.Patch(
            AccessTools.Method(typeof(Florescence), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            prefix: new HarmonyMethod(typeof(FlorescenceV01130Handler), nameof(BeforeFlorescenceOnPlay)));

        // Synchronize derivative token TheShot whenever Florescence v0.113.0 is active
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(CardModel), "CanonicalEnergyCost")!,
            postfix: new HarmonyMethod(typeof(FlorescenceV01130Handler), nameof(AfterCardCanonicalEnergyCost)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(TheShot), "CanonicalKeywords")!,
            postfix: new HarmonyMethod(typeof(FlorescenceV01130Handler), nameof(AfterTheShotKeywords)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(TheShot), "CanonicalVars")!,
            postfix: new HarmonyMethod(typeof(FlorescenceV01130Handler), nameof(AfterTheShotVars)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(TheShot), "ExtraHoverTips")!,
            postfix: new HarmonyMethod(typeof(FlorescenceV01130Handler), nameof(AfterTheShotHoverTips)));
        harmony.Patch(
            AccessTools.Method(typeof(TheShot), "OnUpgrade", Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(FlorescenceV01130Handler), nameof(BeforeTheShotUpgrade)));
        harmony.Patch(
            AccessTools.Method(typeof(TheShot), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            prefix: new HarmonyMethod(typeof(FlorescenceV01130Handler), nameof(BeforeTheShotOnPlay)));
    }

    private static void AfterFlorescenceHoverTips(Florescence __instance, ref IEnumerable<IHoverTip> __result)
    {
        if (!PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.113.0"))
        {
            return;
        }

        __result = new IHoverTip[]
        {
            HoverTipFactory.FromKeyword(CardKeyword.Exhaust),
            HoverTipFactory.FromCard<TheShot>(__instance.IsUpgraded)
        };
    }

    private static bool BeforeFlorescenceOnPlay(Florescence __instance, PlayerChoiceContext choiceContext, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalFlorescenceOnPlay(__instance, choiceContext);
        return false;
    }

    private static async Task RunHistoricalFlorescenceOnPlay(Florescence card, PlayerChoiceContext choiceContext)
    {
        List<CardModel> shootCards = card.Owner.PlayerCombatState!.AllCards
            .Where(c => c.Tags.Contains(CardTag.Shoot) && c.Pile != null && c.Pile.Type != PileType.Exhaust)
            .ToList();

        int count = shootCards.Count;
        foreach (CardModel item in shootCards)
        {
            await CardCmd.Exhaust(choiceContext, item);
        }

        TheShot theShot = card.CombatState!.CreateCard<TheShot>(card.Owner);
        if (card.IsUpgraded)
        {
            CardCmd.Upgrade(theShot);
        }

        theShot.DynamicVars[ExhaustedCountVar].BaseValue += count;
        await CardPileCmd.AddGeneratedCardToCombat(theShot, PileType.Hand, card.Owner);
    }

    private static void AfterCardCanonicalEnergyCost(CardModel __instance, ref int __result)
    {
        if (__instance is TheShot shot &&
            PreviewOverrideScope.IsVersionActiveForEntity(shot, "CARD.FLORESCENCE", _isActive, "0.113.0"))
        {
            __result = 1;
        }
    }

    private static void AfterTheShotKeywords(TheShot __instance, ref IEnumerable<CardKeyword> __result)
    {
        if (PreviewOverrideScope.IsVersionActiveForEntity(__instance, "CARD.FLORESCENCE", _isActive, "0.113.0"))
        {
            __result = Array.Empty<CardKeyword>();
        }
    }

    private static void AfterTheShotVars(TheShot __instance, ref IEnumerable<DynamicVar> __result)
    {
        if (!PreviewOverrideScope.IsVersionActiveForEntity(__instance, "CARD.FLORESCENCE", _isActive, "0.113.0"))
        {
            return;
        }

        __result = new DynamicVar[]
        {
            new CalculationBaseVar(0m),
            new ExtraDamageVar(10m),
            new DynamicVar(ExhaustedCountVar, 0m),
            new CalculatedDamageVar(ValueProp.Move | ValueProp.FromArrow).WithMultiplier(
                (CardModel card, Creature? _) => card.DynamicVars[ExhaustedCountVar].BaseValue)
        };
    }

    private static void AfterTheShotHoverTips(TheShot __instance, ref IEnumerable<IHoverTip> __result)
    {
        if (!PreviewOverrideScope.IsVersionActiveForEntity(__instance, "CARD.FLORESCENCE", _isActive, "0.113.0"))
        {
            return;
        }

        Player? ownerForTip = __instance.IsMutable && __instance.Pile is { IsCombatPile: true } ? __instance.Owner : null;
        __result = new IHoverTip[]
        {
            HoverTipFactory.ForArrow(ownerForTip),
            HoverTipFactory.FromKeyword(CardKeyword.Exhaust),
            HoverTipFactory.FromCard<Florescence>()
        };
    }

    private static bool BeforeTheShotUpgrade(TheShot __instance)
    {
        if (!PreviewOverrideScope.IsVersionActiveForEntity(__instance, "CARD.FLORESCENCE", _isActive, "0.113.0"))
        {
            return true;
        }

        __instance.DynamicVars.ExtraDamage.UpgradeValueBy(3m);
        return false;
    }

    private static bool BeforeTheShotOnPlay(TheShot __instance, PlayerChoiceContext choiceContext, CardPlay cardPlay, ref Task __result)
    {
        if (!PreviewOverrideScope.IsVersionActiveForEntity(__instance, "CARD.FLORESCENCE", _isActive, "0.113.0"))
        {
            return true;
        }

        __result = RunHistoricalTheShotOnPlay(__instance, choiceContext, cardPlay);
        return false;
    }

    private static async Task RunHistoricalTheShotOnPlay(TheShot card, PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        ArgumentNullException.ThrowIfNull(cardPlay.Target, "cardPlay.Target");
        AttackCommand attackCommand = DamageCmd.Attack(card.DynamicVars.CalculatedDamage)
            .FromArrow()
            .FromCard(card, cardPlay)
            .Targeting(cardPlay.Target)
            .WithAttackerAnim(Fool.GetShootBowAnimIfApplicable(card.Owner.Character), Fool.GetShootBowDelayIfApplicable(card.Owner.Character))
            .WithAttackerFx(null, "event:/sfx/characters/fool/fool_shot")
            .WithHitFx("vfx/vfx_attack_slash");

        await ArrowCmd.ShootArrowAtTarget(cardPlay.Target, card.Owner, attackCommand, choiceContext);
    }
}

/// <summary>
/// v0.114.0 -> v0.113.0: Growth Exhausts ALL Sadness in your Hand and grants 4(6) Stretch per card Exhausted
/// instead of gaining Block and transforming 1 Sadness into a copy of Growth.
/// Verified line-for-line against decompiled v0.113.1 Growth.cs.
/// </summary>
public sealed class GrowthV01130Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.GROWTH@0.113.0";
    public string EntityId => "CARD.GROWTH";
    public string TargetVersion => "0.113.0";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(Growth), "GainsBlock") == null ||
            AccessTools.PropertyGetter(typeof(Growth), "ExtraHoverTips") == null ||
            AccessTools.PropertyGetter(typeof(Growth), "CanonicalVars") == null ||
            AccessTools.Method(typeof(Growth), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null ||
            AccessTools.Method(typeof(Growth), "OnUpgrade", Type.EmptyTypes) == null)
        {
            reason = "Missing Growth members required for v0.113.0 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(Growth), "GainsBlock")!,
            postfix: new HarmonyMethod(typeof(GrowthV01130Handler), nameof(AfterGetGainsBlock)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(Growth), "ExtraHoverTips")!,
            postfix: new HarmonyMethod(typeof(GrowthV01130Handler), nameof(AfterGetExtraHoverTips)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(Growth), "CanonicalVars")!,
            postfix: new HarmonyMethod(typeof(GrowthV01130Handler), nameof(AfterGetCanonicalVars)));
        harmony.Patch(
            AccessTools.Method(typeof(Growth), "OnUpgrade", Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(GrowthV01130Handler), nameof(BeforeOnUpgrade)));
        harmony.Patch(
            AccessTools.Method(typeof(Growth), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            prefix: new HarmonyMethod(typeof(GrowthV01130Handler), nameof(BeforeOnPlay)));
    }

    private static void AfterGetGainsBlock(Growth __instance, ref bool __result)
    {
        if (PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.113.0"))
        {
            __result = false;
        }
    }

    private static void AfterGetExtraHoverTips(Growth __instance, ref IEnumerable<IHoverTip> __result)
    {
        if (!PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.113.0"))
        {
            return;
        }

        __result = new IHoverTip[]
        {
            HoverTipFactory.FromCard<Sadness>(),
            HoverTipFactory.FromKeyword(CardKeyword.Exhaust),
            HoverTipFactory.FromPower<StretchPower>()
        };
    }

    private static void AfterGetCanonicalVars(Growth __instance, ref IEnumerable<DynamicVar> __result)
    {
        if (!PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.113.0"))
        {
            return;
        }

        __result = new DynamicVar[]
        {
            new CalculationBaseVar(0m),
            new CalculationExtraVar(4m),
            new CalculatedVar("CalculatedStretch").WithMultiplier(
                (CardModel card, Creature? _) => card.Owner != null
                    ? PileType.Hand.GetPile(card.Owner).Cards.Count(c => c is Sadness)
                    : 0)
        };
    }

    private static bool BeforeOnUpgrade(Growth __instance)
    {
        if (!PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.113.0"))
        {
            return true;
        }

        __instance.DynamicVars.CalculationExtra.UpgradeValueBy(2m);
        return false;
    }

    private static bool BeforeOnPlay(Growth __instance, PlayerChoiceContext choiceContext, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalOnPlay(__instance, choiceContext);
        return false;
    }

    private static async Task RunHistoricalOnPlay(Growth card, PlayerChoiceContext choiceContext)
    {
        List<CardModel> sadnessCards = PileType.Hand.GetPile(card.Owner).Cards.Where(c => c is Sadness).ToList();
        int cardCount = sadnessCards.Count;
        foreach (CardModel item in sadnessCards)
        {
            await CardCmd.Exhaust(choiceContext, item);
        }

        await PowerCmd.Apply<StretchPower>(
            choiceContext,
            card.Owner.Creature,
            card.DynamicVars.CalculationExtra.BaseValue * cardCount,
            card.Owner.Creature,
            card);
    }
}

/// <summary>
/// v0.114.0 -> v0.113.0: Recall costs 1(0) without Exhaust/Retain (via DataCardPatcher),
/// dislodges Impaled arrows, and puts a card from Discard Pile on top of Draw Pile.
/// Verified line-for-line against decompiled v0.113.1 Recall.cs.
/// </summary>
public sealed class RecallV01130Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.RECALL@0.113.0";
    public string EntityId => "CARD.RECALL";
    public string TargetVersion => "0.113.0";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(Recall), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null)
        {
            reason = "Missing Recall.OnPlay.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        MethodInfo onPlay = AccessTools.Method(typeof(Recall), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!;
        harmony.Patch(onPlay, prefix: new HarmonyMethod(typeof(RecallV01130Handler), nameof(BeforeOnPlay)));
    }

    private static bool BeforeOnPlay(Recall __instance, PlayerChoiceContext choiceContext, CardPlay cardPlay, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalOnPlay(__instance, choiceContext, cardPlay);
        return false;
    }

    private static async Task RunHistoricalOnPlay(Recall card, PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        ArgumentNullException.ThrowIfNull(cardPlay.Target, "cardPlay.Target");
        if (ArrowCmd.CreatureIsImpaledByPlayersArrow(cardPlay.Target, card.Owner))
        {
            while (ArrowCmd.CreatureIsImpaledByPlayersArrow(cardPlay.Target, card.Owner))
            {
                await ArrowCmd.DislodgeArrow(cardPlay.Target, cardPlay.Player, choiceContext, card);
            }

            var prefs = new CardSelectorPrefs(new LocString("cards", "WAH_KI.selectionScreenPrompt"), 1);
            CardModel? chosen = (await CardSelectCmd.FromCombatPile(
                choiceContext,
                PileType.Discard.GetPile(card.Owner),
                card.Owner,
                prefs)).FirstOrDefault();

            if (chosen != null)
            {
                await CardPileCmd.Add(chosen, PileType.Draw, CardPilePosition.Top);
            }
        }
    }
}

/// <summary>
/// v0.114.0 -> v0.113.0: Tune costs 2(1) and at end of turn, if you have a Ki Melody,
/// makes your next card played cost 0 Energy (faithfully replicating removed FreeCardPower via TunePower).
/// Verified line-for-line against decompiled v0.113.1 Tune.cs, TunePower.cs, and FreeCardPower.cs.
/// </summary>
public sealed class TuneV01130Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;
    private static readonly MethodInfo? PowerFlashMethod = AccessTools.Method(typeof(PowerModel), "Flash", Type.EmptyTypes);

    public string HandlerId => "CARD.TUNE@0.113.0";
    public string EntityId => "CARD.TUNE";
    public string TargetVersion => "0.113.0";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(Tune), "CanonicalVars") == null ||
            AccessTools.PropertyGetter(typeof(Tune), "ExtraHoverTips") == null ||
            AccessTools.Method(typeof(Tune), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null ||
            AccessTools.Method(typeof(TunePower), nameof(TunePower.AfterCardPlayed), new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null ||
            AccessTools.Method(typeof(AbstractModel), nameof(AbstractModel.AfterSideTurnEnd), new[] { typeof(PlayerChoiceContext), typeof(CombatSide), typeof(IEnumerable<Creature>) }) == null ||
            PowerFlashMethod == null)
        {
            reason = "Missing Tune / TunePower / AbstractModel hooks required for v0.113.0 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(Tune), "CanonicalVars")!,
            postfix: new HarmonyMethod(typeof(TuneV01130Handler), nameof(AfterGetCanonicalVars)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(Tune), "ExtraHoverTips")!,
            postfix: new HarmonyMethod(typeof(TuneV01130Handler), nameof(AfterGetExtraHoverTips)));
        harmony.Patch(
            AccessTools.Method(typeof(Tune), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            prefix: new HarmonyMethod(typeof(TuneV01130Handler), nameof(BeforeTuneOnPlay)));

        harmony.Patch(
            AccessTools.Method(typeof(TunePower), nameof(TunePower.AfterCardPlayed), new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            prefix: new HarmonyMethod(typeof(TuneV01130Handler), nameof(BeforeTunePowerAfterCardPlayed)));
        harmony.Patch(
            AccessTools.Method(typeof(AbstractModel), nameof(AbstractModel.AfterSideTurnEnd), new[] { typeof(PlayerChoiceContext), typeof(CombatSide), typeof(IEnumerable<Creature>) })!,
            prefix: new HarmonyMethod(typeof(TuneV01130Handler), nameof(BeforeAfterSideTurnEnd)));
        StmLegacyFreeCardPower.InstallPresentation(harmony);
    }

    private static void AfterGetCanonicalVars(Tune __instance, ref IEnumerable<DynamicVar> __result)
    {
        if (PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.113.0"))
        {
            __result = new DynamicVar[] { new EnergyVar(1) };
        }
    }

    private static void AfterGetExtraHoverTips(Tune __instance, ref IEnumerable<IHoverTip> __result)
    {
        if (!PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.113.0"))
        {
            return;
        }

        __result = new IHoverTip[]
        {
            HoverTipFactory.Static(StaticHoverTip.KiMelody),
            HoverTipFactory.ForEnergy(__instance)
        };
    }

    private static bool BeforeTuneOnPlay(Tune __instance, PlayerChoiceContext choiceContext, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalTuneOnPlay(__instance, choiceContext);
        return false;
    }

    private static async Task RunHistoricalTuneOnPlay(Tune card, PlayerChoiceContext choiceContext)
    {
        await CreatureCmd.TriggerAnim(card.Owner.Creature, "PowerUp", card.Owner.Character.PowerUpAnimDelay);
        await PowerCmd.Apply<TunePower>(choiceContext, card.Owner.Creature, card.DynamicVars.Energy.BaseValue, card.Owner.Creature, card);
    }

    private static bool BeforeTunePowerAfterCardPlayed(ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        // Disable v0.114.0 random hand upgrade trigger when rolled back to v0.113.0
        __result = Task.CompletedTask;
        return false;
    }

    private static bool BeforeAfterSideTurnEnd(AbstractModel __instance, PlayerChoiceContext choiceContext, CombatSide side, ref Task __result)
    {
        if (__instance is not TunePower tune || !_isActive()) return true;
        if (side == CombatSide.Enemy || tune.Owner.Player == null || !MelodyCmd.PlayedKiThisTurn(tune.Owner.Player))
        {
            __result = Task.CompletedTask;
            return false;
        }
        PowerFlashMethod!.Invoke(tune, null);
        __result = PowerCmd.Apply<StmLegacyFreeCardPower>(choiceContext, tune.Owner, tune.Amount, tune.Owner, null);
        return false;
    }
}

/// <summary>
/// v0.114.0 -> v0.113.0: Wah Ki deals 2(4) damage twice and grants +1 Energy & +1 Draw next turn
/// instead of dealing 3(4) twice and putting a card from Discard on top of Draw Pile.
/// Verified line-for-line against decompiled v0.113.1 WahKi.cs.
/// </summary>
public sealed class WahKiV01130Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "CARD.WAH_KI@0.113.0";
    public string EntityId => "CARD.WAH_KI";
    public string TargetVersion => "0.113.0";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(WahKi), "CanonicalVars") == null ||
            AccessTools.PropertyGetter(typeof(CardModel), "ExtraHoverTips") == null ||
            AccessTools.Method(typeof(WahKi), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null)
        {
            reason = "Missing WahKi members required for v0.113.0 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(WahKi), "CanonicalVars")!,
            postfix: new HarmonyMethod(typeof(WahKiV01130Handler), nameof(AfterGetCanonicalVars)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(CardModel), "ExtraHoverTips")!,
            postfix: new HarmonyMethod(typeof(WahKiV01130Handler), nameof(AfterCardExtraHoverTips)));
        harmony.Patch(
            AccessTools.Method(typeof(WahKi), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            prefix: new HarmonyMethod(typeof(WahKiV01130Handler), nameof(BeforeOnPlay)));
    }

    private static void AfterGetCanonicalVars(WahKi __instance, ref IEnumerable<DynamicVar> __result)
    {
        if (!PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.113.0"))
        {
            return;
        }

        __result = new DynamicVar[]
        {
            new DamageVar(2m, ValueProp.Move),
            new HitCountVar(2),
            new CardsVar(1),
            new EnergyVar(1)
        };
    }

    private static void AfterCardExtraHoverTips(CardModel __instance, ref IEnumerable<IHoverTip> __result)
    {
        if (__instance is WahKi wahKi && PreviewOverrideScope.IsVersionActiveFor(wahKi, _isActive, "0.113.0"))
        {
            __result = new IHoverTip[] { HoverTipFactory.ForEnergy(wahKi) };
        }
    }

    private static bool BeforeOnPlay(WahKi __instance, PlayerChoiceContext choiceContext, CardPlay cardPlay, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalOnPlay(__instance, choiceContext, cardPlay);
        return false;
    }

    private static async Task RunHistoricalOnPlay(WahKi card, PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        ArgumentNullException.ThrowIfNull(cardPlay.Target, "cardPlay.Target");
        await MelodyCmd.PlayMelodyVfx(card.Owner.Creature, CardTag.Wah);
        await MelodyCmd.PlayMelodyVfx(card.Owner.Creature, CardTag.Ki);
        await DamageCmd.Attack(card.DynamicVars.Damage.BaseValue)
            .Targeting(cardPlay.Target)
            .WithHitCount(card.DynamicVars.HitCount.IntValue)
            .FromCard(card, cardPlay)
            .WithHitFx("vfx/vfx_attack_blunt")
            .Execute(choiceContext);
        await PowerCmd.Apply<EnergyNextTurnPower>(choiceContext, card.Owner.Creature, card.DynamicVars.Energy.BaseValue, card.Owner.Creature, card);
        await PowerCmd.Apply<DrawCardsNextTurnPower>(choiceContext, card.Owner.Creature, card.DynamicVars.Cards.BaseValue, card.Owner.Creature, card);
    }
}
