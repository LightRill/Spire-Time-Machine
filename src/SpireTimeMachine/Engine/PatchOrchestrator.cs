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
using SpireTimeMachine.Engine.LegacyModels;

namespace SpireTimeMachine.Engine;

/// <summary>
/// Central runtime orchestrator connecting RollbackRegistry, ProfileManager,
/// Tier 1 declarative patchers, Tier 2/3 code handlers, and historical card portrait overlays.
/// </summary>
public sealed class PatchOrchestrator
{
    private const string ProfilePath = "user://spire_time_machine/profile.json";
    private const string BuiltInPatchesResDir = "res://SpireTimeMachine/data/patches";
    private const string BuiltInZhsUiLocResPath = "res://SpireTimeMachine/localization/zhs/main_menu_ui.json";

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
    private readonly HashSet<string> _isolatedModules = new(StringComparer.Ordinal);

    private AtomicJsonStore _profileFile = null!;
    private RunBindingStore _runBindings = null!;
    private readonly object _storageStatusLock = new();
    private readonly Dictionary<string, string> _storageErrors = new();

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
        LoadChineseUiFallback();

        string storagePath = ProjectSettings.GlobalizePath(ProfilePath);
        _profileFile = new AtomicJsonStore(storagePath, json => ProfileManager.ReadProfile(json),
            error => ReportStorage("profile", error), msg => Log.Warn($"[{ModEntry.ModId}] {msg}"),
            retryFailedUpdates: true);
        _runBindings = new RunBindingStore(Path.Combine(Path.GetDirectoryName(storagePath)!, "run_bindings.json"),
            error => ReportStorage("bindings", error), msg => Log.Warn($"[{ModEntry.ModId}] {msg}"));

        Profiles = new ProfileManager(
            Registry,
            ReadProfileFromUserDir,
            WriteProfileToUserDir,
            IsRunCurrentlyInProgress,
            Guard.IsHealthy,
            _profileFile.UpdateAsync);

        CheckSupportedVersions();
        Profiles.Load();
        Guard.TryInstall(harmony, "Engine.RunBindings",
            scoped => RunBindingPatcher.Install(scoped, _runBindings, Profiles, Registry), msg => Log.Error(msg));
        AppDomain.CurrentDomain.ProcessExit += (_, _) => FlushStorage();
        if (Godot.Engine.GetMainLoop() is SceneTree tree) tree.Root.TreeExiting += FlushStorage;
        Guard.TryInstall(harmony, "Engine.Handshake", scoped => MultiplayerHandshakePatcher.Install(scoped, Registry, Profiles), msg => Log.Error(msg));

        _cardPatcher.Install(harmony, Registry, Profiles, Guard);
        _monsterPatcher.Install(harmony, Registry, Profiles, Guard);
        _relicPatcher.Install(harmony, Registry, Profiles, Guard);
        _ancientPatcher.Install(harmony, Registry, Profiles, Guard);
        _availabilityPatcher.Install(harmony, Registry, Profiles, Guard);
        _locOverlayPatcher.Install(harmony, Registry, Profiles, Guard);
        _cardPortraitOverlay.Install(harmony, Profiles, Guard);
        Guard.TryInstall(harmony, "Engine.Power.HistoricalCardPresentation", HistoricalCardPowerPresentation.Install, msg => Log.Error(msg));

        // Subscribe cache refresh AFTER LocOverlayPatcher so active loc overrides rebuild before canonical caches refresh.
        Profiles.ProfileChangedWithScope += RefreshCanonicalCachesForScope;

        RegisterBuiltInHandlers();
        InstallRegisteredHandlers(harmony, msg => Log.Error(msg));
        IsolateFailedModules();
        Profiles.RebuildActiveSnapshots();
        LocOverlayPatcher.RebuildActiveOverrides();

        _initialized = true;
        Log.Info(
            $"[{ModEntry.ModId}] Orchestrator ready (game v{VersionReport.DisplayVersion}, tested v{VersionReport.TestedBaselineVersion}): " +
            $"{Registry.PatchFiles.Count} patch manifest(s), " +
            $"{Registry.TimelinesByEntity.Count} tracked entities, " +
            $"{Profiles.ActiveRollbackCount} active rollback(s), " +
            $"{Guard.IncompatibleCount} incompatible item(s), fingerprint #{Profiles.EffectiveFingerprint}.");
    }

    public void RegisterHandler(IBalanceRollbackHandler handler)
    {
        _handlers[handler.HandlerId] = handler;
        if (_initialized && _harmony != null)
        {
            InstallSingleHandler(_harmony, handler, msg => Log.Error(msg));
            Profiles.RebuildActiveSnapshots();
            LocOverlayPatcher.RebuildActiveOverrides();
            RefreshCanonicalCachesForScope(handler.EntityId);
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

    private static readonly (Type Base, string Id, Func<AbstractModel> Resolve)[] AuxiliaryModels =
    {
        (typeof(EnchantmentModel), nameof(Inky), ModelDb.Enchantment<Inky>),
        (typeof(EnchantmentModel), nameof(TezcatarasEmber), ModelDb.Enchantment<TezcatarasEmber>),
        (typeof(EnchantmentModel), nameof(Instinct), ModelDb.Enchantment<Instinct>),
        (typeof(PowerModel), nameof(TankPower), ModelDb.Power<TankPower>),
        (typeof(PowerModel), nameof(WellLaidPlansPower), ModelDb.Power<WellLaidPlansPower>),
        (typeof(PowerModel), nameof(VitalSparkPower), ModelDb.Power<VitalSparkPower>),
        (typeof(PowerModel), nameof(ArsenalPower), ModelDb.Power<ArsenalPower>),
        (typeof(PowerModel), nameof(BeaconOfHopePower), ModelDb.Power<BeaconOfHopePower>),
        (typeof(PowerModel), nameof(CrabRagePower), ModelDb.Power<CrabRagePower>),
        (typeof(PowerModel), nameof(SwordSagePower), ModelDb.Power<SwordSagePower>)
    };

    private static readonly Dictionary<Type, FieldInfo?> AuxiliaryFields = new()
    {
        [typeof(EnchantmentModel)] = AccessTools.Field(typeof(EnchantmentModel), "_dynamicVars"),
        [typeof(PowerModel)] = AccessTools.Field(typeof(PowerModel), "_dynamicVars")
    };
    private static readonly HashSet<Type> WarnedMissingFields = new();

    private static void TryResetAuxiliaryCanonicalCaches() =>
        ResetAuxiliaryCaches(AuxiliaryModels, msg => Log.Warn($"[{ModEntry.ModId}] {msg}"));

    internal static void ResetAuxiliaryCaches(IEnumerable<(Type Base, string Id, Func<AbstractModel> Resolve)> models,
        Action<string> warn)
    {
        foreach (var (type, id, resolve) in models)
        {
            if (!AuxiliaryFields.TryGetValue(type, out var field) || field == null)
            {
                if (WarnedMissingFields.Add(type)) warn($"Missing {type.Name}._dynamicVars");
                continue;
            }
            try { field.SetValue(resolve(), null); }
            catch (Exception ex) { warn($"Could not refresh {id}: {ex.Message}"); }
        }
    }

    internal void CheckSupportedVersions()
    {
        string game = VersionReport.DisplayVersion;
        foreach (PatchFile file in Registry.PatchFiles)
        foreach (PatchEntry entry in file.Entries)
        {
            if (!VersionRangeMatcher.IsSatisfied(game, file.SupportedGameVersions) ||
                !VersionRangeMatcher.IsSatisfied(game, entry.SupportedGameVersions))
                Guard.MarkIncompatible(entry.EntityId, file.PreviousVersion, "GameVersion",
                    $"Game v{game} outside supported versions {file.SupportedGameVersions} / {entry.SupportedGameVersions}");
        }
    }

    internal void IsolateFailedModules()
    {
        foreach (var module in new List<CompatibilityRecord>(Guard.Records.Values))
        {
            if (!module.Key.StartsWith("Engine.", StringComparison.Ordinal)) continue;
            bool failed = module.State != CompatibilityState.Healthy;
            if (failed) _isolatedModules.Add(module.Key);
            else if (!_isolatedModules.Remove(module.Key)) continue;
            foreach (var timeline in Registry.AllTimelines)
            foreach (var snap in timeline.Snapshots)
            {
                var payload = snap.Entry.RollbackTo;
                bool required = module.Key switch
                {
                    "Engine.Availability.CardPools" => payload.DisableEntity && snap.EntityKind == EntityKind.Card,
                    "Engine.Availability.NeowRelics" => payload.DisableEntity && snap.EntityKind == EntityKind.Ancient,
                    "Engine.Availability.Events" => payload.DisableEntity && snap.EntityKind == EntityKind.Event,
                    "Engine.Card.PortraitOverlay" => !string.IsNullOrWhiteSpace(payload.Card?.PortraitResPath),
                    "Engine.Card.CanonicalEnergyCost" => payload.Card?.EnergyCost.HasValue == true,
                    "Engine.Card.CanonicalStarCost" => payload.Card?.StarCost.HasValue == true,
                    "Engine.Card.Rarity" => !string.IsNullOrEmpty(payload.Card?.Rarity),
                    "Engine.Card.DynamicVars" => payload.Card?.CanonicalVars is { Count: > 0 },
                    "Engine.Card.LocalKeywords" => payload.Card?.AddKeywords is { Count: > 0 } || payload.Card?.RemoveKeywords is { Count: > 0 },
                    "Engine.Card.UpgradeInternal" => payload.Card?.HasCustomUpgrade == true,
                    "Engine.Relic.DynamicVars" => payload.Relic?.CanonicalVars is { Count: > 0 },
                    "Engine.Ancient.DynamicVars" => payload.EventCanonicalVars is { Count: > 0 },
                    "Engine.Power.HistoricalCardPresentation" => payload.HandlerId is "CARD.BLADE_OF_INK@0.99.1"
                        or "CARD.DRUM_OF_BATTLE@0.103.2" or "CARD.OUTBREAK@0.107.1",
                    "Engine.Loc.LocTableGetRawText" => payload.LocOverrides is { Count: > 0 },
                    // Raw LocString and description bindings, hover tips and ascension simulation only serve previews.
                    "Engine.Handshake" or "Engine.RunBindings" => true,
                    _ => false
                };
                if (!required) continue;
                if (failed) Guard.MarkIncompatible(snap.EntityId, snap.TargetVersion, module.Key, module.Message ?? module.Key);
                else Guard.ClearIssue(snap.EntityId, snap.TargetVersion, module.Key);
            }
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

    private static void LoadChineseUiFallback()
    {
        try
        {
            using Godot.FileAccess? file = Godot.FileAccess.Open(BuiltInZhsUiLocResPath, Godot.FileAccess.ModeFlags.Read);
            if (file == null)
            {
                return;
            }

            Dictionary<string, string>? entries = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(file.GetAsText());
            LocOverlayPatcher.RegisterChineseUiFallback(entries);
        }
        catch (Exception ex)
        {
            Log.Warn($"[{ModEntry.ModId}] Could not load zhs UI localization fallback: {ex.Message}");
        }
    }

    private void RegisterBuiltInHandlers()
    {
        foreach (var handler in CreateBuiltInHandlers()) _handlers[handler.HandlerId] = handler;
    }

    internal static IEnumerable<IBalanceRollbackHandler> CreateBuiltInHandlers()
    {
        IBalanceRollbackHandler[] builtIns =
        {
            // v0.114.0 -> v0.113.0
            new MythicFormV01130Handler(),
            new WahSymphonyV01130Handler(),
            new WahChoKiV01130Handler(),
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
            new SicEmLegacyInstanceHandler(),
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
            new NightmareCanBeGeneratedHandler(),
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

        return builtIns.Concat(HistoricalCardRules.Create()).Concat(HistoricalRelicHandlers.Create()).Concat(HistoricalPowerHandlers.Create());
    }

    internal void InstallRegisteredHandlers(Harmony harmony, Action<string> logError)
    {
        var attempted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (EntityTimeline timeline in Registry.AllTimelines)
        {
            foreach (VersionSnapshot snap in timeline.Snapshots)
            {
                string? handlerId = snap.Entry.RollbackTo.HandlerId;
                if (string.IsNullOrWhiteSpace(handlerId))
                {
                    continue;
                }

                if (Guard.GetStatus(timeline.EntityId, snap.TargetVersion).State == CompatibilityState.Incompatible) continue;
                if (_handlers.TryGetValue(handlerId, out IBalanceRollbackHandler? handler))
                {
                    if (attempted.Add(handlerId)) InstallSingleHandler(harmony, handler, logError);
                }
                else
                {
                    Guard.MarkPendingHandler(timeline.EntityId, handlerId, snap.TargetVersion);
                }
            }
        }
    }

    private void InstallSingleHandler(Harmony harmony, IBalanceRollbackHandler handler, Action<string> logError)
    {
        // One physical gameplay hook may serve snapshots that have different data overrides.
        var boundVersions = new[] { handler.TargetVersion }
            .Concat((Registry.GetTimeline(handler.EntityId)?.Snapshots ?? [])
                .Where(s => string.Equals(s.Entry.RollbackTo.HandlerId, handler.HandlerId, StringComparison.OrdinalIgnoreCase))
                .Select(s => s.TargetVersion))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        Guard.TryInstallForVersions(harmony, handler.EntityId, boundVersions, handler.HandlerId, scoped =>
        {
            if (!handler.CheckCompatibility(out string? reason))
            {
                throw new InvalidOperationException(reason ?? "Handler compatibility check failed.");
            }

            handler.Install(scoped, () =>
            {
                VersionSnapshot? active = Profiles.GetActiveSnapshot(handler.EntityId);
                return active != null && (string.Equals(active.TargetVersion, handler.TargetVersion, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(active.Entry.RollbackTo.HandlerId, handler.HandlerId, StringComparison.OrdinalIgnoreCase));
            });
        }, logError);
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

    private string? ReadProfileFromUserDir() => _profileFile.Read();

    private void WriteProfileToUserDir(string json) => _ = _profileFile.WriteAsync(json);

    public Task PendingStorageWrites => Task.WhenAll(_profileFile.WhenIdle, _runBindings.WhenIdle);

    private void FlushStorage() => PendingStorageWrites.Wait(TimeSpan.FromMilliseconds(1500));

    private void ReportStorage(string name, string? error)
    {
        lock (_storageStatusLock)
        {
            if (error == null) _storageErrors.Remove(name);
            else _storageErrors[name] = error;
            Profiles.ReportStorageError(_storageErrors.Count == 0 ? null : string.Join(System.Environment.NewLine, _storageErrors.Values));
        }
        if (error != null) Log.Error($"[{ModEntry.ModId}] {error}");
    }
}
