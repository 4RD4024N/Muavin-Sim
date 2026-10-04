using System.Collections.Generic;
using UnityEngine;

internal static class SegmentListExtensions
{
    public static void Add(this List<Vector3> segments, Vector3 a, Vector3 b)
    {
        segments.Add(a);
        segments.Add(b);
    }
}

// One luggage bay of the bus (the model's BayVolume_*), as a 3D grid bags are stacked into.
// Its occupancy is rebuilt identically on every peer from the bags' replicated stowed state
// (BaggagePickup): a stowed bag is shown here as a local copy sitting in its cells, while the
// networked bag itself is parked out of sight - so nothing networked has to ride along inside
// a moving bus.
//
// Grid axes: x along the compartment's local x, y along its local z (depth), z up.
public class BaggageCompartment : MonoBehaviour
{
    private static readonly List<BaggageCompartment> all = new List<BaggageCompartment>();
    private static bool guidesVisible;

    [SerializeField] private BusCompartmentData compartmentData;
    [SerializeField] private int index; // how bags refer to this bay over the network
    [SerializeField] private Color validPreviewColor = new Color(0.2f, 1f, 0.3f, 0.9f);
    [SerializeField] private Color invalidPreviewColor = new Color(1f, 0.25f, 0.2f, 0.9f);
    [SerializeField] private Color gridOutlineColor = new Color(0.2f, 1f, 0.85f, 0.9f);

    private BaggageGrid3D grid;
    private WireMeshRenderer gridOutlineRenderer;
    private WireMeshRenderer previewOutlineRenderer;

    public BusCompartmentData CompartmentData => compartmentData;
    public int Index => index;
    public float CellSize => compartmentData != null ? compartmentData.cellWorldSize : 0.14f;
    public Vector3Int GridSize => compartmentData != null ? compartmentData.gridSize : Vector3Int.one;

    // The bay of this number on the bus in service: one on a bus that's on the network first
    // (a bus left standing out of service must never take the bags).
    public static BaggageCompartment Get(int index)
    {
        BaggageCompartment fallback = null;
        foreach (BaggageCompartment compartment in all)
        {
            if (compartment == null || compartment.index != index)
                continue;
            Vehicle bus = compartment.GetComponentInParent<Vehicle>();
            if (bus == null || bus.IsSpawned)
                return compartment;
            fallback ??= compartment;
        }
        return fallback;
    }

    // The grid lines only show while the local player has a bag in hand.
    public static void SetGuidesVisible(bool visible)
    {
        guidesVisible = visible;
        foreach (BaggageCompartment compartment in all)
        {
            if (compartment != null && compartment.gridOutlineRenderer != null)
                compartment.gridOutlineRenderer.SetVisible(visible);
        }
    }

    private void Awake()
    {
        EnsureGrid();
        BlockSolidCells();
        EnsureAimCollider();
        EnsureGridOutline();
        gridOutlineRenderer.SetVisible(guidesVisible);
    }

    private void OnEnable() => all.Add(this);
    private void OnDisable() => all.Remove(this);

    private void EnsureGrid()
    {
        if (grid == null && compartmentData != null)
            grid = new BaggageGrid3D(compartmentData.gridSize);
    }

    // Cells the bus's own solid colliders reach into (the middle door's stairs cut into the rear
    // bay) are out of use - the same on every peer, worked out from the bus's geometry.
    private void BlockSolidCells()
    {
        if (grid == null)
            return;
        Physics.SyncTransforms();
        Transform bus = transform.root;
        Vector3 half = Vector3.Scale(Vector3.one * CellSize * 0.4f, transform.lossyScale);
        int count = 0;
        var hits = new Collider[8];
        Vector3Int size = GridSize;
        for (int x = 0; x < size.x; x++)
        for (int y = 0; y < size.y; y++)
        for (int z = 0; z < size.z; z++)
        {
            Vector3 center = transform.TransformPoint(new Vector3(x + 0.5f, z + 0.5f, y + 0.5f) * CellSize);
            int n = Physics.OverlapBoxNonAlloc(center, half, hits, transform.rotation, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                if (hits[i].transform.IsChildOf(bus) && hits[i].GetComponentInParent<PickupInteractable>() == null)
                {
                    grid.Block(new Vector3Int(x, y, z));
                    count++;
                    break;
                }
            }
        }
        if (count > 0)
            Debug.Log($"[Baggage] {name}: {count} cells taken by the bus's structure.");
    }

    // A trigger box spanning the whole grid volume is what PlayerController's placement
    // raycast hits - without it, aiming at empty space in the bay would miss it entirely.
    private void EnsureAimCollider()
    {
        if (compartmentData == null || GetComponent<BoxCollider>() != null)
            return;

        Vector3 boundsSize = LocalSize;
        BoxCollider aimCollider = gameObject.AddComponent<BoxCollider>();
        aimCollider.isTrigger = true;
        aimCollider.center = boundsSize * 0.5f;
        aimCollider.size = boundsSize;
    }

    private Vector3 LocalSize
    {
        get
        {
            Vector3Int size = GridSize;
            return new Vector3(size.x, size.z, size.y) * CellSize;
        }
    }

    // --- Occupancy (kept in step with the bags' replicated state on every peer) ---

    // This bay exists on the bus in service (BusCatalog.bays - a smaller bus has fewer).
    public bool InService
    {
        get
        {
            if (serviceBus == null || !serviceBus.isActiveAndEnabled) // gone, or the parked scene bus after a swap
                serviceBus = FindAnyObjectByType<Vehicle>();
            return serviceBus == null || index < serviceBus.Spec.bays;
        }
    }
    private static Vehicle serviceBus;

    public bool CanPlace(Vector3Int origin, Vector3Int itemSize)
    {
        if (!InService)
            return false;
        EnsureGrid();
        return grid != null && grid.CanPlace(origin, itemSize);
    }

    public void Occupy(Vector3Int origin, Vector3Int itemSize, BaggageItemData data)
    {
        EnsureGrid();
        if (grid != null && grid.InBounds(origin, itemSize))
            grid.Place(origin, itemSize, data);
    }

    public void Free(Vector3Int origin, Vector3Int itemSize)
    {
        EnsureGrid();
        if (grid != null && grid.InBounds(origin, itemSize))
            grid.Remove(origin, itemSize);
    }

    // --- Aiming a bag into the bay ---

    // Where a view ray lands in the bay: on its floor when the ray reaches the floor inside
    // the footprint (so a bag can be pushed to the far side by looking there), otherwise
    // where it entered the bay.
    public Vector3 AimPoint(Ray ray, Vector3 enteredAt)
    {
        Plane floor = new Plane(transform.up, transform.position);
        if (floor.Raycast(ray, out float distance))
        {
            Vector3 local = transform.InverseTransformPoint(ray.GetPoint(distance));
            Vector3 size = LocalSize;
            if (local.x >= 0f && local.x <= size.x && local.z >= 0f && local.z <= size.z)
                return ray.GetPoint(distance);
        }
        return enteredAt;
    }

    // Column (x, y) footprint origin under a world point, clamped to the grid.
    public Vector3Int WorldToColumnOrigin(Vector3 worldPoint, Vector3Int itemSize)
    {
        EnsureGrid();
        Vector3 local = transform.InverseTransformPoint(worldPoint);
        int cellX = Mathf.FloorToInt(local.x / CellSize - itemSize.x / 2f);
        int cellY = Mathf.FloorToInt(local.z / CellSize - itemSize.y / 2f);
        return grid.ClampOrigin(new Vector3Int(cellX, cellY, 0), itemSize);
    }

    // The bag drops onto whatever is already stacked in that column.
    public bool TryGetPlacement(Vector3Int columnOrigin, Vector3Int itemSize, out Vector3Int origin)
    {
        EnsureGrid();
        if (grid == null)
        {
            origin = default;
            return false;
        }
        return grid.TryPlaceAtColumn(columnOrigin, itemSize, out origin);
    }

    // Keeps the invalid-placement preview box readable (e.g. a column stacked to the top).
    public Vector3Int ClampColumnAsOrigin(Vector3Int columnOrigin, Vector3Int itemSize)
    {
        EnsureGrid();
        Vector3Int topOrigin = new Vector3Int(columnOrigin.x, columnOrigin.y, Mathf.Max(0, GridSize.z - itemSize.z));
        return grid != null ? grid.ClampOrigin(topOrigin, itemSize) : topOrigin;
    }

    public void ShowPreview(Vector3Int origin, Vector3Int itemSize, bool valid)
    {
        EnsurePreviewOutline();
        previewOutlineRenderer.SetVisible(true);

        Vector3 boxMin = new Vector3(origin.x, origin.z, origin.y) * CellSize;
        Vector3 boxSize = new Vector3(itemSize.x, itemSize.z, itemSize.y) * CellSize;
        previewOutlineRenderer.SetSegments(BuildWireBoxSegments(boxMin, boxSize));
        previewOutlineRenderer.SetColor(valid ? validPreviewColor : invalidPreviewColor);
    }

    public void HidePreview()
    {
        if (previewOutlineRenderer != null)
            previewOutlineRenderer.SetVisible(false);
    }

    // Center of an item's cells, in world space.
    public Vector3 GridToWorld(Vector3Int gridPos, Vector3Int itemSize)
    {
        Vector3 local = new Vector3(
            (gridPos.x + itemSize.x / 2f) * CellSize,
            (gridPos.z + itemSize.z / 2f) * CellSize,
            (gridPos.y + itemSize.y / 2f) * CellSize);
        return transform.TransformPoint(local);
    }

    private void EnsureGridOutline()
    {
        if (gridOutlineRenderer != null || compartmentData == null)
            return;

        gridOutlineRenderer = WireMeshRenderer.Create(transform, "GridOutline", gridOutlineColor);

        Vector3Int size = GridSize;
        float cellSize = CellSize;
        float height = size.z * cellSize;

        // A floor grid (every cell boundary) gives the clearest "how it fits" read; four
        // vertical corner lines hint at the bay's height.
        var segments = new List<Vector3>();
        for (int x = 0; x <= size.x; x++)
            segments.Add(new Vector3(x * cellSize, 0f, 0f), new Vector3(x * cellSize, 0f, size.y * cellSize));
        for (int y = 0; y <= size.y; y++)
            segments.Add(new Vector3(0f, 0f, y * cellSize), new Vector3(size.x * cellSize, 0f, y * cellSize));

        segments.Add(new Vector3(0f, 0f, 0f), new Vector3(0f, height, 0f));
        segments.Add(new Vector3(size.x * cellSize, 0f, 0f), new Vector3(size.x * cellSize, height, 0f));
        segments.Add(new Vector3(0f, 0f, size.y * cellSize), new Vector3(0f, height, size.y * cellSize));
        segments.Add(new Vector3(size.x * cellSize, 0f, size.y * cellSize), new Vector3(size.x * cellSize, height, size.y * cellSize));

        gridOutlineRenderer.SetSegments(segments);
    }

    private void EnsurePreviewOutline()
    {
        if (previewOutlineRenderer == null)
            previewOutlineRenderer = WireMeshRenderer.Create(transform, "PreviewOutline", validPreviewColor);
    }

    private static List<Vector3> BuildWireBoxSegments(Vector3 min, Vector3 size)
    {
        Vector3 max = min + size;
        var segments = new List<Vector3>();

        void AddRect(float y)
        {
            segments.Add(new Vector3(min.x, y, min.z), new Vector3(max.x, y, min.z));
            segments.Add(new Vector3(max.x, y, min.z), new Vector3(max.x, y, max.z));
            segments.Add(new Vector3(max.x, y, max.z), new Vector3(min.x, y, max.z));
            segments.Add(new Vector3(min.x, y, max.z), new Vector3(min.x, y, min.z));
        }

        AddRect(min.y);
        AddRect(max.y);
        segments.Add(new Vector3(min.x, min.y, min.z), new Vector3(min.x, max.y, min.z));
        segments.Add(new Vector3(max.x, min.y, min.z), new Vector3(max.x, max.y, min.z));
        segments.Add(new Vector3(max.x, min.y, max.z), new Vector3(max.x, max.y, max.z));
        segments.Add(new Vector3(min.x, min.y, max.z), new Vector3(min.x, max.y, max.z));

        return segments;
    }

    private void OnDrawGizmos()
    {
        if (compartmentData == null)
            return;
        Gizmos.color = new Color(0f, 1f, 0.6f, 0.35f);
        Gizmos.matrix = transform.localToWorldMatrix;
        Vector3 size = LocalSize;
        Gizmos.DrawWireCube(size * 0.5f, size);
    }
}
