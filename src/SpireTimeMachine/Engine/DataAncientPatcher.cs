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

        guard.TryExecute("Engine.Ancient.DynamicVars", () =>
        {
            MethodInfo getter = AccessTools.PropertyGetter(typeof(EventModel), "DynamicVars")
                ?? throw new MissingMethodException(nameof(EventModel), "get_DynamicVars");
            harmony.Patch(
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
                    DynamicVarsField?.SetValue(ancient, null);
                }
            }
            foreach (EventModel ev in ModelDb.AllEvents)
            {
                if (ev.Id != null && registry.GetTimeline(ev.Id.ToString()) != null)
                {
                    DynamicVarsField?.SetValue(ev, null);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"[{ModEntry.ModId}] Skipped canonical ancient/event cache refresh: {ex.Message}");
        }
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

        AncientOverride? ov;
        if (PreviewOverrideScope.TryGetAncientOverride(__instance, out AncientOverride? previewOv))
        {
            ov = previewOv;
        }
        else if (_profiles != null && __instance.Id != null)
        {
            ov = _profiles.GetActiveSnapshot(__instance.Id.ToString())?.Entry.RollbackTo.Ancient;
        }
        else
        {
            ov = null;
        }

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
}
