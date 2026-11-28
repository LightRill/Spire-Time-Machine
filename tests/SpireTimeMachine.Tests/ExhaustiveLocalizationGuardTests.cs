using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SpireTimeMachine.Core;
using SpireTimeMachine.Core.Models;
using SpireTimeMachine.Engine;
using SpireTimeMachine.Engine.LegacyModels;

namespace SpireTimeMachine.Tests;

internal static partial class Program
{
    private static readonly string[] GuardLanguages = ["zhs", "eng"];
    private static readonly string[] BalancedBbCodeTags = ["gold", "blue", "red", "green", "purple"];

    private static void TestExhaustiveLocalizationGuard(string repoRoot, string patchesDir)
    {
        RollbackRegistry registry = LoadRealRegistry(patchesDir);
        string archiveRoot = Path.Combine(repoRoot, ".tools", "archive");
        Assert(Directory.Exists(archiveRoot), $"Required localization archive is missing: {archiveRoot}");
        string ArchiveDirectory(string target) => Path.Combine(archiveRoot, target == "0.113.0" ? "v0.113.1" : "v" + target);

        foreach (var patch in registry.PatchFiles)
            Assert(Directory.Exists(ArchiveDirectory(patch.PreviousVersion)), $"Missing archive for {patch.PreviousVersion}: {ArchiveDirectory(patch.PreviousVersion)}");

        string? livePck = new[] {
            Path.Combine(archiveRoot, "v0.114.0", "SlayTheSpire2.pck"),
            Path.Combine(Environment.GetEnvironmentVariable("Sts2GameDir") ?? @"D:\Steam\steamapps\common\Slay the Spire 2", "SlayTheSpire2.pck")
        }.FirstOrDefault(File.Exists);
        Assert(livePck != null, "Missing live v0.114.0 localization PCK for archive comparisons.");

        var live = new Dictionary<(string Lang, string Table), Dictionary<string, string>>();
        var archived = new Dictionary<(string Version, string Lang, string Table), Dictionary<string, string>>();
        Dictionary<string, string> Live(string lang, string table)
        {
            if (!live.TryGetValue((lang, table), out var values))
                live[(lang, table)] = values = ReadJsonFromGodotPck(livePck!, $"localization/{lang}/{table}.json");
            return values;
        }
        Dictionary<string, string> Archive(string target, string lang, string table)
        {
            if (!archived.TryGetValue((target, lang, table), out var values))
            {
                string path = Path.Combine(ArchiveDirectory(target), "localization", lang, table + ".json");
                Assert(File.Exists(path), $"Missing historical localization: {path}");
                values = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path))
                    ?? throw new InvalidDataException($"Empty historical localization: {path}");
                archived[(target, lang, table)] = values;
            }
            return values;
        }

        var errors = new List<string>();
        var approvedMoveKeys = new List<string>();
        var checkedTables = new Dictionary<string, int>(StringComparer.Ordinal);
        int total = registry.PatchFiles.SelectMany(p => p.Entries)
            .Sum(e => e.RollbackTo.LocOverrides?.Values.Sum(m => m.Count) ?? 0);
        foreach (var patch in registry.PatchFiles)
        foreach (var entry in patch.Entries)
        {
            var loc = entry.RollbackTo.LocOverrides;
            if (loc == null) continue;
            string target = patch.PreviousVersion;
            string context = $"{entry.EntityId}@{target}";
            if (!GuardLanguages.All(loc.ContainsKey) || !loc["zhs"].Keys.ToHashSet(StringComparer.Ordinal).SetEquals(loc["eng"].Keys))
                errors.Add($"{context}: expected identical zhs and eng override keys");

            foreach (var (lang, map) in loc)
            foreach (var (rawKey, value) in map)
            {
                int slash = rawKey.IndexOf('/');
                string table = slash < 0 ? entry.EntityKind switch {
                    EntityKind.Card => "cards", EntityKind.Relic => "relics", EntityKind.Monster => "monsters",
                    EntityKind.Power => "powers", EntityKind.Potion => "potions", EntityKind.Event => "events",
                    EntityKind.Ancient => entry.EntityId.StartsWith("RELIC.", StringComparison.Ordinal) ? "relics" : "ancients",
                    _ => throw new InvalidDataException($"Unknown localization table for {context}")
                } : rawKey[..slash];
                string key = rawKey[(slash + 1)..];
                string label = $"{context} {lang}/{table}/{key}";
                ValidateOverrideTemplate(value, label, errors);
                var liveTable = Live(lang, table);
                var oldTable = Archive(target, lang, table);
                if (!liveTable.ContainsKey(key) && !oldTable.ContainsKey(key))
                {
                    // Plan §3.4 supplies both translations. The original state machines contain
                    // SMASH_MOVE, but neither archive ships this bestiary title.
                    if (entry.EntityId == "MONSTER.SKULKING_COLONY" && target is "0.99.1" or "0.103.2" &&
                        table == "monsters" && key == "SKULKING_COLONY.moves.SMASH.title" &&
                        (lang, value) is ("eng", "Smash") or ("zhs", "重击"))
                        approvedMoveKeys.Add(label);
                    else
                        errors.Add($"{label}: key absent from both live and target {lang} resources");
                }
                checkedTables[table] = checkedTables.GetValueOrDefault(table) + 1;
            }
        }

        int checkedKeys = checkedTables.Values.Sum();
        int skipped = total - checkedKeys;
        Assert(total > 0 && skipped == 0, $"Checked {checkedKeys} of {total} manifest strings");

        var checkedRelics = new HashSet<(string Entity, string Target)>();
        int relicTexts = 0;
        foreach (var patch in registry.PatchFiles)
        foreach (var entry in patch.Entries.Where(e => e.EntityId.StartsWith("RELIC.", StringComparison.Ordinal) && !e.RollbackTo.DisableEntity))
        {
            string target = patch.PreviousVersion;
            var loc = entry.RollbackTo.LocOverrides;
            string key = entry.EntityId["RELIC.".Length..] + ".eventDescription";
            string qualified = "relics/" + key;
            bool changed = GuardLanguages.Any(lang => Archive(target, lang, "relics").GetValueOrDefault(key) != Live(lang, "relics").GetValueOrDefault(key));
            bool specified = loc?.Values.Any(m => m.ContainsKey(qualified) || m.ContainsKey(key)) == true;
            if (!changed && !specified) continue;

            checkedRelics.Add((entry.EntityId, target));
            foreach (string lang in GuardLanguages)
            {
                var map = loc?.GetValueOrDefault(lang);
                string? text = map?.GetValueOrDefault(qualified) ?? map?.GetValueOrDefault(key);
                string? original = Archive(target, lang, "relics").GetValueOrDefault(key);
                if (original == null || text != original)
                    errors.Add($"{entry.EntityId}@{target} {lang}/{qualified}: expected archive '{original ?? "<missing>"}', got '{text ?? "<missing>"}'");
                relicTexts++;
            }
        }
        (string, string)[] requiredRelics = [
            ("RELIC.FRAGRANT_MUSHROOM", "0.99.1"), ("RELIC.PRECARIOUS_SHEARS", "0.99.1"), ("RELIC.SCROLL_BOXES", "0.103.2"),
            ("RELIC.BEAUTIFUL_BRACELET", "0.107.1"), ("RELIC.DISTINGUISHED_CAPE", "0.107.1"), ("RELIC.SERE_TALON", "0.107.1")
        ];
        foreach (var required in requiredRelics)
            if (!checkedRelics.Contains(required)) errors.Add($"Missing relic eventDescription comparison for {required}");

        int cardPowerChecks = 0;
        int trackingEquivalents = 0;
        string[] cardPowers = ["HONING", "KI_VERSE", "VIOLENT_CHORD", "SONG_PATH", "ARCHERY", "EXPLOSIVE_ARROWS",
            "PHANTOM_BLADES", "SPEEDSTER", "DEMON_FORM", "TRACKING", "JUGGERNAUT"];
        foreach (string id in cardPowers)
        foreach (var snap in registry.GetTimeline("CARD." + id)!.Snapshots)
        foreach (string lang in GuardLanguages)
        foreach (string suffix in new[] { "description", "smartDescription" })
        {
            string key = id + "_POWER." + suffix;
            string expected = Archive(snap.TargetVersion, lang, "powers")[key];
            if (id == "TRACKING" && snap.TargetVersion == "0.107.1")
            {
                // Plan §3.1: the archive's 2x damage is restored as a +100% native power.
                string percent = suffix == "description" ? "100%" : "{Amount}%";
                expected = lang == "eng"
                    ? $"[gold]Weak[/gold] enemies take [blue]{percent}[/blue] more damage from your Attacks."
                    : $"[gold]虚弱[/gold]的敌人从你的攻击牌中额外受到[blue]{percent}[/blue]伤害。";
                trackingEquivalents++;
            }
            string? effective = snap.Entry.RollbackTo.LocOverrides?.GetValueOrDefault(lang)?.GetValueOrDefault("powers/" + key)
                ?? Live(lang, "powers").GetValueOrDefault(key);
            if (effective != expected) errors.Add($"{snap.EntityId}@{snap.TargetVersion} {lang}/{key}: expected '{expected}', got '{effective}'");
            cardPowerChecks++;
        }
        Assert(cardPowerChecks >= 48, $"Expected 12 historical card snapshots across both languages and both descriptions, got {cardPowerChecks}");

        // These three registered names use normalized current engine keys, while the archived
        // bestiary retained the _MOVE suffix. Check the real registration against its source text.
        LegacyDoormakerAssets.EnsureLocalizationRegistered();
        int moveTitles = 0;
        foreach (string lang in GuardLanguages)
        {
            foreach (string move in new[] { "HUNGER", "SCRUTINY", "GRASP" })
            {
                string key = $"STM_LEGACY_DOORMAKER_V1032.moves.{move}.title";
                string expected = Archive("0.103.2", lang, "monsters")[$"DOORMAKER.moves.{move}_MOVE.title"];
                if (LocOverlayPatcher.ResolveCustomOrDynamic("monsters", key, lang) != expected)
                    errors.Add($"MONSTER.DOORMAKER@0.103.2 {lang}/{key}: expected '{expected}'");
                moveTitles++;
            }
            foreach (string target in new[] { "0.99.1", "0.103.2" })
            {
                var snap = registry.GetTimeline("MONSTER.SKULKING_COLONY")?.FindByTargetVersion(target);
                string? actual = snap?.Entry.RollbackTo.LocOverrides?.GetValueOrDefault(lang)?.GetValueOrDefault("monsters/SKULKING_COLONY.moves.SMASH.title");
                if (actual != (lang == "eng" ? "Smash" : "重击")) errors.Add($"MONSTER.SKULKING_COLONY@{target} {lang}: incorrect or missing SMASH title");
                moveTitles++;
            }
        }

        Assert(errors.Count == 0, $"Localization guard found {errors.Count} issue(s):\n" + string.Join("\n", errors));
        Console.WriteLine($"       Checked {checkedKeys}/{total} manifest key targets independently by language, skipped {skipped}. " +
            $"{checkedTables.Count} referenced tables: " + string.Join(", ", checkedTables.OrderBy(p => p.Key).Select(p => $"{p.Key}={p.Value}")));
        Console.WriteLine($"       Read {live.Count} live and {archived.Count} historical language tables; verified {relicTexts} relic eventDescriptions " +
            $"({checkedRelics.Count} snapshots, verbatim), {cardPowerChecks} historical power descriptions, {moveTitles} historical move titles.");
        Console.WriteLine($"       Approved deviations: {trackingEquivalents} Tracking descriptions (plan §3.1, 2x = +100%); " +
            $"{approvedMoveKeys.Count} Skulking Colony title keys (plan §3.4, SMASH_MOVE): {string.Join(", ", approvedMoveKeys.Order())}.");
    }

    private static void ValidateOverrideTemplate(string text, string label, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            errors.Add($"{label}: empty override");
            return;
        }
        int depth = 0;
        foreach (char ch in text)
        {
            if (ch == '{') depth++;
            if (ch == '}') depth--;
            if (depth < 0) break;
        }
        if (depth != 0) errors.Add($"{label}: unbalanced SmartFormat braces in '{text}'");
        // Some plural/choose branches close the same outer color tag independently.
        if (text.Contains('|')) return;
        foreach (string tag in BalancedBbCodeTags)
            if (Regex.Matches(text, $@"\[{tag}\]").Count != Regex.Matches(text, $@"\[/{tag}\]").Count)
                errors.Add($"{label}: unbalanced [{tag}] tags in '{text}'");
    }

    private static Dictionary<string, string> ReadJsonFromGodotPck(string pckPath, string targetNormPath)
    {
        using var fs = File.OpenRead(pckPath);
        using var br = new BinaryReader(fs, Encoding.UTF8, leaveOpen: true);
        byte[] magic = br.ReadBytes(4);
        Assert(Encoding.ASCII.GetString(magic) == "GDPC", $"Not a valid Godot PCK: {pckPath}");
        uint packVersion = br.ReadUInt32();
        _ = br.ReadUInt32(); // major
        _ = br.ReadUInt32(); // minor
        _ = br.ReadUInt32(); // patch
        _ = br.ReadUInt32(); // flags
        ulong filesBase = br.ReadUInt64();

        if (packVersion == 3)
        {
            ulong dirOffset = br.ReadUInt64();
            fs.Seek((long)dirOffset, SeekOrigin.Begin);
        }
        else
        {
            fs.Seek(64, SeekOrigin.Current);
        }

        uint fileCount = br.ReadUInt32();
        for (uint i = 0; i < fileCount; i++)
        {
            uint pathLen = br.ReadUInt32();
            string rawPath = Encoding.UTF8.GetString(br.ReadBytes((int)pathLen)).TrimEnd('\0');
            ulong offset = br.ReadUInt64();
            ulong size = br.ReadUInt64();
            fs.Seek(20, SeekOrigin.Current); // 16-byte md5 + 4-byte flags

            string norm = rawPath.StartsWith("res://", StringComparison.Ordinal) ? rawPath[6..] : rawPath;
            if (string.Equals(norm, targetNormPath, StringComparison.Ordinal))
            {
                fs.Seek((long)(filesBase + offset), SeekOrigin.Begin);
                string json = Encoding.UTF8.GetString(br.ReadBytes((int)size));
                return JsonSerializer.Deserialize<Dictionary<string, string>>(json)
                    ?? throw new InvalidDataException($"Empty live localization: {targetNormPath}");
            }
        }

        throw new InvalidDataException($"Missing live localization in {pckPath}: {targetNormPath}");
    }
}
