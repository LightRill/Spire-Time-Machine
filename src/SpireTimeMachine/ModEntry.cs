using System;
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
    public const string ModVersion = "0.7.0";

    private static Harmony? _harmony;

    public static void Initialize()
    {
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
