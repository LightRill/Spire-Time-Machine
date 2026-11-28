using System.Buffers.Text;
using System.IO.Compression;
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

        // Compact STM2 high-density share code verification (presets, preset+tweaks, worst-case random, manifest guard, STM1 compat)
        var allNerfs = registry.BuildPresetByDirections(ChangeDirection.PlayerNerf);
        string stm1Nerfs = ProfileShareCode.Encode(allNerfs);
        string stm2Nerfs = ProfileShareCode.Encode(allNerfs, registry);
        Assert(stm2Nerfs.StartsWith("STM2:", StringComparison.Ordinal) && stm2Nerfs.Length <= 20 && stm2Nerfs.Length * 10 < stm1Nerfs.Length,
            $"STM2 exact preset must be <= 20 chars (got STM2={stm2Nerfs.Length} vs STM1={stm1Nerfs.Length})");
        Assert(ProfileShareCode.TryDecode(stm2Nerfs, registry, out var decNerfs, out string? decErr) && decErr == null &&
               ProfileShareCode.ComputeFingerprint(decNerfs) == ProfileShareCode.ComputeFingerprint(allNerfs) &&
               decNerfs.Count == allNerfs.Count,
            $"STM2 preset round-trip failed: {decErr}");

        // Preset + 5 custom tweaks
        var tweaked = new Dictionary<string, string>(allNerfs, StringComparer.OrdinalIgnoreCase);
        var tweakTargets = registry.CanonicalTimelines.Take(5).ToArray();
        foreach (var tl in tweakTargets)
        {
            if (tweaked.ContainsKey(tl.EntityId)) tweaked.Remove(tl.EntityId);
            else tweaked[tl.EntityId] = tl.Snapshots[0].TargetVersion;
        }
        string stm2Tweaked = ProfileShareCode.Encode(tweaked, registry);
        Assert(stm2Tweaked.StartsWith("STM2:", StringComparison.Ordinal) && stm2Tweaked.Length <= 42,
            $"STM2 preset+5 tweaks must stay compact (got {stm2Tweaked.Length} chars)");
        Assert(ProfileShareCode.TryDecode(stm2Tweaked, registry, out var decTweaked, out _) &&
               ProfileShareCode.ComputeFingerprint(decTweaked) == ProfileShareCode.ComputeFingerprint(tweaked),
            "STM2 preset+tweaks round-trip failed");

        // Worst-case random ~50% selection across all 344 entities
        var rng = new Random(1337);
        var randomMix = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tl in registry.CanonicalTimelines)
        {
            int choice = rng.Next(tl.Snapshots.Count + 1);
            if (choice > 0) randomMix[tl.EntityId] = tl.Snapshots[choice - 1].TargetVersion;
        }
        string stm1Rand = ProfileShareCode.Encode(randomMix);
        string stm2Rand = ProfileShareCode.Encode(randomMix, registry);
        Assert(stm2Rand.StartsWith("STM2:", StringComparison.Ordinal) && stm2Rand.Length <= 96 && stm2Rand.Length * 8 < stm1Rand.Length,
            $"STM2 worst-case random mix must be <= 96 chars (got STM2={stm2Rand.Length} vs STM1={stm1Rand.Length})");
        Assert(ProfileShareCode.TryDecode(stm2Rand, registry, out var decRand, out _) &&
               decRand.Count == randomMix.Count &&
               ProfileShareCode.ComputeFingerprint(decRand) == ProfileShareCode.ComputeFingerprint(randomMix),
            "STM2 worst-case random mix round-trip failed");

        // Tamper detection on STM2
        byte[] checksumPacket = Base64Url.DecodeFromChars(stm2Rand.AsSpan(5));
        checksumPacket[4] ^= 1;
        string tamperedV2 = "STM2:" + Base64Url.EncodeToString(checksumPacket);
        Assert(!ProfileShareCode.TryDecode(tamperedV2, registry, out _, out string? checksumError) &&
            checksumError?.Contains("Checksum mismatch", StringComparison.Ordinal) == true, "STM2 must check its CRC");

        // Cross-manifest protection on STM2
        var altRegistry = new RollbackRegistry();
        altRegistry.LoadFromPatchFiles(registry.PatchFiles.SkipLast(1));
        Assert(!ProfileShareCode.TryDecode(stm2Nerfs, altRegistry, out _, out string? manErr) &&
               manErr != null && manErr.Contains("version or patch manifest", StringComparison.OrdinalIgnoreCase),
            $"STM2 decoded with mismatched manifest must fail clearly (err={manErr})");

        // A second registry used to replace the only reference to the original table in the implicit decoder.
        var reloaded = new RollbackRegistry();
        reloaded.LoadFromPatchFiles(registry.PatchFiles);
        Assert(reloaded.ShareCodeTableHash == registry.ShareCodeTableHash, "Fixture must register the same STM2 table twice");
        reloaded.LoadFromPatchFiles([]);
        Assert(ProfileShareCode.TryDecode(stm2Nerfs, out var afterReload, out _) &&
            afterReload.OrderBy(p => p.Key).SequenceEqual(allNerfs.OrderBy(p => p.Key)) &&
            !ProfileShareCode.TryDecode(stm2Nerfs, reloaded, out _, out _) &&
            ProfileShareCode.TryDecode(stm2Nerfs, registry, out _, out _),
            "Implicit decoding survives registry reload; explicit decoding requires that registry's current table");

        string firstChurnCode = string.Empty;
        var distinctHashes = new HashSet<uint> { registry.ShareCodeTableHash };
        for (int i = 0; i < 17; i++)
        {
            string entityId = $"CARD.CODEC_CHURN_{i}";
            reloaded.LoadFromPatchFiles([new PatchFile
            {
                PatchVersion = "1.1.0", PreviousVersion = "1.0.0",
                Entries = [new PatchEntry { EntityId = entityId }]
            }]);
            Assert(distinctHashes.Add(reloaded.ShareCodeTableHash), "Cache churn requires distinct tables");
            if (i == 0) firstChurnCode = ProfileShareCode.Encode(new Dictionary<string, string> { [entityId] = "1.0.0" }, reloaded);
        }
        Assert(!ProfileShareCode.TryDecode(firstChurnCode, out _, out _) &&
            ProfileShareCode.TryDecode(stm2Nerfs, out var afterEviction, out _) &&
            afterEviction.OrderBy(p => p.Key).SequenceEqual(allNerfs.OrderBy(p => p.Key)),
            "Evicted historical tables expire while a live registry's table remains available for implicit decoding");
        GC.KeepAlive(registry);

        // Unknown future entity falls back losslessly to STM1
        var withFuture = new Dictionary<string, string>(allNerfs, StringComparer.OrdinalIgnoreCase) { ["CARD.FUTURE_CARD"] = "0.200.0" };
        string fallbackCode = ProfileShareCode.Encode(withFuture, registry);
        Assert(fallbackCode.StartsWith("STM1:", StringComparison.Ordinal) &&
               ProfileShareCode.TryDecode(fallbackCode, registry, out var decFuture, out _) &&
               decFuture["CARD.FUTURE_CARD"] == "0.200.0",
            "Unknown entity must fall back cleanly to STM1");

        // ProfileManager.ExportShareCode produces STM2 and imports both STM2 & legacy STM1
        profiles.ApplySelection(allNerfs);
        string exported = profiles.ExportShareCode();
        Assert(exported.StartsWith("STM2:", StringComparison.Ordinal) && exported.Length <= 20,
            $"ProfileManager.ExportShareCode should emit compact STM2 (got {exported})");
        string otherManifest = ProfileShareCode.Encode(new Dictionary<string, string>(), altRegistry);
        string oversizedIdCode = ProfileShareCode.Encode(new Dictionary<string, string>
            { [new string('A', ProfileShareCode.MaxEntityIdLength + 1)] = version });
        foreach (var (input, expected) in new[] {
            (" ", ShareCodeErrorKind.Empty), (new string('A', ProfileShareCode.MaxCodeLength + 1), ShareCodeErrorKind.TooLong),
            ("unrecognized", ShareCodeErrorKind.InvalidFormat), (otherManifest, ShareCodeErrorKind.ManifestMismatch),
            (tamperedV2, ShareCodeErrorKind.ChecksumMismatch), (oversizedIdCode, ShareCodeErrorKind.BudgetExceeded),
            ("STM2:AA", ShareCodeErrorKind.MalformedPayload) })
        {
            string before = profiles.Fingerprint;
            Assert(!profiles.CompareWithShareCode(input, out _, out _, out var compareError, out var compareKind) &&
                profiles.ImportShareCode(input, out _, out var importError, out var importKind) == ProfileMutationStatus.InvalidInput &&
                compareKind == expected && importKind == expected && compareError == importError &&
                !string.IsNullOrEmpty(importError) && profiles.Fingerprint == before, $"Typed co-op diagnostic: {expected}");
        }
        profiles.EnterRunOverride(profiles.SelectedVersions);
        try
        {
            Assert(profiles.ImportShareCode(exported, out _, out var lockedReason, out var lockedKind) == ProfileMutationStatus.BlockedByActiveRun &&
                lockedKind == ShareCodeErrorKind.LockedInRun && !string.IsNullOrEmpty(lockedReason) &&
                profiles.CompareWithShareCode(exported, out _, out _, out var okReason, out var okKind) &&
                okKind == ShareCodeErrorKind.None && okReason == null, "Active runs lock imports and permit read-only comparison");
        }
        finally { profiles.ExitRunOverride(); }
        string legacyExport = profiles.ExportLegacyShareCode();
        Assert(legacyExport.StartsWith("STM1:", StringComparison.Ordinal) &&
            ProfileShareCode.TryDecode(legacyExport, out var legacySelection, out _) &&
            ProfileShareCode.TryDecode(exported, out var defaultSelection, out _) &&
            legacySelection.OrderBy(p => p.Key).SequenceEqual(defaultSelection.OrderBy(p => p.Key)) &&
            ProfileShareCode.ComputeFingerprint(legacySelection) == profiles.Fingerprint,
            "Legacy export is self-describing and shares the default export's exact selections and fingerprint");
        profiles.ResetAllToLatest();
        Assert(profiles.ImportShareCode(stm1Nerfs, out _) == ProfileMutationStatus.Applied && profiles.ActiveRollbackCount == allNerfs.Count,
            "Legacy STM1 import must remain 100% compatible");
        profiles.ResetAllToLatest();
        Assert(profiles.ImportShareCode(exported, out _) == ProfileMutationStatus.Applied && profiles.ActiveRollbackCount == allNerfs.Count,
            "Compact STM2 import must restore exact selection");
        TestStm2ProtocolBoundaries();
        Console.WriteLine($"       STM2 compactness verified: preset {stm1Nerfs.Length}->{stm2Nerfs.Length} chars, +5 tweaks {stm2Tweaked.Length} chars, random {randomMix.Count} items {stm1Rand.Length}->{stm2Rand.Length} chars.");
    }

    private static void TestStm2ProtocolBoundaries()
    {
        static void Reject(Action decode, string message)
        {
            try { decode(); }
            catch (InvalidDataException) { return; }
            catch (ShareCodeBudgetException) { return; }
            Assert(false, message);
        }

        ProfileShareCode.ValidateVarUIntGroup(0, 0);
        ProfileShareCode.ValidateVarUIntGroup(28, 15);
        Reject(() => ProfileShareCode.ValidateVarUIntGroup(28, 16), "A fifth group must fit the remaining four uint bits");
        Reject(() => ProfileShareCode.ValidateVarUIntGroup(28, 128), "A fifth group cannot continue");
        Reject(() => ProfileShareCode.ValidateVarUIntGroup(7, 0), "A redundant terminal zero group is noncanonical");
        Reject(() => ProfileShareCode.ValidateExtendedState(6), "A compact state cannot use the extension marker");
        Assert(ProfileShareCode.ValidateExtendedState(7) == 7, "Seven is the first extended state");

        // Read ordinary compressed data at and just above the configured output budget.
        byte[] document = new byte[4097];
        new Random(7141).NextBytes(document);
        using var compressed = new MemoryStream();
        using (var writer = new DeflateStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
            writer.Write(document);
        byte[] ReadAtLimit(int limit)
        {
            compressed.Position = 0;
            using var reader = new DeflateStream(compressed, CompressionMode.Decompress, leaveOpen: true);
            return ProfileShareCode.ReadBoundedPayload(reader, limit);
        }
        Assert(ReadAtLimit(document.Length).SequenceEqual(document), "Raw deflate allows output exactly at the budget");
        Reject(() => ReadAtLimit(document.Length - 1), "Raw deflate must stop before writing a byte beyond its output budget");

        // Seven snapshots per entity require three bits per state; 19 entities leave seven padding bits.
        var registry = new RollbackRegistry();
        registry.LoadFromPatchFiles(Enumerable.Range(1, 7).Select(v => new PatchFile
        {
            PatchVersion = $"1.0.{v}",
            PreviousVersion = $"1.0.{v - 1}",
            Entries = Enumerable.Range(0, 19).Select(i => new PatchEntry { EntityId = $"CARD.EXAMPLE_{i:D2}" }).ToList()
        }));
        var timelines = registry.CanonicalTimelines;
        var single = new Dictionary<string, string> { [timelines[0].EntityId] = timelines[0].Snapshots[6].TargetVersion };
        string sparseCode = ProfileShareCode.Encode(single, registry);
        byte[] sparse = Base64Url.DecodeFromChars(sparseCode.AsSpan(5));
        Assert(sparse.Length == 11 && sparse[8] == 0 && sparse[9] == 7 && sparse[10] == 7 &&
            ProfileShareCode.TryDecode(sparseCode, registry, out var sparseResult, out _) &&
            sparseResult.Count == 1 && sparseResult[single.Keys.Single()] == single.Values.Single(),
            "A sparse state of seven must round-trip using an extended state");

        var mixed = timelines.Select((t, i) => (t.EntityId, t.Snapshots[i % 7].TargetVersion))
            .ToDictionary(pair => pair.EntityId, pair => pair.TargetVersion);
        string denseCode = ProfileShareCode.Encode(mixed, registry);
        byte[] dense = Base64Url.DecodeFromChars(denseCode.AsSpan(5));
        Assert(dense[8] == 0x40 && ProfileShareCode.TryDecode(denseCode, registry, out var denseResult, out _) &&
            denseResult.OrderBy(p => p.Key).SequenceEqual(mixed.OrderBy(p => p.Key)),
            "Dense three-bit states crossing byte boundaries must restore the complete selection");

        int writes = 0;
        var profiles = new ProfileManager(registry, () => null, _ => writes++);
        Assert(profiles.ApplySelection(single) == ProfileMutationStatus.Applied, "Set up the active profile");
        string fingerprint = profiles.Fingerprint;
        int initialWrites = writes;
        void RejectImport(string code, string expectedReason)
        {
            Assert(profiles.ImportShareCode(code, out string? reason) == ProfileMutationStatus.InvalidInput &&
                reason?.Contains(expectedReason, StringComparison.OrdinalIgnoreCase) == true &&
                profiles.Fingerprint == fingerprint && writes == initialWrites,
                $"Rejected STM2 import ({expectedReason}) must leave the profile and storage untouched");
        }
        RejectImport("STM2:" + Base64Url.EncodeToString(dense.AsSpan(0, 8)), "truncated header");
        dense[^1] |= 0x80;
        RejectImport("STM2:" + Base64Url.EncodeToString(dense), "padding");
    }
}
