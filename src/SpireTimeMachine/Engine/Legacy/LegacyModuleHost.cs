using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Logging;
using SpireTimeMachine.Core;
using SpireTimeMachine.Core.Models;

namespace SpireTimeMachine.Engine.Legacy;

public enum LegacyModuleState
{
    Pending,
    Loaded,
    VersionMismatch,
    Failed
}

public sealed class LegacyModuleRecord
{
    public required string ModuleId { get; init; }
    public required string DisplayName { get; init; }
    public required string Version { get; init; }
    public required string Description { get; init; }
    public required string RequiredGameVersionRange { get; init; }
    public required bool IsBuiltIn { get; init; }
    public LegacyModuleState State { get; set; } = LegacyModuleState.Pending;
    public int EntryCount { get; set; }
    public string? StatusMessage { get; set; }
    public ILegacyContentModule? ModuleInstance { get; init; }

    public string GetDisplayName(string lang)
        => ModuleInstance?.GetLocalizedDisplayName(lang) ?? DisplayName;

    public string GetDescription(string lang)
        => ModuleInstance?.GetLocalizedDescription(lang) ?? Description;
}

/// <summary>
/// Manages the lifecycle of built-in and externally discovered M5 <see cref="ILegacyContentModule"/> packs:
/// pre/post-init queuing, deduplication, semantic version-range enforcement, fault isolation, and UI diagnostics.
/// </summary>
public sealed class LegacyModuleHost
{
    private readonly List<ILegacyContentModule> _pendingBeforeInit = new();
    private readonly Dictionary<string, LegacyModuleRecord> _recordsById = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<LegacyModuleRecord> _orderedRecords = new();

    public IReadOnlyList<LegacyModuleRecord> Records => _orderedRecords;

    public int LoadedModuleCount => _orderedRecords.Count(r => r.State == LegacyModuleState.Loaded);

    public bool HasModule(string moduleId) => _recordsById.ContainsKey(moduleId);

    /// <summary>
    /// Queues a module before orchestrator initialization so external mods that load earlier
    /// than Spire Time Machine still activate seamlessly once <see cref="ActivateQueuedModules"/> runs.
    /// </summary>
    public bool QueueModule(ILegacyContentModule module)
    {
        if (module == null || string.IsNullOrWhiteSpace(module.ModuleId))
        {
            return false;
        }

        if (_recordsById.ContainsKey(module.ModuleId) ||
            _pendingBeforeInit.Any(m => string.Equals(m.ModuleId, module.ModuleId, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        _pendingBeforeInit.Add(module);
        return true;
    }

    /// <summary>
    /// Scans loaded third-party mod assemblies for concrete public <see cref="ILegacyContentModule"/>
    /// implementations with a public parameterless constructor and queues them automatically.
    /// </summary>
    public int DiscoverExternalModules(IEnumerable<Assembly>? assembliesToScan = null)
    {
        Assembly selfAssembly = typeof(LegacyModuleHost).Assembly;
        IEnumerable<Assembly> candidates = assembliesToScan ?? AppDomain.CurrentDomain.GetAssemblies();
        int discovered = 0;

        foreach (Assembly asm in candidates)
        {
            if (asm == selfAssembly || asm.IsDynamic)
            {
                continue;
            }

            string? asmName = asm.GetName().Name;
            if (string.IsNullOrEmpty(asmName) ||
                asmName.StartsWith("System", StringComparison.OrdinalIgnoreCase) ||
                asmName.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase) ||
                asmName.StartsWith("Godot", StringComparison.OrdinalIgnoreCase) ||
                asmName.StartsWith("Harmony", StringComparison.OrdinalIgnoreCase) ||
                asmName.Equals("sts2", StringComparison.OrdinalIgnoreCase) ||
                asmName.Equals("netstandard", StringComparison.OrdinalIgnoreCase) ||
                asmName.Equals("mscorlib", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            Type[] types;
            try
            {
                types = asm.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                types = ex.Types.Where(t => t != null).Cast<Type>().ToArray();
            }
            catch
            {
                continue;
            }

            foreach (Type t in types)
            {
                if (!t.IsClass || t.IsAbstract || !typeof(ILegacyContentModule).IsAssignableFrom(t))
                {
                    continue;
                }

                ConstructorInfo? ctor = t.GetConstructor(Type.EmptyTypes);
                if (ctor == null)
                {
                    continue;
                }

                try
                {
                    if (Activator.CreateInstance(t) is ILegacyContentModule instance && QueueModule(instance))
                    {
                        discovered++;
                        SafeLogInfo($"[{ModEntry.ModId}] Auto-discovered external M5 legacy module '{instance.ModuleId}' from {asmName}.");
                    }
                }
                catch (Exception ex)
                {
                    SafeLogError($"[{ModEntry.ModId}] Failed to instantiate external legacy module {t.FullName}: {ex.Message}");
                }
            }
        }

        return discovered;
    }

    public void ActivateQueuedModules(
        Harmony harmony,
        RollbackRegistry registry,
        ProfileManager profiles,
        CompatibilityGuard guard,
        string liveGameVersion)
    {
        if (_pendingBeforeInit.Count == 0)
        {
            return;
        }

        List<ILegacyContentModule> batch = _pendingBeforeInit.ToList();
        _pendingBeforeInit.Clear();

        foreach (ILegacyContentModule module in batch)
        {
            ActivateSingleModule(module, harmony, registry, profiles, guard, liveGameVersion);
        }
    }

    public LegacyModuleRecord ActivateSingleModule(
        ILegacyContentModule module,
        Harmony harmony,
        RollbackRegistry registry,
        ProfileManager profiles,
        CompatibilityGuard guard,
        string liveGameVersion)
    {
        if (_recordsById.TryGetValue(module.ModuleId, out LegacyModuleRecord? existing))
        {
            return existing;
        }

        var record = new LegacyModuleRecord
        {
            ModuleId = module.ModuleId,
            DisplayName = module.DisplayName,
            Version = module.Version,
            Description = module.Description,
            RequiredGameVersionRange = module.RequiredGameVersionRange,
            IsBuiltIn = module.IsBuiltIn,
            ModuleInstance = module
        };

        _recordsById[module.ModuleId] = record;
        _orderedRecords.Add(record);

        if (!VersionRangeMatcher.IsSatisfied(liveGameVersion, module.RequiredGameVersionRange))
        {
            record.State = LegacyModuleState.VersionMismatch;
            record.StatusMessage = $"Requires game version '{module.RequiredGameVersionRange}', detected v{liveGameVersion}.";
            SafeLogWarn($"[{ModEntry.ModId}] Skipped M5 legacy module '{module.ModuleId}': {record.StatusMessage}");
            return record;
        }

        bool ok = guard.TryExecute($"Legacy.{module.ModuleId}", () =>
        {
            IReadOnlyList<PatchFile> legacyFiles = module.ProvideLegacyPatchFiles() ?? Array.Empty<PatchFile>();
            int addedEntries = 0;

            if (legacyFiles.Count > 0)
            {
                var allFiles = new List<PatchFile>(registry.PatchFiles);
                foreach (PatchFile pf in legacyFiles)
                {
                    if (pf == null || string.IsNullOrWhiteSpace(pf.PatchVersion))
                    {
                        continue;
                    }

                    pf.PatchVersion = VersionComparer.Normalize(pf.PatchVersion);
                    pf.PreviousVersion = VersionComparer.Normalize(pf.PreviousVersion);
                    addedEntries += pf.Entries.Count;
                    allFiles.Add(pf);
                }

                registry.LoadFromPatchFiles(allFiles);
                profiles.RebuildActiveSnapshots();
            }

            module.RegisterContent(harmony, entityId => profiles.GetActiveSnapshot(entityId) != null);

            record.EntryCount = addedEntries;
            record.State = LegacyModuleState.Loaded;
            record.StatusMessage = $"Loaded {addedEntries} legacy entry(s).";
        }, msg =>
        {
            record.State = LegacyModuleState.Failed;
            record.StatusMessage = msg;
            SafeLogError(msg);
        });

        if (!ok && record.State != LegacyModuleState.Failed)
        {
            record.State = LegacyModuleState.Failed;
        }

        return record;
    }

    private static void SafeLogInfo(string msg)
    {
        if (ModEntry.IsLiveGodotRuntime)
        {
            try { Log.Info(msg); } catch { }
        }
    }

    private static void SafeLogWarn(string msg)
    {
        if (ModEntry.IsLiveGodotRuntime)
        {
            try { Log.Warn(msg); } catch { }
        }
    }

    private static void SafeLogError(string msg)
    {
        if (ModEntry.IsLiveGodotRuntime)
        {
            try { Log.Error(msg); } catch { }
        }
    }
}
