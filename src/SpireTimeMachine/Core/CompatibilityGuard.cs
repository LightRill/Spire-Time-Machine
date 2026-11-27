using System;
using System.Collections.Generic;

namespace SpireTimeMachine.Core;

public enum CompatibilityState
{
    Healthy,
    Incompatible,
    PendingM3Handler
}

public sealed record CompatibilityRecord(string Key, CompatibilityState State, string? Message);

/// <summary>
/// Tracks per-entity / per-patch compatibility and isolates reflection or Harmony errors
/// so an upstream game update changing a single class never crashes the entire mod.
/// </summary>
public sealed class CompatibilityGuard
{
    private readonly Dictionary<string, CompatibilityRecord> _records = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyDictionary<string, CompatibilityRecord> Records => _records;

    public bool TryExecute(string key, Action action, Action<string>? logError = null)
    {
        try
        {
            action();
            MarkHealthy(key);
            return true;
        }
        catch (Exception ex)
        {
            string msg = $"{ex.GetType().Name}: {ex.Message}";
            MarkIncompatible(key, msg);
            logError?.Invoke($"[CompatibilityGuard] Isolated failure for '{key}': {ex}");
            return false;
        }
    }

    public void MarkHealthy(string key)
    {
        _records[key] = new CompatibilityRecord(key, CompatibilityState.Healthy, null);
    }

    public void MarkIncompatible(string key, string reason)
    {
        _records[key] = new CompatibilityRecord(key, CompatibilityState.Incompatible, reason);
    }

    public void MarkPendingHandler(string key, string handlerId)
    {
        _records[key] = new CompatibilityRecord(key, CompatibilityState.PendingM3Handler, $"Requires handler: {handlerId}");
    }

    public CompatibilityRecord GetStatus(string key)
    {
        return _records.TryGetValue(key, out CompatibilityRecord? record)
            ? record
            : new CompatibilityRecord(key, CompatibilityState.Healthy, null);
    }

    public int IncompatibleCount
    {
        get
        {
            int count = 0;
            foreach (CompatibilityRecord rec in _records.Values)
            {
                if (rec.State == CompatibilityState.Incompatible)
                {
                    count++;
                }
            }
            return count;
        }
    }
}
