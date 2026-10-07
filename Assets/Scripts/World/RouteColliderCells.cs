using System.Collections.Generic;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;

// The route's ground colliders, cut into 1 km cells with their vertices near each cell's own
// pivot. The route models keep every mesh pivoted at the route's start with its vertices up to
// ~58 km out, and PhysX works a mesh collider's queries in the mesh's own space - so a wheel's
// ray down met the road at 30-58 km there, in float steps of 2-4 mm, and the suspension felt
// them as a buzz (the floating origin, WorldOrigin, can't help: it moves the transform, not the
// vertices). Each cell here holds the route's collider triangles whose middle lies in it, from
// all of its source meshes at once (one mesh per cell and name group - RoadsideGrass tells the
// ground from the road by the collider's name), its pivot at the cell's center: no vertex is
// more than ~650 m from it, 0.06 mm steps.
//
// Done once per route load (RouteSet.Load, behind the loading screen) on every peer, from the
// imported meshes (glTFast leaves them readable). The source MeshColliders are removed before
// they are ever enabled, so their big meshes are never cooked; the cells are cooked on the job
// threads (Physics.BakeMesh) instead of one by one on the main thread.
public class RouteColliderCells : MonoBehaviour
{
    private const float CellSize = 1024f;          // a power of two: cell centers are exact floats
    private const float FarFromPivot = 2048f;      // a mesh reaching this far from its pivot is cut
    private const MeshColliderCookingOptions Cooking =
        MeshColliderCookingOptions.CookForFasterSimulation | MeshColliderCookingOptions.EnableMeshCleaning |
        MeshColliderCookingOptions.WeldColocatedVertices | MeshColliderCookingOptions.UseFastMidphase; // = 30, as the prefab's

    // Off: the route keeps its big colliders, as before (to compare load time and the ride).
    public static bool Enabled = true;

    private readonly List<Mesh> meshes = new List<Mesh>();

    private struct Key : System.IEquatable<Key>
    {
        public int x, z, layer, group; public PhysicsMaterial material;
        public bool Equals(Key o) => x == o.x && z == o.z && layer == o.layer && group == o.group && material == o.material;
        public override int GetHashCode() => ((x * 73856093) ^ (z * 19349663) ^ (layer * 83492791) ^ group) + (material != null ? material.GetHashCode() : 0);
    }

    private class Cell
    {
        public readonly List<Vector3> vertices = new List<Vector3>();
        public readonly List<int> indices = new List<int>();
        public Vector3 origin;   // in the route root's space
        public string name;
    }

    // RoadsideGrass.IsGround: "Ground..." and "Road_Median..." are ground, the rest is road.
    private static int GroupOf(string name) => name.StartsWith("Ground") || name.StartsWith("Road_Median") ? 1 : 0;

    private static bool IsFar(Mesh mesh)
    {
        Bounds b = mesh.bounds;
        return Mathf.Max(Mathf.Abs(b.min.x), Mathf.Abs(b.max.x), Mathf.Abs(b.min.z), Mathf.Abs(b.max.z)) > FarFromPivot;
    }

    // 'root' is the route's root, not yet active in the hierarchy (RouteSet.Load instantiates it
    // under a switched-off holder) so none of its mesh colliders has been cooked yet.
    public static void Build(GameObject root)
    {
        if (!Enabled)
            return;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var sources = new List<MeshCollider>();
        foreach (MeshCollider collider in root.GetComponentsInChildren<MeshCollider>(true))
        {
            if (!collider.convex && !collider.isTrigger && collider.sharedMesh != null && IsFar(collider.sharedMesh))
            {
                if (!collider.sharedMesh.isReadable)
                {
                    Debug.LogWarning($"[RouteColliders] {collider.name}: mesh not readable - left whole.");
                    continue;
                }
                sources.Add(collider);
            }
        }
        if (sources.Count == 0)
            return;

        var sourceMeshes = new List<Mesh>(sources.Count);
        foreach (MeshCollider collider in sources)
            sourceMeshes.Add(collider.sharedMesh);

        var cells = new Dictionary<Key, Cell>();
        int triangles = 0;
        using (Mesh.MeshDataArray data = Mesh.AcquireReadOnlyMeshData(sourceMeshes))
        {
            int[] stamp = new int[0], remap = new int[0];
            int run = 0;
            for (int s = 0; s < sources.Count; s++)
            {
                MeshCollider source = sources[s];
                Mesh.MeshData mesh = data[s];
                // Mesh space -> root space, the translation added in double: the section's shift
                // and the vertex are both tens of km, their float sum would lose the mm again.
                // (Walked up to the root rather than through world space: the root sits at
                // -WorldOrigin.Offset, and going out to it and back would round the shift.)
                Matrix4x4 m = Matrix4x4.identity;
                for (Transform t = source.transform; t != root.transform; t = t.parent)
                    m = Matrix4x4.TRS(t.localPosition, t.localRotation, t.localScale) * m;
                var vertices = new NativeArray<Vector3>(mesh.vertexCount, Allocator.Temp);
                mesh.GetVertices(vertices);
                var rooted = new double[vertices.Length * 3];
                for (int v = 0; v < vertices.Length; v++)
                {
                    Vector3 p = vertices[v];
                    rooted[3 * v] = (double)m.m00 * p.x + (double)m.m01 * p.y + (double)m.m02 * p.z + m.m03;
                    rooted[3 * v + 1] = (double)m.m10 * p.x + (double)m.m11 * p.y + (double)m.m12 * p.z + m.m13;
                    rooted[3 * v + 2] = (double)m.m20 * p.x + (double)m.m21 * p.y + (double)m.m22 * p.z + m.m23;
                }
                vertices.Dispose();
                if (stamp.Length < rooted.Length / 3)
                {
                    stamp = new int[rooted.Length / 3];
                    remap = new int[rooted.Length / 3];
                }

                int group = GroupOf(source.gameObject.name);
                for (int sub = 0; sub < mesh.subMeshCount; sub++)
                {
                    if (mesh.GetSubMesh(sub).topology != MeshTopology.Triangles)
                        continue;
                    var indices = new NativeArray<int>(mesh.GetSubMesh(sub).indexCount, Allocator.Temp);
                    mesh.GetIndices(indices, sub);
                    // Triangles sorted by cell (counting the cells first) so each cell's run can
                    // reuse one remap table: a vertex shared by two cells is copied into both.
                    int count = indices.Length / 3;
                    triangles += count;
                    var cellOf = new long[count];
                    var order = new int[count];
                    for (int t = 0; t < count; t++)
                    {
                        int a = indices[3 * t], b = indices[3 * t + 1], c = indices[3 * t + 2];
                        double cx = (rooted[3 * a] + rooted[3 * b] + rooted[3 * c]) / 3.0;
                        double cz = (rooted[3 * a + 2] + rooted[3 * b + 2] + rooted[3 * c + 2]) / 3.0;
                        cellOf[t] = ((long)System.Math.Floor(cx / CellSize) << 32) ^ (uint)(int)System.Math.Floor(cz / CellSize);
                        order[t] = t;
                    }
                    System.Array.Sort((long[])cellOf.Clone(), order);
                    for (int i = 0; i < count;)
                    {
                        long id = cellOf[order[i]];
                        int cx = (int)(id >> 32), cz = (int)(uint)id;
                        var key = new Key { x = cx, z = cz, layer = source.gameObject.layer, group = group, material = source.sharedMaterial };
                        if (!cells.TryGetValue(key, out Cell cell))
                        {
                            cell = new Cell { origin = new Vector3((cx + 0.5f) * CellSize, 0f, (cz + 0.5f) * CellSize), name = group == 1 ? "Ground" : "RoadSurface" };
                            cells.Add(key, cell);
                        }
                        run++;
                        for (; i < count && cellOf[order[i]] == id; i++)
                        {
                            int t = order[i];
                            for (int k = 0; k < 3; k++)
                            {
                                int v = indices[3 * t + k];
                                if (stamp[v] != run)
                                {
                                    stamp[v] = run;
                                    remap[v] = cell.vertices.Count;
                                    cell.vertices.Add(new Vector3((float)(rooted[3 * v] - cell.origin.x), (float)rooted[3 * v + 1], (float)(rooted[3 * v + 2] - cell.origin.z)));
                                }
                                cell.indices.Add(remap[v]);
                            }
                        }
                    }
                    indices.Dispose();
                }
            }
        }
        double readMs = watch.Elapsed.TotalMilliseconds;

        // One mesh per cell, cooked on the job threads.
        var owner = root.AddComponent<RouteColliderCells>();
        var holder = new GameObject("RouteColliders").transform;
        holder.SetParent(root.transform, false);
        var ids = new NativeArray<EntityId>(cells.Count, Allocator.TempJob);
        var built = new List<(Key key, Cell cell, Mesh mesh)>(cells.Count);
        foreach (KeyValuePair<Key, Cell> pair in cells)
        {
            Cell cell = pair.Value;
            var mesh = new Mesh { name = $"{cell.name} cell {pair.Key.x},{pair.Key.z}" };
            mesh.indexFormat = cell.vertices.Count > 65535 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
            mesh.SetVertices(cell.vertices);
            mesh.SetIndices(cell.indices, MeshTopology.Triangles, 0, true);
            ids[built.Count] = mesh.GetEntityId();
            built.Add((pair.Key, cell, mesh));
            owner.meshes.Add(mesh);
        }
        new BakeJob { meshes = ids }.Schedule(ids.Length, 1).Complete();
        ids.Dispose();
        double bakeMs = watch.Elapsed.TotalMilliseconds - readMs;

        foreach ((Key key, Cell cell, Mesh mesh) in built)
        {
            var go = new GameObject(cell.name) { layer = key.layer };
            go.transform.SetParent(holder, false);
            go.transform.localPosition = cell.origin; // a multiple of 512 m: exact, so its world position is too
            MeshCollider collider = go.AddComponent<MeshCollider>();
            collider.cookingOptions = Cooking;          // as baked: the baked data is used, no second cook
            collider.sharedMaterial = key.material;
            collider.sharedMesh = mesh;
        }
        foreach (MeshCollider source in sources)
            DestroyImmediate(source);
        Debug.Log($"[RouteColliders] {root.name}: {sources.Count} meshes, {triangles} triangles -> {built.Count} cells " +
                  $"(read+cut {readMs:0} ms, cook {bakeMs:0} ms, total {watch.Elapsed.TotalMilliseconds:0} ms).");
    }

    private struct BakeJob : IJobParallelFor
    {
        [ReadOnly] public NativeArray<EntityId> meshes;
        public void Execute(int i) => Physics.BakeMesh(meshes[i], false, Cooking);
    }

#if UNITY_EDITOR
    // Test switches (editor only): the cells on or off from the next Play, and a probe of the
    // ground under the bus - rays straight down every millimeter along its heading, the hit
    // heights' scatter around a fitted line is the collider's rounding (a few mm with the big
    // meshes far out, a fraction of a mm with the cells).
    private const string OffKey = "RouteColliderCellsOff";

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ReadSwitch() => Enabled = UnityEditor.EditorPrefs.GetInt(OffKey, 0) == 0;

    [UnityEditor.MenuItem("Tools/Route Colliders/Toggle Cells (next Play)")]
    private static void Toggle()
    {
        bool off = UnityEditor.EditorPrefs.GetInt(OffKey, 0) == 0;
        UnityEditor.EditorPrefs.SetInt(OffKey, off ? 1 : 0);
        Debug.Log($"[RouteColliders] cells {(off ? "OFF" : "ON")} from the next Play.");
    }

    [UnityEditor.MenuItem("Tools/Route Colliders/Probe Ground Under Bus")]
    private static void Probe()
    {
        // The route's bus (the one the road is laid out for and "10 km ileri" moves), not
        // whichever vehicle is found first - a parked one at the depot would stay at km 0.
        Vehicle bus = RoadGenerator.Instance != null ? RoadGenerator.Instance.GetComponent<Vehicle>() : null;
        if (!Application.isPlaying || bus == null)
        {
            Debug.LogWarning("[RouteColliders] probe: Play, with a bus on the route.");
            return;
        }
        const int Rays = 400;
        const float Step = 0.001f;
        Vector3 forward = Vector3.ProjectOnPlane(bus.transform.right * -1f, Vector3.up).normalized; // the bus's front is local -X
        Vector3 start = bus.transform.position + Vector3.up * 3f;
        var heights = new double[Rays];
        int hits = 0;
        string what = "-";
        float local = 0f;
        for (int i = 0; i < Rays; i++)
        {
            Vector3 from = start + forward * (i * Step);
            float best = float.MaxValue;
            foreach (RaycastHit hit in Physics.RaycastAll(from, Vector3.down, 20f, ~0, QueryTriggerInteraction.Ignore))
            {
                if (hit.distance >= best || !(hit.collider is MeshCollider) || hit.collider.GetComponentInParent<Vehicle>() != null)
                    continue;
                best = hit.distance;
                heights[i] = hit.point.y;
                what = hit.collider.name;
                local = hit.collider.transform.InverseTransformPoint(hit.point).magnitude;
            }
            if (best == float.MaxValue)
            {
                Debug.LogWarning($"[RouteColliders] probe: ray {i} hit no route collider.");
                return;
            }
            hits++;
        }
        // Least-squares line through the heights, then the largest step away from it.
        double sx = 0, sy = 0, sxx = 0, sxy = 0;
        for (int i = 0; i < Rays; i++) { sx += i; sy += heights[i]; sxx += (double)i * i; sxy += i * heights[i]; }
        double slope = (Rays * sxy - sx * sy) / (Rays * sxx - sx * sx), offset = (sy - slope * sx) / Rays;
        double worst = 0;
        for (int i = 0; i < Rays; i++)
            worst = System.Math.Max(worst, System.Math.Abs(heights[i] - (offset + slope * i)));
        float route = WorldOrigin.ToRoute(bus.transform.position).magnitude;
        Debug.Log($"[RouteColliders] probe at {route / 1000f:0.0} km from the route's zero, {hits} rays on '{what}' " +
                  $"({local:0} m from its pivot): scatter up to {worst * 1000.0:0.000} mm (cells {(Enabled ? "on" : "off")}).");
    }
#endif

    // The route destroyed (RouteSet.Unload): the cells' meshes go with it.
    private void OnDestroy()
    {
        foreach (Mesh mesh in meshes)
        {
            if (mesh != null)
                Destroy(mesh);
        }
        meshes.Clear();
    }
}
