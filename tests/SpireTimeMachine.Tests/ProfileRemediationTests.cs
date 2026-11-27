using SpireTimeMachine.Core;
using SpireTimeMachine.Core.Models;

namespace SpireTimeMachine.Tests;

internal static partial class Program
{
    private static void TestProfileRemediation(string patchesDir)
    {
        const string known = "CARD.LULLABY";
        const string version = "0.113.0";
        const string other = "CARD.FLORESCENCE";
        const string future = "CARD.FUTURE_CONTENT";
        RollbackRegistry registry = LoadRealRegistry(patchesDir);
        bool compatible = false;
        string? disk = """
            {"selectedVersionByEntity":{"card.lullaby":"v0.113.0"},
             "savedPresets":{"Valid":{"CARD.LULLABY":"0.113.0"," ":"v1","bad":false},
                            "Broken":null,"Number":123," ":{},"01234567890123456789012345678901234567890":{}}}
            """;
        int writes = 0;
        var profiles = new ProfileManager(registry, () => disk, json => { writes++; disk = json; },
            isSnapshotHealthy: (id, _) => id != known || compatible);
        profiles.Load();
        Assert(profiles.SavedPresets.Count == 1 && profiles.SavedPresets["valid"].Count == 1, "Salvage valid presets and entries independently");
        Assert(profiles.SelectedVersions[known] == version && profiles.EffectiveFingerprint == "vanilla", "Retain the isolated raw preference");
        Assert(profiles.SetEntityVersion(known, version) == ProfileMutationStatus.InvalidInput, "Direct apply should reject failed snapshots");
        Assert(profiles.SetEntityVersion(known, "latest") == ProfileMutationStatus.Applied && !profiles.SelectedVersions.ContainsKey(known), "An isolated selection can return to latest");
        profiles.LoadSavedPreset("VALID", out _);
        Assert(profiles.GetActiveSnapshot(known) == null && profiles.SelectedVersions.ContainsKey(known), "Loading a preset may not enable an isolated snapshot");

        var remote = new Dictionary<string, string> { [known] = version, [other] = version, [future] = "0.200.0" };
        string code = ProfileShareCode.Encode(remote);
        Assert(profiles.CompareWithShareCode(code, out string checksum, out var diffs, out _)
            && checksum == ProfileShareCode.ComputeFingerprint(remote)
            && diffs.Any(d => d.EntityId == future && d.IsUnknownLocally)
            && diffs.Any(d => d.EntityId == known && d.IsIncompatibleLocally), "Compare every decoded entry before local filtering");
        Assert(profiles.ImportShareCode(code, out var imported, out _) == ProfileMutationStatus.Applied
            && imported.AppliedCount == 1 && imported.SkippedUnknown.SequenceEqual(new[] {future + "@0.200.0"})
            && imported.Isolated.SequenceEqual(new[] {known + "@" + version}), "Surface skipped and isolated selections");
        Assert(profiles.SelectedVersions.ContainsKey(known) && !profiles.EffectiveSelectedVersions.ContainsKey(known), "Bulk input keeps isolation");
        var unavailableVersion = new Dictionary<string, string> { [known] = "0.200.0" };
        Assert(profiles.CompareWithShareCode(ProfileShareCode.Encode(unavailableVersion), out _, out var unknownDiff, out _)
            && unknownDiff.Any(d => d.EntityId == known && d.IsUnknownLocally), "An unknown version of a known entity is still a difference");
        compatible = true;
        profiles.RebuildActiveSnapshots();
        Assert(profiles.GetActiveSnapshot(known) != null && profiles.EffectiveFingerprint == profiles.Fingerprint, "Re-enable the saved choice after compatibility is restored");

        int beforeOverride = writes;
        var bound = new Dictionary<string, string> { [known] = version };
        Assert(profiles.GetEffectiveFingerprint(bound) == ProfileShareCode.ComputeFingerprint(bound)
            && profiles.ActiveRollbackCount == 2, "Handshake projection must not switch the menu configuration");
        profiles.EnterRunOverride(bound);
        bound.Clear();
        Assert(profiles.EffectiveSelectedVersions.Count == 1 && profiles.GetActiveSnapshot(other) == null && profiles.SelectedVersions.ContainsKey(other), "Run binding owns a snapshot independent of caller and menu");
        Assert(profiles.ResetAllToLatest() == ProfileMutationStatus.BlockedByActiveRun, "Run overlay is read-only");
        Assert(ProfileShareCode.TryDecode(profiles.ExportShareCode(), out var sharedRun, out _) &&
            sharedRun.Count == 1 && sharedRun.ContainsKey(known), "Share the current run's rules while a saved run is bound");
        Assert(profiles.CompareWithShareCode(profiles.ExportShareCode(), out string boundChecksum, out var boundDiffs, out _)
            && boundDiffs.Count == 0 && boundChecksum == profiles.Fingerprint, "Compare against the same run represented by the exported code");
        profiles.ExitRunOverride();
        Assert(writes == beforeOverride && profiles.EffectiveSelectedVersions.Count == 2, "Leaving a run restores the menu without writing the bound rules");

        string rawBefore = profiles.Fingerprint;
        var tooMany = Enumerable.Range(0, ProfileShareCode.MaxEntries + 1).ToDictionary(i => "C." + i, _ => version);
        foreach (string bad in new[] {
            new string(' ', ProfileShareCode.MaxCodeLength + 1) + code,
            ProfileShareCode.Encode(tooMany),
            ProfileShareCode.Encode(new Dictionary<string,string>{{new string('A', ProfileShareCode.MaxEntityIdLength + 1),version}}),
            ProfileShareCode.Encode(new Dictionary<string,string>{{known,new string('x', ProfileShareCode.MaxVersionLength + 1)}}),
            ProfileShareCode.Encode(new Dictionary<string,string>{{known,new string('x', ProfileShareCode.MaxPayloadBytes + 1)}})
        })
            Assert(profiles.ImportShareCode(bad, out _) == ProfileMutationStatus.InvalidInput && profiles.Fingerprint == rawBefore, "Budget rejection must leave the active profile untouched");

        int notifications = 0;
        profiles.StorageErrorChanged += () => notifications++;
        profiles.ReportStorageError("disk full");
        profiles.ReportStorageError("disk full");
        Assert(profiles.LastStorageError == "disk full" && notifications == 1, "Report storage failure once");
        profiles.ReportStorageError(null);
        Assert(profiles.LastStorageError == null && notifications == 2, "Successful persistence clears the failure");
    }
}
