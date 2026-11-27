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
/// v0.111.1 -> v0.107.1: MechaKnight's Flamethrower move only adds 4 Burns to Hand
/// and deals no attack damage (intent displays only StatusIntent(4)).
/// </summary>
public sealed class MechaKnightV01071Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;
    private static readonly MethodInfo? MoveStateIntentsSetter = AccessTools.PropertySetter(typeof(MoveState), nameof(MoveState.Intents));

    public string HandlerId => "MONSTER.MECHA_KNIGHT@0.107.1";
    public string EntityId => "MONSTER.MECHA_KNIGHT";
    public string TargetVersion => "0.107.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (MoveStateIntentsSetter == null)
        {
            reason = "Missing MoveState.Intents setter.";
            return false;
        }
        if (AccessTools.Method(typeof(MechaKnight), "GenerateMoveStateMachine", Type.EmptyTypes) == null)
        {
            reason = "Missing MechaKnight.GenerateMoveStateMachine.";
            return false;
        }
        if (AccessTools.Method(typeof(MechaKnight), "FlamethrowerMove", new[] { typeof(IReadOnlyList<Creature>) }) == null)
        {
            reason = "Missing MechaKnight.FlamethrowerMove.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;

        MethodInfo genMachine = AccessTools.Method(typeof(MechaKnight), "GenerateMoveStateMachine", Type.EmptyTypes)!;
        harmony.Patch(genMachine, postfix: new HarmonyMethod(typeof(MechaKnightV01071Handler), nameof(AfterGenerateMoveStateMachine)));

        MethodInfo flameMove = AccessTools.Method(typeof(MechaKnight), "FlamethrowerMove", new[] { typeof(IReadOnlyList<Creature>) })!;
        harmony.Patch(flameMove, prefix: new HarmonyMethod(typeof(MechaKnightV01071Handler), nameof(BeforeFlamethrowerMove)));
    }

    private static void AfterGenerateMoveStateMachine(MonsterMoveStateMachine __result)
    {
        if (!_isActive())
        {
            return;
        }

        if (__result.States.TryGetValue("FLAMETHROWER_MOVE", out MonsterState? state) && state is MoveState moveState)
        {
            MoveStateIntentsSetter?.Invoke(moveState, new object[] { new AbstractIntent[] { new StatusIntent(4) } });
        }
    }

    private static bool BeforeFlamethrowerMove(MechaKnight __instance, IReadOnlyList<Creature> targets, ref Task __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = RunHistoricalFlamethrower(__instance, targets);
        return false;
    }

    private static async Task RunHistoricalFlamethrower(MechaKnight monster, IReadOnlyList<Creature> targets)
    {
        SfxCmd.Play("event:/sfx/enemy/enemy_attacks/mechaknight/mechaknight_flamethrower");
        await CreatureCmd.TriggerAnim(monster.Creature, "flamethrower", 1.5f);
        await CardPileCmd.AddToCombatAndPreview<Burn>(targets, PileType.Hand, 4, null);
    }
}
