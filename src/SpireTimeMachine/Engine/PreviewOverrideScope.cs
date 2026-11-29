using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using SpireTimeMachine.Core;
using SpireTimeMachine.Core.Models;

namespace SpireTimeMachine.Engine;

/// <summary>
/// Manages per-instance preview overrides using a <see cref="ConditionalWeakTable{TKey, TValue}"/>
/// (for Cards/Relics/Ancients) and thread-static preview scopes (for Monsters & Ascension simulation)
/// so the Time Machine UI can render live side-by-side Active vs Preview models without mutating
/// ModelDb or the user's saved profile.
/// </summary>
public static class PreviewOverrideScope
{
    private sealed class PreviewBinding
    {
        public bool ForceVanilla { get; init; }
        public VersionSnapshot? Snapshot { get; init; }
    }

    private sealed class BypassHandle : IDisposable
    {
        private readonly bool _previous;
        private bool _disposed;

        public BypassHandle()
        {
            _previous = _bypassAllForCurrentThread;
            _bypassAllForCurrentThread = true;
        }

        public void Dispose()
        {
            if (!_disposed)
            {
                _bypassAllForCurrentThread = _previous;
                _disposed = true;
            }
        }
    }

    private sealed class AscensionSimHandle : IDisposable
    {
        private readonly bool? _previous;
        private bool _disposed;

        public AscensionSimHandle(bool hasAscension)
        {
            _previous = _simulatedAscensionForCurrentThread;
            _simulatedAscensionForCurrentThread = hasAscension;
        }

        public void Dispose()
        {
            if (!_disposed)
            {
                _simulatedAscensionForCurrentThread = _previous;
                _disposed = true;
            }
        }
    }

    private sealed class DreadSimHandle : IDisposable
    {
        private readonly bool? _previous;
        private bool _disposed;

        public DreadSimHandle(bool isDread)
        {
            _previous = _simulatedDreadForCurrentThread;
            _simulatedDreadForCurrentThread = isDread;
        }

        public void Dispose()
        {
            if (!_disposed)
            {
                _simulatedDreadForCurrentThread = _previous;
                _disposed = true;
            }
        }
    }

    private sealed class MonsterPreviewHandle : IDisposable
    {
        private readonly PreviewBinding? _previous;
        private readonly PreviewBinding? _previousContext;
        private bool _disposed;

        public MonsterPreviewHandle(VersionSnapshot? snapshot, bool forceVanilla)
        {
            _previous = _monsterPreviewForCurrentThread;
            _previousContext = _activePreviewContextForCurrentThread;
            _monsterPreviewForCurrentThread = new PreviewBinding
            {
                ForceVanilla = forceVanilla || snapshot == null,
                Snapshot = snapshot
            };
            _activePreviewContextForCurrentThread = _monsterPreviewForCurrentThread;
        }

        public void Dispose()
        {
            if (!_disposed)
            {
                _monsterPreviewForCurrentThread = _previous;
                _activePreviewContextForCurrentThread = _previousContext;
                _disposed = true;
            }
        }
    }

    private sealed class ModelContextHandle : IDisposable
    {
        private readonly PreviewBinding? _previous;
        private bool _disposed;

        public ModelContextHandle(PreviewBinding binding)
        {
            _previous = _activePreviewContextForCurrentThread;
            _activePreviewContextForCurrentThread = binding;
        }

        public void Dispose()
        {
            if (!_disposed)
            {
                _activePreviewContextForCurrentThread = _previous;
                _disposed = true;
            }
        }
    }

    private static readonly ConditionalWeakTable<AbstractModel, PreviewBinding> Bindings = new();
    private static readonly ConditionalWeakTable<LocString, PreviewBinding> LocBindings = new();

    [ThreadStatic]
    private static bool _bypassAllForCurrentThread;

    [ThreadStatic]
    private static bool? _simulatedAscensionForCurrentThread;

    [ThreadStatic]
    private static bool? _simulatedDreadForCurrentThread;

    [ThreadStatic]
    private static PreviewBinding? _monsterPreviewForCurrentThread;

    [ThreadStatic]
    private static PreviewBinding? _activePreviewContextForCurrentThread;

    public static bool IsBypassedForCurrentThread => _bypassAllForCurrentThread;
    internal static bool HasPreviewBinding(AbstractModel model) => Bindings.TryGetValue(model, out _);
    public static bool HasActiveThreadPreviewContext => _activePreviewContextForCurrentThread != null;

    public static IDisposable EnterVanillaBypass() => new BypassHandle();

    public static IDisposable EnterAscensionSimulation(bool hasAscension) => new AscensionSimHandle(hasAscension);

    public static IDisposable EnterDreadSimulation(bool isDread) => new DreadSimHandle(isDread);

    public static IDisposable EnterMonsterPreview(VersionSnapshot? snapshot, bool forceVanilla)
        => new MonsterPreviewHandle(snapshot, forceVanilla);

    /// <summary>
    /// If <paramref name="model"/> is bound to a preview state (vanilla or a specific historical snapshot),
    /// pushes that binding onto a thread-local scope so derivative HoverTips (child cards like The Shot,
    /// enchantments like Inky, powers, and static hovertips like Cook) evaluate against the hovered model's
    /// exact version instead of leaking the global active profile.
    /// </summary>
    public static IDisposable? EnterPreviewContextFor(AbstractModel? model)
    {
        if (model != null && Bindings.TryGetValue(model, out PreviewBinding? binding))
        {
            return new ModelContextHandle(binding);
        }

        return null;
    }

    public static bool TryGetActiveThreadPreviewBinding(out bool forceVanilla, out VersionSnapshot? snapshot)
    {
        if (_bypassAllForCurrentThread)
        {
            forceVanilla = true;
            snapshot = null;
            return true;
        }

        if (_activePreviewContextForCurrentThread is PreviewBinding ctx)
        {
            forceVanilla = ctx.ForceVanilla || ctx.Snapshot == null;
            snapshot = ctx.ForceVanilla ? null : ctx.Snapshot;
            return true;
        }

        forceVanilla = false;
        snapshot = null;
        return false;
    }

    public static void PropagateActiveThreadContext(AbstractModel target)
    {
        if (_activePreviewContextForCurrentThread is PreviewBinding ctx)
        {
            Bindings.AddOrUpdate(target, ctx);
        }
    }

    public static bool TryGetSimulatedAscension(out bool hasAscension)
    {
        if (_simulatedAscensionForCurrentThread.HasValue)
        {
            hasAscension = _simulatedAscensionForCurrentThread.Value;
            return true;
        }

        hasAscension = false;
        return false;
    }

    public static bool TryGetSimulatedDread(out bool isDread)
    {
        if (_simulatedDreadForCurrentThread.HasValue)
        {
            isDread = _simulatedDreadForCurrentThread.Value;
            return true;
        }

        isDread = false;
        return false;
    }

    public static bool TryGetMonsterOverride(string entityId, out MonsterOverride? monsterOverride)
    {
        if (_bypassAllForCurrentThread)
        {
            monsterOverride = null;
            return true;
        }

        if (_monsterPreviewForCurrentThread != null)
        {
            if (_monsterPreviewForCurrentThread.ForceVanilla || _monsterPreviewForCurrentThread.Snapshot == null)
            {
                monsterOverride = null;
                return true;
            }

            monsterOverride = string.Equals(_monsterPreviewForCurrentThread.Snapshot.EntityId, entityId, StringComparison.OrdinalIgnoreCase)
                ? _monsterPreviewForCurrentThread.Snapshot.Entry.RollbackTo.Monster
                : null;
            return true;
        }

        monsterOverride = null;
        return false;
    }

    public static void BindVanilla(AbstractModel model)
    {
        Bindings.AddOrUpdate(model, new PreviewBinding { ForceVanilla = true });
    }

    public static void BindSnapshot(AbstractModel model, VersionSnapshot? snapshot)
    {
        Bindings.AddOrUpdate(model, new PreviewBinding
        {
            ForceVanilla = snapshot == null,
            Snapshot = snapshot
        });
    }

    public static void PropagateBinding(AbstractModel sourceModel, LocString targetLocString)
    {
        if (Bindings.TryGetValue(sourceModel, out PreviewBinding? binding))
        {
            LocBindings.AddOrUpdate(targetLocString, binding);
        }
    }

    public static bool TryGetBoundLocOverride(LocString locString, string lang, out bool isPreviewBound, out string? overrideRawText)
    {
        if (!LocBindings.TryGetValue(locString, out PreviewBinding? binding))
        {
            isPreviewBound = false;
            overrideRawText = null;
            return false;
        }

        isPreviewBound = true;
        if (binding.ForceVanilla || binding.Snapshot == null)
        {
            overrideRawText = null;
            return true;
        }

        overrideRawText = LocOverlayPatcher.ResolveSnapshotOverride(
            binding.Snapshot,
            locString.LocTable,
            locString.LocEntryKey,
            lang);
        return true;
    }

    /// <summary>
    /// Evaluates whether a Tier 2/3 handler targeting <paramref name="targetVersion"/> should run
    /// for a given <see cref="AbstractModel"/> instance (respecting per-instance preview bindings first,
    /// then active thread-local hovertip preview context, then falling back to the active user profile).
    /// </summary>
    public static bool IsVersionActiveFor(AbstractModel? model, Func<bool> globalIsActive, string targetVersion)
    {
        if (_bypassAllForCurrentThread)
        {
            return false;
        }

        if (model != null && Bindings.TryGetValue(model, out PreviewBinding? binding))
        {
            return !binding.ForceVanilla &&
                   binding.Snapshot != null &&
                   string.Equals(binding.Snapshot.TargetVersion, targetVersion, StringComparison.OrdinalIgnoreCase);
        }

        if (_activePreviewContextForCurrentThread is PreviewBinding ctx)
        {
            return !ctx.ForceVanilla &&
                   ctx.Snapshot != null &&
                   string.Equals(ctx.Snapshot.TargetVersion, targetVersion, StringComparison.OrdinalIgnoreCase);
        }

        return globalIsActive();
    }

    /// <summary>
    /// Evaluates whether a Tier 2/3 handler owned by <paramref name="ownerEntityId"/> targeting
    /// <paramref name="targetVersion"/> should apply to an auxiliary/derivative model (such as
    /// <c>TheShot</c> owned by <c>CARD.FLORESCENCE</c>, or <c>Inky</c> owned by <c>CARD.BLADE_OF_INK</c>).
    /// Respects per-instance bindings and thread-local preview contexts so hovered previews never bleed global state.
    /// </summary>
    public static bool IsVersionActiveForEntity(
        AbstractModel? model,
        string ownerEntityId,
        Func<bool> globalIsActive,
        string targetVersion)
    {
        if (_bypassAllForCurrentThread)
        {
            return false;
        }

        PreviewBinding? binding = null;
        if (model != null && Bindings.TryGetValue(model, out PreviewBinding? direct))
        {
            binding = direct;
        }
        else if (_activePreviewContextForCurrentThread is PreviewBinding ctx)
        {
            binding = ctx;
        }
        else if (_monsterPreviewForCurrentThread is PreviewBinding mon)
        {
            binding = mon;
        }

        if (binding != null)
        {
            return !binding.ForceVanilla &&
                   binding.Snapshot != null &&
                   string.Equals(binding.Snapshot.EntityId, ownerEntityId, StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(binding.Snapshot.TargetVersion, targetVersion, StringComparison.OrdinalIgnoreCase);
        }

        return globalIsActive();
    }

    public static bool IsHandlerActiveForEntity(
        AbstractModel? model,
        string ownerEntityId,
        string handlerId,
        Func<bool> globalIsActive,
        string targetVersion)
    {
        if (_bypassAllForCurrentThread)
        {
            return false;
        }

        PreviewBinding? binding = null;
        if (model != null && Bindings.TryGetValue(model, out PreviewBinding? direct))
        {
            binding = direct;
        }
        else if (_activePreviewContextForCurrentThread is PreviewBinding ctx)
        {
            binding = ctx;
        }
        else if (_monsterPreviewForCurrentThread is PreviewBinding mon)
        {
            binding = mon;
        }

        if (binding != null)
        {
            return !binding.ForceVanilla &&
                   binding.Snapshot != null &&
                   string.Equals(binding.Snapshot.EntityId, ownerEntityId, StringComparison.OrdinalIgnoreCase) &&
                   (string.Equals(binding.Snapshot.TargetVersion, targetVersion, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(binding.Snapshot.Entry.RollbackTo.HandlerId, handlerId, StringComparison.OrdinalIgnoreCase));
        }

        return globalIsActive();
    }

    public static bool TryGetCardOverride(CardModel model, out CardOverride? cardOverride)
    {
        if (_bypassAllForCurrentThread)
        {
            cardOverride = null;
            return true;
        }

        PreviewBinding? binding = null;
        if (Bindings.TryGetValue(model, out PreviewBinding? direct))
        {
            binding = direct;
        }
        else if (_activePreviewContextForCurrentThread is PreviewBinding ctx)
        {
            binding = ctx;
        }

        if (binding != null)
        {
            if (binding.ForceVanilla || binding.Snapshot == null)
            {
                cardOverride = null;
                return true;
            }

            // Only apply the snapshot's CardOverride when the model IS the snapshot's own entity
            // (so child derivative cards like TheShot bound to Florescence's snapshot never inherit Florescence's cost/keywords).
            string? modelId = model.Id?.ToString();
            cardOverride = !string.IsNullOrEmpty(modelId) &&
                           string.Equals(binding.Snapshot.EntityId, modelId, StringComparison.OrdinalIgnoreCase)
                ? binding.Snapshot.Entry.RollbackTo.Card
                : null;
            return true;
        }

        cardOverride = null;
        return false;
    }

    public static bool TryGetRelicOverride(RelicModel model, out RelicOverride? relicOverride)
    {
        if (_bypassAllForCurrentThread)
        {
            relicOverride = null;
            return true;
        }

        PreviewBinding? binding = null;
        if (Bindings.TryGetValue(model, out PreviewBinding? direct))
        {
            binding = direct;
        }
        else if (_activePreviewContextForCurrentThread is PreviewBinding ctx)
        {
            binding = ctx;
        }

        if (binding != null)
        {
            if (binding.ForceVanilla || binding.Snapshot == null)
            {
                relicOverride = null;
                return true;
            }

            string? modelId = model.Id?.ToString();
            relicOverride = !string.IsNullOrEmpty(modelId) &&
                            string.Equals(binding.Snapshot.EntityId, modelId, StringComparison.OrdinalIgnoreCase)
                ? binding.Snapshot.Entry.RollbackTo.Relic
                : null;
            return true;
        }

        relicOverride = null;
        return false;
    }


    public static bool TryGetEventCanonicalVars(EventModel model, out Dictionary<string, decimal>? canonicalVars)
    {
        if (_bypassAllForCurrentThread)
        {
            canonicalVars = null;
            return true;
        }

        PreviewBinding? binding = null;
        if (Bindings.TryGetValue(model, out PreviewBinding? direct))
        {
            binding = direct;
        }
        else if (_activePreviewContextForCurrentThread is PreviewBinding ctx)
        {
            binding = ctx;
        }

        if (binding != null)
        {
            if (binding.ForceVanilla || binding.Snapshot == null)
            {
                canonicalVars = null;
                return true;
            }

            string? modelId = model.Id?.ToString();
            canonicalVars = !string.IsNullOrEmpty(modelId) &&
                            string.Equals(binding.Snapshot.EntityId, modelId, StringComparison.OrdinalIgnoreCase)
                ? binding.Snapshot.Entry.RollbackTo.EventCanonicalVars
                : null;
            return true;
        }

        canonicalVars = null;
        return false;
    }

    /// <summary>
    /// Creates an isolated mutable <see cref="CardModel"/> clone bound either to official vanilla
    /// or to a specific historical <see cref="VersionSnapshot"/>, optionally upgraded for live NCard rendering.
    /// </summary>
    public static CardModel? CreatePreviewCard(string entityId, VersionSnapshot? snapshot, bool forceVanilla, bool upgraded)
    {
        CardModel? canonical = FindCanonicalCard(entityId);
        if (canonical == null)
        {
            return null;
        }

        var clone = (CardModel)canonical.MutableClone();
        if (forceVanilla || snapshot == null)
        {
            BindVanilla(clone);
        }
        else
        {
            BindSnapshot(clone, snapshot);
        }

        DataCardPatcher.ResetModelCaches(clone);

        if (upgraded && clone.IsUpgradable)
        {
            clone.UpgradePreviewType = CardUpgradePreviewType.Deck;
            clone.UpgradeInternal(silent: true);
        }

        return clone;
    }

    /// <summary>
    /// Creates an isolated mutable <see cref="RelicModel"/> clone bound either to official vanilla
    /// or to a specific historical <see cref="VersionSnapshot"/> for live Relic stone-tablet rendering.
    /// </summary>
    public static RelicModel? CreatePreviewRelic(string entityId, VersionSnapshot? snapshot, bool forceVanilla)
    {
        RelicModel? canonical = FindCanonicalRelic(entityId);
        if (canonical == null)
        {
            return null;
        }

        var clone = (RelicModel)canonical.MutableClone();
        if (forceVanilla || snapshot == null)
        {
            BindVanilla(clone);
        }
        else
        {
            BindSnapshot(clone, snapshot);
        }

        DataRelicPatcher.ResetModelCaches(clone);
        return clone;
    }

    /// <summary>
    /// Creates an isolated mutable <see cref="EventModel"/> clone bound either to official vanilla
    /// or to a specific historical <see cref="VersionSnapshot"/> for live Event option comparison rendering.
    /// </summary>
    public static EventModel? CreatePreviewEvent(string entityId, VersionSnapshot? snapshot, bool forceVanilla)
    {
        EventModel? canonical = FindCanonicalEvent(entityId);
        if (canonical == null)
        {
            return null;
        }

        var clone = (EventModel)canonical.MutableClone();
        if (forceVanilla || snapshot == null)
        {
            BindVanilla(clone);
        }
        else
        {
            BindSnapshot(clone, snapshot);
        }

        DataAncientPatcher.ResetModelCaches(clone);
        return clone;
    }

    private static EventModel? FindCanonicalEvent(string entityId)
    {
        try
        {
            EventModel? ev = ModelDb.AllEvents.FirstOrDefault(e =>
                e.Id != null && string.Equals(e.Id.ToString(), entityId, StringComparison.OrdinalIgnoreCase));
            if (ev != null)
            {
                return ev;
            }

            return ModelDb.AllAncients.FirstOrDefault(a =>
                a.Id != null && string.Equals(a.Id.ToString(), entityId, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return null;
        }
    }

    private static CardModel? FindCanonicalCard(string entityId)
    {
        try
        {
            return ModelDb.AllCards.FirstOrDefault(c =>
                c.Id != null && string.Equals(c.Id.ToString(), entityId, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return null;
        }
    }

    private static RelicModel? FindCanonicalRelic(string entityId)
    {
        try
        {
            return ModelDb.AllRelics.FirstOrDefault(r =>
                r.Id != null && string.Equals(r.Id.ToString(), entityId, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return null;
        }
    }
}
