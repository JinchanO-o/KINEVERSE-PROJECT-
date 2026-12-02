using UnityEngine;

/// <summary>
/// The invisible box the pieces are laid out and assembled in (no collider, nothing drawn in game). FrameLockView frames
/// this box, plus every item, when the player switches to frame-lock mode (L). Put one in the scene; the box is
/// centred on this transform, axis-aligned in world space, and drawn as a gizmo in the Scene view.
/// </summary>
public class AssemblyArea : MonoBehaviour
{
    public static AssemblyArea Instance { get; private set; }

    [Tooltip("Size of the area in metres (world axes), centred on this transform.")]
    public Vector3 size = new Vector3(3f, 1f, 2f);

    /// <summary>The area as world-space bounds.</summary>
    public Bounds Bounds => new Bounds(transform.position, size);

    void OnEnable() => Instance = this;

    void OnDisable()
    {
        if (Instance == this) Instance = null;
    }

    void OnDrawGizmos()
    {
        if (Application.isPlaying) return; // Scene view only: no guide box in the Game view
        Gizmos.color = new Color(0.1f, 0.85f, 0.4f, 0.6f);
        Gizmos.DrawWireCube(transform.position, size);
    }
}
