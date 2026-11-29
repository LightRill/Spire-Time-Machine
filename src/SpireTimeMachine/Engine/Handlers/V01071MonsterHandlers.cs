using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Commands.Builders;
using MegaCrit.Sts2.Core.Entities.Ascension;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Encounters;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.MonsterMoves;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;
using MegaCrit.Sts2.Core.MonsterMoves.MonsterMoveStateMachine;
using MegaCrit.Sts2.Core.ValueProps;

namespace SpireTimeMachine.Engine.Handlers;

/// <summary>
/// v0.107.1 -> v0.103.2: Reverts AxebotsNormal back to a 2-Axebot encounter (using auto-layout
/// since live axebots_normal.tscn only retains the 'front' slot) and restores v0.103.2 Axebot AI:
/// random branch among One-Two (5/6 x2), Sharpen (+4 Str, CannotRepeat), and Hammer Uppercut
/// (8/10 dmg + 1 Weak + 1 Frail), with Boot Up granting 10 Block + 1 Str on respawn.
/// Verified line-for-line against decompiled v0.103.2 Axebot.cs &amp; AxebotsNormal.cs.
/// </summary>
public sealed class AxebotV01032Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    private static readonly FieldInfo? StockOverrideField = AccessTools.Field(typeof(Axebot), "_stockOverrideAmount");
    private static readonly MethodInfo? OneTwoDamageGetter = AccessTools.PropertyGetter(typeof(Axebot), "OneTwoDamage");
    private static readonly MethodInfo? HammerUppercutDamageGetter = AccessTools.PropertyGetter(typeof(Axebot), "HammerUppercutDamage");
    private static readonly MethodInfo? OneTwoMoveMethod = AccessTools.Method(typeof(Axebot), "OneTwoMove", new[] { typeof(IReadOnlyList<Creature>) });

    public string HandlerId => "MONSTER.AXEBOT@0.103.2";
    public string EntityId => "MONSTER.AXEBOT";
    public string TargetVersion => "0.103.2";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.PropertyGetter(typeof(AxebotsNormal), nameof(AxebotsNormal.HasScene)) == null ||
            AccessTools.PropertyGetter(typeof(AxebotsNormal), nameof(AxebotsNormal.Slots)) == null ||
            AccessTools.Method(typeof(AxebotsNormal), "GenerateMonsters", Type.EmptyTypes) == null ||
            AccessTools.Method(typeof(EncounterModel), nameof(EncounterModel.GetCameraScaling), Type.EmptyTypes) == null ||
            AccessTools.Method(typeof(Axebot), "GenerateMoveStateMachine", Type.EmptyTypes) == null ||
            StockOverrideField == null ||
            OneTwoDamageGetter == null ||
            HammerUppercutDamageGetter == null ||
            OneTwoMoveMethod == null)
        {
            reason = "Missing Axebot / AxebotsNormal members required for v0.103.2 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(AxebotsNormal), nameof(AxebotsNormal.HasScene))!,
            postfix: new HarmonyMethod(typeof(AxebotV01032Handler), nameof(AfterHasScene)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(AxebotsNormal), nameof(AxebotsNormal.Slots))!,
            postfix: new HarmonyMethod(typeof(AxebotV01032Handler), nameof(AfterSlots)));
        harmony.Patch(
            AccessTools.Method(typeof(AxebotsNormal), "GenerateMonsters", Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(AxebotV01032Handler), nameof(BeforeGenerateMonsters)));
        harmony.Patch(
            AccessTools.Method(typeof(EncounterModel), nameof(EncounterModel.GetCameraScaling), Type.EmptyTypes)!,
            postfix: new HarmonyMethod(typeof(AxebotV01032Handler), nameof(AfterGetCameraScaling)));
        harmony.Patch(
            AccessTools.Method(typeof(Axebot), "GenerateMoveStateMachine", Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(AxebotV01032Handler), nameof(BeforeGenerateMoveStateMachine)));
    }

    private static void AfterHasScene(ref bool __result)
    {
        if (_isActive())
        {
            // Live axebots_normal.tscn removed the 'back' marker; auto-layout spaces both Axebots cleanly.
            __result = false;
        }
    }

    private static void AfterSlots(ref IReadOnlyList<string> __result)
    {
        if (_isActive())
        {
            __result = Array.Empty<string>();
        }
    }

    private static bool BeforeGenerateMonsters(ref IReadOnlyList<(MonsterModel, string?)> __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = new (MonsterModel, string?)[]
        {
            (ModelDb.Monster<Axebot>().ToMutable(), null),
            (ModelDb.Monster<Axebot>().ToMutable(), null)
        };
        return false;
    }

    private static void AfterGetCameraScaling(EncounterModel __instance, ref float __result)
    {
        if (__instance is AxebotsNormal && _isActive())
        {
            __result = 0.9f;
        }
    }

    private static bool BeforeGenerateMoveStateMachine(Axebot __instance, ref MonsterMoveStateMachine __result)
    {
        if (!_isActive())
        {
            return true;
        }

        int oneTwoDamage = (int)OneTwoDamageGetter!.Invoke(__instance, null)!;
        int uppercutDamage = (int)HammerUppercutDamageGetter!.Invoke(__instance, null)!;

        var bootUpState = new MoveState("BOOT_UP_MOVE", targets => RunHistoricalBootUpMove(__instance), new DefendIntent(), new BuffIntent());
        var oneTwoState = new MoveState("ONE_TWO_MOVE", targets => (Task)OneTwoMoveMethod!.Invoke(__instance, new object[] { targets })!, new MultiAttackIntent(oneTwoDamage, 2));
        var sharpenState = new MoveState("SHARPEN_MOVE", targets => RunSharpenMove(__instance), new BuffIntent());
        var uppercutState = new MoveState("HAMMER_UPPERCUT_MOVE", targets => RunHistoricalHammerUppercutMove(__instance, targets), new SingleAttackIntent(uppercutDamage), new DebuffIntent());

        var randomBranch = new RandomBranchState("RAND_MOVE");
        randomBranch.AddBranch(oneTwoState, 2);
        randomBranch.AddBranch(sharpenState, MoveRepeatType.CannotRepeat);
        randomBranch.AddBranch(uppercutState, 2);

        bootUpState.FollowUpState = randomBranch;
        oneTwoState.FollowUpState = randomBranch;
        sharpenState.FollowUpState = randomBranch;
        uppercutState.FollowUpState = randomBranch;

        bool isRespawn = ((int?)StockOverrideField!.GetValue(__instance)).HasValue;
        __result = new MonsterMoveStateMachine(
            new MonsterState[] { bootUpState, oneTwoState, sharpenState, uppercutState, randomBranch },
            isRespawn ? bootUpState : randomBranch);
        return false;
    }

    private static async Task RunHistoricalBootUpMove(Axebot monster)
    {
        SfxCmd.Play("event:/sfx/enemy/enemy_attacks/axebot/axebot_buff");
        await CreatureCmd.TriggerAnim(monster.Creature, "sharpen", 0.3f);
        await Cmd.Wait(0.25f);
        await CreatureCmd.GainBlock(monster.Creature, 10m, ValueProp.Move, null);
        await PowerCmd.Apply<StrengthPower>(new ThrowingPlayerChoiceContext(), monster.Creature, 1m, monster.Creature, null);
    }

    private static async Task RunSharpenMove(Axebot monster)
    {
        SfxCmd.Play("event:/sfx/enemy/enemy_attacks/axebot/axebot_buff");
        await CreatureCmd.TriggerAnim(monster.Creature, "sharpen", 0.3f);
        await PowerCmd.Apply<StrengthPower>(new ThrowingPlayerChoiceContext(), monster.Creature, 4m, monster.Creature, null);
    }

    private static async Task RunHistoricalHammerUppercutMove(Axebot monster, IReadOnlyList<Creature> targets)
    {
        int uppercutDamage = (int)HammerUppercutDamageGetter!.Invoke(monster, null)!;
        await DamageCmd.Attack(uppercutDamage)
            .FromMonster(monster)
            .WithAttackerAnim("uppercut", 0.8f)
            .WithAttackerFx(null, "event:/sfx/enemy/enemy_attacks/axebot/axebot_attack_spin")
            .WithHitFx("vfx/vfx_attack_blunt")
            .Execute(null);
        await PowerCmd.Apply<WeakPower>(new ThrowingPlayerChoiceContext(), targets, 1m, monster.Creature, null);
        await PowerCmd.Apply<FrailPower>(new ThrowingPlayerChoiceContext(), targets, 1m, monster.Creature, null);
    }
}

/// <summary>
/// v0.107.1 -> v0.103.2: Restores pre-rework Infested Prism: 200(215) HP, Jab 22(24),
/// Radiate 16(18) dmg + 16(18) Block, Whirlwind 9(10) x3, Pulsate 20(22) Block + 4(5) Strength (no attack),
/// and pre-rework VitalSparkPower (first unblocked Attack each turn grants attacker +1 Energy; no Tainted).
/// Verified line-for-line against decompiled v0.103.2 InfestedPrism.cs &amp; VitalSparkPower.cs.
/// </summary>
public sealed class InfestedPrismV01032Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;
    private static readonly ConditionalWeakTable<VitalSparkPower, HashSet<Player>> TriggeredPlayers = new();

    private static readonly MethodInfo? JabDamageGetter = AccessTools.PropertyGetter(typeof(InfestedPrism), "JabDamage");
    private static readonly MethodInfo? WhirlwindDamageGetter = AccessTools.PropertyGetter(typeof(InfestedPrism), "WhirlwindDamage");
    private static readonly MethodInfo? WhirlwindRepeatGetter = AccessTools.PropertyGetter(typeof(InfestedPrism), "WhirlwindRepeat");
    private static readonly MethodInfo? JabMoveMethod = AccessTools.Method(typeof(InfestedPrism), "JabMove", new[] { typeof(IReadOnlyList<Creature>) });
    private static readonly MethodInfo? WhirlwindMoveMethod = AccessTools.Method(typeof(InfestedPrism), "WhirlwindMove", new[] { typeof(IReadOnlyList<Creature>) });

    public string HandlerId => "MONSTER.INFESTED_PRISM@0.103.2";
    public string EntityId => "MONSTER.INFESTED_PRISM";
    public string TargetVersion => "0.103.2";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(InfestedPrism), nameof(InfestedPrism.AfterAddedToRoom), Type.EmptyTypes) == null ||
            AccessTools.Method(typeof(InfestedPrism), "GenerateMoveStateMachine", Type.EmptyTypes) == null ||
            AccessTools.PropertyGetter(typeof(VitalSparkPower), "CanonicalVars") == null ||
            AccessTools.PropertyGetter(typeof(VitalSparkPower), "ExtraHoverTips") == null ||
            AccessTools.Method(typeof(VitalSparkPower), nameof(VitalSparkPower.BeforeCombatStart), Type.EmptyTypes) == null ||
            AccessTools.Method(typeof(VitalSparkPower), nameof(VitalSparkPower.AfterCardEnteredCombat), new[] { typeof(CardModel) }) == null ||
            AccessTools.Method(typeof(VitalSparkPower), nameof(VitalSparkPower.AfterCardPlayed), new[] { typeof(PlayerChoiceContext), typeof(CardPlay) }) == null ||
            AccessTools.Method(typeof(VitalSparkPower), nameof(VitalSparkPower.AfterRemoved), new[] { typeof(Creature) }) == null ||
            AccessTools.Method(typeof(VitalSparkPower), nameof(VitalSparkPower.AfterPowerAmountChanged), new[] { typeof(PlayerChoiceContext), typeof(PowerModel), typeof(decimal), typeof(Creature), typeof(CardModel) }) == null ||
            AccessTools.Method(typeof(AbstractModel), nameof(AbstractModel.AfterDamageReceived), new[] { typeof(PlayerChoiceContext), typeof(Creature), typeof(DamageResult), typeof(ValueProp), typeof(Creature), typeof(CardModel) }) == null ||
            AccessTools.Method(typeof(AbstractModel), nameof(AbstractModel.BeforeSideTurnStart), new[] { typeof(PlayerChoiceContext), typeof(CombatSide), typeof(IReadOnlyList<Creature>), typeof(ICombatState) }) == null ||
            JabDamageGetter == null || WhirlwindDamageGetter == null || WhirlwindRepeatGetter == null ||
            JabMoveMethod == null || WhirlwindMoveMethod == null)
        {
            reason = "Missing InfestedPrism / VitalSparkPower members for v0.103.2 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.Method(typeof(InfestedPrism), nameof(InfestedPrism.AfterAddedToRoom), Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(InfestedPrismV01032Handler), nameof(BeforeAfterAddedToRoom)));
        harmony.Patch(
            AccessTools.Method(typeof(InfestedPrism), "GenerateMoveStateMachine", Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(InfestedPrismV01032Handler), nameof(BeforeGenerateMoveStateMachine)));

        harmony.Patch(
            AccessTools.PropertyGetter(typeof(VitalSparkPower), "CanonicalVars")!,
            prefix: new HarmonyMethod(typeof(InfestedPrismV01032Handler), nameof(BeforeVitalSparkCanonicalVars)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(VitalSparkPower), "ExtraHoverTips")!,
            prefix: new HarmonyMethod(typeof(InfestedPrismV01032Handler), nameof(BeforeVitalSparkExtraHoverTips)));
        harmony.Patch(
            AccessTools.Method(typeof(VitalSparkPower), nameof(VitalSparkPower.BeforeCombatStart), Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(InfestedPrismV01032Handler), nameof(SuppressVitalSparkTask)));
        harmony.Patch(
            AccessTools.Method(typeof(VitalSparkPower), nameof(VitalSparkPower.AfterCardEnteredCombat), new[] { typeof(CardModel) })!,
            prefix: new HarmonyMethod(typeof(InfestedPrismV01032Handler), nameof(SuppressVitalSparkTask)));
        harmony.Patch(
            AccessTools.Method(typeof(VitalSparkPower), nameof(VitalSparkPower.AfterCardPlayed), new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })!,
            prefix: new HarmonyMethod(typeof(InfestedPrismV01032Handler), nameof(SuppressVitalSparkTask)));
        harmony.Patch(
            AccessTools.Method(typeof(VitalSparkPower), nameof(VitalSparkPower.AfterRemoved), new[] { typeof(Creature) })!,
            prefix: new HarmonyMethod(typeof(InfestedPrismV01032Handler), nameof(SuppressVitalSparkTask)));
        harmony.Patch(
            AccessTools.Method(typeof(VitalSparkPower), nameof(VitalSparkPower.AfterPowerAmountChanged), new[] { typeof(PlayerChoiceContext), typeof(PowerModel), typeof(decimal), typeof(Creature), typeof(CardModel) })!,
            prefix: new HarmonyMethod(typeof(InfestedPrismV01032Handler), nameof(SuppressVitalSparkTask)));

        harmony.Patch(
            AccessTools.Method(typeof(AbstractModel), nameof(AbstractModel.AfterDamageReceived), new[] { typeof(PlayerChoiceContext), typeof(Creature), typeof(DamageResult), typeof(ValueProp), typeof(Creature), typeof(CardModel) })!,
            prefix: new HarmonyMethod(typeof(InfestedPrismV01032Handler), nameof(BeforeAbstractAfterDamageReceived)));
        harmony.Patch(
            AccessTools.Method(typeof(AbstractModel), nameof(AbstractModel.BeforeSideTurnStart), new[] { typeof(PlayerChoiceContext), typeof(CombatSide), typeof(IReadOnlyList<Creature>), typeof(ICombatState) })!,
            prefix: new HarmonyMethod(typeof(InfestedPrismV01032Handler), nameof(BeforeAbstractBeforeSideTurnStart)));
    }

    private static int GetRadiateDamage() => AscensionHelper.GetValueIfAscension(AscensionLevel.DeadlyEnemies, 18, 16);
    private static int GetRadiateBlock() => AscensionHelper.GetValueIfAscension(AscensionLevel.DeadlyEnemies, 18, 16);
    private static int GetPulsateBlock() => AscensionHelper.GetValueIfAscension(AscensionLevel.ToughEnemies, 22, 20);
    private static int GetPulsateStrength() => AscensionHelper.GetValueIfAscension(AscensionLevel.DeadlyEnemies, 5, 4);

    private static bool BeforeAfterAddedToRoom(InfestedPrism __instance, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalAfterAddedToRoom(__instance);
        return false;
    }

    private static async Task RunHistoricalAfterAddedToRoom(InfestedPrism monster)
    {
        await PowerCmd.Apply<VitalSparkPower>(new ThrowingPlayerChoiceContext(), monster.Creature, 1m, monster.Creature, null);
    }

    private static bool BeforeGenerateMoveStateMachine(InfestedPrism __instance, ref MonsterMoveStateMachine __result)
    {
        if (!_isActive())
        {
            return true;
        }

        int jabDamage = (int)JabDamageGetter!.Invoke(__instance, null)!;
        int radiateDamage = GetRadiateDamage();
        int whirlwindDamage = (int)WhirlwindDamageGetter!.Invoke(__instance, null)!;
        int whirlwindRepeat = (int)WhirlwindRepeatGetter!.Invoke(__instance, null)!;

        var jabState = new MoveState("JAB_MOVE", targets => (Task)JabMoveMethod!.Invoke(__instance, new object[] { targets })!, new SingleAttackIntent(jabDamage));
        var radiateState = new MoveState("RADIATE_MOVE", targets => RunHistoricalRadiateMove(__instance), new SingleAttackIntent(radiateDamage), new DefendIntent());
        var whirlwindState = new MoveState("WHIRLWIND_MOVE", targets => (Task)WhirlwindMoveMethod!.Invoke(__instance, new object[] { targets })!, new MultiAttackIntent(whirlwindDamage, whirlwindRepeat));
        var pulsateState = new MoveState("PULSATE_MOVE", targets => RunHistoricalPulsateMove(__instance), new BuffIntent(), new DefendIntent());

        jabState.FollowUpState = radiateState;
        radiateState.FollowUpState = whirlwindState;
        whirlwindState.FollowUpState = pulsateState;
        pulsateState.FollowUpState = jabState;

        __result = new MonsterMoveStateMachine(
            new MonsterState[] { jabState, radiateState, whirlwindState, pulsateState },
            jabState);
        return false;
    }

    private static async Task RunHistoricalRadiateMove(InfestedPrism monster)
    {
        await DamageCmd.Attack(GetRadiateDamage())
            .FromMonster(monster)
            .WithAttackerAnim("AttackBlock", 0.25f)
            .WithAttackerFx(null, "event:/sfx/enemy/enemy_attacks/infested_prisms/infested_prisms_attack_defend")
            .WithHitFx("vfx/vfx_attack_slash")
            .Execute(null);
        await CreatureCmd.GainBlock(monster.Creature, GetRadiateBlock(), ValueProp.Move, null);
    }

    private static async Task RunHistoricalPulsateMove(InfestedPrism monster)
    {
        SfxCmd.Play("event:/sfx/enemy/enemy_attacks/infested_prisms/infested_prisms_buff");
        await CreatureCmd.TriggerAnim(monster.Creature, "Cast", 0.6f);
        await CreatureCmd.GainBlock(monster.Creature, GetPulsateBlock(), ValueProp.Move, null);
        await PowerCmd.Apply<StrengthPower>(new ThrowingPlayerChoiceContext(), monster.Creature, GetPulsateStrength(), monster.Creature, null);
    }

    private static bool BeforeVitalSparkCanonicalVars(VitalSparkPower __instance, ref IEnumerable<DynamicVar> __result)
    {
        if (!PreviewOverrideScope.IsVersionActiveForEntity(__instance, "MONSTER.INFESTED_PRISM", _isActive, "0.103.2"))
        {
            return true;
        }

        __result = new DynamicVar[] { new EnergyVar(1) };
        return false;
    }

    private static bool BeforeVitalSparkExtraHoverTips(VitalSparkPower __instance, ref IEnumerable<IHoverTip> __result)
    {
        if (!PreviewOverrideScope.IsVersionActiveForEntity(__instance, "MONSTER.INFESTED_PRISM", _isActive, "0.103.2"))
        {
            return true;
        }

        __result = new IHoverTip[] { HoverTipFactory.ForEnergy(__instance) };
        return false;
    }

    private static bool SuppressVitalSparkTask(ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = Task.CompletedTask;
        return false;
    }

    private static bool BeforeAbstractAfterDamageReceived(
        AbstractModel __instance,
        Creature target,
        DamageResult result,
        ValueProp props,
        Creature? dealer,
        ref Task __result)
    {
        if (__instance is not VitalSparkPower power || !_isActive())
        {
            return true;
        }

        __result = RunHistoricalVitalSparkDamage(power, target, result, props, dealer);
        return false;
    }

    private static async Task RunHistoricalVitalSparkDamage(
        VitalSparkPower power,
        Creature target,
        DamageResult result,
        ValueProp props,
        Creature? dealer)
    {
        if (target != power.Owner || dealer == null || !props.IsPoweredAttack() || result.WasFullyBlocked)
        {
            return;
        }

        Creature attacker = dealer;
        if (dealer.Monster is Osty && dealer.PetOwner != null)
        {
            attacker = dealer.PetOwner.Creature;
        }

        if (attacker.Player == null)
        {
            return;
        }

        HashSet<Player> triggered = TriggeredPlayers.GetOrCreateValue(power);
        if (triggered.Add(attacker.Player))
        {
            AccessTools.Method(typeof(PowerModel), "Flash", Type.EmptyTypes)?.Invoke(power, null);
            int energy = power.DynamicVars.TryGetValue("Energy", out DynamicVar? dv) ? dv.IntValue : 1;
            await PlayerCmd.GainEnergy(energy, attacker.Player);
        }
    }

    private static bool BeforeAbstractBeforeSideTurnStart(AbstractModel __instance, CombatSide side, ref Task __result)
    {
        if (__instance is not VitalSparkPower power || !_isActive())
        {
            return true;
        }

        if (side == CombatSide.Enemy && TriggeredPlayers.TryGetValue(power, out HashSet<Player>? set))
        {
            set.Clear();
        }

        __result = Task.CompletedTask;
        return false;
    }
}

/// <summary>
/// v0.107.1 -> v0.103.2: Skulking Colony has 70(75) HP &amp; A9 +3 Inertia Str (via DataMonsterPatcher),
/// starts with Hardened Shell 15 (instead of 20), opens with Smash 12(13) -> Zoom 14(16) + 10(13) Block ->
/// Inertia -> Piercing Stabs.
/// Verified line-for-line against decompiled v0.103.2 SkulkingColony.cs.
/// </summary>
public sealed class SkulkingColonyV01032Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    private static readonly MethodInfo? InertiaDamageGetter = AccessTools.PropertyGetter(typeof(SkulkingColony), "InertiaDamage");
    private static readonly MethodInfo? ZoomDamageGetter = AccessTools.PropertyGetter(typeof(SkulkingColony), "ZoomDamage");
    private static readonly MethodInfo? PiercingStabsDamageGetter = AccessTools.PropertyGetter(typeof(SkulkingColony), "PiercingStabsDamage");
    private static readonly MethodInfo? PiercingStabsRepeatGetter = AccessTools.PropertyGetter(typeof(SkulkingColony), "PiercingStabsRepeat");
    private static readonly MethodInfo? InertiaMoveMethod = AccessTools.Method(typeof(SkulkingColony), "InertiaMove", new[] { typeof(IReadOnlyList<Creature>) });
    private static readonly MethodInfo? PiercingStabsMoveMethod = AccessTools.Method(typeof(SkulkingColony), "PiercingStabsMove", new[] { typeof(IReadOnlyList<Creature>) });

    public string HandlerId => "MONSTER.SKULKING_COLONY@0.103.2";
    public string EntityId => "MONSTER.SKULKING_COLONY";
    public string TargetVersion => "0.103.2";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(SkulkingColony), nameof(SkulkingColony.AfterAddedToRoom), Type.EmptyTypes) == null ||
            AccessTools.Method(typeof(SkulkingColony), "GenerateMoveStateMachine", Type.EmptyTypes) == null ||
            InertiaDamageGetter == null || ZoomDamageGetter == null ||
            PiercingStabsDamageGetter == null || PiercingStabsRepeatGetter == null ||
            InertiaMoveMethod == null || PiercingStabsMoveMethod == null)
        {
            reason = "Missing SkulkingColony members required for v0.103.2 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.Method(typeof(SkulkingColony), nameof(SkulkingColony.AfterAddedToRoom), Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(SkulkingColonyV01032Handler), nameof(BeforeAfterAddedToRoom)));
        harmony.Patch(
            AccessTools.Method(typeof(SkulkingColony), "GenerateMoveStateMachine", Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(SkulkingColonyV01032Handler), nameof(BeforeGenerateMoveStateMachine)));
    }

    private static int GetSmashDamage() => AscensionHelper.GetValueIfAscension(AscensionLevel.DeadlyEnemies, 13, 12);
    private static int GetZoomBlock() => AscensionHelper.GetValueIfAscension(AscensionLevel.ToughEnemies, 13, 10);

    private static bool BeforeAfterAddedToRoom(SkulkingColony __instance, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = PowerCmd.Apply<HardenedShellPower>(new ThrowingPlayerChoiceContext(), __instance.Creature, 15m, __instance.Creature, null);
        return false;
    }

    private static bool BeforeGenerateMoveStateMachine(SkulkingColony __instance, ref MonsterMoveStateMachine __result)
    {
        if (!_isActive())
        {
            return true;
        }

        int smashDamage = GetSmashDamage();
        int zoomDamage = (int)ZoomDamageGetter!.Invoke(__instance, null)!;
        int inertiaDamage = (int)InertiaDamageGetter!.Invoke(__instance, null)!;
        int stabsDamage = (int)PiercingStabsDamageGetter!.Invoke(__instance, null)!;
        int stabsRepeat = (int)PiercingStabsRepeatGetter!.Invoke(__instance, null)!;

        var smashState = new MoveState("SMASH_MOVE", targets => RunSmashMove(__instance), new SingleAttackIntent(smashDamage));
        var zoomState = new MoveState("ZOOM_MOVE", targets => RunHistoricalZoomMove(__instance), new SingleAttackIntent(zoomDamage), new DefendIntent());
        var inertiaState = new MoveState("INERTIA_MOVE", targets => (Task)InertiaMoveMethod!.Invoke(__instance, new object[] { targets })!, new SingleAttackIntent(inertiaDamage), new BuffIntent());
        var stabsState = new MoveState("PIERCING_STABS_MOVE", targets => (Task)PiercingStabsMoveMethod!.Invoke(__instance, new object[] { targets })!, new MultiAttackIntent(stabsDamage, stabsRepeat));

        smashState.FollowUpState = zoomState;
        zoomState.FollowUpState = inertiaState;
        inertiaState.FollowUpState = stabsState;
        stabsState.FollowUpState = smashState;

        __result = new MonsterMoveStateMachine(
            new MonsterState[] { smashState, zoomState, inertiaState, stabsState },
            smashState);
        return false;
    }

    private static async Task RunSmashMove(SkulkingColony monster)
    {
        await DamageCmd.Attack(GetSmashDamage())
            .FromMonster(monster)
            .WithAttackerAnim("AttackHeavy", 0.25f)
            .WithAttackerFx(null, "event:/sfx/enemy/enemy_attacks/skulking_colony/skulking_colony_kick")
            .WithHitFx("vfx/vfx_attack_blunt")
            .Execute(null);
    }

    private static async Task RunHistoricalZoomMove(SkulkingColony monster)
    {
        int zoomDamage = (int)ZoomDamageGetter!.Invoke(monster, null)!;
        await DamageCmd.Attack(zoomDamage)
            .FromMonster(monster)
            .WithAttackerAnim("AttackHeavy", 0.25f)
            .WithAttackerFx(null, "event:/sfx/enemy/enemy_attacks/skulking_colony/skulking_colony_kick")
            .WithHitFx("vfx/vfx_attack_slash")
            .Execute(null);
        await CreatureCmd.GainBlock(monster.Creature, GetZoomBlock(), ValueProp.Move, null);
    }
}

/// <summary>
/// v0.107.1 -> v0.103.2: Haunted Ship's Turn 1 Haunt only adds 5 Dazed (no 3 Weak), and subsequent
/// turns pick randomly without repeating among Ramming Speed (10/11 + 1 Weak), Swipe, and Stomp.
/// Verified line-for-line against decompiled v0.103.2 HauntedShip.cs.
/// </summary>
public sealed class HauntedShipV01032Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    private static readonly MethodInfo? SwipeDamageGetter = AccessTools.PropertyGetter(typeof(HauntedShip), "SwipeDamage");
    private static readonly MethodInfo? StompDamageGetter = AccessTools.PropertyGetter(typeof(HauntedShip), "StompDamage");
    private static readonly MethodInfo? StompRepeatGetter = AccessTools.PropertyGetter(typeof(HauntedShip), "StompRepeat");
    private static readonly MethodInfo? SwipeMoveMethod = AccessTools.Method(typeof(HauntedShip), "SwipeMove", new[] { typeof(IReadOnlyList<Creature>) });
    private static readonly MethodInfo? StompMoveMethod = AccessTools.Method(typeof(HauntedShip), "StompMove", new[] { typeof(IReadOnlyList<Creature>) });

    public string HandlerId => "MONSTER.HAUNTED_SHIP@0.103.2";
    public string EntityId => "MONSTER.HAUNTED_SHIP";
    public string TargetVersion => "0.103.2";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(HauntedShip), "GenerateMoveStateMachine", Type.EmptyTypes) == null ||
            SwipeDamageGetter == null || StompDamageGetter == null || StompRepeatGetter == null ||
            SwipeMoveMethod == null || StompMoveMethod == null)
        {
            reason = "Missing HauntedShip members required for v0.103.2 rollback.";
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
            prefix: new HarmonyMethod(typeof(HauntedShipV01032Handler), nameof(BeforeGenerateMoveStateMachine)));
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

        var rammingState = new MoveState("RAMMING_SPEED_MOVE", targets => RunRammingSpeedMove(__instance, targets), new SingleAttackIntent(rammingDamage), new DebuffIntent());
        var swipeState = new MoveState("SWIPE_MOVE", targets => (Task)SwipeMoveMethod!.Invoke(__instance, new object[] { targets })!, new SingleAttackIntent(swipeDamage));
        var stompState = new MoveState("STOMP_MOVE", targets => (Task)StompMoveMethod!.Invoke(__instance, new object[] { targets })!, new MultiAttackIntent(stompDamage, stompRepeat));
        var hauntState = new MoveState("HAUNT_MOVE", targets => RunHistoricalHauntMove(__instance, targets), new StatusIntent(5));

        var randBranch = new RandomBranchState("RAND");
        randBranch.AddBranch(rammingState, MoveRepeatType.CannotRepeat);
        randBranch.AddBranch(swipeState, MoveRepeatType.CannotRepeat);
        randBranch.AddBranch(stompState, MoveRepeatType.CannotRepeat);

        hauntState.FollowUpState = randBranch;
        rammingState.FollowUpState = randBranch;
        swipeState.FollowUpState = randBranch;
        stompState.FollowUpState = randBranch;

        __result = new MonsterMoveStateMachine(
            new MonsterState[] { randBranch, rammingState, swipeState, stompState, hauntState },
            hauntState);
        return false;
    }

    private static async Task RunRammingSpeedMove(HauntedShip monster, IReadOnlyList<Creature> targets)
    {
        await DamageCmd.Attack(GetRammingSpeedDamage())
            .FromMonster(monster)
            .WithAttackerAnim("Attack", 0.15f)
            .WithHitFx("vfx/vfx_attack_blunt")
            .Execute(null);
        await PowerCmd.Apply<WeakPower>(new ThrowingPlayerChoiceContext(), targets, 1m, monster.Creature, null);
    }

    private static async Task RunHistoricalHauntMove(HauntedShip monster, IReadOnlyList<Creature> targets)
    {
        await CreatureCmd.TriggerAnim(monster.Creature, "Cast", 0f);
        await Cmd.Wait(0.6f);
        VfxCmd.PlayOnCreatureCenter(monster.Creature, "vfx/vfx_spooky_scream");
        await Cmd.CustomScaledWait(0.2f, 0.5f);
        await CardPileCmd.AddToCombatAndPreview<Dazed>(targets, PileType.Discard, 5, null);
    }
}

/// <summary>
/// v0.107.1 -> v0.103.2: Punch Construct cycles Ready -> Strong Punch -> Fast Punch (instead of
/// Ready -> Fast Punch -> Strong Punch) and Fast Punch applies 1 Weak instead of 1 Frail.
/// Verified line-for-line against decompiled v0.103.2 PunchConstruct.cs.
/// </summary>
public sealed class PunchConstructV01032Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    private static readonly MethodInfo? StrongPunchDamageGetter = AccessTools.PropertyGetter(typeof(PunchConstruct), "StrongPunchDamage");
    private static readonly MethodInfo? FastPunchDamageGetter = AccessTools.PropertyGetter(typeof(PunchConstruct), "FastPunchDamage");
    private static readonly MethodInfo? FastPunchRepeatGetter = AccessTools.PropertyGetter(typeof(PunchConstruct), "FastPunchRepeat");
    private static readonly MethodInfo? ReadyMoveMethod = AccessTools.Method(typeof(PunchConstruct), "ReadyMove", new[] { typeof(IReadOnlyList<Creature>) });
    private static readonly MethodInfo? StrongPunchMoveMethod = AccessTools.Method(typeof(PunchConstruct), "StrongPunchMove", new[] { typeof(IReadOnlyList<Creature>) });

    public string HandlerId => "MONSTER.PUNCH_CONSTRUCT@0.103.2";
    public string EntityId => "MONSTER.PUNCH_CONSTRUCT";
    public string TargetVersion => "0.103.2";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(PunchConstruct), "GenerateMoveStateMachine", Type.EmptyTypes) == null ||
            AccessTools.Method(typeof(PunchConstruct), "FastPunchMove", new[] { typeof(IReadOnlyList<Creature>) }) == null ||
            StrongPunchDamageGetter == null || FastPunchDamageGetter == null || FastPunchRepeatGetter == null ||
            ReadyMoveMethod == null || StrongPunchMoveMethod == null)
        {
            reason = "Missing PunchConstruct members required for v0.103.2 rollback.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.Method(typeof(PunchConstruct), "GenerateMoveStateMachine", Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(PunchConstructV01032Handler), nameof(BeforeGenerateMoveStateMachine)));
        harmony.Patch(
            AccessTools.Method(typeof(PunchConstruct), "FastPunchMove", new[] { typeof(IReadOnlyList<Creature>) })!,
            prefix: new HarmonyMethod(typeof(PunchConstructV01032Handler), nameof(BeforeFastPunchMove)));
    }

    private static bool BeforeGenerateMoveStateMachine(PunchConstruct __instance, ref MonsterMoveStateMachine __result)
    {
        if (!_isActive())
        {
            return true;
        }

        int strongDamage = (int)StrongPunchDamageGetter!.Invoke(__instance, null)!;
        int fastDamage = (int)FastPunchDamageGetter!.Invoke(__instance, null)!;
        int fastRepeat = (int)FastPunchRepeatGetter!.Invoke(__instance, null)!;

        var readyState = new MoveState("READY_MOVE", targets => (Task)ReadyMoveMethod!.Invoke(__instance, new object[] { targets })!, new DefendIntent());
        var strongState = new MoveState("STRONG_PUNCH_MOVE", targets => (Task)StrongPunchMoveMethod!.Invoke(__instance, new object[] { targets })!, new SingleAttackIntent(strongDamage));
        var fastState = new MoveState("FAST_PUNCH_MOVE", targets => RunHistoricalFastPunchMove(__instance, targets), new MultiAttackIntent(fastDamage, fastRepeat), new DebuffIntent());

        readyState.FollowUpState = strongState;
        strongState.FollowUpState = fastState;
        fastState.FollowUpState = readyState;

        // PunchOffEventEncounter sets StartsWithFastPunch = true (was StartsWithStrongPunch in v0.103.2).
        __result = new MonsterMoveStateMachine(
            new MonsterState[] { readyState, fastState, strongState },
            __instance.StartsWithFastPunch ? strongState : readyState);
        return false;
    }

    private static bool BeforeFastPunchMove(PunchConstruct __instance, IReadOnlyList<Creature> targets, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalFastPunchMove(__instance, targets);
        return false;
    }

    private static async Task RunHistoricalFastPunchMove(PunchConstruct monster, IReadOnlyList<Creature> targets)
    {
        int fastDamage = (int)FastPunchDamageGetter!.Invoke(monster, null)!;
        int fastRepeat = (int)FastPunchRepeatGetter!.Invoke(monster, null)!;

        await DamageCmd.Attack(fastDamage)
            .WithHitCount(fastRepeat)
            .FromMonster(monster)
            .WithAttackerAnim("DoubleAttack", 0.2f)
            .OnlyPlayAnimOnce()
            .WithAttackerFx(null, "event:/sfx/enemy/enemy_attacks/punch_construct/punch_construct_attack_double")
            .WithHitFx("vfx/vfx_attack_blunt")
            .Execute(null);
        await PowerCmd.Apply<WeakPower>(new ThrowingPlayerChoiceContext(), targets, 1m, monster.Creature, null);
    }
}

/// <summary>
/// v0.107.1 -> v0.103.2: Fossil Stalker's SuckPower gains Strength for EACH player hit in multiplayer
/// instead of a flat amount per hit wave.
/// Verified line-for-line against decompiled v0.103.2 SuckPower.cs.
/// </summary>
public sealed class FossilStalkerV01032Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "MONSTER.FOSSIL_STALKER@0.103.2";
    public string EntityId => "MONSTER.FOSSIL_STALKER";
    public string TargetVersion => "0.103.2";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(SuckPower), nameof(SuckPower.AfterAttack), new[] { typeof(PlayerChoiceContext), typeof(AttackCommand) }) == null)
        {
            reason = "Missing SuckPower.AfterAttack.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        harmony.Patch(
            AccessTools.Method(typeof(SuckPower), nameof(SuckPower.AfterAttack), new[] { typeof(PlayerChoiceContext), typeof(AttackCommand) })!,
            prefix: new HarmonyMethod(typeof(FossilStalkerV01032Handler), nameof(BeforeAfterAttack)));
    }

    private static bool BeforeAfterAttack(SuckPower __instance, PlayerChoiceContext choiceContext, AttackCommand command, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalAfterAttack(__instance, choiceContext, command);
        return false;
    }

    private static async Task RunHistoricalAfterAttack(SuckPower power, PlayerChoiceContext choiceContext, AttackCommand command)
    {
        if (command.Attacker != power.Owner || command.TargetSide == power.Owner.Side || !command.DamageProps.IsPoweredAttack())
        {
            return;
        }

        List<DamageResult> flat = command.Results.SelectMany(wave => wave).ToList();
        List<DamageResult> petHits = flat.Where(r => r.Receiver.IsPet).ToList();
        foreach (DamageResult petHit in petHits)
        {
            flat.RemoveAll(r => r.Receiver == petHit.Receiver.PetOwner?.Creature);
        }

        int unblockedCount = flat.Count(r => r.UnblockedDamage > 0);
        if (unblockedCount > 0)
        {
            AccessTools.Method(typeof(PowerModel), "Flash", Type.EmptyTypes)?.Invoke(power, null);
            await PowerCmd.Apply<StrengthPower>(choiceContext, power.Owner, power.Amount * unblockedCount, power.Owner, null);
        }
    }
}
