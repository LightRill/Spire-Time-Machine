using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SpireTimeMachine.Core.Models;

namespace SpireTimeMachine.Core;

/// <summary>
/// Represents one selectable historical rollback target for an entity.
/// </summary>
public sealed class VersionSnapshot
{
    public required string EntityId { get; init; }
    public required string ClassName { get; init; }
    public required EntityKind EntityKind { get; init; }
    public required string Group { get; init; }

    /// <summary>The patch that introduced the change being undone (e.g. "0.114.0").</summary>
    public required string IntroducedInPatch { get; init; }

    /// <summary>The historical version state restored when this snapshot is selected (e.g. "0.113.0").</summary>
    public required string TargetVersion { get; init; }

    public required string ReleaseDate { get; init; }
    public required RollbackTier Tier { get; init; }
    public required ChangeDirection Directions { get; init; }
    public required PatchEntry Entry { get; init; }

    public bool IsDisabledInVersion => Entry.RollbackTo.DisableEntity;
}

/// <summary>
/// Ordered rollback timeline for a single entity (Card, Monster, Relic, Ancient, or Power).
/// Snapshots are ordered from newest target version to oldest target version.
/// </summary>
public sealed class EntityTimeline
{
    public required string EntityId { get; init; }
    public required string ClassName { get; init; }
    public required EntityKind EntityKind { get; init; }
    public required string Group { get; init; }

    /// <summary>Ordered newest TargetVersion first (e.g. ["0.111.1", "0.107.1"]).</summary>
    public required IReadOnlyList<VersionSnapshot> Snapshots { get; init; }

    public bool HasDisabledVersion => Snapshots.Any(s => s.IsDisabledInVersion);
    public bool IsPureAddedContentTimeline => Snapshots.Count > 0 && Snapshots.All(s => s.IsDisabledInVersion);

    public VersionSnapshot? FindByTargetVersion(string? targetVersion)
    {
        if (string.IsNullOrWhiteSpace(targetVersion) ||
            string.Equals(targetVersion, RollbackRegistry.LatestVersionToken, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string normalized = VersionComparer.Normalize(targetVersion);
        return Snapshots.FirstOrDefault(s =>
            string.Equals(s.TargetVersion, normalized, StringComparison.OrdinalIgnoreCase));
    }


}

/// <summary>
/// Loads patch JSON manifests and indexes per-entity version timelines + smart preset generators.
/// </summary>
public sealed class RollbackRegistry
{
    public string ManifestDigest { get; private set; } = Convert.ToHexString(SHA256.HashData(Array.Empty<byte>()))[..8];

    public const string LatestVersionToken = "latest";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private readonly List<PatchFile> _patchFiles = new();
    private readonly Dictionary<string, EntityTimeline> _timelinesByEntity = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<PatchFile> PatchFiles => _patchFiles;
    public IReadOnlyDictionary<string, EntityTimeline> TimelinesByEntity => _timelinesByEntity;

    public IEnumerable<EntityTimeline> AllTimelines => _timelinesByEntity.Values;

    public void LoadFromJsonStrings(IEnumerable<string> jsonContents)
    {
        var loaded = new List<PatchFile>();
        foreach (string json in jsonContents)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                continue;
            }
            PatchFile? file = JsonSerializer.Deserialize<PatchFile>(json, JsonOptions);
            if (file != null && !string.IsNullOrWhiteSpace(file.PatchVersion))
            {
                file.PatchVersion = VersionComparer.Normalize(file.PatchVersion);
                file.PreviousVersion = VersionComparer.Normalize(file.PreviousVersion);
                loaded.Add(file);
            }
        }

        RebuildIndex(loaded);
    }

    public void LoadFromPatchFiles(IEnumerable<PatchFile> files)
    {
        RebuildIndex(files.ToList());
    }

    private void RebuildIndex(List<PatchFile> files)
    {
        _patchFiles.Clear();
        _timelinesByEntity.Clear();

        // Sort newest patch first.
        files.Sort((a, b) => VersionComparer.Instance.Compare(b.PatchVersion, a.PatchVersion));
        _patchFiles.AddRange(files);

        var grouped = new Dictionary<string, List<VersionSnapshot>>(StringComparer.OrdinalIgnoreCase);

        foreach (PatchFile file in _patchFiles)
        {
            foreach (PatchEntry entry in file.Entries)
            {
                if (string.IsNullOrWhiteSpace(entry.EntityId))
                {
                    continue;
                }

                string normalizedId = entry.EntityId.Trim().ToUpperInvariant();
                entry.EntityId = normalizedId;

                var snapshot = new VersionSnapshot
                {
                    EntityId = normalizedId,
                    ClassName = entry.ClassName,
                    EntityKind = entry.EntityKind,
                    Group = entry.Group,
                    IntroducedInPatch = file.PatchVersion,
                    TargetVersion = file.PreviousVersion,
                    ReleaseDate = file.ReleaseDate,
                    Tier = entry.Tier,
                    Directions = entry.CombinedDirections,
                    Entry = entry
                };

                if (!grouped.TryGetValue(normalizedId, out List<VersionSnapshot>? list))
                {
                    list = new List<VersionSnapshot>();
                    grouped[normalizedId] = list;
                }

                // Prevent duplicate targetVersion for the same entity (newest loaded wins).
                if (!list.Any(s => string.Equals(s.TargetVersion, snapshot.TargetVersion, StringComparison.OrdinalIgnoreCase)))
                {
                    list.Add(snapshot);
                }
            }
        }

        // JSON encodes field boundaries unambiguously; display language and file enumeration order are irrelevant.
        var manifestRows = grouped.Values.SelectMany(rows => rows)
            .OrderBy(s => s.IntroducedInPatch, StringComparer.Ordinal)
            .ThenBy(s => s.EntityId, StringComparer.Ordinal)
            .ThenBy(s => s.TargetVersion, StringComparer.Ordinal)
            .Select(s => new { s.IntroducedInPatch, s.EntityId, s.TargetVersion, s.IsDisabledInVersion, s.Entry.RollbackTo.HandlerId });
        ManifestDigest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(manifestRows))))[..8];

        foreach (KeyValuePair<string, List<VersionSnapshot>> kvp in grouped)
        {
            List<VersionSnapshot> snapshots = kvp.Value;
            snapshots.Sort((a, b) => VersionComparer.Instance.Compare(b.TargetVersion, a.TargetVersion));
            VersionSnapshot head = snapshots[0];

            _timelinesByEntity[kvp.Key] = new EntityTimeline
            {
                EntityId = head.EntityId,
                ClassName = head.ClassName,
                EntityKind = head.EntityKind,
                Group = head.Group,
                Snapshots = snapshots
            };
        }
    }

    public EntityTimeline? GetTimeline(string entityId)
    {
        return _timelinesByEntity.TryGetValue(entityId, out EntityTimeline? timeline) ? timeline : null;
    }

    public VersionSnapshot? ResolveSnapshot(string entityId, IReadOnlyDictionary<string, string> selection)
    {
        if (!selection.TryGetValue(entityId, out string? targetVersion))
        {
            return null;
        }
        return GetTimeline(entityId)?.FindByTargetVersion(targetVersion);
    }

    /// <summary>
    /// Computes a selection map reverting entities matching <paramref name="requiredMask"/> using
    /// Plan C + Rule 2 safe-rollback semantics:
    /// - Single-patch mode (<paramref name="onlyFromPatchVersion"/> != null): reverts matching entries from that exact patch.
    /// - Full-history disadvantage mode (PlayerNerf / MixedLeansNerf):
    ///   1) Honors explicit Rule-2 <c>PresetTargetVersion</c> overrides for rare "nerf then buff" timelines
    ///      ("skip"/"latest" keeps official latest; concrete version pins to the designated peak version).
    ///   2) Walks newest-to-oldest and STOPS immediately upon encountering a player-positive change
    ///      (PlayerBuff / MixedLeansBuff) so "buff then nerf" preserves the buff and "nerf then buff"
    ///      never accidentally downgrades a stronger current card.
    /// </summary>
    public Dictionary<string, string> BuildPresetByDirections(
        ChangeDirection requiredMask,
        string? onlyFromPatchVersion = null,
        Func<EntityTimeline, bool>? entityFilter = null)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? normalizedPatch = onlyFromPatchVersion == null ? null : VersionComparer.Normalize(onlyFromPatchVersion);

        const ChangeDirection disadvantageBits = ChangeDirection.PlayerNerf | ChangeDirection.MixedLeansNerf;
        const ChangeDirection advantageBits = ChangeDirection.PlayerBuff | ChangeDirection.MixedLeansBuff;
        bool isDisadvantagePreset = (requiredMask & disadvantageBits) != 0 && (requiredMask & advantageBits) == 0;

        foreach (EntityTimeline timeline in _timelinesByEntity.Values)
        {
            if (entityFilter != null && !entityFilter(timeline))
            {
                continue;
            }

            if (normalizedPatch != null)
            {
                VersionSnapshot? singlePatchMatch = timeline.Snapshots.FirstOrDefault(s =>
                    (s.Directions & requiredMask) != 0 &&
                    string.Equals(s.IntroducedInPatch, normalizedPatch, StringComparison.OrdinalIgnoreCase));
                if (singlePatchMatch != null)
                {
                    result[timeline.EntityId] = singlePatchMatch.TargetVersion;
                }
                continue;
            }

            if (isDisadvantagePreset)
            {
                // Rule 2: Check for an explicit peak-version override on the timeline (newest declaration wins).
                string? explicitTarget = timeline.Snapshots
                    .Select(s => s.Entry.PresetTargetVersion)
                    .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

                if (!string.IsNullOrWhiteSpace(explicitTarget))
                {
                    if (string.Equals(explicitTarget, "skip", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(explicitTarget, LatestVersionToken, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    bool hasAnyMatchingDisadvantage = timeline.Snapshots.Any(s => (s.Directions & requiredMask) != 0);
                    VersionSnapshot? pinned = hasAnyMatchingDisadvantage ? timeline.FindByTargetVersion(explicitTarget) : null;
                    if (pinned != null)
                    {
                        result[timeline.EntityId] = pinned.TargetVersion;
                    }
                    continue;
                }

                // Rule 1 / Default monotonic safe walk (newest -> oldest):
                // Keep rolling past matching disadvantages & neutral reworks, but STOP on any player-positive change.
                string? bestTarget = null;
                foreach (VersionSnapshot snap in timeline.Snapshots)
                {
                    if ((snap.Directions & advantageBits) != 0)
                    {
                        break;
                    }
                    if ((snap.Directions & requiredMask) != 0)
                    {
                        bestTarget = snap.TargetVersion;
                    }
                }

                if (bestTarget != null)
                {
                    result[timeline.EntityId] = bestTarget;
                }
            }
            else
            {
                VersionSnapshot? match = timeline.Snapshots.LastOrDefault(s => (s.Directions & requiredMask) != 0);
                if (match != null)
                {
                    result[timeline.EntityId] = match.TargetVersion;
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Computes a selection map reverting every entity modified in <paramref name="patchVersion"/> to its previous version.
    /// </summary>
    public Dictionary<string, string> BuildPresetRevertPatch(string patchVersion)
    {
        string normalized = VersionComparer.Normalize(patchVersion);
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (EntityTimeline timeline in _timelinesByEntity.Values)
        {
            VersionSnapshot? match = timeline.Snapshots.FirstOrDefault(s =>
                string.Equals(s.IntroducedInPatch, normalized, StringComparison.OrdinalIgnoreCase));
            if (match != null)
            {
                result[timeline.EntityId] = match.TargetVersion;
            }
        }

        return result;
    }

    /// <summary>
    /// Computes a selection map reverting every change introduced AFTER <paramref name="targetVersion"/>
    /// by choosing each entity's snapshot immediately before its earliest post-target patch.
    /// </summary>
    public Dictionary<string, string> BuildPresetPinToVersion(string targetVersion)
    {
        string normalized = VersionComparer.Normalize(targetVersion);
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (EntityTimeline timeline in _timelinesByEntity.Values)
        {
            // Snapshots are ordered newest-first, so LastOrDefault picks the earliest patch > targetVersion.
            VersionSnapshot? snap = timeline.Snapshots.LastOrDefault(s =>
                VersionComparer.Instance.Compare(s.IntroducedInPatch, normalized) > 0);
            if (snap != null)
            {
                result[timeline.EntityId] = snap.TargetVersion;
            }
        }

        return result;
    }
}
