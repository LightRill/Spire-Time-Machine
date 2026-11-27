using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Enchantments;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Runs;
using SpireTimeMachine.Core;
using SpireTimeMachine.Core.Models;
using SpireTimeMachine.Engine.Handlers;
using SpireTimeMachine.Engine.Legacy;

namespace SpireTimeMachine.Engine;

/// <summary>
/// Central runtime orchestrator connecting RollbackRegistry, ProfileManager,
/// Tier 1 declarative patchers, Tier 2/3 code handlers, and M5 legacy content modules.
/// </summary>
public sealed class PatchOrchestrator
{
    private const string ProfileDir = "user://spire_time_machine";
    private const string ProfilePath = "user://spire_time_machine/profile.json";
    private const string BuiltInPatchesResDir = "res://SpireTimeMachine/data/patches";

    public static PatchOrchestrator Instance { get; } = new();

    public RollbackRegistry Registry { get; } = new();
    public CompatibilityGuard Guard { get; } = new();
    public LegacyModuleHost LegacyModules { get; } = new();
    public GameVersionReport VersionReport { get; private set; } = new();
    public ProfileManager Profiles { get; private set; } = null!;

    private readonly DataCardPatcher _cardPatcher = new();
    private readonly DataMonsterPatcher _monsterPatcher = new();
    private readonly DataRelicPatcher _relicPatcher = new();
    private readonly DataAncientPatcher _ancientPatcher = new();
    private readonly LocOverlayPatcher _locOverlayPatcher = new();
    private readonly LegacyAssetOverlay _legacyAssetOverlay = new();

    private readonly Dictionary<string, IBalanceRollbackHandler> _handlers = new(StringComparer.OrdinalIgnoreCase);

    private Harmony? _harmony;
    private bool _initialized;

    public void Initialize(Harmony harmony)
    {
        if (_initialized)
        {
            return;
        }

        _harmony = harmony;
        VersionReport = GameVersionDetector.DetectLiveReport();
        LoadBuiltInPatchManifests();

        Profiles = new ProfileManager(
            Registry,
            ReadProfileFromUserDir,
            WriteProfileToUserDir,
            IsRunCurrentlyInProgress);

        Profiles.Load();
        Profiles.ProfileChanged += RefreshAllCanonicalCaches;

        _cardPatcher.Install(harmony, Registry, Profiles, Guard);
        _monsterPatcher.Install(harmony, Registry, Profiles, Guard);
        _relicPatcher.Install(harmony, Registry, Profiles, Guard);
        _ancientPatcher.Install(harmony, Registry, Profiles, Guard);
        _locOverlayPatcher.Install(harmony, Registry, Profiles, Guard);
        _legacyAssetOverlay.Install(harmony, Profiles, Guard);

        RegisterBuiltInHandlers();
        InstallRegisteredHandlers(harmony);

        // M5 Legacy Content Modules: register built-in Classic Removed Cards pack,
        // auto-discover external addon DLLs implementing ILegacyContentModule, and activate all queued modules.
        LegacyModules.QueueModule(new ClassicRemovedContentModule());
        LegacyModules.DiscoverExternalModules();
        LegacyModules.ActivateQueuedModules(harmony, Registry, Profiles, Guard, VersionReport.DisplayVersion);

        // Ensure any card/loc/canonical caches added by M5 modules are wired cleanly.
        _cardPatcher.EnsureSubclassPatches(harmony, Registry, Guard);
        LocOverlayPatcher.RebuildActiveOverrides();

        _initialized = true;
        Log.Info(
            $"[{ModEntry.ModId}] Orchestrator ready (game v{VersionReport.DisplayVersion}, tested v{VersionReport.TestedBaselineVersion}): " +
            $"{Registry.PatchFiles.Count} patch manifest(s), " +
            $"{Registry.TimelinesByEntity.Count} tracked entities, " +
            $"{LegacyModules.LoadedModuleCount}/{LegacyModules.Records.Count} M5 module(s), " +
            $"{Profiles.ActiveRollbackCount} active rollback(s), " +
            $"{Guard.IncompatibleCount} incompatible item(s), fingerprint #{Profiles.Fingerprint}.");
    }

    public void RegisterHandler(IBalanceRollbackHandler handler)
    {
        _handlers[handler.HandlerId] = handler;
        if (_initialized && _harmony != null)
        {
            InstallSingleHandler(_harmony, handler);
        }
    }

    public void RegisterLegacyModule(ILegacyContentModule module)
    {
        if (module == null)
        {
            return;
        }

        if (!_initialized || _harmony == null)
        {
            LegacyModules.QueueModule(module);
            return;
        }

        LegacyModuleRecord rec = LegacyModules.ActivateSingleModule(
            module, _harmony, Registry, Profiles, Guard, VersionReport.DisplayVersion);
        if (rec.State == LegacyModuleState.Loaded)
        {
            _cardPatcher.EnsureSubclassPatches(_harmony, Registry, Guard);
            LocOverlayPatcher.RebuildActiveOverrides();
            RefreshAllCanonicalCaches();
        }
    }

    public void RefreshAllCanonicalCaches()
    {
        _cardPatcher.RefreshCanonicalModels(Registry);
        _relicPatcher.RefreshCanonicalModels(Registry);
        _ancientPatcher.RefreshCanonicalModels(Registry);
        TryResetAuxiliaryCanonicalCaches();
    }

    private static void TryResetAuxiliaryCanonicalCaches()
    {
        try
        {
            AccessTools.Field(typeof(EnchantmentModel), "_dynamicVars")?.SetValue(ModelDb.Enchantment<Inky>(), null);
            AccessTools.Field(typeof(PowerModel), "_dynamicVars")?.SetValue(ModelDb.Power<TankPower>(), null);
            AccessTools.Field(typeof(PowerModel), "_dynamicVars")?.SetValue(ModelDb.Power<WellLaidPlansPower>(), null);
        }
        catch (Exception ex)
        {
            Log.Warn($"[{ModEntry.ModId}] Skipped auxiliary canonical cache refresh: {ex.Message}");
        }
    }

    private void LoadBuiltInPatchManifests()
    {
        var jsonContents = new List<string>();
        try
        {
            using DirAccess? dir = DirAccess.Open(BuiltInPatchesResDir);
            if (dir != null)
            {
                foreach (string entry in dir.GetFiles())
                {
                    if (entry.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                    {
                        string resPath = $"{BuiltInPatchesResDir}/{entry}";
                        using Godot.FileAccess? file = Godot.FileAccess.Open(resPath, Godot.FileAccess.ModeFlags.Read);
                        if (file != null)
                        {
                            jsonContents.Add(file.GetAsText());
                            Log.Info($"[{ModEntry.ModId}] Loaded patch manifest: {resPath}");
                        }
                    }
                }
            }
            else
            {
                Log.Warn($"[{ModEntry.ModId}] Patch manifest directory not found in PCK: {BuiltInPatchesResDir}");
            }
        }
        catch (Exception ex)
        {
            Log.Error($"[{ModEntry.ModId}] Error loading patch manifests from PCK: {ex}");
        }

        Registry.LoadFromJsonStrings(jsonContents);
    }

    private void RegisterBuiltInHandlers()
    {
        IBalanceRollbackHandler[] builtIns =
        {
            // v0.114.0 -> v0.113.0
            new MythicFormV01130Handler(),
            new WahSymphonyV01130Handler(),
            new KiVerseV01130Handler(),
            new TheHierophantV01130Handler(),
            new TheSunV01130Handler(),
            new ArrowStabV01130Handler(),
            new TrickShotV01130Handler(),
            new FlorescenceV01130Handler(),
            new GrowthV01130Handler(),
            new RecallV01130Handler(),
            new TuneV01130Handler(),
            new WahKiV01130Handler(),
            // v0.113.0 -> v0.111.1
            new ForgottenRitualV01111Handler(),
            new ExpertiseV01111Handler(),
            new ExpectAFightV01111Handler(),
            new MementoMoriV01111Handler(),
            new DowsingV01111Handler(),
            new ByrdpipV01111Handler(),
            new InfestedPrismV01111Handler(),
            new DoorsOfLightAndDarkV01111Handler(),
            new ZenWeaverV01111Handler(),
            // v0.111.1 -> v0.107.1
            new MeatCleaverV01071Handler(),
            new HistoryCourseV01071Handler(),
            new TrackingV01071Handler(),
            new RocketPunchV01071Handler(),
            new MechaKnightV01071Handler(),
            new HyperbeamV01071Handler(),
            new RegaliteV01071Handler(),
            new BladeOfInkV01071Handler(),
            new SacrificeV01071Handler(),
            new TankV01071Handler(),
            new GuidingStarV01071Handler(),
            new EidolonV01071Handler(),
            new ExpectAFightV01071Handler(),
            new ExpertiseV01071Handler(),
            new FuelV01071Handler(),
            new HazeV01071Handler(),
            new OutbreakV01071Handler(),
            new WellLaidPlansV01071Handler(),
            new BeautifulBraceletV01071Handler(),
            new DiamondDiademV01071Handler(),
            new DistinguishedCapeV01071Handler(),
            new SereTalonV01071Handler(),
            new ToastyMittensV01071Handler()
        };

        foreach (IBalanceRollbackHandler handler in builtIns)
        {
            _handlers[handler.HandlerId] = handler;
        }
    }

    private void InstallRegisteredHandlers(Harmony harmony)
    {
        foreach (EntityTimeline timeline in Registry.AllTimelines)
        {
            foreach (VersionSnapshot snap in timeline.Snapshots)
            {
                string? handlerId = snap.Entry.RollbackTo.HandlerId;
                if (string.IsNullOrWhiteSpace(handlerId))
                {
                    continue;
                }

                if (_handlers.TryGetValue(handlerId, out IBalanceRollbackHandler? handler))
                {
                    InstallSingleHandler(harmony, handler);
                }
                else
                {
                    Guard.MarkPendingHandler(timeline.EntityId, handlerId);
                }
            }
        }
    }

    private void InstallSingleHandler(Harmony harmony, IBalanceRollbackHandler handler)
    {
        Guard.TryExecute(handler.EntityId, () =>
        {
            if (!handler.CheckCompatibility(out string? reason))
            {
                throw new InvalidOperationException(reason ?? "Handler compatibility check failed.");
            }

            handler.Install(harmony, () =>
            {
                VersionSnapshot? active = Profiles.GetActiveSnapshot(handler.EntityId);
                return active != null && string.Equals(active.TargetVersion, handler.TargetVersion, StringComparison.OrdinalIgnoreCase);
            });
        }, msg => Log.Error(msg));
    }

    private static bool IsRunCurrentlyInProgress()
    {
        try
        {
            return RunManager.Instance != null && RunManager.Instance.IsInProgress;
        }
        catch
        {
            return false;
        }
    }

    private static string? ReadProfileFromUserDir()
    {
        try
        {
            if (!Godot.FileAccess.FileExists(ProfilePath))
            {
                return null;
            }
            using Godot.FileAccess? file = Godot.FileAccess.Open(ProfilePath, Godot.FileAccess.ModeFlags.Read);
            return file?.GetAsText();
        }
        catch (Exception ex)
        {
            Log.Warn($"[{ModEntry.ModId}] Could not read saved profile: {ex.Message}");
            return null;
        }
    }

    private static void WriteProfileToUserDir(string json)
    {
        try
        {
            string globalDir = ProjectSettings.GlobalizePath(ProfileDir);
            if (!Directory.Exists(globalDir))
            {
                Directory.CreateDirectory(globalDir);
            }
            using Godot.FileAccess? file = Godot.FileAccess.Open(ProfilePath, Godot.FileAccess.ModeFlags.Write);
            if (file != null)
            {
                file.StoreString(json);
            }
        }
        catch (Exception ex)
        {
            Log.Error($"[{ModEntry.ModId}] Could not save profile to {ProfilePath}: {ex}");
        }
    }
}
