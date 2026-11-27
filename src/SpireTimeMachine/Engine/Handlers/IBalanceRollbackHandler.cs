using System;
using HarmonyLib;

namespace SpireTimeMachine.Engine.Handlers;

/// <summary>
/// Extension interface for Tier 2 (behavior tweaks) and Tier 3 (full mechanic reworks).
/// Handlers install their targeted Harmony patches once at startup and dynamically gate
/// behavior via the <c>isActive</c> predicate so toggles take effect without restarting.
/// </summary>
public interface IBalanceRollbackHandler
{
    string HandlerId { get; }
    string EntityId { get; }
    string TargetVersion { get; }

    bool CheckCompatibility(out string? reason);
    void Install(Harmony harmony, Func<bool> isActive);
}
