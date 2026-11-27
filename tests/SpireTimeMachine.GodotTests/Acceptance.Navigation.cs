using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.ControllerInput;
using MegaCrit.Sts2.Core.ControllerInput.ControllerConfigs;
using SpireTimeMachine.UI;

public partial class Acceptance
{
    private async Task VerifyNavigation(TimeMachineScreenController screen, SubViewport viewport, string lang)
    {
        var root = ScreenField<Control>(screen, "_root");
        var list = ScreenField<VBoxContainer>(screen, "_listContainer");
        var search = ScreenField<LineEdit>(screen, "_searchEdit");
        var back = ScreenField<NBackButton>(screen, "_backButton");
        var filter = AccessTools.Field(typeof(TimeMachineScreenController), "_categoryFilter");
        filter.SetValue(screen, Enum.Parse(filter.FieldType, "Mechanics"));
        SetScreenField(screen, "_searchQuery", "");
        ScreenCall(screen, "RebuildEntryList", false);
        await WaitUiFrames();
        var rows = list.GetChildren().OfType<PanelContainer>().ToArray();
        Check(rows.Length == 5 && rows.All(r => r.FocusMode == Control.FocusModeEnum.All), "Mechanics rows must support keyboard focus");
        void KeyPress(Key key, bool shift = false)
        {
            foreach (bool pressed in new[] { true, false })
                viewport.PushInput(new InputEventKey { Keycode = key, Pressed = pressed, ShiftPressed = shift }, true);
        }
        void PadPress(JoyButton button, StringName action, StringName defaultBinding)
        {
            // The headless viewport has no platform input backend. Route a button event using the game's own default map.
            Check(new XboxOneConfig().DefaultControllerInputMap[action] == defaultBinding, $"Unexpected default binding for {action}");
            using var binding = new InputEventJoypadButton { ButtonIndex = button, Device = -1 };
            bool existed = InputMap.ActionHasEvent(action, binding);
            if (!existed) InputMap.ActionAddEvent(action, binding);
            try
            {
                foreach (bool pressed in new[] { true, false })
                {
                    using var input = new InputEventJoypadButton { ButtonIndex = button, Pressed = pressed, Device = 0 };
                    viewport.PushInput(input, true);
                }
            }
            finally { if (!existed) InputMap.ActionEraseEvent(action, binding); }
        }
        ulong[] Styles() => rows.Select(row => row.GetThemeStylebox("panel").GetInstanceId()).ToArray();
        rows[0].GrabFocus();
        KeyPress(Key.Enter);
        var before = Styles();
        KeyPress(Key.Down);
        Check(viewport.GuiGetFocusOwner() == rows[1], "Arrow key did not move focus to the next row");
        KeyPress(Key.Space);
        var after = Styles();
        Check(after.Where((id, i) => id != before[i]).Count() == 2 && before.Distinct().Count() == 2,
            "Keyboard selection must update exactly two rows and reuse cached styles");
        string selected = ScreenField<string>(screen, "_selectedEntityId");
        PadPress(JoyButton.DpadDown, MegaInput.down, Controller.dPadDown);
        Check(viewport.GuiGetFocusOwner() == rows[2], "D-pad input did not move to the next row");
        PadPress(JoyButton.A, MegaInput.select, Controller.faceButtonSouth);
        Check(ScreenField<string>(screen, "_selectedEntityId") != selected && Styles()[2] == before[0],
            "Gamepad select event did not select the focused row");

        ScreenCall(screen, "OpenSavePresetDialog");
        var modal = ScreenField<Control>(screen, "_modalOverlay");
        var first = viewport.GuiGetFocusOwner();
        var actionable = modal.FindChildren("*", "Button", true, false).OfType<Button>().Where(b => !b.Disabled).ToArray();
        var last = actionable.Last();
        Check(first is LineEdit && modal.IsAncestorOf(first) && search.GetFocusModeWithOverride() == Control.FocusModeEnum.None
            && back.GetFocusModeWithOverride() == Control.FocusModeEnum.None, "Preset dialog did not isolate base-screen focus");
        last.GrabFocus();
        KeyPress(Key.Tab);
        Check(viewport.GuiGetFocusOwner() == first, "Tab did not wrap from the last dialog action to the first");
        KeyPress(Key.Tab, true);
        Check(viewport.GuiGetFocusOwner() == last, "Shift+Tab left the dialog");
        first!.GrabFocus();
        KeyPress(Key.Escape);
        Check(root.IsVisibleInTree() && root.GetNodeOrNull("TimeMachineModalOverlay") == null
            && viewport.GuiGetFocusOwner() == rows[2], "Escape must dismiss the dialog and restore its opener");

        ScreenCall(screen, "OpenManagePresetsDialog");
        modal = ScreenField<Control>(screen, "_modalOverlay");
        Check(modal.IsAncestorOf(viewport.GuiGetFocusOwner()), "Manage dialog has no initial focus");
        PadPress(JoyButton.B, MegaInput.cancel, Controller.faceButtonEast);
        Check(root.IsVisibleInTree() && root.GetNodeOrNull("TimeMachineModalOverlay") == null && viewport.GuiGetFocusOwner() == rows[2],
            "Gamepad cancel event closed the base screen or lost its opener");
        ScreenCall(screen, "OpenManagePresetsDialog");
        modal = ScreenField<Control>(screen, "_modalOverlay");
        modal.FindChildren("*", "Button", true, false).OfType<Button>().Last().GrabFocus();
        PadPress(JoyButton.A, MegaInput.select, Controller.faceButtonSouth);
        Check(root.IsVisibleInTree() && root.GetNodeOrNull("TimeMachineModalOverlay") == null, "Gamepad select did not activate the dialog's Close button");
        ScreenCall(screen, "OpenManagePresetsDialog");
        back.EmitSignal(NBackButton.SignalName.Released, back);
        Check(root.IsVisibleInTree() && root.GetNodeOrNull("TimeMachineModalOverlay") == null, "Native Back release must prioritize the modal");

        search.GrabFocus();
        search.Edit();
        for (int i = 0; i < 3; i++)
        {
            viewport.PushInput(new InputEventKey { Keycode = Key.X, Unicode = 'x', Pressed = true }, true);
            viewport.PushInput(new InputEventKey { Keycode = Key.X, Pressed = false }, true);
        }
        Check(search.Text == "xxx" && list.GetChild(0) == rows[0], "Rapid search input rebuilt the list synchronously");
        await ToSignal(GetTree().CreateTimer(0.25), SceneTreeTimer.SignalName.Timeout);
        Check(ScreenField<string>(screen, "_searchQuery") == "xxx" && list.GetChildCount() == 1 && list.GetChild(0) is Label,
            "Debounced search did not apply the most recent text");
        GD.Print($"PASS native {lang} keyboard, gamepad, modal focus and cancel priority, search and row styles");
    }
}
