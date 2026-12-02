using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

/// <summary>
/// Thin wrapper so gameplay scripts never touch a specific input backend.
/// Uses the new Input System when it is enabled, otherwise the legacy Input Manager.
/// Keys: RMB select, LMB move selected, R + RMB rotate selected, X/Y/Z axis tools, S + (+/-) or S + wheel resize,
/// 1/2/3 size presets, Backspace size reset, Q/E 15 degree turns, wheel depth while dragging, F re-frame the stage
/// camera, M top-down mini view, Esc pause, F1 controls. The walk-mode keys (WASD, Shift, Ctrl, Space, L) stay for
/// PlayerController and FrameLockView, which are no longer in the 2.5D scene.
/// </summary>
public static class InputBridge
{
    public static Vector2 Move()
    {
#if ENABLE_INPUT_SYSTEM
        var k = Keyboard.current;
        if (k == null) return Vector2.zero;
        float x = (k.dKey.isPressed ? 1f : 0f) - (k.aKey.isPressed ? 1f : 0f);
        float y = (k.wKey.isPressed ? 1f : 0f) - (k.sKey.isPressed ? 1f : 0f);
        return new Vector2(x, y);
#else
        return new Vector2(Input.GetAxisRaw("Horizontal"), Input.GetAxisRaw("Vertical"));
#endif
    }

    /// <summary>Mouse delta this frame (pixels for the new Input System).</summary>
    public static Vector2 Look()
    {
#if ENABLE_INPUT_SYSTEM
        var m = Mouse.current;
        return m == null ? Vector2.zero : m.delta.ReadValue();
#else
        return new Vector2(Input.GetAxisRaw("Mouse X"), Input.GetAxisRaw("Mouse Y"));
#endif
    }

    public static bool Sprint()
    {
#if ENABLE_INPUT_SYSTEM
        return Keyboard.current != null && Keyboard.current.leftShiftKey.isPressed;
#else
        return Input.GetKey(KeyCode.LeftShift);
#endif
    }

    public static bool Crouch()
    {
#if ENABLE_INPUT_SYSTEM
        return Keyboard.current != null && Keyboard.current.leftCtrlKey.isPressed;
#else
        return Input.GetKey(KeyCode.LeftControl);
#endif
    }

    /// <summary>Space pressed this frame: jump, when PlayerController has jumping enabled.</summary>
    public static bool JumpPressed()
    {
#if ENABLE_INPUT_SYSTEM
        return Keyboard.current != null && Keyboard.current.spaceKey.wasPressedThisFrame;
#else
        return Input.GetKeyDown(KeyCode.Space);
#endif
    }

    public static bool EscapePressed()
    {
#if ENABLE_INPUT_SYSTEM
        return Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame;
#else
        return Input.GetKeyDown(KeyCode.Escape);
#endif
    }

    /// <summary>F1 pressed this frame: show or hide the controls panel.</summary>
    public static bool ControlsPressed()
    {
#if ENABLE_INPUT_SYSTEM
        return Keyboard.current != null && Keyboard.current.f1Key.wasPressedThisFrame;
#else
        return Input.GetKeyDown(KeyCode.F1);
#endif
    }

    public static bool GrabPressed()
    {
#if ENABLE_INPUT_SYSTEM
        return Mouse.current != null && Mouse.current.leftButton.wasPressedThisFrame;
#else
        return Input.GetMouseButtonDown(0);
#endif
    }

    public static bool GrabHeld()
    {
#if ENABLE_INPUT_SYSTEM
        return Mouse.current != null && Mouse.current.leftButton.isPressed;
#else
        return Input.GetMouseButton(0);
#endif
    }

    public static bool SelectPressed()
    {
#if ENABLE_INPUT_SYSTEM
        return Mouse.current != null && Mouse.current.rightButton.wasPressedThisFrame;
#else
        return Input.GetMouseButtonDown(1);
#endif
    }

    /// <summary>R held: arms rotation of the selected item.</summary>
    public static bool RotateKeyHeld()
    {
#if ENABLE_INPUT_SYSTEM
        return Keyboard.current != null && Keyboard.current.rKey.isPressed;
#else
        return Input.GetKey(KeyCode.R);
#endif
    }

    /// <summary>Right mouse button held: rotates the selected item while rotation is armed.</summary>
    public static bool RotateMouseHeld()
    {
#if ENABLE_INPUT_SYSTEM
        return Mouse.current != null && Mouse.current.rightButton.isPressed;
#else
        return Input.GetMouseButton(1);
#endif
    }

    /// <summary>X, Y or Z held: that local axis is active for moving, rotating or resizing the selected item.</summary>
    public static bool AxisKeyHeld(Axis axis)
    {
#if ENABLE_INPUT_SYSTEM
        var k = Keyboard.current;
        if (k == null) return false;
        return axis == Axis.X ? k.xKey.isPressed : axis == Axis.Y ? k.yKey.isPressed : axis == Axis.Z && k.zKey.isPressed;
#else
        return axis == Axis.X ? Input.GetKey(KeyCode.X) : axis == Axis.Y ? Input.GetKey(KeyCode.Y) : axis == Axis.Z && Input.GetKey(KeyCode.Z);
#endif
    }

    /// <summary>S held: resize mode for the selected item.</summary>
    public static bool ScaleKeyHeld()
    {
#if ENABLE_INPUT_SYSTEM
        return Keyboard.current != null && Keyboard.current.sKey.isPressed;
#else
        return Input.GetKey(KeyCode.S);
#endif
    }

    /// <summary>+ held (the +/= key or Numpad +): grow.</summary>
    public static bool ScaleUpHeld()
    {
#if ENABLE_INPUT_SYSTEM
        var k = Keyboard.current;
        return k != null && (k.equalsKey.isPressed || k.numpadPlusKey.isPressed);
#else
        return Input.GetKey(KeyCode.Equals) || Input.GetKey(KeyCode.KeypadPlus);
#endif
    }

    /// <summary>- held (main keyboard or Numpad -): shrink.</summary>
    public static bool ScaleDownHeld()
    {
#if ENABLE_INPUT_SYSTEM
        var k = Keyboard.current;
        return k != null && (k.minusKey.isPressed || k.numpadMinusKey.isPressed);
#else
        return Input.GetKey(KeyCode.Minus) || Input.GetKey(KeyCode.KeypadMinus);
#endif
    }

    /// <summary>L pressed this frame: toggle between walk mode and frame-lock mode.</summary>
    public static bool ViewModeTogglePressed()
    {
#if ENABLE_INPUT_SYSTEM
        return Keyboard.current != null && Keyboard.current.lKey.wasPressedThisFrame;
#else
        return Input.GetKeyDown(KeyCode.L);
#endif
    }

    /// <summary>F pressed this frame: the stage camera frames the assembly area and the placed parts again.</summary>
    public static bool ReframePressed()
    {
#if ENABLE_INPUT_SYSTEM
        return Keyboard.current != null && Keyboard.current.fKey.wasPressedThisFrame;
#else
        return Input.GetKeyDown(KeyCode.F);
#endif
    }

    /// <summary>M pressed this frame: show or hide the top-down mini view.</summary>
    public static bool MiniViewTogglePressed()
    {
#if ENABLE_INPUT_SYSTEM
        return Keyboard.current != null && Keyboard.current.mKey.wasPressedThisFrame;
#else
        return Input.GetKeyDown(KeyCode.M);
#endif
    }

/// <summary>P pressed this frame: show or hide the parts bar in the middle of the screen.</summary>
    public static bool PartsTogglePressed()
    {
#if ENABLE_INPUT_SYSTEM
        return Keyboard.current != null && Keyboard.current.pKey.wasPressedThisFrame;
#else
        return Input.GetKeyDown(KeyCode.P);
#endif
    }


    /// <summary>Left mouse button released this frame (ends a drag out of the parts tray).</summary>
    public static bool GrabReleased()
    {
#if ENABLE_INPUT_SYSTEM
        return Mouse.current != null && Mouse.current.leftButton.wasReleasedThisFrame;
#else
        return Input.GetMouseButtonUp(0);
#endif
    }

    /// <summary>Cursor position in screen pixels (origin bottom-left, like Input.mousePosition).</summary>
    public static Vector2 MousePosition()
    {
#if ENABLE_INPUT_SYSTEM
        return Mouse.current != null ? Mouse.current.position.ReadValue() : Vector2.zero;
#else
        return Input.mousePosition;
#endif
    }

    /// <summary>Shift held: lifts the dragged item in frame-lock mode (Shift is sprint in walk mode).</summary>
    public static bool LiftHeld() => Sprint();

    /// <summary>Q (-1) or E (+1) pressed this frame: turn the selected item by one step. 0 when neither.</summary>
    public static int RotateStepPressed()
    {
#if ENABLE_INPUT_SYSTEM
        var k = Keyboard.current;
        if (k == null) return 0;
        return (k.eKey.wasPressedThisFrame ? 1 : 0) - (k.qKey.wasPressedThisFrame ? 1 : 0);
#else
        return (Input.GetKeyDown(KeyCode.E) ? 1 : 0) - (Input.GetKeyDown(KeyCode.Q) ? 1 : 0);
#endif
    }

    /// <summary>
    /// Size preset pressed this frame, as a fraction of the item's original size: 1 = 100%, 2 = 50%, 3 = 25%
    /// (main row or numpad). 0 when none.
    /// </summary>
    public static float SizePresetPressed()
    {
#if ENABLE_INPUT_SYSTEM
        var k = Keyboard.current;
        if (k == null) return 0f;
        if (k.digit1Key.wasPressedThisFrame || k.numpad1Key.wasPressedThisFrame) return 1f;
        if (k.digit2Key.wasPressedThisFrame || k.numpad2Key.wasPressedThisFrame) return 0.5f;
        if (k.digit3Key.wasPressedThisFrame || k.numpad3Key.wasPressedThisFrame) return 0.25f;
        return 0f;
#else
        if (Input.GetKeyDown(KeyCode.Alpha1) || Input.GetKeyDown(KeyCode.Keypad1)) return 1f;
        if (Input.GetKeyDown(KeyCode.Alpha2) || Input.GetKeyDown(KeyCode.Keypad2)) return 0.5f;
        if (Input.GetKeyDown(KeyCode.Alpha3) || Input.GetKeyDown(KeyCode.Keypad3)) return 0.25f;
        return 0f;
#endif
    }

    /// <summary>Backspace pressed this frame: back to the item's original size.</summary>
    public static bool ResetSizePressed()
    {
#if ENABLE_INPUT_SYSTEM
        return Keyboard.current != null && Keyboard.current.backspaceKey.wasPressedThisFrame;
#else
        return Input.GetKeyDown(KeyCode.Backspace);
#endif
    }

    /// <summary>Wheel notches this frame (+ up, - down), clamped to +/-3.</summary>
    public static float Wheel()
    {
#if ENABLE_INPUT_SYSTEM
        if (Mouse.current == null) return 0f;
        float notches = Mouse.current.scroll.ReadValue().y / 120f;
#else
        float notches = Input.mouseScrollDelta.y;
#endif
        return Mathf.Clamp(notches, -3f, 3f);
    }
}
