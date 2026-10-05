using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// The route's countless small repeats - the delineator posts, the trees, bushes, rocks and km
// stones (Kırıkkale ~16 000, Eskişehir ~26 000 of them) - drawn as GPU instances instead of one
// renderer each: their renderers are switched off when the route comes in, each one's place
// (relative to the route's root), mesh and material kept, and every frame each mesh and
// material is one instanced draw (Graphics.RenderMeshInstanced, in chunks) of the ones in sight.
// Thousands of renderers no longer each go through culling, bounds and the resident drawer's
// bookkeeping every frame. Which are in sight follows RouteCulling: in a cell within its range,
// and nearer than GraphicsQuality.KeepPerMeter times the thing's size. Each cell keeps a run per
// mesh and material, biggest first, already in world space (worked out again only when the
// route moves - it came in, or the world's origin shifted), so picking what's in sight is
// copying the front of each run; that's done when the camera has gone RepickDistance or the draw
// distances changed. They cast and take shadows and show in the mirrors like before. The street
// lamps (their glass glows at night - StreetLights) and the buildings stay renderers.
public class RoutePropInstancer : MonoBehaviour
{
    private static readonly string[] Kinds = { "Delineator", "TreeRound", "TreePine", "TreePoplar", "Bush", "Rock", "KmStone" };
    private const float CellSize = 160f;
    private const float Interval = 0.2f;
    private const float RepickDistance = 5f;
    private const int Chunk = 1023;

    private class Batch
    {
        public Mesh mesh;
        public int submesh;
        public Material material;
        public int layer;
        public ShadowCastingMode shadows;
        public Matrix4x4[] visible = new Matrix4x4[0];
        public int visibleCount;
        public Bounds visibleBounds;
    }

    // One mesh/material's things in one cell, biggest first.
    private class Run
    {
        public int batch;
        public Matrix4x4[] local;   // relative to the route's root
        public Matrix4x4[] world;   // where they are now
        public float[] size;        // bounds' diagonal
        public Bounds localBounds;
    }

    private class Cell
    {
        public Bounds localBounds; // in the root's space
        public readonly List<Run> runs = new List<Run>();
    }

    private struct Gathered
    {
        public Matrix4x4 local;
        public float size;
        public Bounds bounds;
    }

    private readonly List<Batch> batches = new List<Batch>();
    private readonly Dictionary<(Mesh, int, Material), int> batchOf = new Dictionary<(Mesh, int, Material), int>();
    private readonly List<Cell> cells = new List<Cell>();
    private GameObject root;
    private Matrix4x4 rootMatrix;
    private Vector3 pickedAt;
    private float pickedRange, pickedKeep;
    private bool picked;
    private float timer;
    private bool buildSoon;
    private int builtVersion = -1;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Create()
    {
        if (FindAnyObjectByType<RoutePropInstancer>() == null)
            new GameObject("RoutePropInstancer").AddComponent<RoutePropInstancer>();
    }

    private void OnEnable() => RouteSet.Changed += OnRouteChanged;
    private void OnDisable() => RouteSet.Changed -= OnRouteChanged;
    private void OnRouteChanged() => buildSoon = true;
    private void Start() => buildSoon = true;

    // The active route's repeats taken over: their renderers off, their places kept.
    private void Build()
    {
        buildSoon = false;
        batches.Clear();
        batchOf.Clear();
        cells.Clear();
        root = RouteSet.ActiveRoot;
        builtVersion = RouteSet.Version;
        if (root == null)
            return;
        Matrix4x4 toRoot = root.transform.worldToLocalMatrix;
        var byKey = new Dictionary<Vector2Int, Cell>();
        var gathered = new Dictionary<Cell, Dictionary<int, List<Gathered>>>();
        int taken = 0;
        foreach (MeshRenderer renderer in root.GetComponentsInChildren<MeshRenderer>(true))
        {
            if (!renderer.enabled || !IsKind(renderer.name) || !renderer.TryGetComponent(out MeshFilter filter) || filter.sharedMesh == null)
                continue;
            Mesh mesh = filter.sharedMesh;
            Material[] materials = renderer.sharedMaterials;
            Matrix4x4 local = toRoot * renderer.localToWorldMatrix;
            Bounds bounds = renderer.bounds;
            var localBounds = new Bounds(root.transform.InverseTransformPoint(bounds.center), bounds.size);
            var key = new Vector2Int(Mathf.FloorToInt(localBounds.center.x / CellSize), Mathf.FloorToInt(localBounds.center.z / CellSize));
            if (!byKey.TryGetValue(key, out Cell cell))
            {
                cell = new Cell { localBounds = localBounds };
                byKey.Add(key, cell);
                cells.Add(cell);
                gathered.Add(cell, new Dictionary<int, List<Gathered>>());
            }
            cell.localBounds.Encapsulate(localBounds);
            for (int sub = 0; sub < mesh.subMeshCount && sub < materials.Length; sub++)
            {
                Material material = materials[sub];
                if (material == null)
                    continue;
                if (!batchOf.TryGetValue((mesh, sub, material), out int index))
                {
                    if (!material.enableInstancing)
                        material.enableInstancing = true;
                    index = batches.Count;
                    batches.Add(new Batch { mesh = mesh, submesh = sub, material = material, layer = renderer.gameObject.layer, shadows = renderer.shadowCastingMode });
                    batchOf.Add((mesh, sub, material), index);
                }
                if (!gathered[cell].TryGetValue(index, out List<Gathered> list))
                    gathered[cell][index] = list = new List<Gathered>();
                list.Add(new Gathered { local = local, size = bounds.size.magnitude, bounds = localBounds });
            }
            renderer.enabled = false;
            taken++;
        }
        foreach (Cell cell in cells)
        {
            foreach (KeyValuePair<int, List<Gathered>> pair in gathered[cell])
            {
                List<Gathered> list = pair.Value;
                list.Sort((a, b) => b.size.CompareTo(a.size));
                var run = new Run
                {
                    batch = pair.Key,
                    local = new Matrix4x4[list.Count],
                    world = new Matrix4x4[list.Count],
                    size = new float[list.Count],
                    localBounds = list[0].bounds,
                };
                for (int i = 0; i < list.Count; i++)
                {
                    run.local[i] = list[i].local;
                    run.size[i] = list[i].size;
                    run.localBounds.Encapsulate(list[i].bounds);
                }
                cell.runs.Add(run);
            }
        }
        rootMatrix = Matrix4x4.zero; // world places worked out on the next update
        picked = false;
        Debug.Log($"[Instancing] {taken} route props drawn instanced: {batches.Count} mesh/material pairs in {cells.Count} cells.");
    }

    private static bool IsKind(string name)
    {
        foreach (string kind in Kinds)
        {
            if (name.StartsWith(kind))
                return true;
        }
        return false;
    }

    private void Update()
    {
        if (buildSoon || (builtVersion != RouteSet.Version && RouteSet.ActiveRoot != null))
            Build();
        if (root == null || batches.Count == 0)
            return;
        if (root.transform.localToWorldMatrix != rootMatrix)
            Place();
        timer -= Time.unscaledDeltaTime;
        if (timer > 0f)
            return;
        timer = Interval;
        Camera view = Camera.main;
        if (view == null)
            return;
        Vector3 eye = root.transform.InverseTransformPoint(view.transform.position);
        bool same = picked && (eye - pickedAt).sqrMagnitude < RepickDistance * RepickDistance
                    && pickedRange == RouteCulling.Range && pickedKeep == GraphicsQuality.KeepPerMeter;
        if (!same)
            PickVisible(eye);
    }

    // The route moved: every thing's world place, and what's in sight picked again.
    private void Place()
    {
        rootMatrix = root.transform.localToWorldMatrix;
        foreach (Cell cell in cells)
        {
            foreach (Run run in cell.runs)
            {
                for (int i = 0; i < run.local.Length; i++)
                    run.world[i] = rootMatrix * run.local[i];
            }
        }
        picked = false;
        timer = 0f;
    }

    private void PickVisible(Vector3 eye)
    {
        picked = true;
        pickedAt = eye;
        pickedRange = RouteCulling.Range;
        pickedKeep = GraphicsQuality.KeepPerMeter;
        foreach (Batch batch in batches)
            batch.visibleCount = 0;
        foreach (Cell cell in cells)
        {
            float cellDistance = Mathf.Sqrt(cell.localBounds.SqrDistance(eye));
            if (cellDistance > pickedRange)
                continue;
            float smallest = cellDistance / pickedKeep;
            foreach (Run run in cell.runs)
            {
                int count = 0;
                while (count < run.size.Length && run.size[count] >= smallest)
                    count++;
                if (count == 0)
                    continue;
                Batch batch = batches[run.batch];
                if (batch.visibleCount + count > batch.visible.Length)
                    System.Array.Resize(ref batch.visible, Mathf.Max(batch.visibleCount + count, batch.visible.Length * 2, 64));
                // The root only moves (no turn, no scale): its bounds just shift.
                var worldBounds = new Bounds(rootMatrix.MultiplyPoint3x4(run.localBounds.center), run.localBounds.size);
                if (batch.visibleCount == 0)
                    batch.visibleBounds = worldBounds;
                else
                    batch.visibleBounds.Encapsulate(worldBounds);
                System.Array.Copy(run.world, 0, batch.visible, batch.visibleCount, count);
                batch.visibleCount += count;
            }
        }
    }

    private void LateUpdate()
    {
        if (root == null || !root.activeInHierarchy)
            return;
        foreach (Batch batch in batches)
        {
            if (batch.visibleCount == 0 || batch.mesh == null || batch.material == null)
                continue;
            var parameters = new RenderParams(batch.material)
            {
                layer = batch.layer,
                shadowCastingMode = batch.shadows,
                receiveShadows = true,
                lightProbeUsage = LightProbeUsage.Off,
                worldBounds = batch.visibleBounds,
            };
            for (int start = 0; start < batch.visibleCount; start += Chunk)
                Graphics.RenderMeshInstanced(parameters, batch.mesh, batch.submesh, batch.visible, Mathf.Min(Chunk, batch.visibleCount - start), start);
        }
    }
}
