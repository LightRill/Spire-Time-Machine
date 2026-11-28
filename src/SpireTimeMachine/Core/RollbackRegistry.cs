using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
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
    internal string PatchSupportedGameVersions { get; init; } = "*";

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
    public string ManifestDigest { get; private set; } = ComputeManifestDigest([], ModEntry.GameplayBehaviorRevision);

    public const string LatestVersionToken = "latest";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private readonly List<PatchFile> _patchFiles = new();
    private readonly Dictionary<string, EntityTimeline> _timelinesByEntity = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _canonicalEntityIndices = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<PatchFile> PatchFiles => _patchFiles;
    public IReadOnlyDictionary<string, EntityTimeline> TimelinesByEntity => _timelinesByEntity;
    public IReadOnlyList<EntityTimeline> CanonicalTimelines { get; private set; } = Array.Empty<EntityTimeline>();
    public IReadOnlyDictionary<string, int> CanonicalEntityIndices => _canonicalEntityIndices;
    public IReadOnlyList<int[]> ShareCodeBasePresets { get; private set; } = Array.Empty<int[]>();
    private volatile ShareCodeCodecTable? _codecTable;
    internal ShareCodeCodecTable? CodecTable => _codecTable;
    public uint ShareCodeTableHash => _codecTable?.TableHash ?? 0;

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
                    PatchSupportedGameVersions = file.SupportedGameVersions,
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

        ManifestDigest = ComputeManifestDigest(grouped.Values.SelectMany(rows => rows), ModEntry.GameplayBehaviorRevision);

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

        RebuildShareCodeTable();
    }

    internal static string ComputeManifestDigest(IEnumerable<VersionSnapshot> snapshots, int behaviorRevision)
    {
        static IEnumerable<string> Keywords(List<string>? names) =>
            (names ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);

        static IEnumerable<KeyValuePair<string, T>> Entries<T>(Dictionary<string, T>? values) =>
            (values ?? []).OrderBy(pair => pair.Key, StringComparer.Ordinal);

        // Decimal values with different JSON scales can represent the same game value.
        static IEnumerable<KeyValuePair<string, string>> Vars(Dictionary<string, decimal>? values) =>
            Entries(values).Select(pair => KeyValuePair.Create(pair.Key,
                pair.Value.ToString("G29", CultureInfo.InvariantCulture)));

        var rows = snapshots.OrderBy(s => s.IntroducedInPatch, StringComparer.Ordinal)
            .ThenBy(s => s.EntityId, StringComparer.Ordinal)
            .ThenBy(s => s.TargetVersion, StringComparer.Ordinal)
            .Select(s =>
            {
                var payload = s.Entry.RollbackTo;
                var card = payload.Card;
                return new
                {
                    s.IntroducedInPatch, s.EntityId, s.TargetVersion, s.ClassName, s.EntityKind,
                    s.PatchSupportedGameVersions, s.Entry.SupportedGameVersions, s.IsDisabledInVersion, payload.HandlerId,
                    Card = new
                    {
                        EnergyCost = card?.EnergyCost, StarCost = card?.StarCost, Rarity = card?.Rarity,
                        AddKeywords = Keywords(card?.AddKeywords), RemoveKeywords = Keywords(card?.RemoveKeywords),
                        CanonicalVars = Vars(card?.CanonicalVars), ReplaceUpgrade = card?.ReplaceUpgrade ?? false,
                        UpgradeDeltas = Vars(card?.UpgradeDeltas), UpgradeEnergyCostBy = card?.UpgradeEnergyCostBy,
                        UpgradeStarCostBy = card?.UpgradeStarCostBy, UpgradeAddKeywords = Keywords(card?.UpgradeAddKeywords),
                        UpgradeRemoveKeywords = Keywords(card?.UpgradeRemoveKeywords)
                    },
                    Monster = new
                    {
                        MinInitialHp = payload.Monster?.MinInitialHp, MaxInitialHp = payload.Monster?.MaxInitialHp,
                        IntProperties = Entries(payload.Monster?.IntProperties)
                    },
                    Relic = new { Rarity = payload.Relic?.Rarity, CanonicalVars = Vars(payload.Relic?.CanonicalVars) },
                    Ancient = Vars(payload.Ancient?.CanonicalVars),
                    Event = Vars(payload.Event?.CanonicalVars)
                };
            });
        byte[] canonical = JsonSerializer.SerializeToUtf8Bytes(new { behaviorRevision, rows });
        return Convert.ToHexString(SHA256.HashData(canonical))[..8];
    }

    private void RebuildShareCodeTable()
    {
        EntityTimeline[] ordered = _timelinesByEntity.Values
            .OrderBy(t => t.EntityId, StringComparer.Ordinal)
            .ToArray();
        CanonicalTimelines = ordered;

        _canonicalEntityIndices.Clear();
        for (int i = 0; i < ordered.Length; i++)
        {
            _canonicalEntityIndices[ordered[i].EntityId] = i;
        }

        // Canonical built-in preset vectors used by compact STM2 delta encoding (max 64 presets).
        const ChangeDirection nerfOnly = ChangeDirection.PlayerNerf;
        const ChangeDirection nerfPlusMixed = ChangeDirection.PlayerNerf | ChangeDirection.MixedLeansNerf;

        int[] ToStateVector(IReadOnlyDictionary<string, string>? sel)
        {
            var vec = new int[ordered.Length];
            if (sel == null) return vec;
            foreach (KeyValuePair<string, string> kvp in sel)
            {
                if (!_canonicalEntityIndices.TryGetValue(kvp.Key, out int idx)) continue;
                string normalizedVer = VersionComparer.Normalize(kvp.Value);
                IReadOnlyList<VersionSnapshot> snaps = ordered[idx].Snapshots;
                for (int s = 0; s < snaps.Count; s++)
                {
                    if (string.Equals(snaps[s].TargetVersion, normalizedVer, StringComparison.OrdinalIgnoreCase))
                    {
                        vec[idx] = s + 1;
                        break;
                    }
                }
            }
            return vec;
        }

        var presets = new List<int[]>
        {
            new int[ordered.Length], // 0: vanilla (latest)
            ToStateVector(BuildPresetByDirections(nerfOnly)),
            ToStateVector(BuildPresetByDirections(nerfPlusMixed)),
            ToStateVector(BuildPresetByDirections(nerfOnly, entityFilter: t => t.EntityKind == EntityKind.Card || t.EntityId == "RELIC.CROSSBOW")),
            ToStateVector(BuildPresetByDirections(nerfPlusMixed, entityFilter: t => t.EntityKind == EntityKind.Card || t.EntityId == "RELIC.CROSSBOW")),
            ToStateVector(BuildPresetByDirections(nerfOnly, entityFilter: t => t.EntityKind == EntityKind.Monster)),
            ToStateVector(BuildPresetByDirections(nerfPlusMixed, entityFilter: t => t.EntityKind == EntityKind.Monster)),
            ToStateVector(BuildPresetByDirections(nerfOnly, entityFilter: t => t.EntityKind == EntityKind.Relic || t.EntityKind == EntityKind.Ancient)),
            ToStateVector(BuildPresetByDirections(nerfPlusMixed, entityFilter: t => t.EntityKind == EntityKind.Relic || t.EntityKind == EntityKind.Ancient)),
            ToStateVector(BuildPresetByDirections(nerfOnly, entityFilter: t => t.EntityKind == EntityKind.Event)),
            ToStateVector(BuildPresetByDirections(nerfPlusMixed, entityFilter: t => t.EntityKind == EntityKind.Event))
        };

        var seenPinVersions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (PatchFile pf in _patchFiles)
        {
            if (presets.Count >= 64) break;
            if (!string.IsNullOrWhiteSpace(pf.PreviousVersion) && seenPinVersions.Add(pf.PreviousVersion))
            {
                presets.Add(ToStateVector(BuildPresetPinToVersion(pf.PreviousVersion)));
            }
        }
        ShareCodeBasePresets = presets;

        // Hash the exact entity order, snapshot order, and built-in preset vectors so STM2 never mis-decodes across releases.
        var sb = new StringBuilder();
        sb.Append("STM2-TABLE-V1\n");
        foreach (EntityTimeline tl in ordered)
        {
            sb.Append(tl.EntityId).Append('=');
            for (int s = 0; s < tl.Snapshots.Count; s++)
            {
                if (s > 0) sb.Append(',');
                sb.Append(tl.Snapshots[s].TargetVersion);
            }
            sb.Append('\n');
        }
        sb.Append("PRESETS\n");
        foreach (int[] vec in presets)
        {
            for (int i = 0; i < vec.Length; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(vec[i]);
            }
            sb.Append('\n');
        }

        byte[] hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        var table = new ShareCodeCodecTable(BinaryPrimitives.ReadUInt32LittleEndian(hashBytes), ordered, presets);
        ProfileShareCode.RegisterTable(this, table);
        _codecTable = table;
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
