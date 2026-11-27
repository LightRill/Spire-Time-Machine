using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Ascension;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.MonsterMoves;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;
using MegaCrit.Sts2.Core.MonsterMoves.MonsterMoveStateMachine;
using MegaCrit.Sts2.Core.Nodes.Vfx;
using MegaCrit.Sts2.Core.ValueProps;

namespace SpireTimeMachine.Engine.Handlers;

/// <summary>
/// v0.103.2 -> v0.99.1: Crusher has 199(A8:209) HP &amp; flat +2 Adapt Strength (via DataMonsterPatcher)
/// and CrabRagePower grants +5 Strength (instead of +6) when Rocket dies.
/// Verified line-for-line against decompiled v0.99.1 Crusher.cs &amp; CrabRagePower.cs.
/// </summary>
public sealed class CrusherV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "MONSTER.CRUSHER@0.99.1";
    public string EntityId => "MONSTER.CRUSHER";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(CrabRagePower), "CanonicalVars") == null ||
            AccessTools.Method(typeof(CrabRagePower), nameof(CrabRagePower.AfterDeath), new[] { typeof(PlayerChoiceContext), typeof(Creature), typeof(CardModel), typeof(bool), typeof(float) }) == null)
        {
            reason = "Missing CrabRagePower members required for Crusher v0.99.1 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(CrabRagePower), "CanonicalVars")!,
            prefix: new HarmonyMethod(typeof(CrusherV0991Handler), nameof(BeforeCrabRageCanonicalVars)));
        harmony.Patch(
            AccessTools.Method(typeof(CrabRagePower), nameof(CrabRagePower.AfterDeath), new[] { typeof(PlayerChoiceContext), typeof(Creature), typeof(CardModel), typeof(bool), typeof(float) })!,
            prefix: new HarmonyMethod(typeof(CrusherV0991Handler), nameof(BeforeCrabRageAfterDeath)));
    }

    private static bool BeforeCrabRageCanonicalVars(CrabRagePower __instance, ref IEnumerable<DynamicVar> __result)
    {
        if (!_isActive() || (__instance.IsMutable && __instance.Owner != null && __instance.Owner.Monster is not Crusher))
        {
            return true;
        }

        __result = new DynamicVar[]
        {
            new PowerVar<StrengthPower>(5m),
            new BlockVar(99m, ValueProp.Unpowered)
        };
        return false;
    }

    private static void BeforeCrabRageAfterDeath(CrabRagePower __instance)
    {
        if (_isActive() && __instance.IsMutable && __instance.Owner?.Monster is Crusher)
        {
            __instance.DynamicVars.Strength.BaseValue = 5m;
        }
    }
}

/// <summary>
/// v0.103.2 -> v0.99.1: Rocket has 189(A8:199) HP &amp; flat +2 Charge Up Strength (via DataMonsterPatcher)
/// and CrabRagePower grants +5 Strength (instead of +6) when Crusher dies.
/// Verified line-for-line against decompiled v0.99.1 Rocket.cs &amp; CrabRagePower.cs.
/// </summary>
public sealed class RocketV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "MONSTER.ROCKET@0.99.1";
    public string EntityId => "MONSTER.ROCKET";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(CrabRagePower), "CanonicalVars") == null ||
            AccessTools.Method(typeof(CrabRagePower), nameof(CrabRagePower.AfterDeath), new[] { typeof(PlayerChoiceContext), typeof(Creature), typeof(CardModel), typeof(bool), typeof(float) }) == null)
        {
            reason = "Missing CrabRagePower members required for Rocket v0.99.1 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(CrabRagePower), "CanonicalVars")!,
            prefix: new HarmonyMethod(typeof(RocketV0991Handler), nameof(BeforeCrabRageCanonicalVars)));
        harmony.Patch(
            AccessTools.Method(typeof(CrabRagePower), nameof(CrabRagePower.AfterDeath), new[] { typeof(PlayerChoiceContext), typeof(Creature), typeof(CardModel), typeof(bool), typeof(float) })!,
            prefix: new HarmonyMethod(typeof(RocketV0991Handler), nameof(BeforeCrabRageAfterDeath)));
    }

    private static bool BeforeCrabRageCanonicalVars(CrabRagePower __instance, ref IEnumerable<DynamicVar> __result)
    {
        if (!_isActive() || (__instance.IsMutable && __instance.Owner != null && __instance.Owner.Monster is not Rocket))
        {
            return true;
        }

        __result = new DynamicVar[]
        {
            new PowerVar<StrengthPower>(5m),
            new BlockVar(99m, ValueProp.Unpowered)
        };
        return false;
    }

    private static void BeforeCrabRageAfterDeath(CrabRagePower __instance)
    {
        if (_isActive() && __instance.IsMutable && __instance.Owner?.Monster is Rocket)
        {
            __instance.DynamicVars.Strength.BaseValue = 5m;
        }
    }
}

/// <summary>
/// v0.103.2 -> v0.99.1: All three Decimillipede segments (Front, Middle, Back) share DecimillipedeSegment's
/// initial HP range 42-48 (A8: 48-56) instead of 40-46 (A8: 46-52).
/// Verified line-for-line against decompiled v0.99.1 DecimillipedeSegment.cs.
/// </summary>
public sealed class DecimillipedeV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "MONSTER.DECIMILLIPEDE_SEGMENT_FRONT@0.99.1";
    public string EntityId => "MONSTER.DECIMILLIPEDE_SEGMENT_FRONT";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(DecimillipedeSegment), nameof(DecimillipedeSegment.MinInitialHp)) == null ||
            AccessTools.PropertyGetter(typeof(DecimillipedeSegment), nameof(DecimillipedeSegment.MaxInitialHp)) == null)
        {
            reason = "Missing DecimillipedeSegment.MinInitialHp or MaxInitialHp.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(DecimillipedeSegment), nameof(DecimillipedeSegment.MinInitialHp))!,
            postfix: new HarmonyMethod(typeof(DecimillipedeV0991Handler), nameof(AfterMinInitialHp)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(DecimillipedeSegment), nameof(DecimillipedeSegment.MaxInitialHp))!,
            postfix: new HarmonyMethod(typeof(DecimillipedeV0991Handler), nameof(AfterMaxInitialHp)));
    }

    private static void AfterMinInitialHp(DecimillipedeSegment __instance, ref int __result)
    {
        if (PreviewOverrideScope.IsVersionActiveForEntity(__instance, "MONSTER.DECIMILLIPEDE_SEGMENT_FRONT", _isActive, "0.99.1"))
        {
            __result = AscensionHelper.GetValueIfAscension(AscensionLevel.ToughEnemies, 48, 42);
        }
    }

    private static void AfterMaxInitialHp(DecimillipedeSegment __instance, ref int __result)
    {
        if (PreviewOverrideScope.IsVersionActiveForEntity(__instance, "MONSTER.DECIMILLIPEDE_SEGMENT_FRONT", _isActive, "0.99.1"))
        {
            __result = AscensionHelper.GetValueIfAscension(AscensionLevel.ToughEnemies, 56, 48);
        }
    }
}

/// <summary>
/// v0.103.2 -> v0.99.1: Haunted Ship opens with Ramming Speed (10/A9:11 damage + 2 Wound to Discard),
/// uses Haunt (2 Weak + 2 Frail + 2 Vulnerable, once) on even turns, and picks randomly without repeating
/// among Ramming Speed, Swipe, and Stomp on odd turns.
/// Coexists cleanly with HauntedShipV01032Handler in a 3-era timeline.
/// Verified line-for-line against decompiled v0.99.1 HauntedShip.cs.
/// </summary>
public sealed class HauntedShipV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    private static readonly MethodInfo? SwipeDamageGetter = AccessTools.PropertyGetter(typeof(HauntedShip), "SwipeDamage");
    private static readonly MethodInfo? StompDamageGetter = AccessTools.PropertyGetter(typeof(HauntedShip), "StompDamage");
    private static readonly MethodInfo? StompRepeatGetter = AccessTools.PropertyGetter(typeof(HauntedShip), "StompRepeat");
    private static readonly MethodInfo? SwipeMoveMethod = AccessTools.Method(typeof(HauntedShip), "SwipeMove", new[] { typeof(IReadOnlyList<Creature>) });
    private static readonly MethodInfo? StompMoveMethod = AccessTools.Method(typeof(HauntedShip), "StompMove", new[] { typeof(IReadOnlyList<Creature>) });

    public string HandlerId => "MONSTER.HAUNTED_SHIP@0.99.1";
    public string EntityId => "MONSTER.HAUNTED_SHIP";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(HauntedShip), "GenerateMoveStateMachine", Type.EmptyTypes) == null ||
            SwipeDamageGetter == null || StompDamageGetter == null || StompRepeatGetter == null ||
            SwipeMoveMethod == null || StompMoveMethod == null)
        {
            reason = "Missing HauntedShip members required for v0.99.1 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.Method(typeof(HauntedShip), "GenerateMoveStateMachine", Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(HauntedShipV0991Handler), nameof(BeforeGenerateMoveStateMachine)));
    }

    private static int GetRammingSpeedDamage() => AscensionHelper.GetValueIfAscension(AscensionLevel.DeadlyEnemies, 11, 10);

    private static bool BeforeGenerateMoveStateMachine(HauntedShip __instance, ref MonsterMoveStateMachine __result)
    {
        if (!_isActive())
        {
            return true;
        }

        int rammingDamage = GetRammingSpeedDamage();
        int swipeDamage = (int)SwipeDamageGetter!.Invoke(__instance, null)!;
        int stompDamage = (int)StompDamageGetter!.Invoke(__instance, null)!;
        int stompRepeat = (int)StompRepeatGetter!.Invoke(__instance, null)!;

        var rammingState = new MoveState("RAMMING_SPEED_MOVE", targets => RunHistoricalRammingSpeedMove(__instance, targets), new SingleAttackIntent(rammingDamage), new StatusIntent(2));
        var swipeState = new MoveState("SWIPE_MOVE", targets => (Task)SwipeMoveMethod!.Invoke(__instance, new object[] { targets })!, new SingleAttackIntent(swipeDamage));
        var stompState = new MoveState("STOMP_MOVE", targets => (Task)StompMoveMethod!.Invoke(__instance, new object[] { targets })!, new MultiAttackIntent(stompDamage, stompRepeat));
        var hauntState = new MoveState("HAUNT_MOVE", targets => RunHistoricalHauntMove(__instance, targets), new DebuffIntent());

        var randBranch = new RandomBranchState("RAND");
        randBranch.AddBranch(rammingState, MoveRepeatType.CannotRepeat, () => (__instance.CombatState?.RoundNumber ?? 1) % 2 != 0 ? 1 : 0);
        randBranch.AddBranch(swipeState, MoveRepeatType.CannotRepeat, () => (__instance.CombatState?.RoundNumber ?? 1) % 2 != 0 ? 1 : 0);
        randBranch.AddBranch(stompState, MoveRepeatType.CannotRepeat, () => (__instance.CombatState?.RoundNumber ?? 1) % 2 != 0 ? 1 : 0);
        randBranch.AddBranch(hauntState, MoveRepeatType.UseOnlyOnce, () => (__instance.CombatState?.RoundNumber ?? 1) % 2 == 0 ? 1 : 0);

        rammingState.FollowUpState = randBranch;
        swipeState.FollowUpState = randBranch;
        stompState.FollowUpState = randBranch;
        hauntState.FollowUpState = randBranch;

        __result = new MonsterMoveStateMachine(
            new MonsterState[] { randBranch, rammingState, swipeState, stompState, hauntState },
            rammingState);
        return false;
    }

    private static async Task RunHistoricalRammingSpeedMove(HauntedShip monster, IReadOnlyList<Creature> targets)
    {
        await DamageCmd.Attack(GetRammingSpeedDamage())
            .FromMonster(monster)
            .WithAttackerAnim("Attack", 0.15f)
            .WithHitFx("vfx/vfx_attack_blunt")
            .Execute(null);
        await CardPileCmd.AddToCombatAndPreview<Wound>(targets, PileType.Discard, 2, null);
    }

    private static async Task RunHistoricalHauntMove(HauntedShip monster, IReadOnlyList<Creature> targets)
    {
        await CreatureCmd.TriggerAnim(monster.Creature, "Cast", 0f);
        await Cmd.Wait(0.6f);
        VfxCmd.PlayOnCreatureCenter(monster.Creature, "vfx/vfx_spooky_scream");
        await Cmd.CustomScaledWait(0.2f, 0.5f);
        await PowerCmd.Apply<WeakPower>(new ThrowingPlayerChoiceContext(), targets, 2m, monster.Creature, null);
        await PowerCmd.Apply<FrailPower>(new ThrowingPlayerChoiceContext(), targets, 2m, monster.Creature, null);
        await PowerCmd.Apply<VulnerablePower>(new ThrowingPlayerChoiceContext(), targets, 2m, monster.Creature, null);
    }
}

/// <summary>
/// v0.103.2 -> v0.99.1: Living Fog's BloatMove increments BloatAmount by +1 (up to 5) each time it is used,
/// summoning 1 -> 2 -> 3 -> 4 -> 5 Gas Bombs instead of always summoning 1.
/// Verified line-for-line against decompiled v0.99.1 LivingFog.cs.
/// </summary>
public sealed class LivingFogV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;
    private static readonly PropertyInfo? BloatAmountProp = AccessTools.Property(typeof(LivingFog), "BloatAmount");
    private static readonly MethodInfo? BloatDamageGetter = AccessTools.PropertyGetter(typeof(LivingFog), "BloatDamage");

    public string HandlerId => "MONSTER.LIVING_FOG@0.99.1";
    public string EntityId => "MONSTER.LIVING_FOG";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(LivingFog), "BloatMove", new[] { typeof(IReadOnlyList<Creature>) }) == null ||
            BloatAmountProp == null ||
            BloatDamageGetter == null)
        {
            reason = "Missing LivingFog members required for v0.99.1 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.Method(typeof(LivingFog), "BloatMove", new[] { typeof(IReadOnlyList<Creature>) })!,
            prefix: new HarmonyMethod(typeof(LivingFogV0991Handler), nameof(BeforeBloatMove)));
    }

    private static bool BeforeBloatMove(LivingFog __instance, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalBloatMove(__instance);
        return false;
    }

    private static async Task RunHistoricalBloatMove(LivingFog monster)
    {
        SfxCmd.Play("event:/sfx/enemy/enemy_attacks/living_fog/living_fog_summon");
        await CreatureCmd.TriggerAnim(monster.Creature, "SpawnBomb", 0.35f);

        int count = (int)(BloatAmountProp!.GetValue(monster) ?? 1);
        for (int i = 0; i < count; i++)
        {
            string? nextSlot = monster.CombatState!.Encounter?.GetNextSlot(monster.CombatState);
            if (!string.IsNullOrEmpty(nextSlot))
            {
                SfxCmd.Play("event:/sfx/enemy/enemy_attacks/living_fog/living_fog_minion_appear");
                await CreatureCmd.Add<GasBomb>(monster.CombatState, nextSlot);
            }
        }

        BloatAmountProp.SetValue(monster, Math.Min(count + 1, 5));

        int bloatDamage = (int)BloatDamageGetter!.Invoke(monster, null)!;
        await DamageCmd.Attack(bloatDamage)
            .FromMonster(monster)
            .WithAttackerAnim("Attack", 0.1f)
            .WithAttackerFx(null, "event:/sfx/enemy/enemy_attacks/living_fog/living_fog_attack_blow")
            .WithHitVfxNode(_ => NGaseousImpactVfx.Create(CombatSide.Player, monster.CombatState!, new Color("#402f45")))
            .Execute(null);
    }
}

/// <summary>
/// v0.103.2 -> v0.99.1: Skulking Colony has 79(A8:84) HP (via DataMonsterPatcher), starts with Hardened Shell 20,
/// and loops Smash (9/A9:11 + 4 Dazed) -> Zoom (16/A9:17) -> Inertia (10/A8:13 Block + 3 Strength) ->
/// Super Crab (6/A9:7 x2).
/// Coexists cleanly with SkulkingColonyV01032Handler in a 3-era timeline.
/// Verified line-for-line against decompiled v0.99.1 SkulkingColony.cs.
/// </summary>
public sealed class SkulkingColonyV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "MONSTER.SKULKING_COLONY@0.99.1";
    public string EntityId => "MONSTER.SKULKING_COLONY";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(SkulkingColony), "GenerateMoveStateMachine", Type.EmptyTypes) == null)
        {
            reason = "Missing SkulkingColony.GenerateMoveStateMachine.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.Method(typeof(SkulkingColony), "GenerateMoveStateMachine", Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(SkulkingColonyV0991Handler), nameof(BeforeGenerateMoveStateMachine)));
    }

    private static int GetSmashDamage() => AscensionHelper.GetValueIfAscension(AscensionLevel.DeadlyEnemies, 11, 9);
    private static int GetZoomDamage() => AscensionHelper.GetValueIfAscension(AscensionLevel.DeadlyEnemies, 17, 16);
    private static int GetInertiaBlock() => AscensionHelper.GetValueIfAscension(AscensionLevel.ToughEnemies, 13, 10);
    private static int GetSuperCrabDamage() => AscensionHelper.GetValueIfAscension(AscensionLevel.DeadlyEnemies, 7, 6);

    private static bool BeforeGenerateMoveStateMachine(SkulkingColony __instance, ref MonsterMoveStateMachine __result)
    {
        if (!_isActive())
        {
            return true;
        }

        var inertiaState = new MoveState("INERTIA_MOVE", targets => RunHistoricalInertiaMove(__instance), new DefendIntent(), new BuffIntent());
        var zoomState = new MoveState("ZOOM_MOVE", targets => RunHistoricalZoomMove(__instance), new SingleAttackIntent(GetZoomDamage()));
        var superCrabState = new MoveState("SUPER_CRAB_MOVE", targets => RunHistoricalSuperCrabMove(__instance), new MultiAttackIntent(GetSuperCrabDamage(), 2));
        var smashState = new MoveState("SMASH_MOVE", targets => RunHistoricalSmashMove(__instance, targets), new SingleAttackIntent(GetSmashDamage()), new StatusIntent(4));

        smashState.FollowUpState = zoomState;
        zoomState.FollowUpState = inertiaState;
        inertiaState.FollowUpState = superCrabState;
        superCrabState.FollowUpState = smashState;

        __result = new MonsterMoveStateMachine(
            new MonsterState[] { inertiaState, zoomState, superCrabState, smashState },
            smashState);
        return false;
    }

    private static async Task RunHistoricalSmashMove(SkulkingColony monster, IReadOnlyList<Creature> targets)
    {
        await DamageCmd.Attack(GetSmashDamage())
            .FromMonster(monster)
            .WithAttackerAnim("AttackHeavy", 0.25f)
            .WithAttackerFx(null, "event:/sfx/enemy/enemy_attacks/skulking_colony/skulking_colony_kick")
            .WithHitFx("vfx/vfx_attack_blunt")
            .Execute(null);
        await CardPileCmd.AddToCombatAndPreview<Dazed>(targets, PileType.Discard, 4, null);
    }

    private static async Task RunHistoricalZoomMove(SkulkingColony monster)
    {
        await DamageCmd.Attack(GetZoomDamage())
            .FromMonster(monster)
            .WithAttackerAnim("AttackHeavy", 0.25f)
            .WithAttackerFx(null, "event:/sfx/enemy/enemy_attacks/skulking_colony/skulking_colony_kick")
            .WithHitFx("vfx/vfx_attack_slash")
            .Execute(null);
    }

    private static async Task RunHistoricalInertiaMove(SkulkingColony monster)
    {
        await CreatureCmd.TriggerAnim(monster.Creature, "AttackBuff", 0.5f);
        await CreatureCmd.GainBlock(monster.Creature, GetInertiaBlock(), ValueProp.Move, null);
        await PowerCmd.Apply<StrengthPower>(new ThrowingPlayerChoiceContext(), monster.Creature, 3m, monster.Creature, null);
    }

    private static async Task RunHistoricalSuperCrabMove(SkulkingColony monster)
    {
        await DamageCmd.Attack(GetSuperCrabDamage())
            .WithHitCount(2)
            .OnlyPlayAnimOnce()
            .FromMonster(monster)
            .WithAttackerAnim("AttackDouble", 0.45f)
            .WithAttackerFx(null, "event:/sfx/enemy/enemy_attacks/skulking_colony/skulking_colony_spin")
            .WithHitFx("vfx/vfx_attack_slash")
            .Execute(null);
    }
}

/// <summary>
/// v0.103.2 -> v0.99.1: Terror Eel deals 17(A9:19) Crash damage (via DataMonsterPatcher)
/// and Thrash grants 7 Vigor (instead of 6).
/// Verified line-for-line against decompiled v0.99.1 TerrorEel.cs.
/// </summary>
public sealed class TerrorEelV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;
    private static readonly MethodInfo? ThrashDamageGetter = AccessTools.PropertyGetter(typeof(TerrorEel), "ThrashDamage");
    private static readonly MethodInfo? ThrashRepeatGetter = AccessTools.PropertyGetter(typeof(TerrorEel), "ThrashRepeat");

    public string HandlerId => "MONSTER.TERROR_EEL@0.99.1";
    public string EntityId => "MONSTER.TERROR_EEL";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(TerrorEel), "ThrashMove", new[] { typeof(IReadOnlyList<Creature>) }) == null ||
            ThrashDamageGetter == null || ThrashRepeatGetter == null)
        {
            reason = "Missing TerrorEel.ThrashMove / ThrashDamage / ThrashRepeat.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.Method(typeof(TerrorEel), "ThrashMove", new[] { typeof(IReadOnlyList<Creature>) })!,
            prefix: new HarmonyMethod(typeof(TerrorEelV0991Handler), nameof(BeforeThrashMove)));
    }

    private static bool BeforeThrashMove(TerrorEel __instance, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalThrashMove(__instance);
        return false;
    }

    private static async Task RunHistoricalThrashMove(TerrorEel monster)
    {
        int dmg = (int)ThrashDamageGetter!.Invoke(monster, null)!;
        int rep = (int)ThrashRepeatGetter!.Invoke(monster, null)!;
        await DamageCmd.Attack(dmg)
            .WithHitCount(rep)
            .FromMonster(monster)
            .WithAttackerAnim("AttackTripleTrigger", 0.25f)
            .OnlyPlayAnimOnce()
            .WithAttackerFx(null, "event:/sfx/enemy/enemy_attacks/terror_eel/terror_eel_attack_multi")
            .WithHitFx("vfx/vfx_attack_slash")
            .Execute(null);
        await PowerCmd.Apply<VigorPower>(new ThrowingPlayerChoiceContext(), monster.Creature, 7m, monster.Creature, null);
    }
}

/// <summary>
/// v0.103.2 -> v0.99.1: Test Subject Phase 2 alternates Multi-Claw with Pounce (30/A9:32 single hit)
/// instead of looping Multi-Claw every single turn.
/// Verified line-for-line against decompiled v0.99.1 TestSubject.cs.
/// </summary>
public sealed class TestSubjectV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    private static readonly FieldInfo? DeadStateField = AccessTools.Field(typeof(TestSubject), "_deadState");
    private static readonly MethodInfo? RespawnsGetter = AccessTools.PropertyGetter(typeof(TestSubject), "Respawns");
    private static readonly MethodInfo? BiteDamageGetter = AccessTools.PropertyGetter(typeof(TestSubject), "BiteDamage");
    private static readonly MethodInfo? SkullBashDamageGetter = AccessTools.PropertyGetter(typeof(TestSubject), "SkullBashDamage");
    private static readonly MethodInfo? MultiClawDamageGetter = AccessTools.PropertyGetter(typeof(TestSubject), "MultiClawDamage");
    private static readonly MethodInfo? MultiClawTotalCountGetter = AccessTools.PropertyGetter(typeof(TestSubject), "MultiClawTotalCount");
    private static readonly MethodInfo? Phase3LacerateDamageGetter = AccessTools.PropertyGetter(typeof(TestSubject), "Phase3LacerateDamage");
    private static readonly MethodInfo? BigPounceDamageGetter = AccessTools.PropertyGetter(typeof(TestSubject), "BigPounceDamage");
    private static readonly MethodInfo? BurningGrowlBurnCountGetter = AccessTools.PropertyGetter(typeof(TestSubject), "BurningGrowlBurnCount");

    private static readonly MethodInfo? RespawnMoveMethod = AccessTools.Method(typeof(TestSubject), "RespawnMove", new[] { typeof(IReadOnlyList<Creature>) });
    private static readonly MethodInfo? BiteMoveMethod = AccessTools.Method(typeof(TestSubject), "BiteMove", new[] { typeof(IReadOnlyList<Creature>) });
    private static readonly MethodInfo? SkullBashMoveMethod = AccessTools.Method(typeof(TestSubject), "SkullBashMove", new[] { typeof(IReadOnlyList<Creature>) });
    private static readonly MethodInfo? MultiClawMoveMethod = AccessTools.Method(typeof(TestSubject), "MultiClawMove", new[] { typeof(IReadOnlyList<Creature>) });
    private static readonly MethodInfo? Phase3LacerateMoveMethod = AccessTools.Method(typeof(TestSubject), "Phase3LacerateMove", new[] { typeof(IReadOnlyList<Creature>) });
    private static readonly MethodInfo? BigPounceMoveMethod = AccessTools.Method(typeof(TestSubject), "BigPounceMove", new[] { typeof(IReadOnlyList<Creature>) });
    private static readonly MethodInfo? BurningGrowlMoveMethod = AccessTools.Method(typeof(TestSubject), "BurningGrowlMove", new[] { typeof(IReadOnlyList<Creature>) });

    public string HandlerId => "MONSTER.TEST_SUBJECT@0.99.1";
    public string EntityId => "MONSTER.TEST_SUBJECT";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(TestSubject), "GenerateMoveStateMachine", Type.EmptyTypes) == null ||
            DeadStateField == null || RespawnsGetter == null ||
            BiteDamageGetter == null || SkullBashDamageGetter == null || MultiClawDamageGetter == null ||
            MultiClawTotalCountGetter == null || Phase3LacerateDamageGetter == null ||
            BigPounceDamageGetter == null || BurningGrowlBurnCountGetter == null ||
            RespawnMoveMethod == null || BiteMoveMethod == null || SkullBashMoveMethod == null ||
            MultiClawMoveMethod == null || Phase3LacerateMoveMethod == null ||
            BigPounceMoveMethod == null || BurningGrowlMoveMethod == null)
        {
            reason = "Missing TestSubject members required for v0.99.1 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.Method(typeof(TestSubject), "GenerateMoveStateMachine", Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(TestSubjectV0991Handler), nameof(BeforeGenerateMoveStateMachine)));
    }

    private static int GetPounceDamage() => AscensionHelper.GetValueIfAscension(AscensionLevel.DeadlyEnemies, 32, 30);

    private static bool BeforeGenerateMoveStateMachine(TestSubject __instance, ref MonsterMoveStateMachine __result)
    {
        if (!_isActive())
        {
            return true;
        }

        int biteDmg = (int)BiteDamageGetter!.Invoke(__instance, null)!;
        int skullDmg = (int)SkullBashDamageGetter!.Invoke(__instance, null)!;
        int pounceDmg = GetPounceDamage();
        int multiClawDmg = (int)MultiClawDamageGetter!.Invoke(__instance, null)!;
        int lacerateDmg = (int)Phase3LacerateDamageGetter!.Invoke(__instance, null)!;
        int bigPounceDmg = (int)BigPounceDamageGetter!.Invoke(__instance, null)!;
        int burnCount = (int)BurningGrowlBurnCountGetter!.Invoke(__instance, null)!;

        var deadState = new MoveState("RESPAWN_MOVE", targets => (Task)RespawnMoveMethod!.Invoke(__instance, new object[] { targets })!, new HealIntent(), new BuffIntent())
        {
            MustPerformOnceBeforeTransitioning = true
        };
        DeadStateField!.SetValue(__instance, deadState);

        var biteState = new MoveState("BITE_MOVE", targets => (Task)BiteMoveMethod!.Invoke(__instance, new object[] { targets })!, new SingleAttackIntent(biteDmg));
        var skullBashState = new MoveState("SKULL_BASH_MOVE", targets => (Task)SkullBashMoveMethod!.Invoke(__instance, new object[] { targets })!, new SingleAttackIntent(skullDmg), new DebuffIntent());
        var pounceState = new MoveState("POUNCE_MOVE", targets => RunHistoricalPounceMove(__instance), new SingleAttackIntent(pounceDmg));
        var multiClawState = new MoveState("MULTI_CLAW_MOVE", targets => (Task)MultiClawMoveMethod!.Invoke(__instance, new object[] { targets })!, new MultiAttackIntent(multiClawDmg, () => (int)MultiClawTotalCountGetter!.Invoke(__instance, null)!));
        var phase3LacerateState = new MoveState("PHASE3_LACERATE_MOVE", targets => (Task)Phase3LacerateMoveMethod!.Invoke(__instance, new object[] { targets })!, new MultiAttackIntent(lacerateDmg, 3));
        var bigPounceState = new MoveState("BIG_POUNCE", targets => (Task)BigPounceMoveMethod!.Invoke(__instance, new object[] { targets })!, new SingleAttackIntent(bigPounceDmg));
        var burningGrowlState = new MoveState("BURNING_GROWL_MOVE", targets => (Task)BurningGrowlMoveMethod!.Invoke(__instance, new object[] { targets })!, new StatusIntent(burnCount), new BuffIntent());

        var reviveBranch = new ConditionalBranchState("REVIVE_BRANCH");

        biteState.FollowUpState = skullBashState;
        skullBashState.FollowUpState = biteState;

        pounceState.FollowUpState = multiClawState;
        multiClawState.FollowUpState = pounceState;

        phase3LacerateState.FollowUpState = bigPounceState;
        bigPounceState.FollowUpState = burningGrowlState;
        burningGrowlState.FollowUpState = phase3LacerateState;

        deadState.FollowUpState = reviveBranch;
        reviveBranch.AddState(multiClawState, () => (int)RespawnsGetter!.Invoke(__instance, null)! < 2);
        reviveBranch.AddState(phase3LacerateState, () => (int)RespawnsGetter!.Invoke(__instance, null)! >= 2);

        __result = new MonsterMoveStateMachine(
            new MonsterState[]
            {
                deadState, biteState, skullBashState, pounceState, multiClawState,
                phase3LacerateState, bigPounceState, burningGrowlState, reviveBranch
            },
            biteState);
        return false;
    }

    private static async Task RunHistoricalPounceMove(TestSubject monster)
    {
        await DamageCmd.Attack(GetPounceDamage())
            .FromMonster(monster)
            .WithAttackerAnim("BiteTrigger", 0.25f)
            .WithAttackerFx(null, "event:/sfx/enemy/enemy_attacks/test_subject/test_subject_bite")
            .WithHitFx("vfx/vfx_attack_blunt")
            .Execute(null);
    }
}

/// <summary>
/// v0.103.2 -> v0.99.1: The Forgotten's Dread deals flat 15(A9:17) damage without scaling with Dexterity
/// (instead of 13(A9:15) + Creature.GetPowerAmount&lt;DexterityPower&gt;()).
/// Uses a Prefix so canonical/UI reads never dereference a null Creature.
/// Verified line-for-line against decompiled v0.99.1 TheForgotten.cs.
/// </summary>
public sealed class TheForgottenV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "MONSTER.THE_FORGOTTEN@0.99.1";
    public string EntityId => "MONSTER.THE_FORGOTTEN";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(TheForgotten), "DreadDamage") == null)
        {
            reason = "Missing TheForgotten.DreadDamage.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(TheForgotten), "DreadDamage")!,
            prefix: new HarmonyMethod(typeof(TheForgottenV0991Handler), nameof(BeforeDreadDamage)));
    }

    private static bool BeforeDreadDamage(TheForgotten __instance, ref int __result)
    {
        if (!PreviewOverrideScope.IsVersionActiveForEntity(__instance, "MONSTER.THE_FORGOTTEN", _isActive, "0.99.1"))
        {
            return true;
        }

        __result = AscensionHelper.GetValueIfAscension(AscensionLevel.DeadlyEnemies, 17, 15);
        return false;
    }
}
