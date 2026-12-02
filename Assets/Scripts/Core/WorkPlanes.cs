using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The two working planes of the 2.5D stage: a horizontal floor and a vertical wall standing on the floor's far edge,
/// meeting along a line parallel to the world X axis. Both get solid colliders (items rest on the floor and cannot
/// pass through the wall) on this object's layer, which the interaction obstacle mask includes, and a quiet
/// coordinate grid generated in code (black planes with dim lines by default): one cell per cellSize metres, a bold line every majorEvery cells, the origin O
/// at the left end of the line where the planes meet. Sized at Awake from the frame targets' bounds (Assembly Area and
/// the loose pieces) plus margins. StageCamera, PartTray and the mini view read the result (ContentBounds, FloorY,
/// WallZ). Built at runtime only; the Scene view shows the planes as gizmos.
/// </summary>
[DefaultExecutionOrder(-200)] // before StageCamera, PlayerInteractor and AssemblyManager use the floor and the wall
public class WorkPlanes : MonoBehaviour
{
    public static WorkPlanes Instance { get; private set; }

    [Header("Size")]
    [Tooltip("What the stage is built around: the Assembly Area (its box) and the loose pieces (their meshes). " +
             "Add the template (A3) here to include it. Empty: the AssemblyArea in the scene.")]
    public Transform[] frameTargets;
    [Tooltip("Extra floor and wall width in metres on the left and right of the frame targets.")]
    public float sideMargin = 4f;
    [Tooltip("Extra floor depth in metres between the frame targets and the camera.")]
    public float frontMargin = 2.5f;
    [Tooltip("Gap in metres between the back of the frame targets and the wall.")]
    public float wallGap = 0.3f;
    [Tooltip("Extra wall height in metres above the frame targets.")]
    public float topMargin = 3f;
    [Tooltip("Thickness in metres of the solid boxes behind the floor and wall surfaces.")]
    public float colliderThickness = 1f;

    [Header("Grid")]
    [Tooltip("Size of one grid cell in metres.")]
    public float cellSize = 0.1f;
    [Tooltip("A bold line every this many cells.")]
    [Min(1)] public int majorEvery = 10;
    [Tooltip("Floor colour between the lines.")]
    public Color floorColor = Color.black;
    [Tooltip("Wall colour between the lines.")]
    public Color wallColor = Color.black;
    [Tooltip("Colour of the thin lines (one per cell).")]
    public Color minorLineColor = new Color(0.14f, 0.15f, 0.17f);
    [Tooltip("Colour of the bold lines (every majorEvery cells).")]
    public Color majorLineColor = new Color(0.30f, 0.34f, 0.40f);
    [Tooltip("Draw the grid lines. Off: the planes are plain floorColor / wallColor, with no lines.")]
    public bool showGrid = false;

    /// <summary>Bounds of the frame targets, measured at Awake (the area and the pieces where they were authored).</summary>
    public Bounds ContentBounds { get; private set; }
    /// <summary>Height of the floor surface.</summary>
    public float FloorY { get; private set; }
    /// <summary>Z of the wall surface (the wall faces -Z, toward the camera).</summary>
    public float WallZ { get; private set; }
    /// <summary>Corner O of the grid: the left end of the line where the floor meets the wall.</summary>
    public Vector3 Origin { get; private set; }
    /// <summary>Normal of the wall surface, pointing toward the camera.</summary>
    public Vector3 WallNormal => Vector3.back;
    /// <summary>The whole floor surface as bounds (zero height).</summary>
    public Bounds FloorBounds { get; private set; }
    /// <summary>The whole wall surface as bounds (zero depth).</summary>
    public Bounds WallBounds { get; private set; }

    readonly List<Object> _owned = new List<Object>();

    void Awake()
    {
        Instance = this;
        Measure();
        Build();
    }

    void OnDestroy()
    {
        if (Instance == this) Instance = null;
        foreach (Object o in _owned)
            if (o != null) Destroy(o);
    }

    /// <summary>Content bounds from the frame targets, then the floor, wall and origin around them.</summary>
    void Measure()
    {
        ContentBounds = TargetBounds(frameTargets);
        Bounds c = ContentBounds;
        AssemblyArea area = AssemblyArea.Instance != null ? AssemblyArea.Instance : FindAnyObjectByType<AssemblyArea>();
        // The floor carries the assembly area: its box stands on the floor.
        FloorY = area != null ? area.Bounds.min.y : c.min.y;
        WallZ = c.max.z + wallGap;

        float minX = c.min.x - sideMargin, maxX = c.max.x + sideMargin;
        float nearZ = c.min.z - frontMargin;
        float topY = Mathf.Max(c.max.y, FloorY) + topMargin;
        Origin = new Vector3(minX, FloorY, WallZ);
        FloorBounds = new Bounds(new Vector3((minX + maxX) * 0.5f, FloorY, (nearZ + WallZ) * 0.5f),
                                 new Vector3(maxX - minX, 0f, WallZ - nearZ));
        WallBounds = new Bounds(new Vector3((minX + maxX) * 0.5f, (FloorY + topY) * 0.5f, WallZ),
                                new Vector3(maxX - minX, topY - FloorY, 0f));
    }

    /// <summary>
    /// World bounds of the targets: an AssemblyArea counts as its box, anything else as its renderers (inactive ones
    /// included, since the pieces are hidden once the tray takes them). Empty list: the AssemblyArea in the scene.
    /// </summary>
    public static Bounds TargetBounds(Transform[] targets)
    {
        var b = new Bounds();
        bool any = false;
        if (targets != null)
        {
            foreach (Transform t in targets)
            {
                if (t == null) continue;
                var area = t.GetComponent<AssemblyArea>();
                if (area != null) { Grow(ref b, ref any, area.Bounds); continue; }
                foreach (Renderer r in t.GetComponentsInChildren<Renderer>(true))
                    if (!(r is ParticleSystemRenderer)) Grow(ref b, ref any, r.bounds);
            }
        }
        if (!any)
        {
            AssemblyArea area = FindAnyObjectByType<AssemblyArea>();
            b = area != null ? area.Bounds : new Bounds(Vector3.zero, Vector3.one * 2f);
        }
        return b;
    }

    static void Grow(ref Bounds b, ref bool any, Bounds add)
    {
        if (any) b.Encapsulate(add);
        else { b = add; any = true; }
    }

    // ---------- Construction ----------

    void Build()
    {
        Bounds f = FloorBounds, w = WallBounds;

        // Floor: faces up. UV (u, v) = metres along +X and +Z from the origin, in major cells.
        Vector3 f0 = new Vector3(f.min.x, FloorY, f.min.z), f1 = new Vector3(f.max.x, FloorY, f.min.z);
        Vector3 f2 = new Vector3(f.max.x, FloorY, f.max.z), f3 = new Vector3(f.min.x, FloorY, f.max.z);
        GameObject floor = Surface("Floor", f0, f1, f2, f3, floorColor, p => new Vector2(p.x - Origin.x, p.z - Origin.z));
        var floorBox = floor.AddComponent<BoxCollider>();
        floorBox.center = new Vector3(f.center.x, FloorY - colliderThickness * 0.5f, f.center.z);
        floorBox.size = new Vector3(f.size.x, colliderThickness, f.size.z);

        // Wall: faces the camera (-Z). UV = metres along +X and +Y from the origin.
        Vector3 w0 = new Vector3(w.min.x, w.min.y, WallZ), w1 = new Vector3(w.max.x, w.min.y, WallZ);
        Vector3 w2 = new Vector3(w.max.x, w.max.y, WallZ), w3 = new Vector3(w.min.x, w.max.y, WallZ);
        GameObject wall = Surface("Wall", w0, w1, w2, w3, wallColor, p => new Vector2(p.x - Origin.x, p.y - Origin.y));
        var wallBox = wall.AddComponent<BoxCollider>();
        wallBox.center = new Vector3(w.center.x, w.center.y - colliderThickness * 0.5f, WallZ + colliderThickness * 0.5f);
        wallBox.size = new Vector3(w.size.x, w.size.y + colliderThickness, colliderThickness);
    }

    /// <summary>
    /// One quad with the grid material, a child of this object. Corners a, b, c, d are bottom-left, bottom-right,
    /// top-right and top-left seen from the side the surface faces.
    /// </summary>
    GameObject Surface(string surfaceName, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Color background, System.Func<Vector3, Vector2> uvMetres)
    {
        var go = new GameObject(surfaceName);
        go.layer = gameObject.layer;
        go.transform.SetParent(transform, false);
        go.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
        go.transform.localScale = Vector3.one;

        float major = cellSize * majorEvery; // one texture tile = one bold cell
        var mesh = new Mesh { name = surfaceName + " Grid" };
        mesh.vertices = new[] { a, b, c, d };
        mesh.uv = new[] { uvMetres(a) / major, uvMetres(b) / major, uvMetres(c) / major, uvMetres(d) / major };
        mesh.triangles = new[] { 0, 2, 1, 0, 3, 2 }; // clockwise seen from the front, so the front face is drawn
        mesh.RecalculateNormals();
        mesh.RecalculateTangents();
        mesh.RecalculateBounds();
        _owned.Add(mesh);

        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var r = go.AddComponent<MeshRenderer>();
        Texture2D grid = GridTexture(background);
        _owned.Add(grid);
        Material m = GridMaterial(grid);
        _owned.Add(m);
        r.sharedMaterial = m;
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        r.receiveShadows = false;
        return go;
    }

    /// <summary>Unlit with a white tint, so the planes show exactly the grid texture's colours whatever the light.</summary>
    static Material GridMaterial(Texture2D grid)
    {
        Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
        if (shader == null) shader = Shader.Find("Unlit/Texture");
        var m = new Material(shader) { name = "Work Plane Grid" };
        if (m.HasProperty("_BaseMap")) m.SetTexture("_BaseMap", grid);
        if (m.HasProperty("_MainTex")) m.SetTexture("_MainTex", grid);
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", Color.white);
        if (m.HasProperty("_Color")) m.SetColor("_Color", Color.white);
        return m;
    }

    /// <summary>
    /// One tile = one bold cell of majorEvery x majorEvery thin cells: the plane's background colour between the lines,
    /// minorLineColor and majorLineColor on them. The bold line sits on the tile edge, so it falls on the origin and
    /// every majorEvery cells from it.
    /// </summary>
    Texture2D GridTexture(Color background)
    {
        const int cellPixels = 32;
        int size = cellPixels * majorEvery;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, true)
        {
            name = "Work Plane Grid",
            wrapMode = TextureWrapMode.Repeat,
            filterMode = FilterMode.Trilinear,
            anisoLevel = 8,
        };
        var pixels = new Color[size * size];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                Color c = background;
                if (showGrid && (OnLine(x, cellPixels, 1) || OnLine(y, cellPixels, 1))) c = minorLineColor;
                if (showGrid && (OnLine(x, size, 2) || OnLine(y, size, 2))) c = majorLineColor;
                c.a = 1f;
                pixels[y * size + x] = c;
            }
        }
        tex.SetPixels(pixels);
        tex.Apply(true, true);
        return tex;
    }

    /// <summary>True within halfWidth pixels of a multiple of period (wrapping, so tile edges line up).</summary>
    static bool OnLine(int p, int period, int halfWidth)
    {
        int m = p % period;
        return m < halfWidth || m >= period - halfWidth;
    }

    void OnDrawGizmos()
    {
        if (Application.isPlaying) return;
        Bounds c = TargetBounds(frameTargets);
        Gizmos.color = new Color(0.6f, 0.7f, 0.85f, 0.8f);
        AssemblyArea area = FindAnyObjectByType<AssemblyArea>();
        float floorY = area != null ? area.Bounds.min.y : c.min.y;
        float wallZ = c.max.z + wallGap;
        float minX = c.min.x - sideMargin, maxX = c.max.x + sideMargin;
        float nearZ = c.min.z - frontMargin, topY = Mathf.Max(c.max.y, floorY) + topMargin;
        Gizmos.DrawWireCube(new Vector3((minX + maxX) * 0.5f, floorY, (nearZ + wallZ) * 0.5f), new Vector3(maxX - minX, 0f, wallZ - nearZ));
        Gizmos.DrawWireCube(new Vector3((minX + maxX) * 0.5f, (floorY + topY) * 0.5f, wallZ), new Vector3(maxX - minX, topY - floorY, 0f));
        Gizmos.DrawSphere(new Vector3(minX, floorY, wallZ), 0.08f);
    }
}
