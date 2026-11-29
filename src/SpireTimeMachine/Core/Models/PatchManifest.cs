using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace SpireTimeMachine.Core.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum EntityKind
{
    Card,
    Monster,
    Relic,
    Ancient,
    Event,
    Power,
    Potion
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RollbackTier
{
    DataOnly = 1,
    BehaviorPatch = 2,
    FullRework = 3,
    LegacyRemoved = 4
}

[Flags]
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ChangeDirection
{
    None = 0,
    /// <summary>Pure disadvantage to the player (card/relic/event nerf, or monster buff).</summary>
    PlayerNerf = 1 << 0,
    /// <summary>Contradictory adjustment leaning toward weakening the player.</summary>
    MixedLeansNerf = 1 << 1,
    /// <summary>Balanced trade-off or neutral mechanical rework.</summary>
    MixedNeutral = 1 << 2,
    /// <summary>Contradictory adjustment leaning toward strengthening the player.</summary>
    MixedLeansBuff = 1 << 3,
    /// <summary>Pure benefit to the player (card/relic/event buff, or monster nerf).</summary>
    PlayerBuff = 1 << 4
}

public sealed class PatchFile
{
    [JsonPropertyName("supportedGameVersions")]
    public string SupportedGameVersions { get; set; } = "*";

    [JsonPropertyName("patchVersion")]
    public string PatchVersion { get; set; } = string.Empty;

    [JsonPropertyName("previousVersion")]
    public string PreviousVersion { get; set; } = string.Empty;

    [JsonPropertyName("releaseDate")]
    public string ReleaseDate { get; set; } = string.Empty;

    [JsonPropertyName("title")]
    public Dictionary<string, string> Title { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    [JsonPropertyName("entries")]
    public List<PatchEntry> Entries { get; set; } = new();

    public string GetLocalizedTitle(string lang)
    {
        if (!string.IsNullOrWhiteSpace(lang) && Title.TryGetValue(lang, out string? value) && !string.IsNullOrWhiteSpace(value))
        {
            return value;
        }
        string primary = LocaleHelper.NormalizeToSupportedLocale(lang);
        if (Title.TryGetValue(primary, out value) && !string.IsNullOrWhiteSpace(value))
        {
            return value;
        }
        string secondary = primary == "eng" ? "zhs" : "eng";
        if (Title.TryGetValue(secondary, out value) && !string.IsNullOrWhiteSpace(value))
        {
            return value;
        }
        return $"v{PatchVersion}";
    }
}

public sealed class PatchEntry
{
    [JsonPropertyName("supportedGameVersions")]
    public string SupportedGameVersions { get; set; } = "*";

    /// <summary>Canonical StS2 ModelId string, e.g. "CARD.CHO_READY", "MONSTER.AXEBOT", "RELIC.SIGNET_RING".</summary>
    [JsonPropertyName("entityId")]
    public string EntityId { get; set; } = string.Empty;

    /// <summary>Concrete C# type name inside sts2.dll (e.g. "Axebot"), required for Monster property patching and diagnostics.</summary>
    [JsonPropertyName("className")]
    public string ClassName { get; set; } = string.Empty;

    [JsonPropertyName("entityKind")]
    public EntityKind EntityKind { get; set; }

    /// <summary>Grouping label such as Fool, Ironclad, Silent, Regent, Defect, Necrobinder, Colorless, Ancient, Act1, Act2, Act3.</summary>
    [JsonPropertyName("group")]
    public string Group { get; set; } = string.Empty;

    [JsonPropertyName("tier")]
    public RollbackTier Tier { get; set; } = RollbackTier.DataOnly;

    [JsonPropertyName("directions")]
    public List<ChangeDirection> Directions { get; set; } = new();

    /// <summary>
    /// Optional Rule-2 peak-version override for rare "nerf then buff" multi-patch timelines.
    /// Accepts a specific targetVersion (e.g. "0.107.1"), "latest", or "skip" so one-click
    /// disadvantage presets never accidentally revert a stronger current card to a weaker old version.
    /// </summary>
    [JsonPropertyName("presetTargetVersion")]
    public string? PresetTargetVersion { get; set; }

    [JsonPropertyName("summary")]
    public Dictionary<string, string> Summary { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    [JsonPropertyName("rollbackTo")]
    public EntityRollbackPayload RollbackTo { get; set; } = new();

    [JsonIgnore]
    public ChangeDirection CombinedDirections
    {
        get
        {
            ChangeDirection combined = ChangeDirection.None;
            foreach (ChangeDirection d in Directions)
            {
                combined |= d;
            }
            return combined;
        }
    }

    public string GetLocalizedSummary(string lang)
    {
        if (!string.IsNullOrWhiteSpace(lang) && Summary.TryGetValue(lang, out string? value) && !string.IsNullOrWhiteSpace(value))
        {
            return value;
        }
        string primary = LocaleHelper.NormalizeToSupportedLocale(lang);
        if (Summary.TryGetValue(primary, out value) && !string.IsNullOrWhiteSpace(value))
        {
            return value;
        }
        string secondary = primary == "eng" ? "zhs" : "eng";
        if (Summary.TryGetValue(secondary, out value) && !string.IsNullOrWhiteSpace(value))
        {
            return value;
        }
        return string.Empty;
    }
}

public sealed class EntityRollbackPayload
{
    [JsonPropertyName("card")]
    public CardOverride? Card { get; set; }

    [JsonPropertyName("monster")]
    public MonsterOverride? Monster { get; set; }

    [JsonPropertyName("relic")]
    public RelicOverride? Relic { get; set; }

    [JsonPropertyName("ancient")]
    public AncientOverride? Ancient { get; set; }

    [JsonPropertyName("event")]
    public EventOverride? Event { get; set; }

    [JsonPropertyName("handlerId")]
    public string? HandlerId { get; set; }

    /// <summary>
    /// When true, rolling back to this historical version disables/excludes this newly-added entity
    /// from active gameplay pools (card rewards/shops/transforms, Neow Ancient offerings, or Act event pools)
    /// while preserving ModelDb & Compendium safety.
    /// </summary>
    [JsonPropertyName("disableEntity")]
    public bool DisableEntity { get; set; }

    /// <summary>Optional localized raw text overrides: lang -> (locKey -> raw SmartFormat string).</summary>
    [JsonPropertyName("locOverrides")]
    public Dictionary<string, Dictionary<string, string>>? LocOverrides { get; set; }

    [JsonIgnore]
    public Dictionary<string, decimal>? EventCanonicalVars => Event?.CanonicalVars ?? Ancient?.CanonicalVars;
}
