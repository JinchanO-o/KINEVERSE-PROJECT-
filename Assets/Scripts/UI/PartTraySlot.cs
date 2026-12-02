using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// One slot of the parts tray: background, thumbnail, name and tick. Passes a left press (the start of a drag out of
/// the tray) and hovering to its PartTray, which owns every slot's data and state. Created at runtime by PartTray.
/// </summary>
public class PartTraySlot : MonoBehaviour, IPointerDownHandler, IPointerEnterHandler, IPointerExitHandler
{
    /// <summary>Tray that built this slot.</summary>
    public PartTray Tray { get; set; }
    /// <summary>Index of this slot in the tray.</summary>
    public int Index { get; set; }
    /// <summary>The cursor is over this slot.</summary>
    public bool Hovered { get; private set; }

    public Image Background { get; set; }
    public RawImage Thumbnail { get; set; }
    public Text Label { get; set; }
    public Image Tick { get; set; }

    public void OnPointerDown(PointerEventData eventData)
    {
        if (eventData.button == PointerEventData.InputButton.Left && Tray != null) Tray.PlaceAtCentre(Index);
    }

    public void OnPointerEnter(PointerEventData eventData) => Hovered = true;

    public void OnPointerExit(PointerEventData eventData) => Hovered = false;

    void OnDisable() => Hovered = false;
}
