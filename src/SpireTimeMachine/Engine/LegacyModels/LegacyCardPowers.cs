using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.ValueProps;

namespace SpireTimeMachine.Engine.LegacyModels;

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
