using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;

/// <summary>
/// Fixed orthographic camera of the 2.5D stage. It looks straight at the vertical work plane (WorkPlanes), tilted
/// down by pitch (0 = perpendicular to the wall), and frames the Assembly Area, the loose pieces and every part
/// placed on the stage with some padding, keeping the floor line near the bottom of the view. It never moves on its
/// own during play; F frames everything again. The cursor is always visible and free.
/// It also owns the top-down mini view: a second orthographic camera looking straight down, drawn into the
/// bottom-right corner with a border, so the depth (Z) the main view cannot show is visible. M shows or hides it.
/// Put on the Main Camera (tag MainCamera, with an AudioListener for the generated sounds).
/// </summary>
[RequireComponent(typeof(Camera))]
[DefaultExecutionOrder(-100)]
public class StageCamera : MonoBehaviour
{
    public static StageCamera Instance { get; private set; }

    [Header("View")]
    [Tooltip("Downward tilt in degrees. 0 looks straight at the wall (the floor is seen edge-on).")]
    [Range(0f, 60f)] public float pitch = 0f;
    [Tooltip("Empty space around the framed parts, as a fraction of the view size.")]
    [Range(0f, 0.5f)] public float padding = 0.12f;
    [Tooltip("Smallest visible height in metres, so a small set is not blown up to fill the screen.")]
    public float minViewHeight = 1.5f;
    [Tooltip("Metres between the camera and the front edge of the floor. Orthographic, so it does not change the " +
             "framing; kept small so the generated sounds stay audible.")]
    public float standoff = 1f;
    [Tooltip("Background colour, seen below the floor line and beyond the planes.")]
    public Color background = Color.black;

    [Header("Mini view (top-down)")]
    [Tooltip("Show the top-down mini view at start. M toggles it.")]
    public bool showMiniView = true;
    [Tooltip("Width of the mini view as a fraction of the screen width.")]
    [Range(0.1f, 0.5f)] public float miniViewWidth = 0.25f;
    [Tooltip("Gap in screen pixels between the mini view and the screen edges.")]
    public float miniViewMargin = 16f;
    [Tooltip("Border width in screen pixels around the mini view.")]
    public float miniBorder = 3f;
    [Tooltip("Border and caption colour of the mini view (light, to stand out against the black background).")]
    public Color miniBorderColor = new Color(0.75f, 0.8f, 0.88f, 0.95f);
    [Tooltip("Mini view background, seen beyond the floor in the top view.")]
    public Color miniBackground = Color.black;

    /// <summary>The main stage camera.</summary>
    public Camera Camera { get; private set; }
    /// <summary>The top-down mini view camera.</summary>
    public Camera MiniCamera { get; private set; }
    /// <summary>The mini view is on screen.</summary>
    public bool MiniViewVisible => MiniCamera != null && MiniCamera.enabled;
    /// <summary>The mini view's rectangle in screen pixels (origin bottom-left), or empty when hidden.</summary>
    public Rect MiniViewPixelRect => MiniViewVisible ? MiniCamera.pixelRect : Rect.zero;

    Bounds _framed;            // what the last Frame call framed, kept for an aspect change
    Vector2Int _screen;        // screen size the cameras were last laid out for
    GameObject _miniFrame;     // overlay canvas with the mini view border
    RectTransform[] _borders;  // bottom, top, left, right
    RectTransform _caption;

    void Awake()
    {
        Instance = this;
        Camera = GetComponent<Camera>();
        Camera.orthographic = true;
        Camera.clearFlags = CameraClearFlags.SolidColor;
        Camera.backgroundColor = background;
        if (!CompareTag("MainCamera")) Debug.LogWarning("StageCamera: tag this camera MainCamera.", this);
        if (GetComponent<AudioListener>() == null) gameObject.AddComponent<AudioListener>();
        BuildMiniView();
    }

    void OnDestroy()
    {
        if (Instance == this) Instance = null;
        if (_miniFrame != null) Destroy(_miniFrame);
    }

    void Start()
    {
        FrameAll();
        SetMiniView(showMiniView);
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
    }

    void Update()
    {
        if (_screen.x != Screen.width || _screen.y != Screen.height) Layout();
        if (HUD.IsPaused) return;
        if (InputBridge.ReframePressed()) FrameAll();
        if (InputBridge.MiniViewTogglePressed()) SetMiniView(!MiniViewVisible);
    }

    // ---------- Framing ----------

    /// <summary>Frames the work content (Assembly Area and the pieces) plus every part now on the stage.</summary>
    public void FrameAll()
    {
        Bounds b = WorkPlanes.Instance != null ? WorkPlanes.Instance.ContentBounds : WorkPlanes.TargetBounds(null);
        int ignore = LayerMask.NameToLayer("Ignore Raycast"); // outlines and ghosts
        foreach (Pickable p in FindObjectsByType<Pickable>())
        {
            if (!p.isActiveAndEnabled) continue;
            foreach (Renderer r in p.GetComponentsInChildren<Renderer>())
                if (r.enabled && r.gameObject.layer != ignore) b.Encapsulate(r.bounds);
        }
        Frame(b);
    }

    /// <summary>Points the camera at the content from the front, tilted by pitch, and sizes the orthographic view to fit it.</summary>
    public void Frame(Bounds content)
    {
        _framed = content;
        WorkPlanes planes = WorkPlanes.Instance;
        float floorY = planes != null ? planes.FloorY : content.min.y;
        content.Encapsulate(new Vector3(content.center.x, floorY, content.center.z)); // the floor line is always in view

        Quaternion rotation = Quaternion.Euler(pitch, 0f, 0f);
        Vector3 right = rotation * Vector3.right, up = rotation * Vector3.up, forward = rotation * Vector3.forward;
        Project(content, right, out float minR, out float maxR);
        Project(content, up, out float minU, out float maxU);
        Project(content, forward, out float minF, out float maxF);

        float aspect = Mathf.Max(0.1f, Camera.aspect);
        float halfH = Mathf.Max((maxU - minU) * 0.5f, minViewHeight * 0.5f);
        float halfW = (maxR - minR) * 0.5f;
        float size = Mathf.Max(halfH, halfW / aspect) * (1f + padding);
        float centerU = (minU + maxU) * 0.5f;

        // Keep the floor line near the bottom instead of showing empty space below it.
        float floorU = Vector3.Dot(new Vector3(content.center.x, floorY, content.center.z), up);
        float wantedBottom = floorU - size * padding;
        if (centerU - size < wantedBottom) centerU = wantedBottom + size;

        // In front of everything: the content and the floor's front edge.
        float nearest = minF, farthest = maxF;
        if (planes != null)
        {
            Project(planes.FloorBounds, forward, out float floorMin, out float floorMax);
            Project(planes.WallBounds, forward, out float wallMin, out float wallMax);
            nearest = Mathf.Min(nearest, floorMin);
            farthest = Mathf.Max(farthest, Mathf.Max(floorMax, wallMax));
        }
        nearest -= standoff;

        transform.SetPositionAndRotation(right * ((minR + maxR) * 0.5f) + up * centerU + forward * nearest, rotation);
        Camera.orthographicSize = size;
        Camera.nearClipPlane = 0.01f;
        Camera.farClipPlane = farthest - nearest + 10f;
        FrameMini(content);
    }

    static void Project(Bounds b, Vector3 axis, out float min, out float max)
    {
        min = float.MaxValue;
        max = float.MinValue;
        for (int i = 0; i < 8; i++)
        {
            Vector3 corner = b.center + Vector3.Scale(b.extents,
                new Vector3((i & 1) == 0 ? -1f : 1f, (i & 2) == 0 ? -1f : 1f, (i & 4) == 0 ? -1f : 1f));
            float d = Vector3.Dot(corner, axis);
            min = Mathf.Min(min, d);
            max = Mathf.Max(max, d);
        }
    }

    /// <summary>Re-lays out both cameras for a new screen size, keeping what was framed.</summary>
    void Layout()
    {
        _screen = new Vector2Int(Screen.width, Screen.height);
        if (_framed.size != Vector3.zero) Frame(_framed);
    }

    // ---------- Mini view ----------

    void BuildMiniView()
    {
        var go = new GameObject("Mini View Camera");
        go.transform.SetParent(transform, false);
        MiniCamera = go.AddComponent<Camera>();
        MiniCamera.orthographic = true;
        MiniCamera.clearFlags = CameraClearFlags.SolidColor;
        MiniCamera.backgroundColor = miniBackground;
        MiniCamera.depth = Camera.depth + 1f;
        int ui = LayerMask.NameToLayer("UI");
        MiniCamera.cullingMask = ui >= 0 ? ~(1 << ui) : ~0;
        var data = go.AddComponent<UniversalAdditionalCameraData>();
        data.renderPostProcessing = false;
        data.renderShadows = true;

        // Border: four bars just outside the camera rectangle, on an overlay canvas in screen pixels.
        _miniFrame = new GameObject("Mini View Frame", typeof(Canvas));
        var canvas = _miniFrame.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = -2; // under the HUD and the parts tray
        _borders = new RectTransform[4];
        for (int i = 0; i < 4; i++)
        {
            var bar = new GameObject("Border", typeof(RectTransform), typeof(Image));
            var rt = (RectTransform)bar.transform;
            rt.SetParent(_miniFrame.transform, false);
            rt.anchorMin = rt.anchorMax = Vector2.zero;
            rt.pivot = Vector2.zero;
            var image = bar.GetComponent<Image>();
            image.color = miniBorderColor;
            image.raycastTarget = false;
            _borders[i] = rt;
        }
        Label(_miniFrame.transform);
    }

    /// <summary>Small "TOP VIEW (M)" caption above the mini view.</summary>
    void Label(Transform parent)
    {
        var go = new GameObject("Caption", typeof(RectTransform), typeof(Text));
        var rt = (RectTransform)go.transform;
        rt.SetParent(parent, false);
        rt.anchorMin = rt.anchorMax = Vector2.zero;
        rt.pivot = new Vector2(1f, 0f);
        rt.sizeDelta = new Vector2(320f, 24f);
        var t = go.GetComponent<Text>();
        t.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        t.fontSize = 14;
        t.alignment = TextAnchor.LowerRight;
        t.color = miniBorderColor;
        t.text = "TOP VIEW (M)   ↑ wall";
        t.raycastTarget = false;
        _caption = rt;
    }

    public void SetMiniView(bool on)
    {
        if (MiniCamera == null) return;
        MiniCamera.enabled = on;
        if (_miniFrame != null) _miniFrame.SetActive(on);
    }

    /// <summary>
    /// Looks straight down on the content and the wall line, from above. The view's top is the wall (+Z), right is +X.
    /// The rectangle in the bottom-right corner gets the content's width-to-depth ratio, within limits.
    /// </summary>
    void FrameMini(Bounds content)
    {
        if (MiniCamera == null) return;
        WorkPlanes planes = WorkPlanes.Instance;
        if (planes != null) content.Encapsulate(new Vector3(content.center.x, content.center.y, planes.WallZ));

        float width = Mathf.Max(0.5f, content.size.x);
        float depth = Mathf.Max(0.5f, content.size.z);
        float screenAspect = Screen.width / (float)Mathf.Max(1, Screen.height);
        float w = miniViewWidth;
        float h = Mathf.Clamp(w * screenAspect * (depth / width) * 1.15f, 0.12f, 0.45f);
        float mx = miniViewMargin / Mathf.Max(1, Screen.width), my = miniViewMargin / Mathf.Max(1, Screen.height);
        MiniCamera.rect = new Rect(1f - w - mx, my, w, h);

        float aspect = Mathf.Max(0.1f, MiniCamera.aspect);
        MiniCamera.orthographicSize = Mathf.Max(depth * 0.5f, width * 0.5f / aspect) * (1f + padding);
        float top = Mathf.Max(content.max.y, planes != null ? planes.WallBounds.max.y : content.max.y) + 5f;
        MiniCamera.transform.SetPositionAndRotation(new Vector3(content.center.x, top, content.center.z), Quaternion.Euler(90f, 0f, 0f));
        MiniCamera.nearClipPlane = 0.01f;
        MiniCamera.farClipPlane = top - (planes != null ? planes.FloorY : content.min.y) + 5f;

        // Border bars around the pixel rectangle: bottom, top, left, right; then the caption.
        Rect px = MiniCamera.pixelRect;
        float b = miniBorder;
        Place(_borders[0], px.xMin - b, px.yMin - b, px.width + 2f * b, b);
        Place(_borders[1], px.xMin - b, px.yMax, px.width + 2f * b, b);
        Place(_borders[2], px.xMin - b, px.yMin, b, px.height);
        Place(_borders[3], px.xMax, px.yMin, b, px.height);
        if (_caption != null) _caption.anchoredPosition = new Vector2(px.xMax, px.yMax + b + 2f);
    }

    static void Place(RectTransform rt, float x, float y, float w, float h)
    {
        rt.anchoredPosition = new Vector2(x, y);
        rt.sizeDelta = new Vector2(w, h);
    }
}
