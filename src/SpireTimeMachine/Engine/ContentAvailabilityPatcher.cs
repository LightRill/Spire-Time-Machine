using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Nodes.Screens.CardLibrary;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves.Runs;
using MegaCrit.Sts2.Core.Unlocks;
using SpireTimeMachine.Core;
using SpireTimeMachine.Core.Models;

namespace SpireTimeMachine.Engine;

/// <summary>
/// Unified engine controlling version-gated availability for newly-added Cards, Ancient Blessings (Neow Relics),
/// and Events when rolled back to an older version where they did not yet exist (<c>disableEntity: true</c>).
/// Keeps all models registered in <see cref="ModelDb"/> so Compendium, saves, and previews never break.
/// </summary>
public sealed class ContentAvailabilityPatcher
{
    private static ProfileManager? _profiles;
    private static readonly FieldInfo? ActRoomsField = AccessTools.Field(typeof(ActModel), "_rooms");
    private static readonly ConditionalWeakTable<RoomSet, SerializableRoomSet> RestoredRooms = new();

    public void Install(Harmony harmony, RollbackRegistry registry, ProfileManager profiles, CompatibilityGuard guard)
    {
        _profiles = profiles;

        guard.TryInstall(harmony, "Engine.Availability.CardPools", scoped =>
        {
            MethodInfo method = AccessTools.Method(
                typeof(CardPoolModel),
                nameof(CardPoolModel.GetUnlockedCards),
                new[] { typeof(UnlockState), typeof(CardMultiplayerConstraint) })
                ?? throw new MissingMethodException(nameof(CardPoolModel), nameof(CardPoolModel.GetUnlockedCards));

            scoped.Patch(method, postfix: new HarmonyMethod(typeof(ContentAvailabilityPatcher), nameof(AfterGetUnlockedCards)));
            scoped.Patch(AccessTools.Method(typeof(NCardLibraryGrid), nameof(NCardLibraryGrid.RefreshVisibility), Type.EmptyTypes),
                prefix: new HarmonyMethod(typeof(ContentAvailabilityPatcher), nameof(BeforeRefreshLibrary)),
                finalizer: new HarmonyMethod(typeof(ContentAvailabilityPatcher), nameof(AfterRefreshLibrary)));
        }, msg => SafeLogError(msg));

        guard.TryInstall(harmony, "Engine.Availability.NeowRelics", scoped =>
        {
            MethodInfo method = AccessTools.Method(
                typeof(RelicModel),
                nameof(RelicModel.IsAllowedAtNeow),
                new[] { typeof(Player) })
                ?? throw new MissingMethodException(nameof(RelicModel), nameof(RelicModel.IsAllowedAtNeow));

            scoped.Patch(method, postfix: new HarmonyMethod(typeof(ContentAvailabilityPatcher), nameof(AfterRelicIsAllowedAtNeow)));
        }, msg => SafeLogError(msg));

        guard.TryInstall(harmony, "Engine.Availability.Events", scoped =>
        {
            if (ActRoomsField?.FieldType != typeof(RoomSet))
                throw new MissingFieldException(nameof(ActModel), "_rooms");
            var patchedEventAllowedOverrides = new HashSet<MethodBase>();
            MethodInfo baseIsAllowed = AccessTools.Method(
                typeof(EventModel),
                nameof(EventModel.IsAllowed),
                new[] { typeof(IRunState) })
                ?? throw new MissingMethodException(nameof(EventModel), nameof(EventModel.IsAllowed));

            scoped.Patch(baseIsAllowed, postfix: new HarmonyMethod(typeof(ContentAvailabilityPatcher), nameof(AfterEventIsAllowed)));

            // Also patch concrete EventModel subclasses that override IsAllowed(IRunState) without calling base.
            Assembly sts2Asm = typeof(EventModel).Assembly;
            foreach (EntityTimeline timeline in registry.AllTimelines)
            {
                if (timeline.EntityKind != EntityKind.Event || !timeline.HasDisabledVersion || string.IsNullOrWhiteSpace(timeline.ClassName))
                {
                    continue;
                }

                Type? eventType = sts2Asm.GetType($"MegaCrit.Sts2.Core.Models.Events.{timeline.ClassName}");
                MethodInfo? overrideMethod = eventType?.GetMethod(
                    nameof(EventModel.IsAllowed),
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly,
                    null,
                    new[] { typeof(IRunState) },
                    null);

                if (overrideMethod != null && patchedEventAllowedOverrides.Add(overrideMethod))
                {
                    scoped.Patch(overrideMethod, postfix: new HarmonyMethod(typeof(ContentAvailabilityPatcher), nameof(AfterEventIsAllowed)));
                }
            }

            MethodInfo generateRooms = AccessTools.Method(
                typeof(ActModel),
                nameof(ActModel.GenerateRooms),
                new[] { typeof(Rng), typeof(UnlockState), typeof(bool), typeof(bool) })
                ?? throw new MissingMethodException(nameof(ActModel), nameof(ActModel.GenerateRooms));

            scoped.Patch(generateRooms, postfix: new HarmonyMethod(typeof(ContentAvailabilityPatcher), nameof(AfterActGenerateRooms)));
            scoped.Patch(AccessTools.Method(typeof(RoomSet), nameof(RoomSet.FromSave)),
                postfix: new HarmonyMethod(typeof(ContentAvailabilityPatcher), nameof(AfterRoomSetFromSave)));
            scoped.Patch(AccessTools.Method(typeof(ActModel), nameof(ActModel.ValidateRoomsAfterLoad)),
                postfix: new HarmonyMethod(typeof(ContentAvailabilityPatcher), nameof(AfterActGenerateRooms)));
            scoped.Patch(AccessTools.Method(typeof(RoomSet), nameof(RoomSet.EnsureNextEventIsValid)),
                prefix: new HarmonyMethod(typeof(ContentAvailabilityPatcher), nameof(BeforeEnsureNextEvent)));
            scoped.Patch(AccessTools.Method(typeof(Hook), nameof(Hook.ModifyNextEvent)),
                postfix: new HarmonyMethod(typeof(ContentAvailabilityPatcher), nameof(AfterModifyNextEvent)));
        }, msg => SafeLogError(msg));
    }

    public static bool IsEntityDisabled(string? entityId)
    {
        if (string.IsNullOrWhiteSpace(entityId) || PreviewOverrideScope.IsBypassedForCurrentThread)
        {
            return false;
        }

        VersionSnapshot? active = _profiles?.GetActiveSnapshot(entityId);
        return active != null && active.IsDisabledInVersion;
    }

    private static void AfterGetUnlockedCards(ref IEnumerable<CardModel> __result)
    {
        if (_profiles == null || _profiles.ActiveRollbackCount == 0 || PreviewOverrideScope.IsBypassedForCurrentThread)
        {
            return;
        }

        // Fast path: check whether any card is actually disabled before allocating a filtered list.
        bool anyDisabled = false;
        foreach (VersionSnapshot snap in _profiles.ActiveSnapshots.Values)
        {
            if (snap.EntityKind == EntityKind.Card && snap.IsDisabledInVersion)
            {
                anyDisabled = true;
                break;
            }
        }

        if (!anyDisabled)
        {
            return;
        }

        __result = __result.Where(card => card.Id == null || !IsEntityDisabled(card.Id.ToString())).ToList();
    }

    private static void BeforeRefreshLibrary(out IDisposable __state) => __state = PreviewOverrideScope.EnterVanillaBypass();

    private static void AfterRefreshLibrary(IDisposable? __state) => __state?.Dispose();

    private static void AfterRelicIsAllowedAtNeow(RelicModel __instance, ref bool __result)
    {
        if (__result && __instance.Id != null && IsEntityDisabled(__instance.Id.ToString()))
        {
            __result = false;
        }
    }

    private static void AfterEventIsAllowed(EventModel __instance, ref bool __result)
    {
        if (__result && __instance.Id != null && IsEntityDisabled(__instance.Id.ToString()))
        {
            __result = false;
        }
    }

    private static void AfterActGenerateRooms(ActModel __instance)
    {
        if (ActRoomsField?.GetValue(__instance) is RoomSet rooms) FilterEventQueue(rooms);
    }

    private static bool HasDisabledEvents => !PreviewOverrideScope.IsBypassedForCurrentThread &&
        _profiles?.ActiveSnapshots.Values.Any(s => s.EntityKind == EntityKind.Event && s.IsDisabledInVersion) == true;

    private static void AfterRoomSetFromSave(RoomSet __result, SerializableRoomSet save)
    {
        // The game also deserializes rooms to preview/canonicalize saves in the menu. Defer the
        // destructive filter until InitializeSavedRun has selected the correct run's profile.
        RestoredRooms.AddOrUpdate(__result, save);
    }

    private static void FilterEventQueue(RoomSet rooms)
    {
        RestoredRooms.TryGetValue(rooms, out var original);
        RestoredRooms.Remove(rooms);
        if (!HasDisabledEvents) return;

        var source = original?.EventIds ?? rooms.events.Select(e => e.Id).ToList();
        int visited = Math.Max(0, original?.EventsVisited ?? rooms.eventsVisited);
        rooms.events.RemoveAll(e => IsEntityDisabled(e.Id.ToString()));
        if (source.Count == 0 || rooms.events.Count == 0) { rooms.eventsVisited = 0; return; }
        var retained = rooms.events.Select(e => e.Id).ToHashSet();
        int oldIndex = visited % source.Count;
        rooms.eventsVisited = visited / source.Count * rooms.events.Count + source.Take(oldIndex).Count(retained.Contains);
    }

    private static bool BeforeEnsureNextEvent(RoomSet __instance, RunState runState)
    {
        if (!HasDisabledEvents && __instance.events.Count != 0) return true;
        if (RestoredRooms.TryGetValue(__instance, out _)) FilterEventQueue(__instance);
        var events = __instance.events;
        int count = events.Count;
        int cursor = Math.Max(0, __instance.eventsVisited);
        if (count != 0 && cursor >= int.MaxValue - count) cursor %= count;
        int firstRepeat = -1;
        for (int offset = 0; offset < count; offset++)
        {
            int index = cursor + offset;
            EventModel ev = events[index % count];
            if (IsEntityDisabled(ev.Id.ToString()) || !ev.IsAllowed(runState)) continue;
            if (!runState.VisitedEventIds.Contains(ev.Id)) { __instance.eventsVisited = index; return false; }
            if (firstRepeat < 0) firstRepeat = index;
        }
        if (firstRepeat >= 0) { __instance.eventsVisited = firstRepeat; return false; }

        // Shared and available in all three acts without an epoch unlock or an RNG draw.
        EventModel fallback = ModelDb.Event<ThisOrThat>();
        if (IsEntityDisabled(fallback.Id.ToString()) || !fallback.IsAllowed(runState))
            fallback = ModelDb.AllSharedEvents.First(e => !IsEntityDisabled(e.Id.ToString()) && e.IsAllowed(runState));
        __instance.eventsVisited = events.Count;
        events.Add(fallback);
        return false;
    }

    private static void AfterModifyNextEvent(EventModel currentEvent, ref EventModel __result)
    {
        // Story hooks (e.g. LanternKey) may deliberately return a non-pool event. Respect them
        // unless the active profile explicitly disabled the replacement.
        if (IsEntityDisabled(__result.Id.ToString())) __result = currentEvent;
    }

    private static void SafeLogError(string msg)
    {
        if (ModEntry.IsLiveGodotRuntime)
        {
            try { Log.Error(msg); } catch { }
        }
    }
}
