using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;

/// <summary>
/// Auto-hiding parts bar on the left edge of the screen, built in code at runtime with uGUI (like HUD, sharing its
/// EventSystem). Once AssemblyManager has bound the loose pieces (AssemblyManager.PiecesReady) it renders one
/// thumbnail per piece from the real model, hides every piece, and shows one slot each in recipe order with its
/// Vietnamese name. Slots are available (bright), placed (dimmed, white tick) or assembled (green tick).
/// Dragging an available slot out (LMB) carries a faded thumbnail with the cursor; releasing over the play area puts the
/// piece exactly at the drop point on the plane through the Assembly Area that faces the camera, standing on the floor
/// and clear of other items, with a quick grow-in and a sound, and selects it. Releasing over the bar or outside the
/// window cancels. Releasing a held piece that is not joined to anything over the bar puts it back.
/// P opens the bar in the middle of the screen, and P again closes it, unless pinned.
/// Clicks on it never reach the scene (see BlocksScene).
/// Put on any object (e.g. a "Part Tray" object next to the HUD).
/// </summary>
[DefaultExecutionOrder(50)] // after PlayerInteractor, so a release this frame is already reflected in Held
public class PartTray : MonoBehaviour
{
    public static PartTray Instance { get; private set; }
    /// <summary>The cursor is over the bar (its visible part, including the thin strip when hidden).</summary>
    public static bool IsPointerOver => Instance != null && Instance._pointerOver;
    /// <summary>Scene input must be ignored: the cursor is over the bar, or a slot is being dragged out of it.</summary>
    public static bool BlocksScene => Instance != null && (Instance._pointerOver || Instance._drag != null);

    public enum SlotState { Available, Placed, Assembled }

    [Header("References")]
    [Tooltip("Binds the loose pieces. Auto-found if empty.")]
    public AssemblyManager manager;
    [Tooltip("Supplies the held piece (for putting it back). Auto-found if empty.")]
    public PlayerInteractor interactor;
    [Tooltip("Camera the drop point is aimed with. Empty: the StageCamera, else Camera.main.")]
    public Camera stageCamera;

    [Header("Bar")]
    [Tooltip("Width of the bar in reference pixels (1920 x 1080).")]
    public float width = 180f;
    [Tooltip("Gap above and below the bar in reference pixels.")]
    public float verticalMargin = 36f;
    [Tooltip("Width of the strip that stays visible while the bar is hidden, in reference pixels.")]
    public float peek = 6f;
    
    
    
    
    
    
    [Tooltip("Start with the bar pinned open.")]
    public bool pinned;

    [Header("Slots")]
    [Tooltip("Thumbnail render size in pixels.")]
    public int thumbnailSize = 160;
    [Tooltip("Thumbnail view: degrees looking down onto the model.")]
    public float thumbnailPitch = 18f;
    [Tooltip("Thumbnail view: degrees turned around the vertical, for a three-quarter look.")]
    public float thumbnailYaw = -28f;
    [Tooltip("Largest slot height in reference pixels.")]
    public float slotHeight = 118f;

    [Header("Drop")]
    [Tooltip("Seconds a dropped piece takes to grow from nothing to full size.")]
    public float spawnSeconds = 0.15f;
    [Tooltip("Opacity of the thumbnail that follows the cursor while dragging out of the bar.")]
    [Range(0.1f, 1f)] public float dragGhostAlpha = 0.6f;
    [Tooltip("Size of that thumbnail in reference pixels.")]
    public float dragGhostSize = 110f;
    [Tooltip("Gap in metres kept between a dropped piece and the floor or the items it is lifted clear of.")]
    public float dropSkin = 0.005f;

    [Header("Colours")]
    public Color panelColor = new Color(0.09f, 0.1f, 0.12f, 0.9f);
    public Color accentColor = new Color(0.55f, 0.85f, 1f, 0.9f);
    public Color slotColor = new Color(1f, 1f, 1f, 0.07f);
    public Color slotHoverColor = new Color(0.55f, 0.85f, 1f, 0.25f);
    public Color assembledColor = new Color(0.3f, 0.86f, 0.45f, 1f);

    /// <summary>A piece the tray holds: its thumbnail and name, and the AssemblyPiece that tracks its current unit.</summary>
    class Slot
    {
        public string displayName;
        public AssemblyPiece anchor;                 // any piece of the original unit; anchor.Unit is the unit now
        public HashSet<AssemblyPiece> own;           // the original unit's pieces
        public RenderTexture thumbnail;
        public PartTraySlot view;
        public SlotState state = SlotState.Available;
        public int recipeIndex, inputIndex;          // assembly order
        public AssemblyUnit Unit => anchor != null ? anchor.Unit : null;
    }

    static readonly Dictionary<string, string> DisplayNames = new Dictionary<string, string>
    {
        { "tru_cau", "Trụ cầu" },
        { "than_rong", "Thân rồng" },
        { "duoi_rong", "Đuôi rồng" },
        { "dau_rong", "Đầu rồng" },
        { "mat_cau", "Mặt cầu" },
    };

    readonly List<Slot> _slots = new List<Slot>();
    RectTransform _canvas, _panel, _list, _tab;
    Image _pinImage;
    Text _pinLabel, _emptyLabel;
    RawImage _ghost;
    Slot _drag;
    Pickable _heldLastFrame;
    bool _pointerOver, _open;
    // Until the cursor first moves, its position is unknown (the Input System reports 0, 0, the left edge),
    // so the edge does not open the bar before then.
    bool _cursorMoved;
    Vector2 _firstMouse = new Vector2(float.NaN, float.NaN);
    
    Sprite _tick;
    static readonly Collider[] s_overlaps = new Collider[64];

    void Awake()
    {
        Instance = this;
    }

    void OnDestroy()
    {
        if (Instance == this) Instance = null;
        if (manager != null) manager.PiecesReady -= Setup;
        foreach (Slot s in _slots)
            if (s.thumbnail != null) s.thumbnail.Release();
    }

    void Start()
    {
        if (manager == null) manager = AssemblyManager.Instance != null ? AssemblyManager.Instance : FindAnyObjectByType<AssemblyManager>();
        if (interactor == null) interactor = FindAnyObjectByType<PlayerInteractor>();
        if (stageCamera == null) stageCamera = StageCamera.Instance != null ? StageCamera.Instance.Camera : Camera.main;
        if (UnityEngine.EventSystems.EventSystem.current == null && FindAnyObjectByType<UnityEngine.EventSystems.EventSystem>() == null)
            Debug.LogWarning("PartTray: no EventSystem in the scene (the HUD builds one), so the slots cannot be clicked.", this);

        BuildUi();
        _open = pinned;
        
        ApplySlide();

        if (manager == null)
        {
            Debug.LogWarning("PartTray: no AssemblyManager in the scene, so the bar stays empty.", this);
            return;
        }
        if (manager.IsReady) Setup();
        else manager.PiecesReady += Setup;
    }

    void Update()
    {
        Vector2 mouse = InputBridge.MousePosition();
        if (!_cursorMoved)
        {
            if (float.IsNaN(_firstMouse.x)) _firstMouse = mouse;
            else if ((mouse - _firstMouse).sqrMagnitude > 0.25f) _cursorMoved = true;
        }
        bool inWindow = _cursorMoved && mouse.x >= 0f && mouse.y >= 0f && mouse.x < Screen.width && mouse.y < Screen.height;
        // The bar's rectangle on screen: only its thin strip while hidden, all of it while shown.
        _pointerOver = inWindow && ((_panel != null && _panel.gameObject.activeSelf && RectTransformUtility.RectangleContainsScreenPoint(_panel, mouse, null)) || (_tab != null && RectTransformUtility.RectangleContainsScreenPoint(_tab, mouse, null)));

        if (HUD.IsPaused)
        {
            CancelDrag();
            _heldLastFrame = null;
            return;
        }

        UpdateVisibility(mouse, inWindow);
        UpdateDrag(mouse, inWindow);
        UpdatePutBack();
        RefreshSlots();
    }

    // ---------- Showing and hiding ----------

void UpdateVisibility(Vector2 mouse, bool inWindow)
    {
        // P shows or hides the bar in the middle of the screen; the cursor position does not.
        if (InputBridge.PartsTogglePressed()) ToggleOpen();
        ApplySlide();
    }

void ApplySlide()
    {
        if (_panel != null && _panel.gameObject.activeSelf != _open) _panel.gameObject.SetActive(_open);
    }

    void TogglePin()
    {
        pinned = !pinned;
        if (pinned) _open = true;
        RefreshPin();
    }

/// <summary>The tab on the left edge: opens the bar in the middle of the screen, or closes it (and unpins it).</summary>
    void ToggleOpen()
    {
        if (pinned) { pinned = false; RefreshPin(); }
        _open = !_open;
    }


    void RefreshPin()
    {
        if (_pinImage != null) _pinImage.color = pinned ? accentColor : new Color(1f, 1f, 1f, 0.12f);
        if (_pinLabel != null)
        {
            _pinLabel.text = pinned ? "PINNED" : "PIN";
            _pinLabel.color = pinned ? new Color(0.05f, 0.08f, 0.1f, 1f) : new Color(1f, 1f, 1f, 0.85f);
        }
    }

    // ---------- Setup ----------

    /// <summary>
    /// Called once AssemblyManager has bound every loose piece: one slot per piece in recipe order, thumbnails rendered
    /// from the models, then every piece hidden until it is dragged out.
    /// </summary>
    void Setup()
    {
        if (manager != null) manager.PiecesReady -= Setup;
        foreach (Pickable p in manager.LoosePieces)
        {
            AssemblyUnit unit = p != null ? p.GetComponent<AssemblyUnit>() : null;
            AssemblyPiece anchor = unit != null ? unit.Anchor : null;
            if (anchor == null) continue;
            var slot = new Slot { anchor = anchor, own = new HashSet<AssemblyPiece>(unit.Pieces) };
            RecipePosition(anchor.templateNode, out slot.recipeIndex, out slot.inputIndex);
            slot.displayName = DisplayName(anchor.templateNode, slot.inputIndex, unit.name);
            _slots.Add(slot);
        }
        // Assembly order: the AssemblyManager's recipe list, then each recipe's input order (the order its joints
        // chain the pieces, so Mặt cầu 1 joins Mặt cầu 2, 2 joins 3, and so on).
        _slots.Sort((a, b) => a.recipeIndex != b.recipeIndex
            ? a.recipeIndex.CompareTo(b.recipeIndex)
            : a.inputIndex.CompareTo(b.inputIndex));

        int layer = FreeLayer();
        foreach (Slot s in _slots) s.thumbnail = RenderThumbnail(s.Unit, layer);
        foreach (Slot s in _slots) s.Unit.gameObject.SetActive(false);

        for (int i = 0; i < _slots.Count; i++) _slots[i].view = BuildSlot(i, _slots[i]);
        if (_emptyLabel != null) _emptyLabel.gameObject.SetActive(_slots.Count == 0);
        RefreshSlots();
        Debug.Log($"PartTray: {_slots.Count} parts in the tray.", this);
    }

    /// <summary>
    /// Where this template node is an input: the index of its recipe in the manager's list and its input index there.
    /// Both int.MaxValue when no recipe names it.
    /// </summary>
    void RecipePosition(string node, out int recipeIndex, out int inputIndex)
    {
        for (int i = 0; i < manager.recipes.Count; i++)
        {
            AssemblyRecipe r = manager.recipes[i];
            if (r == null) continue;
            for (int j = 0; j < r.inputs.Count; j++)
            {
                if (r.inputs[j].fromRecipe != null || r.inputs[j].templateNode != node) continue;
                recipeIndex = i;
                inputIndex = j;
                return;
            }
        }
        recipeIndex = inputIndex = int.MaxValue;
    }

    /// <summary>
    /// Vietnamese name from the template node, without Blender's ".001" or a "_2" suffix: tru_cau → Trụ cầu,
    /// than_rong → Thân rồng, and so on. The deck pieces are numbered by their input order in the deck recipe
    /// (mat_cau_N → Mặt cầu N), which is the order they chain in. Unknown names fall back to the object's name.
    /// </summary>
    static string DisplayName(string node, int inputIndex, string fallback)
    {
        if (string.IsNullOrEmpty(node)) return fallback;
        string baseName = node;
        int number = 0;
        int dot = node.LastIndexOf('.');
        int underscore = node.LastIndexOf('_');
        if (dot > 0 && int.TryParse(node.Substring(dot + 1), out int copy))
        {
            baseName = node.Substring(0, dot);
            number = copy + 1;
        }
        else if (underscore > 0 && int.TryParse(node.Substring(underscore + 1), out int n))
        {
            baseName = node.Substring(0, underscore);
            number = n;
        }
        if (!DisplayNames.TryGetValue(baseName, out string vietnamese)) return fallback;
        if (baseName != "mat_cau") return vietnamese;
        if (inputIndex != int.MaxValue) number = inputIndex + 1;
        return $"{vietnamese} {Mathf.Max(1, number)}";
    }

    /// <summary>An unnamed user layer for the thumbnail renders, so only the piece being rendered is seen.</summary>
    static int FreeLayer()
    {
        for (int i = 31; i >= 8; i--)
            if (string.IsNullOrEmpty(LayerMask.LayerToName(i))) return i;
        return 31;
    }

    /// <summary>
    /// Renders the unit once into a transparent square RenderTexture with a temporary orthographic camera that sees only
    /// a temporary layer, from the stage camera's side turned a little for a three-quarter look.
    /// </summary>
    RenderTexture RenderThumbnail(AssemblyUnit unit, int layer)
    {
        if (unit == null) return null;
        Transform[] parts = unit.GetComponentsInChildren<Transform>(true);
        var layers = new int[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            layers[i] = parts[i].gameObject.layer;
            parts[i].gameObject.layer = layer;
        }

        var bounds = new Bounds();
        bool any = false;
        foreach (Renderer r in unit.GetComponentsInChildren<Renderer>())
        {
            if (!r.enabled) continue;
            if (any) bounds.Encapsulate(r.bounds);
            else { bounds = r.bounds; any = true; }
        }
        if (!any) bounds = new Bounds(unit.Pickable.Center, Vector3.one);

        var rt = new RenderTexture(thumbnailSize, thumbnailSize, 24, RenderTextureFormat.ARGB32)
        {
            name = "Thumbnail " + unit.name,
            antiAliasing = 4,
        };
        rt.Create();

        var go = new GameObject("Thumbnail Camera");
        var cam = go.AddComponent<Camera>();
        cam.enabled = false;
        cam.orthographic = true;
        cam.cullingMask = 1 << layer;
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = new Color(0f, 0f, 0f, 0f);
        cam.allowHDR = false; // keeps the alpha channel through URP's intermediate texture
        cam.allowMSAA = false;
        var data = go.AddComponent<UniversalAdditionalCameraData>();
        data.renderPostProcessing = false;
        data.renderShadows = false;

        Quaternion view = (stageCamera != null ? Quaternion.Euler(0f, stageCamera.transform.eulerAngles.y, 0f) : Quaternion.identity)
                          * Quaternion.Euler(thumbnailPitch, thumbnailYaw, 0f);
        Vector3 forward = view * Vector3.forward, right = view * Vector3.right, up = view * Vector3.up;
        float halfW = 0f, halfH = 0f;
        for (int i = 0; i < 8; i++)
        {
            Vector3 corner = bounds.extents;
            corner.Scale(new Vector3((i & 1) == 0 ? -1f : 1f, (i & 2) == 0 ? -1f : 1f, (i & 4) == 0 ? -1f : 1f));
            halfW = Mathf.Max(halfW, Mathf.Abs(Vector3.Dot(corner, right)));
            halfH = Mathf.Max(halfH, Mathf.Abs(Vector3.Dot(corner, up)));
        }
        float reach = bounds.extents.magnitude + 1f;
        cam.transform.SetPositionAndRotation(bounds.center - forward * reach, view);
        cam.orthographicSize = Mathf.Max(0.01f, Mathf.Max(halfW, halfH) * 1.08f);
        cam.nearClipPlane = 0.01f;
        cam.farClipPlane = reach * 2f + 1f;
        cam.aspect = 1f;
        cam.targetTexture = rt;
        cam.Render();
        cam.targetTexture = null;
        Destroy(go);

        for (int i = 0; i < parts.Length; i++)
            if (parts[i] != null) parts[i].gameObject.layer = layers[i];
        return rt;
    }

    // ---------- Slot states ----------

    SlotState StateOf(Slot s)
    {
        AssemblyUnit unit = s.Unit;
        if (unit == null) return SlotState.Assembled; // locked into a result model
        foreach (AssemblyPiece p in unit.Pieces)
            if (!s.own.Contains(p)) return SlotState.Assembled; // grouped with other parts
        return unit.gameObject.activeSelf ? SlotState.Placed : SlotState.Available;
    }

    void RefreshSlots()
    {
        foreach (Slot s in _slots)
        {
            if (s.view == null) continue;
            s.state = StateOf(s);
            bool available = s.state == SlotState.Available;
            bool assembled = s.state == SlotState.Assembled;
            PartTraySlot v = s.view;
            v.Background.color = available && v.Hovered && _drag == null ? slotHoverColor
                               : available ? slotColor : new Color(1f, 1f, 1f, 0.03f);
            if (v.Thumbnail != null)
                v.Thumbnail.color = new Color(1f, 1f, 1f, available ? (_drag == s ? 0.35f : 1f) : 0.3f);
            v.Label.color = assembled ? assembledColor : available ? new Color(1f, 1f, 1f, 0.95f) : new Color(1f, 1f, 1f, 0.45f);
            v.Tick.gameObject.SetActive(!available);
            v.Tick.color = assembled ? assembledColor : new Color(1f, 1f, 1f, 0.75f);
        }
    }

    // ---------- Dragging out ----------

    /// <summary>A left press on a slot: starts carrying its thumbnail if the piece is still in the tray.</summary>
    public void BeginDrag(int index)
    {
        if (HUD.IsPaused || _drag != null || index < 0 || index >= _slots.Count) return;
        Slot s = _slots[index];
        if (StateOf(s) != SlotState.Available || s.Unit == null) return;
        _drag = s;
        if (!pinned) _open = false; // closed while a piece is carried out, so it can be dropped on the play area
        if (_ghost != null)
        {
            _ghost.texture = s.thumbnail;
            _ghost.color = new Color(1f, 1f, 1f, dragGhostAlpha);
            _ghost.gameObject.SetActive(true);
            MoveGhost(InputBridge.MousePosition());
        }
    }

    void UpdateDrag(Vector2 mouse, bool inWindow)
    {
        if (_drag == null) return;
        MoveGhost(mouse);
        if (InputBridge.GrabHeld() && !InputBridge.GrabReleased()) return;

        Slot s = _drag;
        CancelDrag();
        if (!inWindow || _pointerOver) return; // over the bar or outside the window: the piece stays in the tray
        Drop(s, mouse);
    }

    void MoveGhost(Vector2 screen)
    {
        if (_ghost == null || _canvas == null) return;
        RectTransformUtility.ScreenPointToLocalPointInRectangle(_canvas, screen, null, out Vector2 local);
        ((RectTransform)_ghost.transform).anchoredPosition = local;
    }

    void CancelDrag()
    {
        _drag = null;
        if (_ghost != null) _ghost.gameObject.SetActive(false);
    }

    /// <summary>
    /// Puts the piece's centre where the cursor ray meets the plane facing the camera through the Assembly Area, lifts
    /// it onto the floor and clear of other items, grows it in and selects it.
    /// </summary>
    void Drop(Slot s, Vector2 screen)
    {
        AssemblyUnit unit = s.Unit;
        if (unit == null || stageCamera == null) return;
        Pickable p = unit.Pickable;

        WorkPlanes planes = WorkPlanes.Instance;
        AssemblyArea area = AssemblyArea.Instance;
        Vector3 planePoint = area != null ? area.transform.position : planes != null ? planes.ContentBounds.center : Vector3.zero;
        Vector3 normal = planes != null ? planes.WallNormal : -stageCamera.transform.forward;
        Ray ray = stageCamera.ScreenPointToRay(screen);
        Vector3 point = new Plane(normal, planePoint).Raycast(ray, out float enter) ? ray.GetPoint(enter) : planePoint;

        unit.gameObject.SetActive(true);
        Transform root = unit.transform;
        root.position += point - p.Center;
        Physics.SyncTransforms();

        if (planes != null)
        {
            float bottom = p.Center.y - p.BottomOffset;
            if (bottom < planes.FloorY + dropSkin) root.position += Vector3.up * (planes.FloorY + dropSkin - bottom);
        }
        ClearOverlaps(p);

        StartCoroutine(GrowIn(unit, p.Center, root.localScale));
        AssemblySounds.PlayAt(AssemblySounds.Pop(), p.Center, 0.7f);
    }

    /// <summary>
    /// Moves a just-dropped piece out of anything it overlaps: out of walls and the floor along the shortest way, and
    /// straight up past other items, until it touches nothing.
    /// </summary>
    void ClearOverlaps(Pickable p)
    {
        LayerMask obstacles = interactor != null ? interactor.ObstacleMask : (LayerMask)Physics.DefaultRaycastLayers;
        LayerMask mask = obstacles | LayerMask.GetMask("Pickable");
        float step = Mathf.Max(0.01f, p.Radius * 0.5f);
        for (int iteration = 0; iteration < 400; iteration++)
        {
            Physics.SyncTransforms();
            int count = Physics.OverlapSphereNonAlloc(p.Center, p.BoundingRadius, s_overlaps, mask, QueryTriggerInteraction.Ignore);
            bool itemOverlap = false;
            Vector3 push = Vector3.zero;
            float pushDepth = 0f;
            foreach (Collider own in p.Colliders)
            {
                for (int i = 0; i < count; i++)
                {
                    Collider other = s_overlaps[i];
                    if (other.transform.IsChildOf(p.transform)) continue;
                    Transform a = own.transform, b = other.transform;
                    if (!Physics.ComputePenetration(own, a.position, a.rotation, other, b.position, b.rotation,
                                                    out Vector3 direction, out float depth) || depth <= 0.0005f) continue;
                    if (other.GetComponentInParent<Pickable>() != null) itemOverlap = true;
                    else if (depth > pushDepth)
                    {
                        pushDepth = depth;
                        push = direction * (depth + dropSkin);
                    }
                }
            }
            if (!itemOverlap && pushDepth <= 0f) return;
            p.transform.position += pushDepth > 0f ? push : Vector3.up * step;
        }
        Debug.LogWarning($"PartTray: could not clear {p.name} of every overlap.", p);
    }

    /// <summary>Grows the piece from nothing to full size around its centre, then selects it so LMB grabs it at once.</summary>
    IEnumerator GrowIn(AssemblyUnit unit, Vector3 center, Vector3 fullScale)
    {
        Transform root = unit.transform;
        Pickable p = unit.Pickable;
        unit.Busy = true; // not snapped to or grabbed while it grows
        for (float t = 0f; t < spawnSeconds; t += Time.deltaTime)
        {
            if (unit == null) yield break;
            float k = Mathf.SmoothStep(0f, 1f, t / spawnSeconds);
            root.localScale = fullScale * Mathf.Lerp(0.05f, 1f, k);
            root.position += center - p.Center;
            yield return null;
        }
        if (unit == null) yield break;
        root.localScale = fullScale;
        root.position += center - p.Center;
        Physics.SyncTransforms();
        unit.Busy = false;
        if (HighlightManager.Instance != null) HighlightManager.Instance.Select(p);
    }

    // ---------- Putting back ----------

    /// <summary>A held piece released over the bar goes back into its slot, unless it is already joined to others.</summary>
    void UpdatePutBack()
    {
        Pickable held = interactor != null ? interactor.Held : null;
        Pickable released = _heldLastFrame;
        _heldLastFrame = held;
        if (released == null || held != null || !InputBridge.GrabReleased() || !_pointerOver) return;

        var unit = released.GetComponent<AssemblyUnit>();
        Slot slot = null;
        foreach (Slot s in _slots)
            if (s.Unit != null && s.Unit == unit) { slot = s; break; }
        if (slot == null || unit.Busy || StateOf(slot) != SlotState.Placed)
        {
            HUD.ShowMessage("Joined parts cannot go back to the tray", 2.5f);
            return;
        }

        HighlightManager selection = HighlightManager.Instance;
        if (selection != null && selection.Selected == released) selection.Select(null);
        unit.gameObject.SetActive(false); // the release sound already played (Pickable.NotifyReleased)
        HUD.ShowMessage($"{slot.displayName} is back in the tray", 1.5f);
    }

    // ---------- Construction ----------

    void BuildUi()
    {
        var canvasGo = new GameObject("Part Tray Canvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        canvasGo.transform.SetParent(transform, false);
        var canvas = canvasGo.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = -1; // under the HUD, so the pause menu and the controls cover it
        var scaler = canvasGo.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;
        _canvas = (RectTransform)canvasGo.transform;

        // The PARTS tab on the left edge: click it to show or hide the bar (P does the same).
        _tab = NewRect("Parts Tab", _canvas);
        _tab.anchorMin = new Vector2(0f, 0.5f);
        _tab.anchorMax = new Vector2(0f, 0.5f);
        _tab.pivot = new Vector2(0f, 0.5f);
        _tab.sizeDelta = new Vector2(36f, 150f);
        _tab.anchoredPosition = Vector2.zero;
        var tabImage = _tab.gameObject.AddComponent<Image>();
        tabImage.color = accentColor;
        var tabButton = _tab.gameObject.AddComponent<Button>();
        tabButton.targetGraphic = tabImage;
        tabButton.onClick.AddListener(ToggleOpen);
        Text tabLabel = NewText(_tab, "Label", "PARTS", 14, TextAnchor.MiddleCenter);
        tabLabel.fontStyle = FontStyle.Bold;
        tabLabel.color = new Color(0.05f, 0.08f, 0.1f, 1f);
        var labelRt = (RectTransform)tabLabel.transform;
        labelRt.anchorMin = labelRt.anchorMax = new Vector2(0.5f, 0.5f);
        labelRt.sizeDelta = new Vector2(150f, 36f);
        labelRt.localRotation = Quaternion.Euler(0f, 0f, 90f);

        
        
        
        
        
        
        
        
        
        
        
        
        
        
        
        
        
        
        

        // The bar: anchored to the left edge, nearly full height.
        var panel = NewRect("Bar", _canvas);
        panel.anchorMin = new Vector2(0f, 0f);
        panel.anchorMax = new Vector2(0f, 1f);
        panel.pivot = new Vector2(0f, 0.5f);
        panel.sizeDelta = new Vector2(width, -2f * verticalMargin);
        panel.anchoredPosition = new Vector2(36f, 0f); // right of the tab
        panel.gameObject.AddComponent<Image>().color = panelColor;
        _panel = panel;

        // Accent strip on the bar's right edge: the part that stays visible while the bar is hidden.
        var strip = NewRect("Edge Strip", panel);
        strip.anchorMin = new Vector2(1f, 0f);
        strip.anchorMax = new Vector2(1f, 1f);
        strip.pivot = new Vector2(1f, 0.5f);
        strip.sizeDelta = new Vector2(peek, 0f);
        var stripImage = strip.gameObject.AddComponent<Image>();
        stripImage.color = accentColor;
        stripImage.raycastTarget = false;

        Text title = NewText(panel, "Title", "PARTS", 18, TextAnchor.MiddleLeft);
        var tr = (RectTransform)title.transform;
        tr.anchorMin = new Vector2(0f, 1f);
        tr.anchorMax = new Vector2(1f, 1f);
        tr.pivot = new Vector2(0f, 1f);
        tr.offsetMin = new Vector2(12f, -40f);
        tr.offsetMax = new Vector2(-80f, -8f);
        title.fontStyle = FontStyle.Bold;

        // Pin toggle, top right.
        var pin = NewRect("Pin Button", panel);
        pin.anchorMin = pin.anchorMax = pin.pivot = new Vector2(1f, 1f);
        pin.sizeDelta = new Vector2(64f, 26f);
        pin.anchoredPosition = new Vector2(-12f, -11f);
        _pinImage = pin.gameObject.AddComponent<Image>();
        var button = pin.gameObject.AddComponent<Button>();
        button.targetGraphic = _pinImage;
        button.onClick.AddListener(TogglePin);
        _pinLabel = NewText(pin, "Label", "PIN", 13, TextAnchor.MiddleCenter);
        Stretch((RectTransform)_pinLabel.transform);
        RefreshPin();

        // Slot list under the header.
        var list = NewRect("Slots", panel);
        list.anchorMin = new Vector2(0f, 0f);
        list.anchorMax = new Vector2(1f, 1f);
        list.offsetMin = new Vector2(8f, 8f);
        list.offsetMax = new Vector2(-8f - peek, -46f);
        var layout = list.gameObject.AddComponent<VerticalLayoutGroup>();
        layout.spacing = 6f;
        layout.childAlignment = TextAnchor.UpperCenter;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;
        _list = list;

        _emptyLabel = NewText(list, "Empty", "No parts", 16, TextAnchor.MiddleCenter);
        _emptyLabel.color = new Color(1f, 1f, 1f, 0.5f);
        _emptyLabel.gameObject.AddComponent<LayoutElement>().preferredHeight = 40f;
        _emptyLabel.gameObject.SetActive(false);

        // Faded thumbnail that follows the cursor while a slot is dragged out. Last, so it draws over the bar.
        var ghost = NewRect("Drag Ghost", _canvas);
        ghost.anchorMin = ghost.anchorMax = new Vector2(0.5f, 0.5f);
        ghost.pivot = new Vector2(0.5f, 0.5f);
        ghost.sizeDelta = new Vector2(dragGhostSize, dragGhostSize);
        _ghost = ghost.gameObject.AddComponent<RawImage>();
        _ghost.raycastTarget = false;
        ghost.gameObject.SetActive(false);

        _tick = TickSprite();
    }

    PartTraySlot BuildSlot(int index, Slot data)
    {
        var rt = NewRect("Slot " + data.displayName, _list);
        var element = rt.gameObject.AddComponent<LayoutElement>();
        element.preferredHeight = slotHeight;
        element.minHeight = 48f;
        element.flexibleHeight = 0f;
        var background = rt.gameObject.AddComponent<Image>();
        var view = rt.gameObject.AddComponent<PartTraySlot>();
        view.Tray = this;
        view.Index = index;
        view.Background = background;

        var thumb = NewRect("Thumbnail", rt);
        thumb.anchorMin = new Vector2(0f, 0f);
        thumb.anchorMax = new Vector2(1f, 1f);
        thumb.offsetMin = new Vector2(6f, 22f);
        thumb.offsetMax = new Vector2(-6f, -4f);
        var raw = thumb.gameObject.AddComponent<RawImage>();
        raw.texture = data.thumbnail;
        raw.raycastTarget = false;
        // Keep the square thumbnail square inside a slot of any shape.
        var fitter = thumb.gameObject.AddComponent<AspectRatioFitter>();
        fitter.aspectMode = AspectRatioFitter.AspectMode.FitInParent;
        fitter.aspectRatio = 1f;
        view.Thumbnail = raw;

        Text label = NewText(rt, "Name", data.displayName, 15, TextAnchor.LowerCenter);
        var lr = (RectTransform)label.transform;
        lr.anchorMin = new Vector2(0f, 0f);
        lr.anchorMax = new Vector2(1f, 0f);
        lr.pivot = new Vector2(0.5f, 0f);
        lr.offsetMin = new Vector2(4f, 2f);
        lr.offsetMax = new Vector2(-4f, 22f);
        view.Label = label;

        var tick = NewRect("Tick", rt);
        tick.anchorMin = tick.anchorMax = tick.pivot = new Vector2(1f, 1f);
        tick.sizeDelta = new Vector2(22f, 22f);
        tick.anchoredPosition = new Vector2(-4f, -4f);
        var tickImage = tick.gameObject.AddComponent<Image>();
        tickImage.sprite = _tick;
        tickImage.raycastTarget = false;
        view.Tick = tickImage;
        return view;
    }

    static RectTransform NewRect(string objectName, Transform parent)
    {
        var go = new GameObject(objectName, typeof(RectTransform));
        var rt = (RectTransform)go.transform;
        rt.SetParent(parent, false);
        return rt;
    }

    static void Stretch(RectTransform rt)
    {
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = rt.offsetMax = Vector2.zero;
    }

    static Text NewText(Transform parent, string objectName, string text, int size, TextAnchor align)
    {
        var rt = NewRect(objectName, parent);
        var t = rt.gameObject.AddComponent<Text>();
        t.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        t.fontSize = size;
        t.alignment = align;
        t.color = new Color(1f, 1f, 1f, 0.9f);
        t.horizontalOverflow = HorizontalWrapMode.Overflow;
        t.raycastTarget = false;
        t.text = text;
        return t;
    }

    /// <summary>A white anti-aliased check mark (the font has no ✓ glyph), tinted per state by the Image colour.</summary>
    static Sprite TickSprite()
    {
        const int size = 32;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false) { name = "Tick", wrapMode = TextureWrapMode.Clamp };
        Vector2 a = new Vector2(6f, 16f), b = new Vector2(13f, 8f), c = new Vector2(26f, 24f);
        const float half = 2.6f;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                var p = new Vector2(x + 0.5f, y + 0.5f);
                float d = Mathf.Min(SegmentDistance(p, a, b), SegmentDistance(p, b, c));
                tex.SetPixel(x, y, new Color(1f, 1f, 1f, Mathf.Clamp01(half + 0.5f - d)));
            }
        }
        tex.Apply();
        return Sprite.Create(tex, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f), 100f);
    }

    static float SegmentDistance(Vector2 p, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude);
        return Vector2.Distance(p, a + ab * t);
    }


/// <summary>A left click on a slot: the part appears in the middle of the screen, selected, and the bar closes.</summary>
    public void PlaceAtCentre(int index)
    {
        if (HUD.IsPaused || index < 0 || index >= _slots.Count) return;
        Slot s = _slots[index];
        if (StateOf(s) != SlotState.Available || s.Unit == null) return;
        Drop(s, new Vector2(Screen.width * 0.5f, Screen.height * 0.5f));
        if (!pinned) _open = false;
    }
}
