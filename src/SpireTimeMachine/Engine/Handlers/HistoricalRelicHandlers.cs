using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.Extensions;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Models.Relics;

namespace SpireTimeMachine.Engine.Handlers;

public static class HistoricalRelicHandlers
{
    private record Hook(MethodInfo? Target, string Patch, HarmonyPatchType Kind);
    private sealed class Rule(string entity, string version, params Hook[] hooks) : IBalanceRollbackHandler
    {
        public string HandlerId => EntityId + "@" + TargetVersion;
        public string EntityId => entity;
        public string TargetVersion => version;
        public Func<bool> Active { get; private set; } = static () => false;

        public bool CheckCompatibility(out string? reason)
        {
            reason = hooks.Any(h => h.Target == null) ? $"Missing native hook for {HandlerId}." : null;
            if ((ReferenceEquals(this, SandCastleRule) || ReferenceEquals(this, SealRule)) && RelicOption == null)
                reason = "Missing AncientEventModel.RelicOption(RelicModel,string).";
            if (ReferenceEquals(this, DarvRule) && (DarvSets == null || DarvRelics?.FieldType != typeof(RelicModel[]) || DarvPair == null))
                reason = "Missing Darv.ValidRelicSet storage or grouped constructor.";
            return reason == null;
        }

        public void Install(Harmony harmony, Func<bool> isActive)
        {
            foreach (var hook in hooks)
            {
                var patch = new HarmonyMethod(typeof(HistoricalRelicHandlers), hook.Patch);
                switch (hook.Kind)
                {
                    case HarmonyPatchType.Prefix: harmony.Patch(hook.Target!, prefix: patch); break;
                    case HarmonyPatchType.Postfix: harmony.Patch(hook.Target!, postfix: patch); break;
                    case HarmonyPatchType.Transpiler: harmony.Patch(hook.Target!, transpiler: patch); break;
                }
            }
            Active = isActive;
        }
    }

    private static Hook Pool<T>(string name, string patch) => new(AccessTools.DeclaredPropertyGetter(typeof(T), name), patch, HarmonyPatchType.Postfix);
    private static Hook Prefix<T>(string name, string patch) => new(AccessTools.DeclaredMethod(typeof(T), name), patch, HarmonyPatchType.Prefix);
    private static readonly MethodInfo? RelicOption = AccessTools.DeclaredMethod(typeof(AncientEventModel), "RelicOption", [typeof(RelicModel), typeof(string)]);
    private static readonly FieldInfo? DarvSets = AccessTools.Field(typeof(Darv), "_validRelicSets");
    private static readonly Type? DarvSetType = AccessTools.Inner(typeof(Darv), "ValidRelicSet");
    private static readonly FieldInfo? DarvRelics = DarvSetType?.GetField("relics");
    private static readonly ConstructorInfo? DarvPair = DarvSetType?.GetConstructor([typeof(Func<Player, bool>), typeof(RelicModel[])]);
    private static readonly Rule SandCastleRule = new("RELIC.SAND_CASTLE", "0.107.1",
        Pool<Orobas>("OptionPool1", nameof(AddSandCastle)), Pool<Orobas>("OptionPool2", nameof(RemoveSandCastle)));
    private static readonly Rule SealRule = new("RELIC.SEAL_OF_GOLD", "0.103.2",
        Pool<Tezcatara>("OptionPool2", nameof(AddSeal)), Pool<Tezcatara>("OptionPool3", nameof(RemoveSeal)));
    private static readonly Rule DarvRule = new("EVENT.DARV", "0.107.1",
        new Hook(AccessTools.DeclaredMethod(typeof(Darv), "GenerateInitialOptions"), nameof(RestoreDarvGroups), HarmonyPatchType.Transpiler));
    private static readonly Rule MaskRule = new("RELIC.JEWELED_MASK", "0.107.1",
        Prefix<JeweledMask>(nameof(JeweledMask.BeforeHandDraw), nameof(BeforeMaskDraw)));
    private static readonly Rule CellRule = new("RELIC.POWER_CELL", "0.111.1",
        Prefix<PowerCell>(nameof(PowerCell.BeforeSideTurnStart), nameof(BeforeCellDraw)));
    private static readonly Rule TriangleRule = new("RELIC.RINGING_TRIANGLE", "0.111.1",
        Prefix<RingingTriangle>(nameof(RingingTriangle.AfterRoomEntered), nameof(BeforeTriangleEnter)),
        Prefix<AbstractModel>(nameof(AbstractModel.ShouldFlush), nameof(BeforeTriangleFlush)));
    private static readonly Rule RegaliteRule = new("RELIC.REGALITE", "0.103.2",
        Prefix<Regalite>(nameof(Regalite.AfterCardGeneratedForCombat), nameof(BeforeRegaliteGenerated)),
        Prefix<AbstractModel>(nameof(AbstractModel.AfterCardEnteredCombat), nameof(BeforeRegaliteEntered)));

    public static IEnumerable<IBalanceRollbackHandler> Create() =>
        [SandCastleRule, SealRule, DarvRule, MaskRule, CellRule, TriangleRule, RegaliteRule];

    private static EventOption MakeOption<T>(AncientEventModel ancient) where T : RelicModel =>
        (EventOption)RelicOption!.Invoke(ancient, [ModelDb.Relic<T>().ToMutable(), "INITIAL"])!;

    private static void AddSandCastle(Orobas __instance, List<EventOption> __result)
    {
        if (SandCastleRule.Active() && !__result.Any(o => o.Relic is SandCastle)) __result.Add(MakeOption<SandCastle>(__instance));
    }

    private static void RemoveSandCastle(List<EventOption> __result)
    {
        if (SandCastleRule.Active()) __result.RemoveAll(o => o.Relic is SandCastle);
    }

    private static void AddSeal(Tezcatara __instance, List<EventOption> __result)
    {
        if (!SealRule.Active() || __result.Any(o => o.Relic is SealOfGold)) return;
        int at = __result.FindIndex(o => o.Relic is ToastyMittens);
        __result.Insert(at >= 0 ? at : __result.Count, MakeOption<SealOfGold>(__instance));
    }

    private static void RemoveSeal(List<EventOption> __result)
    {
        if (SealRule.Active()) __result.RemoveAll(o => o.Relic is SealOfGold);
    }

    // Replace the list for this draw only. The game's RNG, option filters and Dusty Tome handling stay live.
    private static IEnumerable<CodeInstruction> RestoreDarvGroups(IEnumerable<CodeInstruction> instructions)
    {
        int replacements = 0;
        foreach (var instruction in instructions)
        {
            yield return instruction;
            if (!instruction.LoadsField(DarvSets)) continue;
            replacements++;
            yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(HistoricalRelicHandlers),
                nameof(GroupDarvRelics)).MakeGenericMethod(DarvSetType!));
        }
        if (replacements != 1) throw new InvalidOperationException("Expected one read of Darv's relic groups.");
    }

    private static List<T> GroupDarvRelics<T>(List<T> original)
    {
        if (!DarvRule.Active()) return original;
        var grouped = original.Where(set =>
        {
            var relics = (RelicModel[])DarvRelics!.GetValue(set)!;
            return !relics.Any(r => r is Ectoplasm or Sozu or PhilosophersStone or VelvetChoker);
        }).ToList();
        T Pair(int act, params RelicModel[] relics) => (T)DarvPair!.Invoke([(Func<Player,bool>)(p => p.RunState.CurrentActIndex == act), relics]);
        grouped.Add(Pair(1, ModelDb.Relic<Ectoplasm>(), ModelDb.Relic<Sozu>()));
        grouped.Add(Pair(2, ModelDb.Relic<PhilosophersStone>(), ModelDb.Relic<VelvetChoker>()));
        return grouped;
    }

    private static bool BeforeMaskDraw(JeweledMask __instance, Player player, ref Task __result)
    {
        if (!MaskRule.Active()) return true;
        __result = HistoricalMaskDraw(__instance, player);
        return false;
    }

    private static async Task HistoricalMaskDraw(JeweledMask mask, Player player)
    {
        if (player != mask.Owner || player.PlayerCombatState is not { TurnNumber: <= 1 }) return;
        var powers = PileType.Draw.GetPile(player).Cards.Where(c => c.Type == CardType.Power).ToList();
        if (powers.Count == 0) return;
        var card = player.RunState.Rng.CombatCardSelection.NextItem(powers)!;
        mask.Flash();
        card.SetToFreeThisTurn();
        await CardPileCmd.Add(card, PileType.Hand);
    }

    private static bool BeforeCellDraw(PowerCell __instance, IReadOnlyList<Creature> participants, ref Task __result)
    {
        if (!CellRule.Active()) return true;
        __result = HistoricalCellDraw(__instance, participants);
        return false;
    }

    private static async Task HistoricalCellDraw(PowerCell cell, IReadOnlyList<Creature> participants)
    {
        var owner = cell.Owner;
        if (!participants.Contains(owner.Creature) || owner.PlayerCombatState is not { TurnNumber: <= 1 }) return;
        cell.Flash();
        var cards = PileType.Draw.GetPile(owner).Cards
            .Where(c => !c.EnergyCost.CostsX && c.EnergyCost.GetWithModifiers(CostModifiers.Local) == 0)
            .ToList().StableShuffle(owner.RunState.Rng.CombatCardSelection).Take(cell.DynamicVars.Cards.IntValue);
        await CardPileCmd.Add(cards, PileType.Hand);
    }

    private static bool BeforeTriangleEnter(ref Task __result)
    {
        if (!TriangleRule.Active()) return true;
        __result = Task.CompletedTask;
        return false;
    }

    private static bool BeforeTriangleFlush(AbstractModel __instance, Player player, ref bool __result)
    {
        if (__instance is not RingingTriangle triangle || !TriangleRule.Active()) return true;
        __result = player != triangle.Owner || player.PlayerCombatState is not { TurnNumber: <= 1 };
        return false;
    }

    private static bool BeforeRegaliteGenerated(ref Task __result)
    {
        if (!RegaliteRule.Active()) return true;
        __result = Task.CompletedTask;
        return false;
    }

    private static bool BeforeRegaliteEntered(AbstractModel __instance, CardModel card, ref Task __result)
    {
        if (__instance is not Regalite relic || !RegaliteRule.Active()) return true;
        __result = OnHistoricalEntry(relic, card);
        return false;
    }

    private static async Task OnHistoricalEntry(Regalite relic, CardModel card)
    {
        if (card.Owner != relic.Owner) return;
        relic.Flash();
        await CreatureCmd.GainBlock(relic.Owner.Creature, relic.DynamicVars.Block, null, fast: true);
    }
}
