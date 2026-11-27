using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using SpireTimeMachine.Core;
using SpireTimeMachine.Core.Models;

namespace SpireTimeMachine.Engine;

/// <summary>
/// Tier 1 declarative Harmony engine for <see cref="RelicModel"/> (covering both standard Relics
/// and Ancient Blessings backed by RelicOption&lt;T&gt;).
/// </summary>
public sealed class DataRelicPatcher
{
    private static ProfileManager? _profiles;
    private static readonly FieldInfo? DynamicVarsField = AccessTools.Field(typeof(RelicModel), "_dynamicVars");
    private readonly HashSet<MethodBase> _patchedRarityGetters = new();

    public void Install(Harmony harmony, RollbackRegistry registry, ProfileManager profiles, CompatibilityGuard guard)
    {
        _profiles = profiles;

        guard.TryInstall(harmony, "Engine.Relic.DynamicVars", scoped =>
        {
            MethodInfo getter = AccessTools.PropertyGetter(typeof(RelicModel), "DynamicVars")
                ?? throw new MissingMethodException(nameof(RelicModel), "get_DynamicVars");
            scoped.Patch(
                getter,
                prefix: new HarmonyMethod(typeof(DataRelicPatcher), nameof(BeforeGetDynamicVars)),
                postfix: new HarmonyMethod(typeof(DataRelicPatcher), nameof(AfterGetDynamicVars)));
        }, msg => Log.Error(msg));

        Assembly sts2Assembly = typeof(RelicModel).Assembly;
        foreach (EntityTimeline timeline in registry.AllTimelines)
        {
            if (timeline.EntityKind != EntityKind.Relic && timeline.EntityKind != EntityKind.Ancient)
            {
                continue;
            }

            if (!timeline.EntityId.StartsWith("RELIC.", StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(timeline.ClassName))
            {
                continue;
            }

            guard.TryInstall(harmony, timeline.EntityId, "*", nameof(DataRelicPatcher), scoped =>
            {
                Type? relicType = sts2Assembly.GetType($"MegaCrit.Sts2.Core.Models.Relics.{timeline.ClassName}");
                if (relicType == null)
                {
                    throw new TypeLoadException($"Relic type '{timeline.ClassName}' not found in sts2.dll.");
                }

                foreach (VersionSnapshot snap in timeline.Snapshots)
                {
                    RelicOverride? ov = snap.Entry.RollbackTo.Relic;
                    if (ov == null || string.IsNullOrEmpty(ov.Rarity)) continue;

                    MethodInfo? rarityGetter = relicType.GetProperty("Rarity", BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)?.GetGetMethod();
                    if (rarityGetter != null && _patchedRarityGetters.Add(rarityGetter))
                    {
                        scoped.Patch(rarityGetter, postfix: new HarmonyMethod(typeof(DataRelicPatcher), nameof(AfterGetRarity)));
                    }
                }
            }, msg => Log.Error(msg));
        }
    }

    public void RefreshCanonicalModels(RollbackRegistry registry)
    {
        try
        {
            foreach (RelicModel relic in ModelDb.AllRelics)
            {
                if (relic.Id == null || registry.GetTimeline(relic.Id.ToString()) == null)
                {
                    continue;
                }
                ResetModelCaches(relic);
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"[{ModEntry.ModId}] Skipped canonical relic cache refresh: {ex.Message}");
        }
    }

    internal static void ResetModelCaches(RelicModel relic)
    {
        DynamicVarsField?.SetValue(relic, null);
    }

    private static RelicOverride? GetActiveRelicOverride(RelicModel instance)
    {
        if (PreviewOverrideScope.TryGetRelicOverride(instance, out RelicOverride? previewOverride))
        {
            return previewOverride;
        }

        if (_profiles == null || instance.Id == null)
        {
            return null;
        }
        return _profiles.GetActiveSnapshot(instance.Id.ToString())?.Entry.RollbackTo.Relic;
    }

    private static void BeforeGetDynamicVars(RelicModel __instance, out bool __state)
    {
        __state = DynamicVarsField != null && DynamicVarsField.GetValue(__instance) == null;
    }

    private static void AfterGetDynamicVars(RelicModel __instance, bool __state, DynamicVarSet __result)
    {
        if (!__state)
        {
            return;
        }

        RelicOverride? ov = GetActiveRelicOverride(__instance);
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
    }

    private static void AfterGetRarity(RelicModel __instance, ref RelicRarity __result)
    {
        RelicOverride? ov = GetActiveRelicOverride(__instance);
        if (ov?.Rarity != null && Enum.TryParse(ov.Rarity, ignoreCase: true, out RelicRarity parsed))
        {
            __result = parsed;
        }
    }
}
