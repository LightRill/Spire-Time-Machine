using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using SpireTimeMachine.Core.Models;

namespace SpireTimeMachine.Core;

public enum ProfileMutationStatus
{
    Applied,
    BlockedByActiveRun,
    InvalidInput
}

public sealed class ProfileDiffEntry
{
    public string EntityId { get; init; } = string.Empty;
    public string LocalVersion { get; init; } = RollbackRegistry.LatestVersionToken;
    public string RemoteVersion { get; init; } = RollbackRegistry.LatestVersionToken;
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
    /// <summary>Fired with the single changed entityId on single-item updates, or null on bulk preset/reset changes.</summary>
    public event Action<string?>? ProfileChangedWithScope;

    public IReadOnlyDictionary<string, string> SelectedVersions => _profile.SelectedVersionByEntity;
    public IReadOnlyDictionary<string, VersionSnapshot> ActiveSnapshots => _activeSnapshots;
    public IReadOnlyDictionary<string, Dictionary<string, string>> SavedPresets => _profile.SavedPresets;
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

        CommitChange(normalizedId);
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

    public ProfileMutationStatus SaveCurrentAsPreset(string presetName, out string? error)
    {
        error = null;
        string trimmed = (presetName ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            error = "Preset name cannot be empty.";
            return ProfileMutationStatus.InvalidInput;
        }
        if (trimmed.Length > 40)
        {
            error = "Preset name must be 40 characters or fewer.";
            return ProfileMutationStatus.InvalidInput;
        }

        var snapshot = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, string> kvp in _profile.SelectedVersionByEntity)
        {
            string normalizedId = kvp.Key.Trim().ToUpperInvariant();
            string normalizedVer = VersionComparer.Normalize(kvp.Value);
            if (!string.Equals(normalizedVer, RollbackRegistry.LatestVersionToken, StringComparison.OrdinalIgnoreCase))
            {
                snapshot[normalizedId] = normalizedVer;
            }
        }

        _profile.SavedPresets[trimmed] = snapshot;
        Save();
        return ProfileMutationStatus.Applied;
    }

    public ProfileMutationStatus LoadSavedPreset(string presetName, out string? error)
    {
        error = null;
        if (IsLockedByActiveRun)
        {
            error = "Cannot load preset while a run is in progress.";
            return ProfileMutationStatus.BlockedByActiveRun;
        }

        string trimmed = (presetName ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed) || !_profile.SavedPresets.TryGetValue(trimmed, out Dictionary<string, string>? selection))
        {
            error = $"Preset '{trimmed}' was not found.";
            return ProfileMutationStatus.InvalidInput;
        }

        return ApplySelection(selection, merge: false);
    }

    public bool DeleteSavedPreset(string presetName)
    {
        string trimmed = (presetName ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed) || !_profile.SavedPresets.Remove(trimmed))
        {
            return false;
        }

        Save();
        return true;
    }

    /// <summary>
    /// Decodes a teammate's share code and compares it entity-by-entity against the local selection,
    /// returning the remote fingerprint and a sorted list of any version discrepancies.
    /// </summary>
    public bool CompareWithShareCode(
        string shareCode,
        out string remoteFingerprint,
        out List<ProfileDiffEntry> diffs,
        out string? error)
    {
        remoteFingerprint = string.Empty;
        diffs = new List<ProfileDiffEntry>();

        if (!ProfileShareCode.TryDecode(shareCode, out Dictionary<string, string> decoded, out error))
        {
            return false;
        }

        // Normalize decoded selection against known timelines so unknown/stale IDs don't cause phantom diffs.
        var normalizedRemote = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, string> kvp in decoded)
        {
            string normalizedId = kvp.Key.Trim().ToUpperInvariant();
            string normalizedVer = VersionComparer.Normalize(kvp.Value);
            if (string.Equals(normalizedVer, RollbackRegistry.LatestVersionToken, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            EntityTimeline? tl = _registry.GetTimeline(normalizedId);
            if (tl != null && tl.FindByTargetVersion(normalizedVer) != null)
            {
                normalizedRemote[normalizedId] = normalizedVer;
            }
        }

        remoteFingerprint = ProfileShareCode.ComputeFingerprint(normalizedRemote);

        var allKeys = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string k in _activeSnapshots.Keys) allKeys.Add(k);
        foreach (string k in normalizedRemote.Keys) allKeys.Add(k);

        foreach (string entityId in allKeys)
        {
            string localVer = _activeSnapshots.TryGetValue(entityId, out VersionSnapshot? localSnap)
                ? localSnap.TargetVersion
                : RollbackRegistry.LatestVersionToken;
            string remoteVer = normalizedRemote.TryGetValue(entityId, out string? rVer)
                ? rVer
                : RollbackRegistry.LatestVersionToken;

            if (!string.Equals(localVer, remoteVer, StringComparison.OrdinalIgnoreCase))
            {
                diffs.Add(new ProfileDiffEntry
                {
                    EntityId = entityId,
                    LocalVersion = localVer,
                    RemoteVersion = remoteVer
                });
            }
        }

        return true;
    }

    private void CommitChange(string? changedEntityId = null)
    {
        RebuildActiveSnapshots();
        Save();
        ProfileChanged?.Invoke();
        ProfileChangedWithScope?.Invoke(changedEntityId);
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
