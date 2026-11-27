using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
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

namespace SpireTimeMachine.Engine;

/// <summary>
/// Central runtime orchestrator connecting RollbackRegistry, ProfileManager,
/// Tier 1 declarative patchers, Tier 2/3 code handlers, and historical card portrait overlays.
/// </summary>
public sealed class PatchOrchestrator
{
    private const string ProfileDir = "user://spire_time_machine";
    private const string ProfilePath = "user://spire_time_machine/profile.json";
    private const string BuiltInPatchesResDir = "res://SpireTimeMachine/data/patches";

    public static PatchOrchestrator Instance { get; } = new();

    public RollbackRegistry Registry { get; } = new();
    public CompatibilityGuard Guard { get; } = new();
    public GameVersionReport VersionReport { get; private set; } = new();
    public ProfileManager Profiles { get; private set; } = null!;

    private readonly DataCardPatcher _cardPatcher = new();
    private readonly DataMonsterPatcher _monsterPatcher = new();
    private readonly DataRelicPatcher _relicPatcher = new();
    private readonly DataAncientPatcher _ancientPatcher = new();
    private readonly ContentAvailabilityPatcher _availabilityPatcher = new();
    private readonly LocOverlayPatcher _locOverlayPatcher = new();
    private readonly CardPortraitOverlay _cardPortraitOverlay = new();

    private static readonly object ProfileWriteLock = new();
    private static string? _resolvedProfileGlobalPath;
    private static string? _pendingProfileJson;
    private static bool _profileWriteScheduled;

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

        _cardPatcher.Install(harmony, Registry, Profiles, Guard);
        _monsterPatcher.Install(harmony, Registry, Profiles, Guard);
        _relicPatcher.Install(harmony, Registry, Profiles, Guard);
        _ancientPatcher.Install(harmony, Registry, Profiles, Guard);
        _availabilityPatcher.Install(harmony, Registry, Profiles, Guard);
        _locOverlayPatcher.Install(harmony, Registry, Profiles, Guard);
        _cardPortraitOverlay.Install(harmony, Profiles, Guard);

        // Subscribe cache refresh AFTER LocOverlayPatcher so active loc overrides rebuild before canonical caches refresh.
        Profiles.ProfileChangedWithScope += RefreshCanonicalCachesForScope;

        RegisterBuiltInHandlers();
        InstallRegisteredHandlers(harmony);

        _initialized = true;
        Log.Info(
            $"[{ModEntry.ModId}] Orchestrator ready (game v{VersionReport.DisplayVersion}, tested v{VersionReport.TestedBaselineVersion}): " +
            $"{Registry.PatchFiles.Count} patch manifest(s), " +
            $"{Registry.TimelinesByEntity.Count} tracked entities, " +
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

    public void RefreshCanonicalCachesForScope(string? changedEntityId)
    {
        if (string.IsNullOrWhiteSpace(changedEntityId))
        {
            RefreshAllCanonicalCaches();
            return;
        }

        try
        {
            ModelId id = ModelId.Deserialize(changedEntityId);
            if (changedEntityId.StartsWith("CARD.", StringComparison.OrdinalIgnoreCase))
            {
                CardModel? card = ModelDb.GetByIdOrNull<CardModel>(id);
                if (card != null)
                {
                    DataCardPatcher.ResetModelCaches(card);
                }
                if (string.Equals(changedEntityId, "CARD.FLORESCENCE", StringComparison.OrdinalIgnoreCase))
                {
                    CardModel? shot = ModelDb.GetByIdOrNull<CardModel>(ModelId.Deserialize("CARD.THE_SHOT"));
                    if (shot != null) DataCardPatcher.ResetModelCaches(shot);
                }
            }
            else if (changedEntityId.StartsWith("RELIC.", StringComparison.OrdinalIgnoreCase))
            {
                RelicModel? relic = ModelDb.GetByIdOrNull<RelicModel>(id);
                if (relic != null)
                {
                    DataRelicPatcher.ResetModelCaches(relic);
                }
            }
            else if (changedEntityId.StartsWith("EVENT.", StringComparison.OrdinalIgnoreCase))
            {
                EventModel? ev = ModelDb.GetByIdOrNull<EventModel>(id);
                if (ev != null)
                {
                    DataAncientPatcher.ResetModelCaches(ev);
                }
                AncientEventModel? ancient = ModelDb.GetByIdOrNull<AncientEventModel>(id);
                if (ancient != null)
                {
                    DataAncientPatcher.ResetModelCaches(ancient);
                }
            }

            TryResetAuxiliaryCanonicalCaches();
        }
        catch
        {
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
            AccessTools.Field(typeof(EnchantmentModel), "_dynamicVars")?.SetValue(ModelDb.Enchantment<TezcatarasEmber>(), null);
            AccessTools.Field(typeof(EnchantmentModel), "_dynamicVars")?.SetValue(ModelDb.Enchantment<Instinct>(), null);
            AccessTools.Field(typeof(PowerModel), "_dynamicVars")?.SetValue(ModelDb.Power<TankPower>(), null);
            AccessTools.Field(typeof(PowerModel), "_dynamicVars")?.SetValue(ModelDb.Power<WellLaidPlansPower>(), null);
            AccessTools.Field(typeof(PowerModel), "_dynamicVars")?.SetValue(ModelDb.Power<VitalSparkPower>(), null);
            AccessTools.Field(typeof(PowerModel), "_dynamicVars")?.SetValue(ModelDb.Power<ArsenalPower>(), null);
            AccessTools.Field(typeof(PowerModel), "_dynamicVars")?.SetValue(ModelDb.Power<BeaconOfHopePower>(), null);
            AccessTools.Field(typeof(PowerModel), "_dynamicVars")?.SetValue(ModelDb.Power<CrabRagePower>(), null);
            AccessTools.Field(typeof(PowerModel), "_dynamicVars")?.SetValue(ModelDb.Power<SwordSagePower>(), null);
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
            new SidestepScareV01071Handler(),
            new BeautifulBraceletV01071Handler(),
            new DiamondDiademV01071Handler(),
            new DistinguishedCapeV01071Handler(),
            new SereTalonV01071Handler(),
            new ToastyMittensV01071Handler(),
            // v0.107.1 -> v0.103.2 (Cards)
            new BladeOfInkV01032Handler(),
            new HyperbeamV01032Handler(),
            new HowlFromBeyondV01032Handler(),
            new PactsEndV01032Handler(),
            new ConflagrationV01032Handler(),
            new DrumOfBattleV01032Handler(),
            new SidestepFollowThroughV01032Handler(),
            new ParryV01032Handler(),
            new SwordSageV01032Handler(),
            new ShatterV01032Handler(),
            new TeslaCoilV01032Handler(),
            new EntrenchV01032Handler(),
            new NeowsFuryV01032Handler(),
            new NightmareV01032Handler(),
            new GoldAxeV01032Handler(),
            new StratagemV01032Handler(),
            new TagTeamV01032Handler(),
            // v0.107.1 -> v0.103.2 (Monsters)
            new AxebotV01032Handler(),
            new InfestedPrismV01032Handler(),
            new SkulkingColonyV01032Handler(),
            new HauntedShipV01032Handler(),
            new PunchConstructV01032Handler(),
            new FossilStalkerV01032Handler(),
            new AeonglassDoormakerV1032Handler(),
            // v0.107.1 -> v0.103.2 (Relics, Ancients & Events)
            new PumpkinCandleV01032Handler(),
            new BoomingConchV01032Handler(),
            new NutritiousSoupV01032Handler(),
            new ScrollBoxesV01032Handler(),
            new InfusedCoreV01032Handler(),
            new TheBootV01032Handler(),
            new SlipperyBridgeV01032Handler(),
            new WarHistorianRepyV01032Handler(),
            // v0.103.2 -> v0.99.1 (Cards)
            new ArsenalV0991Handler(),
            new BeaconOfHopeV0991Handler(),
            new BegoneV0991Handler(),
            new BladeOfInkV0991Handler(),
            new BorrowedTimeV0991Handler(),
            new ChargeV0991Handler(),
            new CinderV0991Handler(),
            new DominateV0991Handler(),
            new ExpectAFightV0991Handler(),
            new SidestepFollowThroughV0991Handler(),
            new GlowV0991Handler(),
            new GraveWardenV0991Handler(),
            new HiddenGemV0991Handler(),
            new MementoMoriV0991Handler(),
            new NeowsFuryV0991Handler(),
            new NotYetGrappleV0991Handler(),
            new ParryV0991Handler(),
            new RocketPunchV0991Handler(),
            new SeanceV0991Handler(),
            new SpiteV0991Handler(),
            new SpoilsOfBattleV0991Handler(),
            new StokeV0991Handler(),
            new SwordSageV0991Handler(),
            // v0.103.2 -> v0.99.1 (Monsters)
            new CrusherV0991Handler(),
            new RocketV0991Handler(),
            new DecimillipedeV0991Handler(),
            new HauntedShipV0991Handler(),
            new LivingFogV0991Handler(),
            new SkulkingColonyV0991Handler(),
            new TerrorEelV0991Handler(),
            new TestSubjectV0991Handler(),
            new TheForgottenV0991Handler(),
            new AeonglassDoormakerV0991Handler(),
            new SeapunkEncounterV0991Handler(),
            new TunnelerEncounterV0991Handler(),
            // v0.103.2 -> v0.99.1 (Relics, Ancients & Events)
            new AmethystAubergineV0991Handler(),
            new BowlerHatV0991Handler(),
            new LuckyFyshV0991Handler(),
            new OldCoinV0991Handler(),
            new TheCourierV0991Handler(),
            new PendulumV0991Handler(),
            new RegaliteV0991Handler(),
            new StoneCrackerV0991Handler(),
            new TinyMailboxV0991Handler(),
            new TriBoomerangV0991Handler(),
            new VexingPuzzleboxV0991Handler(),
            new DenseVegetationV0991Handler(),
            new EndlessConveyorV0991Handler(),
            new MorphicGroveV0991Handler(),
            new SpiritGrafterV0991Handler(),
            new WaterloggedScriptoriumV0991Handler(),
            new WhisperingHollowV0991Handler()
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
            // Resolve Godot user:// path once on main thread, then flush coalesced disk I/O off the main thread
            // so clicking Apply never stalls Godot's main loop or FMOD BGM playback on disk/antivirus latency.
            _resolvedProfileGlobalPath ??= ProjectSettings.GlobalizePath(ProfilePath);
            string targetPath = _resolvedProfileGlobalPath;

            bool shouldStartWorker;
            lock (ProfileWriteLock)
            {
                _pendingProfileJson = json;
                shouldStartWorker = !_profileWriteScheduled;
                if (shouldStartWorker)
                {
                    _profileWriteScheduled = true;
                }
            }

            if (shouldStartWorker)
            {
                _ = Task.Run(() => FlushPendingProfileWrites(targetPath));
            }
        }
        catch (Exception ex)
        {
            Log.Error($"[{ModEntry.ModId}] Could not schedule profile save to {ProfilePath}: {ex}");
        }
    }

    private static void FlushPendingProfileWrites(string targetPath)
    {
        while (true)
        {
            string? toWrite;
            lock (ProfileWriteLock)
            {
                toWrite = _pendingProfileJson;
                _pendingProfileJson = null;
                if (toWrite == null)
                {
                    _profileWriteScheduled = false;
                    return;
                }
            }

            try
            {
                string? dir = Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                File.WriteAllText(targetPath, toWrite);
            }
            catch (Exception ex)
            {
                Log.Error($"[{ModEntry.ModId}] Could not save profile to {targetPath}: {ex}");
            }
        }
    }
}
