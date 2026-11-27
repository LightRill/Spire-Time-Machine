using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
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
            foreach (string name in new[] { "pack-pck.gd", "verify-pck.gd", "pck-files.txt", "build-and-deploy.ps1", "archive-depot.ps1", "extract-pck-loc.py" })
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
            string PackError() {
                var run = RunPackagingTool(root, godot, "--headless", "--path", project, "--script", Path.Combine(scripts, "pack-pck.gd"), "--", Path.Combine(root, "negative.pck"));
                Assert(run.Code != 0, "Incomplete resource tree was accepted.");
                return run.Output;
            }
            Assert(PackError().Contains("Unable to enumerate"), "Missing resource directory did not fail enumeration.");
            Directory.CreateDirectory(resources);
            Assert(PackError().Contains("Unable to enumerate"), "Empty resource directory did not fail enumeration.");
            foreach (string name in inventory)
            {
                string target = Path.Combine(resources, name);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(Path.Combine(Path.GetDirectoryName(realProject)!, "SpireTimeMachine", name), target);
            }
            string image = Path.Combine(resources, inventory.First(p => p.EndsWith(".png", StringComparison.Ordinal)));
            byte[] validImage = File.ReadAllBytes(image);
            File.Delete(image);
            Assert(PackError().Contains("Expected"), "Missing required PNG did not fail packaging.");

            string dist = Path.Combine(root, "dist", "SpireTimeMachine");
            Directory.CreateDirectory(dist);
            var names = new[] { "SpireTimeMachine.pck", "SpireTimeMachine.dll", "mod_manifest.json" };
            foreach (string name in names) File.WriteAllText(Path.Combine(dist, name), name);
            File.WriteAllText(image, "Invalid PNG");
            var rejected = RunPackagingTool(root, "powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", buildScript, "-SkipDeploy");
            Assert(rejected.Code != 0 && rejected.Output.Contains("PCK verification failed"), rejected.Output);
            foreach (string name in names)
                Assert(File.ReadAllText(Path.Combine(dist, name)) == name, "Failed verification replaced " + name);

            File.WriteAllBytes(image, validImage);
            var published = RunPackagingTool(root, "powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", buildScript);
            Assert(published.Code == 0 && published.Output.Contains($"PCK_VERIFY_OK {inventory.Length}/{inventory.Length}"), published.Output);
            string deployed = Path.Combine(game, "mods", "SpireTimeMachine");
            foreach (string name in names)
                Assert(File.ReadAllBytes(Path.Combine(dist, name)).SequenceEqual(File.ReadAllBytes(Path.Combine(deployed, name))), "Deployed bundle differs at " + name);
            Assert(Directory.GetFileSystemEntries(dist).Length == names.Length, "Staging files left in distribution.");
            TestArchiveValidation(root, repoRoot, godot, scripts, Path.Combine(dist, "SpireTimeMachine.dll"));
        }
        finally { Directory.Delete(root, true); }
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
        var made = RunPackagingTool(root, godot, "--headless", "--path", root, "--script", packScript, "--", Path.Combine(depot, "SlayTheSpire2.pck"));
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
