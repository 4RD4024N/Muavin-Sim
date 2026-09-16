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

// Owns one BaggageGrid3D for a single bus's luggage hold. Placement is server/host-authoritative
// data (grid occupancy + spawned visuals); it isn't networked yet since only one process runs
// the bus scene today, but all state lives here so replication can be added later without
// touching the placement algorithm itself.
public class BaggageCompartment : MonoBehaviour
{
    [SerializeField] private BusCompartmentData compartmentData;
    [SerializeField] private bool drawGridGizmo = true;
    [SerializeField] private Color validPreviewColor = new Color(0.2f, 1f, 0.3f, 0.9f);
    [SerializeField] private Color invalidPreviewColor = new Color(1f, 0.25f, 0.2f, 0.9f);
    [SerializeField] private Color gridOutlineColor = new Color(0.2f, 1f, 0.85f, 0.9f);
    [SerializeField] private Color floorColor = new Color(0.2f, 1f, 0.85f, 0.18f);

    private BaggageGrid3D grid;
    private readonly List<PlacedBaggage> placed = new List<PlacedBaggage>();
    private WireMeshRenderer gridOutlineRenderer;
    private WireMeshRenderer previewOutlineRenderer;
    private GameObject floorPlane;

    public BusCompartmentData CompartmentData => compartmentData;
    public IReadOnlyList<PlacedBaggage> Placed => placed;

    private void Awake()
    {
        EnsureGrid();
        EnsureAimCollider();

        // The grid outline and floor are permanent fixtures of the compartment, visible
        // from the moment the scene loads - not just while a player happens to be aiming
        // at it with a bag in hand. Only the item-fit highlight box is aim-driven.
        EnsureGridOutline();
        gridOutlineRenderer.SetVisible(true);
        EnsureFloorPlane();
    }

    // A translucent solid floor is what actually makes the compartment readable from a
    // distance - 1px wireframe lines alone are nearly invisible until the player is
    // already standing right on top of the grid.
    private void EnsureFloorPlane()
    {
        if (floorPlane != null || compartmentData == null)
            return;

        Vector3Int size = compartmentData.gridSize;
        float cellSize = compartmentData.cellWorldSize;

        floorPlane = GameObject.CreatePrimitive(PrimitiveType.Quad);
        floorPlane.name = "FloorPlane";
        Object.Destroy(floorPlane.GetComponent<Collider>());
        floorPlane.transform.SetParent(transform, false);
        floorPlane.transform.localPosition = new Vector3(size.x * cellSize / 2f, 0.01f, size.y * cellSize / 2f);
        floorPlane.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
        floorPlane.transform.localScale = new Vector3(size.x * cellSize, size.y * cellSize, 1f);

        MeshRenderer floorRenderer = floorPlane.GetComponent<MeshRenderer>();
        floorRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        floorRenderer.receiveShadows = false;

        Shader shader = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color");
        Material material = new Material(shader);
        if (material.HasProperty("_BaseColor"))
            material.SetColor("_BaseColor", floorColor);
        else
            material.color = floorColor;

        // Transparent surface mode so the floor reads as a marker, not an opaque slab
        // blocking the ground beneath it.
        material.SetFloat("_Surface", 1f);
        material.SetOverrideTag("RenderType", "Transparent");
        material.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
        material.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        material.SetInt("_ZWrite", 0);
        material.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
        material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");

        floorRenderer.sharedMaterial = material;
    }

    private void EnsureGrid()
    {
        if (grid != null || compartmentData == null)
            return;

        grid = new BaggageGrid3D(compartmentData.gridSize);
    }

    // A trigger box spanning the whole grid volume is what PlayerController's placement
    // raycast actually hits - without it, aiming at empty space above the floor (which is
    // most of the grid before it's full) would miss the compartment entirely.
    private void EnsureAimCollider()
    {
        if (compartmentData == null || GetComponent<BoxCollider>() != null)
            return;

        Vector3Int size = compartmentData.gridSize;
        float cellSize = compartmentData.cellWorldSize;
        Vector3 boundsSize = new Vector3(size.x * cellSize, size.z * cellSize, size.y * cellSize);

        BoxCollider aimCollider = gameObject.AddComponent<BoxCollider>();
        aimCollider.isTrigger = true;
        aimCollider.center = boundsSize * 0.5f;
        aimCollider.size = boundsSize;
    }

    public bool TryAutoPlace(BaggageItemData data)
    {
        EnsureGrid();
        if (grid == null || data == null || data.prefabVariants == null || data.prefabVariants.Length == 0)
            return false;

        if (!grid.TryAutoPlace(data.gridSize, data, out Vector3Int origin))
            return false;

        GameObject prefab = data.prefabVariants[Random.Range(0, data.prefabVariants.Length)];
        GameObject instance = Instantiate(prefab, GridToWorld(origin, data.gridSize), transform.rotation, transform);

        placed.Add(new PlacedBaggage
        {
            data = data,
            gridPosition = origin,
            gridSize = data.gridSize,
            visualInstance = instance,
        });

        return true;
    }

    // Converts a world-space raycast hit into a column (x, y) footprint origin, clamped to
    // the grid. z is ignored here - TryPlaceAtColumn / preview resolve height by dropping
    // onto the existing stack, same as setting a real bag down under camera aim.
    public Vector3Int WorldToColumnOrigin(Vector3 worldPoint, Vector3Int itemSize)
    {
        EnsureGrid();
        Vector3 local = transform.InverseTransformPoint(worldPoint);
        float cellSize = compartmentData.cellWorldSize;

        int cellX = Mathf.FloorToInt(local.x / cellSize - itemSize.x / 2f);
        int cellY = Mathf.FloorToInt(local.z / cellSize - itemSize.y / 2f);

        return grid.ClampOrigin(new Vector3Int(cellX, cellY, 0), itemSize);
    }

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

    // Used only to keep the invalid-placement preview box on-screen and readable (e.g. a
    // column stacked all the way to the ceiling) - it's never used to actually place.
    public Vector3Int ClampColumnAsOrigin(Vector3Int columnOrigin, Vector3Int itemSize)
    {
        EnsureGrid();
        Vector3Int topOrigin = new Vector3Int(columnOrigin.x, columnOrigin.y, Mathf.Max(0, compartmentData.gridSize.z - itemSize.z));
        return grid != null ? grid.ClampOrigin(topOrigin, itemSize) : topOrigin;
    }

    // Places an already-existing instance (the bag the player is holding) instead of
    // spawning a new prefab copy, so the exact object they picked up ends up sitting in
    // the grid rather than being swapped for a lookalike. itemSize/worldRotation reflect
    // whatever 90-degree spin (PageUp/PageDown) the player applied while holding it, which
    // may have swapped the item's x/y footprint relative to data.gridSize.
    public void PlaceHeldInstance(BaggageItemData data, Vector3Int itemSize, Vector3Int origin, GameObject instance, Quaternion worldRotation)
    {
        EnsureGrid();
        grid.Place(origin, itemSize, data);

        instance.transform.SetParent(transform, false);
        instance.transform.position = GridToWorld(origin, itemSize);
        instance.transform.rotation = worldRotation;

        placed.Add(new PlacedBaggage
        {
            data = data,
            gridPosition = origin,
            gridSize = itemSize,
            visualInstance = instance,
        });

        BaggagePickup baggagePickup = instance.GetComponent<BaggagePickup>();
        if (baggagePickup != null)
            baggagePickup.MarkPlaced(this, origin, itemSize);
    }

    // Frees the grid cells a retrieved bag was occupying (Retrieve/R) so the space can be
    // placed into again - the reverse of PlaceHeldInstance's grid.Place call. Takes the
    // footprint actually used at placement time (which may be rotated), not data.gridSize.
    public void RemovePlaced(Vector3Int origin, Vector3Int itemSize, GameObject instance)
    {
        EnsureGrid();
        if (grid != null)
            grid.Remove(origin, itemSize);

        for (int i = placed.Count - 1; i >= 0; i--)
        {
            if (placed[i].visualInstance == instance)
            {
                placed.RemoveAt(i);
                break;
            }
        }
    }

    public void ShowPreview(Vector3Int origin, Vector3Int itemSize, bool valid)
    {
        EnsurePreviewOutline();
        previewOutlineRenderer.SetVisible(true);

        float cellSize = compartmentData.cellWorldSize;
        Vector3 boxMin = new Vector3(origin.x, origin.z, origin.y) * cellSize;
        Vector3 boxSize = new Vector3(itemSize.x, itemSize.z, itemSize.y) * cellSize;
        previewOutlineRenderer.SetSegments(BuildWireBoxSegments(boxMin, boxSize));
        previewOutlineRenderer.SetColor(valid ? validPreviewColor : invalidPreviewColor);
    }

    public void HidePreview()
    {
        if (previewOutlineRenderer != null)
            previewOutlineRenderer.SetVisible(false);
    }

    private void EnsureGridOutline()
    {
        if (gridOutlineRenderer != null)
            return;

        gridOutlineRenderer = WireMeshRenderer.Create(transform, "GridOutline", gridOutlineColor);

        Vector3Int size = compartmentData.gridSize;
        float cellSize = compartmentData.cellWorldSize;
        float height = size.z * cellSize;

        // A floor grid (every cell boundary at z=0) gives the clearest "how it fits" read
        // at a glance; four vertical corner lines just hint at compartment height without
        // cluttering the view with a full 3D wire mesh over every cell.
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
        if (previewOutlineRenderer != null)
            return;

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

    public void ClearAll()
    {
        foreach (var item in placed)
        {
            if (item.visualInstance != null)
                DestroyImmediateOrRuntime(item.visualInstance);
        }
        placed.Clear();

        grid = compartmentData != null ? new BaggageGrid3D(compartmentData.gridSize) : null;
    }

    private static void DestroyImmediateOrRuntime(Object obj)
    {
        if (Application.isPlaying)
            Object.Destroy(obj);
        else
            Object.DestroyImmediate(obj);
    }

    // x = width (right), z = compartment depth (forward), y = height (up) - matches the
    // grid's (width, depth, height) axis order from the design doc, where world-up is
    // driven by the grid's z axis, not Unity's default y-forward convention.
    public Vector3 GridToWorld(Vector3Int gridPos, Vector3Int itemSize)
    {
        float cellSize = compartmentData.cellWorldSize;
        Vector3 local = new Vector3(
            (gridPos.x + itemSize.x / 2f) * cellSize,
            (gridPos.z + itemSize.z / 2f) * cellSize,
            (gridPos.y + itemSize.y / 2f) * cellSize);

        return transform.TransformPoint(local);
    }

    private void OnDrawGizmos()
    {
        if (!drawGridGizmo || compartmentData == null)
            return;

        float cellSize = compartmentData.cellWorldSize;
        Vector3Int size = compartmentData.gridSize;

        Gizmos.color = new Color(0f, 1f, 0.6f, 0.35f);
        Gizmos.matrix = transform.localToWorldMatrix;

        Vector3 boundsSize = new Vector3(size.x * cellSize, size.z * cellSize, size.y * cellSize);
        Vector3 boundsCenter = boundsSize * 0.5f;
        Gizmos.DrawWireCube(boundsCenter, boundsSize);

        Gizmos.color = new Color(0f, 1f, 0.6f, 0.08f);
        for (int x = 0; x <= size.x; x++)
            Gizmos.DrawLine(new Vector3(x * cellSize, 0f, 0f), new Vector3(x * cellSize, boundsSize.y, 0f));
        for (int z = 0; z <= size.y; z++)
            Gizmos.DrawLine(new Vector3(0f, 0f, z * cellSize), new Vector3(boundsSize.x, 0f, z * cellSize));
    }
}
