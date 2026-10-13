using UnityEngine;

// The buildings along the fixed route: the Bld_* models (Assets/Models/environment/buildings)
// standing where the route model had plain boxes. The scene builder works out each box's
// footprint, height and kind (PlayerSceneSetup.SetupRouteBuildings) and stores one placement
// per model copy here - long plots get several copies side by side - and they're built at
// startup (a thousand-odd objects the scene file doesn't have to carry). Each copy faces the
// road, takes its box's wall color, and isn't drawn once it's tiny on screen. Facades are in
// plaster (facadeMaterial, MuavinSim/Ground triplanar), tinted the model's or the box's color.
// Windows and shop fronts are in windowMaterial (MuavinSim/Window: some lit after dark), on a
// copy of the window parts' meshes that tells the windows apart (windowMeshes, standing in for
// windowSources - from the scene builder). One of these per route model (a long route has one
// per section); placements are in this object's own space, so they go wherever the route is.
public class RouteBuildings : MonoBehaviour
{
    [System.Serializable]
    public struct Placement
    {
        public int model;
        public Vector3 position;
        public float yaw;
        public Vector3 scale;
        public Color wallTint; // alpha 0: keep the model's own wall color
    }

    [SerializeField] private GameObject[] models = new GameObject[0];
    [SerializeField] private Placement[] placements = new Placement[0];
    [SerializeField, Range(0.001f, 0.1f)] private float cullScreenHeight = 0.012f;
    [SerializeField] private Material facadeMaterial;
    [SerializeField] private Material windowMaterial;
    [SerializeField] private Mesh[] windowSources = new Mesh[0]; // the models' window part meshes
    [SerializeField] private Mesh[] windowMeshes = new Mesh[0];  // ... and their copies with window ids

    // The model's wall and window materials and their stand-ins (the model's color kept).
    private readonly System.Collections.Generic.Dictionary<Material, Material> standIns =
        new System.Collections.Generic.Dictionary<Material, Material>();

    public static RouteBuildings Instance { get; private set; }
    private static readonly System.Collections.Generic.List<RouteBuildings> all = new System.Collections.Generic.List<RouteBuildings>();

    // Every route's buildings (the inactive routes' too - harmless).
    public static void ClearAreas(Bounds? area)
    {
        foreach (RouteBuildings buildings in all)
        {
            if (buildings != null)
                buildings.ClearArea(area);
        }
    }

    // What's built, and where each one stands (for clearing a stop's area).
    private readonly System.Collections.Generic.List<(GameObject building, Bounds bounds)> built =
        new System.Collections.Generic.List<(GameObject, Bounds)>();

    // The glTF materials' color (glTFast), and the URP one for anything else.
    private static readonly int GltfBaseColor = Shader.PropertyToID("baseColorFactor");
    private static readonly int UrpBaseColor = Shader.PropertyToID("_BaseColor");

    private void OnDestroy()
    {
        all.Remove(this);
        WorldOrigin.Shifted -= OnWorldShifted;
        if (Instance == this)
            Instance = null;
    }

    // The world's origin moved (WorldOrigin): the route carried the buildings along; their
    // remembered extents follow.
    private void OnWorldShifted(Vector3 delta)
    {
        for (int i = 0; i < built.Count; i++)
        {
            (GameObject building, Bounds bounds) = built[i];
            bounds.center += delta;
            built[i] = (building, bounds);
        }
    }

    // Hides the buildings reaching into 'area' (a stop's footprint, world space) and shows the
    // rest; null shows them all.
    public void ClearArea(Bounds? area)
    {
        foreach ((GameObject building, Bounds bounds) in built)
        {
            if (building == null)
                continue;
            bool show = !area.HasValue || !area.Value.Intersects(bounds);
            if (building.activeSelf != show)
                building.SetActive(show);
        }
    }

    private void Awake()
    {
        Instance = this;
        all.Add(this);
        WorldOrigin.Shifted += OnWorldShifted;
        var block = new MaterialPropertyBlock();
        foreach (Placement placement in placements)
        {
            if (placement.model < 0 || placement.model >= models.Length || models[placement.model] == null)
                continue;
            GameObject building = Instantiate(models[placement.model], transform.TransformPoint(placement.position),
                transform.rotation * Quaternion.Euler(0f, placement.yaw, 0f), transform);
            building.transform.localScale = placement.scale;

            bool windows = false;
            foreach (MeshFilter filter in building.GetComponentsInChildren<MeshFilter>())
            {
                int index = filter.sharedMesh != null ? System.Array.IndexOf(windowSources, filter.sharedMesh) : -1;
                if (index >= 0 && index < windowMeshes.Length && windowMeshes[index] != null)
                {
                    filter.sharedMesh = windowMeshes[index];
                    windows = true;
                }
            }

            Renderer[] renderers = building.GetComponentsInChildren<Renderer>();
            if (facadeMaterial != null)
            {
                StandIn(renderers, facadeMaterial, "Bld_Wall");
                StandIn(renderers, facadeMaterial, "Bld_Plaster"); // the 2026-10-13 models' name for it
            }
            if (windowMaterial != null && windows)
            {
                StandIn(renderers, windowMaterial, "Bld_Window");
                StandIn(renderers, windowMaterial, "Bld_Shop");
            }
            if (placement.wallTint.a > 0f)
                Tint(renderers, placement.wallTint, block);

            LODGroup lod = building.AddComponent<LODGroup>();
            lod.SetLODs(new[] { new LOD(cullScreenHeight, renderers) });
            lod.RecalculateBounds();

            Bounds bounds = new Bounds(building.transform.position, Vector3.zero);
            foreach (Renderer renderer in renderers)
                bounds.Encapsulate(renderer.bounds);
            built.Add((building, bounds));
        }
    }

    // The model's materials named 'prefix'... in copies of 'template', in their own color.
    private void StandIn(Renderer[] renderers, Material template, string prefix)
    {
        foreach (Renderer renderer in renderers)
        {
            Material[] materials = renderer.sharedMaterials;
            bool changed = false;
            for (int i = 0; i < materials.Length; i++)
            {
                Material source = materials[i];
                if (source == null || !source.name.StartsWith(prefix) || standIns.ContainsValue(source))
                    continue;
                if (!standIns.TryGetValue(source, out Material copy))
                {
                    copy = new Material(template) { name = source.name + " (" + template.name + ")" };
                    copy.SetColor(UrpBaseColor, source.HasProperty(GltfBaseColor) ? source.GetColor(GltfBaseColor)
                        : source.HasProperty(UrpBaseColor) ? source.GetColor(UrpBaseColor) : Color.white);
                    standIns[source] = copy;
                }
                materials[i] = copy;
                changed = true;
            }
            if (changed)
                renderer.sharedMaterials = materials;
        }
    }

    // The facade (material "Bld_Wall", or "Bld_Plaster" in the 2026-10-13 models) in the box's color, per renderer.
    private static void Tint(Renderer[] renderers, Color color, MaterialPropertyBlock block)
    {
        foreach (Renderer renderer in renderers)
        {
            Material[] materials = renderer.sharedMaterials;
            for (int i = 0; i < materials.Length; i++)
            {
                if (materials[i] == null || !(materials[i].name.StartsWith("Bld_Wall") || materials[i].name.StartsWith("Bld_Plaster")))
                    continue;
                renderer.GetPropertyBlock(block, i);
                block.SetColor(materials[i].HasProperty(GltfBaseColor) ? GltfBaseColor : UrpBaseColor, color);
                renderer.SetPropertyBlock(block, i);
            }
        }
    }
}
