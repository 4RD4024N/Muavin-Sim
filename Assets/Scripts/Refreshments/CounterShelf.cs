using System.Collections.Generic;
using UnityEngine;

// The items of one kind standing on the galley counter: the first CounterCount children of
// 'items' show, the rest are hidden - three waters, one handed out, two left standing.
// Carrying one back to put it down again, the free spot it goes to is shown: a see-through
// copy of the item there, outlined (ShowReturnSlot, asked for each frame by PlayerController).
public class CounterShelf : MonoBehaviour
{
    public static readonly List<CounterShelf> All = new List<CounterShelf>();

    [SerializeField] private DrinkType drink;
    [SerializeField] private Transform items;

    private GameObject ghost;
    private int ghostSlot = -1;
    private int wantedFrame = -1;
    private static Material ghostMaterial;

    public DrinkType Drink => drink;

    private void OnEnable() => All.Add(this);

    private void OnDisable()
    {
        All.Remove(this);
        if (ghost != null)
            ghost.SetActive(false);
    }

    // The shelf for 'drink' nearest to 'position' (the bus in service's, not a parked one's).
    public static CounterShelf Nearest(DrinkType drink, Vector3 position)
    {
        CounterShelf best = null;
        float bestDistance = float.MaxValue;
        foreach (CounterShelf shelf in All)
        {
            if (shelf == null || shelf.drink != drink)
                continue;
            float distance = (shelf.transform.position - position).sqrMagnitude;
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = shelf;
            }
        }
        return best;
    }

    // This frame, show where one more would stand.
    public void ShowReturnSlot() => wantedFrame = Time.frameCount;

    private void LateUpdate()
    {
        RefreshmentStock stock = RefreshmentStock.Instance;
        if (items == null || stock == null || !stock.IsSpawned || !stock.Tracks(drink))
            return;
        int shown = stock.CounterCount(drink);
        for (int i = 0; i < items.childCount; i++)
        {
            GameObject item = items.GetChild(i).gameObject;
            bool visible = i < shown;
            if (item.activeSelf != visible)
                item.SetActive(visible);
        }

        bool wanted = wantedFrame == Time.frameCount && shown < items.childCount;
        if (wanted && ghostSlot != shown)
            BuildGhost(shown);
        if (ghost != null && ghost.activeSelf != wanted)
            ghost.SetActive(wanted);
    }

    // A see-through, outlined copy of the item in slot 'index'.
    private void BuildGhost(int index)
    {
        if (ghost != null)
            Destroy(ghost);
        Transform slot = items.GetChild(index);
        ghost = Instantiate(slot.gameObject, transform);
        ghost.name = "ReturnSlot";
        // The shelf's levels between it and the items are unscaled.
        ghost.transform.SetPositionAndRotation(slot.position, slot.rotation);
        ghost.transform.localScale = slot.localScale;
        foreach (Collider collider in ghost.GetComponentsInChildren<Collider>(true))
            Destroy(collider);
        foreach (Renderer renderer in ghost.GetComponentsInChildren<Renderer>(true))
        {
            Material[] glass = new Material[renderer.sharedMaterials.Length];
            for (int i = 0; i < glass.Length; i++)
                glass[i] = GhostMaterial();
            renderer.sharedMaterials = glass;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        }
        OutlineHighlight.Show(OutlineHighlight.Build(ghost, OutlineHighlight.PlaceColor, 0.003f), true);
        ghost.SetActive(true);
        ghostSlot = index;
    }

    // Faintly tinted glass that still hides the outline's far side behind it (writes depth).
    private static Material GhostMaterial()
    {
        if (ghostMaterial != null)
            return ghostMaterial;
        Material template = RuntimeMaterials.UnlitTransparent != null ? RuntimeMaterials.UnlitTransparent : RuntimeMaterials.Unlit;
        ghostMaterial = new Material(template) { name = "ReturnSlotGhost" };
        Color tint = OutlineHighlight.PlaceColor;
        tint.a = 0.22f;
        ghostMaterial.SetColor("_BaseColor", tint);
        ghostMaterial.color = tint;
        ghostMaterial.SetFloat("_ZWrite", 1f);
        return ghostMaterial;
    }
}
