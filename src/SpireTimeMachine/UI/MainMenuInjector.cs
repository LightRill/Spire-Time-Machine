using System;
using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;

namespace SpireTimeMachine.UI;

/// <summary>
/// Hooks <see cref="NMainMenu"/> to clone a native <see cref="NMainMenuTextButton"/>
/// at the bottom of the main menu button stack, inheriting vanilla fonts, hover animations,
/// golden focus carets, and localization refresh automatically.
/// </summary>
public static class MainMenuInjector
{
    private const string ButtonNodeName = "SpireTimeMachineButton";
    private const string ButtonLocKey = "SPIRE_TIME_MACHINE";

    public static void Install(Harmony harmony)
    {
        MethodInfo? target = AccessTools.Method(typeof(NMainMenu), "ConnectMainMenuTextButtonFocusLogic");
        if (target == null)
        {
            throw new MissingMethodException(typeof(NMainMenu).FullName, "ConnectMainMenuTextButtonFocusLogic");
        }

        MethodInfo prefix = AccessTools.Method(typeof(MainMenuInjector), nameof(BeforeConnectMainMenuFocusLogic));
        harmony.Patch(target, prefix: new HarmonyMethod(prefix));
    }

    private static void BeforeConnectMainMenuFocusLogic(NMainMenu __instance)
    {
        try
        {
            Control? buttonContainer = __instance.GetNodeOrNull<Control>("MainMenuTextButtons");
            if (buttonContainer == null)
            {
                Log.Warn($"[{ModEntry.ModId}] Could not find 'MainMenuTextButtons' container in NMainMenu.");
                return;
            }

            if (buttonContainer.GetNodeOrNull<NMainMenuTextButton>(ButtonNodeName) != null)
            {
                return;
            }

            NMainMenuTextButton? template = buttonContainer.GetNodeOrNull<NMainMenuTextButton>("SettingsButton")
                ?? buttonContainer.GetNodeOrNull<NMainMenuTextButton>("QuitButton");
            if (template == null)
            {
                Log.Warn($"[{ModEntry.ModId}] Could not find template NMainMenuTextButton to clone.");
                return;
            }

            // Duplicate with Groups + Scripts + UseInstantiation, intentionally excluding Signals (bit 1)
            // so the cloned button does not inherit SettingsButton's click handler.
            const int duplicateFlags = (int)(Node.DuplicateFlags.Groups | Node.DuplicateFlags.Scripts | Node.DuplicateFlags.UseInstantiation);
            if (template.Duplicate(duplicateFlags) is not NMainMenuTextButton timeMachineButton)
            {
                Log.Warn($"[{ModEntry.ModId}] Cloned main menu button was not an NMainMenuTextButton.");
                return;
            }

            timeMachineButton.Name = ButtonNodeName;
            timeMachineButton.Visible = true;
            buttonContainer.AddChild(timeMachineButton);
            buttonContainer.MoveChild(timeMachineButton, buttonContainer.GetChildCount() - 1);

            timeMachineButton.SetLocalization(ButtonLocKey);
            timeMachineButton.Connect(
                NClickableControl.SignalName.Released,
                Callable.From<NButton>(_ => TimeMachineScreenController.Open(__instance)));

            Log.Info($"[{ModEntry.ModId}] Injected native '{ButtonNodeName}' at the bottom of NMainMenu.");
        }
        catch (Exception ex)
        {
            Log.Error($"[{ModEntry.ModId}] Error injecting main menu button: {ex}");
        }
    }
}
