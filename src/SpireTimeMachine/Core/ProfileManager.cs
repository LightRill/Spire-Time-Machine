using System;
using System.Collections.Generic;
using System.Text.Json;
using SpireTimeMachine.Core.Models;

namespace SpireTimeMachine.Core;

public enum ProfileMutationStatus
{
    Applied,
    BlockedByActiveRun,
    InvalidInput
}

/// <summary>
/// Manages active rollback selections, persistence, run-lock safety, and fast O(1) lookup snapshots
/// for runtime Harmony hooks.
/// </summary>
public sealed class ProfileManager
{
    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true
    };

    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly RollbackRegistry _registry;
    private readonly Func<string?> _readStorage;
    private readonly Action<string> _writeStorage;
    private readonly Func<bool> _isRunInProgress;

    private UserProfile _profile = new();
    private Dictionary<string, VersionSnapshot> _activeSnapshots = new(StringComparer.OrdinalIgnoreCase);

    public event Action? ProfileChanged;

    public IReadOnlyDictionary<string, string> SelectedVersions => _profile.SelectedVersionByEntity;
    public IReadOnlyDictionary<string, VersionSnapshot> ActiveSnapshots => _activeSnapshots;
    public int ActiveRollbackCount => _activeSnapshots.Count;
    public string Fingerprint => ProfileShareCode.ComputeFingerprint(_profile.SelectedVersionByEntity);
    public bool IsLockedByActiveRun => _isRunInProgress();

    public ProfileManager(
        RollbackRegistry registry,
        Func<string?> readStorage,
        Action<string> writeStorage,
        Func<bool>? isRunInProgress = null)
    {
        _registry = registry;
        _readStorage = readStorage;
        _writeStorage = writeStorage;
        _isRunInProgress = isRunInProgress ?? (() => false);
    }

    public void Load()
    {
        try
        {
            string? json = _readStorage();
            if (!string.IsNullOrWhiteSpace(json))
            {
                UserProfile? loaded = JsonSerializer.Deserialize<UserProfile>(json, ReadOptions);
                if (loaded != null)
                {
                    _profile = new UserProfile
                    {
                        SchemaVersion = loaded.SchemaVersion <= 0 ? 1 : loaded.SchemaVersion,
                        SelectedVersionByEntity = new Dictionary<string, string>(
                            loaded.SelectedVersionByEntity ?? new Dictionary<string, string>(),
                            StringComparer.OrdinalIgnoreCase),
                        SavedPresets = new Dictionary<string, Dictionary<string, string>>(
                            loaded.SavedPresets ?? new Dictionary<string, Dictionary<string, string>>(),
                            StringComparer.OrdinalIgnoreCase)
                    };
                }
            }
        }
        catch
        {
            // Corrupted config degrades cleanly to vanilla defaults rather than crashing startup.
            _profile = new UserProfile();
        }

        RebuildActiveSnapshots();
    }

    public VersionSnapshot? GetActiveSnapshot(string entityId)
    {
        return _activeSnapshots.TryGetValue(entityId, out VersionSnapshot? snap) ? snap : null;
    }

    public string GetSelectedVersionOrLatest(string entityId)
    {
        return _activeSnapshots.TryGetValue(entityId, out VersionSnapshot? snap)
            ? snap.TargetVersion
            : RollbackRegistry.LatestVersionToken;
    }

    public ProfileMutationStatus SetEntityVersion(string entityId, string? targetVersion)
    {
        if (IsLockedByActiveRun)
        {
            return ProfileMutationStatus.BlockedByActiveRun;
        }

        if (string.IsNullOrWhiteSpace(entityId))
        {
            return ProfileMutationStatus.InvalidInput;
        }

        string normalizedId = entityId.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(targetVersion) ||
            string.Equals(targetVersion, RollbackRegistry.LatestVersionToken, StringComparison.OrdinalIgnoreCase))
        {
            _profile.SelectedVersionByEntity.Remove(normalizedId);
        }
        else
        {
            string normalizedVersion = VersionComparer.Normalize(targetVersion);
            EntityTimeline? timeline = _registry.GetTimeline(normalizedId);
            if (timeline == null || timeline.FindByTargetVersion(normalizedVersion) == null)
            {
                return ProfileMutationStatus.InvalidInput;
            }
            _profile.SelectedVersionByEntity[normalizedId] = normalizedVersion;
        }

        CommitChange();
        return ProfileMutationStatus.Applied;
    }

    public ProfileMutationStatus ApplySelection(IReadOnlyDictionary<string, string> selection, bool merge = false)
    {
        if (IsLockedByActiveRun)
        {
            return ProfileMutationStatus.BlockedByActiveRun;
        }

        if (!merge)
        {
            _profile.SelectedVersionByEntity.Clear();
        }

        foreach (KeyValuePair<string, string> kvp in selection)
        {
            string normalizedId = kvp.Key.Trim().ToUpperInvariant();
            string normalizedVersion = VersionComparer.Normalize(kvp.Value);

            if (string.Equals(normalizedVersion, RollbackRegistry.LatestVersionToken, StringComparison.OrdinalIgnoreCase))
            {
                _profile.SelectedVersionByEntity.Remove(normalizedId);
                continue;
            }

            EntityTimeline? timeline = _registry.GetTimeline(normalizedId);
            if (timeline != null && timeline.FindByTargetVersion(normalizedVersion) != null)
            {
                _profile.SelectedVersionByEntity[normalizedId] = normalizedVersion;
            }
        }

        CommitChange();
        return ProfileMutationStatus.Applied;
    }

    public ProfileMutationStatus ResetAllToLatest()
    {
        if (IsLockedByActiveRun)
        {
            return ProfileMutationStatus.BlockedByActiveRun;
        }

        _profile.SelectedVersionByEntity.Clear();
        CommitChange();
        return ProfileMutationStatus.Applied;
    }

    public string ExportShareCode()
    {
        return ProfileShareCode.Encode(_profile.SelectedVersionByEntity);
    }

    public ProfileMutationStatus ImportShareCode(string shareCode, out string? error)
    {
        error = null;
        if (IsLockedByActiveRun)
        {
            error = "Cannot import configuration while a run is in progress.";
            return ProfileMutationStatus.BlockedByActiveRun;
        }

        if (!ProfileShareCode.TryDecode(shareCode, out Dictionary<string, string> decoded, out error))
        {
            return ProfileMutationStatus.InvalidInput;
        }

        return ApplySelection(decoded, merge: false);
    }

    private void CommitChange()
    {
        RebuildActiveSnapshots();
        Save();
        ProfileChanged?.Invoke();
    }

    public void RebuildActiveSnapshots()
    {
        var rebuilt = new Dictionary<string, VersionSnapshot>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, string> kvp in _profile.SelectedVersionByEntity)
        {
            VersionSnapshot? snap = _registry.ResolveSnapshot(kvp.Key, _profile.SelectedVersionByEntity);
            if (snap != null)
            {
                rebuilt[snap.EntityId] = snap;
            }
        }
        _activeSnapshots = rebuilt;
    }

    private void Save()
    {
        string json = JsonSerializer.Serialize(_profile, WriteOptions);
        _writeStorage(json);
    }
}
