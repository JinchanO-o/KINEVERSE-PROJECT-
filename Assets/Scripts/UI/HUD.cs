using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem.UI;
#endif

/// <summary>
/// Screen UI and post-processing: context prompt, target and size readout, pause menu (Esc), controls panel (F1),
/// vignette, and (perspective cameras only) subtle depth of field that focuses on the targeted item. On the 2.5D stage
/// (no FrameLockView) the cursor is always free, also after resuming from the pause menu. With the first-person
/// character it also shows the centre crosshair (walk mode) and the frame-lock label and border (L), and resuming
/// gives the cursor back to the current view mode.
/// Builds its own Canvas, EventSystem and Volume at runtime; PartTray shares the EventSystem. Attach to a "HUD" object.
/// </summary>
public class HUD : MonoBehaviour
{
    public static HUD Instance { get; private set; }

    /// <summary>True while the pause menu is open. Other scripts check this to stop input and time.</summary>
    public static bool IsPaused { get; private set; }

    [Tooltip("Interactor that supplies the target and held item. Auto-found if empty.")]
    public PlayerInteractor interactor;
    [Tooltip("Camera used for focus distance. Taken from the interactor if empty.")]
    public Camera playerCamera;

    [Header("Post-processing")]
    [Tooltip("Vignette and depth of field. Requires the URP asset to be active.")] public bool enablePostProcessing = true;
    [Tooltip("Vignette strength, 0 = off.")] [Range(0f, 1f)] public float vignetteIntensity = 0.35f;
    [Tooltip("Depth-of-field f-stop. Higher = subtler blur.")] public float apertureFStop = 5.6f;
    [Tooltip("Focus distance (metres) when nothing is targeted.")] public float defaultFocusDistance = 4f;
    [Tooltip("How quickly focus follows the target. Higher = faster.")] public float focusSpeed = 6f;

    // Short message shown above the prompt (assembly hints and completion), see ShowMessage.
    static string s_message;
    static float s_messageUntil;

    [Header("Frame lock")]
    [Tooltip("Colour of the FRAME LOCK label and the screen border while the view is frame-locked (L).")]
    public Color frameLockColor = new Color(0.24f, 0.86f, 0.52f, 0.9f);
    [Tooltip("Width of the frame-lock screen border in reference pixels (1920 x 1080). 0 hides it.")]
    public float frameLockBorder = 6f;

    Text _prompt;
    Text _info;
    GameObject _crosshair;
    GameObject _frameLockUi;
    GameObject _pauseMenu;
    GameObject _controls;
    RectTransform _aiCursor;
    Image _aiCursorImg;
    DepthOfField _dof;
    float _focus;

    /// <summary>First-person walk mode: the centre crosshair aims. False on the 2.5D stage.</summary>
    static bool WalkMode => FrameLockView.Instance != null && !FrameLockView.Instance.IsActive;
    /// <summary>First-person frame-lock mode (L). False on the 2.5D stage, which has no FrameLockView.</summary>
    static bool FrameLocked => FrameLockView.Instance != null && FrameLockView.Instance.IsActive;

    // The controls panel's two columns. A row with a null action is a section heading, coloured like the
    // matching mode on the Lab Controls keymap page; ("", "") is a blank line.
    static readonly (string keys, string action)[][] ControlColumns =
    {
        new (string, string)[]
        {
            ("<color=#8fd3ff>Parts bar and view</color>", null),
            ("P", "show or hide the parts bar in the middle"),
            ("Click a part (LMB)", "it appears in the middle of the screen"),
            ("Release over the bar", "put a loose part back"),
            ("PIN (top of the bar)", "keep the bar open"),
            ("F", "frame the whole set again"),
            ("M", "show or hide the top view (depth)"),
            ("", ""),
            ("<color=#ff1493>Select and drag</color>", null),
            ("Right-click", "select the part under the cursor"),
            ("Right-click", "deselect: again, or on empty space"),
            ("Hold LMB + mouse", "drag the selected part (left/right, up/down)"),
            ("Wheel while dragging", "push it away or pull it nearer"),
            ("Hold Z + LMB, mouse up/down", "move it nearer or farther"),
        },
        new (string, string)[]
        {
            ("<color=#ff6a13>Rotate</color>", null),
            ("Hold R, then RMB", "tumble the object with the mouse"),
            ("Q / E", "turn 15° (about X/Y/Z while one is held)"),
            ("", ""),
            ("<color=#f2c200>Axis tools</color>", null),
            ("", "gizmo: <color=#ff4d52>X red</color>, <color=#5b86ff>Y blue</color>, <color=#2ecc71>Z green</color>"),
            ("Hold X/Y/Z + LMB", "drag to move along that axis"),
            ("Hold X/Y/Z + RMB", "drag to rotate around it"),
            ("", ""),
            ("<color=#19c3c6>Resize</color>", null),
            ("Hold S, + − or wheel", "resize 5% per step, hold to repeat"),
            ("Hold S + X/Y/Z", "resize along one axis"),
            ("1 / 2 / 3", "100% / 50% / 25% of the original size"),
            ("Backspace", "back to the original size"),
            ("", ""),
            ("<color=#8fd3ff>Assemble</color>", null),
            ("Drag or X/Y/Z drag", "matching parts snap along the guide line"),
            ("F9", "split the last assembly (testing)"),
            ("", ""),
            ("<color=#8d929b>Menu</color>", null),
            ("Esc", "pause or resume"),
            ("F1", "show or hide this list"),
        },
    };

    void Awake()
    {
        Instance = this;
        // Reset static state in case the scene was reloaded while paused.
        IsPaused = false;
        Time.timeScale = 1f;
        AudioListener.pause = false;
        s_message = null;

        if (interactor == null) interactor = FindAnyObjectByType<PlayerInteractor>();
        if (playerCamera == null && interactor != null) playerCamera = interactor.playerCamera;
        if (playerCamera == null) playerCamera = Camera.main;

        BuildEventSystem();
        BuildCanvas();
        BuildPostProcessing();

        if (playerCamera != null)
        {
            var urp = playerCamera.GetComponent<UniversalAdditionalCameraData>();
            if (urp != null) urp.renderPostProcessing = true;
        }

        _focus = defaultFocusDistance;
        SetPaused(false);
    }

    void OnDestroy()
    {
        if (Instance == this) Instance = null;
        IsPaused = false;
        Time.timeScale = 1f;
        AudioListener.pause = false;
    }

    void Update()
    {
        if (InputBridge.EscapePressed()) SetPaused(!IsPaused);
        if (InputBridge.ControlsPressed()) ToggleControls(); // works while paused too
        if (IsPaused || interactor == null) return;

        bool walk = WalkMode, locked = FrameLocked;
        bool handMode = interactor.ControlMode == PlayerInteractor.ControlSourceMode.HandPointer;
        if (_crosshair != null && _crosshair.activeSelf != (walk && !handMode)) _crosshair.SetActive(walk && !handMode);
        if (_frameLockUi != null && _frameLockUi.activeSelf != locked) _frameLockUi.SetActive(locked);
        if (handMode)
        {
            if (Cursor.lockState != CursorLockMode.None) Cursor.lockState = CursorLockMode.None;
            if (!Cursor.visible) Cursor.visible = true;
        }
        RefreshAiCursor(handMode);
        RefreshPrompt();
        RefreshInfo();
        RefreshFocus();
    }

    /// <summary>Called when WebGL exits pointer lock (e.g. first Escape press) so the pause menu opens immediately.</summary>
    public void PauseFromPointerLockLost()
    {
        if (IsPaused) return;
        if (interactor != null && interactor.ControlMode != PlayerInteractor.ControlSourceMode.MouseKeyboard) return;
        SetPaused(true);
    }

    void RefreshAiCursor(bool handMode)
    {
        if (_aiCursor == null) return;
        bool show = handMode && interactor != null && interactor.HasAiPointer;
        if (_aiCursor.gameObject.activeSelf != show) _aiCursor.gameObject.SetActive(show);
        if (!show) return;

        Vector2 anchor = new Vector2(interactor.AiPointer.x, 1f - interactor.AiPointer.y);
        _aiCursor.anchorMin = anchor;
        _aiCursor.anchorMax = anchor;
        if (_aiCursorImg != null)
        {
            _aiCursorImg.color = interactor.Held != null
                ? new Color(1f, 0.54f, 0f, 0.95f)
                : interactor.CurrentAiToolMode == PlayerInteractor.AiToolMode.Rotate
                    ? new Color(1f, 0.76f, 0.2f, 0.95f)
                    : interactor.CurrentAiToolMode == PlayerInteractor.AiToolMode.Scale
                        ? new Color(0f, 0.9f, 0.65f, 0.95f)
                        : new Color(0f, 0.85f, 1f, 0.95f);
        }
    }

    // ---------- Pause ----------

    void SetPaused(bool paused)
    {
        IsPaused = paused;
        if (_pauseMenu != null) _pauseMenu.SetActive(paused);
        Time.timeScale = paused ? 0f : 1f;
        AudioListener.pause = paused;           // silences ambience and footsteps
        bool handMode = interactor != null && interactor.ControlMode == PlayerInteractor.ControlSourceMode.HandPointer;
        if (paused || handMode)
        {
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }
        else if (FrameLockView.Instance != null)
        {
            // Back to the current view mode's cursor: locked when walking, free in frame-lock mode.
            FrameLockView.ApplyCursorState();
        }
        else
        {
            // The 2.5D stage: the cursor is always visible and free.
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }
    }

    void ToggleControls()
    {
        if (_controls != null) _controls.SetActive(!_controls.activeSelf);
    }

    // ---------- Prompt and focus ----------

    void RefreshPrompt()
    {
        Pickable selected = HighlightManager.Instance != null ? HighlightManager.Instance.Selected : null;
        string axis = interactor.ActiveAxis.ToString();
        bool locked = FrameLocked;
        bool stage = interactor.StageMode;
        if (interactor.Held != null && stage)
            _prompt.text = "Move the mouse to drag it, scroll to push it away or pull it nearer\nRelease LMB to drop, over the parts bar to put it back";
        else if (interactor.Held != null && locked)
            _prompt.text = $"Move the mouse to slide it, Shift + mouse or scroll to lift ({interactor.Lift:0.00} m)\nRelease LMB to drop, RMB to deselect";
        else if (interactor.Held != null)
            _prompt.text = $"Scroll: hold distance {interactor.holdDistance:0.0} m\nRelease LMB to drop, RMB to deselect";
        else if (interactor.IsScaling && interactor.ActiveAxis == Axis.None)
            _prompt.text = "Hold S: press +/- or scroll to resize\nAdd X, Y or Z to resize along one axis. 1/2/3 = 100/50/25%, Backspace = original";
        else if (interactor.IsScaling)
            _prompt.text = $"Hold S + {axis}: press +/- or scroll to resize along {axis}";
        else if (selected != null && interactor.ActiveAxis == Axis.Z && stage)
            _prompt.text = "Hold Z: LMB drag up/down to move nearer or farther, RMB drag to rotate, Q/E to turn 15°";
        else if (selected != null && interactor.ActiveAxis != Axis.None)
            _prompt.text = $"Hold {axis}: LMB drag to move, RMB drag to rotate, Q/E to turn 15°";
        else if (interactor.IsRotating)
            _prompt.text = "Move the mouse to rotate\nRelease R or RMB to stop";
        else if (interactor.RotateArmed)
            _prompt.text = "Hold RMB and move the mouse to rotate";
        else if (interactor.Target != null && interactor.Target == selected)
            _prompt.text = "Hold LMB to move, R + RMB or Q/E to rotate\nHold X/Y/Z for axis tools, S to resize, RMB to deselect";
        else if (interactor.Target != null)
            _prompt.text = "RMB to select, hold LMB to move";
        else if (selected != null)
            _prompt.text = "Hold X/Y/Z for axis tools, S to resize, R + RMB or Q/E to rotate\nRMB on empty space to deselect";
        else if (stage && PartTray.IsPointerOver)
            _prompt.text = "Click a part to place it in the middle of the screen";
        else if (stage)
            _prompt.text = "Press P for the parts bar. F frames the set, M shows the top view";
        else if (locked)
            _prompt.text = "Point at a part with the cursor. L to walk again";
        else
            _prompt.text = "";

        if (s_message != null && Time.unscaledTime < s_messageUntil)
            _prompt.text = $"<color=#f2c200>{s_message}</color>" + (_prompt.text.Length > 0 ? "\n" + _prompt.text : "");
    }

    /// <summary>Shows a short message above the context prompt for a few seconds (assembly hints, completion).</summary>
    public static void ShowMessage(string text, float seconds = 3f)
    {
        s_message = text;
        s_messageUntil = Time.unscaledTime + seconds;
    }

    /// <summary>Bottom-right readout: what is aimed at and how far, and the selected item's size.</summary>
    void RefreshInfo()
    {
        if (_info == null) return;
        var sb = new System.Text.StringBuilder();
        bool stage = interactor.StageMode;
        if (interactor.Target != null && stage)
            sb.Append(interactor.Target.name).Append('\n');
        else if (interactor.Target != null && interactor.TargetDistance >= 0f)
            sb.Append(interactor.Target.name).Append("  <b>").Append(interactor.TargetDistance.ToString("0.0")).Append(" m</b>\n");
        Pickable selected = HighlightManager.Instance != null ? HighlightManager.Instance.Selected : null;
        if (selected != null)
            sb.Append("Size <b>").Append(selected.SizePercent.ToString("0")).Append("%</b>\n");
        if (!stage) sb.Append("Reach ").Append(interactor.CurrentReach.ToString("0.#")).Append(" m");
        _info.text = sb.ToString().TrimEnd('\n');
    }

    void RefreshFocus()
    {
        if (_dof == null || playerCamera == null) return;
        // An orthographic view (the 2.5D stage) has no focal depth: blur would only soften the parts.
        bool perspective = !playerCamera.orthographic;
        if (_dof.active != perspective) _dof.active = perspective;
        if (!perspective) return;

        float target = defaultFocusDistance;
        if (interactor.Target != null)
            target = Vector3.Distance(playerCamera.transform.position, interactor.Target.Center);
        else if (FrameLocked)
            target = Vector3.Distance(playerCamera.transform.position, FrameLockView.Instance.FrameCenter);

        _focus = Mathf.Lerp(_focus, target, 1f - Mathf.Exp(-focusSpeed * Time.deltaTime));
        _dof.focusDistance.value = _focus;
    }

    // ---------- Construction ----------

    void BuildEventSystem()
    {
        if (FindAnyObjectByType<EventSystem>() != null) return;
        var go = new GameObject("EventSystem", typeof(EventSystem));
#if ENABLE_INPUT_SYSTEM
        go.AddComponent<InputSystemUIInputModule>();
#else
        go.AddComponent<StandaloneInputModule>();
#endif
    }

    void BuildCanvas()
    {
        var canvasGo = new GameObject("HUD Canvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        canvasGo.transform.SetParent(transform, false);
        var canvas = canvasGo.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        var scaler = canvasGo.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;
        Transform root = canvasGo.transform;

        // Crosshair: four small bars around the exact screen centre.
        RectTransform crosshair = MakeRect("Crosshair", root, new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);
        MakeBar(crosshair, new Vector2(-9f, 0f), new Vector2(8f, 2f));
        MakeBar(crosshair, new Vector2(9f, 0f), new Vector2(8f, 2f));
        MakeBar(crosshair, new Vector2(0f, 9f), new Vector2(2f, 8f));
        MakeBar(crosshair, new Vector2(0f, -9f), new Vector2(2f, 8f));
        _crosshair = crosshair.gameObject;

        BuildFrameLockUi(root);

        // Context prompt near the bottom of the screen.
        _prompt = MakeText(root, "Prompt", new Vector2(0.5f, 0.12f), new Vector2(1100f, 120f), Vector2.zero, 26, TextAnchor.UpperCenter);

        // Target, size (and reach) readout in the top-right corner, clear of the top-down mini view below it.
        _info = MakeText(root, "Info", new Vector2(1f, 1f), new Vector2(420f, 90f), new Vector2(-24f, -20f), 20, TextAnchor.UpperRight);
        _info.color = new Color(1f, 1f, 1f, 0.7f);

        // Reminder in the bottom-left corner.
        Text hint = MakeText(root, "Controls Hint", new Vector2(0f, 0f), new Vector2(300f, 40f), new Vector2(24f, 20f), 20, TextAnchor.LowerLeft);
        hint.text = "<b>F1</b>  Controls";
        hint.color = new Color(1f, 1f, 1f, 0.6f);

        // AI Hand Cursor (shown in HandPointer mode).
        _aiCursor = MakeRect("AI Hand Cursor", root, new Vector2(0.5f, 0.5f), new Vector2(26f, 26f), Vector2.zero);
        _aiCursor.pivot = new Vector2(0.5f, 0.5f);
        _aiCursorImg = _aiCursor.gameObject.AddComponent<Image>();
        _aiCursorImg.color = new Color(0f, 0.85f, 1f, 0.9f);
        _aiCursorImg.raycastTarget = false;
        _aiCursor.gameObject.SetActive(false);

        // Pause menu: full-screen dim panel with Resume, Controls and Quit.
        var panel = new GameObject("Pause Menu", typeof(RectTransform), typeof(Image));
        var pr = (RectTransform)panel.transform;
        pr.SetParent(root, false);
        pr.anchorMin = Vector2.zero;
        pr.anchorMax = Vector2.one;
        pr.offsetMin = Vector2.zero;
        pr.offsetMax = Vector2.zero;
        panel.GetComponent<Image>().color = new Color(0f, 0f, 0f, 0.6f);
        _pauseMenu = panel;

        MakeText(pr, "Title", new Vector2(0.5f, 0.5f), new Vector2(600f, 80f), new Vector2(0f, 140f), 48, TextAnchor.MiddleCenter).text = "PAUSED";
        MakeButton(pr, "Resume", new Vector2(0f, 40f), () => SetPaused(false));
        MakeButton(pr, "Controls", new Vector2(0f, -40f), ToggleControls);
        MakeButton(pr, "Quit", new Vector2(0f, -120f), () => Application.Quit());

        // Built last so it draws over the pause menu.
        BuildControls(root);
    }

    /// <summary>"FRAME LOCK (L)" label at the top and a thin coloured border around the screen, shown in frame-lock mode.</summary>
    void BuildFrameLockUi(Transform root)
    {
        var go = new GameObject("Frame Lock", typeof(RectTransform));
        var rt = (RectTransform)go.transform;
        rt.SetParent(root, false);
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = rt.offsetMax = Vector2.zero;
        _frameLockUi = go;

        if (frameLockBorder > 0f)
        {
            Border(rt, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, -frameLockBorder), Vector2.zero); // top
            Border(rt, Vector2.zero, new Vector2(1f, 0f), Vector2.zero, new Vector2(0f, frameLockBorder));          // bottom
            Border(rt, Vector2.zero, new Vector2(0f, 1f), Vector2.zero, new Vector2(frameLockBorder, 0f));          // left
            Border(rt, new Vector2(1f, 0f), Vector2.one, new Vector2(-frameLockBorder, 0f), Vector2.zero);          // right
        }

        Text label = MakeText(rt, "Label", new Vector2(0.5f, 1f), new Vector2(600f, 44f), new Vector2(0f, -18f), 26, TextAnchor.UpperCenter);
        label.text = "<b>FRAME LOCK</b>  (L)";
        label.color = frameLockColor;
        go.SetActive(false);
    }

    void Border(RectTransform parent, Vector2 anchorMin, Vector2 anchorMax, Vector2 offsetMin, Vector2 offsetMax)
    {
        var go = new GameObject("Border", typeof(RectTransform), typeof(Image));
        var rt = (RectTransform)go.transform;
        rt.SetParent(parent, false);
        rt.anchorMin = anchorMin;
        rt.anchorMax = anchorMax;
        rt.offsetMin = offsetMin;
        rt.offsetMax = offsetMax;
        var image = go.GetComponent<Image>();
        image.color = frameLockColor;
        image.raycastTarget = false;
    }

    /// <summary>Centred list of every key, two columns of key and action, hidden until F1 or the Controls button.</summary>
    void BuildControls(Transform root)
    {
        var panel = new GameObject("Controls", typeof(RectTransform), typeof(Image));
        var rt = (RectTransform)panel.transform;
        rt.SetParent(root, false);
        rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f);
        rt.sizeDelta = new Vector2(1420f, 790f);
        panel.GetComponent<Image>().color = new Color(0.07f, 0.07f, 0.08f, 0.94f);
        _controls = panel;

        var topLeft = new Vector2(0f, 1f);
        MakeText(rt, "Title", topLeft, new Vector2(600f, 60f), new Vector2(48f, -32f), 40, TextAnchor.UpperLeft).text = "<b>Controls</b>";
        MakeText(rt, "Close Hint", new Vector2(1f, 1f), new Vector2(400f, 40f), new Vector2(-48f, -44f), 22, TextAnchor.UpperRight).text = "F1 to close";

        // Keys and actions are separate Text objects per column; same font size on every line keeps rows aligned.
        for (int c = 0; c < ControlColumns.Length; c++)
        {
            var keys = new System.Text.StringBuilder();
            var actions = new System.Text.StringBuilder();
            foreach (var (key, action) in ControlColumns[c])
            {
                keys.Append("<b>").Append(key).Append("</b>\n");
                actions.Append(action ?? "").Append('\n');
            }
            float x = 48f + c * 690f;
            Text k = MakeText(rt, "Keys " + (c + 1), topLeft, new Vector2(270f, 580f), new Vector2(x, -118f), 21, TextAnchor.UpperLeft);
            Text a = MakeText(rt, "Actions " + (c + 1), topLeft, new Vector2(390f, 580f), new Vector2(x + 275f, -118f), 21, TextAnchor.UpperLeft);
            k.text = keys.ToString();
            a.text = actions.ToString();
            k.horizontalOverflow = a.horizontalOverflow = HorizontalWrapMode.Overflow; // never wrap, so lines stay paired
        }

        MakeButton(rt, "Close", new Vector2(0f, -350f), ToggleControls);
        panel.SetActive(false);
    }

    void BuildPostProcessing()
    {
        var profile = ScriptableObject.CreateInstance<VolumeProfile>();

        var vignette = profile.Add<Vignette>(true);
        vignette.intensity.Override(vignetteIntensity);
        vignette.smoothness.Override(0.45f);

        _dof = profile.Add<DepthOfField>(true);
        _dof.mode.Override(DepthOfFieldMode.Bokeh);
        _dof.focusDistance.Override(defaultFocusDistance);
        _dof.aperture.Override(apertureFStop);
        _dof.focalLength.Override(50f);

        if (!enablePostProcessing) return;
        var volume = gameObject.AddComponent<Volume>();
        volume.isGlobal = true;
        volume.weight = 1f;
        volume.profile = profile;
    }

    // ---------- UI helpers (named to avoid clashing with UnityEngine.UI.Text / Rect) ----------

    static RectTransform MakeRect(string name, Transform parent, Vector2 anchor, Vector2 size, Vector2 pos)
    {
        var go = new GameObject(name, typeof(RectTransform));
        var rt = (RectTransform)go.transform;
        rt.SetParent(parent, false);
        rt.anchorMin = anchor;
        rt.anchorMax = anchor;
        rt.pivot = anchor;
        rt.sizeDelta = size;
        rt.anchoredPosition = pos;
        return rt;
    }

    static void MakeBar(RectTransform parent, Vector2 pos, Vector2 size)
    {
        var rt = MakeRect("Bar", parent, new Vector2(0.5f, 0.5f), size, pos);
        rt.gameObject.AddComponent<Image>().color = new Color(1f, 1f, 1f, 0.85f);
    }

    static Text MakeText(Transform parent, string name, Vector2 anchor, Vector2 size, Vector2 pos, int fontSize, TextAnchor align)
    {
        var rt = MakeRect(name, parent, anchor, size, pos);
        var t = rt.gameObject.AddComponent<Text>();
        t.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        t.fontSize = fontSize;
        t.alignment = align;
        t.color = new Color(1f, 1f, 1f, 0.9f);
        t.text = "";
        t.raycastTarget = false; // text never takes clicks, so it cannot block the scene or the parts bar
        // A soft dark edge keeps white text readable over the light work planes.
        var outline = rt.gameObject.AddComponent<Outline>();
        outline.effectColor = new Color(0f, 0f, 0f, 0.6f);
        outline.effectDistance = new Vector2(1.2f, -1.2f);
        return t;
    }

    static void MakeButton(Transform parent, string label, Vector2 pos, UnityEngine.Events.UnityAction onClick)
    {
        var rt = MakeRect(label + " Button", parent, new Vector2(0.5f, 0.5f), new Vector2(260f, 48f), pos);
        var img = rt.gameObject.AddComponent<Image>();
        img.color = new Color(0.12f, 0.12f, 0.14f, 0.9f);
        var btn = rt.gameObject.AddComponent<Button>();
        btn.targetGraphic = img;
        btn.onClick.AddListener(onClick);
        MakeText(rt, "Label", new Vector2(0.5f, 0.5f), new Vector2(260f, 48f), Vector2.zero, 22, TextAnchor.MiddleCenter).text = label;
    }
}
