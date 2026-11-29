using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace SpireTimeMachine.Core.Models;

public sealed class CardOverride
{
    [JsonPropertyName("energyCost")]
    public int? EnergyCost { get; set; }

    [JsonPropertyName("starCost")]
    public int? StarCost { get; set; }

    [JsonPropertyName("rarity")]
    public string? Rarity { get; set; }

    [JsonPropertyName("addKeywords")]
    public List<string>? AddKeywords { get; set; }

    [JsonPropertyName("removeKeywords")]
    public List<string>? RemoveKeywords { get; set; }

    [JsonPropertyName("canonicalVars")]
    public Dictionary<string, decimal>? CanonicalVars { get; set; }

    /// <summary>
    /// When true, replaces vanilla OnUpgrade() with the historical upgrade deltas/cost/keywords defined below.
    /// When false, vanilla OnUpgrade() runs normally on top of the rolled-back base values.
    /// </summary>
    [JsonPropertyName("replaceUpgrade")]
    public bool ReplaceUpgrade { get; set; }

    [JsonPropertyName("upgradeDeltas")]
    public Dictionary<string, decimal>? UpgradeDeltas { get; set; }

    [JsonPropertyName("upgradeEnergyCostBy")]
    public int? UpgradeEnergyCostBy { get; set; }

    [JsonPropertyName("upgradeStarCostBy")]
    public int? UpgradeStarCostBy { get; set; }

    [JsonPropertyName("upgradeAddKeywords")]
    public List<string>? UpgradeAddKeywords { get; set; }

    [JsonPropertyName("upgradeRemoveKeywords")]
    public List<string>? UpgradeRemoveKeywords { get; set; }

    /// <summary>
    /// Optional Godot resource path (e.g. <c>res://SpireTimeMachine/assets/legacy/cards/scare.png</c>)
    /// overriding the card's Portrait and BigPortrait when this historical snapshot is active or previewed.
    /// </summary>
    [JsonPropertyName("portraitResPath")]
    public string? PortraitResPath { get; set; }

    [JsonIgnore]
    public bool HasCustomUpgrade =>
        ReplaceUpgrade ||
        (UpgradeDeltas is { Count: > 0 }) ||
        UpgradeEnergyCostBy.HasValue ||
        UpgradeStarCostBy.HasValue ||
        (UpgradeAddKeywords is { Count: > 0 }) ||
        (UpgradeRemoveKeywords is { Count: > 0 });
}

public sealed class MonsterIntValue
{
    [JsonPropertyName("base")]
    public int Base { get; set; }

    [JsonPropertyName("ascension")]
    public int? Ascension { get; set; }

    /// <summary>AscensionLevel enum name, e.g. "ToughEnemies" (HP) or "DeadlyEnemies" (Damage/Powers).</summary>
    [JsonPropertyName("ascensionLevel")]
    public string AscensionLevel { get; set; } = "DeadlyEnemies";

    /// <summary>
    /// Optional name of another int property on the same MonsterModel whose runtime value is added
    /// (e.g. "RespawnMaxHpBonus" on Axebot when rolling back HP range while keeping respawn bonus).
    /// </summary>
    [JsonPropertyName("addInstanceProperty")]
    public string? AddInstanceProperty { get; set; }

    /// <summary>
    /// Optional flat delta added on top of the historical base/ascension value when Dread mode
    /// (<c>AscensionHelper.IsDread()</c>) is active (e.g. +2 Slippery on Vantom, +5 StrongTackle on TorchHeadAmalgam).
    /// </summary>
    [JsonPropertyName("dreadDelta")]
    public int? DreadDelta { get; set; }
}

public sealed class MonsterOverride
{
    [JsonPropertyName("minInitialHp")]
    public MonsterIntValue? MinInitialHp { get; set; }

    [JsonPropertyName("maxInitialHp")]
    public MonsterIntValue? MaxInitialHp { get; set; }

    /// <summary>Property name -> historical value (supports private/public, instance/static int getters).</summary>
    [JsonPropertyName("intProperties")]
    public Dictionary<string, MonsterIntValue>? IntProperties { get; set; }
}

public sealed class RelicOverride
{
    [JsonPropertyName("rarity")]
    public string? Rarity { get; set; }

    [JsonPropertyName("canonicalVars")]
    public Dictionary<string, decimal>? CanonicalVars { get; set; }
}

public sealed class AncientOverride
{
    [JsonPropertyName("canonicalVars")]
    public Dictionary<string, decimal>? CanonicalVars { get; set; }
}

public sealed class EventOverride
{
    [JsonPropertyName("canonicalVars")]
    public Dictionary<string, decimal>? CanonicalVars { get; set; }
}
