using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace SpireTimeMachine.Tests;

internal static partial class Program
{
    private static void TestPackagingMandatoryVerifyAndFailFast(string repoRoot)
    {
        string root = Directory.CreateTempSubdirectory("stm-packaging-").FullName;
        try
        {
            string project = Path.Combine(root, "src", "SpireTimeMachine");
            string resources = Path.Combine(project, "SpireTimeMachine");
            string scripts = Path.Combine(root, "scripts");
            string buildScript = Path.Combine(scripts, "build-and-deploy.ps1");
            string game = Path.Combine(root, "alternate game");
            Directory.CreateDirectory(project);
            Directory.CreateDirectory(scripts);
            foreach (string name in new[] { "pack-pck.gd", "verify-pck.gd", "pck-files.txt", "build-and-deploy.ps1", "publish-bundle.ps1", "archive-depot.ps1", "extract-pck-loc.py" })
                File.Copy(Path.Combine(repoRoot, "scripts", name), Path.Combine(scripts, name));
            File.Copy(Path.Combine(repoRoot, "Directory.Build.props"), Path.Combine(root, "Directory.Build.props"));
            File.Copy(Path.Combine(repoRoot, "global.json"), Path.Combine(root, "global.json"));
            File.WriteAllText(Path.Combine(root, "nuget.config"), "<configuration><packageSources><clear /></packageSources></configuration>");
            File.WriteAllText(Path.Combine(project, "project.godot"), "config_version=5\n[application]\nconfig/name=\"PackagingTests\"\n");
            string fixtureProject = Path.Combine(project, "SpireTimeMachine.csproj");
            File.WriteAllText(fixtureProject, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net9.0</TargetFramework></PropertyGroup></Project>");
            string realProject = Path.Combine(repoRoot, "src", "SpireTimeMachine", "SpireTimeMachine.csproj");
            var evaluated = RunPackagingTool(repoRoot, "dotnet", "msbuild", realProject, "-nologo", "-getProperty:PortableGodotExe");
            Assert(evaluated.Code == 0, evaluated.Output);
            string godot = evaluated.Output.Trim();
            Assert(File.Exists(godot), $"Missing configured Godot: {godot}");
            new XDocument(new XElement("Project", new XElement("PropertyGroup",
                new XElement("Sts2GameDir", game), new XElement("PortableGodotExe", godot)))).Save(Path.Combine(root, "Directory.Build.user.props"));
            var derived = RunPackagingTool(root, "dotnet", "msbuild", fixtureProject, "-nologo", "-getProperty:Sts2DataDir,Sts2ModsDir");
            Assert(derived.Code == 0, derived.Output);
            using (var values = JsonDocument.Parse(derived.Output))
            {
                var props = values.RootElement.GetProperty("Properties");
                Assert(props.GetProperty("Sts2DataDir").GetString() == Path.Combine(game, "data_sts2_windows_x86_64"), "Game override did not derive the data path.");
                Assert(props.GetProperty("Sts2ModsDir").GetString() == Path.Combine(game, "mods"), "Game override did not derive the mod path.");
            }
            var manifest = Path.Combine(project, "mod_manifest.json");
            File.Copy(Path.Combine(Path.GetDirectoryName(realProject)!, "mod_manifest.json"), manifest);
            using (var json = JsonDocument.Parse(File.ReadAllText(manifest)))
                Assert(json.RootElement.GetProperty("version").GetString() == ModEntry.ModVersion, "Runtime version and deployment manifest disagree.");

            string? informationalVersion = typeof(ModEntry).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            Assert(informationalVersion == ModEntry.ModVersion, "Built DLL must identify the same release as the deployment manifest.");

            var inventory = File.ReadAllLines(Path.Combine(scripts, "pck-files.txt"));
            Assert(inventory.Length == 24 && inventory.Distinct(StringComparer.Ordinal).Count() == 24,
                $"Expected exactly 24 distinct PCK resource paths; found {inventory.Length} rows.");
            foreach (string power in new[] { "blade_of_ink_power", "drum_of_battle_power", "outbreak_power" })
                Assert(inventory.Contains($"assets/legacy/powers/{power}.png"), $"Missing historical power icon in PCK inventory: {power}");
            void ExpectPackError(string expected) {
                var run = RunPackagingTool(root, godot, "--headless", "--log-file", Path.Combine(root, "pack.log"), "--path",
                    project, "--script", Path.Combine(scripts, "pack-pck.gd"), "--", Path.Combine(root, "negative.pck"));
                Assert(run.Code != 0 && run.Output.Contains(expected), $"Expected packing failure '{expected}': {run.Output}");
            }
            ExpectPackError("Unable to enumerate");
            Directory.CreateDirectory(resources);
            ExpectPackError("Unable to enumerate");
            foreach (string name in inventory)
            {
                string target = Path.Combine(resources, name);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(Path.Combine(Path.GetDirectoryName(realProject)!, "SpireTimeMachine", name), target);
            }
            string image = Path.Combine(resources, inventory.First(p => p.EndsWith(".png", StringComparison.Ordinal)));
            byte[] validImage = File.ReadAllBytes(image);
            File.Delete(image);
            ExpectPackError("Expected");

            string dist = Path.Combine(root, "dist", "SpireTimeMachine");
            string deployed = Path.Combine(game, "mods", "SpireTimeMachine");
            string releaseZip = Path.Combine(root, "dist", $"SpireTimeMachine-v{ModEntry.ModVersion}.zip");
            string[] names = ["SpireTimeMachine.dll", "SpireTimeMachine.pck", "mod_manifest.json"];
            foreach (string directory in new[] { dist, deployed })
            {
                Directory.CreateDirectory(directory);
                foreach (string name in names) File.WriteAllText(Path.Combine(directory, name), name);
            }
            File.WriteAllText(releaseZip, "previous archive");
            File.WriteAllText(image, "Invalid PNG");
            var rejected = RunPackagingTool(root, "powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", buildScript);
            Assert(rejected.Code != 0 && rejected.Output.Contains("PCK verification failed"), rejected.Output);
            foreach (string directory in new[] { dist, deployed })
            foreach (string name in names)
                Assert(File.ReadAllText(Path.Combine(directory, name)) == name, "Failed verification replaced " + Path.Combine(directory, name));
            Assert(File.ReadAllText(releaseZip) == "previous archive", "Failed PCK verification replaced the release archive.");

            File.WriteAllBytes(image, validImage);
            var published = RunPackagingTool(root, "powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", buildScript);
            Assert(published.Code == 0 && published.Output.Contains("PCK_VERIFY_OK 24/24"), published.Output);
            VerifyReleaseCopies(dist, deployed, releaseZip, names);
            TestInterruptedPublication(root, project, resources, buildScript, dist, deployed, releaseZip, names);
            TestArchiveValidation(root, repoRoot, godot, scripts, Path.Combine(dist, "SpireTimeMachine.dll"));
        }
        finally { Directory.Delete(root, true); }
    }

    private static string FileSha256(string path)
    {
        using var data = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(data));
    }

    private static string VerifyBundleRecord(string directory, string state, IReadOnlyDictionary<string, string> expected)
    {
        string name = state == "committed" ? "bundle_receipt.json" : ".bundle-tx.json";
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, name)));
        var record = document.RootElement;
        Assert(record.GetProperty("schema").GetInt32() == 1 && record.GetProperty("version").GetString() == ModEntry.ModVersion &&
            record.GetProperty("state").GetString() == state, $"Wrong transaction metadata in {directory}/{name}");
        string generation = record.GetProperty("generation").GetString()!;
        Assert(Guid.TryParseExact(generation, "N", out _), $"Invalid generation in {directory}/{name}: {generation}");
        var hashes = record.GetProperty("sha256");
        Assert(hashes.EnumerateObject().Count() == expected.Count, $"Unexpected file count in {directory}/{name}");
        foreach (var (file, hash) in expected)
            Assert(string.Equals(hashes.GetProperty(file).GetString(), hash, StringComparison.OrdinalIgnoreCase),
                $"SHA-256 mismatch for {file} in {directory}/{name}");
        return generation;
    }

    private static void VerifyReleaseCopies(string dist, string deployed, string releaseZip, string[] names)
    {
        var expected = names.ToDictionary(name => name, name => FileSha256(Path.Combine(dist, name)));
        using var zip = ZipFile.OpenRead(releaseZip);
        var entries = zip.Entries.Select(e => e.FullName).ToArray();
        Assert(entries.Length == names.Length && entries.ToHashSet(StringComparer.Ordinal)
            .SetEquals(names.Select(n => "SpireTimeMachine/" + n)), "Unexpected release ZIP members: " + string.Join(", ", entries));
        foreach (var (file, hash) in expected)
        {
            using var bytes = zip.GetEntry("SpireTimeMachine/" + file)!.Open();
            Assert(Convert.ToHexString(SHA256.HashData(bytes)) == hash && FileSha256(Path.Combine(deployed, file)) == hash,
                $"ZIP, verified dist and installation must share the SHA-256 of {file}.");
        }
        foreach (string directory in new[] { dist, deployed })
        {
            VerifyBundleRecord(directory, "committed", expected);
            Assert(Directory.EnumerateFileSystemEntries(directory).Select(Path.GetFileName).ToHashSet(StringComparer.Ordinal)
                .SetEquals(names.Append("bundle_receipt.json")), "Transaction artifacts left in " + directory);
        }
    }

    private static void TestInterruptedPublication(string root, string project, string resources, string buildScript, string dist,
        string deployed, string releaseZip, string[] names)
    {
        var previous = names.ToDictionary(n => n, n => FileSha256(Path.Combine(deployed, n)));
        string previousGeneration = VerifyBundleRecord(deployed, "committed", previous);
        string previousBundle = Directory.CreateDirectory(Path.Combine(root, "first verified bundle")).FullName;
        foreach (string name in names) File.Copy(Path.Combine(dist, name), Path.Combine(previousBundle, name));

        // Make each file in the next verified release distinct, including the packed JSON resource.
        File.WriteAllText(Path.Combine(project, "SecondGeneration.cs"), "public class SecondGeneration {}");
        File.AppendAllText(Path.Combine(resources, "localization", "eng", "main_menu_ui.json"), Environment.NewLine);
        File.AppendAllText(Path.Combine(project, "mod_manifest.json"), Environment.NewLine);
        string helper = Path.Combine(root, "run-transaction.ps1");
        File.WriteAllText(helper, """
            param([string]$Action, [string]$Destination, [string]$Source, [string]$Version)
            $ErrorActionPreference = 'Stop'
            . (Join-Path $PSScriptRoot 'scripts/publish-bundle.ps1')
            if ($Action -eq 'restore') {
                Restore-BundleTransaction -Destination $Destination
            } else {
                $files = [ordered]@{}
                foreach ($name in @('SpireTimeMachine.dll', 'SpireTimeMachine.pck', 'mod_manifest.json')) {
                    $files[$name] = Join-Path $Source $name
                }
                Publish-Bundle -Destination $Destination -Sources $files -Version $Version
            }
            """);
        (int Code, string Output) Transaction(string action, string destination, string source) =>
            RunPackagingTool(root, "powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", helper,
                action, destination, source, ModEntry.ModVersion);
        Dictionary<string, string> next;
        string generation;
        string journal = Path.Combine(deployed, ".bundle-tx.json");
        using (File.Open(Path.Combine(deployed, "SpireTimeMachine.pck"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var interrupted = RunPackagingTool(root, "powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", buildScript);
            Assert(interrupted.Code != 0 && interrupted.Output.Contains("PCK_VERIFY_OK 24/24"), interrupted.Output);
            next = names.ToDictionary(n => n, n => FileSha256(Path.Combine(dist, n)));
            Assert(names.All(n => next[n] != previous[n]), "Fixture must distinguish all three release files.");
            generation = VerifyBundleRecord(deployed, "pending", next);
            Assert(VerifyBundleRecord(deployed, "committed", previous) == previousGeneration && generation != previousGeneration,
                "An interrupted publication must retain its previous committed receipt.");
            Assert(FileSha256(Path.Combine(deployed, names[0])) == next[names[0]] &&
                names.Skip(1).All(n => FileSha256(Path.Combine(deployed, n)) == previous[n]), "The file lock must interrupt after the first replacement.");
            foreach (string name in names)
                Assert(FileSha256(Path.Combine(deployed, ".stm-bundle-" + generation, name)) == next[name], "Missing verified recovery source: " + name);
            var blocked = Transaction("restore", deployed, dist);
            Assert(blocked.Code != 0 && VerifyBundleRecord(deployed, "pending", next) == generation,
                "Retrying before unlock must preserve the same pending generation. " + blocked.Output);
        }
        var malformed = JsonNode.Parse(File.ReadAllText(journal))!.AsObject();
        string other = Directory.CreateDirectory(Path.Combine(root, "unrelated directory")).FullName;
        string sentinel = Path.Combine(other, "sentinel");
        File.WriteAllText(sentinel, "preserve");
        string damaged = Directory.CreateDirectory(Path.Combine(root, "malformed bundle")).FullName;
        malformed["generation"] = "x/../../unrelated directory";
        File.WriteAllText(Path.Combine(damaged, ".bundle-tx.json"), malformed.ToJsonString());
        var refused = Transaction("restore", damaged, dist);
        Assert(refused.Code != 0 && File.ReadAllText(sentinel) == "preserve", "Unsafe recovery path was accepted.");
        // Startup must repair the last verified generation even if the incoming release is rejected.
        string incomingManifest = Path.Combine(project, "mod_manifest.json");
        byte[] goodManifest = File.ReadAllBytes(incomingManifest);
        File.WriteAllText(incomingManifest, """{"version":"0.0.0"}""");
        var recovered = RunPackagingTool(root, "powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", buildScript);
        Assert(recovered.Code != 0 && recovered.Output.Contains("differs from MSBuild") &&
            VerifyBundleRecord(deployed, "committed", next) == generation, recovered.Output);
        File.WriteAllBytes(incomingManifest, goodManifest);
        Assert(!File.Exists(journal) && names.All(n => FileSha256(Path.Combine(deployed, n)) == next[n]),
            "Recovery must complete and remove the pending transaction.");

        // A new publisher arriving after a failed one must consume the pending operation before its own commit.
        string retryGeneration;
        using (File.Open(Path.Combine(deployed, "SpireTimeMachine.pck"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var interrupted = Transaction("publish", deployed, previousBundle);
            Assert(interrupted.Code != 0, interrupted.Output);
            retryGeneration = VerifyBundleRecord(deployed, "pending", previous);
            Assert(retryGeneration != generation, "A new generation must have a distinct transaction ID.");
        }
        string stagedManifest = Path.Combine(deployed, ".stm-bundle-" + retryGeneration, "mod_manifest.json");
        File.AppendAllText(stagedManifest, "damaged snapshot");
        var badSnapshot = Transaction("publish", deployed, dist);
        Assert(badSnapshot.Code != 0 && VerifyBundleRecord(deployed, "pending", previous) == retryGeneration &&
            VerifyBundleRecord(deployed, "committed", next) == generation,
            "A later publisher discarded a pending generation with damaged recovery data. " + badSnapshot.Output);
        File.Copy(Path.Combine(previousBundle, "mod_manifest.json"), stagedManifest, overwrite: true);
        var republished = Transaction("publish", deployed, dist);
        Assert(republished.Code == 0 && !File.Exists(journal) && names.All(n => FileSha256(Path.Combine(deployed, n)) == next[n]),
            republished.Output);
        VerifyBundleRecord(deployed, "committed", next);
        VerifyReleaseCopies(dist, deployed, releaseZip, names);
        Console.WriteLine("       Verified PCK 24/24, 3 ZIP members, matching distribution/install SHA-256 and transaction receipts; recovered interrupted publication and rejected unsafe recovery path.");
    }

    private static void TestArchiveValidation(string root, string repoRoot, string godot, string scripts, string assembly)
    {
        string depot = Path.Combine(root, "depot");
        string archive = Path.Combine(root, "archive");
        string data = Directory.CreateDirectory(Path.Combine(depot, "data_sts2_windows_x86_64")).FullName;
        string previous = Directory.CreateDirectory(Path.Combine(archive, "v0.1.0")).FullName;
        File.WriteAllText(Path.Combine(previous, "sentinel"), "previous");
        File.WriteAllText(Path.Combine(depot, "release_info.json"), """{"version":"beta"}""");
        File.WriteAllText(Path.Combine(depot, "SlayTheSpire2.pck"), "placeholder");
        File.WriteAllText(Path.Combine(data, "sts2.dll"), "placeholder");
        var args = new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(scripts, "archive-depot.ps1"), "-DepotDir", depot, "-ArchiveRoot", archive };
        var invalid = RunPackagingTool(root, "powershell.exe", args);
        Assert(invalid.Code != 0 && invalid.Output.Contains("Invalid version"), invalid.Output);
        var clean = RunPackagingTool(root, "powershell.exe", [..args, "-CleanDepot"]);
        Assert(clean.Code != 0 && clean.Output.Contains("CleanDepot requires"), clean.Output);
        File.WriteAllText(Path.Combine(depot, "release_info.json"), """{"version":"v0.1.0"}""");
        var incomplete = RunPackagingTool(root, "powershell.exe", args);
        Assert(incomplete.Code != 0 && File.ReadAllText(Path.Combine(previous, "sentinel")) == "previous", "Incomplete staging replaced previous archive.");
        Assert(Directory.GetFileSystemEntries(archive).Length == 1 && File.Exists(Path.Combine(depot, "SlayTheSpire2.pck")), "Archive staging or cleanup touched input or leaked files.");

        // Build a small, genuine PCK and forward to the repository's installed ILSpy.
        string decompiler = Directory.CreateDirectory(Path.Combine(root, ".tools", "ilspycmd")).FullName;
        string actualDecompiler = Path.Combine(repoRoot, ".tools", "ilspycmd", "ilspycmd.cmd");
        File.WriteAllText(Path.Combine(decompiler, "ilspycmd.cmd"), $"@call \"{actualDecompiler}\" %*\r\n@exit /b %ERRORLEVEL%\r\n");
        File.Copy(assembly, Path.Combine(data, "sts2.dll"), true);
        string packScript = Path.Combine(root, "depot-fixture.gd");
        File.WriteAllText(Path.Combine(root, "cards.json"), """{"CARD.title":"test"}""");
        File.WriteAllText(packScript, """
            extends SceneTree
            func _init() -> void:
                var pack := PCKPacker.new()
                if pack.pck_start(OS.get_cmdline_user_args()[0]) != OK:
                    quit(1)
                    return
                for lang in ["eng", "zhs"]:
                    if pack.add_file("res://localization/" + lang + "/cards.json", "res://cards.json") != OK:
                        quit(2)
                        return
                quit(pack.flush())
            """);
        var made = RunPackagingTool(root, godot, "--headless", "--log-file", Path.Combine(root, "depot-pack.log"),
            "--path", root, "--script", packScript, "--", Path.Combine(depot, "SlayTheSpire2.pck"));
        Assert(made.Code == 0, made.Output);
        string downloadRoot = Directory.CreateDirectory(Path.Combine(root, ".tools", "depotdownloader")).FullName;
        string marked = Path.Combine(downloadRoot, "staging-" + Guid.NewGuid().ToString("N"));
        Directory.Move(depot, marked);
        File.WriteAllText(Path.Combine(marked, ".stm-temporary-depot"), marked);
        var archived = RunPackagingTool(root, "powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
            Path.Combine(scripts, "archive-depot.ps1"), "-DepotDir", marked, "-ArchiveRoot", archive, "-CleanDepot");
        Assert(archived.Code == 0 && archived.Output.Contains("ARCHIVE_OK"), archived.Output);
        Assert(!Directory.Exists(marked) && !File.Exists(Path.Combine(previous, "sentinel")), "Validated archive was not published and cleaned up.");
        foreach (string lang in new[] { "eng", "zhs" })
            Assert(File.ReadAllText(Path.Combine(previous, "localization", lang, "cards.json")) == """{"CARD.title":"test"}""", "Archived localization is incomplete.");
    }

    private static (int Code, string Output) RunPackagingTool(string directory, string executable, params string[] args)
    {
        var start = new ProcessStartInfo(executable) { WorkingDirectory = directory, UseShellExecute = false,
            CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot run " + executable);
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(90000))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException(executable);
        }
        return (process.ExitCode, stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult());
    }
}
