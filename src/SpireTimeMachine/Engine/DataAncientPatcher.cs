using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using SpireTimeMachine.Core;
using SpireTimeMachine.Core.Models;

namespace SpireTimeMachine.Engine;

/// <summary>
/// Tier 1 declarative Harmony engine for <see cref="EventModel"/> and <see cref="AncientEventModel"/>
/// DynamicVars (complementing <see cref="DataRelicPatcher"/> which handles relic-backed Ancient blessings).
/// </summary>
public sealed class DataAncientPatcher
{
    private static ProfileManager? _profiles;
    private static readonly FieldInfo? DynamicVarsField = AccessTools.Field(typeof(EventModel), "_dynamicVars");

    public void Install(Harmony harmony, RollbackRegistry registry, ProfileManager profiles, CompatibilityGuard guard)
    {
        _profiles = profiles;

        guard.TryInstall(harmony, "Engine.Ancient.DynamicVars", scoped =>
        {
            MethodInfo getter = AccessTools.PropertyGetter(typeof(EventModel), "DynamicVars")
                ?? throw new MissingMethodException(nameof(EventModel), "get_DynamicVars");
            scoped.Patch(
                getter,
                prefix: new HarmonyMethod(typeof(DataAncientPatcher), nameof(BeforeGetDynamicVars)),
                postfix: new HarmonyMethod(typeof(DataAncientPatcher), nameof(AfterGetDynamicVars)));
        }, msg => Log.Error(msg));
    }

    public void RefreshCanonicalModels(RollbackRegistry registry)
    {
        try
        {
            foreach (AncientEventModel ancient in ModelDb.AllAncients)
            {
                if (ancient.Id != null && registry.GetTimeline(ancient.Id.ToString()) != null)
                {
                    ResetModelCaches(ancient);
                }
            }
            foreach (EventModel ev in ModelDb.AllEvents)
            {
                if (ev.Id != null && registry.GetTimeline(ev.Id.ToString()) != null)
                {
                    ResetModelCaches(ev);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"[{ModEntry.ModId}] Skipped canonical ancient/event cache refresh: {ex.Message}");
        }
    }

    internal static void ResetModelCaches(EventModel ev)
    {
        DynamicVarsField?.SetValue(ev, null);
    }

    private static void BeforeGetDynamicVars(EventModel __instance, out bool __state)
    {
        __state = DynamicVarsField != null && DynamicVarsField.GetValue(__instance) == null;
    }

    private static void AfterGetDynamicVars(EventModel __instance, bool __state, DynamicVarSet __result)
    {
        if (!__state)
        {
            return;
        }

        Dictionary<string, decimal>? canonicalVars;
        if (PreviewOverrideScope.TryGetEventCanonicalVars(__instance, out Dictionary<string, decimal>? previewVars))
        {
            canonicalVars = previewVars;
        }
        else if (_profiles != null && __instance.Id != null)
        {
            canonicalVars = _profiles.GetActiveSnapshot(__instance.Id.ToString())?.Entry.RollbackTo.EventCanonicalVars;
        }
        else
        {
            canonicalVars = null;
        }

        if (canonicalVars == null || canonicalVars.Count == 0)
        {
            return;
        }

        foreach (KeyValuePair<string, decimal> kvp in canonicalVars)
        {
            if (__result.TryGetValue(kvp.Key, out DynamicVar? dv))
            {
                dv.BaseValue = kvp.Value;
            }
        }
    }
}
