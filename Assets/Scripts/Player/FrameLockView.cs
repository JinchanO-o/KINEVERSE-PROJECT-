using UnityEngine;

/// <summary>
/// The two view modes, toggled with L.
/// Walk mode: WASD and mouse look as usual, the cursor is locked and items are aimed at with the screen centre.
/// Frame-lock mode: the character and the view stop, the cursor is free and items are aimed at and dragged with it
/// (PlayerInteractor uses Camera.ScreenPointToRay). Optionally the camera glides back and up until the assembly
/// area (AssemblyArea plus the items around it) fills the frame, and glides back to the eyes when L is pressed again.
/// Nothing jumps on either switch: the look is frozen where it is, and the camera always eases from its current pose.
/// Owns the cursor while playing (HUD owns it while paused): locked in walk mode; free, or confined to the window
/// while dragging, in frame-lock mode, with an open hand over an item and a closed hand while dragging.
/// Attach to the Player root next to PlayerController and PlayerInteractor (PlayerInteractor adds it if missing).
/// </summary>
[DefaultExecutionOrder(50)] // LateUpdate after PlayerController has placed the head this frame
public class FrameLockView : MonoBehaviour
{
    public static FrameLockView Instance { get; private set; }

    [Header("References")]
    public PlayerController player;
    public PlayerInteractor interactor;
    [Tooltip("Area to frame. Found in the scene if empty; without one the camera stays where it is.")]
    public AssemblyArea area;

    [Header("Framing")]
    [Tooltip("Glide the camera back and up so the whole assembly area fits in the frame. Off: the camera stays exactly where it was.")]
    public bool moveCameraToFrame = true;
    [Tooltip("Downward angle of the framing view in degrees. The view keeps the player's facing direction.")]
    [Range(15f, 89f)] public float framePitch = 50f;
    [Tooltip("Extra room around the framed bounds: 1 = touching the edge of the frame.")]
    [Range(1f, 1.5f)] public float framePadding = 1.08f;
    [Tooltip("Items whose centre lies within this many metres of the area are framed too.")]
    public float includeItemsWithin = 6f;
    [Tooltip("The framing camera stays below this height in metres (e.g. under the ceiling). 0 = no limit.")]
    public float maxCameraHeight = 3.6f;
    [Tooltip("Seconds the camera takes to glide in or out of the framing view.")]
    public float transitionSeconds = 0.6f;

    [Header("Frame-lock mode")]
    [Tooltip("Hide the first-person hands while the view is frame-locked (the hand cursor takes their place).")]
    public bool hideHands = true;
    [Tooltip("The hands object to hide. If empty: the HandController's object, or else the camera child named \"Hand Rig\".")]
    public GameObject handsRoot;
    [Tooltip("Show an open hand cursor over items and a closed hand while dragging.")]
    public bool handCursor = true;
    [Tooltip("Extra metres of reach beyond the farthest corner of the framed bounds.")]
    public float reachMargin = 1f;

    /// <summary>Frame-lock mode is on (also while the camera is still gliding in or out).</summary>
    public bool IsActive { get; private set; }
    /// <summary>The camera is gliding between the eyes and the framing view.</summary>
    public bool IsTransitioning => _t < 1f;
    /// <summary>Reach to use in frame-lock mode: camera to the farthest corner of the framed bounds, plus a margin.</summary>
    public float FrameReach { get; private set; }
    /// <summary>World centre of the framed bounds (for depth-of-field focus).</summary>
    public Vector3 FrameCenter { get; private set; }

    Camera _camera;
    GameObject _hands;
    Quaternion _cameraRestRotation;

    // Glide: from the pose at the moment of the switch to the goal pose (framing view, or the eyes).
    float _t = 1f;
    Vector3 _fromPos, _goalPos;
    Quaternion _fromRot, _goalRot;
    float _fromFov;
    bool _returning; // gliding back to the eyes; the player is released when it lands

    enum CursorLook { Default, Open, Closed }
    CursorLook _cursorLook = CursorLook.Default;
    static Texture2D s_open, s_closed;

    void Awake()
    {
        Instance = this;
        if (player == null) player = GetComponent<PlayerController>();
        if (interactor == null) interactor = GetComponent<PlayerInteractor>();
        _camera = player.playerCamera != null ? player.playerCamera : player.GetComponentInChildren<Camera>();
        _cameraRestRotation = _camera.transform.localRotation;
        if (handsRoot != null) _hands = handsRoot;
        else
        {
            // The HandController's object, or else the camera child named "Hand Rig".
            var hands = player.GetComponentInChildren<HandController>(true);
            Transform rig = _camera.transform.Find("Hand Rig");
            _hands = hands != null ? hands.gameObject : rig != null ? rig.gameObject : null;
        }
    }

    void OnDestroy()
    {
        if (Instance == this) Instance = null;
    }

    void Update()
    {
        if (HUD.IsPaused)
        {
            SetCursorLook(CursorLook.Default);
            return;
        }
        if (InputBridge.ViewModeTogglePressed()) SetActive(!IsActive);
        ApplyCursorState();
    }

    void LateUpdate()
    {
        if (!IsActive && !_returning) return;
        float dt = Time.deltaTime;
        if (dt <= 0f) return; // paused

        if (_returning)
        {
            // The eyes are the goal; they are recomputed each frame in case the body settled meanwhile.
            _goalPos = player.head.TransformPoint(player.CameraRestLocal);
            _goalRot = player.head.rotation * _cameraRestRotation;
        }

        _t = transitionSeconds > 0f ? Mathf.Min(1f, _t + dt / transitionSeconds) : 1f;
        float k = Mathf.SmoothStep(0f, 1f, _t);
        Transform cam = _camera.transform;
        cam.SetPositionAndRotation(Vector3.Lerp(_fromPos, _goalPos, k), Quaternion.Slerp(_fromRot, _goalRot, k));
        _camera.fieldOfView = Mathf.Lerp(_fromFov, player.baseFov, k);

        if (_returning && _t >= 1f)
        {
            _returning = false;
            player.FrameLocked = false; // PlayerController takes the camera back at exactly this pose
            if (_hands != null) _hands.SetActive(true);
        }
    }

    /// <summary>Switches frame-lock mode on or off. Any grab or edit in progress ends first.</summary>
    public void SetActive(bool on)
    {
        if (on == IsActive) return;
        if (interactor != null) interactor.ReleaseAll();
        IsActive = on;

        Transform cam = _camera.transform;
        _fromPos = cam.position;
        _fromRot = cam.rotation;
        _fromFov = _camera.fieldOfView;
        _t = 0f;

        if (on)
        {
            _returning = false;
            player.FrameLocked = true;
            if (hideHands && _hands != null) _hands.SetActive(false);
            ComputeFrame(out _goalPos, out _goalRot);
        }
        else
        {
            _returning = true; // LateUpdate glides back to the eyes, then releases the player
        }
        ApplyCursorState();
    }

    /// <summary>
    /// Goal pose of the framing view: the bounds of the area and nearby items, seen from framePitch along the
    /// player's facing direction, from the closest distance at which all 8 corners of the bounds fit inside the
    /// view (the exact form of distance = radius / tan(fov / 2) for a box). Also sets FrameReach and FrameCenter.
    /// </summary>
    void ComputeFrame(out Vector3 position, out Quaternion rotation)
    {
        position = _camera.transform.position;
        rotation = _camera.transform.rotation;

        if (area == null) area = AssemblyArea.Instance != null ? AssemblyArea.Instance : FindAnyObjectByType<AssemblyArea>();
        bool hasBounds = FramedBounds(out Bounds bounds);
        FrameCenter = hasBounds ? bounds.center : position + _camera.transform.forward * 3f;

        if (moveCameraToFrame && hasBounds)
        {
            Vector3 flat = Vector3.ProjectOnPlane(_camera.transform.forward, Vector3.up);
            if (flat.sqrMagnitude < 0.001f) flat = Vector3.ProjectOnPlane(player.transform.forward, Vector3.up);
            float yaw = Quaternion.LookRotation(flat.normalized, Vector3.up).eulerAngles.y;

            float pitch = framePitch;
            float distance = FitDistance(bounds, Quaternion.Euler(pitch, yaw, 0f));
            if (maxCameraHeight > 0f)
            {
                // Under the ceiling: flatten the view rather than poke through it (a flatter view needs a new fit).
                for (int i = 0; i < 4; i++)
                {
                    float room = maxCameraHeight - bounds.center.y;
                    if (room <= 0f) { pitch = 0f; break; }
                    if (distance * Mathf.Sin(pitch * Mathf.Deg2Rad) <= room) break;
                    pitch = Mathf.Min(pitch, Mathf.Asin(Mathf.Clamp01(room / distance)) * Mathf.Rad2Deg);
                    distance = FitDistance(bounds, Quaternion.Euler(pitch, yaw, 0f));
                }
            }

            rotation = Quaternion.Euler(pitch, yaw, 0f);
            position = bounds.center - rotation * Vector3.forward * distance;
        }

        float farthest = 0f;
        if (hasBounds)
        {
            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = bounds.center + Vector3.Scale(bounds.extents,
                    new Vector3((i & 1) == 0 ? -1f : 1f, (i & 2) == 0 ? -1f : 1f, (i & 4) == 0 ? -1f : 1f));
                farthest = Mathf.Max(farthest, Vector3.Distance(position, corner));
            }
        }
        float walkReach = interactor != null ? interactor.reach : 10f;
        FrameReach = Mathf.Max(walkReach, farthest + reachMargin);
    }

    /// <summary>
    /// Smallest distance from the bounds centre, back along the view direction, at which every corner of the bounds
    /// lies inside both the vertical and the horizontal field of view (shrunk by framePadding).
    /// For a corner at offset o from the centre: d >= |o.x| / tan(hFov/2) - o.z and d >= |o.y| / tan(vFov/2) - o.z.
    /// </summary>
    float FitDistance(Bounds bounds, Quaternion view)
    {
        float tanV = Mathf.Tan(_camera.fieldOfView * 0.5f * Mathf.Deg2Rad) / framePadding;
        float tanH = Mathf.Tan(_camera.fieldOfView * 0.5f * Mathf.Deg2Rad) * _camera.aspect / framePadding;
        Vector3 right = view * Vector3.right, up = view * Vector3.up, forward = view * Vector3.forward;
        float distance = _camera.nearClipPlane;
        for (int i = 0; i < 8; i++)
        {
            Vector3 o = Vector3.Scale(bounds.extents,
                new Vector3((i & 1) == 0 ? -1f : 1f, (i & 2) == 0 ? -1f : 1f, (i & 4) == 0 ? -1f : 1f));
            float z = Vector3.Dot(o, forward);
            distance = Mathf.Max(distance,
                Mathf.Abs(Vector3.Dot(o, right)) / tanH - z,
                Mathf.Abs(Vector3.Dot(o, up)) / tanV - z);
        }
        return distance;
    }

    /// <summary>The assembly area plus the visual bounds of every item whose centre is near it.</summary>
    bool FramedBounds(out Bounds bounds)
    {
        bounds = default;
        if (area == null) return false;
        bounds = area.Bounds;
        foreach (Pickable p in FindObjectsByType<Pickable>())
        {
            if (!p.isActiveAndEnabled) continue;
            if (area.Bounds.SqrDistance(p.Center) > includeItemsWithin * includeItemsWithin) continue;
            foreach (Renderer r in p.GetComponentsInChildren<Renderer>())
                if (r.enabled && !AssemblyBounds.IsOutline(r.transform)) bounds.Encapsulate(r.bounds);
        }
        return true;
    }

    // ---------- Cursor ----------

    /// <summary>
    /// Sets the cursor for the current mode while playing: locked and hidden in walk mode; visible in frame-lock
    /// mode, confined to the window while an item is dragged or turned so it cannot leave mid-drag.
    /// HUD calls this when the game resumes. Without a FrameLockView the cursor is simply locked.
    /// </summary>
    public static void ApplyCursorState()
    {
        FrameLockView v = Instance;
        if (v == null || !v.IsActive)
        {
            SetLock(CursorLockMode.Locked, false);
            if (v != null) v.SetCursorLook(CursorLook.Default);
            return;
        }

        bool dragging = v.interactor != null && v.interactor.IsDragging;
        SetLock(dragging ? CursorLockMode.Confined : CursorLockMode.None, true);
        if (!v.handCursor) return;
        bool hover = v.interactor != null && v.interactor.Target != null;
        v.SetCursorLook(dragging ? CursorLook.Closed : hover ? CursorLook.Open : CursorLook.Default);
    }

    static void SetLock(CursorLockMode mode, bool visible)
    {
        if (Cursor.lockState != mode) Cursor.lockState = mode;
        if (Cursor.visible != visible) Cursor.visible = visible;
    }

    void SetCursorLook(CursorLook look)
    {
        if (look == _cursorLook) return;
        _cursorLook = look;
        if (look == CursorLook.Default)
        {
            Cursor.SetCursor(null, Vector2.zero, CursorMode.Auto);
            return;
        }
        if (s_open == null) s_open = HandCursorTexture(false);
        if (s_closed == null) s_closed = HandCursorTexture(true);
        Cursor.SetCursor(look == CursorLook.Closed ? s_closed : s_open, new Vector2(16f, 14f), CursorMode.Auto);
    }

    /// <summary>
    /// A 32 x 32 hand drawn from capsules and a rounded palm: white with a dark outline, anti-aliased.
    /// Open: four spread fingers and a thumb. Closed: short curled fingers (a fist).
    /// </summary>
    static Texture2D HandCursorTexture(bool closed)
    {
        const int size = 32;
        // Shapes in image space (x right, y down): capsules (ax, ay, bx, by, radius).
        float[,] capsules = closed
            ? new float[,] { { 11, 11, 11, 15, 2.3f }, { 15, 10, 15, 15, 2.3f }, { 19, 10, 19, 15, 2.3f }, { 23, 12, 23, 16, 2f }, { 8, 17, 13, 18, 2.3f } }
            : new float[,] { { 11, 5, 11, 15, 2.1f }, { 15, 3, 15, 15, 2.1f }, { 19, 4, 19, 15, 2.1f }, { 23, 7, 23, 16, 1.9f }, { 6, 14, 10, 20, 2.2f } };
        Vector2 palmMin = new Vector2(9f, closed ? 13f : 14f), palmMax = new Vector2(25f, 27f);
        const float palmRadius = 3.5f, outline = 1.4f;

        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
        var fill = new Color(1f, 1f, 1f, 1f);
        var edge = new Color(0.08f, 0.08f, 0.1f, 1f);
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            var p = new Vector2(x + 0.5f, y + 0.5f);
            float d = RoundedBoxDistance(p, palmMin, palmMax, palmRadius);
            for (int i = 0; i < capsules.GetLength(0); i++)
                d = Mathf.Min(d, CapsuleDistance(p, new Vector2(capsules[i, 0], capsules[i, 1]),
                                                 new Vector2(capsules[i, 2], capsules[i, 3]), capsules[i, 4]));
            Color c;
            if (d <= 0f) c = Color.Lerp(fill, edge, Mathf.Clamp01(d + 1f)); // a 1 px edge just inside the shape
            else c = new Color(edge.r, edge.g, edge.b, Mathf.Clamp01(outline - d));
            tex.SetPixel(x, size - 1 - y, c); // textures run bottom-up
        }
        tex.Apply();
        return tex;
    }

    static float CapsuleDistance(Vector2 p, Vector2 a, Vector2 b, float r)
    {
        Vector2 ab = b - a;
        float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / Mathf.Max(1e-5f, ab.sqrMagnitude));
        return Vector2.Distance(p, a + ab * t) - r;
    }

    static float RoundedBoxDistance(Vector2 p, Vector2 min, Vector2 max, float r)
    {
        Vector2 c = (min + max) * 0.5f, half = (max - min) * 0.5f - Vector2.one * r;
        Vector2 q = new Vector2(Mathf.Abs(p.x - c.x) - half.x, Mathf.Abs(p.y - c.y) - half.y);
        return new Vector2(Mathf.Max(q.x, 0f), Mathf.Max(q.y, 0f)).magnitude + Mathf.Min(Mathf.Max(q.x, q.y), 0f) - r;
    }
}
