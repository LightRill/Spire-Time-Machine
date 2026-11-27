using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using SpireTimeMachine.Core;
using SpireTimeMachine.Core.Models;

namespace SpireTimeMachine.Engine;

/// <summary>
/// Tier 1 declarative Harmony engine for <see cref="CardModel"/>.
/// Intercepts canonical cost, star cost, rarity, keywords, DynamicVars initialization,
/// and custom upgrade deltas so Compendium, Upgrade Preview, Rewards, and Combat stay 100% consistent.
/// </summary>
public sealed class DataCardPatcher
{
    private static ProfileManager? _profiles;

    private static readonly FieldInfo? DynamicVarsField = AccessTools.Field(typeof(CardModel), "_dynamicVars");
    private static readonly FieldInfo? EnergyCostField = AccessTools.Field(typeof(CardModel), "_energyCost");
    private static readonly FieldInfo? KeywordsField = AccessTools.Field(typeof(CardModel), "_keywords");
    private static readonly FieldInfo? StarCostSetField = AccessTools.Field(typeof(CardModel), "_starCostSet");
    private static readonly FieldInfo? TitleLocStringField = AccessTools.Field(typeof(CardModel), "_titleLocString");
    private static readonly FieldInfo? IsUpgradingField = AccessTools.Field(typeof(CardModel), "_isUpgrading");
    private static readonly FieldInfo? CurrentUpgradeLevelField = AccessTools.Field(typeof(CardModel), "_currentUpgradeLevel");
    private static readonly FieldInfo? UpgradedEventField = AccessTools.Field(typeof(CardModel), "Upgraded");
    private static readonly MethodInfo? OnUpgradeMethod = AccessTools.Method(typeof(CardModel), "OnUpgrade");
    private static readonly MethodInfo? UpgradeStarCostByMethod = AccessTools.Method(typeof(CardModel), "UpgradeStarCostBy", new[] { typeof(int) });
    private static readonly MethodInfo? CalculatedVarUpdateValuesMethod = AccessTools.Method(typeof(CalculatedVar), "UpdateValues");

    private readonly HashSet<MethodBase> _patchedOverrides = new();

    public void Install(Harmony harmony, RollbackRegistry registry, ProfileManager profiles, CompatibilityGuard guard)
    {
        _profiles = profiles;

        guard.TryInstall(harmony, "Engine.Card.CanonicalEnergyCost", scoped =>
        {
            MethodInfo getter = AccessTools.PropertyGetter(typeof(CardModel), "CanonicalEnergyCost")
                ?? throw new MissingMethodException(nameof(CardModel), "get_CanonicalEnergyCost");
            scoped.Patch(getter, postfix: new HarmonyMethod(typeof(DataCardPatcher), nameof(AfterGetCanonicalEnergyCost)));
        }, msg => Log.Error(msg));

        guard.TryInstall(harmony, "Engine.Card.CanonicalStarCost", scoped =>
        {
            MethodInfo getter = AccessTools.PropertyGetter(typeof(CardModel), "CanonicalStarCost")
                ?? throw new MissingMethodException(nameof(CardModel), "get_CanonicalStarCost");
            scoped.Patch(getter, postfix: new HarmonyMethod(typeof(DataCardPatcher), nameof(AfterGetCanonicalStarCost)));
        }, msg => Log.Error(msg));

        guard.TryInstall(harmony, "Engine.Card.Rarity", scoped =>
        {
            MethodInfo getter = AccessTools.PropertyGetter(typeof(CardModel), "Rarity")
                ?? throw new MissingMethodException(nameof(CardModel), "get_Rarity");
            scoped.Patch(getter, postfix: new HarmonyMethod(typeof(DataCardPatcher), nameof(AfterGetRarity)));
        }, msg => Log.Error(msg));

        guard.TryInstall(harmony, "Engine.Card.DynamicVars", scoped =>
        {
            MethodInfo getter = AccessTools.PropertyGetter(typeof(CardModel), "DynamicVars")
                ?? throw new MissingMethodException(nameof(CardModel), "get_DynamicVars");
            scoped.Patch(
                getter,
                prefix: new HarmonyMethod(typeof(DataCardPatcher), nameof(BeforeGetDynamicVars)),
                postfix: new HarmonyMethod(typeof(DataCardPatcher), nameof(AfterGetDynamicVars)));
        }, msg => Log.Error(msg));

        guard.TryInstall(harmony, "Engine.Card.LocalKeywords", scoped =>
        {
            MethodInfo getter = AccessTools.PropertyGetter(typeof(CardModel), "LocalKeywords")
                ?? throw new MissingMethodException(nameof(CardModel), "get_LocalKeywords");
            scoped.Patch(
                getter,
                prefix: new HarmonyMethod(typeof(DataCardPatcher), nameof(BeforeGetLocalKeywords)),
                postfix: new HarmonyMethod(typeof(DataCardPatcher), nameof(AfterGetLocalKeywords)));
        }, msg => Log.Error(msg));

        guard.TryInstall(harmony, "Engine.Card.UpgradeInternal", scoped =>
        {
            MethodInfo method = AccessTools.Method(typeof(CardModel), nameof(CardModel.UpgradeInternal), new[] { typeof(bool) })
                ?? throw new MissingMethodException(nameof(CardModel), nameof(CardModel.UpgradeInternal));
            scoped.Patch(method, prefix: new HarmonyMethod(typeof(DataCardPatcher), nameof(BeforeUpgradeInternal)));
        }, msg => Log.Error(msg));

        EnsureSubclassPatches(harmony, registry, guard);
    }

    private void EnsureSubclassPatches(Harmony harmony, RollbackRegistry registry, CompatibilityGuard guard)
    {
        // Patch any concrete subclass overrides of CanonicalStarCost / CanonicalEnergyCost / Rarity referenced in manifests.
        Assembly sts2Assembly = typeof(CardModel).Assembly;
        foreach (EntityTimeline timeline in registry.AllTimelines)
        {
            if (timeline.EntityKind != EntityKind.Card || string.IsNullOrWhiteSpace(timeline.ClassName))
            {
                continue;
            }

            guard.TryInstall(harmony, timeline.EntityId, "*", nameof(DataCardPatcher), scoped =>
            {
                Type? cardType = sts2Assembly.GetType($"MegaCrit.Sts2.Core.Models.Cards.{timeline.ClassName}");
                if (cardType == null)
                {
                    throw new TypeLoadException($"Card type '{timeline.ClassName}' not found in sts2.dll.");
                }

                foreach (VersionSnapshot snap in timeline.Snapshots)
                {
                    CardOverride? ov = snap.Entry.RollbackTo.Card;
                    if (ov == null) continue;

                    if (ov.StarCost.HasValue)
                    {
                        PatchSubclassGetterIfOverridden(scoped, cardType, "CanonicalStarCost", nameof(AfterGetCanonicalStarCost));
                    }
                    if (ov.EnergyCost.HasValue)
                    {
                        PatchSubclassGetterIfOverridden(scoped, cardType, "CanonicalEnergyCost", nameof(AfterGetCanonicalEnergyCost));
                    }
                    if (!string.IsNullOrEmpty(ov.Rarity))
                    {
                        PatchSubclassGetterIfOverridden(scoped, cardType, "Rarity", nameof(AfterGetRarity));
                    }
                }
            }, msg => Log.Error(msg));
        }
    }

    private void PatchSubclassGetterIfOverridden(Harmony harmony, Type cardType, string propName, string postfixMethodName)
    {
        PropertyInfo? prop = cardType.GetProperty(propName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
        MethodInfo? getter = prop?.GetGetMethod(nonPublic: true);
        if (getter != null && _patchedOverrides.Add(getter))
        {
            harmony.Patch(getter, postfix: new HarmonyMethod(typeof(DataCardPatcher), postfixMethodName));
        }
    }

    /// <summary>
    /// Clears lazy canonical caches on ModelDb CardModel instances so switching rollback profiles
    /// on the Main Menu immediately updates Card Library, Upgrade Preview, and new runs without restarting.
    /// </summary>
    public void RefreshCanonicalModels(RollbackRegistry registry)
    {
        try
        {
            foreach (CardModel card in ModelDb.AllCards)
            {
                if (card.Id == null)
                {
                    continue;
                }

                string id = card.Id.ToString();
                if (registry.GetTimeline(id) == null && !string.Equals(id, "CARD.THE_SHOT", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                ResetModelCaches(card);
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"[{ModEntry.ModId}] Skipped canonical card cache refresh (ModelDb may not be initialized yet): {ex.Message}");
        }
    }

    internal static void ResetModelCaches(CardModel card)
    {
        EnergyCostField?.SetValue(card, null);
        KeywordsField?.SetValue(card, null);
        DynamicVarsField?.SetValue(card, null);
        StarCostSetField?.SetValue(card, false);
        TitleLocStringField?.SetValue(card, null);
    }

    private static CardOverride? GetActiveCardOverride(CardModel instance)
    {
        if (PreviewOverrideScope.TryGetCardOverride(instance, out CardOverride? previewOverride))
        {
            return previewOverride;
        }

        if (_profiles == null || instance.Id == null)
        {
            return null;
        }
        return _profiles.GetActiveSnapshot(instance.Id.ToString())?.Entry.RollbackTo.Card;
    }

    private static void AfterGetCanonicalEnergyCost(CardModel __instance, ref int __result)
    {
        CardOverride? ov = GetActiveCardOverride(__instance);
        if (ov?.EnergyCost != null)
        {
            __result = ov.EnergyCost.Value;
        }
    }

    private static void AfterGetCanonicalStarCost(CardModel __instance, ref int __result)
    {
        CardOverride? ov = GetActiveCardOverride(__instance);
        if (ov?.StarCost != null)
        {
            __result = ov.StarCost.Value;
        }
    }

    private static void AfterGetRarity(CardModel __instance, ref CardRarity __result)
    {
        CardOverride? ov = GetActiveCardOverride(__instance);
        if (ov?.Rarity != null && Enum.TryParse(ov.Rarity, ignoreCase: true, out CardRarity parsed))
        {
            __result = parsed;
        }
    }

    private static void BeforeGetDynamicVars(CardModel __instance, out bool __state)
    {
        __state = DynamicVarsField != null && DynamicVarsField.GetValue(__instance) == null;
    }

    private static void AfterGetDynamicVars(CardModel __instance, bool __state, DynamicVarSet __result)
    {
        if (!__state)
        {
            return;
        }

        CardOverride? ov = GetActiveCardOverride(__instance);
        if (ov?.CanonicalVars == null || ov.CanonicalVars.Count == 0)
        {
            return;
        }

        foreach (KeyValuePair<string, decimal> kvp in ov.CanonicalVars)
        {
            if (__result.TryGetValue(kvp.Key, out DynamicVar? dv))
            {
                dv.BaseValue = kvp.Value;
            }
        }

        // Sync any dependent CalculatedVar (e.g. Rend's CalculatedDamageVar) whose BaseValue
        // was snapshotted from CalculationBaseVar inside DynamicVarSet's constructor before this postfix ran.
        if (CalculatedVarUpdateValuesMethod != null)
        {
            foreach (DynamicVar dv in __result.Values)
            {
                if (dv is CalculatedVar calcVar)
                {
                    CalculatedVarUpdateValuesMethod.Invoke(calcVar, null);
                }
            }
        }
    }

    private static void BeforeGetLocalKeywords(CardModel __instance, out bool __state)
    {
        __state = KeywordsField != null && KeywordsField.GetValue(__instance) == null;
    }

    private static void AfterGetLocalKeywords(CardModel __instance, bool __state, HashSet<CardKeyword> __result)
    {
        if (!__state)
        {
            return;
        }

        CardOverride? ov = GetActiveCardOverride(__instance);
        if (ov == null)
        {
            return;
        }

        if (ov.AddKeywords != null)
        {
            foreach (string kw in ov.AddKeywords)
            {
                if (Enum.TryParse(kw, ignoreCase: true, out CardKeyword parsed))
                {
                    __result.Add(parsed);
                }
            }
        }

        if (ov.RemoveKeywords != null)
        {
            foreach (string kw in ov.RemoveKeywords)
            {
                if (Enum.TryParse(kw, ignoreCase: true, out CardKeyword parsed))
                {
                    __result.Remove(parsed);
                }
            }
        }
    }

    private static bool BeforeUpgradeInternal(CardModel __instance, bool silent)
    {
        CardOverride? ov = GetActiveCardOverride(__instance);
        if (ov == null || !ov.HasCustomUpgrade)
        {
            return true;
        }

        if (CurrentUpgradeLevelField == null || IsUpgradingField == null)
        {
            return true;
        }

        __instance.AssertMutable();
        int nextLevel = __instance.CurrentUpgradeLevel + 1;
        if (nextLevel > __instance.MaxUpgradeLevel)
        {
            throw new InvalidOperationException($"{__instance.Id} cannot be upgraded past its MaxUpgradeLevel.");
        }

        CurrentUpgradeLevelField.SetValue(__instance, nextLevel);
        IsUpgradingField.SetValue(__instance, true);
        try
        {
            if (!ov.ReplaceUpgrade)
            {
                OnUpgradeMethod?.Invoke(__instance, null);
            }

            if (ov.UpgradeDeltas != null)
            {
                foreach (KeyValuePair<string, decimal> kvp in ov.UpgradeDeltas)
                {
                    if (__instance.DynamicVars.TryGetValue(kvp.Key, out DynamicVar? dv))
                    {
                        dv.UpgradeValueBy(kvp.Value);
                    }
                }
            }

            if (ov.UpgradeEnergyCostBy.HasValue)
            {
                __instance.EnergyCost.UpgradeBy(ov.UpgradeEnergyCostBy.Value);
            }

            if (ov.UpgradeStarCostBy.HasValue)
            {
                UpgradeStarCostByMethod?.Invoke(__instance, new object[] { ov.UpgradeStarCostBy.Value });
            }

            if (ov.UpgradeAddKeywords != null)
            {
                foreach (string kw in ov.UpgradeAddKeywords)
                {
                    if (Enum.TryParse(kw, ignoreCase: true, out CardKeyword parsed))
                    {
                        __instance.AddKeyword(parsed);
                    }
                }
            }

            if (ov.UpgradeRemoveKeywords != null)
            {
                foreach (string kw in ov.UpgradeRemoveKeywords)
                {
                    if (Enum.TryParse(kw, ignoreCase: true, out CardKeyword parsed))
                    {
                        __instance.RemoveKeyword(parsed);
                    }
                }
            }
        }
        finally
        {
            IsUpgradingField.SetValue(__instance, false);
        }

        __instance.DynamicVars.RecalculateForUpgradeOrEnchant();
        if (!silent && UpgradedEventField?.GetValue(__instance) is Action upgradedHandler)
        {
            upgradedHandler.Invoke();
        }

        return false;
    }
}
