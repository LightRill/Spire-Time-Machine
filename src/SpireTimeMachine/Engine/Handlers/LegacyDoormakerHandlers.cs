using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Bindings.MegaSpine;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Encounters;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.HoverTips;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.RunHistoryScreen;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Runs.History;
using SpireTimeMachine.Core;
using SpireTimeMachine.Engine.LegacyModels;

namespace SpireTimeMachine.Engine.Handlers;

/// <summary>
/// Shared runtime coordinator for restoring Act 3 Boss "The Doormaker" in place of Aeonglass
/// across both historical eras (v0.103.2 3-Phase Doormaker &amp; v0.99.1 Door + Doormaker).
/// Automatically stays inactive during Dread mode (<see cref="AscensionHelper.IsDread"/>) so
/// Dread runs preserve Aeonglass and its Dominion mechanic cleanly.
/// </summary>
public static class DoormakerRollbackCoordinator
{
    public enum DoormakerMode
    {
        None,
        V1032ThreePhase,
        V0991DoorAndDoormaker
    }

    private const string SharedOwnerId = "SpireTimeMachine.DoormakerCoordinator";
    private sealed record Registration(string Owner, DoormakerMode Mode, Func<bool> IsActive);
    private static readonly object InstallGate = new();
    private static volatile Registration[] _registrations = [];
    private static Func<bool>? _dreadOverrideForTests;
    private static bool _installed;
    [ThreadStatic] private static DoormakerMode? _historyMode;
    [ThreadStatic] private static bool _preloadingHistoryAssets;

    private static readonly FieldInfo? BossEncounterField = AccessTools.Field(typeof(NBossMapPoint), "_bossEncounter");
    private static readonly FieldInfo? PlaceholderImageField = AccessTools.Field(typeof(NBossMapPoint), "_placeholderImage");
    private static readonly FieldInfo? PlaceholderOutlineField = AccessTools.Field(typeof(NBossMapPoint), "_placeholderOutline");
    private static readonly FieldInfo? HistoryEntryRunField = AccessTools.Field(typeof(NMapPointHistoryEntry), "_runHistory");
    private static readonly FieldInfo? HistoryEntryDataField = AccessTools.Field(typeof(NMapPointHistoryEntry), "_entry");
    private static readonly FieldInfo? HistoryHoverTipEntryField = AccessTools.Field(typeof(NMapPointHistoryHoverTip), "_entry");
    private static readonly FieldInfo? HistoryHoverTipGameModeField = AccessTools.Field(typeof(NMapPointHistoryHoverTip), "_gameMode");
    private static readonly MethodInfo? GetRoomIconPathMethod = AccessTools.Method(typeof(ImageHelper), nameof(ImageHelper.GetRoomIconPath), [typeof(MapPointType), typeof(RoomType), typeof(ModelId)]);
    private static readonly MethodInfo? GetRoomIconOutlinePathMethod = AccessTools.Method(typeof(ImageHelper), nameof(ImageHelper.GetRoomIconOutlinePath), [typeof(MapPointType), typeof(RoomType), typeof(ModelId)]);
    private static readonly MethodInfo? HistoryEntryReadyMethod = AccessTools.Method(typeof(NMapPointHistoryEntry), nameof(NMapPointHistoryEntry._Ready), Type.EmptyTypes);
    private static readonly MethodInfo? HistoryEntryAssetPathsMethod = AccessTools.Method(typeof(NMapPointHistoryEntry), "GetAssetPaths", Type.EmptyTypes);
    private static readonly MethodInfo? HistoryHoverTipReadyMethod = AccessTools.Method(typeof(NMapPointHistoryHoverTip), nameof(NMapPointHistoryHoverTip._Ready), Type.EmptyTypes);
    private static readonly MethodInfo? AeonglassBossSpineGetter = AccessTools.PropertyGetter(typeof(AeonglassBoss), nameof(AeonglassBoss.BossNodeSpineResource));
    private static readonly string[] V0991Slots = { "doormaker", "door" };

    public static void SetDreadOverrideForTests(Func<bool>? provider) => _dreadOverrideForTests = provider;

    public static bool IsDreadRun()
    {
        if (_dreadOverrideForTests != null)
        {
            return _dreadOverrideForTests();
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

    public static DoormakerMode GetActiveMode()
    {
        if (IsDreadRun())
        {
            return DoormakerMode.None;
        }
        DoormakerMode mode = DoormakerMode.None;
        foreach (Registration registration in _registrations)
        {
            if (!registration.IsActive()) continue;
            if (registration.Mode == DoormakerMode.V0991DoorAndDoormaker) return registration.Mode;
            if (registration.Mode == DoormakerMode.V1032ThreePhase) mode = registration.Mode;
        }
        return mode;
    }

    public static bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(AeonglassBoss), "GenerateMonsters", Type.EmptyTypes) == null ||
            AccessTools.PropertyGetter(typeof(AeonglassBoss), nameof(AeonglassBoss.AllPossibleMonsters)) == null ||
            AccessTools.PropertyGetter(typeof(EncounterModel), nameof(EncounterModel.HasScene)) == null ||
            AccessTools.PropertyGetter(typeof(EncounterModel), nameof(EncounterModel.Slots)) == null ||
            AccessTools.Method(typeof(EncounterModel), nameof(EncounterModel.CreateScene), Type.EmptyTypes) == null ||
            AccessTools.Method(typeof(EncounterModel), nameof(EncounterModel.GetAssetPaths), new[] { typeof(IRunState) }) == null ||
            AccessTools.Method(typeof(MonsterModel), nameof(MonsterModel.CreateVisuals), Type.EmptyTypes) == null ||
            AccessTools.PropertyGetter(typeof(PowerModel), nameof(PowerModel.Icon)) == null ||
            AccessTools.PropertyGetter(typeof(PowerModel), nameof(PowerModel.BigIcon)) == null ||
            AccessTools.PropertyGetter(typeof(AfflictionModel), nameof(AfflictionModel.HasOverlay)) == null ||
            AccessTools.Method(typeof(AfflictionModel), nameof(AfflictionModel.CreateOverlay), Type.EmptyTypes) == null ||
            AccessTools.Method(typeof(NBossMapPoint), nameof(NBossMapPoint._Ready), Type.EmptyTypes) == null ||
            BossEncounterField?.FieldType != typeof(EncounterModel) || PlaceholderImageField?.FieldType != typeof(TextureRect) ||
            PlaceholderOutlineField?.FieldType != typeof(TextureRect) ||
            GetRoomIconPathMethod == null || GetRoomIconOutlinePathMethod == null ||
            HistoryEntryReadyMethod == null || HistoryEntryAssetPathsMethod == null ||
            HistoryEntryRunField?.FieldType != typeof(RunHistory) || HistoryEntryDataField?.FieldType != typeof(MapPointHistoryEntry) ||
            HistoryHoverTipReadyMethod == null || HistoryHoverTipEntryField?.FieldType != typeof(MapPointHistoryEntry) ||
            HistoryHoverTipGameModeField?.FieldType != typeof(GameMode) ||
            AccessTools.Method(typeof(NRunHistory), nameof(NRunHistory.GetDeathQuote), [typeof(RunHistory), typeof(ModelId), typeof(GameOverType)]) == null ||
            AccessTools.Method(typeof(NRunHistory), "LoadDeathQuote", [typeof(RunHistory), typeof(ModelId)]) == null)
        {
            reason = "Missing Doormaker encounter, visual, map icon or run history members.";
            return false;
        }
        reason = null;
        return true;
    }

    public static void EnsureInstalled(Harmony harmony)
        => InstallForOwner(harmony, DoormakerMode.None, static () => false);

    internal static void InstallForOwner(Harmony owner, DoormakerMode mode, Func<bool> isActive, Action<Harmony>? installHooks = null)
    {
        lock (InstallGate)
        {
            if (!_installed)
            {
                if (!CheckCompatibility(out string? reason)) throw new MissingMemberException(reason);
                var shared = new Harmony(SharedOwnerId);
                try
                {
                    (installHooks ?? InstallHooks)(shared);
                    LegacyDoormakerAssets.EnsureLocalizationRegistered();
                    LocOverlayPatcher.RegisterDynamicProvider(ResolveDynamicEncounterLoc);
                    CompatibilityGuard.OwnerTreeUninstalled += ReleaseOwner;
                    _installed = true;
                }
                catch
                {
                    shared.UnpatchAll(shared.Id);
                    LocOverlayPatcher.UnregisterDynamicProvider(ResolveDynamicEncounterLoc);
                    throw;
                }
            }
            _registrations = [.. _registrations.Where(r => r.Owner != owner.Id || r.Mode != mode),
                new Registration(owner.Id, mode, isActive)];
        }
    }

    private static void ReleaseOwner(Harmony owner)
    {
        lock (InstallGate)
        {
            string prefix = owner.Id + "/stm/";
            _registrations = _registrations.Where(r => r.Owner != owner.Id && !r.Owner.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
            if (_registrations.Length != 0) return;
            new Harmony(SharedOwnerId).UnpatchAll(SharedOwnerId);
            LocOverlayPatcher.UnregisterDynamicProvider(ResolveDynamicEncounterLoc);
            CompatibilityGuard.OwnerTreeUninstalled -= ReleaseOwner;
            _installed = false;
        }
    }

    private static void InstallHooks(Harmony harmony)
    {
        harmony.Patch(
            AccessTools.Method(typeof(AeonglassBoss), "GenerateMonsters", Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(DoormakerRollbackCoordinator), nameof(BeforeAeonglassGenerateMonsters)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(AeonglassBoss), nameof(AeonglassBoss.AllPossibleMonsters))!,
            prefix: new HarmonyMethod(typeof(DoormakerRollbackCoordinator), nameof(BeforeAeonglassAllPossibleMonsters)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(EncounterModel), nameof(EncounterModel.HasScene))!,
            prefix: new HarmonyMethod(typeof(DoormakerRollbackCoordinator), nameof(BeforeEncounterHasScene)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(EncounterModel), nameof(EncounterModel.Slots))!,
            prefix: new HarmonyMethod(typeof(DoormakerRollbackCoordinator), nameof(BeforeEncounterSlots)));
        harmony.Patch(
            AccessTools.Method(typeof(EncounterModel), nameof(EncounterModel.CreateScene), Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(DoormakerRollbackCoordinator), nameof(BeforeEncounterCreateScene)));
        harmony.Patch(
            AccessTools.Method(typeof(EncounterModel), nameof(EncounterModel.GetAssetPaths), new[] { typeof(IRunState) })!,
            postfix: new HarmonyMethod(typeof(DoormakerRollbackCoordinator), nameof(AfterEncounterGetAssetPaths)));
        harmony.Patch(
            AccessTools.Method(typeof(MonsterModel), nameof(MonsterModel.CreateVisuals), Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(DoormakerRollbackCoordinator), nameof(BeforeMonsterCreateVisuals)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(PowerModel), nameof(PowerModel.Icon))!,
            prefix: new HarmonyMethod(typeof(DoormakerRollbackCoordinator), nameof(BeforeGetPowerIcon)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(PowerModel), nameof(PowerModel.BigIcon))!,
            prefix: new HarmonyMethod(typeof(DoormakerRollbackCoordinator), nameof(BeforeGetPowerIcon)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(AfflictionModel), nameof(AfflictionModel.HasOverlay))!,
            prefix: new HarmonyMethod(typeof(DoormakerRollbackCoordinator), nameof(BeforeAfflictionHasOverlay)));
        harmony.Patch(
            AccessTools.Method(typeof(AfflictionModel), nameof(AfflictionModel.CreateOverlay), Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(DoormakerRollbackCoordinator), nameof(BeforeAfflictionCreateOverlay)));
        harmony.Patch(
            AccessTools.Method(typeof(NBossMapPoint), nameof(NBossMapPoint._Ready), Type.EmptyTypes)!,
            postfix: new HarmonyMethod(typeof(DoormakerRollbackCoordinator), nameof(AfterBossMapPointReady)));
        harmony.Patch(
            GetRoomIconPathMethod!,
            postfix: new HarmonyMethod(typeof(DoormakerRollbackCoordinator), nameof(AfterGetRoomIconPath)));
        harmony.Patch(
            GetRoomIconOutlinePathMethod!,
            postfix: new HarmonyMethod(typeof(DoormakerRollbackCoordinator), nameof(AfterGetRoomIconOutlinePath)));
        harmony.Patch(
            HistoryEntryReadyMethod!,
            prefix: new HarmonyMethod(typeof(DoormakerRollbackCoordinator), nameof(BeforeHistoryEntryReady)),
            finalizer: new HarmonyMethod(typeof(DoormakerRollbackCoordinator), nameof(AfterHistoryEntryReady)));
        harmony.Patch(
            HistoryHoverTipReadyMethod!,
            prefix: new HarmonyMethod(typeof(DoormakerRollbackCoordinator), nameof(BeforeHistoryHoverTipReady)),
            finalizer: new HarmonyMethod(typeof(DoormakerRollbackCoordinator), nameof(AfterHistoryHoverTipReady)));
        harmony.Patch(
            HistoryEntryAssetPathsMethod!,
            postfix: new HarmonyMethod(typeof(DoormakerRollbackCoordinator), nameof(AfterHistoryEntryGetAssetPaths)));
        if (AeonglassBossSpineGetter != null)
        {
            harmony.Patch(
                AeonglassBossSpineGetter,
                prefix: new HarmonyMethod(typeof(DoormakerRollbackCoordinator), nameof(BeforeAeonglassBossNodeSpineResource)));
        }
        var prefix = new HarmonyMethod(typeof(DoormakerRollbackCoordinator), nameof(BeforeHistoryText));
        var finalizer = new HarmonyMethod(typeof(DoormakerRollbackCoordinator), nameof(AfterHistoryText));
        harmony.Patch(AccessTools.Method(typeof(NRunHistory), nameof(NRunHistory.GetDeathQuote), [typeof(RunHistory), typeof(ModelId), typeof(GameOverType)]),
            prefix: prefix, finalizer: finalizer);
        harmony.Patch(AccessTools.Method(typeof(NRunHistory), "LoadDeathQuote", [typeof(RunHistory), typeof(ModelId)]),
            prefix: prefix, finalizer: finalizer);
    }

    private static DoormakerMode ResolveRecordedRoomMode(GameMode gameMode, IEnumerable<MapPointRoomHistoryEntry>? rooms)
    {
        if (gameMode == GameMode.Dread || rooms == null) return DoormakerMode.None;
        ModelId aeonglassEncounter = ModelDb.GetId<AeonglassBoss>();
        var room = rooms.LastOrDefault(r => r.ModelId == aeonglassEncounter);
        if (room == null) return DoormakerMode.None;
        if (room.MonsterIds.Any(id => id == ModelDb.GetId<StmLegacyDoor>() || id == ModelDb.GetId<StmLegacyDoormakerV0991>()))
            return DoormakerMode.V0991DoorAndDoormaker;
        if (room.MonsterIds.Contains(ModelDb.GetId<StmLegacyDoormakerV1032>()))
            return DoormakerMode.V1032ThreePhase;
        return DoormakerMode.None;
    }

    internal static void BeforeHistoryText(RunHistory history, out DoormakerMode? __state)
    {
        __state = _historyMode;
        _historyMode = history.KilledByEncounter == ModelDb.GetId<AeonglassBoss>()
            ? ResolveRecordedRoomMode(history.GameMode, history.MapPointHistory.SelectMany(act => act).SelectMany(point => point.Rooms))
            : DoormakerMode.None;
    }

    internal static void AfterHistoryText(DoormakerMode? __state) => _historyMode = __state;

    internal static void BeforeHistoryEntryReady(NMapPointHistoryEntry __instance, out DoormakerMode? __state)
    {
        __state = _historyMode;
        var history = HistoryEntryRunField?.GetValue(__instance) as RunHistory;
        var entry = HistoryEntryDataField?.GetValue(__instance) as MapPointHistoryEntry;
        _historyMode = history != null ? ResolveRecordedRoomMode(history.GameMode, entry?.Rooms) : DoormakerMode.None;
    }

    internal static void AfterHistoryEntryReady(DoormakerMode? __state) => _historyMode = __state;

    internal static void BeforeHistoryHoverTipReady(NMapPointHistoryHoverTip __instance, out DoormakerMode? __state)
    {
        __state = _historyMode;
        var entry = HistoryHoverTipEntryField?.GetValue(__instance) as MapPointHistoryEntry;
        GameMode gameMode = HistoryHoverTipGameModeField?.GetValue(__instance) is GameMode gm ? gm : GameMode.Standard;
        _historyMode = entry != null ? ResolveRecordedRoomMode(gameMode, entry.Rooms) : DoormakerMode.None;
    }

    internal static void AfterHistoryHoverTipReady(DoormakerMode? __state) => _historyMode = __state;

    private static bool BeforeAeonglassBossNodeSpineResource(ref MegaSkeletonDataResource? __result)
    {
        if (GetActiveMode() != DoormakerMode.None)
        {
            __result = null;
            return false;
        }
        return true;
    }

    private static bool HasBuiltInRoomIcon(string resPath)
    {
        if (!ModEntry.IsLiveGodotRuntime) return true;
        try { return ResourceLoader.Exists(resPath); }
        catch { return false; }
    }

    private static void EnsureRoomIconCached(string resPath)
    {
        if (!ModEntry.IsLiveGodotRuntime) return;
        try
        {
            if (AssetSets.CommonAssets is HashSet<string> common)
            {
                lock (InstallGate)
                {
                    common.Add(resPath);
                }
            }
            if (!PreloadManager.Cache.ContainsKey(resPath))
            {
                Resource? resource = ResourceLoader.Load<Resource>(resPath, null, ResourceLoader.CacheMode.Reuse);
                if (resource != null && resource is not AtlasTexture)
                {
                    PreloadManager.Cache.SetAsset(resPath, resource);
                }
            }
        }
        catch
        {
            // Best-effort preload so top-bar / run-history icon reads never log missed-cache warnings.
        }
    }

    private static void AfterGetRoomIconPath(MapPointType mapPointType, RoomType roomType, ModelId? modelId, ref string? __result)
        => RewriteRoomIconPath(modelId, LegacyDoormakerAssets.DoormakerRoomIconResPath, ref __result);

    private static void AfterGetRoomIconOutlinePath(MapPointType mapPointType, RoomType roomType, ModelId? modelId, ref string? __result)
        => RewriteRoomIconPath(modelId, LegacyDoormakerAssets.DoormakerRoomIconOutlineResPath, ref __result);

    private static void RewriteRoomIconPath(ModelId? modelId, string replacementPath, ref string? result)
    {
        if (_preloadingHistoryAssets || result == null || modelId != ModelDb.GetId<AeonglassBoss>())
        {
            return;
        }
        if ((_historyMode ?? GetActiveMode()) == DoormakerMode.None)
        {
            return;
        }
        if (HasBuiltInRoomIcon(replacementPath))
        {
            EnsureRoomIconCached(replacementPath);
            result = replacementPath;
        }
    }

    private static void AfterHistoryEntryGetAssetPaths(ref IEnumerable<string> __result)
    {
        if (__result == null) return;
        bool previous = _preloadingHistoryAssets;
        _preloadingHistoryAssets = true;
        List<string> paths;
        try
        {
            paths = __result.ToList();
        }
        finally
        {
            _preloadingHistoryAssets = previous;
        }
        if (!paths.Contains(LegacyDoormakerAssets.DoormakerRoomIconResPath) && HasBuiltInRoomIcon(LegacyDoormakerAssets.DoormakerRoomIconResPath))
            paths.Add(LegacyDoormakerAssets.DoormakerRoomIconResPath);
        if (!paths.Contains(LegacyDoormakerAssets.DoormakerRoomIconOutlineResPath) && HasBuiltInRoomIcon(LegacyDoormakerAssets.DoormakerRoomIconOutlineResPath))
            paths.Add(LegacyDoormakerAssets.DoormakerRoomIconOutlineResPath);
        __result = paths;
    }

    private static string? ResolveDynamicEncounterLoc(string table, string key, string lang)
    {
        if (!string.Equals(table, "encounters", StringComparison.OrdinalIgnoreCase) ||
            (_historyMode ?? GetActiveMode()) == DoormakerMode.None)
        {
            return null;
        }

        bool en = !LocaleHelper.IsChineseLocale(lang);
        if (string.Equals(key, "AEONGLASS_BOSS.title", StringComparison.Ordinal))
        {
            return en ? "The Doormaker" : "门扉缔造者";
        }
        if (string.Equals(key, "AEONGLASS_BOSS.loss", StringComparison.Ordinal))
        {
            return en
                ? "[gold]{encounter}[/gold] didn't take kindly to {character}'s disturbance."
                : "[gold]{encounter}[/gold]没有容忍{character}的烦扰。";
        }
        return null;
    }

    private static bool BeforeAeonglassGenerateMonsters(ref IReadOnlyList<(MonsterModel, string?)> __result)
    {
        DoormakerMode mode = GetActiveMode();
        if (mode == DoormakerMode.V1032ThreePhase)
        {
            __result = new (MonsterModel, string?)[]
            {
                (ModelDb.Monster<StmLegacyDoormakerV1032>().ToMutable(), null)
            };
            return false;
        }
        if (mode == DoormakerMode.V0991DoorAndDoormaker)
        {
            __result = new (MonsterModel, string?)[]
            {
                (ModelDb.Monster<StmLegacyDoor>().ToMutable(), "door")
            };
            return false;
        }
        return true;
    }

    private static bool BeforeAeonglassAllPossibleMonsters(ref IEnumerable<MonsterModel> __result)
    {
        DoormakerMode mode = GetActiveMode();
        if (mode == DoormakerMode.V1032ThreePhase)
        {
            __result = new MonsterModel[] { ModelDb.Monster<StmLegacyDoormakerV1032>() };
            return false;
        }
        if (mode == DoormakerMode.V0991DoorAndDoormaker)
        {
            __result = new MonsterModel[]
            {
                ModelDb.Monster<StmLegacyDoor>(),
                ModelDb.Monster<StmLegacyDoormakerV0991>()
            };
            return false;
        }
        return true;
    }

    private static bool BeforeEncounterHasScene(EncounterModel __instance, ref bool __result)
    {
        if (__instance is AeonglassBoss && GetActiveMode() == DoormakerMode.V0991DoorAndDoormaker)
        {
            __result = true;
            return false;
        }
        return true;
    }

    private static bool BeforeEncounterSlots(EncounterModel __instance, ref IReadOnlyList<string> __result)
    {
        if (__instance is AeonglassBoss && GetActiveMode() == DoormakerMode.V0991DoorAndDoormaker)
        {
            __result = V0991Slots;
            return false;
        }
        return true;
    }

    private static bool BeforeEncounterCreateScene(EncounterModel __instance, ref Control __result)
    {
        if (__instance is AeonglassBoss && GetActiveMode() == DoormakerMode.V0991DoorAndDoormaker)
        {
            __result = LegacyDoormakerAssets.CreateV0991EncounterScene();
            return false;
        }
        return true;
    }

    private static void AfterEncounterGetAssetPaths(EncounterModel __instance, ref IEnumerable<string> __result)
    {
        if (__instance is not AeonglassBoss || __result == null) return;
        DoormakerMode mode = GetActiveMode();
        if (mode == DoormakerMode.None) return;

        List<string> paths = mode == DoormakerMode.V0991DoorAndDoormaker
            // Prevent PreloadManager from trying to load non-existent res://scenes/encounters/aeonglass_boss.tscn.
            ? __result.Where(p => !p.EndsWith("aeonglass_boss.tscn", StringComparison.OrdinalIgnoreCase)).ToList()
            : __result.ToList();

        if (!paths.Contains(LegacyDoormakerAssets.DoormakerRoomIconResPath) && HasBuiltInRoomIcon(LegacyDoormakerAssets.DoormakerRoomIconResPath))
            paths.Add(LegacyDoormakerAssets.DoormakerRoomIconResPath);
        if (!paths.Contains(LegacyDoormakerAssets.DoormakerRoomIconOutlineResPath) && HasBuiltInRoomIcon(LegacyDoormakerAssets.DoormakerRoomIconOutlineResPath))
            paths.Add(LegacyDoormakerAssets.DoormakerRoomIconOutlineResPath);
        __result = paths;
    }

    private static bool BeforeMonsterCreateVisuals(MonsterModel __instance, ref NCreatureVisuals __result)
    {
        if (__instance is StmLegacyDoormakerV1032)
        {
            __result = LegacyDoormakerAssets.CreateCreatureVisuals(LegacyDoormakerAssets.DoorClosedResPath, isDoor: false);
            return false;
        }
        if (__instance is StmLegacyDoor)
        {
            __result = LegacyDoormakerAssets.CreateCreatureVisuals(LegacyDoormakerAssets.DoorClosedResPath, isDoor: true);
            return false;
        }
        if (__instance is StmLegacyDoormakerV0991)
        {
            __result = LegacyDoormakerAssets.CreateCreatureVisuals(LegacyDoormakerAssets.DoormakerGraspResPath, isDoor: false);
            return false;
        }
        return true;
    }

    private static bool BeforeGetPowerIcon(PowerModel __instance, ref Texture2D __result)
    {
        string? resPath = __instance switch
        {
            StmHungerPower => LegacyDoormakerAssets.HungerPowerIconResPath,
            StmScrutinyPower => LegacyDoormakerAssets.ScrutinyPowerIconResPath,
            StmGraspPower => LegacyDoormakerAssets.GraspPowerIconResPath,
            _ => null
        };
        if (resPath == null)
        {
            return true;
        }

        Texture2D? tex = CardPortraitOverlay.TryLoadTexture(resPath);
        if (tex != null)
        {
            __result = tex;
            return false;
        }
        return true;
    }

    private static bool BeforeAfflictionHasOverlay(AfflictionModel __instance, ref bool __result)
    {
        if (__instance is StmDevouredAffliction or StmWeightedAffliction)
        {
            __result = true;
            return false;
        }
        return true;
    }

    private static bool BeforeAfflictionCreateOverlay(AfflictionModel __instance, ref Control __result)
    {
        if (__instance is StmDevouredAffliction)
        {
            __result = LegacyDoormakerAssets.CreateAfflictionOverlay(isWeighted: false);
            return false;
        }
        if (__instance is StmWeightedAffliction)
        {
            __result = LegacyDoormakerAssets.CreateAfflictionOverlay(isWeighted: true);
            return false;
        }
        return true;
    }

    private static void AfterBossMapPointReady(NBossMapPoint __instance)
    {
        if (GetActiveMode() == DoormakerMode.None)
        {
            return;
        }
        if (BossEncounterField?.GetValue(__instance) is not AeonglassBoss)
        {
            return;
        }

        Texture2D? icon = CardPortraitOverlay.TryLoadTexture(LegacyDoormakerAssets.DoormakerBossIconResPath);
        Texture2D? outline = CardPortraitOverlay.TryLoadTexture(LegacyDoormakerAssets.DoormakerBossIconOutlineResPath);
        if (icon != null && PlaceholderImageField?.GetValue(__instance) is TextureRect imgRect)
        {
            imgRect.Texture = icon;
        }
        if (outline != null && PlaceholderOutlineField?.GetValue(__instance) is TextureRect outlineRect)
        {
            outlineRect.Texture = outline;
        }
    }
}

/// <summary>
/// v0.103.2 -> v0.107.1: Restores the removed 3-Phase Act 3 Boss "The Doormaker" in Standard/non-Dread runs.
/// </summary>
public sealed class AeonglassDoormakerV1032Handler : IBalanceRollbackHandler
{
    public string HandlerId => "MONSTER.AEONGLASS@0.103.2";
    public string EntityId => "MONSTER.AEONGLASS";
    public string TargetVersion => "0.103.2";

    public bool CheckCompatibility(out string? reason) => DoormakerRollbackCoordinator.CheckCompatibility(out reason);

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        DoormakerRollbackCoordinator.InstallForOwner(harmony, DoormakerRollbackCoordinator.DoormakerMode.V1032ThreePhase, isActive);
    }
}

/// <summary>
/// v0.99.1 -> v0.103.2: Restores the original EA Launch "Door + Doormaker" Act 3 Boss fight in Standard/non-Dread runs.
/// </summary>
public sealed class AeonglassDoormakerV0991Handler : IBalanceRollbackHandler
{
    public string HandlerId => "MONSTER.AEONGLASS@0.99.1";
    public string EntityId => "MONSTER.AEONGLASS";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason) => DoormakerRollbackCoordinator.CheckCompatibility(out reason);

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        DoormakerRollbackCoordinator.InstallForOwner(harmony, DoormakerRollbackCoordinator.DoormakerMode.V0991DoorAndDoormaker, isActive);
    }
}

/// <summary>
/// v0.99.1 -> v0.103.2: Restores the original Act 1 Calcified Cultist + Toadpole encounter
/// (<c>ToadpolesNormal</c>) in place of <c>SeapunkNormal</c> (Calcified Cultist + Seapunk).
/// </summary>
public sealed class SeapunkEncounterV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;

    public string HandlerId => "MONSTER.SEAPUNK@0.99.1";
    public string EntityId => "MONSTER.SEAPUNK";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(SeapunkNormal), "GenerateMonsters", Type.EmptyTypes) == null ||
            AccessTools.PropertyGetter(typeof(SeapunkNormal), nameof(SeapunkNormal.AllPossibleMonsters)) == null)
        {
            reason = "Missing SeapunkNormal.GenerateMonsters or AllPossibleMonsters.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;
        harmony.Patch(
            AccessTools.Method(typeof(SeapunkNormal), "GenerateMonsters", Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(SeapunkEncounterV0991Handler), nameof(BeforeGenerateMonsters)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(SeapunkNormal), nameof(SeapunkNormal.AllPossibleMonsters))!,
            prefix: new HarmonyMethod(typeof(SeapunkEncounterV0991Handler), nameof(BeforeAllPossibleMonsters)));
    }

    private static bool BeforeGenerateMonsters(ref IReadOnlyList<(MonsterModel, string?)> __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = new (MonsterModel, string?)[]
        {
            (ModelDb.Monster<CalcifiedCultist>().ToMutable(), null),
            (ModelDb.Monster<Toadpole>().ToMutable(), null)
        };
        return false;
    }

    private static bool BeforeAllPossibleMonsters(ref IEnumerable<MonsterModel> __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = new MonsterModel[]
        {
            ModelDb.Monster<Toadpole>(),
            ModelDb.Monster<CalcifiedCultist>()
        };
        return false;
    }
}

/// <summary>
/// v0.99.1 -> v0.103.2: Restores the original Act 2 Tunneler + Bowlbug (Egg or Silk) encounter
/// in place of Tunneler + Turn-1-Scream Chomper.
/// Verified line-for-line against decompiled v0.99.1 TunnelerNormal.cs.
/// </summary>
public sealed class TunnelerEncounterV0991Handler : IBalanceRollbackHandler
{
    private static Func<bool> _isActive = static () => false;
    private static readonly PropertyInfo? EncounterRngProp = AccessTools.Property(typeof(EncounterModel), "Rng");

    public string HandlerId => "MONSTER.TUNNELER@0.99.1";
    public string EntityId => "MONSTER.TUNNELER";
    public string TargetVersion => "0.99.1";

    public bool CheckCompatibility(out string? reason)
    {
        if (AccessTools.Method(typeof(TunnelerNormal), "GenerateMonsters", Type.EmptyTypes) == null ||
            AccessTools.PropertyGetter(typeof(TunnelerNormal), nameof(TunnelerNormal.AllPossibleMonsters)) == null ||
            EncounterRngProp == null)
        {
            reason = "Missing TunnelerNormal.GenerateMonsters, AllPossibleMonsters, or EncounterModel.Rng.";
            return false;
        }
        reason = null;
        return true;
    }

    public void Install(Harmony harmony, Func<bool> isActive)
    {
        _isActive = isActive;
        harmony.Patch(
            AccessTools.Method(typeof(TunnelerNormal), "GenerateMonsters", Type.EmptyTypes)!,
            prefix: new HarmonyMethod(typeof(TunnelerEncounterV0991Handler), nameof(BeforeGenerateMonsters)));
        harmony.Patch(
            AccessTools.PropertyGetter(typeof(TunnelerNormal), nameof(TunnelerNormal.AllPossibleMonsters))!,
            prefix: new HarmonyMethod(typeof(TunnelerEncounterV0991Handler), nameof(BeforeAllPossibleMonsters)));
    }

    private static bool BeforeGenerateMonsters(TunnelerNormal __instance, ref IReadOnlyList<(MonsterModel, string?)> __result)
    {
        if (!_isActive())
        {
            return true;
        }

        MonsterModel[] bugs = { ModelDb.Monster<BowlbugEgg>(), ModelDb.Monster<BowlbugSilk>() };
        Rng rng = (EncounterRngProp?.GetValue(__instance) as Rng) ?? Rng.Chaotic;
        MonsterModel chosenBug = (rng.NextItem(bugs) ?? bugs[0]).ToMutable();

        __result = new (MonsterModel, string?)[]
        {
            (chosenBug, null),
            (ModelDb.Monster<Tunneler>().ToMutable(), null)
        };
        return false;
    }

    private static bool BeforeAllPossibleMonsters(ref IEnumerable<MonsterModel> __result)
    {
        if (!_isActive())
        {
            return true;
        }

        __result = new MonsterModel[]
        {
            ModelDb.Monster<Tunneler>(),
            ModelDb.Monster<BowlbugEgg>(),
            ModelDb.Monster<BowlbugSilk>()
        };
        return false;
    }
}
