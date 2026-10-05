using System.Collections.Generic;
using UnityEngine;

// The route's street lamps after dark (WorldEnvironment.Darkness): every lamp's glass glows
// (the Env_LampLight material, a runtime copy), and a small pool of real lights is moved to the
// lamps nearest the camera (the route has about a thousand - one light each would be far too
// many), each pointing down from the model's Point_Light marker, with a road lamp's "batwing"
// spread (a cookie made here): more light out at the sides than straight down, so the road
// between the poles is lit about as well as under them. Under every lamp near the
// camera hangs a faint cone of lit haze down to the ground (MuavinSim/LightCone, instanced).
public class StreetLights : MonoBehaviour
{
    [SerializeField] private int poolSize = 24;
    [SerializeField] private float reach = 220f;
    [SerializeField] private float intensity = 320f;
    [SerializeField] private Color color = new Color(1f, 0.82f, 0.55f);
    [SerializeField] private float onDarkness = 0.45f;
    [SerializeField] private Material coneMaterial;       // MuavinSim/LightCone
    [SerializeField] private float coneIntensity = 0.12f;
    [SerializeField] private float coneReach = 350f;
    [SerializeField, Range(0.1f, 1f)] private float coneSpread = 0.45f; // base radius per meter of drop

    private readonly List<Vector3> heads = new List<Vector3>();
    private readonly List<Material> glass = new List<Material>();
    private readonly List<Light> pool = new List<Light>();
    private Color glassGlow;
    private float level = -1f;
    private float nextPick;
    private Matrix4x4[] cones = new Matrix4x4[0];   // one per head: apex at the head, base on the ground
    private Matrix4x4[] nearCones = new Matrix4x4[0];
    private int nearConeCount;
    private Mesh coneMesh;
    private Material cone;

    private readonly Dictionary<Material, Material> copies = new Dictionary<Material, Material>();

    private void OnDestroy()
    {
        WorldOrigin.Shifted -= OnWorldShifted;
        RouteSet.Changed -= Scan;
    }

    // The world's origin moved (WorldOrigin): the lamps did too.
    private void OnWorldShifted(Vector3 delta)
    {
        for (int i = 0; i < heads.Count; i++)
            heads[i] += delta;
        Matrix4x4 move = Matrix4x4.Translate(delta);
        for (int i = 0; i < cones.Length; i++)
            cones[i] = move * cones[i];
        nearConeCount = 0;
        nextPick = 0f;
    }

    private void Start()
    {
        WorldOrigin.Shifted += OnWorldShifted;
        RouteSet.Changed += Scan;
        Scan();

        Texture2D lampCookie = BatwingCookie(128);
        for (int i = 0; i < poolSize; i++)
        {
            GameObject lamp = new GameObject("StreetLamp");
            lamp.transform.SetParent(transform, false);
            lamp.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
            Light light = lamp.AddComponent<Light>();
            light.type = LightType.Spot;
            light.spotAngle = 125f;
            light.innerSpotAngle = 60f;
            light.range = 35f;
            light.cookie = lampCookie;
            light.color = color;
            light.shadows = LightShadows.None;
            light.enabled = false;
            pool.Add(light);
        }
    }

    // The lamps of what's in the world now (the active route): their heads, and their glass
    // in the lit copy of its material.
    private void Scan()
    {
        heads.Clear();
        foreach (Transform marker in FindObjectsByType<Transform>(FindObjectsInactive.Exclude))
        {
            if (marker.name == "Point_Light")
                heads.Add(marker.position);
        }

        foreach (Renderer renderer in FindObjectsByType<Renderer>(FindObjectsInactive.Exclude))
        {
            Material[] materials = renderer.sharedMaterials;
            bool changed = false;
            for (int i = 0; i < materials.Length; i++)
            {
                if (materials[i] == null || !materials[i].name.StartsWith("Env_LampLight") || copies.ContainsValue(materials[i]))
                    continue;
                if (!copies.TryGetValue(materials[i], out Material copy))
                {
                    copy = new Material(materials[i]) { name = materials[i].name + " (lit)" };
                    copy.EnableKeyword("_EMISSION");
                    copies[materials[i]] = copy;
                    glass.Add(copy);
                }
                materials[i] = copy;
                changed = true;
            }
            if (changed)
                renderer.sharedMaterials = materials;
        }
        glassGlow = new Color(1f, 0.85f, 0.6f);
        BuildCones();
        level = -1f; // the new glass lit to match
        nextPick = 0f;
        Debug.Log($"[StreetLights] {heads.Count} lamp heads, {glass.Count} lamp materials.");
    }

    private void Update()
    {
        WorldEnvironment world = WorldEnvironment.Instance;
        float target = world != null ? Mathf.InverseLerp(onDarkness - 0.15f, onDarkness + 0.15f, world.Darkness) : 0f;
        if (!Mathf.Approximately(target, level))
        {
            level = Mathf.MoveTowards(Mathf.Max(0f, level), target, Time.deltaTime * 0.5f);
            foreach (Material material in glass)
                material.SetColor("_EmissionColor", glassGlow * (0.05f + 5f * level));
            foreach (Light light in pool)
                light.intensity = intensity * level;
            if (cone != null)
                cone.SetFloat("_Intensity", coneIntensity * level);
        }
        DrawCones();

        if (Time.time < nextPick)
            return;
        nextPick = Time.time + 0.5f;
        Camera camera = Camera.main;
        if (level <= 0.01f || camera == null)
        {
            foreach (Light light in pool)
                light.enabled = false;
            nearConeCount = 0;
            return;
        }
        PickCones(camera.transform.position);

        // The nearest heads to the camera (a partial selection: the pool is small).
        Vector3 eye = camera.transform.position;
        var nearest = new List<(float d, Vector3 p)>();
        float limit = reach * reach;
        foreach (Vector3 head in heads)
        {
            float d = (head - eye).sqrMagnitude;
            if (d > limit)
                continue;
            nearest.Add((d, head));
        }
        nearest.Sort((a, b) => a.d.CompareTo(b.d));
        int lit = Mathf.Min(pool.Count, GraphicsQuality.StreetLights); // fewer at a lower graphics quality
        for (int i = 0; i < pool.Count; i++)
        {
            bool used = i < nearest.Count && i < lit;
            pool[i].enabled = used;
            if (used)
                pool[i].transform.position = nearest[i].p;
        }
    }

    // Each head's drop to whatever is under it (the road, the ground), as a cone's transform.
    private void BuildCones()
    {
        nearConeCount = 0;
        if (coneMaterial == null || heads.Count == 0)
        {
            cones = new Matrix4x4[0];
            nearCones = new Matrix4x4[0];
            return;
        }
        if (cone == null)
        {
            cone = new Material(coneMaterial) { enableInstancing = true };
            cone.SetFloat("_Intensity", 0f);
            coneMesh = ConeMesh(24);
        }
        cones = new Matrix4x4[heads.Count];
        for (int i = 0; i < heads.Count; i++)
        {
            Vector3 head = heads[i] - Vector3.up * 0.15f; // just under the lamp glass
            float drop = Physics.Raycast(head, Vector3.down, out RaycastHit hit, 25f, ~0, QueryTriggerInteraction.Ignore) ? hit.distance : 8.5f;
            float radius = drop * coneSpread;
            cones[i] = Matrix4x4.TRS(head, Quaternion.identity, new Vector3(radius, drop, radius));
        }
        nearCones = new Matrix4x4[cones.Length];
    }

    private void PickCones(Vector3 eye)
    {
        nearConeCount = 0;
        float limit = coneReach * coneReach;
        foreach (Matrix4x4 matrix in cones)
        {
            if (((Vector3)matrix.GetColumn(3) - eye).sqrMagnitude <= limit)
                nearCones[nearConeCount++] = matrix;
        }
    }

    private void DrawCones()
    {
        if (cone == null || nearConeCount == 0 || level <= 0.01f)
            return;
        if (RoadGenerator.Instance != null && !RoadGenerator.Instance.HasRoad)
            return; // the route is hidden (Q)
        var renderParams = new RenderParams(cone)
        {
            shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off,
            receiveShadows = false,
            worldBounds = new Bounds(Camera.main != null ? Camera.main.transform.position : Vector3.zero, Vector3.one * (coneReach * 2f + 50f)),
        };
        for (int start = 0; start < nearConeCount; start += 1023)
            Graphics.RenderMeshInstanced(renderParams, coneMesh, 0, nearCones, Mathf.Min(1023, nearConeCount - start), start);
    }

    // An open cone: apex at the origin, base radius 1 at y = -1, faces outward.
    private static Mesh ConeMesh(int sides)
    {
        var vertices = new Vector3[sides * 2];
        var triangles = new int[sides * 6];
        for (int i = 0; i < sides; i++)
        {
            float angle = i * Mathf.PI * 2f / sides;
            vertices[i] = new Vector3(0f, 0f, 0f);
            vertices[sides + i] = new Vector3(Mathf.Cos(angle), -1f, Mathf.Sin(angle));
        }
        for (int i = 0; i < sides; i++)
        {
            int next = (i + 1) % sides;
            int t = i * 6;
            // Outward-facing with Unity's clockwise front faces, seen from outside.
            triangles[t] = i;
            triangles[t + 1] = next;
            triangles[t + 2] = sides + i;
            triangles[t + 3] = next;
            triangles[t + 4] = sides + next;
            triangles[t + 5] = sides + i;
        }
        var mesh = new Mesh { name = "LampCone", vertices = vertices, triangles = triangles };
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        return mesh;
    }

    // The spot's view, r from the axis (0) to its 62.5-degree edge (1): the ground x out from
    // under a lamp h up is lit as cos^3 / h^2, so the pattern grows as 1 / cos^3 to even it out,
    // up to about 57 degrees out, then fades to the edge.
    private static Texture2D BatwingCookie(int size)
    {
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false, true)
        {
            name = "LampBatwingCookie",
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
        };
        float edge = Mathf.Tan(62.5f * Mathf.Deg2Rad);
        var pixels = new Color[size * size];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float u = (x + 0.5f) / size * 2f - 1f;
                float v = (y + 0.5f) / size * 2f - 1f;
                float r = Mathf.Sqrt(u * u + v * v);
                float tan = r * edge;
                float spread = Mathf.Pow(1f + tan * tan, 1.5f) / 6.2f;
                float value = Mathf.Clamp01(spread) * Mathf.Clamp01((1f - r) / 0.2f);
                pixels[y * size + x] = new Color(value, value, value, value);
            }
        }
        texture.SetPixels(pixels);
        texture.Apply(false, true);
        return texture;
    }
}
