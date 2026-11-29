using System;
using System.Collections.Generic;
using System.Collections.Frozen;
using System.Linq;
using System.Text.Json;
using System.Threading;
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
    public bool IsIncompatibleLocally { get; init; }
}

public sealed record ProfileImportResult(int AppliedCount, IReadOnlyList<string> Isolated);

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

    private readonly RollbackRegistry _registry;
    private readonly Func<string?> _readStorage;
    private readonly Action<string> _writeStorage;
    private readonly Func<Func<string?, string>, Task<bool>>? _updateStorage;
    private readonly Func<bool> _isRunInProgress;
    private readonly Func<string, string, bool> _isSnapshotHealthy;

    private volatile UserProfile _profile = new();
    private readonly object _profileGate = new();
    private long _revision;
    internal Task PendingProfileUpdate { get; private set; } = Task.CompletedTask;
    private volatile IReadOnlyDictionary<string, string>? _runOverride;
    private sealed record EffectiveProfile(FrozenDictionary<string, VersionSnapshot> Snapshots,
        FrozenDictionary<string, string> Versions, string Fingerprint);
    private volatile EffectiveProfile _effective = new(FrozenDictionary<string, VersionSnapshot>.Empty,
        FrozenDictionary<string, string>.Empty, "vanilla");
    private string? _lastStorageError;
    public string? LastStorageError => Volatile.Read(ref _lastStorageError);
    public event Action? StorageErrorChanged;

    public void ReportStorageError(string? message)
    {
        if (!string.Equals(Interlocked.Exchange(ref _lastStorageError, message), message, StringComparison.Ordinal))
            StorageErrorChanged?.Invoke();
    }

    public event Action? ProfileChanged;
    /// <summary>Fired with the single changed entityId on single-item updates, or null on bulk preset/reset changes.</summary>
    public event Action<string?>? ProfileChangedWithScope;

    public IReadOnlyDictionary<string, string> SelectedVersions => _profile.SelectedVersionByEntity;
    private IReadOnlyDictionary<string, string> CurrentSelection => _runOverride ?? SelectedVersions;
    public IReadOnlyDictionary<string, VersionSnapshot> ActiveSnapshots => _effective.Snapshots;
    public IReadOnlyDictionary<string, string> EffectiveSelectedVersions => _effective.Versions;
    public string EffectiveFingerprint => _effective.Fingerprint;
    public IReadOnlyDictionary<string, Dictionary<string, string>> SavedPresets => _profile.SavedPresets;
    public int ActiveRollbackCount => _effective.Snapshots.Count;
    public string Fingerprint => ProfileShareCode.ComputeFingerprint(CurrentSelection);
    public bool IsLockedByActiveRun => _runOverride != null || _isRunInProgress();

    public ProfileManager(RollbackRegistry registry, Func<string?> readStorage, Action<string> writeStorage,
        Func<bool>? isRunInProgress, Func<string, string, bool>? isSnapshotHealthy)
        : this(registry, readStorage, writeStorage, isRunInProgress, isSnapshotHealthy, null) { }

    public ProfileManager(
        RollbackRegistry registry,
        Func<string?> readStorage,
        Action<string> writeStorage,
        Func<bool>? isRunInProgress = null,
        Func<string, string, bool>? isSnapshotHealthy = null,
        Func<Func<string?, string>, Task<bool>>? updateStorage = null)
    {
        _registry = registry;
        _readStorage = readStorage;
        _writeStorage = writeStorage;
        _updateStorage = updateStorage;
        _isRunInProgress = isRunInProgress ?? (() => false);
        _isSnapshotHealthy = isSnapshotHealthy ?? ((_, _) => true);
    }

    public void Load()
    {
        lock (_profileGate)
        {
            ++_revision;
            try
            {
                string? json = _readStorage();
                _profile = string.IsNullOrWhiteSpace(json) ? new UserProfile() : ReadProfile(json);
            }
            catch
            {
                // Corrupted config degrades cleanly to vanilla defaults rather than crashing startup.
                _profile = new UserProfile();
            }
            RebuildActiveSnapshots();
        }
    }

    internal static UserProfile ReadProfile(string json)
    {
        using var document = JsonDocument.Parse(json);
        var profile = new UserProfile();
        foreach (JsonProperty field in document.RootElement.EnumerateObject())
        {
            if (field.Name.Equals("schemaVersion", StringComparison.OrdinalIgnoreCase))
            {
                if (field.Value.ValueKind == JsonValueKind.Number && field.Value.TryGetInt32(out int schema) && schema > 0)
                    profile.SchemaVersion = schema;
            }
            else if (field.Name.Equals("selectedVersionByEntity", StringComparison.OrdinalIgnoreCase))
            {
                if (field.Value.ValueKind != JsonValueKind.Null)
                    profile.SelectedVersionByEntity = ReadSelection(field.Value);
            }
            else if (field.Name.Equals("savedPresets", StringComparison.OrdinalIgnoreCase) && field.Value.ValueKind != JsonValueKind.Null)
            {
                foreach (JsonProperty preset in field.Value.EnumerateObject())
                {
                    string name = preset.Name.Trim();
                    if (name.Length is > 0 and <= 40 && preset.Value.ValueKind == JsonValueKind.Object)
                        profile.SavedPresets[name] = ReadSelection(preset.Value);
                }
            }
        }
        return profile;
    }

    private static Dictionary<string, string> ReadSelection(JsonElement element)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (TryReadSelection(property, out string id, out string version) &&
                !version.Equals(RollbackRegistry.LatestVersionToken, StringComparison.OrdinalIgnoreCase))
                result[id] = version;
        }
        return result;
    }

    private static bool TryReadSelection(JsonProperty property, out string id, out string version)
    {
        id = property.Name.Trim().ToUpperInvariant();
        version = string.Empty;
        if (id.Length == 0 || property.Name.Length > ProfileShareCode.MaxEntityIdLength || property.Value.ValueKind != JsonValueKind.String)
            return false;
        string? value = property.Value.GetString();
        if (value is null || value.Length > ProfileShareCode.MaxVersionLength)
            return false;
        version = VersionComparer.Normalize(value);
        return version.Length != 0;
    }

    public VersionSnapshot? GetActiveSnapshot(string entityId)
    {
        return _effective.Snapshots.GetValueOrDefault(entityId);
    }

    public string GetSelectedVersionOrLatest(string entityId)
    {
        return _effective.Snapshots.TryGetValue(entityId, out VersionSnapshot? snap)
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
        string? version = null;
        if (!string.IsNullOrWhiteSpace(targetVersion) &&
            !string.Equals(targetVersion, RollbackRegistry.LatestVersionToken, StringComparison.OrdinalIgnoreCase))
        {
            string normalizedVersion = VersionComparer.Normalize(targetVersion);
            EntityTimeline? timeline = _registry.GetTimeline(normalizedId);
            if (timeline?.FindByTargetVersion(normalizedVersion) == null || !_isSnapshotHealthy(normalizedId, normalizedVersion))
            {
                return ProfileMutationStatus.InvalidInput;
            }
            version = normalizedVersion;
        }

        CommitChange(profile =>
        {
            if (version == null) profile.SelectedVersionByEntity.Remove(normalizedId);
            else profile.SelectedVersionByEntity[normalizedId] = version;
        }, selectionChanged: true, changedEntityId: normalizedId);
        return ProfileMutationStatus.Applied;
    }

    public ProfileMutationStatus ApplySelection(IReadOnlyDictionary<string, string> selection, bool merge = false)
    {
        if (IsLockedByActiveRun)
        {
            return ProfileMutationStatus.BlockedByActiveRun;
        }

        var updates = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (KeyValuePair<string, string> kvp in selection)
        {
            string normalizedId = kvp.Key.Trim().ToUpperInvariant();
            string normalizedVersion = VersionComparer.Normalize(kvp.Value);

            if (string.Equals(normalizedVersion, RollbackRegistry.LatestVersionToken, StringComparison.OrdinalIgnoreCase))
            {
                updates[normalizedId] = RollbackRegistry.LatestVersionToken;
                continue;
            }

            EntityTimeline? timeline = _registry.GetTimeline(normalizedId);
            if (timeline != null && timeline.FindByTargetVersion(normalizedVersion) != null)
            {
                updates[normalizedId] = normalizedVersion;
            }
        }

        CommitChange(profile =>
        {
            if (!merge) profile.SelectedVersionByEntity.Clear();
            foreach (var (id, version) in updates)
            {
                if (version == RollbackRegistry.LatestVersionToken) profile.SelectedVersionByEntity.Remove(id);
                else profile.SelectedVersionByEntity[id] = version;
            }
        }, selectionChanged: true);
        return ProfileMutationStatus.Applied;
    }

    public ProfileMutationStatus ResetAllToLatest()
    {
        if (IsLockedByActiveRun)
        {
            return ProfileMutationStatus.BlockedByActiveRun;
        }

        CommitChange(profile => profile.SelectedVersionByEntity.Clear(), selectionChanged: true);
        return ProfileMutationStatus.Applied;
    }

    public string ExportShareCode()
    {
        return ProfileShareCode.Encode(EffectiveSelectedVersions, _registry);
    }

    public ProfileMutationStatus ImportShareCode(string shareCode, out string? error)
        => ImportShareCode(shareCode, out _, out error);

    public ProfileMutationStatus ImportShareCode(string shareCode, out ProfileImportResult result, out string? error)
        => ImportShareCode(shareCode, out result, out error, out _);

    public ProfileMutationStatus ImportShareCode(string shareCode, out ProfileImportResult result, out string? error,
        out ShareCodeErrorKind kind)
    {
        result = new ProfileImportResult(0, Array.Empty<string>());
        error = null;
        if (IsLockedByActiveRun)
        {
            error = "Cannot import configuration while a run is in progress.";
            kind = ShareCodeErrorKind.LockedInRun;
            return ProfileMutationStatus.BlockedByActiveRun;
        }

        if (!ProfileShareCode.TryDecode(shareCode, _registry, out Dictionary<string, string> decoded, out error, out kind))
        {
            return ProfileMutationStatus.InvalidInput;
        }

        var isolated = new List<string>();
        foreach (var (id, version) in decoded.OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            if (version.Equals(RollbackRegistry.LatestVersionToken, StringComparison.OrdinalIgnoreCase)) continue;
            if (!_isSnapshotHealthy(id, version)) isolated.Add($"{id}@{version}");
        }
        ProfileMutationStatus status = ApplySelection(decoded);
        if (status == ProfileMutationStatus.Applied)
            result = new ProfileImportResult(ActiveRollbackCount, isolated);
        else if (status == ProfileMutationStatus.BlockedByActiveRun)
        {
            error = "Cannot import configuration while a run is in progress.";
            kind = ShareCodeErrorKind.LockedInRun;
        }
        return status;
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
        foreach (KeyValuePair<string, string> kvp in CurrentSelection)
        {
            string normalizedId = kvp.Key.Trim().ToUpperInvariant();
            string normalizedVer = VersionComparer.Normalize(kvp.Value);
            if (!string.Equals(normalizedVer, RollbackRegistry.LatestVersionToken, StringComparison.OrdinalIgnoreCase))
            {
                snapshot[normalizedId] = normalizedVer;
            }
        }

        CommitChange(profile => profile.SavedPresets[trimmed] = snapshot);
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
        if (trimmed.Length is 0 or > 40) return false;
        if (!_profile.SavedPresets.ContainsKey(trimmed))
        {
            // A second open session may have just created this preset.
            if (_updateStorage == null) return false;
            string? json = _readStorage();
            if (json == null || !ReadProfile(json).SavedPresets.ContainsKey(trimmed)) return false;
        }
        CommitChange(profile => profile.SavedPresets.Remove(trimmed));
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
        => CompareWithShareCode(shareCode, out remoteFingerprint, out diffs, out error, out _);

    public bool CompareWithShareCode(
        string shareCode,
        out string remoteFingerprint,
        out List<ProfileDiffEntry> diffs,
        out string? error,
        out ShareCodeErrorKind kind)
    {
        remoteFingerprint = string.Empty;
        diffs = new List<ProfileDiffEntry>();

        if (!ProfileShareCode.TryDecode(shareCode, _registry, out Dictionary<string, string> decoded, out error, out kind))
        {
            return false;
        }

        remoteFingerprint = ProfileShareCode.ComputeFingerprint(decoded);
        IReadOnlyDictionary<string, string> localEffective = EffectiveSelectedVersions;
        var allKeys = new SortedSet<string>(localEffective.Keys, StringComparer.OrdinalIgnoreCase);
        allKeys.UnionWith(decoded.Keys);

        foreach (string entityId in allKeys)
        {
            string localVer = localEffective.GetValueOrDefault(entityId, RollbackRegistry.LatestVersionToken);
            string remoteVer = decoded.GetValueOrDefault(entityId, RollbackRegistry.LatestVersionToken);
            bool remoteRequestsRollback = !remoteVer.Equals(RollbackRegistry.LatestVersionToken, StringComparison.OrdinalIgnoreCase);
            bool isolated = remoteRequestsRollback && !_isSnapshotHealthy(entityId, remoteVer);

            if (isolated || !string.Equals(localVer, remoteVer, StringComparison.OrdinalIgnoreCase))
            {
                diffs.Add(new ProfileDiffEntry
                {
                    EntityId = entityId,
                    LocalVersion = localVer,
                    RemoteVersion = remoteVer,
                    IsIncompatibleLocally = isolated
                });
            }
        }

        return true;
    }

    private void CommitChange(Action<UserProfile> change, bool selectionChanged = false, string? changedEntityId = null)
    {
        lock (_profileGate)
        {
            var next = new UserProfile
            {
                SchemaVersion = _profile.SchemaVersion,
                SelectedVersionByEntity = new(_profile.SelectedVersionByEntity, StringComparer.OrdinalIgnoreCase),
                SavedPresets = new(_profile.SavedPresets, StringComparer.OrdinalIgnoreCase)
            };
            change(next);
            _profile = next;
            if (selectionChanged) RebuildActiveSnapshots();
            if (_updateStorage != null)
                PendingProfileUpdate = PersistChange(change, ++_revision);
            else
            {
                try { _writeStorage(JsonSerializer.Serialize(next, WriteOptions)); }
                catch (Exception ex) { ReportStorageError(ex.Message); }
            }
        }
        if (selectionChanged)
        {
            ProfileChanged?.Invoke();
            ProfileChangedWithScope?.Invoke(changedEntityId);
        }
    }

    private async Task PersistChange(Action<UserProfile> change, long revision)
    {
        UserProfile? merged = null;
        try
        {
            bool saved = await _updateStorage!(json =>
            {
                merged = string.IsNullOrWhiteSpace(json) ? new UserProfile() : ReadProfile(json);
                change(merged);
                return JsonSerializer.Serialize(merged, WriteOptions);
            });
            if (!saved || merged == null) return;
        }
        catch (Exception ex)
        {
            ReportStorageError(ex.Message);
            return;
        }

        // Resume on the caller's game context. An older completion must not replace newer local edits.
        bool refresh;
        lock (_profileGate)
        {
            if (revision != _revision) return;
            var previous = _profile.SelectedVersionByEntity;
            var current = merged.SelectedVersionByEntity;
            refresh = _runOverride == null && (previous.Count != current.Count ||
                current.Any(pair => previous.GetValueOrDefault(pair.Key) != pair.Value));
            _profile = merged;
            if (refresh) RebuildActiveSnapshots();
        }
        if (refresh)
        {
            ProfileChanged?.Invoke();
            ProfileChangedWithScope?.Invoke(null);
        }
    }

    public void RebuildActiveSnapshots()
    {
        lock (_profileGate)
        {
            _effective = BuildEffectiveProfile(CurrentSelection);
        }
    }

    public string GetEffectiveFingerprint(IReadOnlyDictionary<string, string> selection)
        => BuildEffectiveProfile(selection).Fingerprint;

    private EffectiveProfile BuildEffectiveProfile(IReadOnlyDictionary<string, string> selection)
    {
        var rebuilt = new Dictionary<string, VersionSnapshot>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, string> kvp in selection)
        {
            VersionSnapshot? snap = _registry.ResolveSnapshot(kvp.Key, selection);
            if (snap != null && _isSnapshotHealthy(snap.EntityId, snap.TargetVersion))
            {
                rebuilt[snap.EntityId] = snap;
            }
        }
        var versions = rebuilt.ToFrozenDictionary(x => x.Key, x => x.Value.TargetVersion, StringComparer.OrdinalIgnoreCase);
        return new EffectiveProfile(rebuilt.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase), versions,
            versions.Count == 0 ? "vanilla" : ProfileShareCode.ComputeFingerprint(versions));
    }

    public void EnterRunOverride(IReadOnlyDictionary<string, string> selection)
        => SwapRunOverride(selection);

    public void ExitRunOverride() => SwapRunOverride(null);

    internal IReadOnlyDictionary<string, string>? SwapRunOverride(IReadOnlyDictionary<string, string>? selection)
    {
        IReadOnlyDictionary<string, string>? previous;
        IReadOnlyDictionary<string, string>? next = selection?.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
        EffectiveProfile before;

        lock (_profileGate)
        {
            previous = _runOverride;
            if (ReferenceEquals(previous, next)) return previous;

            before = _effective;
            var after = BuildEffectiveProfile(next ?? SelectedVersions);
            _runOverride = next;
            _effective = after;
        }

        try
        {
            ProfileChanged?.Invoke();
            ProfileChangedWithScope?.Invoke(null);
        }
        catch
        {
            lock (_profileGate)
            {
                if (ReferenceEquals(_runOverride, next))
                {
                    _runOverride = previous;
                    _effective = before;
                }
            }
            throw;
        }
        return previous;
    }

}
