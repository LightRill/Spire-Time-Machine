using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History.Entries;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Models.Potions;
using MegaCrit.Sts2.Core.Models.Relics;

namespace SpireTimeMachine.Engine.Handlers;

internal static class HistoricalCardRules
{
    public static IEnumerable<IBalanceRollbackHandler> Create() =>
    [
        new ForgottenRitualExhaustHandler("0.99.1"),
        new ForgottenRitualExhaustHandler("0.107.1"),
        new ScrapeLocalCostHandler(),
        new EnergyOnlyDiscountHandler(typeof(Discovery), "OnPlay", "CARD.DISCOVERY"),
        new EnergyOnlyDiscountHandler(typeof(Crossbow), nameof(Crossbow.AfterSideTurnStart), "RELIC.CROSSBOW"),
        new EnergyOnlyDiscountHandler(typeof(LiquidMemories), "OnUse", "POTION.LIQUID_MEMORIES"),
        new RoundTeaPartyEligibilityHandler()
    ];
}

internal sealed class ForgottenRitualExhaustHandler(string version) : IBalanceRollbackHandler
{
    private static Func<bool> _early = () => false;
    private static Func<bool> _middle = () => false;
    private static MethodInfo? Target => AccessTools.PropertyGetter(typeof(ForgottenRitual), "WasCardExhaustedThisTurn");
    public string EntityId => "CARD.FORGOTTEN_RITUAL";
    public string TargetVersion => version;
    public string HandlerId => $"{EntityId}@{TargetVersion}";

    public bool CheckCompatibility(out string? reason)
    {
        reason = Target == null ? "Missing ForgottenRitual exhaustion condition." : null;
        return reason == null;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        bool early = version == "0.99.1";
        if (early) _early = isActive;
        else _middle = isActive;
        harmony.Patch(Target!, prefix: new HarmonyMethod(typeof(ForgottenRitualExhaustHandler), early ? nameof(Early) : nameof(Middle)));
    }

    private static bool Early(ForgottenRitual __instance, ref bool __result) => Evaluate(__instance, "0.99.1", _early, ref __result);
    private static bool Middle(ForgottenRitual __instance, ref bool __result) => Evaluate(__instance, "0.107.1", _middle, ref __result);
    private static bool Evaluate(ForgottenRitual ritual, string version, Func<bool> active, ref bool result)
    {
        if (!PreviewOverrideScope.IsVersionActiveFor(ritual, active, version)) return true;
        result = CombatManager.Instance.History.Entries.OfType<CardExhaustedEntry>()
            .Any(entry => entry.HappenedThisTurn(ritual.CombatState) && entry.Card.Owner == ritual.Owner);
        return false;
    }
}

internal sealed class ScrapeLocalCostHandler : IBalanceRollbackHandler
{
    private static Func<bool> _active = () => false;
    private static MethodInfo? Target => AccessTools.Method(typeof(Scrape), "OnPlay", [typeof(PlayerChoiceContext), typeof(CardPlay)]);
    public string EntityId => "CARD.SCRAPE";
    public string TargetVersion => "0.107.1";
    public string HandlerId => $"{EntityId}@{TargetVersion}";

    public bool CheckCompatibility(out string? reason)
    {
        reason = Target == null ? "Missing Scrape.OnPlay." : null;
        return reason == null;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _active = isActive;
        harmony.Patch(Target!, prefix: new HarmonyMethod(typeof(ScrapeLocalCostHandler), nameof(BeforePlay)));
    }

    private static bool BeforePlay(Scrape __instance, PlayerChoiceContext choiceContext, CardPlay cardPlay, ref Task __result)
    {
        if (!PreviewOverrideScope.IsVersionActiveFor(__instance, _active, "0.107.1")) return true;
        __result = Play(__instance, choiceContext, cardPlay);
        return false;
    }

    private static async Task Play(Scrape card, PlayerChoiceContext context, CardPlay play)
    {
        ArgumentNullException.ThrowIfNull(play.Target);
        await DamageCmd.Attack(card.DynamicVars.Damage.BaseValue).FromCard(card, play)
            .Targeting(play.Target).WithHitFx("vfx/vfx_attack_slash").Execute(context);
        var drawn = await CardPileCmd.Draw(context, card.DynamicVars.Cards.IntValue, card.Owner);
        await CardCmd.Discard(context, drawn.Where(c => c.EnergyCost.GetWithModifiers(CostModifiers.Local) != 0 || c.EnergyCost.CostsX));
    }
}

// Each of these three async game effects contains exactly one discount call. Preserve the rest of
// the native selection, generation and multiplayer action, including the order of RNG consumption.
internal sealed class EnergyOnlyDiscountHandler(Type sourceType, string methodName, string entityId) : IBalanceRollbackHandler
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, Func<bool>> Active = new();
    private static readonly MethodInfo Free = AccessTools.Method(typeof(CardModel), nameof(CardModel.SetToFreeThisTurn));
    private MethodInfo? MoveNext => AccessTools.Method(sourceType, methodName)?.GetCustomAttribute<AsyncStateMachineAttribute>()
        ?.StateMachineType.GetMethod("MoveNext", AccessTools.allDeclared);
    private static FieldInfo? SourceField(MethodBase method) => method.DeclaringType!.GetFields(AccessTools.allDeclared)
        .SingleOrDefault(f => f.FieldType == method.DeclaringType.DeclaringType);
    public string EntityId => entityId;
    public string TargetVersion => "0.99.1";
    public string HandlerId => $"{EntityId}@{TargetVersion}";

    public bool CheckCompatibility(out string? reason)
    {
        var method = MoveNext;
        reason = method == null || SourceField(method) == null || PatchProcessor.GetOriginalInstructions(method).Count(i => i.Calls(Free)) != 1
            ? $"Expected one native discount call and its source in {sourceType.Name}.{methodName}." : null;
        return reason == null;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        harmony.Patch(MoveNext!, transpiler: new HarmonyMethod(typeof(EnergyOnlyDiscountHandler), nameof(ReplaceDiscount)));
        Active[sourceType] = isActive;
    }

    private static IEnumerable<CodeInstruction> ReplaceDiscount(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        var code = instructions.ToList();
        var discount = code.Single(i => i.Calls(Free));
        foreach (var instruction in code)
        {
            if (instruction == discount)
            {
                // Keep jump targets and exception boundaries on the original instruction.
                instruction.opcode = OpCodes.Ldarg_0;
                instruction.operand = null;
                yield return instruction;
                yield return new CodeInstruction(OpCodes.Ldfld, SourceField(original)!);
                yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(EnergyOnlyDiscountHandler), nameof(ApplyDiscount)));
            }
            else yield return instruction;
        }
    }

    private static void ApplyDiscount(CardModel granted, AbstractModel source)
    {
        if (Active.TryGetValue(source.GetType(), out var active) &&
            PreviewOverrideScope.IsVersionActiveForEntity(source, source.Id.ToString(), active, "0.99.1"))
            granted.EnergyCost.SetThisTurnOrUntilPlayed(0);
        else
            granted.SetToFreeThisTurn();
    }
}

internal sealed class RoundTeaPartyEligibilityHandler : IBalanceRollbackHandler
{
    private static Func<bool> _active = () => false;
    private static MethodInfo? Target => AccessTools.DeclaredMethod(typeof(RoundTeaParty), nameof(RoundTeaParty.IsAllowed));
    public string EntityId => "EVENT.ROUND_TEA_PARTY";
    public string TargetVersion => "0.99.1";
    public string HandlerId => $"{EntityId}@{TargetVersion}";

    public bool CheckCompatibility(out string? reason)
    {
        reason = Target == null ? "Missing RoundTeaParty.IsAllowed." : null;
        return reason == null;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _active = isActive;
        harmony.Patch(Target!, prefix: new HarmonyMethod(typeof(RoundTeaPartyEligibilityHandler), nameof(BeforeIsAllowed)));
    }

    private static bool BeforeIsAllowed(RoundTeaParty __instance, ref bool __result)
    {
        if (!PreviewOverrideScope.IsVersionActiveFor(__instance, _active, "0.99.1")) return true;
        __result = true;
        return false;
    }
}
