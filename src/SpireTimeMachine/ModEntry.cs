using System;
using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;
using SpireTimeMachine.Engine;
using SpireTimeMachine.UI;

namespace SpireTimeMachine;

[ModInitializer(nameof(Initialize))]
public static class ModEntry
{
    public const string ModId = "SpireTimeMachine";
    // Increment when historical gameplay changes without a corresponding manifest change.
    public const int GameplayBehaviorRevision = 2;
    public static string ModVersion { get; } = typeof(ModEntry).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];

    /// <summary>True once <see cref="Initialize"/> has been invoked by StS2 inside the live Godot runtime.</summary>
    internal static bool IsLiveGodotRuntime { get; private set; }

    private static Harmony? _harmony;

    public static void Initialize()
    {
        IsLiveGodotRuntime = true;
        Log.Info($"[{ModId}] Initializing v{ModVersion}...");
        _harmony = new Harmony($"yu.{ModId}");

        ApplyIsolatedPatch("Engine.PatchOrchestrator", () => PatchOrchestrator.Instance.Initialize(_harmony));
        ApplyIsolatedPatch("UI.MainMenuInjector", () => MainMenuInjector.Install(_harmony));

        Log.Info($"[{ModId}] Initialization complete.");
    }

    private static void ApplyIsolatedPatch(string patchName, Action installAction)
    {
        try
        {
            installAction();
            Log.Info($"[{ModId}] Installed module: {patchName}");
        }
        catch (Exception ex)
        {
            Log.Error($"[{ModId}] Failed to install module '{patchName}': {ex}");
        }
    }
}
