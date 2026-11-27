using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.FoolArrows;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Vfx;

namespace SpireTimeMachine.Engine.Handlers;

public static class HistoricalPowerHandlers
{
    private const string Quietus = "CARD.QUIETUS", Doom = "POWER.DOOM_POWER", ExoskeletonId = "MONSTER.EXOSKELETON";
    private const string ExoskeletonCapVersion = "0.113.0";
    internal const string ExoskeletonDamageCapHandlerId = ExoskeletonId + "@" + ExoskeletonCapVersion;
    private const string Artifact = "POWER.ARTIFACT_POWER", Slippery = "POWER.SLIPPERY_POWER", Skittish = "POWER.SKITTISH_POWER";
    private static readonly Dictionary<string, Func<bool>> Active = new();
    private static bool Enabled(string entity) => Active.TryGetValue(entity, out var check) && check();

    private sealed record HookTarget(Type Type, string Name, string Callback, bool Postfix = false, Type[]? Parameters = null)
    {
        public MethodInfo? Method => AccessTools.Method(Type, Name, Parameters);
    }

    private sealed class Handler(string entityId, string version, params HookTarget[] targets) : IBalanceRollbackHandler
    {
        public string EntityId => entityId;
        public string TargetVersion => version;
        public string HandlerId => entityId + "@" + version;

        public bool CheckCompatibility(out string? reason)
        {
            var missing = targets.FirstOrDefault(t => t.Method == null);
            reason = missing != null ? $"Missing {missing.Type.Name}.{missing.Name}" : null;
            if (entityId == Quietus && AccessTools.Field(typeof(NImpaledArrowVfx), "_arrowSlot")?.FieldType != typeof(ArrowSlot))
                reason = "Missing NImpaledArrowVfx._arrowSlot";
            return reason == null;
        }

        public void Install(Harmony harmony, Func<bool> isActive)
        {
            foreach (var target in targets)
            {
                var patch = new HarmonyMethod(typeof(HistoricalPowerHandlers), target.Callback);
                harmony.Patch(target.Method!, prefix: target.Postfix ? null : patch, postfix: target.Postfix ? patch : null);
            }
            Active[entityId] = isActive;
        }
    }

    public static IEnumerable<IBalanceRollbackHandler> Create()
    {
        yield return new Handler(Quietus, "0.113.0",
            new(typeof(AbstractModel), nameof(AbstractModel.AfterArrowShot), nameof(MarkShot), true),
            new(typeof(Hook), nameof(Hook.AfterArrowImpaled), nameof(AfterImpale), true),
            new(typeof(ArrowCmd), nameof(ArrowCmd.DislodgeArrow), nameof(BeforeDislodge), Parameters:
                [typeof(ICombatState), typeof(ImpaledPower), typeof(PlayerChoiceContext), typeof(CardModel)]),
            new(typeof(ArrowCmd), "RetrieveArrow", nameof(BeforeRetrieve)),
            new(typeof(NFoolArrowUi), nameof(NFoolArrowUi._Ready), nameof(RefreshArrowUi), true),
            new(typeof(NFoolArrowUi), "UpdateVisuals", nameof(RefreshArrowUi), true),
            new(typeof(NImpaledArrowVfx), "OnArrowStatusUpdated", nameof(BeforeArrowVfx)));
        yield return new Handler(Doom, "0.107.1",
            new(typeof(DoomPower), nameof(DoomPower.BeforeSideTurnEnd), nameof(BeforeDoom)),
            new(typeof(DoomPower), nameof(DoomPower.AfterSideTurnEnd), nameof(AfterDoom)));
        yield return new Handler(ExoskeletonId, ExoskeletonCapVersion,
            new(typeof(AbstractModel), nameof(AbstractModel.ModifyDamageCap), nameof(CapDamage), true),
            new(typeof(HardToKillPower), nameof(HardToKillPower.ModifyHpLostBeforeOstyLate), nameof(SkipHpCap)),
            new(typeof(AbstractModel), nameof(AbstractModel.AfterModifyingDamageAmount), nameof(FlashDamageCap), true));
        foreach (var (entity, type, given) in new[] { (Artifact, typeof(ArtifactPower), nameof(GiveArtifact)),
                     (Slippery, typeof(SlipperyPower), nameof(GiveSlippery)), (Skittish, typeof(SkittishPower), nameof(GiveSkittish)) })
            yield return new Handler(entity, "0.103.2",
                new(type, nameof(PowerModel.GetScaledAmountForMultiplayer), nameof(ScalePower),
                    Parameters: [typeof(ICombatState), typeof(Creature), typeof(decimal), typeof(Creature), typeof(CardModel)]),
                new(type, "get_" + nameof(PowerModel.ShouldScaleInMultiplayer), nameof(SkipLateApplicationScaling), true),
                new(typeof(AbstractModel), nameof(AbstractModel.ModifyPowerAmountGivenMultiplicative), given, true));
    }

    // Archived enum value. NetFullCombatState serializes ArrowSlotState.arrowStatus as an int.
    private const ArrowStatus Destroyed = (ArrowStatus)2;
    private static readonly ConditionalWeakTable<ArrowSlot, object> PendingDestruction = new();

    private static void MarkShot(AbstractModel __instance, Player owner, ArrowSlot? arrow, CardModel? source)
    {
        if (__instance is QuietusPower quietus && arrow != null && source != null && owner.Creature == quietus.Owner && Enabled(Quietus))
            PendingDestruction.GetValue(arrow, static _ => new object());
    }

    private static void AfterImpale(ImpaledPower power, ArrowSlot arrow, ref Task __result)
    {
        if (PendingDestruction.TryGetValue(arrow, out _)) __result = DestroyAfterImpaled(__result, power, arrow);
    }

    private static async Task DestroyAfterImpaled(Task original, ImpaledPower power, ArrowSlot arrow)
    {
        await original;
        if (!PendingDestruction.Remove(arrow)) return;
        // Earlier listeners may have dislodged the arrow already. Keep the remaining FIFO order
        // when removing the specific shot, just like the former ImpaledPower.ForceRemoveArrow.
        int count = power.Arrows.Count;
        for (int i = 0; i < count; i++)
        {
            ArrowSlot current = power.RemoveFirstArrow();
            if (current != arrow) power.AddArrow(current);
        }
        if (power.Owner != null) await power.RemoveIfNoArrows();
        arrow.Status = Destroyed;
    }

    private static bool BeforeDislodge(ImpaledPower impaledArrow, ref Task __result)
    {
        var first = impaledArrow.Arrows.FirstOrDefault();
        if (first == null || !PendingDestruction.Remove(first)) return true;
        impaledArrow.RemoveFirstArrow().Status = Destroyed;
        __result = Task.CompletedTask;
        return false;
    }

    private static bool BeforeRetrieve(ArrowSlot arrowSlot)
    {
        // A target can die before impact. An arrow returned before impalement can be used again.
        PendingDestruction.Remove(arrowSlot);
        return arrowSlot.Status != Destroyed;
    }

    private static void RefreshArrowUi(NFoolArrowUi __instance)
    {
        if (__instance.ArrowSlot.Status == Destroyed) __instance.Visible = false;
    }

    private static bool BeforeArrowVfx(NImpaledArrowVfx __instance, ArrowSlot? ____arrowSlot)
    {
        if (____arrowSlot?.Status != Destroyed) return true;
        __instance.QueueFree();
        return false;
    }

    private static bool BeforeDoom(DoomPower __instance, CombatSide side, IEnumerable<Creature> participants, ref Task __result)
    {
        if (side != CombatSide.Player || !Enabled(Doom)) return true;
        var owner = __instance.Owner;
        __result = Task.CompletedTask;
        if (!CombatManager.Instance.IsOverOrEnding && !owner.IsDead && owner.CurrentHp <= __instance.Amount && participants.Contains(owner))
        {
            var doomed = DoomPower.GetDoomedCreatures(owner.CombatState!.GetCreaturesOnSide(side));
            if (doomed.FirstOrDefault() == owner) __result = DoomPower.DoomKill(doomed);
        }
        return false;
    }

    private static bool AfterDoom(CombatSide side, ref Task __result)
    {
        if (side != CombatSide.Player || !Enabled(Doom)) return true;
        __result = Task.CompletedTask;
        return false;
    }

    private static bool HistoricalCap(HardToKillPower power) =>
        Enabled(ExoskeletonId) && power.IsMutable && power.Owner?.Monster is Exoskeleton;

    private static void CapDamage(AbstractModel __instance, Creature? target, ref decimal __result)
    {
        if (__instance is HardToKillPower cap && HistoricalCap(cap) && cap.Owner == target) __result = Math.Min(__result, cap.Amount);
    }

    private static bool SkipHpCap(HardToKillPower __instance, decimal amount, ref decimal __result)
    {
        if (!HistoricalCap(__instance)) return true;
        __result = amount;
        return false;
    }

    private static void FlashDamageCap(AbstractModel __instance, ref Task __result)
    {
        if (__instance is HardToKillPower cap && HistoricalCap(cap)) __result = FlashAfter(__result, cap);
    }

    private static async Task FlashAfter(Task original, HardToKillPower cap)
    {
        await original;
        await cap.AfterModifyingHpLostBeforeOsty();
    }

    private static string? ScalingEntity(PowerModel power) => power switch
    {
        ArtifactPower => Artifact, SlipperyPower => Slippery, SkittishPower => Skittish, _ => null
    };

    private static decimal Multiplier(PowerModel power, ICombatState state) => power is SkittishPower
        ? state.Players.Count * MultiplayerScalingModel.GetMultiplayerScaling(state.Encounter, state.RunState.CurrentActIndex)
        : 2 * state.Players.Count - 1;

    // v0.103.2 scaled at the giver hook for both first applications AND changes to existing stacks.
    // Decrements with no applier bypass that hook. The live game otherwise scales only new powers,
    // after receiver modifiers. Suppress that later pass on the mutable instance being applied.
    private static void SkipLateApplicationScaling(PowerModel __instance, ref bool __result)
    {
        if (__instance.IsMutable && __instance.Owner == null && ScalingEntity(__instance) is { } entity && Enabled(entity)) __result = false;
    }

    private static void GiveArtifact(AbstractModel __instance, PowerModel power, Creature? target, ref decimal __result)
    {
        if (power is ArtifactPower) ApplyGiven(__instance, power, target, Artifact, ref __result);
    }

    private static void GiveSlippery(AbstractModel __instance, PowerModel power, Creature? target, ref decimal __result)
    {
        if (power is SlipperyPower) ApplyGiven(__instance, power, target, Slippery, ref __result);
    }

    private static void GiveSkittish(AbstractModel __instance, PowerModel power, Creature? target, ref decimal __result)
    {
        if (power is SkittishPower) ApplyGiven(__instance, power, target, Skittish, ref __result);
    }

    private static void ApplyGiven(AbstractModel model, PowerModel power, Creature? target, string entity, ref decimal result)
    {
        if (model is MultiplayerScalingModel && target is { IsEnemy: true, CombatState: { } state } &&
            state.Players.Count > 1 && Enabled(entity)) result *= Multiplier(power, state);
    }

    private static bool ScalePower(PowerModel __instance, ICombatState combatState, decimal amount, Creature target, ref decimal __result)
    {
        int players = combatState.Players.Count;
        if (players <= 1 || !target.IsEnemy) return true;
        if (ScalingEntity(__instance) is not { } entity || !Enabled(entity)) return true;
        __result = amount * Multiplier(__instance, combatState);
        return false;
    }
}
