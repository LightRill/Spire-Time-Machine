using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Ascension;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using SpireTimeMachine.Core;
using SpireTimeMachine.Core.Models;

namespace SpireTimeMachine.Engine;

/// <summary>
/// Tier 1 declarative Harmony engine for <see cref="MonsterModel"/>.
/// Dynamically patches MinInitialHp, MaxInitialHp, and any concrete monster's int properties
/// (both instance and static, public and private) with full Ascension scaling support.
/// </summary>
public sealed class DataMonsterPatcher
{
    private readonly record struct PatchedPropertyBinding(string EntityId, string PropertyName, bool IsMinHp, bool IsMaxHp);

    private static ProfileManager? _profiles;
    private static readonly Dictionary<MethodBase, PatchedPropertyBinding> Bindings = new();

    public void Install(Harmony harmony, RollbackRegistry registry, ProfileManager profiles, CompatibilityGuard guard)
    {
        _profiles = profiles;

        guard.TryInstall(harmony, "Engine.Monster.AscensionPreviewHook", scoped =>
        {
            MethodInfo hasAsc = AccessTools.Method(typeof(AscensionHelper), nameof(AscensionHelper.HasAscension), new[] { typeof(AscensionLevel) })
                ?? throw new MissingMethodException(nameof(AscensionHelper), nameof(AscensionHelper.HasAscension));
            scoped.Patch(hasAsc, prefix: new HarmonyMethod(typeof(DataMonsterPatcher), nameof(BeforeHasAscension)));

            MethodInfo getValInt = AccessTools.Method(
                    typeof(AscensionHelper),
                    nameof(AscensionHelper.GetValueIfAscension),
                    new[] { typeof(AscensionLevel), typeof(int), typeof(int) })
                ?? throw new MissingMethodException(nameof(AscensionHelper), nameof(AscensionHelper.GetValueIfAscension));
            scoped.Patch(getValInt, prefix: new HarmonyMethod(typeof(DataMonsterPatcher), nameof(BeforeGetValueIfAscensionInt)));
        }, msg => LogErrorSafe(msg));

        Assembly sts2Assembly = typeof(MonsterModel).Assembly;
        MethodInfo postfix = AccessTools.Method(typeof(DataMonsterPatcher), nameof(AfterMonsterIntPropertyGet));

        foreach (EntityTimeline timeline in registry.AllTimelines)
        {
            if (timeline.EntityKind != EntityKind.Monster || string.IsNullOrWhiteSpace(timeline.ClassName))
            {
                continue;
            }

            InstallGetter("MinInitialHp", ov => ov.MinInitialHp != null, isMinHp: true);
            InstallGetter("MaxInitialHp", ov => ov.MaxInitialHp != null, isMaxHp: true);
            var properties = timeline.Snapshots
                .SelectMany(s => s.Entry.RollbackTo.Monster?.IntProperties?.Keys.AsEnumerable() ?? Enumerable.Empty<string>())
                .Distinct(StringComparer.Ordinal);
            foreach (string property in properties)
            {
                InstallGetter(property, ov => ov.IntProperties?.ContainsKey(property) == true);
            }

            void InstallGetter(string property, Func<MonsterOverride, bool> needed, bool isMinHp = false, bool isMaxHp = false)
            {
                guard.InstallForSnapshots(harmony, timeline, $"DataMonsterPatcher.{property}",
                    snap => snap.Entry.RollbackTo.Monster is { } monster && needed(monster), scoped =>
                    {
                        var monsterType = sts2Assembly.GetType($"MegaCrit.Sts2.Core.Models.Monsters.{timeline.ClassName}", throwOnError: true)!;
                        PatchIntProperty(scoped, postfix, monsterType, timeline.EntityId, property, isMinHp, isMaxHp);
                    }, LogErrorSafe);
            }
        }
    }

    private static void PatchIntProperty(
        Harmony harmony,
        MethodInfo postfix,
        Type monsterType,
        string entityId,
        string propertyName,
        bool isMinHp,
        bool isMaxHp)
    {
        MethodInfo? getter = AccessTools.PropertyGetter(monsterType, propertyName);
        if (getter != null && getter.DeclaringType != null && getter.DeclaringType != getter.ReflectedType)
        {
            getter = AccessTools.DeclaredPropertyGetter(getter.DeclaringType, propertyName) ?? getter;
        }
        if (getter == null || getter.ReturnType != typeof(int))
        {
            throw new MissingMemberException(monsterType.FullName, propertyName);
        }

        bool alreadyPatchedByOwner = Harmony.GetPatchInfo(getter)?.Postfixes.Any(p => p.owner == harmony.Id) == true;
        if (!alreadyPatchedByOwner)
        {
            harmony.Patch(getter, postfix: new HarmonyMethod(postfix));
        }
        Bindings[getter] = new PatchedPropertyBinding(entityId, propertyName, isMinHp, isMaxHp);
    }

    private static bool BeforeHasAscension(ref bool __result)
    {
        if (PreviewOverrideScope.TryGetSimulatedAscension(out bool simulated))
        {
            __result = simulated;
            return false;
        }
        return true;
    }

    private static bool BeforeGetValueIfAscensionInt(int ascensionValue, int fallbackValue, ref int __result)
    {
        if (PreviewOverrideScope.TryGetSimulatedAscension(out bool simulated))
        {
            __result = simulated ? ascensionValue : fallbackValue;
            return false;
        }
        return true;
    }

    private static void AfterMonsterIntPropertyGet(MethodBase __originalMethod, object? __instance, ref int __result)
    {
        if (!Bindings.TryGetValue(__originalMethod, out PatchedPropertyBinding binding))
        {
            return;
        }

        MonsterOverride? ov;
        if (PreviewOverrideScope.TryGetMonsterOverride(out MonsterOverride? previewOverride))
        {
            ov = previewOverride;
        }
        else if (_profiles != null)
        {
            ov = _profiles.GetActiveSnapshot(binding.EntityId)?.Entry.RollbackTo.Monster;
        }
        else
        {
            ov = null;
        }

        if (ov == null)
        {
            return;
        }

        MonsterIntValue? spec = null;
        if (binding.IsMinHp)
        {
            spec = ov.MinInitialHp;
        }
        else if (binding.IsMaxHp)
        {
            spec = ov.MaxInitialHp;
        }
        else if (ov.IntProperties != null)
        {
            ov.IntProperties.TryGetValue(binding.PropertyName, out spec);
        }

        if (spec == null)
        {
            return;
        }

        int value = spec.Base;
        if (spec.Ascension.HasValue)
        {
            if (Enum.TryParse(spec.AscensionLevel, ignoreCase: true, out AscensionLevel ascLevel))
            {
                value = AscensionHelper.GetValueIfAscension(ascLevel, spec.Ascension.Value, spec.Base);
            }
            else
            {
                value = AscensionHelper.GetValueIfAscension(AscensionLevel.DeadlyEnemies, spec.Ascension.Value, spec.Base);
            }
        }

        if (!string.IsNullOrWhiteSpace(spec.AddInstanceProperty) && __instance != null)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            PropertyInfo? extraProp = __instance.GetType().GetProperty(spec.AddInstanceProperty, flags);
            if (extraProp?.GetValue(__instance) is int extraVal)
            {
                value += extraVal;
            }
        }

        __result = value;
    }

    private static void LogErrorSafe(string msg)
    {
        if (ModEntry.IsLiveGodotRuntime)
        {
            Log.Error(msg);
        }
        else
        {
            Console.Error.WriteLine(msg);
        }
    }
}
