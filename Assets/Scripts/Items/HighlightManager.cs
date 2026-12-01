using System;
using UnityEngine;

/// <summary>
/// Owns the single selected item: only one can be selected at a time, and only the selected item
/// can be moved. The selected item gets an outline (DeepPink #FF1493 by default) drawn by the
/// Lab/InvertedHullOutline shader; the item under the crosshair or cursor gets a lighter hover outline.
/// Both outlines widen with distance so they stay visible on far items.
/// </summary>
public class HighlightManager : MonoBehaviour
{
    public static HighlightManager Instance { get; private set; }

    /// <summary>Fires with the newly selected item, or null when the selection is cleared.</summary>
    public event Action<Pickable> SelectionChanged;

    [Tooltip("Material using the Lab/InvertedHullOutline shader. Copied at runtime, so the asset is never modified.")]
    public Material outlineMaterial;

    [Tooltip("Outline colour of the selected item. Default is DeepPink #FF1493.")]
    public Color selectionColor = new Color(1f, 0.0784f, 0.5765f, 1f);

    [Tooltip("Outline colour of the item under the crosshair or cursor (not selected yet). Alpha 0 turns the hover outline off.")]
    public Color hoverColor = new Color(1f, 1f, 1f, 0.85f);

    [Tooltip("Outline width in metres per metre of camera distance, so it keeps about the same width on screen. " +
             "Never thinner than the material's own width. 0 = fixed width.")]
    public float outlineWidthPerMetre = 0.004f;

    [Tooltip("Camera the outline width is measured from. Taken from the PlayerInteractor, or Camera.main, if empty.")]
    public Camera viewCamera;

    public Pickable Selected { get; private set; }
    /// <summary>The item with the hover outline, or null.</summary>
    public Pickable Hovered { get; private set; }

    /// <summary>Runtime copy of outlineMaterial tinted with selectionColor. Null if no material is assigned.</summary>
    public Material SelectionMaterial { get; private set; }
    /// <summary>Runtime copy of outlineMaterial tinted with hoverColor, without the pulse. Null if no material is assigned.</summary>
    public Material HoverMaterial { get; private set; }

    float _baseWidth = 0.008f;

    void Awake()
    {
        if (Instance != null && Instance != this)
            Debug.LogWarning($"HighlightManager: more than one in the scene ({Instance.name} and {name}); the last one to wake up is used. Remove the extra one.", this);
        Instance = this;
        if (outlineMaterial != null)
        {
            SelectionMaterial = new Material(outlineMaterial);
            HoverMaterial = new Material(outlineMaterial);
            if (outlineMaterial.HasProperty("_OutlineWidth")) _baseWidth = outlineMaterial.GetFloat("_OutlineWidth");
            if (HoverMaterial.HasProperty("_PulseAmount")) HoverMaterial.SetFloat("_PulseAmount", 0f); // only the selection pulses
        }
        else Debug.LogWarning("HighlightManager: no outline material assigned, selected items will not be outlined.", this);
        ApplyColor();
    }

    void Start()
    {
        if (viewCamera == null)
        {
            var interactor = FindAnyObjectByType<PlayerInteractor>();
            viewCamera = interactor != null && interactor.playerCamera != null ? interactor.playerCamera : Camera.main;
        }
    }

    // Lets the colour be tuned live in the Inspector during Play mode.
    void OnValidate() => ApplyColor();

    void OnDestroy()
    {
        if (Instance == this) Instance = null;
        if (SelectionMaterial != null) Destroy(SelectionMaterial);
        if (HoverMaterial != null) Destroy(HoverMaterial);
    }

    void ApplyColor()
    {
        if (SelectionMaterial != null) SelectionMaterial.SetColor("_OutlineColor", selectionColor);
        if (HoverMaterial != null) HoverMaterial.SetColor("_OutlineColor", hoverColor);
    }

    // Widths follow the camera after this frame's moves.
    void LateUpdate()
    {
        if (viewCamera == null || outlineWidthPerMetre <= 0f) return;
        Vector3 eye = viewCamera.transform.position;
        if (Selected != null && SelectionMaterial != null)
            SelectionMaterial.SetFloat("_OutlineWidth", Width(Vector3.Distance(eye, Selected.Center)));
        if (Hovered != null && HoverMaterial != null)
            HoverMaterial.SetFloat("_OutlineWidth", Width(Vector3.Distance(eye, Hovered.Center)));
    }

    float Width(float distance) => Mathf.Max(_baseWidth, distance * outlineWidthPerMetre);

    /// <summary>Right-click on an item: select it, or clear the selection if it is already selected.</summary>
    public void Toggle(Pickable item)
    {
        Select(Selected == item ? null : item);
    }

    /// <summary>Selects the item (null clears). The previous selection loses its outline.</summary>
    public void Select(Pickable item)
    {
        if (Selected == item) return;
        if (Selected != null) Selected.SetSelected(false);
        Selected = item;
        if (Selected != null) Selected.SetSelected(true);
        SelectionChanged?.Invoke(Selected);
    }

    /// <summary>Gives the item the hover outline (null clears). Called every frame by PlayerInteractor.</summary>
    public void SetHovered(Pickable item)
    {
        if (Hovered == item) return;
        if (Hovered != null) Hovered.SetHovered(false);
        Hovered = hoverColor.a > 0f ? item : null;
        if (Hovered != null) Hovered.SetHovered(true);
    }
}
