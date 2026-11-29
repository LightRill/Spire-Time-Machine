using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;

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
    private readonly record struct Scope(string Entity, string Version, string Component);
    private readonly HashSet<string> _installedOwners = new(StringComparer.Ordinal);
    private readonly Dictionary<Scope, CompatibilityRecord> _issues = new();
    private readonly Dictionary<string, CompatibilityRecord> _records = new(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyDictionary<string, CompatibilityRecord> Records => _records;
    public int IncompatibleCount => _issues.Values.Count(r => r.State == CompatibilityState.Incompatible);

    public bool TryExecute(string key, Action action, Action<string>? logError = null)
        => TryExecute(key, "*", key, action, logError);

    private bool TryExecute(string key, string version, string component, Action action, Action<string>? logError)
    {
        try
        {
            action();
            ClearIssue(key, version, component);
            return true;
        }
        catch (Exception ex)
        {
            MarkIncompatible(key, version, component, $"{ex.GetType().Name}: {ex.Message}");
            logError?.Invoke($"[CompatibilityGuard] Isolated failure for {key}@{version} ({component}): {ex}");
            return false;
        }
    }

    public bool TryInstall(Harmony parent, string key, Action<Harmony> install, Action<string>? logError = null)
        => TryInstall(parent, key, "*", key, install, logError);

    // A concrete getter is installed once, but only snapshots that declare this field depend on it.
    internal void InstallForSnapshots(Harmony parent, EntityTimeline timeline, string component,
        Func<VersionSnapshot, bool> dependsOnGetter, Action<Harmony> install, Action<string> logError)
    {
        var versions = timeline.Snapshots.Where(dependsOnGetter).Select(snapshot => snapshot.TargetVersion).ToArray();
        if (versions.Length == 0) return;
        TryInstallForVersions(parent, timeline.EntityId, versions, component, install, logError);
    }

    internal bool TryInstallForVersions(
        Harmony parent,
        string entity,
        IReadOnlyList<string> versions,
        string component,
        Action<Harmony> install,
        Action<string>? logError = null)
    {
        if (versions.Count == 0) return true;
        var owner = new Harmony($"{parent.Id}/stm/{entity}/{versions[0]}/{component}");
        if (_installedOwners.Contains(owner.Id)) return true;

        try
        {
            try
            {
                install(owner);
                _installedOwners.Add(owner.Id);
            }
            catch
            {
                owner.UnpatchAll(owner.Id);
                throw;
            }

            foreach (string version in versions)
                ClearIssue(entity, version, component);
            return true;
        }
        catch (Exception ex)
        {
            string shortReason = $"{ex.GetType().Name}: {ex.Message}";
            foreach (string version in versions)
                MarkIncompatible(entity, version, component, shortReason);
            logError?.Invoke($"[CompatibilityGuard] Isolated failure for {entity}@{versions[0]} ({component}): {ex}");
            return false;
        }
    }

    public bool TryInstall(Harmony parent, string entity, string version, string component, Action<Harmony> install, Action<string>? logError = null)
    {
        var owner = new Harmony($"{parent.Id}/stm/{entity}/{version}/{component}");
        if (_installedOwners.Contains(owner.Id)) return true;
        return TryExecute(entity, version, component, () =>
        {
            try
            {
                install(owner);
                _installedOwners.Add(owner.Id);
            }
            catch
            {
                owner.UnpatchAll(owner.Id);
                throw;
            }
        }, logError);
    }

    public static event Action<Harmony>? OwnerTreeUninstalled;

    public static void UninstallOwnerTree(Harmony parent)
    {
        string prefix = parent.Id + "/stm/";
        string[] owners = Harmony.GetAllPatchedMethods()
            .SelectMany(m => Harmony.GetPatchInfo(m)!.Owners)
            .Where(id => id == parent.Id || id.StartsWith(prefix, StringComparison.Ordinal))
            .Distinct().ToArray();
        foreach (string owner in owners) parent.UnpatchAll(owner);
        OwnerTreeUninstalled?.Invoke(parent);
    }

    public void MarkHealthy(string key) =>
        _records.TryAdd(key, new CompatibilityRecord(key, CompatibilityState.Healthy, null));

    public void MarkIncompatible(string key, string reason) => MarkIncompatible(key, "*", key, reason);

    public void MarkIncompatible(string key, string version, string component, string reason)
        => Record(key, version, component, CompatibilityState.Incompatible, reason);

    public void MarkPendingHandler(string key, string handlerId, string version = "*")
        => Record(key, version, handlerId, CompatibilityState.PendingM3Handler, $"Requires handler: {handlerId}");

    internal void ClearIssue(string key, string version, string component)
    {
        var scope = new Scope(key.ToUpperInvariant(), version.ToUpperInvariant(), component.ToUpperInvariant());
        if (_issues.Remove(scope))
            _records[key] = GetStatus(key);
        else
            MarkHealthy(key);
    }

    public void ResolvePendingHandler(string key, string version, string handlerId)
    {
        var scope = new Scope(key.ToUpperInvariant(), version.ToUpperInvariant(), handlerId.ToUpperInvariant());
        if (_issues.TryGetValue(scope, out var record) && record.State == CompatibilityState.PendingM3Handler)
        {
            _issues.Remove(scope);
            _records[key] = GetStatus(key);
        }
    }

    private void Record(string key, string version, string component, CompatibilityState state, string reason)
    {
        var scope = new Scope(key.ToUpperInvariant(), version.ToUpperInvariant(), component.ToUpperInvariant());
        var record = new CompatibilityRecord(key, state, reason);
        if (!_issues.TryGetValue(scope, out var prior) || prior.State != CompatibilityState.Incompatible)
            _issues[scope] = record;
        _records[key] = GetStatus(key);
    }

    public bool IsHealthy(string key, string version) => GetStatus(key, version).State == CompatibilityState.Healthy;

    public CompatibilityRecord GetStatus(string key, string? version = null)
    {
        if (!string.Equals(version, RollbackRegistry.LatestVersionToken, StringComparison.OrdinalIgnoreCase))
        {
            CompatibilityRecord? pending = null;
            foreach (var (scope, record) in _issues)
            {
                if (!string.Equals(scope.Entity, key, StringComparison.OrdinalIgnoreCase) ||
                    (version != null && scope.Version != "*" && !string.Equals(scope.Version, version, StringComparison.OrdinalIgnoreCase)))
                    continue;
                if (record.State == CompatibilityState.Incompatible) return record;
                pending = record;
            }
            if (pending != null) return pending;
        }
        return new CompatibilityRecord(key, CompatibilityState.Healthy, null);
    }
}
