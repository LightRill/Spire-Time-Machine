using System.Runtime.CompilerServices;
using System.Text.Json;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Save;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Managers;
using MegaCrit.Sts2.Core.Saves.Runs;
using MegaCrit.Sts2.Core.Saves.Test;
using SpireTimeMachine.Core;
using SpireTimeMachine.Engine;

namespace SpireTimeMachine.Tests;

internal static partial class Program
{
    private static Action? _observeDeserialization;
    private static void ObserveDeserialization() => _observeDeserialization?.Invoke();

    private static void TestPersistenceAtomicBackupAndRunBindings(string patchesDir)
    {
        DirectoryInfo temp = Directory.CreateTempSubdirectory("SpireTimeMachine-persistence-");
        var harmony = new Harmony("yu.SpireTimeMachine.Tests.Persistence");
        var models = (Dictionary<ModelId, AbstractModel>)AccessTools.Field(typeof(ModelDb), "_contentById").GetValue(null)!;
        var installed = new Dictionary<ModelId, AbstractModel?>();
        try
        {
            var registry = LoadRealRegistry(patchesDir);
            string path = Path.Combine(temp.FullName, "profile.json");
            var profile = new ProfileManager(registry, () => null, _ => { });
            var store = new AtomicJsonStore(path, json => { using var doc = JsonDocument.Parse(json); }, profile.ReportStorageError);
            const string first = "{\"selectedVersionByEntity\":{}}", second = "{\"savedPresets\":{}}";
            Assert(store.WriteAsync(first).Result && store.WriteAsync(second).Result, "Both ordered commits complete");
            Assert(File.ReadAllText(path + ".bak") == first && store.Read() == second, "Atomic replacement retains the prior valid JSON");
            File.WriteAllText(path, "[");
            Assert(store.Read() == first && store.WriteAsync(second).Result && File.ReadAllText(path + ".bak") == first,
                "A corrupt primary falls back and cannot displace the good backup on the following write");
            File.Delete(path);
            Assert(store.Read() == first, "A missing primary recovers its backup");
            Directory.CreateDirectory(path + ".tmp");
            Assert(!store.WriteAsync(second).Result && profile.LastStorageError != null && store.Read() == first,
                "Failed temp writes preserve the backup and publish the disk error");
            Directory.Delete(path + ".tmp");
            Assert(store.WriteAsync(second).Result && profile.LastStorageError == null, "Successful retry clears the published error");

            var oldSelection = new Dictionary<string, string> { ["EVENT.MUSEUM_OF_TORTURE"] = "0.111.1" };
            string bindingsPath = Path.Combine(temp.FullName, "run_bindings.json");
            var firstSession = new RunBindingStore(bindingsPath, profile.ReportStorageError);
            var save = new SerializableRun
            {
                SerializableRng = new SerializableRunRngSet { Seed = "test/seed" },
                Players = [new() { NetId = 1 }], StartTime = 410
            };
            string group = RunBindingStore.Group(save.SerializableRng.Seed, false, (int)save.GameMode, 0, [1]);
            string key = RunBindingStore.Key(group, save.StartTime);
            Assert(firstSession.Record(key, oldSelection).Result, "The new run's snapshot is committed");
            var secondSession = new RunBindingStore(bindingsPath, profile.ReportStorageError);
            var guard = new CompatibilityGuard();
            guard.TryInstall(harmony, "Engine.RunBindings",
                h => RunBindingPatcher.Install(h, secondSession, profile, registry));
            new ContentAvailabilityPatcher().Install(harmony, registry, profile, guard);
            Assert(guard.IncompatibleCount == 0, "Run binding and event hooks install against the live assembly");
            var manager = (RunManager)RuntimeHelpers.GetUninitializedObject(typeof(RunManager));
            var net = (NetSingleplayerGameService)RuntimeHelpers.GetUninitializedObject(typeof(NetSingleplayerGameService));
            AccessTools.PropertySetter(typeof(RunManager), nameof(RunManager.NetService)).Invoke(manager, [net]);
            harmony.Patch(AccessTools.Method(typeof(RunState), nameof(RunState.FromSerializable)),
                prefix: new HarmonyMethod(typeof(Program), nameof(ObserveDeserialization)) { priority = Priority.Last });
            bool hydratedWithBinding = false;
            _observeDeserialization = () =>
            {
                hydratedWithBinding = profile.EffectiveSelectedVersions.ContainsKey("EVENT.MUSEUM_OF_TORTURE");
                throw new InvalidDataException("test interrupted hydration");
            };
            try { RunState.FromSerializable(save); }
            catch (InvalidDataException ex) when (ex.Message == "test interrupted hydration") { }
            _observeDeserialization = null;
            Assert(hydratedWithBinding && !profile.IsLockedByActiveRun && profile.EffectiveFingerprint == "vanilla",
                "Native deserialization sees the bound profile before constructing players and restores menu rules on exception");
            AccessTools.Method(typeof(RunBindingPatcher), "BeforeResume").Invoke(null, [manager, save]);
            Assert(profile.EffectiveSelectedVersions.ContainsKey("EVENT.MUSEUM_OF_TORTURE") && profile.SelectedVersions.Count == 0 &&
                profile.IsLockedByActiveRun, "Resuming restores the bound snapshot while retaining the next-run configuration");

            EventModel disabled = new MuseumOfTorture(), denied = new WarHistorianRepy(), legal = new ThisOrThat();
            foreach (var model in new[] { disabled, denied, legal })
            {
                installed[model.Id] = models.GetValueOrDefault(model.Id);
                models[model.Id] = model;
            }
            var state = (RunState)RuntimeHelpers.GetUninitializedObject(typeof(RunState));
            AccessTools.Field(typeof(RunState), "_visitedEventIds").SetValue(state, new HashSet<ModelId> { legal.Id });
            var savedRooms = new SerializableRoomSet
            {
                EventIds = [disabled.Id, denied.Id, legal.Id, disabled.Id],
                EventsVisited = 5, NormalEncounterIds = [], EliteEncounterIds = []
            };
            var rooms = RoomSet.FromSave(savedRooms);
            // The menu can deserialize the very same save for a preview before the run's binding is known.
            Assert(rooms.events.Count == 4, "Menu deserialization leaves the pending queue intact");
            AccessTools.Method(typeof(ContentAvailabilityPatcher), "FilterEventQueue").Invoke(null, [rooms]);
            Assert(rooms.events.SequenceEqual([denied, legal]) && rooms.eventsVisited == 2,
                "Stable filtering remaps the original cursor after a full cycle and one disabled item");
            for (int i = 0; i < 3; i++)
            {
                rooms.EnsureNextEventIsValid(state);
                Assert(rooms.NextEvent == legal, "Exhausted queues only repeat allowed events");
                rooms.MarkVisited(RoomType.Event);
            }
            var empty = RoomSet.FromSave(new SerializableRoomSet
                { EventIds = [disabled.Id], EventsVisited = 7, NormalEncounterIds = [], EliteEncounterIds = [] });
            empty.EnsureNextEventIsValid(state);
            Assert(empty.NextEvent == legal && empty.events.Count == 1, "All-disabled queues obtain a deterministic legal fallback");
            manager.CleanUp();
            Assert(profile.EffectiveSelectedVersions.Count == 0 && !profile.IsLockedByActiveRun, "The native cleanup hook releases the override");
            Assert(secondSession.Find(key) != null, "Saving and returning to the menu must retain the run binding");

            string mpGroup = RunBindingStore.Group(save.SerializableRng.Seed, true, (int)save.GameMode, 0, [1]);
            string mpKey = RunBindingStore.Key(mpGroup, save.StartTime);
            Assert(secondSession.Record(mpKey, oldSelection).Result, "Create a stale local multiplayer binding");
            var client = (NetClientGameService)RuntimeHelpers.GetUninitializedObject(typeof(NetClientGameService));
            string agreed = MultiplayerHandshakePatcher.BuildToken(profile.EffectiveFingerprint, registry.ManifestDigest);
            AccessTools.Field(typeof(NetClientGameService), "<LocalVersion>k__BackingField").SetValue(client,
                new PeerVersionInfo { gameplayAffectingMods = [agreed] });
            AccessTools.PropertySetter(typeof(RunManager), nameof(RunManager.NetService)).Invoke(manager, [client]);
            AccessTools.Method(typeof(RunBindingPatcher), "BeforeResume").Invoke(null, [manager, save]);
            secondSession.WhenIdle.GetAwaiter().GetResult();
            Assert(profile.EffectiveFingerprint == "vanilla" && new RunBindingStore(bindingsPath, _ => { }).Find(mpKey)?.Count == 0,
                "A stale client binding is repaired to the rules actually admitted by the handshake");
            manager.CleanUp();
            TestCompletedBindingRetirement(secondSession, bindingsPath, manager, save, key, mpKey);
        }
        finally
        {
            _observeDeserialization = null;
            AccessTools.Method(typeof(RunBindingPatcher), "FinishRun").Invoke(null, null);
            CompatibilityGuard.UninstallOwnerTree(harmony);
            foreach (var pair in installed)
                if (pair.Value == null) models.Remove(pair.Key); else models[pair.Key] = pair.Value;
            temp.Delete(recursive: true);
        }
    }

    private static void TestCompletedBindingRetirement(RunBindingStore store, string path, RunManager manager,
        SerializableRun save, string soloKey, string hostKey)
    {
        var files = new MockGodotFileIo("user://binding-fixture");
        var saves = (SaveManager)RuntimeHelpers.GetUninitializedObject(typeof(SaveManager));
        AccessTools.Field(typeof(SaveManager), "_runSaveManager").SetValue(saves, new RunSaveManager(1, files, null!));
        var mockField = AccessTools.Field(typeof(SaveManager), "_mockInstance");
        var previousMock = mockField.GetValue(null);
        SaveManager.MockInstanceForTesting(saves);
        try
        {
            var result = new PostRunProgressUpdateResult { run = save, success = true };
            var afterEnd = AccessTools.Method(typeof(RunBindingPatcher), "AfterRunEnded");
            Assert(Harmony.GetPatchInfo(AccessTools.Method(typeof(RunManager), nameof(RunManager.OnEnded)))!
                .Postfixes.Any(p => p.PatchMethod == afterEnd), "Retirement must run after a normal return from OnEnded");
            void End(INetGameService service, PostRunProgressUpdateResult ending)
            {
                AccessTools.PropertySetter(typeof(RunManager), nameof(RunManager.NetService)).Invoke(manager, [service]);
                afterEnd.Invoke(null, [manager, ending]);
            }
            var solo = (NetSingleplayerGameService)RuntimeHelpers.GetUninitializedObject(typeof(NetSingleplayerGameService));
            var host = (NetHostGameService)RuntimeHelpers.GetUninitializedObject(typeof(NetHostGameService));
            var client = (NetClientGameService)RuntimeHelpers.GetUninitializedObject(typeof(NetClientGameService));
            var differentRun = RunBindingStore.Key(RunBindingStore.Group(save.SerializableRng.Seed!, true,
                (int)save.GameMode, save.Ascension, save.Players.Select(p => p.NetId)), save.StartTime + 1);
            store.Record(differentRun, new Dictionary<string, string>()).GetAwaiter().GetResult();
            AccessTools.PropertySetter(typeof(RunManager), nameof(RunManager.ShouldSave)).Invoke(manager, [true]);
            AccessTools.PropertySetter(typeof(RunManager), nameof(RunManager.HasRunEnded)).Invoke(manager, [true]);
            End(client, result);
            End(host, PostRunProgressUpdateResult.Unsuccessful(save));
            End(host, default);
            Assert(store.Find(hostKey) != null, "Disconnects, client-local endings and unsuccessful results keep the host binding");
            string backup = RunSaveManager.GetRunSavePath(1, RunSaveManager.multiplayerRunSaveFileName) + ".backup";
            files.WriteFile(backup, "{}");
            End(host, result);
            Assert(store.Find(hostKey) != null, "A surviving multiplayer backup keeps the host binding");
            End(solo, result);
            Assert(store.Find(soloKey) == null && store.Find(hostKey) != null, "A finished solo run must not alter the one-player host's key");
            saves.DeleteCurrentMultiplayerRun();
            End(host, result);
            AccessTools.Method(typeof(RunBindingPatcher), "AfterSave").Invoke(null, [manager, save]);
            store.WhenIdle.GetAwaiter().GetResult();
            var reloaded = new RunBindingStore(path, _ => { });
            Assert(reloaded.Find(hostKey) == null && reloaded.Find(soloKey) == null && reloaded.Find(differentRun) != null,
                "Completed keys retire durably, late serialization cannot recreate them, and other start times survive");
        }
        finally { mockField.SetValue(null, previousMock); }
    }
}
