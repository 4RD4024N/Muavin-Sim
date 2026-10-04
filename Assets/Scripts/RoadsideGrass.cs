using System.Collections.Generic;
using UnityEngine;

// Grass and weed clumps (Assets/Models/environment/GrassClumps.glb) on the ground either side of
// the road, around the camera: thick along the shoulder's edge, thinning out into the fields -
// they soften the line where the asphalt meets the grass. The road is cut into chunks of
// chunkLength meters; each chunk near the camera gets its clumps once (dropped onto the ground
// with raycasts, the same on every peer from the chunk's index) and they're drawn GPU-instanced,
// with no GameObjects. Only the route model's ground takes them (its Ground* colliders and the
// grassy median), not stops, terminals or the road; and none under a stop TripManager has put
// up (ClearArea). Hidden with the road (Q).
public class RoadsideGrass : MonoBehaviour
{
    public static RoadsideGrass Instance { get; private set; }

    [SerializeField] private Mesh[] meshes = new Mesh[0];
    [SerializeField] private float[] weights = new float[0]; // how common each mesh is
    [SerializeField] private Material material;              // MuavinSim/Foliage, vertex color
    [SerializeField] private float chunkLength = 16f;
    [SerializeField] private float range = 130f;             // meters along the road, each way
    [SerializeField] private int perSide = 160;              // tries per chunk and side
    [SerializeField] private float edgeFalloff = 5f;         // mean distance out from the edge
    [SerializeField] private float maxOut = 45f;
    [SerializeField] private float shoulder = 2.5f;          // carriageway edge to where grass may start

    private const int Batch = 1023;

    private readonly Dictionary<int, List<Matrix4x4>[]> chunks = new Dictionary<int, List<Matrix4x4>[]>();
    private Matrix4x4[][] drawn = new Matrix4x4[0][];
    private bool dirty;
    private float nextCheck;
    private float progress = float.NaN;
    private RenderParams renderParams;
    private float totalWeight;
    private Bounds? cleared; // a stop's footprint: no grass in it

    private void Awake()
    {
        Instance = this;
        WorldOrigin.Shifted += OnWorldShifted;
        RouteSet.Changed += OnRouteChanged;
    }

    private void OnDestroy()
    {
        WorldOrigin.Shifted -= OnWorldShifted;
        RouteSet.Changed -= OnRouteChanged;
        if (Instance == this)
            Instance = null;
    }

    // The world's origin moved (WorldOrigin): the clumps move with the ground they stand on.
    private void OnWorldShifted(Vector3 delta)
    {
        if (cleared.HasValue)
            cleared = new Bounds(cleared.Value.center + delta, cleared.Value.size);
        foreach (List<Matrix4x4>[] chunk in chunks.Values)
        {
            foreach (List<Matrix4x4> list in chunk)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    Matrix4x4 m = list[i];
                    m.m03 += delta.x;
                    m.m13 += delta.y;
                    m.m23 += delta.z;
                    list[i] = m;
                }
            }
        }
        dirty = true;
    }

    private void OnRouteChanged()
    {
        chunks.Clear();
        dirty = true;
        progress = float.NaN;
    }

    // No grass in 'area' (a stop's footprint, world space) from now on; null lifts it. The
    // chunks around are scattered again.
    public void ClearArea(Bounds? area)
    {
        if (cleared.Equals(area))
            return;
        cleared = area;
        chunks.Clear();
        dirty = true;
    }

    private void Start()
    {
        if (material == null || meshes.Length == 0)
        {
            enabled = false;
            return;
        }
        material.enableInstancing = true;
        renderParams = new RenderParams(material)
        {
            shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off,
            receiveShadows = true,
        };
        foreach (float weight in weights)
            totalWeight += Mathf.Max(0f, weight);
        drawn = new Matrix4x4[meshes.Length][];
    }

    private void Update()
    {
        RoadGenerator road = RoadGenerator.Instance;
        Camera camera = Camera.main;
        if (road == null || camera == null || !road.IsFixedRoute || !road.HasRoad)
            return;

        if (Time.time >= nextCheck)
        {
            nextCheck = Time.time + 0.25f;
            progress = road.ProgressAlong(camera.transform.position, out float sideways);
            if (sideways > maxOut + 60f)
                progress = float.NaN; // off the route (the menu's orbit, a jump): nothing to show
            DropFarChunks();
        }
        if (!float.IsNaN(progress))
            BuildNearChunks(road, 3);
        if (dirty)
            Gather();

        renderParams.worldBounds = new Bounds(camera.transform.position, Vector3.one * (range * 2f + 200f));
        for (int m = 0; m < meshes.Length; m++)
        {
            Matrix4x4[] instances = drawn[m];
            if (meshes[m] == null || instances == null)
                continue;
            for (int start = 0; start < instances.Length; start += Batch)
                Graphics.RenderMeshInstanced(renderParams, meshes[m], 0, instances, Mathf.Min(Batch, instances.Length - start), start);
        }
    }

    private void DropFarChunks()
    {
        var far = new List<int>();
        foreach (int index in chunks.Keys)
        {
            if (float.IsNaN(progress) || Mathf.Abs((index + 0.5f) * chunkLength - progress) > range + chunkLength * 2f)
                far.Add(index);
        }
        foreach (int index in far)
            chunks.Remove(index);
        if (far.Count > 0)
            dirty = true;
    }

    // Up to 'budget' missing chunks a frame, nearest first.
    private void BuildNearChunks(RoadGenerator road, int budget)
    {
        int center = Mathf.FloorToInt(progress / chunkLength);
        int reach = Mathf.CeilToInt(range / chunkLength);
        for (int step = 0; step <= reach && budget > 0; step++)
        {
            foreach (int index in step == 0 ? new[] { center } : new[] { center + step, center - step })
            {
                if (index < 0 || index * chunkLength > road.RouteLength || chunks.ContainsKey(index))
                    continue;
                chunks[index] = BuildChunk(road, index);
                dirty = true;
                if (--budget <= 0)
                    return;
            }
        }
    }

    private List<Matrix4x4>[] BuildChunk(RoadGenerator road, int index)
    {
        var lists = new List<Matrix4x4>[meshes.Length];
        for (int m = 0; m < lists.Length; m++)
            lists[m] = new List<Matrix4x4>();

        var random = new System.Random(index * 7919 + 17);
        float edge = road.RoadWidth * 0.5f + shoulder;
        foreach (float side in new[] { 1f, -1f })
        {
            for (int k = 0; k < perSide; k++)
            {
                float along = (index + (float)random.NextDouble()) * chunkLength;
                float outward = edge + Mathf.Min(maxOut, -Mathf.Log(1f - (float)random.NextDouble() * 0.999f) * edgeFalloff);
                float yaw = (float)random.NextDouble() * 360f;
                float size = Mathf.Lerp(0.9f, 1.6f, (float)random.NextDouble());
                int mesh = Pick((float)random.NextDouble());
                if (!road.SampleRoute(along, out Vector3 center, out Vector3 direction))
                    continue;
                Vector3 right = Vector3.Cross(Vector3.up, direction).normalized;
                Vector3 top = center + right * (side * outward) + Vector3.up * 30f;
                if (!Physics.Raycast(top, Vector3.down, out RaycastHit hit, 80f, ~0, QueryTriggerInteraction.Ignore) || !IsGround(hit.collider, road))
                    continue;
                if (cleared.HasValue && cleared.Value.Contains(hit.point))
                    continue;
                Quaternion tilt = Quaternion.FromToRotation(Vector3.up, Vector3.Slerp(Vector3.up, hit.normal, 0.6f));
                lists[mesh].Add(Matrix4x4.TRS(hit.point - Vector3.up * 0.02f, tilt * Quaternion.Euler(0f, yaw, 0f), Vector3.one * size));
            }
        }
        return lists;
    }

    // The route model's own ground - a terminal or a rest stop has a "Ground" of its own.
    private static bool IsGround(Collider collider, RoadGenerator road)
    {
        string name = collider.name;
        if (!name.StartsWith("Ground") && !name.StartsWith("Road_Median"))
            return false;
        GameObject root = road.RouteRoot;
        return root != null && collider.transform.IsChildOf(root.transform);
    }

    private int Pick(float value)
    {
        if (totalWeight <= 0f)
            return Mathf.Min(meshes.Length - 1, (int)(value * meshes.Length));
        float at = value * totalWeight;
        for (int m = 0; m < meshes.Length; m++)
        {
            at -= m < weights.Length ? Mathf.Max(0f, weights[m]) : 0f;
            if (at <= 0f)
                return m;
        }
        return meshes.Length - 1;
    }

    private void Gather()
    {
        dirty = false;
        for (int m = 0; m < meshes.Length; m++)
        {
            var all = new List<Matrix4x4>();
            foreach (List<Matrix4x4>[] chunk in chunks.Values)
                all.AddRange(chunk[m]);
            drawn[m] = all.ToArray();
        }
    }
}
