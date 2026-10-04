using System.Collections.Generic;
using UnityEngine;

// Raindrops on the windscreen (every peer): while it rains, drops land on the glass - more the
// faster the bus goes - and creep up it at speed; the wipers (BusWipers) clear every drop their
// arm sweeps over; after the rain the rest dry off. The windscreen is a plane in the bus's own
// space, worked out from the glass mesh's forward-facing triangles at setup, with how far the
// curved glass stands out from it over a grid (depth) - the drops sit on the glass itself.
[RequireComponent(typeof(Vehicle))]
public class WindscreenRain : MonoBehaviour
{
    [SerializeField] private Vector3 center;     // bus space, on the glass's outer face
    [SerializeField] private Vector3 normal = Vector3.left;
    [SerializeField] private Vector3 right = Vector3.forward;
    [SerializeField] private Vector3 up = Vector3.up;
    [SerializeField] private Vector2 halfSize = new Vector2(1.1f, 0.9f);
    [SerializeField] private int maxDrops = 260;
    [SerializeField] private float dropsPerSecond = 35f;
    [SerializeField] private Vector2 dropSize = new Vector2(0.008f, 0.022f);
    [SerializeField] private float[] depth;          // the glass along the normal, row by row (NaN: no glass)
    [SerializeField] private Vector2Int depthGrid;

    private class Drop
    {
        public Transform transform;
        public Vector2 at; // on the glass: along right, along up
    }

    private class Arm
    {
        public Transform transform;
        public Vector3 tip;   // arm space
        public float length;
        public float lastAngle;
    }

    // The glass's plane, in the bus's space (WindscreenFilm lays the mist and the dirt on it).
    public Vector3 GlassCenter => center;
    public Vector3 GlassNormal => normal;
    public Vector3 GlassRight => right;
    public Vector3 GlassUp => up;
    public Vector2 GlassHalfSize => halfSize;
    public float GlassDepth(Vector2 at) => Depth(at);

    private Vehicle vehicle;
    private readonly List<Drop> drops = new List<Drop>();
    private readonly Stack<Transform> spare = new Stack<Transform>();
    private readonly List<Arm> arms = new List<Arm>();
    private Material dropMaterial;
    private Mesh quad;
    private float spawnCarry;

    private void Awake()
    {
        vehicle = GetComponent<Vehicle>();
        dropMaterial = BuildMaterial();
        quad = BuildQuad();
        BusWipers wipers = GetComponent<BusWipers>();
        if (wipers == null)
            return;
        foreach (Transform armTransform in wipers.Arms)
        {
            if (armTransform == null)
                continue;
            // The tip: the arm's mesh corner furthest from its pivot.
            Vector3 tip = Vector3.zero;
            foreach (MeshFilter filter in armTransform.GetComponentsInChildren<MeshFilter>())
            {
                if (filter.sharedMesh == null)
                    continue;
                Bounds b = filter.sharedMesh.bounds;
                for (int c = 0; c < 8; c++)
                {
                    Vector3 corner = armTransform.InverseTransformPoint(filter.transform.TransformPoint(
                        b.center + Vector3.Scale(b.extents, new Vector3((c & 1) == 0 ? -1 : 1, (c & 2) == 0 ? -1 : 1, (c & 4) == 0 ? -1 : 1))));
                    if (corner.sqrMagnitude > tip.sqrMagnitude)
                        tip = corner;
                }
            }
            var arm = new Arm { transform = armTransform, tip = tip };
            arm.length = OnGlass(armTransform.TransformPoint(tip)).magnitude == 0f ? 0f
                : (OnGlass(armTransform.TransformPoint(tip)) - OnGlass(armTransform.position)).magnitude;
            arm.lastAngle = ArmAngle(arm);
            arms.Add(arm);
        }
    }

    // A world point on the glass's plane, as (along right, along up) from its center.
    private Vector2 OnGlass(Vector3 world)
    {
        Vector3 local = transform.InverseTransformPoint(world) - center;
        return new Vector2(Vector3.Dot(local, right), Vector3.Dot(local, up));
    }

    private float ArmAngle(Arm arm)
    {
        Vector2 direction = OnGlass(arm.transform.TransformPoint(arm.tip)) - OnGlass(arm.transform.position);
        return Mathf.Atan2(direction.y, direction.x) * Mathf.Rad2Deg;
    }

    private void Update()
    {
        float dt = Time.deltaTime;
        WorldEnvironment world = WorldEnvironment.Instance;
        float rain = world != null ? world.Rain : 0f;
        float speed = Mathf.Abs(vehicle.ForwardSpeed);

        // New drops: more of them at speed (the bus drives into the rain).
        spawnCarry += dropsPerSecond * rain * (1f + speed / 15f) * dt;
        while (spawnCarry >= 1f)
        {
            spawnCarry -= 1f;
            if (drops.Count >= maxDrops)
                continue;
            // Somewhere there's glass (its corners can be cut off the plane's rectangle).
            for (int attempt = 0; attempt < 4; attempt++)
            {
                Vector2 at = new Vector2(Random.Range(-halfSize.x, halfSize.x), Random.Range(-halfSize.y, halfSize.y));
                if (!float.IsNaN(Depth(at)))
                {
                    AddDrop(at);
                    break;
                }
            }
        }

        // Creeping up the glass at speed; drying off when the rain has stopped.
        float creep = Mathf.Max(0f, speed - 9f) * 0.012f * dt;
        float dry = rain < 0.05f ? dt / 25f : 0f;
        for (int i = drops.Count - 1; i >= 0; i--)
        {
            Drop drop = drops[i];
            if (creep > 0f)
            {
                drop.at.y += creep * Random.Range(0.6f, 1.4f);
                Place(drop);
            }
            if (drop.at.y > halfSize.y || float.IsNaN(Depth(drop.at)) || (dry > 0f && Random.value < dry))
                RemoveAt(i);
        }

        // Wipers: every drop between where each arm was and where it is now, within its reach.
        foreach (Arm arm in arms)
        {
            float angle = ArmAngle(arm);
            float swept = Mathf.DeltaAngle(arm.lastAngle, angle);
            if (Mathf.Abs(swept) > 0.01f)
            {
                Vector2 pivot = OnGlass(arm.transform.position);
                for (int i = drops.Count - 1; i >= 0; i--)
                {
                    Vector2 offset = drops[i].at - pivot;
                    float distance = offset.magnitude;
                    if (distance > arm.length * 1.05f || distance < 0.04f)
                        continue;
                    float dropAngle = Mathf.Atan2(offset.y, offset.x) * Mathf.Rad2Deg;
                    float fromLast = Mathf.DeltaAngle(arm.lastAngle, dropAngle);
                    // Within the arc swept this frame, plus a couple of degrees for the blade.
                    if (fromLast >= Mathf.Min(0f, swept) - 2f && fromLast <= Mathf.Max(0f, swept) + 2f)
                        RemoveAt(i);
                }
            }
            arm.lastAngle = angle;
        }
    }

    private void AddDrop(Vector2 at)
    {
        Transform dropTransform = spare.Count > 0 ? spare.Pop() : NewDrop();
        dropTransform.gameObject.SetActive(true);
        float size = Random.Range(dropSize.x, dropSize.y);
        dropTransform.localScale = new Vector3(size, size * Random.Range(0.85f, 1.15f), 1f);
        var drop = new Drop { transform = dropTransform, at = at };
        Place(drop);
        drops.Add(drop);
    }

    // How far the glass stands out of the plane here (0 without a measured grid; NaN off the
    // glass) - from the grid's nearest points that have glass.
    private float Depth(Vector2 at)
    {
        if (depth == null || depthGrid.x < 2 || depthGrid.y < 2 || depth.Length != depthGrid.x * depthGrid.y)
            return 0f;
        float fx = Mathf.Clamp01((at.x + halfSize.x) / (2f * halfSize.x)) * (depthGrid.x - 1);
        float fy = Mathf.Clamp01((at.y + halfSize.y) / (2f * halfSize.y)) * (depthGrid.y - 1);
        int x0 = Mathf.Min((int)fx, depthGrid.x - 2), y0 = Mathf.Min((int)fy, depthGrid.y - 2);
        float tx = fx - x0, ty = fy - y0;
        float sum = 0f, weight = 0f;
        for (int k = 0; k < 4; k++)
        {
            int x = x0 + (k & 1), y = y0 + (k >> 1);
            float d = depth[y * depthGrid.x + x];
            if (float.IsNaN(d))
                continue;
            float w = ((k & 1) == 0 ? 1f - tx : tx) * ((k >> 1) == 0 ? 1f - ty : ty) + 1e-4f;
            sum += d * w;
            weight += w;
        }
        return weight > 0f ? sum / weight : float.NaN;
    }

    private void Place(Drop drop)
    {
        float outward = Depth(drop.at);
        drop.transform.localPosition = center + right * drop.at.x + up * drop.at.y + normal * ((float.IsNaN(outward) ? 0f : outward) + 0.006f);
        drop.transform.localRotation = Quaternion.LookRotation(-normal, up);
    }

    private void RemoveAt(int index)
    {
        Drop drop = drops[index];
        drops.RemoveAt(index);
        drop.transform.gameObject.SetActive(false);
        spare.Push(drop.transform);
    }

    private Transform NewDrop()
    {
        GameObject drop = new GameObject("RainDrop");
        drop.transform.SetParent(transform, false);
        drop.AddComponent<MeshFilter>().sharedMesh = quad;
        MeshRenderer renderer = drop.AddComponent<MeshRenderer>();
        renderer.sharedMaterial = dropMaterial;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        return drop.transform;
    }

    private static Mesh BuildQuad()
    {
        var mesh = new Mesh { name = "RainDropQuad" };
        mesh.vertices = new[] { new Vector3(-0.5f, -0.5f), new Vector3(0.5f, -0.5f), new Vector3(-0.5f, 0.5f), new Vector3(0.5f, 0.5f) };
        mesh.uv = new[] { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f) };
        mesh.triangles = new[] { 0, 2, 1, 2, 3, 1 };
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        return mesh;
    }

    // A clear bead: bright rim and highlight, see-through middle, glossy so it catches light.
    private static Material BuildMaterial()
    {
        const int size = 32;
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                Vector2 p = new Vector2((x + 0.5f) / size * 2f - 1f, (y + 0.5f) / size * 2f - 1f);
                float r = p.magnitude;
                float body = Mathf.Clamp01((1f - r) * 6f);
                float rim = Mathf.Exp(-Mathf.Pow((r - 0.8f) / 0.12f, 2f));
                float highlight = Mathf.Exp(-((p - new Vector2(-0.3f, 0.35f)).sqrMagnitude) / 0.03f);
                float alpha = Mathf.Clamp01(body * 0.25f + rim * 0.55f + highlight * 0.8f) * body;
                float light = Mathf.Clamp01(0.75f + highlight * 0.25f);
                texture.SetPixel(x, y, new Color(light, light, light * 1.02f, alpha));
            }
        }
        texture.Apply();

        var material = new Material(RuntimeMaterials.LitTransparent) { name = "RainDrop" };
        material.SetTexture("_BaseMap", texture);
        material.SetColor("_BaseColor", new Color(0.9f, 0.93f, 0.97f, 0.85f));
        material.SetFloat("_Smoothness", 0.95f);
        material.SetFloat("_Surface", 1f);
        material.SetFloat("_Blend", 0f);
        material.SetFloat("_Cull", 0f);
        material.SetOverrideTag("RenderType", "Transparent");
        material.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
        material.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        material.SetFloat("_ZWrite", 0f);
        material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        material.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent + 10; // over the glass
        return material;
    }
}
