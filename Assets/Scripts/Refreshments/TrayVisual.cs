using System.Collections.Generic;
using UnityEngine;

// The serving tray and what's on it: in the conductor's hands (their own view and the others'),
// and in the depot's view (DepotPicker). The ServiceTray model from Resources/DepotPicker when
// there (fitted to the tray's size), a flat steel tray with a rim otherwise. Its items stand in
// a 4 x 2 grid on top, each shrunk to fit its spot.
public static class TrayVisual
{
    public const int Columns = 4, Rows = 2;
    public const float Width = 0.42f, Depth = 0.28f, Top = 0.016f;
    private const float SlotWidth = 0.088f, SlotDepth = 0.1f;
    public const float ItemHeight = 0.11f, ItemFootprint = 0.075f;

    private static GameObject trayModel;
    private static bool looked;

    public static GameObject Build(Transform parent)
    {
        GameObject tray = new GameObject("Tray");
        tray.transform.SetParent(parent, false);
        GameObject model = Model();
        if (model != null)
        {
            GameObject fitted = Object.Instantiate(model, tray.transform, false);
            fitted.name = "TrayModel";
            // Its long side along X, whichever way it was made.
            Renderer[] parts = fitted.GetComponentsInChildren<Renderer>(true);
            if (parts.Length > 0)
            {
                Bounds made = LocalBounds(tray.transform, parts);
                if (made.size.z > made.size.x)
                    fitted.transform.localRotation = Quaternion.Euler(0f, 90f, 0f) * fitted.transform.localRotation;
            }
            FitFootprint(tray.transform, fitted.transform, Width, Depth);
            foreach (Collider collider in fitted.GetComponentsInChildren<Collider>(true))
                Object.Destroy(collider);
        }
        else
        {
            Color steel = new Color(0.72f, 0.74f, 0.77f);
            Part(tray.transform, new Vector3(0f, 0.004f, 0f), new Vector3(Width, 0.008f, Depth), steel);
            Part(tray.transform, new Vector3(0f, 0.012f, Depth * 0.5f), new Vector3(Width, 0.016f, 0.008f), steel);
            Part(tray.transform, new Vector3(0f, 0.012f, -Depth * 0.5f), new Vector3(Width, 0.016f, 0.008f), steel);
            Part(tray.transform, new Vector3(Width * 0.5f, 0.012f, 0f), new Vector3(0.008f, 0.016f, Depth), steel);
            Part(tray.transform, new Vector3(-Width * 0.5f, 0.012f, 0f), new Vector3(0.008f, 0.016f, Depth), steel);
        }
        GameObject items = new GameObject("Items");
        items.transform.SetParent(tray.transform, false);
        return tray;
    }

    // Where slot 'index' is on the tray (its top, tray space): left to right, back row first.
    public static Vector3 SlotPosition(int index)
    {
        int column = index % Columns, row = index / Columns;
        return new Vector3((column - (Columns - 1) * 0.5f) * SlotWidth, Top, ((Rows - 1) * 0.5f - row) * SlotDepth);
    }

    // The tray's items shown as 'items' (rebuilt; a handful of small objects).
    public static void Fill(GameObject tray, IReadOnlyList<DrinkType> items)
    {
        if (tray == null)
            return;
        Transform holder = tray.transform.Find("Items");
        if (holder == null)
            return;
        for (int i = holder.childCount - 1; i >= 0; i--)
        {
            // Out of the holder now (Destroy waits for the frame's end), so it only holds the new ones.
            Transform old = holder.GetChild(i);
            old.SetParent(null, false);
            Object.Destroy(old.gameObject);
        }
        for (int i = 0; i < items.Count && i < Columns * Rows; i++)
        {
            GameObject item = CreateItem(items[i], holder, ItemHeight, ItemFootprint);
            item.transform.localPosition = SlotPosition(i);
        }
    }

    // One item, its bottom on the parent's origin, shrunk to at most 'height' tall and
    // 'footprint' across (never grown).
    // 'drink' may carry DrinkTypes.EmptyFlag: its empty. As stock (asStock) it's how it's kept in
    // the depot and on the counter (DrinkVisual.CreateStock); otherwise as it's handed out.
    public static GameObject CreateItem(DrinkType drink, Transform parent, float height, float footprint, bool asStock = true)
    {
        byte code = (byte)drink;
        DrinkType kind = DrinkTypes.Of(code);
        GameObject slot = new GameObject(DrinkTypes.DisplayName(kind));
        slot.transform.SetParent(parent, false);
        GameObject item;
        if (DrinkTypes.IsEmpty(code))
            item = DrinkVisual.CreateEmpty(kind, slot.transform);
        else if (asStock)
            item = DrinkVisual.CreateStock(kind, slot.transform);
        else
        {
            item = DrinkVisual.Create(kind, slot.transform, out Transform liquid);
            DrinkVisual.SetFill(liquid, 1f);
        }
        Renderer[] renderers = item.GetComponentsInChildren<Renderer>(true);
        if (renderers.Length > 0)
        {
            Bounds bounds = LocalBounds(slot.transform, renderers);
            float scale = Mathf.Min(1f, height / Mathf.Max(0.001f, bounds.size.y),
                footprint / Mathf.Max(0.001f, Mathf.Max(bounds.size.x, bounds.size.z)));
            item.transform.localScale *= scale;
            bounds = LocalBounds(slot.transform, renderers);
            item.transform.localPosition -= new Vector3(bounds.center.x, bounds.min.y, bounds.center.z);
        }
        foreach (Renderer renderer in renderers)
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        return slot;
    }

    private static GameObject Model()
    {
        if (!looked)
        {
            looked = true;
            trayModel = Resources.Load<GameObject>("DepotPicker/ServiceTray");
        }
        return trayModel;
    }

    // 'content' scaled so it covers width x depth (keeping its shape), centered, its bottom on
    // the wrapper's origin.
    public static void FitFootprint(Transform wrapper, Transform content, float width, float depth)
    {
        Renderer[] renderers = content.GetComponentsInChildren<Renderer>(true);
        if (renderers.Length == 0)
            return;
        Bounds bounds = LocalBounds(wrapper, renderers);
        float scale = Mathf.Min(width / Mathf.Max(0.001f, bounds.size.x), depth / Mathf.Max(0.001f, bounds.size.z));
        content.localScale *= scale;
        bounds = LocalBounds(wrapper, renderers);
        content.localPosition -= new Vector3(bounds.center.x, bounds.min.y, bounds.center.z);
    }

    // The renderers' extent in 'space', from each mesh's own bounds (exact however the whole
    // is turned - the world box of a turned mesh is bigger than the mesh, which shrank a tray
    // fitted in front of a tilted camera).
    public static Bounds LocalBounds(Transform space, Renderer[] renderers)
    {
        bool any = false;
        Bounds result = default;
        foreach (Renderer renderer in renderers)
        {
            Bounds own;
            Matrix4x4 toSpace;
            if (renderer is SkinnedMeshRenderer skinned)
            {
                own = skinned.localBounds;
                toSpace = space.worldToLocalMatrix * skinned.transform.localToWorldMatrix;
            }
            else if (renderer.TryGetComponent(out MeshFilter filter) && filter.sharedMesh != null)
            {
                own = filter.sharedMesh.bounds;
                toSpace = space.worldToLocalMatrix * renderer.transform.localToWorldMatrix;
            }
            else
            {
                own = renderer.bounds;
                toSpace = space.worldToLocalMatrix;
            }
            Vector3 min = own.min, max = own.max;
            for (int c = 0; c < 8; c++)
            {
                Vector3 corner = new Vector3((c & 1) != 0 ? max.x : min.x, (c & 2) != 0 ? max.y : min.y, (c & 4) != 0 ? max.z : min.z);
                Vector3 local = toSpace.MultiplyPoint3x4(corner);
                if (!any)
                {
                    result = new Bounds(local, Vector3.zero);
                    any = true;
                }
                else
                    result.Encapsulate(local);
            }
        }
        return result;
    }

    public static GameObject Part(Transform parent, Vector3 position, Vector3 scale, Color color, PrimitiveType shape = PrimitiveType.Cube)
    {
        GameObject part = RuntimeMaterials.Primitive(shape);
        Object.Destroy(part.GetComponent<Collider>());
        part.transform.SetParent(parent, false);
        part.transform.localPosition = position;
        part.transform.localScale = scale;
        Renderer renderer = part.GetComponent<Renderer>();
        renderer.material.color = color;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        return part;
    }
}
