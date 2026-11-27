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
    public bool IsUnknownLocally { get; init; }
    public bool IsIncompatibleLocally { get; init; }
}

public sealed record ProfileImportResult(int AppliedCount, IReadOnlyList<string> SkippedUnknown, IReadOnlyList<string> Isolated);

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
    private readonly Func<bool> _isRunInProgress;
    private readonly Func<string, string, bool> _isSnapshotHealthy;

    private UserProfile _profile = new();
    private IReadOnlyDictionary<string, string>? _runOverride;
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

    public ProfileManager(
        RollbackRegistry registry,
        Func<string?> readStorage,
        Action<string> writeStorage,
        Func<bool>? isRunInProgress = null,
        Func<string, string, bool>? isSnapshotHealthy = null)
    {
        _registry = registry;
        _readStorage = readStorage;
        _writeStorage = writeStorage;
        _isRunInProgress = isRunInProgress ?? (() => false);
        _isSnapshotHealthy = isSnapshotHealthy ?? ((_, _) => true);
    }

    public void Load()
    {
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
            if (ProfileShareCode.TryReadSelection(property, out string id, out string version) &&
                !version.Equals(RollbackRegistry.LatestVersionToken, StringComparison.OrdinalIgnoreCase))
                result[id] = version;
        }
        return result;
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
        if (string.IsNullOrWhiteSpace(targetVersion) ||
            string.Equals(targetVersion, RollbackRegistry.LatestVersionToken, StringComparison.OrdinalIgnoreCase))
        {
            _profile.SelectedVersionByEntity.Remove(normalizedId);
        }
        else
        {
            string normalizedVersion = VersionComparer.Normalize(targetVersion);
            EntityTimeline? timeline = _registry.GetTimeline(normalizedId);
            if (timeline?.FindByTargetVersion(normalizedVersion) == null || !_isSnapshotHealthy(normalizedId, normalizedVersion))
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

        var next = merge
            ? new Dictionary<string, string>(_profile.SelectedVersionByEntity, StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (KeyValuePair<string, string> kvp in selection)
        {
            string normalizedId = kvp.Key.Trim().ToUpperInvariant();
            string normalizedVersion = VersionComparer.Normalize(kvp.Value);

            if (string.Equals(normalizedVersion, RollbackRegistry.LatestVersionToken, StringComparison.OrdinalIgnoreCase))
            {
                next.Remove(normalizedId);
                continue;
            }

            EntityTimeline? timeline = _registry.GetTimeline(normalizedId);
            if (timeline != null && timeline.FindByTargetVersion(normalizedVersion) != null)
            {
                next[normalizedId] = normalizedVersion;
            }
        }

        _profile.SelectedVersionByEntity = next;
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
        return ProfileShareCode.Encode(CurrentSelection);
    }

    public ProfileMutationStatus ImportShareCode(string shareCode, out string? error)
        => ImportShareCode(shareCode, out _, out error);

    public ProfileMutationStatus ImportShareCode(string shareCode, out ProfileImportResult result, out string? error)
    {
        result = new ProfileImportResult(0, Array.Empty<string>(), Array.Empty<string>());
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

        var unknown = new List<string>();
        var isolated = new List<string>();
        foreach (var (id, version) in decoded.OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            if (version.Equals(RollbackRegistry.LatestVersionToken, StringComparison.OrdinalIgnoreCase)) continue;
            if (_registry.GetTimeline(id)?.FindByTargetVersion(version) == null) unknown.Add($"{id}@{version}");
            else if (!_isSnapshotHealthy(id, version)) isolated.Add($"{id}@{version}");
        }
        ProfileMutationStatus status = ApplySelection(decoded);
        if (status == ProfileMutationStatus.Applied)
            result = new ProfileImportResult(ActiveRollbackCount, unknown, isolated);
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

        remoteFingerprint = ProfileShareCode.ComputeFingerprint(decoded);
        var allKeys = new SortedSet<string>(CurrentSelection.Keys, StringComparer.OrdinalIgnoreCase);
        allKeys.UnionWith(decoded.Keys);

        foreach (string entityId in allKeys)
        {
            string localVer = CurrentSelection.GetValueOrDefault(entityId, RollbackRegistry.LatestVersionToken);
            string remoteVer = decoded.GetValueOrDefault(entityId, RollbackRegistry.LatestVersionToken);
            bool remoteRequestsRollback = !remoteVer.Equals(RollbackRegistry.LatestVersionToken, StringComparison.OrdinalIgnoreCase);
            bool unknown = remoteRequestsRollback && _registry.GetTimeline(entityId)?.FindByTargetVersion(remoteVer) == null;
            bool isolated = remoteRequestsRollback && !unknown && !_isSnapshotHealthy(entityId, remoteVer);

            if (unknown || isolated || !string.Equals(localVer, remoteVer, StringComparison.OrdinalIgnoreCase))
            {
                diffs.Add(new ProfileDiffEntry
                {
                    EntityId = entityId,
                    LocalVersion = localVer,
                    RemoteVersion = remoteVer,
                    IsUnknownLocally = unknown,
                    IsIncompatibleLocally = isolated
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
        => _effective = BuildEffectiveProfile(CurrentSelection);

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
        var previous = _runOverride;
        var next = selection?.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
        if (ReferenceEquals(previous, next)) return previous;

        var before = _effective;
        var after = BuildEffectiveProfile(next ?? SelectedVersions);
        _runOverride = next;
        _effective = after;
        try
        {
            ProfileChanged?.Invoke();
            ProfileChangedWithScope?.Invoke(null);
        }
        catch
        {
            _runOverride = previous;
            _effective = before;
            throw;
        }
        return previous;
    }

    private void Save()
    {
        string json = JsonSerializer.Serialize(_profile, WriteOptions);
        try { _writeStorage(json); }
        catch (Exception ex) { ReportStorageError(ex.Message); }
    }
}
