using UnityEngine;
using UnityEngine.EventSystems;

/// <summary>What the first-person hands are doing. Set by PlayerInteractor, shown by HandController.</summary>
public enum HandState { Idle, Targeting, Selected, Holding, AxisMoving, Rotating, Scaling }

/// <summary>
/// Targeting and every way the user handles items. Without a PlayerController (the 2.5D stage) it always aims and
/// drags with the mouse cursor through the fixed stage camera: a grab slides the item on a plane facing the camera
/// through its centre (X and Y move, Z stays; the wheel or Z + drag changes Z), collision-checked by
/// Pickable.TryTranslate. With a PlayerController it keeps the first-person modes (see FrameLockView): walk mode aims
/// with the screen centre, frame-lock mode (L) aims and drags with the cursor over the surface under it.
/// RMB select / deselect, LMB grab-and-drag of the selected item, R + RMB free rotation, Q / E 15 degree turns,
/// hold X / Y / Z for axis moves (LMB drag) and axis rotation (RMB drag), hold S for resizing with + / - or the
/// wheel, 1 / 2 / 3 size presets and Backspace to reset the size, the axis gizmo and the hover outline. Clicks on UI
/// (the parts tray, menus) never reach items. It also publishes HandState and ReachTarget for HandController.
/// Attach to an "Interaction" object (or the Player root next to PlayerController). Needs a HighlightManager.
/// </summary>
public class PlayerInteractor : MonoBehaviour
{
    public enum ControlSourceMode { MouseKeyboard, HandPointer }
    public enum AiToolMode { Move, Rotate, Scale }
    [Header("References")]
    [Tooltip("Optional first-person character. Empty: the 2.5D stage, aiming with the cursor at all times.")]
    public PlayerController player;
    [Tooltip("Camera that aims. Empty: the player's camera, else the StageCamera, else Camera.main.")]
    public Camera playerCamera;
    [Tooltip("Walls, floor and furniture items cannot pass through, used when there is no PlayerController " +
             "(the Player and Pickable layers are always left out).")]
    public LayerMask obstacleMask = ~0;

    [Header("Targeting")]
    [Tooltip("Maximum aiming distance in metres in walk mode. Frame-lock mode reaches the whole framed area instead.")]
    public float reach = 10f;
    [Tooltip("Radius in metres of the sphere cast tried when the thin aiming ray misses, so thin pieces are easy to aim at.")]
    public float aimRadius = 0.03f;

    [Header("Hold")]
    [Tooltip("Distance from camera to the held item in metres. Changed by the mouse wheel.")]
    public float holdDistance = 1.8f;
    [Tooltip("Closest the held item can be (metres).")] public float minHoldDistance = 0.8f;
    [Tooltip("Farthest the held item can be (metres).")] public float maxHoldDistance = 10f;
    [Tooltip("Wheel step as a fraction of the current hold distance: 0.1 = 10% per notch, so far items move as quickly as near ones.")]
    [Range(0.01f, 0.5f)] public float wheelStepFraction = 0.1f;
    [Tooltip("Smallest step in metres per wheel notch, for items held close.")] public float wheelStep = 0.05f;

    [Header("Frame-lock drag")]
    [Tooltip("Metres the item rises per pixel of mouse movement with Shift held, per metre of camera distance.")]
    public float liftSensitivity = 0.002f;
    [Tooltip("Highest lift in metres above the surface under the cursor.")]
    public float maxLift = 3f;
    [Tooltip("Hold point offset in camera space: x = right, y = up.")]
    public Vector2 holdOffset = new Vector2(0.18f, -0.12f);
    [Tooltip("Gap kept between a held item and any surface it stops against (metres).")]
    public float skin = 0.02f;

    [Header("Stage drag (no PlayerController)")]
    [Tooltip("Metres the held item moves toward or away from the camera (Z) per wheel notch.")]
    public float dragWheelStep = 0.1f;

    [Header("Rotate")]
    [Tooltip("Degrees the selected item turns per pixel of mouse movement (R + RMB, and axis rotation).")]
    public float rotationSensitivity = 0.3f;
    [Tooltip("How quickly the item catches up with the mouse while rotating. Lower = smoother and floatier, higher = snappier.")]
    public float rotationSmoothing = 12f;
    [Tooltip("Degrees per Q or E press: about the held X / Y / Z axis, or the world vertical when none is held.")]
    public float rotateStepDegrees = 15f;

    [Header("Scale")]
    [Tooltip("Size change per + or - press or per wheel notch with S held: 0.05 = 5%.")]
    [Range(0.01f, 0.5f)] public float scaleStep = 0.05f;

    [Header("Axis Gizmo")]
    [Tooltip("Arrow length as a fraction of the camera distance, so the gizmo keeps its size on screen.")]
    public float gizmoScreenSize = 0.12f;
    public Color xAxisColor = Color.red;
    public Color yAxisColor = Color.blue;
    public Color zAxisColor = Color.green;
    [Tooltip("Colour of the arrow whose axis key is held.")]
    public Color activeAxisColor = Color.yellow;

    public Pickable Target { get; private set; }
    public Pickable Held { get; private set; }
    /// <summary>R is held with an item selected: the right mouse button rotates freely instead of selecting.</summary>
    public bool RotateArmed { get; private set; }
    /// <summary>The selected item is being rotated freely (R + RMB) this frame.</summary>
    public bool IsRotating { get; private set; }
    /// <summary>The held axis key (X, Y or Z), or None.</summary>
    public Axis ActiveAxis { get; private set; } = Axis.None;
    /// <summary>S is held with an item selected: + and - resize it.</summary>
    public bool IsScaling { get; private set; }
    /// <summary>What the hands should show this frame.</summary>
    public HandState HandState { get; private set; }
    /// <summary>World point the hand reaches toward (centre of the item being handled or aimed at), or null.</summary>
    public Vector3? ReachTarget { get; private set; }
    /// <summary>No PlayerController: the fixed 2.5D stage camera, cursor aiming and the plane drag.</summary>
    public bool StageMode => player == null;
    /// <summary>Aiming and dragging follow the mouse cursor instead of the screen centre: always on the stage,
    /// in frame-lock mode (FrameLockView) with a player.</summary>
    public bool FrameLocked => StageMode || (_view != null && _view.IsActive);
    /// <summary>Aiming distance this frame: reach in walk mode, the whole framed area otherwise.</summary>
    public float CurrentReach =>
        StageMode ? Mathf.Max(reach, playerCamera != null ? playerCamera.farClipPlane : reach)
        : FrameLocked ? Mathf.Max(reach, _view.FrameReach) : reach;
    /// <summary>Walls, floor and furniture that items cannot pass through (never the Player or Pickable layers).</summary>
    public LayerMask ObstacleMask => _obstacleMask;
    /// <summary>The point the held item is being moved toward this frame (its target centre), or its centre.</summary>
    public Vector3 HoldPoint { get; private set; }
    /// <summary>The cursor is over UI (the parts tray, a menu): clicks and hovering do not reach items.</summary>
    public bool PointerOverUI { get; private set; }
    /// <summary>Metres from the camera to the aimed-at point on the target, or -1 when nothing is targeted.</summary>
    public float TargetDistance { get; private set; } = -1f;
    /// <summary>The mouse is dragging the selected item this frame (carrying, rotating or an axis drag).</summary>
    public bool IsDragging { get; private set; }
    /// <summary>Metres the held item floats above the surface under the cursor (frame-lock drag).</summary>
    public float Lift => _lift;

    public ControlSourceMode ControlMode { get; private set; } = ControlSourceMode.MouseKeyboard;
    public AiToolMode CurrentAiToolMode { get; private set; } = AiToolMode.Move;
    public Vector2 AiPointer { get; private set; } = new Vector2(0.5f, 0.5f);
    public bool HasAiPointer { get; private set; }
    public float aiPointerSmoothSpeed = 20f;

    const float MaxPendingRotation = 170f;
    const float ClickDragThreshold = 6f;   // pixels of RMB movement that turn a click into a drag
    const float ScaleRepeatDelay = 0.4f;   // seconds before a held + or - starts repeating
    const float ScaleRepeatInterval = 0.08f;
    // Below this fraction of a camera-facing unit length on screen, an axis points too nearly at the
    // camera for its screen direction to be used.
    const float MinAxisScreenFraction = 0.15f;

    LayerMask _rayMask;       // everything except the player's own body
    LayerMask _obstacleMask;  // walls, table, floor: no items pass through these
    LayerMask _blockMask;     // obstacles plus other items: an item being edited may touch neither
    AxisGizmo _gizmo;
    readonly bool[] _axisKeyWasHeld = new bool[3];
    // Rotation the mouse has asked for but the item has not reached yet (world space, about the item's centre).
    Quaternion _pendingRotation = Quaternion.identity;
    Pickable _pendingItem;
    bool _pendingFromAxis;
    bool _rightClickPending;  // RMB went down in axis mode; a click or a drag has not been decided yet
    float _rightClickTravel;
    bool _axisRotateDrag;     // RMB drag in axis mode, decided
    int _scaleDirection;
    float _scaleRepeatAt;
    Pickable _manipulated;
    bool _blocked;
    FrameLockView _view;
    int _pickableMask;
    static readonly RaycastHit[] s_hits = new RaycastHit[32];

    // Frame-lock drag: the item slides over whatever surface is under the cursor (see FrameLockHoldPoint).
    Vector3 _dragOffset;      // horizontal offset from the surface point under the cursor to the item's centre
                              // (stage drag: in-plane offset from the cursor's point on the drag plane)
    Vector3 _dragSurface;     // surface point under the cursor, last frame it was sampled
    float _lift;              // metres above that surface
    bool _heldByAi;
    float _aiRotateUntil;
    float _aiScaleUntil;
    Vector2 _aiPointerTarget = new Vector2(0.5f, 0.5f);

    void Awake()
    {
        if (player == null) player = GetComponent<PlayerController>();
        ResolveCamera();
        _rayMask = ~LayerMask.GetMask("Player");
        LayerMask obstacles = player != null ? player.obstacleMask : obstacleMask;
        _obstacleMask = obstacles & ~LayerMask.GetMask("Player", "Pickable");
        _pickableMask = LayerMask.GetMask("Pickable");
        _blockMask = _obstacleMask | _pickableMask;
        if (playerCamera != null)
            _gizmo = AxisGizmo.Create(playerCamera, gizmoScreenSize, xAxisColor, yAxisColor, zAxisColor, activeAxisColor);
        else
            Debug.LogWarning("PlayerInteractor: no camera found (player, StageCamera or Camera.main).", this);
        _view = GetComponent<FrameLockView>();
        // The walk / frame-lock switch belongs to the first-person character only.
        if (_view == null && player != null) _view = gameObject.AddComponent<FrameLockView>();
    }

    /// <summary>playerCamera, else the player's camera, else the StageCamera's, else Camera.main.</summary>
    void ResolveCamera()
    {
        if (playerCamera != null) return;
        if (player != null) playerCamera = player.playerCamera;
        if (playerCamera == null)
        {
            var stage = FindAnyObjectByType<StageCamera>();
            if (stage != null) playerCamera = stage.GetComponent<Camera>();
        }
        if (playerCamera == null) playerCamera = Camera.main;
    }

    void Start()
    {
        if (HighlightManager.Instance == null)
            Debug.LogWarning("PlayerInteractor: no HighlightManager in the scene, so items cannot be selected or moved.", this);
    }

    void OnDestroy()
    {
        if (_gizmo != null) Destroy(_gizmo.gameObject);
    }

    void Update()
    {
        if (HUD.IsPaused)
        {
            StopEditing();
            return;
        }
        if (playerCamera == null)
        {
            ResolveCamera();
            if (playerCamera == null) return;
        }
        float dt = Time.deltaTime;
        if (ControlMode == ControlSourceMode.HandPointer && HasAiPointer)
            AiPointer = Vector2.Lerp(AiPointer, _aiPointerTarget, 1f - Mathf.Exp(-aiPointerSmoothSpeed * dt));

        HighlightManager selection = HighlightManager.Instance;
        Pickable selected = selection != null ? selection.Selected : null;
        Vector2 mouse = InputBridge.Look();
        PointerOverUI = FrameLocked && IsPointerOverUI();

        UpdateTarget();
        UpdateActiveAxis();
        if (selection != null) selection.SetHovered(Held == null && Target != selected ? Target : null);

        IsScaling = selected != null && Held == null && InputBridge.ScaleKeyHeld();
        // Axis mode: an axis key held with a selection. With S held, the axis key only picks the resize axis.
        bool axisMode = selected != null && Held == null && !IsScaling && ActiveAxis != Axis.None;
        // Axis rotation replaces free rotation while an axis key is held: R arming is ignored, and both
        // stay available otherwise (R + RMB = free tumble, X/Y/Z + RMB = rotation about one local axis).
        UpdateRotateArming(axisMode ? null : selected);

        if (selection != null && !RotateArmed && ControlMode == ControlSourceMode.MouseKeyboard)
            HandleRightButton(selection, axisMode, mouse);
        selected = selection != null ? selection.Selected : null;
        if (!InputBridge.RotateMouseHeld()) _axisRotateDrag = false;

        // Rotating and moving never overlap: free rotation is ignored while LMB is held or an item is carried,
        // and no grab starts while rotating, in axis mode or in scale mode.
        IsRotating = RotateArmed && selected != null && InputBridge.RotateMouseHeld()
                     && Held == null && !InputBridge.GrabHeld();
        bool axisMove = axisMode && InputBridge.GrabHeld();
        bool axisRotate = axisMode && !axisMove && _axisRotateDrag;
        bool aiRotActive = Time.time < _aiRotateUntil && selected != null;
        bool aiScaleActive = Time.time < _aiScaleUntil && selected != null;

        if (IsRotating) QueueFreeRotation(selected, mouse);
        else if (axisRotate) QueueRotation(selected, AxisRotationAngle(selected, ActiveAxis, mouse), AxisDirection(selected, ActiveAxis), true);
        // Axis rotation stops at its current pose as soon as the drag or the axis key ends.
        if (_pendingFromAxis && !axisRotate && !aiRotActive) _pendingRotation = Quaternion.identity;
        ApplyPendingRotation(selected, dt);

        if (axisMove) selected.TryTranslate(AxisTranslation(selected, ActiveAxis, mouse), _blockMask);
        if (IsScaling) UpdateScaling(selected);
        else _scaleDirection = 0;
        if (selected != null && Held == null && !IsRotating && !axisMove && !axisRotate)
        {
            UpdateStepRotation(selected);
            UpdateSizePresets(selected);
        }

        if (player != null)
        {
            player.LookLocked = IsRotating || (axisMode && (InputBridge.GrabHeld() || InputBridge.RotateMouseHeld()));
            player.MovementLocked = IsScaling; // S doubles as walk-back, so walking pauses while resizing
        }
        SetManipulated(IsRotating || axisMove || axisRotate || IsScaling || aiRotActive ? selected : null);

        // Only the selected item may move, so deselecting the held item also drops it.
        if (Held != null && (Held != selected || (!_heldByAi && !InputBridge.GrabHeld())))
            EndGrab();
        if (ControlMode == ControlSourceMode.MouseKeyboard &&
            Held == null && !IsRotating && !axisMode && !IsScaling && Target != null && Target == selected &&
            !PointerOverUI && InputBridge.GrabPressed())
        {
            _heldByAi = false;
            BeginGrab(Target);
        }

        if (Held != null && !(ControlMode == ControlSourceMode.HandPointer && CurrentAiToolMode == AiToolMode.Rotate))
        {
            if (StageMode)
            {
                MoveOnDragPlane(dt);
            }
            else if (FrameLocked)
            {
                Vector3 holdPoint = FrameLockHoldPoint(mouse);
                HoldPoint = holdPoint;
                MoveHeldItem(dt, holdPoint);
            }
            else if (_heldByAi)
            {
                float wheel = InputBridge.Wheel();
                if (Mathf.Abs(wheel) > 0.001f)
                    holdDistance = Mathf.Clamp(holdDistance + wheel * wheelStep, minHoldDistance, maxHoldDistance);
                Vector3 holdPoint = CurrentHoldPoint();
                HoldPoint = holdPoint;
                MoveHeldItem(dt, holdPoint);
            }
            else
            {
                Vector3 holdPoint = WalkHoldPoint();
                HoldPoint = holdPoint;
                MoveHeldItem(dt, holdPoint);
            }
        }

        IsDragging = Held != null || IsRotating || axisMove || axisRotate;
        if (_gizmo != null) _gizmo.Show(selected, selected != null ? ActiveAxis : Axis.None);
        UpdateHandState(selected, axisMove, axisRotate || aiRotActive, aiScaleActive);
    }

    /// <summary>
    /// Ends any grab and edit in progress, e.g. when the view mode changes. The selection stays.
    /// </summary>
    public void ReleaseAll()
    {
        if (Held != null) EndGrab();
        StopEditing();
        IsDragging = false;
    }

    /// <summary>
    /// One hand state per frame, highest priority first. The reach point is the item being worked on, or else
    /// the item under the crosshair.
    /// </summary>
    void UpdateHandState(Pickable selected, bool axisMove, bool axisRotate, bool aiScaleActive = false)
    {
        bool editing = Held == null && (IsScaling || aiScaleActive || IsRotating || axisRotate || axisMove);
        HandState = Held != null ? HandState.Holding
                  : (IsScaling || aiScaleActive) ? HandState.Scaling
                  : (IsRotating || axisRotate) ? HandState.Rotating
                  : axisMove ? HandState.AxisMoving
                  : selected != null ? HandState.Selected
                  : Target != null ? HandState.Targeting
                  : HandState.Idle;

        Pickable focus = Held != null ? Held : editing ? selected : Target;
        ReachTarget = focus != null ? focus.Center : (Vector3?)null;
    }

    /// <summary>Pause: end every edit so nothing keeps turning or stays kinematic.</summary>
    void StopEditing()
    {
        RotateArmed = false;
        IsRotating = false;
        IsScaling = false;
        _pendingRotation = Quaternion.identity;
        _rightClickPending = false;
        _axisRotateDrag = false;
        if (player != null)
        {
            player.LookLocked = false;
            player.MovementLocked = false;
        }
        SetManipulated(null);
    }

    /// <summary>
    /// The cursor is over a UI element that takes clicks: the parts tray (PartTray) or any raycast-target graphic
    /// of a menu. Plain HUD text does not count.
    /// </summary>
    static bool IsPointerOverUI()
    {
        if (PartTray.BlocksScene) return true;
        EventSystem events = EventSystem.current;
        return events != null && events.IsPointerOverGameObject();
    }

    /// <summary>The aiming ray: through AI pointer in HandPointer mode, through the mouse cursor in frame-lock mode, or through the screen centre in walk mode.</summary>
    public Ray AimRay()
    {
        if (ControlMode == ControlSourceMode.HandPointer && HasAiPointer)
            return playerCamera.ViewportPointToRay(new Vector3(AiPointer.x, 1f - AiPointer.y, 0f));
        if (FrameLocked) return playerCamera.ScreenPointToRay(InputBridge.MousePosition());
        Transform cam = playerCamera.transform;
        return new Ray(cam.position, cam.forward);
    }

    /// <summary>
    /// Raycast along the aiming ray; the first blocking surface decides the target. When the thin ray finds no item,
    /// a sphere cast of aimRadius against items only is tried, accepted if it hits before any wall the ray hit,
    /// so thin pieces far away are still easy to aim at.
    /// </summary>
    void UpdateTarget()
    {
        Pickable found = Held;
        float distance = -1f;
        Ray ray = AimRay();
        float range = CurrentReach;
        if (Held != null)
        {
            distance = Vector3.Distance(ray.origin, Held.Center);
        }
        else if (PointerOverUI)
        {
            found = null; // nothing behind the tray or a menu is aimed at
        }
        else
        {
            float wall = range;
            if (Physics.Raycast(ray, out RaycastHit hit, range, _rayMask, QueryTriggerInteraction.Ignore))
            {
                found = hit.collider.GetComponentInParent<Pickable>();
                distance = hit.distance;
                wall = hit.distance;
            }
            if (found == null && aimRadius > 0f &&
                Physics.SphereCast(ray, aimRadius, out RaycastHit near, wall, _pickableMask, QueryTriggerInteraction.Ignore))
            {
                found = near.collider.GetComponentInParent<Pickable>();
                if (found != null) distance = near.distance;
            }
            if (found == null) distance = -1f;
        }

        Target = found;
        TargetDistance = distance;
    }

    /// <summary>
    /// Axis keys are hold-to-activate. If several are held, the first one pressed stays active; releasing it
    /// does not hand over to another key that is still held (press that key again).
    /// </summary>
    void UpdateActiveAxis()
    {
        for (int i = 0; i < 3; i++)
        {
            bool held = InputBridge.AxisKeyHeld((Axis)i);
            if (!held && ActiveAxis == (Axis)i) ActiveAxis = Axis.None;
            if (held && !_axisKeyWasHeld[i] && ActiveAxis == Axis.None) ActiveAxis = (Axis)i;
            _axisKeyWasHeld[i] = held;
        }
    }

    /// <summary>
    /// Right button: outside axis mode a press selects at once. In axis mode a press waits: released without
    /// moving it is a click and selects; moved past ClickDragThreshold it becomes an axis-rotation drag and the
    /// selection stays as it is.
    /// </summary>
    void HandleRightButton(HighlightManager selection, bool axisMode, Vector2 mouse)
    {
        if (InputBridge.SelectPressed() && !PointerOverUI)
        {
            if (axisMode)
            {
                _rightClickPending = true;
                _rightClickTravel = 0f;
            }
            else
            {
                ClickSelect(selection);
            }
        }

        if (!_rightClickPending) return;
        if (!InputBridge.RotateMouseHeld())
        {
            _rightClickPending = false;
            ClickSelect(selection);
            return;
        }
        _rightClickTravel += mouse.magnitude;
        if (_rightClickTravel > ClickDragThreshold)
        {
            _rightClickPending = false;
            _axisRotateDrag = true;
        }
    }

    void ClickSelect(HighlightManager selection)
    {
        if (Target != null) selection.Toggle(Target);
        else selection.Select(null); // right-click on empty space
    }

    /// <summary>
    /// Arming rule: R arms free rotation only while an item is selected and the right button is up.
    /// If R is pressed while the right button is already held, rotation stays disarmed until that
    /// button is released (R still held) and pressed again. Releasing R disarms at once.
    /// </summary>
    void UpdateRotateArming(Pickable selected)
    {
        if (!InputBridge.RotateKeyHeld() || selected == null)
            RotateArmed = false;
        else if (!InputBridge.RotateMouseHeld())
            RotateArmed = true;
    }

    /// <summary>Makes the item kinematic while it is edited (see Pickable.SetManipulated).</summary>
    void SetManipulated(Pickable item)
    {
        if (item == _manipulated) return;
        if (_manipulated != null) _manipulated.SetManipulated(false);
        _manipulated = item;
        if (item != null) item.SetManipulated(true);
    }

    // ---------- Rotation ----------

    /// <summary>
    /// Free rotation, camera-relative: horizontal mouse movement spins the item around the camera's up axis and
    /// vertical movement around the camera's right axis, so it always follows the mouse on screen.
    /// </summary>
    void QueueFreeRotation(Pickable item, Vector2 mouse)
    {
        Transform cam = playerCamera.transform;
        Quaternion q = Quaternion.AngleAxis(-mouse.x * rotationSensitivity, cam.up)
                     * Quaternion.AngleAxis(mouse.y * rotationSensitivity, cam.right);
        q.ToAngleAxis(out float angle, out Vector3 axis);
        if (angle > 180f) angle -= 360f;
        QueueRotation(item, angle, axis, false);
    }

    /// <summary>
    /// Adds a turn to the pending rotation, kept under 180 degrees: beyond that a quaternion takes the short way
    /// round, so a very fast flick would spin the item backwards.
    /// </summary>
    void QueueRotation(Pickable item, float angle, Vector3 axis, bool fromAxis)
    {
        if (item != _pendingItem || fromAxis != _pendingFromAxis)
        {
            _pendingItem = item;
            _pendingFromAxis = fromAxis;
            _pendingRotation = Quaternion.identity;
        }
        if (Mathf.Abs(angle) < 0.0001f) return;

        _pendingRotation.ToAngleAxis(out float pending, out _);
        if (pending > 180f) pending = 360f - pending;
        float room = Mathf.Max(0f, MaxPendingRotation - pending);
        angle = Mathf.Clamp(angle, -room, room);
        _pendingRotation = Quaternion.AngleAxis(angle, axis) * _pendingRotation;
    }

    /// <summary>
    /// Eases the selected item toward the pending rotation (exponential follow, like the camera's mouse look),
    /// so uneven mouse input still turns it smoothly. Free rotation eases out after R or RMB is released.
    /// Hitting an obstacle, grabbing, deselecting or pausing drops the remainder.
    /// </summary>
    void ApplyPendingRotation(Pickable selected, float dt)
    {
        bool aiRotateHeld = Held != null && ControlMode == ControlSourceMode.HandPointer && CurrentAiToolMode == AiToolMode.Rotate;
        if (selected == null || selected != _pendingItem || (Held != null && !aiRotateHeld))
        {
            _pendingRotation = Quaternion.identity;
            return;
        }

        _pendingRotation.ToAngleAxis(out float angle, out Vector3 axis);
        if (angle > 180f) angle -= 360f;
        if (Mathf.Abs(angle) < 0.01f)
        {
            _pendingRotation = Quaternion.identity;
            return;
        }

        float applied = angle * (1f - Mathf.Exp(-rotationSmoothing * dt));
        if (selected.TryRotate(applied, axis, _blockMask))
            _pendingRotation = Quaternion.AngleAxis(angle - applied, axis);
        else
            _pendingRotation = Quaternion.identity; // stopped against an obstacle
    }

    // ---------- Axis tools ----------

    static Vector3 AxisDirection(Pickable item, Axis axis)
    {
        Transform t = item.transform;
        return axis == Axis.X ? t.right : axis == Axis.Y ? t.up : t.forward;
    }

    /// <summary>
    /// Screen-space direction of a 1 m step along the axis from the item's centre, or false when the axis
    /// points too nearly at the camera to have a usable direction on screen.
    /// </summary>
    bool AxisOnScreen(Pickable item, Vector3 axis, out Vector2 screenStep)
    {
        Vector3 o = item.Center;
        Vector2 origin = playerCamera.WorldToScreenPoint(o);
        screenStep = (Vector2)playerCamera.WorldToScreenPoint(o + axis) - origin;
        float reference = ((Vector2)playerCamera.WorldToScreenPoint(o + playerCamera.transform.right) - origin).magnitude;
        return screenStep.magnitude >= reference * MinAxisScreenFraction;
    }

    /// <summary>
    /// Mouse movement projected onto the axis's screen direction, converted to metres along the axis. An axis that
    /// points along the view (e.g. Z with the stage camera looking straight at the wall) has no screen direction:
    /// vertical mouse movement pushes the item away (up) or pulls it nearer (down) instead.
    /// </summary>
    Vector3 AxisTranslation(Pickable item, Axis axis, Vector2 mouse)
    {
        Vector3 dir = AxisDirection(item, axis);
        if (AxisOnScreen(item, dir, out Vector2 step))
            return dir * (Vector2.Dot(mouse, step) / step.sqrMagnitude);
        float facing = Vector3.Dot(dir, playerCamera.transform.forward) >= 0f ? 1f : -1f;
        return dir * (mouse.y * MetresPerPixel(item.Center) * facing);
    }

    /// <summary>World metres one screen pixel covers at a point (exact for the orthographic stage camera).</summary>
    float MetresPerPixel(Vector3 at)
    {
        float height = Mathf.Max(1f, playerCamera.pixelHeight);
        if (playerCamera.orthographic) return playerCamera.orthographicSize * 2f / height;
        float depth = Mathf.Max(0.01f, Vector3.Dot(at - playerCamera.transform.position, playerCamera.transform.forward));
        return 2f * depth * Mathf.Tan(playerCamera.fieldOfView * 0.5f * Mathf.Deg2Rad) / height;
    }

    /// <summary>
    /// Degrees to turn about the axis: mouse movement across the axis on screen drags the near side of the item
    /// with the mouse. When the axis points along the view, horizontal movement spins it instead.
    /// </summary>
    float AxisRotationAngle(Pickable item, Axis axis, Vector2 mouse)
    {
        Vector3 dir = AxisDirection(item, axis);
        if (AxisOnScreen(item, dir, out Vector2 step))
        {
            Vector2 across = new Vector2(-step.y, step.x).normalized;
            return Vector2.Dot(mouse, across) * rotationSensitivity;
        }
        float facing = Vector3.Dot(dir, playerCamera.transform.forward) > 0f ? -1f : 1f;
        return mouse.x * rotationSensitivity * facing;
    }

    /// <summary>
    /// One resize step per + or - press, repeating while the key stays down, and one per wheel notch.
    /// With X / Y / Z held only that local axis changes.
    /// </summary>
    void UpdateScaling(Pickable item)
    {
        float wheel = InputBridge.Wheel();
        if (Mathf.Abs(wheel) > 0.001f)
        {
            float wheelFactor = Mathf.Pow(1f + scaleStep, wheel);
            Vector3 s = item.transform.localScale;
            if (ActiveAxis == Axis.None) s *= wheelFactor;
            else s[(int)ActiveAxis] *= wheelFactor;
            item.TryScale(s, _blockMask);
        }

        int direction = InputBridge.ScaleUpHeld() ? 1 : InputBridge.ScaleDownHeld() ? -1 : 0;
        bool step = false;
        if (direction != 0 && direction != _scaleDirection)
        {
            step = true;
            _scaleRepeatAt = Time.time + ScaleRepeatDelay;
        }
        else if (direction != 0 && Time.time >= _scaleRepeatAt)
        {
            step = true;
            _scaleRepeatAt += ScaleRepeatInterval;
        }
        _scaleDirection = direction;
        if (!step) return;

        float factor = direction > 0 ? 1f + scaleStep : 1f / (1f + scaleStep);
        Vector3 scale = item.transform.localScale;
        if (ActiveAxis == Axis.None) scale *= factor;
        else scale[(int)ActiveAxis] *= factor;
        item.TryScale(scale, _blockMask);
    }

    /// <summary>
    /// Q / E: one rotateStepDegrees turn per press, collision-checked, about the held X / Y / Z axis or else the
    /// world vertical through the item's centre.
    /// </summary>
    void UpdateStepRotation(Pickable item)
    {
        int step = InputBridge.RotateStepPressed();
        if (step == 0) return;
        Vector3 axis = ActiveAxis != Axis.None ? AxisDirection(item, ActiveAxis) : Vector3.up;
        _pendingRotation = Quaternion.identity;
        if (!item.TryRotate(step * rotateStepDegrees, axis, _blockMask))
            HUD.ShowMessage("Blocked: not enough room to turn it", 1.5f);
    }

    /// <summary>1 / 2 / 3: 100% / 50% / 25% of the item's original size. Backspace: back to the original size.</summary>
    void UpdateSizePresets(Pickable item)
    {
        float preset = InputBridge.SizePresetPressed();
        if (InputBridge.ResetSizePressed()) preset = 1f;
        if (preset <= 0f) return;
        Vector3 target = item.StartScale * preset;
        if ((item.transform.localScale - target).sqrMagnitude < 1e-12f) return;
        if (!item.TryScale(target, _blockMask))
            HUD.ShowMessage("Blocked: not enough room to resize it here", 1.5f);
    }

    // ---------- Grab ----------

    void BeginGrab(Pickable item)
    {
        Held = item;
        holdDistance = Mathf.Clamp(Vector3.Distance(playerCamera.transform.position, item.Center),
                                   minHoldDistance, maxHoldDistance);
        if (StageMode) BeginStageDrag(item);
        else if (FrameLocked) BeginFrameLockDrag(item);
        HoldPoint = item.Center;
        _blocked = false;
        if (player != null) player.IsHoldingItem = true;
        item.NotifyGrabbed();
    }

    // ---------- Stage drag (no PlayerController) ----------

    /// <summary>
    /// The drag plane faces the camera (normal = camera forward) and passes through the item's centre. Remembers the
    /// offset from the cursor's point on that plane to the centre, so the item does not jump when the drag begins.
    /// </summary>
    void BeginStageDrag(Pickable item)
    {
        _dragOffset = DragPlanePoint(item.Center, out Vector3 point) ? item.Center - point : Vector3.zero;
    }

    /// <summary>Where the cursor ray meets the plane facing the camera through planePoint. False if it misses.</summary>
    bool DragPlanePoint(Vector3 planePoint, out Vector3 point)
    {
        Ray ray = AimRay();
        var plane = new Plane(playerCamera.transform.forward, planePoint);
        if (plane.Raycast(ray, out float enter))
        {
            point = ray.GetPoint(enter);
            return true;
        }
        point = planePoint;
        return false;
    }

    /// <summary>
    /// Stage drag: the wheel moves the item toward (down) or away from (up) the camera, then the item follows the cursor
    /// across its drag plane with weight-based lag. Every move is a TryTranslate, so it stops at the floor, the wall
    /// and other items; a blocked move still slides along the free screen axis (e.g. along the floor).
    /// </summary>
    void MoveOnDragPlane(float dt)
    {
        Transform cam = playerCamera.transform;
        float wheel = InputBridge.Wheel();
        if (Mathf.Abs(wheel) > 0.001f)
            Held.TryTranslate(cam.forward * (wheel * dragWheelStep), _blockMask);

        Vector3 current = Held.Center;
        if (!DragPlanePoint(current, out Vector3 point)) return;
        Vector3 target = point + _dragOffset;
        target -= cam.forward * Vector3.Dot(target - current, cam.forward); // stay on the plane: Z is fixed
        HoldPoint = target;

        float k = 1f - Mathf.Exp(-Held.FollowSpeed * dt);
        Vector3 delta = (target - current) * k;
        if (delta.sqrMagnitude < 1e-10f) return;

        bool free = Held.TryTranslate(delta, _blockMask);
        if (!free)
        {
            // Slide: what is left of the move, one screen axis at a time.
            Vector3 left = delta - (Held.Center - current);
            Held.TryTranslate(cam.right * Vector3.Dot(left, cam.right), _blockMask);
            Held.TryTranslate(cam.up * Vector3.Dot(left, cam.up), _blockMask);
        }

        // Collision feedback fires on the first contact frame only.
        if (!free && !_blocked) Held.NotifyCollided(delta.magnitude / Mathf.Max(dt, 0.0001f));
        _blocked = !free;
    }

    /// <summary>Walk mode: the hold point sits in front of the camera at the hold distance; the wheel changes it.</summary>
    Vector3 WalkHoldPoint()
    {
        float wheel = InputBridge.Wheel();
        if (Mathf.Abs(wheel) > 0.001f)
        {
            // The step grows with the distance, so pushing a far item away is as quick as a near one.
            float step = Mathf.Max(wheelStep, holdDistance * wheelStepFraction);
            holdDistance = Mathf.Clamp(holdDistance + wheel * step, minHoldDistance, maxHoldDistance);
        }
        Transform cam = playerCamera.transform;
        return cam.position + cam.forward * holdDistance + cam.right * holdOffset.x + cam.up * holdOffset.y;
    }

    /// <summary>
    /// Frame-lock drag start: remembers the item's horizontal offset from the surface point under the cursor and its
    /// height above that surface, so the item does not jump when the drag begins.
    /// </summary>
    void BeginFrameLockDrag(Pickable item)
    {
        Ray ray = AimRay();
        if (!SurfaceUnderCursor(ray, item, item.Center.y - item.BottomOffset, out Vector3 surface))
            surface = new Vector3(item.Center.x, item.Center.y - item.BottomOffset, item.Center.z);
        _dragSurface = surface;
        _dragOffset = Vector3.ProjectOnPlane(item.Center - surface, Vector3.up);
        _lift = Mathf.Clamp(item.Center.y - item.BottomOffset - surface.y - skin, 0f, maxLift); // the hold point adds skin back
    }

    /// <summary>
    /// Frame-lock mode: the item slides over the surface under the cursor (the floor or another item),
    /// resting on it plus the lift. Shift + vertical mouse movement or the wheel raises and lowers it; while Shift
    /// is held the item stays above the same spot.
    /// </summary>
    Vector3 FrameLockHoldPoint(Vector2 mouse)
    {
        float camDistance = Vector3.Distance(playerCamera.transform.position, Held.Center);
        float wheel = InputBridge.Wheel();
        if (Mathf.Abs(wheel) > 0.001f)
            _lift += wheel * Mathf.Max(wheelStep, camDistance * wheelStepFraction * 0.5f);
        bool lifting = InputBridge.LiftHeld();
        if (lifting) _lift += mouse.y * liftSensitivity * camDistance;
        _lift = Mathf.Clamp(_lift, 0f, maxLift);

        if (!lifting && SurfaceUnderCursor(AimRay(), Held, _dragSurface.y, out Vector3 surface))
            _dragSurface = surface;
        return _dragSurface + _dragOffset + Vector3.up * (Held.BottomOffset + _lift + skin);
    }

    /// <summary>
    /// The nearest roughly horizontal surface the ray hits (the floor, furniture and other items, never the
    /// item itself). Steep hits and misses fall back to the horizontal plane at fallbackHeight. False if even
    /// that plane is not in front of the camera.
    /// </summary>
    bool SurfaceUnderCursor(Ray ray, Pickable item, float fallbackHeight, out Vector3 point)
    {
        int count = Physics.RaycastNonAlloc(ray, s_hits, CurrentReach * 2f, _blockMask, QueryTriggerInteraction.Ignore);
        float best = float.MaxValue;
        bool found = false;
        point = default;
        for (int i = 0; i < count; i++)
        {
            RaycastHit h = s_hits[i];
            if (h.distance >= best || h.collider.transform.IsChildOf(item.transform)) continue;
            best = h.distance;
            found = h.normal.y >= 0.5f; // a wall in front blocks the view: use the plane instead
            point = h.point;
        }
        if (found) return true;

        var plane = new Plane(Vector3.up, new Vector3(0f, fallbackHeight, 0f));
        if (plane.Raycast(ray, out float enter) && enter <= CurrentReach * 2f)
        {
            point = ray.GetPoint(enter);
            return true;
        }
        return false;
    }

    void EndGrab()
    {
        // The item keeps its current position: nothing else moves it.
        Pickable item = Held;
        Held = null;
        _heldByAi = false;
        if (player != null) player.IsHoldingItem = false;
        if (item != null) item.NotifyReleased();
    }

    public Vector3 CurrentHoldPoint()
    {
        Transform cam = playerCamera.transform;
        if (_heldByAi && HasAiPointer)
        {
            Ray ray = playerCamera.ViewportPointToRay(new Vector3(AiPointer.x, 1f - AiPointer.y, 0f));
            return ray.origin + ray.direction * holdDistance;
        }
        return cam.position + cam.forward * holdDistance
             + cam.right * holdOffset.x + cam.up * holdOffset.y;
    }

    /// <summary>
    /// Moves the held item's centre toward the hold point with weight-based lag, after two obstacle checks:
    /// (1) a sphere raycast from the camera to the hold point, (2) a sweep of the item itself.
    /// </summary>
    void MoveHeldItem(float dt, Vector3 holdPoint)
    {
        Transform cam = playerCamera.transform;
        float radius = Held.Radius;
        Vector3 origin = cam.position;

        // Check 1: camera -> hold point. Stop short of any wall, table or floor.
        Vector3 toHold = holdPoint - origin;
        float len = toHold.magnitude;
        if (len > 0.0001f &&
            Physics.SphereCast(origin, radius, toHold / len, out RaycastHit camHit, len, _obstacleMask, QueryTriggerInteraction.Ignore))
        {
            holdPoint = origin + (toHold / len) * Mathf.Max(0f, camHit.distance - skin);
        }

        // Lag: exponential follow, heavier items have a lower follow speed.
        Vector3 current = Held.Center;
        float k = 1f - Mathf.Exp(-Held.FollowSpeed * dt);
        Vector3 next = Vector3.Lerp(current, holdPoint, k);

        // Check 2: sweep the item from its current spot to the new spot.
        Vector3 delta = next - current;
        float dist = delta.magnitude;
        bool hitNow = false;
        if (dist > 0.0001f &&
            Physics.SphereCast(current, radius, delta / dist, out RaycastHit itemHit, dist, _obstacleMask, QueryTriggerInteraction.Ignore))
        {
            next = current + (delta / dist) * Mathf.Max(0f, itemHit.distance - skin);
            hitNow = true;
        }
        // Shift the root by the centre's motion, since the pivot may be far from the geometry.
        Held.transform.position += next - current;

        // Collision feedback fires on the first contact frame only.
        if (hitNow && !_blocked)
        {
            float impact = dist / Mathf.Max(dt, 0.0001f);
            Held.NotifyCollided(impact);
            if (player != null) player.AddShake(Mathf.Clamp01(impact / 3f) * 0.6f);
        }
        _blocked = hitNow;
    }

    // ---------- External AI Control API (Camera / Glove / WebGL) ----------

    public void SetControlMode(ControlSourceMode mode)
    {
        if (ControlMode == mode) return;
        ControlMode = mode;
        if (mode == ControlSourceMode.MouseKeyboard)
        {
            HasAiPointer = false;
            if (_heldByAi && Held != null) EndGrab();
        }
    }

    public void SetAiPointer(Vector2 normalizedPos)
    {
        Vector2 clamped = new Vector2(Mathf.Clamp01(normalizedPos.x), Mathf.Clamp01(normalizedPos.y));
        if (!HasAiPointer)
        {
            AiPointer = clamped;
            HasAiPointer = true;
        }
        _aiPointerTarget = clamped;
    }

    public AiToolMode CycleAiToolMode()
    {
        CurrentAiToolMode = (AiToolMode)(((int)CurrentAiToolMode + 1) % 3);
        return CurrentAiToolMode;
    }

    public void ExternalSelect()
    {
        UpdateTarget();
        var selection = HighlightManager.Instance;
        if (selection == null) return;
        if (Target != null) selection.Toggle(Target);
        else selection.Select(null);
    }

    public void ExternalBeginGrab()
    {
        if (Held != null) return;
        UpdateTarget();
        var selection = HighlightManager.Instance;
        Pickable chosen = Target != null ? Target : (selection != null ? selection.Selected : null);
        if (chosen == null) return;
        if (selection != null && selection.Selected != chosen)
            selection.Select(chosen);
        _heldByAi = true;
        BeginGrab(chosen);
    }

    public void ExternalEndGrab()
    {
        if (Held != null) EndGrab();
    }

    public void ExternalMove(Vector2 delta)
    {
        if (CurrentAiToolMode == AiToolMode.Rotate)
        {
            ExternalRotate(delta);
            return;
        }
        if (CurrentAiToolMode == AiToolMode.Scale)
        {
            ExternalScale(-delta.y * 0.005f);
            return;
        }
        if (Held == null) ExternalBeginGrab();
    }

    public void ExternalRotate(Vector2 delta)
    {
        var selection = HighlightManager.Instance;
        Pickable item = Held != null ? Held : (selection != null ? selection.Selected : null);
        if (item == null || playerCamera == null) return;
        _aiRotateUntil = Time.time + 0.15f;
        Transform cam = playerCamera.transform;
        Quaternion q = Quaternion.AngleAxis(-delta.x * rotationSensitivity * 1.2f, cam.up)
                     * Quaternion.AngleAxis(delta.y * rotationSensitivity * 1.2f, cam.right);
        q.ToAngleAxis(out float angle, out Vector3 axis);
        if (angle > 180f) angle -= 360f;
        QueueRotation(item, angle, axis, false);
    }

    public void ExternalScale(float delta)
    {
        var selection = HighlightManager.Instance;
        Pickable item = Held != null ? Held : (selection != null ? selection.Selected : null);
        if (item == null) return;
        _aiScaleUntil = Time.time + 0.15f;
        if (Held != null)
        {
            if (StageMode && playerCamera != null)
                Held.TryTranslate(playerCamera.transform.forward * (-delta * 2.0f), _blockMask);
            else
                holdDistance = Mathf.Clamp(holdDistance - delta * 2.0f, minHoldDistance, maxHoldDistance);
            return;
        }
        float factor = Mathf.Clamp(1f + delta, 0.75f, 1.35f);
        item.TryScale(item.transform.localScale * factor, _blockMask);
    }

    public void ExternalCancel()
    {
        if (Held != null) EndGrab();
        var selection = HighlightManager.Instance;
        if (selection != null) selection.Select(null);
    }
}
