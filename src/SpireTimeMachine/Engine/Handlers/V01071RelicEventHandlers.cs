using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Enchantments;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.ValueProps;

namespace SpireTimeMachine.Engine.Handlers;

/// <summary>
/// v0.107.1 -> v0.103.2: Pumpkin Candle grants +1 Max Energy throughout the Act in which it was obtained
/// and extinguishes at the start of Act 3 (no 5-combat counter, no Rest Site Kindle option).
/// Encodes ActiveAct in saved KindleCount (1000 + actIndex) so save/load persists cleanly.
/// Verified line-for-line against decompiled v0.103.2 PumpkinCandle.cs.
/// </summary>
public sealed class PumpkinCandleV01032Handler : IBalanceRollbackHandler
{
    private const int SavedActOffset = 1000;
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "RELIC.PUMPKIN_CANDLE@0.103.2";
    public string EntityId => "RELIC.PUMPKIN_CANDLE";
    public string TargetVersion => "0.103.2";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(PumpkinCandle), nameof(PumpkinCandle.ShowCounter)) == null ||
            AccessTools.PropertyGetter(typeof(RelicModel), nameof(RelicModel.HasUponPickupEffect)) == null ||
            AccessTools.PropertyGetter(typeof(PumpkinCandle), "CanonicalVars") == null ||
            AccessTools.Method(typeof(PumpkinCandle), nameof(PumpkinCandle.AfterObtained), Type.EmptyTypes) == null ||
            AccessTools.Method(typeof(PumpkinCandle), nameof(PumpkinCandle.ModifyMaxEnergy), new[] { typeof(Player), typeof(decimal) }) == null ||
            AccessTools.Method(typeof(PumpkinCandle), nameof(PumpkinCandle.AfterCombatEnd), new[] { typeof(CombatRoom) }) == null ||
            AccessTools.Method(typeof(PumpkinCandle), nameof(PumpkinCandle.TryModifyRestSiteOptions), new[] { typeof(Player), typeof(ICollection<RestSiteOption>) }) == null ||
            AccessTools.Method(typeof(AbstractModel), nameof(AbstractModel.AfterRoomEntered), new[] { typeof(AbstractRoom) }) == null)
        {
            reason = "Missing PumpkinCandle / RelicModel / AbstractModel members for v0.103.2 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(PumpkinCandle), nameof(PumpkinCandle.ShowCounter))!,
            postfix: new HarmonyMethod(typeof(PumpkinCandleV01032Handler), nameof(AfterShowCounter)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(RelicModel), nameof(RelicModel.HasUponPickupEffect))!,
            postfix: new HarmonyMethod(typeof(PumpkinCandleV01032Handler), nameof(AfterHasUponPickupEffect)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(PumpkinCandle), "CanonicalVars")!,
            postfix: new HarmonyMethod(typeof(PumpkinCandleV01032Handler), nameof(AfterCanonicalVars)));
        harmony.Patch(
            AccessTools.Method(typeof(PumpkinCandle), nameof(PumpkinCandle.AfterObtained), Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(PumpkinCandleV01032Handler), nameof(BeforeAfterObtained)));
        harmony.Patch(
            AccessTools.Method(typeof(PumpkinCandle), nameof(PumpkinCandle.ModifyMaxEnergy), new[] { typeof(Player), typeof(decimal) })!,
            prefix: new HarmonyMethod(typeof(PumpkinCandleV01032Handler), nameof(BeforeModifyMaxEnergy)));
        harmony.Patch(
            AccessTools.Method(typeof(PumpkinCandle), nameof(PumpkinCandle.AfterCombatEnd), new[] { typeof(CombatRoom) })!,
            prefix: new HarmonyMethod(typeof(PumpkinCandleV01032Handler), nameof(BeforeAfterCombatEnd)));
        harmony.Patch(
            AccessTools.Method(typeof(PumpkinCandle), nameof(PumpkinCandle.TryModifyRestSiteOptions), new[] { typeof(Player), typeof(ICollection<RestSiteOption>) })!,
            prefix: new HarmonyMethod(typeof(PumpkinCandleV01032Handler), nameof(BeforeTryModifyRestSiteOptions)));
        harmony.Patch(
            AccessTools.Method(typeof(AbstractModel), nameof(AbstractModel.AfterRoomEntered), new[] { typeof(AbstractRoom) })!,
            prefix: new HarmonyMethod(typeof(PumpkinCandleV01032Handler), nameof(BeforeAbstractAfterRoomEntered)));
    }

    private static int GetActiveActIndex(PumpkinCandle relic)
        => relic.KindleCount >= SavedActOffset ? relic.KindleCount - SavedActOffset : 1;

    private static void AfterShowCounter(PumpkinCandle __instance, ref bool __result)
    {
        if (PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.103.2"))
        {
            __result = false;
        }
    }

    private static void AfterHasUponPickupEffect(RelicModel __instance, ref bool __result)
    {
        if (__instance is PumpkinCandle relic && PreviewOverrideScope.IsVersionActiveFor(relic, _isActive, "0.103.2"))
        {
            __result = true;
        }
    }

    private static void AfterCanonicalVars(PumpkinCandle __instance, ref IEnumerable<DynamicVar> __result)
    {
        if (PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.103.2"))
        {
            __result = new DynamicVar[] { new EnergyVar(1) };
        }
    }

    private static bool BeforeAfterObtained(PumpkinCandle __instance, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __instance.KindleCount = SavedActOffset + __instance.Owner.RunState.CurrentActIndex;
        __instance.Status = RelicStatus.Normal;
        __result = Task.CompletedTask;
        return false;
    }

    private static bool BeforeModifyMaxEnergy(PumpkinCandle __instance, Player player, decimal amount, ref decimal __result)
    {
        if (!_isActive())
        {
            return true;
        }

        if (player != __instance.Owner || GetActiveActIndex(__instance) != __instance.Owner.RunState.CurrentActIndex)
        {
            __result = amount;
            return false;
        }

        __result = amount + __instance.DynamicVars.Energy.IntValue;
        return false;
    }

    private static bool BeforeAfterCombatEnd(ref Task __result)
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

    private static bool BeforeAbstractAfterRoomEntered(AbstractModel __instance, ref Task __result)
    {
        if (__instance is not PumpkinCandle relic || !_isActive() || relic.Owner == null)
        {
            return true;
        }

        relic.Status = GetActiveActIndex(relic) != relic.Owner.RunState.CurrentActIndex
            ? RelicStatus.Disabled
            : RelicStatus.Normal;
        __result = Task.CompletedTask;
        return false;
    }
}

/// <summary>
/// v0.107.1 -> v0.103.2: Booming Conch only draws 2 additional cards on Turn 1 of Elite combats
/// (does not grant +1 Energy).
/// Verified line-for-line against decompiled v0.103.2 BoomingConch.cs.
/// </summary>
public sealed class BoomingConchV01032Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "RELIC.BOOMING_CONCH@0.103.2";
    public string EntityId => "RELIC.BOOMING_CONCH";
    public string TargetVersion => "0.103.2";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(BoomingConch), "CanonicalVars") == null ||
            AccessTools.PropertyGetter(typeof(BoomingConch), "ExtraHoverTips") == null ||
            AccessTools.Method(typeof(BoomingConch), nameof(BoomingConch.AfterSideTurnStart), new[] { typeof(CombatSide), typeof(IReadOnlyList<Creature>), typeof(ICombatState) }) == null)
        {
            reason = "Missing BoomingConch members for v0.103.2 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(BoomingConch), "CanonicalVars")!,
            postfix: new HarmonyMethod(typeof(BoomingConchV01032Handler), nameof(AfterCanonicalVars)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(BoomingConch), "ExtraHoverTips")!,
            prefix: new HarmonyMethod(typeof(BoomingConchV01032Handler), nameof(BeforeExtraHoverTips)));
        harmony.Patch(
            AccessTools.Method(typeof(BoomingConch), nameof(BoomingConch.AfterSideTurnStart), new[] { typeof(CombatSide), typeof(IReadOnlyList<Creature>), typeof(ICombatState) })!,
            prefix: new HarmonyMethod(typeof(BoomingConchV01032Handler), nameof(BeforeAfterSideTurnStart)));
    }

    private static void AfterCanonicalVars(BoomingConch __instance, ref IEnumerable<DynamicVar> __result)
    {
        if (PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.103.2"))
        {
            __result = new DynamicVar[] { new CardsVar(2) };
        }
    }

    private static bool BeforeExtraHoverTips(BoomingConch __instance, ref IEnumerable<IHoverTip> __result)
    {
        if (!PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.103.2"))
        {
            return true;
        }

        __result = Array.Empty<IHoverTip>();
        return false;
    }

    private static bool BeforeAfterSideTurnStart(ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = Task.CompletedTask;
        return false;
    }
}

/// <summary>
/// v0.107.1 -> v0.103.2: Nutritious Soup's Tezcatara's Ember enchantment only sets cost to 0
/// and adds Eternal (does not grant +3 additional damage).
/// Verified line-for-line against decompiled v0.103.2 TezcatarasEmber.cs.
/// </summary>
public sealed class NutritiousSoupV01032Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "RELIC.NUTRITIOUS_SOUP@0.103.2";
    public string EntityId => "RELIC.NUTRITIOUS_SOUP";
    public string TargetVersion => "0.103.2";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(TezcatarasEmber), "CanonicalVars") == null ||
            AccessTools.Method(typeof(TezcatarasEmber), nameof(TezcatarasEmber.EnchantDamageAdditive), new[] { typeof(decimal), typeof(ValueProp) }) == null)
        {
            reason = "Missing TezcatarasEmber members for NutritiousSoup v0.103.2 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(TezcatarasEmber), "CanonicalVars")!,
            postfix: new HarmonyMethod(typeof(NutritiousSoupV01032Handler), nameof(AfterCanonicalVars)));
        harmony.Patch(
            AccessTools.Method(typeof(TezcatarasEmber), nameof(TezcatarasEmber.EnchantDamageAdditive), new[] { typeof(decimal), typeof(ValueProp) })!,
            prefix: new HarmonyMethod(typeof(NutritiousSoupV01032Handler), nameof(BeforeEnchantDamageAdditive)));
    }

    private static void AfterCanonicalVars(TezcatarasEmber __instance, ref IEnumerable<DynamicVar> __result)
    {
        if (PreviewOverrideScope.IsVersionActiveForEntity(__instance, "RELIC.NUTRITIOUS_SOUP", _isActive, "0.103.2"))
        {
            __result = Array.Empty<DynamicVar>();
        }
    }

    private static bool BeforeEnchantDamageAdditive(TezcatarasEmber __instance, ref decimal __result)
    {
        if (!PreviewOverrideScope.IsVersionActiveForEntity(__instance, "RELIC.NUTRITIOUS_SOUP", _isActive, "0.103.2"))
        {
            return true;
        }

        __result = 0m;
        return false;
    }
}

/// <summary>
/// v0.107.1 -> v0.103.2: Scroll Boxes lives in Neow's Cursed pool and loses all Gold on pickup
/// before offering the 2 card bundles.
/// Verified line-for-line against decompiled v0.103.2 ScrollBoxes.cs &amp; Neow.cs.
/// </summary>
public sealed class ScrollBoxesV01032Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "RELIC.SCROLL_BOXES@0.103.2";
    public string EntityId => "RELIC.SCROLL_BOXES";
    public string TargetVersion => "0.103.2";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(ScrollBoxes), nameof(ScrollBoxes.AfterObtained), Type.EmptyTypes) == null ||
            AccessTools.PropertyGetter(typeof(Neow), "PositiveOptions") == null ||
            AccessTools.PropertyGetter(typeof(Neow), "CurseOptions") == null)
        {
            reason = "Missing ScrollBoxes / Neow option pool members for v0.103.2 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.Method(typeof(ScrollBoxes), nameof(ScrollBoxes.AfterObtained), Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(ScrollBoxesV01032Handler), nameof(BeforeAfterObtained)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(Neow), "PositiveOptions")!,
            postfix: new HarmonyMethod(typeof(ScrollBoxesV01032Handler), nameof(AfterPositiveOptions)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(Neow), "CurseOptions")!,
            postfix: new HarmonyMethod(typeof(ScrollBoxesV01032Handler), nameof(AfterCurseOptions)));
    }

    private static bool BeforeAfterObtained(ScrollBoxes __instance, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalAfterObtained(__instance);
        return false;
    }

    private static async Task RunHistoricalAfterObtained(ScrollBoxes relic)
    {
        await PlayerCmd.LoseGold(relic.Owner.Gold, relic.Owner);
        List<IReadOnlyList<CardModel>> bundles = ScrollBoxes.GenerateRandomBundles(relic.Owner, relic.Owner.PlayerRng.Rewards);
        var instantiated = new List<IReadOnlyList<CardModel>>();
        foreach (IReadOnlyList<CardModel> bundle in bundles)
        {
            instantiated.Add(bundle.Select(c => relic.Owner.RunState.CreateCard(c, relic.Owner)).ToList());
        }

        foreach (CardModel chosen in await CardSelectCmd.FromChooseABundleScreen(relic.Owner, instantiated))
        {
            await CardPileCmd.Add(chosen, PileType.Deck);
        }
    }

    private static void AfterPositiveOptions(ref IEnumerable<EventOption> __result)
    {
        if (_isActive())
        {
            __result = __result.Where(o => o.Relic is not ScrollBoxes).ToList();
        }
    }

    private static void AfterCurseOptions(Neow __instance, ref IEnumerable<EventOption> __result)
    {
        if (!_isActive())
        {
            return;
        }

        List<EventOption> list = __result.ToList();
        if (!list.Any(o => o.Relic is ScrollBoxes))
        {
            MethodInfo? relicOptionMethod = typeof(AncientEventModel)
                .GetMethods(BindingFlags.Instance | BindingFlags.NonPublic)
                .FirstOrDefault(m => m.Name == "RelicOption" && m.IsGenericMethodDefinition && m.GetParameters().Length == 2);
            if (relicOptionMethod != null)
            {
                MethodInfo closed = relicOptionMethod.MakeGenericMethod(typeof(ScrollBoxes));
                if (closed.Invoke(__instance, new object?[] { "INITIAL", null }) is EventOption opt)
                {
                    list.Add(opt);
                }
            }
        }
        __result = list;
    }
}

/// <summary>
/// v0.107.1 -> v0.103.2: Infused Core only Channels 3 Lightning at the start of combat
/// (does not grant Lightning Orbs +1 additional damage).
/// Verified line-for-line against decompiled v0.103.2 InfusedCore.cs.
/// </summary>
public sealed class InfusedCoreV01032Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "RELIC.INFUSED_CORE@0.103.2";
    public string EntityId => "RELIC.INFUSED_CORE";
    public string TargetVersion => "0.103.2";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(InfusedCore), "CanonicalVars") == null ||
            AccessTools.Method(typeof(InfusedCore), nameof(InfusedCore.ModifyOrbValue), new[] { typeof(OrbModel), typeof(decimal) }) == null)
        {
            reason = "Missing InfusedCore members for v0.103.2 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(InfusedCore), "CanonicalVars")!,
            postfix: new HarmonyMethod(typeof(InfusedCoreV01032Handler), nameof(AfterCanonicalVars)));
        harmony.Patch(
            AccessTools.Method(typeof(InfusedCore), nameof(InfusedCore.ModifyOrbValue), new[] { typeof(OrbModel), typeof(decimal) })!,
            prefix: new HarmonyMethod(typeof(InfusedCoreV01032Handler), nameof(BeforeModifyOrbValue)));
    }

    private static void AfterCanonicalVars(InfusedCore __instance, ref IEnumerable<DynamicVar> __result)
    {
        if (PreviewOverrideScope.IsVersionActiveFor(__instance, _isActive, "0.103.2"))
        {
            __result = new DynamicVar[] { new DynamicVar("Lightning", 3m) };
        }
    }

    private static bool BeforeModifyOrbValue(decimal value, ref decimal __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = value;
        return false;
    }
}

/// <summary>
/// v0.107.1 -> v0.103.2: The Boot only applies to the owner's own attacks (not Osty's attacks).
/// Verified line-for-line against decompiled v0.103.2 TheBoot.cs.
/// </summary>
public sealed class TheBootV01032Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "RELIC.THE_BOOT@0.103.2";
    public string EntityId => "RELIC.THE_BOOT";
    public string TargetVersion => "0.103.2";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(TheBoot), nameof(TheBoot.ModifyHpLostAfterOstyLate), new[] { typeof(Creature), typeof(decimal), typeof(ValueProp), typeof(Creature), typeof(CardModel) }) == null)
        {
            reason = "Missing TheBoot.ModifyHpLostAfterOstyLate.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.Method(typeof(TheBoot), nameof(TheBoot.ModifyHpLostAfterOstyLate), new[] { typeof(Creature), typeof(decimal), typeof(ValueProp), typeof(Creature), typeof(CardModel) })!,
            prefix: new HarmonyMethod(typeof(TheBootV01032Handler), nameof(BeforeModifyHpLost)));
    }

    private static bool BeforeModifyHpLost(TheBoot __instance, decimal amount, Creature? dealer, ref decimal __result)
    {
        if (!_isActive())
        {
            return true;
        }

        if (dealer != __instance.Owner?.Creature)
        {
            __result = amount;
            return false;
        }

        return true;
    }
}

/// <summary>
/// v0.107.1 -> v0.103.2: Slippery Bridge does not track previously skipped cards,
/// so earlier cards can be randomly rolled again on subsequent Hold On clicks.
/// Verified line-for-line against decompiled v0.103.2 SlipperyBridge.cs.
/// </summary>
public sealed class SlipperyBridgeV01032Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;
    private static readonly PropertyInfo? RandomCardProp = AccessTools.Property(typeof(SlipperyBridge), "RandomCardToLose");

    public string HandlerId => "EVENT.SLIPPERY_BRIDGE@0.103.2";
    public string EntityId => "EVENT.SLIPPERY_BRIDGE";
    public string TargetVersion => "0.103.2";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(SlipperyBridge), "GetNewRandomCard", Type.EmptyTypes) == null ||
            RandomCardProp == null)
        {
            reason = "Missing SlipperyBridge.GetNewRandomCard or RandomCardToLose.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.Method(typeof(SlipperyBridge), "GetNewRandomCard", Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(SlipperyBridgeV01032Handler), nameof(BeforeGetNewRandomCard)));
    }

    private static bool BeforeGetNewRandomCard(SlipperyBridge __instance)
    {
        if (!_isActive())
        {
            return true;
        }

        CardModel? previous = RandomCardProp!.GetValue(__instance) as CardModel;
        List<CardModel> candidates = previous != null
            ? __instance.Owner!.Deck.Cards.Where(c => c.GetType() != previous.GetType()).ToList()
            : __instance.Owner!.Deck.Cards.Where(c => c.Rarity != CardRarity.Basic).ToList();

        candidates.RemoveAll(c => !c.IsRemovable);
        if (candidates.Count == 0)
        {
            candidates = __instance.Owner!.Deck.Cards.Where(c => c.IsRemovable).ToList();
        }

        CardModel? next = __instance.Rng.NextItem(candidates);
        RandomCardProp.SetValue(__instance, next);
        if (next != null)
        {
            ((StringVar)__instance.DynamicVars["RandomCard"]).StringValue = next.Title;
        }

        return false;
    }
}

/// <summary>
/// v0.107.1 -> v0.103.2: War Historian Repy always consumes ALL Lantern Keys on the first choice
/// and never offers the second reward even if holding multiple keys in singleplayer.
/// Verified line-for-line against decompiled v0.103.2 WarHistorianRepy.cs.
/// </summary>
public sealed class WarHistorianRepyV01032Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;
    private static readonly MethodInfo? RemoveAllKeysMethod = AccessTools.Method(typeof(WarHistorianRepy), "RemoveLanternKeysForSecondChoice", Type.EmptyTypes);

    public string HandlerId => "EVENT.WAR_HISTORIAN_REPY@0.103.2";
    public string EntityId => "EVENT.WAR_HISTORIAN_REPY";
    public string TargetVersion => "0.103.2";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(WarHistorianRepy), "ShouldGetSecondReward") == null ||
            AccessTools.Method(typeof(WarHistorianRepy), "RemoveLanternKeysForInitialChoice", Type.EmptyTypes) == null ||
            RemoveAllKeysMethod == null)
        {
            reason = "Missing WarHistorianRepy members required for v0.103.2 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(WarHistorianRepy), "ShouldGetSecondReward")!,
            prefix: new HarmonyMethod(typeof(WarHistorianRepyV01032Handler), nameof(BeforeShouldGetSecondReward)));
        harmony.Patch(
            AccessTools.Method(typeof(WarHistorianRepy), "RemoveLanternKeysForInitialChoice", Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(WarHistorianRepyV01032Handler), nameof(BeforeRemoveLanternKeysForInitialChoice)));
    }

    private static bool BeforeShouldGetSecondReward(ref bool __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = false;
        return false;
    }

    private static bool BeforeRemoveLanternKeysForInitialChoice(WarHistorianRepy __instance, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = (Task)RemoveAllKeysMethod!.Invoke(__instance, null)!;
        return false;
    }
}
