using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Save;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using SpireTimeMachine.Core;

namespace SpireTimeMachine.Engine;

public sealed class RunBindingStore
{
    public const int DefaultMaxRetainedBindings = 200;

    private readonly AtomicJsonStore _file;
    private readonly Dictionary<string, Dictionary<string, string>> _bindings;
    private readonly Dictionary<string, Task<bool>> _writes = new();
    private readonly int _maxRetainedBindings;

    public RunBindingStore(string path, Action<string?> reportWrite, Action<string>? warn = null,
        int maxRetainedBindings = DefaultMaxRetainedBindings)
    {
        if (maxRetainedBindings < 1)
            throw new ArgumentOutOfRangeException(nameof(maxRetainedBindings), "Retention limit must be at least 1.");
        _maxRetainedBindings = maxRetainedBindings;
        _file = new AtomicJsonStore(path, json => Decode(json), reportWrite, warn);
        _bindings = Decode(_file.Read());
    }

    public Task WhenIdle => _file.WhenIdle;
    internal int Count => _bindings.Count;

    private static Dictionary<string, Dictionary<string, string>> Decode(string? json)
    {
        if (json == null) return new();
        var result = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(json);
        if (result == null || result.Values.Any(selection => selection == null ||
                selection.Any(item => string.IsNullOrWhiteSpace(item.Key) || string.IsNullOrWhiteSpace(item.Value))))
            throw new JsonException("Invalid run binding.");
        return result;
    }

    public static string Group(string seed, bool multiplayer, int mode, int ascension, IEnumerable<ulong> players)
        => FormattableString.Invariant($"{(multiplayer ? "mp" : "sp")}/{mode}/{ascension}/{string.Join(",", players.Order().Select(id => id.ToString(CultureInfo.InvariantCulture)))}/{seed.Length}:{seed}/");

    public static string Key(string group, long startTime) => group + startTime.ToString(CultureInfo.InvariantCulture);

    public IReadOnlyDictionary<string, string>? Find(string key) => _bindings.GetValueOrDefault(key);

    public IEnumerable<IReadOnlyDictionary<string, string>> ClientCandidates(string group)
        => _bindings.Where(pair => pair.Key.StartsWith(group, StringComparison.Ordinal)).Select(pair => pair.Value);

    public Task<bool> Record(string key, IReadOnlyDictionary<string, string> selection)
    {
        if (_bindings.TryGetValue(key, out var previous) && previous.Count == selection.Count &&
            previous.All(pair => selection.TryGetValue(pair.Key, out string? value) && value == pair.Value))
        {
            if (!_writes.TryGetValue(key, out var last)) return Task.FromResult(true);
            if (!last.IsCompletedSuccessfully || last.Result) return last;
        }

        var snapshot = new Dictionary<string, string>(selection, StringComparer.OrdinalIgnoreCase);
        _bindings[key] = snapshot;
        foreach (string evicted in PruneExcess(_bindings, _maxRetainedBindings, keepKey: key))
            _writes.Remove(evicted);
        return _writes[key] = _file.UpdateAsync(json =>
        {
            var bindings = Decode(json);
            bindings[key] = snapshot;
            PruneExcess(bindings, _maxRetainedBindings, keepKey: key);
            return JsonSerializer.Serialize(bindings);
        });
    }

    private static List<string> PruneExcess(Dictionary<string, Dictionary<string, string>> bindings, int limit, string? keepKey)
    {
        var evicted = new List<string>();
        if (bindings.Count <= limit) return evicted;

        int excess = bindings.Count - limit;
        foreach (string candidate in bindings.Keys
                     .Where(k => !string.Equals(k, keepKey, StringComparison.Ordinal))
                     .OrderBy(ExtractStartTime)
                     .ThenBy(k => k, StringComparer.Ordinal)
                     .Take(excess)
                     .ToArray())
        {
            if (bindings.Remove(candidate)) evicted.Add(candidate);
        }
        return evicted;
    }

    private static long ExtractStartTime(string key)
    {
        int slash = key.LastIndexOf('/');
        if (slash >= 0 && slash + 1 < key.Length &&
            long.TryParse(key.AsSpan(slash + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out long startTime))
        {
            return startTime;
        }
        return long.MinValue;
    }

    internal void RemoveCompleted(string key)
    {
        _bindings.Remove(key);
        _writes.Remove(key);
        _ = _file.UpdateAsync(json =>
        {
            var bindings = Decode(json);
            bindings.Remove(key);
            return JsonSerializer.Serialize(bindings);
        });
    }
}

public static class RunBindingPatcher
{
    private static RunBindingStore _store = null!;
    private static ProfileManager _profiles = null!;
    private static RollbackRegistry _registry = null!;
    private static bool _active;
    [ThreadStatic] private static string? _hostingFingerprint;
    [ThreadStatic] private static bool _canonicalizing;
    private static readonly ConditionalWeakTable<SerializableRun, INetGameService> LobbyServices = new();
    private static readonly ConditionalWeakTable<SerializableRun, IReadOnlyDictionary<string, string>> HydratedRules = new();
    public static string? HostingFingerprint => _hostingFingerprint;

    public static void Install(Harmony harmony, RunBindingStore store, ProfileManager profiles, RollbackRegistry registry)
    {
        _store = store;
        _profiles = profiles;
        _registry = registry;
        harmony.Patch(AccessTools.Method(typeof(NMultiplayerSubmenu), "StartHostAsync", [typeof(SerializableRun)]),
            prefix: Patch(nameof(BeforeHost)), finalizer: Patch(nameof(FinishHost)));
        harmony.Patch(AccessTools.Constructor(typeof(LoadRunLobby), [typeof(INetGameService), typeof(ILoadRunLobbyListener), typeof(SerializableRun)]),
            postfix: Patch(nameof(AfterLoadLobby)));
        harmony.Patch(AccessTools.Method(typeof(RunManager), nameof(RunManager.CanonicalizeSave)),
            prefix: Patch(nameof(BeforeCanonicalize)), finalizer: Patch(nameof(FinishDeserialization)));
        harmony.Patch(AccessTools.Method(typeof(RunState), nameof(RunState.FromSerializable)),
            prefix: Patch(nameof(BeforeDeserialize)), postfix: Patch(nameof(AfterDeserialize)),
            finalizer: Patch(nameof(FinishDeserialization)));
        harmony.Patch(AccessTools.Method(typeof(RunManager), "InitializeSavedRun", [typeof(SerializableRun)]),
            prefix: Patch(nameof(BeforeResume)));
        harmony.Patch(AccessTools.Method(typeof(RunManager), "InitializeNewRun"), prefix: Patch(nameof(BeforeNewRun)));
        harmony.Patch(AccessTools.Method(typeof(RunManager), nameof(RunManager.Launch)),
            postfix: Patch(nameof(AfterLaunch)));
        harmony.Patch(AccessTools.Method(typeof(RunManager), nameof(RunManager.ToSave)),
            postfix: Patch(nameof(AfterSave)));
        harmony.Patch(AccessTools.Method(typeof(RunManager), nameof(RunManager.OnEnded), [typeof(bool)]),
            postfix: Patch(nameof(AfterRunEnded)));
        harmony.Patch(AccessTools.Method(typeof(RunManager), nameof(RunManager.CleanUp)),
            finalizer: Patch(nameof(FinishRun)));
    }

    private static HarmonyMethod Patch(string name) => new(typeof(RunBindingPatcher), name);

    private static string Group(SerializableRun save, bool multi) =>
        RunBindingStore.Group(save.SerializableRng.Seed ?? "", multi, (int)save.GameMode, save.Ascension, save.Players.Select(p => p.NetId));

    // LocalDefault is constructed in StartHostAsync's synchronous prologue, before its first await.
    private static void BeforeHost(SerializableRun run, out string? __state)
    {
        __state = _hostingFingerprint;
        string key = RunBindingStore.Key(Group(run, true), run.StartTime);
        _hostingFingerprint = _store.Find(key) is { } selection
            ? _profiles.GetEffectiveFingerprint(selection) : _profiles.EffectiveFingerprint;
    }

    private static void FinishHost(string? __state) => _hostingFingerprint = __state;

    private static void AfterLoadLobby(INetGameService netService, SerializableRun runSave) =>
        LobbyServices.AddOrUpdate(runSave, netService);

    private sealed class DeserializationScope
    {
        public bool WasCanonicalizing = _canonicalizing;
        public bool Changed;
        public IReadOnlyDictionary<string, string>? Previous;
    }

    private static void BeforeCanonicalize(SerializableRun save, out DeserializationScope __state)
    {
        // The base game canonicalizes multiplayer saves before hosting, including one-player hosts.
        __state = new();
        _canonicalizing = true;
        string key = RunBindingStore.Key(Group(save, true), save.StartTime);
        if (_store.Find(key) is { } selection) SetDeserializationRules(__state, selection);
    }

    private static void BeforeDeserialize(SerializableRun save, out DeserializationScope __state)
    {
        __state = new();
        if (_canonicalizing) return;
        LobbyServices.TryGetValue(save, out var service);
        // Player.FromSerializable -> CardModel.FromSerializable runs UpgradeInternal while restoring the deck.
        var selection = service == null
            ? FindBindingWithoutLobby(save) ?? _profiles.EffectiveSelectedVersions
            : ResolveSelection(save, service.Type, service);
        SetDeserializationRules(__state, selection);
    }

    private static void AfterDeserialize(SerializableRun save)
    {
        if (!_canonicalizing) HydratedRules.AddOrUpdate(save, _profiles.EffectiveSelectedVersions);
    }

    private static void SetDeserializationRules(DeserializationScope scope, IReadOnlyDictionary<string, string> selection)
    {
        if (_profiles.GetEffectiveFingerprint(selection) == _profiles.EffectiveFingerprint) return;
        scope.Previous = _profiles.SwapRunOverride(selection);
        scope.Changed = true;
    }

    private static void FinishDeserialization(DeserializationScope? __state)
    {
        if (__state == null) return;
        _canonicalizing = __state.WasCanonicalizing;
        if (__state.Changed) _profiles.SwapRunOverride(__state.Previous);
    }

    // The replay loader hydrates the deck before it creates its network service. A multiplayer
    // recording can also come from a one-player host, so party size alone cannot identify its key.
    private static IReadOnlyDictionary<string, string>? FindBindingWithoutLobby(SerializableRun save) =>
        _store.Find(RunBindingStore.Key(Group(save, false), save.StartTime)) ??
        _store.Find(RunBindingStore.Key(Group(save, true), save.StartTime));

    private static IReadOnlyDictionary<string, string> ResolveSelection(SerializableRun save, NetGameType type, INetGameService? service)
    {
        bool multiplayer = type is NetGameType.Host or NetGameType.Client;
        string group = Group(save, multiplayer);
        string key = RunBindingStore.Key(group, save.StartTime);
        var bound = _store.Find(key);
        var selection = bound ?? _profiles.EffectiveSelectedVersions;
        if (multiplayer)
        {
            var advertised = service?.LocalVersion.gameplayAffectingMods;
            bool Matches(string fingerprint) =>
                advertised?.Contains(MultiplayerHandshakePatcher.BuildToken(fingerprint, _registry.ManifestDigest)) == true;
            if (!Matches(_profiles.GetEffectiveFingerprint(selection)))
            {
                if (Matches(_profiles.EffectiveFingerprint)) selection = _profiles.EffectiveSelectedVersions;
                else if (type == NetGameType.Client && _store.ClientCandidates(group)
                             .FirstOrDefault(candidate => Matches(_profiles.GetEffectiveFingerprint(candidate))) is { } local)
                    selection = local;
                else throw new InvalidOperationException("Spire Time Machine rules no longer match the multiplayer lobby handshake. Rejoin with the host's saved configuration.");
            }
        }
        return selection;
    }

    private static void BeforeResume(RunManager __instance, SerializableRun save)
    {
        NetGameType type = __instance.NetService.Type;
        if (type == NetGameType.Replay)
        {
            var bound = FindBindingWithoutLobby(save);
            if (bound == null)
                Log.Warn($"[{ModEntry.ModId}] No local rules binding for this replay. Using the configuration applied during deserialization.");
            Activate(HydratedRules.TryGetValue(save, out var replayRules) ? replayRules : bound ?? _profiles.EffectiveSelectedVersions);
            HydratedRules.Remove(save);
            return;
        }
        string key = RunBindingStore.Key(Group(save, type is NetGameType.Host or NetGameType.Client), save.StartTime);
        if (_store.Find(key) == null)
            Log.Warn($"[{ModEntry.ModId}] Saved run has no local rules binding; binding the rules used to restore it.");
        var selection = HydratedRules.TryGetValue(save, out var hydrated) ? hydrated :
            ResolveSelection(save, type, __instance.NetService);
        if (type is NetGameType.Host or NetGameType.Client &&
            __instance.NetService.LocalVersion.gameplayAffectingMods?.Contains(
                MultiplayerHandshakePatcher.BuildToken(_profiles.GetEffectiveFingerprint(selection), _registry.ManifestDigest)) != true)
            throw new InvalidOperationException("Spire Time Machine rules changed while restoring the multiplayer save.");
        HydratedRules.Remove(save);
        Activate(selection);
        _ = _store.Record(key, _profiles.EffectiveSelectedVersions);
    }

    private static void BeforeNewRun(RunManager __instance)
    {
        if (!__instance.ShouldSave) return;
        if (__instance.NetService.Type is NetGameType.Host or NetGameType.Client &&
            __instance.NetService.LocalVersion.gameplayAffectingMods?.Contains(
                MultiplayerHandshakePatcher.BuildToken(_profiles.EffectiveFingerprint, _registry.ManifestDigest)) != true)
            throw new InvalidOperationException("Spire Time Machine rules changed since the lobby handshake. Rejoin before starting a run.");
        Activate(_profiles.EffectiveSelectedVersions);
    }

    // SetUpNewMultiplayer uses each peer's local clock. From this point on, ToSave also accepts
    // the host's timestamp on resume and repairs the client's exact binding after the handshake.
    private static void AfterLaunch(RunManager __instance, RunState __result, long ____startTime)
    {
        if (!__instance.ShouldSave || __instance.NetService.Type == NetGameType.Replay) return;
        if (!_active) Activate(_profiles.EffectiveSelectedVersions);
        string group = RunBindingStore.Group(__result.Rng.StringSeed, __instance.NetService.Type != NetGameType.Singleplayer,
            (int)__result.GameMode, __result.AscensionLevel, __result.Players.Select(p => p.NetId));
        _ = _store.Record(RunBindingStore.Key(group, ____startTime), _profiles.EffectiveSelectedVersions);
    }

    private static void AfterSave(RunManager __instance, SerializableRun __result)
    {
        if (!__instance.ShouldSave || __instance.HasRunEnded || __instance.NetService.Type == NetGameType.Replay) return;
        string key = RunBindingStore.Key(Group(__result, __instance.NetService.Type != NetGameType.Singleplayer), __result.StartTime);
        _ = _store.Record(key, _profiles.EffectiveSelectedVersions);
    }

    private static void AfterRunEnded(RunManager __instance, PostRunProgressUpdateResult __result)
    {
        if (!__result.success || __result.run is not { } save || !__instance.ShouldSave || !__instance.HasRunEnded) return;
        try
        {
            var type = __instance.NetService.Type;
            if (type is not (NetGameType.Singleplayer or NetGameType.Host)) return;
            // Both checks include the game's backup. A client cannot verify the host's save was deleted.
            bool multiplayer = type == NetGameType.Host;
            if (multiplayer ? SaveManager.Instance.HasMultiplayerRunSave : SaveManager.Instance.HasRunSave) return;
            _store.RemoveCompleted(RunBindingStore.Key(Group(save, multiplayer), save.StartTime));
        }
        catch (Exception ex)
        {
            Log.Warn($"[{ModEntry.ModId}] Could not retire finished run binding: {ex.Message}");
        }
    }

    private static void Activate(IReadOnlyDictionary<string, string> selection)
    {
        _profiles.EnterRunOverride(selection);
        _active = true;
    }

    private static void FinishRun()
    {
        if (!_active) return;
        _active = false;
        _profiles.ExitRunOverride();
    }
}
