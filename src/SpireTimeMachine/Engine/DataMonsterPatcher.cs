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
    private readonly record struct PatchedPropertyBinding(
        Type MonsterType,
        string EntityId,
        string PropertyName,
        bool IsMinHp,
        bool IsMaxHp,
        string OwnerId);

    private static ProfileManager? _profiles;
    private static readonly object BindingsGate = new();
    private static readonly Dictionary<MethodBase, List<PatchedPropertyBinding>> Bindings = new();

    static DataMonsterPatcher()
    {
        CompatibilityGuard.OwnerTreeUninstalled += parent =>
        {
            string prefix = parent.Id + "/stm/";
            lock (BindingsGate)
            {
                foreach (MethodBase key in Bindings.Keys.ToArray())
                {
                    List<PatchedPropertyBinding> list = Bindings[key];
                    list.RemoveAll(b => b.OwnerId == parent.Id || b.OwnerId.StartsWith(prefix, StringComparison.Ordinal));
                    if (list.Count == 0)
                    {
                        Bindings.Remove(key);
                    }
                }
            }
        };
    }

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

            MethodInfo? isDread = AccessTools.Method(typeof(AscensionHelper), nameof(AscensionHelper.IsDread), Type.EmptyTypes);
            if (isDread != null)
            {
                scoped.Patch(isDread, prefix: new HarmonyMethod(typeof(DataMonsterPatcher), nameof(BeforeIsDread)));
            }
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
                        PatchIntProperty(scoped, harmony.Id, postfix, monsterType, timeline.EntityId, property, isMinHp, isMaxHp);
                    }, LogErrorSafe);
            }
        }
    }

    private static void PatchIntProperty(
        Harmony harmony,
        string parentOwnerId,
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

        string ownerPrefix = parentOwnerId + "/stm/";
        bool alreadyPatchedInTree = Harmony.GetPatchInfo(getter)?.Postfixes.Any(p =>
            p.PatchMethod == postfix &&
            (p.owner == parentOwnerId || p.owner.StartsWith(ownerPrefix, StringComparison.Ordinal))) == true;
        if (!alreadyPatchedInTree)
        {
            harmony.Patch(getter, postfix: new HarmonyMethod(postfix));
        }
        var binding = new PatchedPropertyBinding(monsterType, entityId, propertyName, isMinHp, isMaxHp, harmony.Id);
        lock (BindingsGate)
        {
            if (!Bindings.TryGetValue(getter, out List<PatchedPropertyBinding>? list))
            {
                list = new List<PatchedPropertyBinding>();
                Bindings[getter] = list;
            }

            int existing = list.FindIndex(b =>
                b.MonsterType == monsterType &&
                string.Equals(b.EntityId, entityId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(b.OwnerId, harmony.Id, StringComparison.Ordinal));
            if (existing >= 0)
            {
                list[existing] = binding;
            }
            else
            {
                list.Add(binding);
            }
        }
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

    private static bool BeforeIsDread(ref bool __result)
    {
        if (PreviewOverrideScope.TryGetSimulatedDread(out bool simulatedDread))
        {
            __result = simulatedDread;
            return false;
        }
        if (PreviewOverrideScope.TryGetSimulatedAscension(out _))
        {
            __result = false;
            return false;
        }
        return true;
    }

    private static bool TryResolveBinding(MethodBase originalMethod, object? instance, out PatchedPropertyBinding binding)
    {
        lock (BindingsGate)
        {
            if (!Bindings.TryGetValue(originalMethod, out List<PatchedPropertyBinding>? list) || list.Count == 0)
            {
                binding = default;
                return false;
            }

            if (instance == null)
            {
                if (list.Count == 1)
                {
                    binding = list[0];
                    return true;
                }
                binding = default;
                return false;
            }

            Type instanceType = instance.GetType();
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].MonsterType == instanceType)
                {
                    binding = list[i];
                    return true;
                }
            }

            PatchedPropertyBinding? bestBase = null;
            for (int i = 0; i < list.Count; i++)
            {
                Type candidateType = list[i].MonsterType;
                if (candidateType.IsAssignableFrom(instanceType) &&
                    (bestBase == null || bestBase.Value.MonsterType.IsAssignableFrom(candidateType)))
                {
                    bestBase = list[i];
                }
            }
            if (bestBase.HasValue)
            {
                binding = bestBase.Value;
                return true;
            }

            if (list.Count == 1 &&
                originalMethod.DeclaringType is { IsAbstract: true } declaringType &&
                declaringType != typeof(MonsterModel) &&
                declaringType.IsAssignableFrom(instanceType))
            {
                binding = list[0];
                return true;
            }

            binding = default;
            return false;
        }
    }

    private static bool IsDreadActiveSafe()
    {
        if (PreviewOverrideScope.TryGetSimulatedDread(out bool simulatedDread))
        {
            return simulatedDread;
        }
        if (PreviewOverrideScope.TryGetSimulatedAscension(out _))
        {
            return false;
        }
        try
        {
            return AscensionHelper.IsDread();
        }
        catch
        {
            return false;
        }
    }

    private static void AfterMonsterIntPropertyGet(MethodBase __originalMethod, object? __instance, ref int __result)
    {
        if (!TryResolveBinding(__originalMethod, __instance, out PatchedPropertyBinding binding))
        {
            return;
        }

        MonsterOverride? ov;
        if (PreviewOverrideScope.TryGetMonsterOverride(binding.EntityId, out MonsterOverride? previewOverride))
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

        if (spec.DreadDelta is int dreadDelta and not 0 && IsDreadActiveSafe())
        {
            value += dreadDelta;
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
