using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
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
    private readonly HashSet<MethodBase> _patchedEventAllowedOverrides = new();

    public void Install(Harmony harmony, RollbackRegistry registry, ProfileManager profiles, CompatibilityGuard guard)
    {
        _profiles = profiles;

        guard.TryExecute("Engine.Availability.CardPools", () =>
        {
            MethodInfo method = AccessTools.Method(
                typeof(CardPoolModel),
                nameof(CardPoolModel.GetUnlockedCards),
                new[] { typeof(UnlockState), typeof(CardMultiplayerConstraint) })
                ?? throw new MissingMethodException(nameof(CardPoolModel), nameof(CardPoolModel.GetUnlockedCards));

            harmony.Patch(method, postfix: new HarmonyMethod(typeof(ContentAvailabilityPatcher), nameof(AfterGetUnlockedCards)));
        }, msg => SafeLogError(msg));

        guard.TryExecute("Engine.Availability.NeowRelics", () =>
        {
            MethodInfo method = AccessTools.Method(
                typeof(RelicModel),
                nameof(RelicModel.IsAllowedAtNeow),
                new[] { typeof(Player) })
                ?? throw new MissingMethodException(nameof(RelicModel), nameof(RelicModel.IsAllowedAtNeow));

            harmony.Patch(method, postfix: new HarmonyMethod(typeof(ContentAvailabilityPatcher), nameof(AfterRelicIsAllowedAtNeow)));
        }, msg => SafeLogError(msg));

        guard.TryExecute("Engine.Availability.Events", () =>
        {
            MethodInfo baseIsAllowed = AccessTools.Method(
                typeof(EventModel),
                nameof(EventModel.IsAllowed),
                new[] { typeof(IRunState) })
                ?? throw new MissingMethodException(nameof(EventModel), nameof(EventModel.IsAllowed));

            harmony.Patch(baseIsAllowed, postfix: new HarmonyMethod(typeof(ContentAvailabilityPatcher), nameof(AfterEventIsAllowed)));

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

                if (overrideMethod != null && _patchedEventAllowedOverrides.Add(overrideMethod))
                {
                    harmony.Patch(overrideMethod, postfix: new HarmonyMethod(typeof(ContentAvailabilityPatcher), nameof(AfterEventIsAllowed)));
                }
            }

            MethodInfo generateRooms = AccessTools.Method(
                typeof(ActModel),
                nameof(ActModel.GenerateRooms),
                new[] { typeof(Rng), typeof(UnlockState), typeof(bool), typeof(bool) })
                ?? throw new MissingMethodException(nameof(ActModel), nameof(ActModel.GenerateRooms));

            harmony.Patch(generateRooms, postfix: new HarmonyMethod(typeof(ContentAvailabilityPatcher), nameof(AfterActGenerateRooms)));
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
        if (_profiles == null || _profiles.ActiveRollbackCount == 0 || PreviewOverrideScope.IsBypassedForCurrentThread)
        {
            return;
        }

        if (ActRoomsField?.GetValue(__instance) is RoomSet rooms && rooms.events.Count > 0)
        {
            rooms.events.RemoveAll(ev => ev.Id != null && IsEntityDisabled(ev.Id.ToString()));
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
