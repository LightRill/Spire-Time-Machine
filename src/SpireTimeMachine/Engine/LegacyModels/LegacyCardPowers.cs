using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.ValueProps;

namespace SpireTimeMachine.Engine.LegacyModels;

public sealed class StmLegacyBladeOfInkPower : PowerModel
{
    public override PowerType Type => PowerType.Buff;
    public override PowerStackType StackType => PowerStackType.Counter;
    protected override IEnumerable<IHoverTip> ExtraHoverTips => [HoverTipFactory.FromPower<StrengthPower>()];
    protected override IEnumerable<DynamicVar> CanonicalVars => [new DynamicVar("StrengthApplied", 0m)];

    public override async Task AfterCardPlayed(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        if (cardPlay.Card.Owner != Owner.Player || cardPlay.Card.Type != CardType.Attack) return;
        Flash();
        await PowerCmd.Apply<StrengthPower>(choiceContext, Owner, Amount, Owner, null, silent: true);
        DynamicVars["StrengthApplied"].BaseValue += Amount;
        InvokeDisplayAmountChanged();
    }

    public override async Task AfterSideTurnEnd(PlayerChoiceContext choiceContext, CombatSide side, IEnumerable<Creature> participants)
    {
        if (!participants.Contains(Owner)) return;
        await PowerCmd.Apply<StrengthPower>(choiceContext, Owner, -DynamicVars["StrengthApplied"].BaseValue, Owner, null, silent: true);
        await PowerCmd.Remove(this);
    }
}

public sealed class StmLegacyDrumOfBattlePower : PowerModel
{
    public override PowerType Type => PowerType.Buff;
    public override PowerStackType StackType => PowerStackType.Counter;
    protected override IEnumerable<IHoverTip> ExtraHoverTips => [HoverTipFactory.FromKeyword(CardKeyword.Exhaust)];

    public override async Task BeforeHandDrawLate(Player player, PlayerChoiceContext choiceContext, ICombatState combatState)
    {
        if (player.Creature != Owner) return;
        Flash();
        CardPile drawPile = PileType.Draw.GetPile(player);
        for (int i = 0; i < Amount; i++)
        {
            await CardPileCmd.ShuffleIfNecessary(choiceContext, player);
            if (drawPile.Cards.FirstOrDefault() is { } top)
                await CardCmd.Exhaust(choiceContext, top);
        }
    }
}

public sealed class StmLegacyOutbreakPower : PowerModel
{
    private const int Threshold = 3;
    private sealed class Data { public int TimesPoisoned; }
    public override PowerType Type => PowerType.Buff;
    public override PowerStackType StackType => PowerStackType.Counter;
    protected override IEnumerable<DynamicVar> CanonicalVars => [new RepeatVar(Threshold)];
    protected override IEnumerable<IHoverTip> ExtraHoverTips => [HoverTipFactory.FromPower<PoisonPower>()];
    protected override object InitInternalData() => new Data();
    public override int DisplayAmount => GetInternalData<Data>().TimesPoisoned;

    public override async Task AfterPowerAmountChanged(PlayerChoiceContext choiceContext, PowerModel power, decimal amount, Creature? applier, CardModel? cardSource)
    {
        if (applier != Owner || amount <= 0m || power is not PoisonPower) return;
        var data = GetInternalData<Data>();
        data.TimesPoisoned++;
        if (data.TimesPoisoned >= Threshold)
        {
            InvokeDisplayAmountChanged();
            Flash();
            await CreatureCmd.Damage(choiceContext, CombatState.HittableEnemies, Amount, ValueProp.Unpowered, Owner);
            data.TimesPoisoned %= Threshold;
        }
        InvokeDisplayAmountChanged();
    }
}

internal static class HistoricalCardPowerPresentation
{
    private const string IconRoot = "res://SpireTimeMachine/assets/legacy/powers/";
    private const string MissingPackedIcon = "res://images/atlases/power_atlas.sprites/missing_power.tres";

    internal static void Install(Harmony harmony)
    {
        var icon = new HarmonyMethod(typeof(HistoricalCardPowerPresentation), nameof(BeforeIcon));
        harmony.Patch(AccessTools.PropertyGetter(typeof(PowerModel), nameof(PowerModel.Icon)), prefix: icon);
        harmony.Patch(AccessTools.PropertyGetter(typeof(PowerModel), nameof(PowerModel.BigIcon)), prefix: icon);
        harmony.Patch(AccessTools.PropertyGetter(typeof(PowerModel), nameof(PowerModel.PackedIconPath)),
            postfix: new HarmonyMethod(typeof(HistoricalCardPowerPresentation), nameof(AfterPackedIconPath)));

        // Official 0.99.1 power text.
        LocOverlayPatcher.RegisterCustomEntry("powers", "STM_LEGACY_BLADE_OF_INK_POWER.title",
            "墨之刃",
            "Blade of Ink");
        LocOverlayPatcher.RegisterCustomEntry("powers", "STM_LEGACY_BLADE_OF_INK_POWER.description",
            "每当你在本回合打出一张攻击牌时，本回合获得[blue]2[/blue]点[gold]力量[/gold]。",
            "Whenever you play an Attack this turn, gain [blue]2[/blue] [gold]Strength[/gold] this turn.");
        LocOverlayPatcher.RegisterCustomEntry("powers", "STM_LEGACY_BLADE_OF_INK_POWER.smartDescription",
            "每当你在本回合打出一张攻击牌时，本回合获得[blue]{Amount}[/blue]点[gold]力量[/gold]。",
            "Whenever you play an Attack this turn, gain [blue]{Amount}[/blue] [gold]Strength[/gold] this turn.");

        // Official 0.103.2 power text.
        LocOverlayPatcher.RegisterCustomEntry("powers", "STM_LEGACY_DRUM_OF_BATTLE_POWER.title",
            "战鼓",
            "Drum of Battle");
        LocOverlayPatcher.RegisterCustomEntry("powers", "STM_LEGACY_DRUM_OF_BATTLE_POWER.description",
            "在你的回合开始时，[gold]消耗[/gold]你[gold]抽牌堆[/gold]顶部的[blue]{Amount}[/blue]张牌。",
            "At the start of your turn, [gold]Exhaust[/gold] the top {Amount:plural:card|[blue]{}[/blue] cards} of your [gold]Draw Pile[/gold].");
        LocOverlayPatcher.RegisterCustomEntry("powers", "STM_LEGACY_DRUM_OF_BATTLE_POWER.smartDescription",
            "在你的回合开始时，[gold]消耗[/gold]你[gold]抽牌堆[/gold]顶部的[blue]{Amount}[/blue]张牌。",
            "At the start of your turn, [gold]Exhaust[/gold] the top {Amount:plural:card|[blue]{}[/blue] cards} of your [gold]Draw Pile[/gold].");

        // Official 0.107.1 power text.
        LocOverlayPatcher.RegisterCustomEntry("powers", "STM_LEGACY_OUTBREAK_POWER.title",
            "毒性爆发",
            "Outbreak");
        LocOverlayPatcher.RegisterCustomEntry("powers", "STM_LEGACY_OUTBREAK_POWER.description",
            "你每给予[gold]中毒[/gold][blue]10[/blue]次时，对所有敌人造成伤害。",
            "Every [blue]10[/blue] times you apply [gold]Poison[/gold], deal damage to ALL enemies.");
        LocOverlayPatcher.RegisterCustomEntry("powers", "STM_LEGACY_OUTBREAK_POWER.smartDescription",
            "你每给予[gold]中毒[/gold][blue]{Repeat}[/blue]次时，对所有敌人造成[blue]{Amount}[/blue]点伤害。",
            "Every [blue]{Repeat}[/blue] times you apply [gold]Poison[/gold], deal [blue]{Amount}[/blue] damage to ALL enemies.");
    }

    private static string? IconResource(PowerModel power) => power switch
    {
        StmLegacyBladeOfInkPower => IconRoot + "blade_of_ink_power.png",
        StmLegacyDrumOfBattlePower => IconRoot + "drum_of_battle_power.png",
        StmLegacyOutbreakPower => IconRoot + "outbreak_power.png",
        _ => null
    };

    private static bool BeforeIcon(PowerModel __instance, ref Texture2D __result)
    {
        if (IconResource(__instance) is not { } path || CardPortraitOverlay.TryLoadTexture(path) is not { } texture) return true;
        __result = texture;
        return false;
    }

    private static void AfterPackedIconPath(PowerModel __instance, ref string __result)
    {
        // Raw historical PNGs are loaded by the Icon hooks. Game preloading also needs a valid atlas
        // path for those models, including the invisible door revival state.
        if (__instance is StmLegacyBladeOfInkPower or StmLegacyDrumOfBattlePower or StmLegacyOutbreakPower or
            StmLegacyGrapplePower or StmHungerPower or StmScrutinyPower or StmGraspPower or StmDoorRevivalPower)
            __result = MissingPackedIcon;
    }
}

public sealed class StmLegacyGrapplePower : PowerModel
{
    private const string IconResource = "res://SpireTimeMachine/assets/legacy/powers/grapple_power.png";
    public override PowerType Type => PowerType.Debuff;
    public override PowerStackType StackType => PowerStackType.Counter;
    // In v0.99.1 IsInstanced created one power per application, including two from the same player.
    public override PowerInstanceType InstanceType => PowerInstanceType.Instanced;

    public override async Task AfterBlockGained(Creature creature, decimal amount, ValueProp props, CardModel? cardSource)
    {
        if (amount <= 0 || creature != Applier) return;
        Flash();
        await CreatureCmd.Damage(new ThrowingPlayerChoiceContext(), Owner, Amount, ValueProp.Unpowered, Owner);
    }

    public override Task AfterSideTurnEnd(PlayerChoiceContext choiceContext, CombatSide side, IEnumerable<Creature> participants)
        => PowerCmd.Remove(this);

    internal static void InstallPresentation(Harmony harmony)
    {
        var icon = new HarmonyMethod(typeof(StmLegacyGrapplePower), nameof(BeforeIcon));
        harmony.Patch(AccessTools.PropertyGetter(typeof(PowerModel), nameof(Icon)), prefix: icon);
        harmony.Patch(AccessTools.PropertyGetter(typeof(PowerModel), nameof(BigIcon)), prefix: icon);
        const string prefix = "STM_LEGACY_GRAPPLE_POWER.";
        LocOverlayPatcher.RegisterCustomEntry("powers", prefix + "title", "擒拿", "Grapple");
        LocOverlayPatcher.RegisterCustomEntry("powers", prefix + "description",
            "本回合，每当你获得[gold]格挡[/gold]时，对该敌人造成[blue]5[/blue]点伤害。",
            "Whenever you gain [gold]Block[/gold] this turn, deal [blue]5[/blue] damage to the enemy.");
        LocOverlayPatcher.RegisterCustomEntry("powers", prefix + "smartDescription",
            "本回合，每当你获得[gold]格挡[/gold]时，对[gold]{OwnerName}[/gold]造成[blue]{Amount}[/blue]点伤害。",
            "Whenever you gain [gold]Block[/gold] this turn, deal [blue]{Amount}[/blue] damage to [gold]{OwnerName}[/gold].");
        LocOverlayPatcher.RegisterCustomEntry("powers", prefix + "remoteDescription",
            "本回合，每当[gold]{ApplierName}[/gold]获得[gold]格挡[/gold]时，[gold]{ApplierName}[/gold]对[gold]{OwnerName}[/gold]造成[blue]{Amount}[/blue]点伤害。",
            "Whenever [gold]{ApplierName}[/gold] gains [gold]Block[/gold] this turn, they deal [blue]{Amount}[/blue] damage to [gold]{OwnerName}[/gold].");
    }

    private static bool BeforeIcon(PowerModel __instance, ref Texture2D __result)
    {
        if (__instance is not StmLegacyGrapplePower || CardPortraitOverlay.TryLoadTexture(IconResource) is not { } texture) return true;
        __result = texture;
        return false;
    }
}

public sealed class StmLegacyFreeCardPower : PowerModel
{
    public override PowerType Type => PowerType.Buff;
    public override PowerStackType StackType => PowerStackType.Counter;

    private bool AppliesTo(CardModel card) => card.Owner.Creature == Owner && card.Pile?.Type is PileType.Hand or PileType.Play;

    public override bool TryModifyEnergyCostInCombatLate(CardModel card, decimal originalCost, out decimal modifiedCost)
    {
        bool applies = AppliesTo(card);
        modifiedCost = applies ? 0 : originalCost;
        return applies;
    }

    public override Task BeforeCardPlayed(CardPlay cardPlay) =>
        AppliesTo(cardPlay.Card) ? PowerCmd.Decrement(this) : Task.CompletedTask;

    internal static void InstallPresentation(Harmony harmony)
    {
        // v0.113.1 shipped neither a free_card_power atlas entry nor a large PNG. The large
        // icon already falls back to missing_power.png. Select the matching atlas entry for HUDs.
        harmony.Patch(AccessTools.PropertyGetter(typeof(PowerModel), nameof(PackedIconPath)),
            postfix: new HarmonyMethod(typeof(StmLegacyFreeCardPower), nameof(AfterIconPath)));
        const string prefix = "STM_LEGACY_FREE_CARD_POWER.";
        LocOverlayPatcher.RegisterCustomEntry("powers", prefix + "title", "免费出牌", "Free Card");
        LocOverlayPatcher.RegisterCustomEntry("powers", prefix + "description",
            "你打出的下一张牌{energyPrefix:energyIcons(1)}耗能为[blue]0[/blue]。",
            "The next card you play costs [blue]0[/blue] {energyPrefix:energyIcons(1)}.");
        LocOverlayPatcher.RegisterCustomEntry("powers", prefix + "smartDescription",
            "你打出的下{Amount:choose(1):一张牌|[blue]{}[/blue]张牌}{energyPrefix:energyIcons(1)}耗能为[blue]0[/blue]。",
            "The next {Amount:plural:card|[blue]{}[/blue] cards} you play {Amount:plural:costs|cost} [blue]0[/blue] {energyPrefix:energyIcons(1)}.");
    }

    private static void AfterIconPath(PowerModel __instance, ref string __result)
    {
        if (__instance is StmLegacyFreeCardPower) __result = "res://images/atlases/power_atlas.sprites/missing_power.tres";
    }
}
