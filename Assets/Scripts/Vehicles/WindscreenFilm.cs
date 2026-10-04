using UnityEngine;

// What else is on the windscreen besides the rain (every peer, from the synced switches):
// - mist on the inside: the glass fogs up when it's much colder than the cabin and the air is
//   damp (rain, snow, wet roads, morning mist, a full bus) and nothing moves the air over it -
//   recirculating, the fan off or the engine off. The demister clears it in seconds; fresh air
//   from the fan, slowly; an open window helps.
// - dirt on the outside: bugs on a warm dry day at speed, spray and slush off a wet road. The
//   wipers alone only smear it; the washer (its button on the dash, the wipers coming on with it)
//   cleans it off, and rain slowly does too.
// Laid over the glass on the plane WindscreenRain measured; the washer's spray from below it.
[RequireComponent(typeof(Vehicle))]
public class WindscreenFilm : MonoBehaviour
{
    [SerializeField] private float fogRise = 0.012f;     // per second, recirculating on a cold wet day
    [SerializeField] private float demistRate = 0.09f;   // per second, the demister on
    [SerializeField] private float bugRate = 0.0012f;    // per second at highway speed on a warm dry day
    [SerializeField] private float mudRate = 0.0015f;    // per second at speed on a soaked road
    [SerializeField] private float washRate = 0.25f;     // per second, squirting with the wipers going

    private Vehicle vehicle;
    private WindscreenRain glass;
    private BusClimate climate;
    private BusWipers wipers;
    private Renderer mist, grime;
    private Material mistMaterial, grimeMaterial;
    private ParticleSystem[] sprays = new ParticleSystem[0];
    private AudioSource pump;
    private AudioClip squirt;
    private bool wasWashing;
    private int passengers;
    private float nextCount;

    public float Fog { get; private set; }
    public float Dirt { get; private set; }

    private void Awake()
    {
        vehicle = GetComponent<Vehicle>();
    }

    private void Start()
    {
        glass = GetComponent<WindscreenRain>();
        climate = GetComponent<BusClimate>();
        wipers = GetComponent<BusWipers>();
        if (glass == null)
        {
            enabled = false;
            return;
        }
        float scale = Mathf.Max(0.0001f, Mathf.Abs(transform.lossyScale.x));
        // Bus-space offsets off the glass's outer face: the mist a little inside it, the dirt on it.
        mistMaterial = FilmMaterial("WindscreenMist", MistTexture(), new Color(0.86f, 0.88f, 0.9f, 0f));
        grimeMaterial = FilmMaterial("WindscreenDirt", DirtTexture(), new Color(0.42f, 0.36f, 0.27f, 0f));
        mist = Sheet("Mist", -0.016f / scale, mistMaterial);
        grime = Sheet("Dirt", 0.003f / scale, grimeMaterial);
        BuildWasher(scale);
    }

    private void Update()
    {
        if (glass == null)
            return;
        float dt = Time.deltaTime;
        Vehicle.CabinSettings settings = vehicle.Cabin;
        WorldEnvironment world = WorldEnvironment.Instance;
        float speed = Mathf.Abs(vehicle.ForwardSpeed);
        bool running = vehicle.EngineRunning;
        if (Time.time >= nextCount)
        {
            nextCount = Time.time + 2f;
            passengers = 0;
            foreach (Passenger passenger in Passenger.All)
            {
                if (passenger != null && passenger.IsSeated)
                    passengers++;
            }
        }

        // Mist.
        float rain = world != null ? world.Rain : 0f;
        float snow = world != null ? world.Snow : 0f;
        float damp = Mathf.Clamp01(Mathf.Max(Mathf.Max(rain, snow), Mathf.Max(world != null ? world.Wetness * 0.6f : 0f, world != null ? world.MorningMist : 0f))
                                   + passengers * 0.012f);
        float cabinAir = climate != null && !float.IsNaN(climate.CabinTemperature) ? climate.CabinTemperature : 20f;
        float outsideAir = climate != null && !float.IsNaN(climate.OutsideTemperature) ? climate.OutsideTemperature : 20f;
        float coldGlass = Mathf.InverseLerp(4f, 14f, cabinAir - outsideAir);
        bool fresh = running && !settings.Recirculate && settings.Fan > 0;
        float rise = coldGlass * damp * (fresh ? fogRise * 0.15f : fogRise);
        float clear = (running && settings.Defrost ? demistRate : 0f)
            + (fresh ? 0.004f * settings.Fan : 0f)
            + (settings.WindowLeft || settings.WindowRight ? 0.015f : 0f)
            + (coldGlass <= 0f ? 0.01f : 0f);
        Fog = Mathf.Clamp01(Fog + (rise - clear) * dt);

        // Dirt.
        bool dryWarmDay = world != null && rain < 0.05f && snow < 0.05f && world.Darkness < 0.4f && outsideAir > 12f;
        float bugs = dryWarmDay ? bugRate * Mathf.InverseLerp(12f, 25f, speed) : 0f;
        float mud = world != null ? mudRate * Mathf.Max(world.Wetness, snow) * Mathf.InverseLerp(5f, 20f, speed) : 0f;
        bool wiping = wipers != null && wipers.Running;
        float cleaning = (settings.Washing && wiping ? washRate : 0f) + (wiping ? 0.01f * rain : 0f);
        Dirt = Mathf.Clamp01(Dirt + (bugs + mud - cleaning) * dt);

        Show(mist, mistMaterial, Fog * 0.8f);
        Show(grime, grimeMaterial, Dirt * 0.75f);
        UpdateWasher(settings.Washing);
    }

    private static void Show(Renderer sheet, Material material, float alpha)
    {
        if (sheet == null)
            return;
        bool visible = alpha > 0.01f;
        if (sheet.enabled != visible)
            sheet.enabled = visible;
        if (!visible)
            return;
        Color color = material.GetColor("_BaseColor");
        color.a = alpha;
        material.SetColor("_BaseColor", color);
    }

    // --- The washer: a squirt of fluid from two jets under the glass, and the pump's whine ---

    private void UpdateWasher(bool washing)
    {
        if (washing && !wasWashing)
        {
            if (pump != null && squirt != null)
                pump.PlayOneShot(squirt, 0.6f);
            foreach (ParticleSystem spray in sprays)
                spray.Play();
        }
        else if (!washing && wasWashing)
        {
            foreach (ParticleSystem spray in sprays)
                spray.Stop();
        }
        wasWashing = washing;
    }

    private void BuildWasher(float scale)
    {
        Vector3 bottom = glass.GlassCenter - glass.GlassUp * glass.GlassHalfSize.y * 0.95f + glass.GlassNormal * (0.08f / scale);
        Material droplets = RuntimeMaterials.ParticlesTransparent != null ? new Material(RuntimeMaterials.ParticlesTransparent) : null;
        var list = new System.Collections.Generic.List<ParticleSystem>();
        foreach (float side in new[] { -0.4f, 0.4f })
        {
            GameObject jet = new GameObject("WasherJet");
            jet.transform.SetParent(transform, false);
            jet.transform.localPosition = bottom + glass.GlassRight * glass.GlassHalfSize.x * side;
            // Up the glass and onto it.
            jet.transform.localRotation = Quaternion.LookRotation(glass.GlassUp * 0.8f - glass.GlassNormal * 0.6f, glass.GlassNormal);
            ParticleSystem spray = jet.AddComponent<ParticleSystem>();
            spray.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            ParticleSystem.MainModule main = spray.main;
            main.playOnAwake = false;
            main.loop = true;
            main.duration = 1f;
            main.startLifetime = 0.35f;
            main.startSpeed = new ParticleSystem.MinMaxCurve(3f, 5f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.015f, 0.03f);
            main.startColor = new Color(0.75f, 0.88f, 1f, 0.55f);
            main.gravityModifier = 0.6f;
            main.simulationSpace = ParticleSystemSimulationSpace.Local;
            main.scalingMode = ParticleSystemScalingMode.Hierarchy;
            ParticleSystem.EmissionModule emission = spray.emission;
            emission.rateOverTime = 140f;
            ParticleSystem.ShapeModule shape = spray.shape;
            shape.shapeType = ParticleSystemShapeType.Cone;
            shape.angle = 8f;
            shape.radius = 0.005f;
            ParticleSystemRenderer drawn = jet.GetComponent<ParticleSystemRenderer>();
            if (droplets != null)
                drawn.sharedMaterial = droplets;
            list.Add(spray);
        }
        sprays = list.ToArray();

        GameObject sound = new GameObject("WasherPump");
        sound.transform.SetParent(transform, false);
        sound.transform.localPosition = bottom;
        pump = sound.AddComponent<AudioSource>();
        pump.playOnAwake = false;
        pump.spatialBlend = 1f;
        pump.minDistance = 1.5f;
        pump.maxDistance = 20f;
        pump.dopplerLevel = 0f;
        squirt = ProceduralAudio.AirHiss("WasherSquirt", 2.4f, 1.6f, 900f, 6500f, 2468);
    }

    // --- The sheets laid over the glass ---

    // A grid over the glass's plane, following its curve, 'offset' (bus space) out along its
    // normal from its outer face; cells off the glass left out.
    private Renderer Sheet(string name, float offset, Material material)
    {
        const int columns = 24, rows = 16;
        Vector2 half = glass.GlassHalfSize;
        var vertices = new Vector3[(columns + 1) * (rows + 1)];
        var uvs = new Vector2[vertices.Length];
        var onGlass = new bool[vertices.Length];
        for (int y = 0; y <= rows; y++)
        {
            for (int x = 0; x <= columns; x++)
            {
                int i = y * (columns + 1) + x;
                Vector2 at = new Vector2(Mathf.Lerp(-half.x, half.x, (float)x / columns), Mathf.Lerp(-half.y, half.y, (float)y / rows));
                float depth = glass.GlassDepth(at);
                onGlass[i] = !float.IsNaN(depth);
                vertices[i] = glass.GlassCenter + glass.GlassRight * at.x + glass.GlassUp * at.y
                    + glass.GlassNormal * ((float.IsNaN(depth) ? 0f : depth) + offset);
                uvs[i] = new Vector2((float)x / columns * (half.x / Mathf.Max(0.01f, half.y)), (float)y / rows);
            }
        }
        var triangles = new System.Collections.Generic.List<int>();
        for (int y = 0; y < rows; y++)
        {
            for (int x = 0; x < columns; x++)
            {
                int a = y * (columns + 1) + x, b = a + 1, c = a + columns + 1, d = c + 1;
                if (!onGlass[a] || !onGlass[b] || !onGlass[c] || !onGlass[d])
                    continue;
                triangles.AddRange(new[] { a, c, b, b, c, d });
            }
        }
        var mesh = new Mesh { name = name + "Sheet", vertices = vertices, uv = uvs };
        mesh.SetTriangles(triangles, 0);
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();

        GameObject sheet = new GameObject("Windscreen" + name);
        sheet.transform.SetParent(transform, false);
        sheet.AddComponent<MeshFilter>().sharedMesh = mesh;
        MeshRenderer renderer = sheet.AddComponent<MeshRenderer>();
        renderer.sharedMaterial = material;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        renderer.enabled = false;
        return renderer;
    }

    private static Material FilmMaterial(string name, Texture2D texture, Color color)
    {
        Material material = new Material(RuntimeMaterials.LitTransparent) { name = name };
        material.SetTexture("_BaseMap", texture);
        material.SetColor("_BaseColor", color);
        material.SetFloat("_Smoothness", 0.2f);
        material.SetFloat("_Surface", 1f);
        material.SetFloat("_Blend", 0f);
        material.SetFloat("_Cull", 0f);
        material.SetOverrideTag("RenderType", "Transparent");
        material.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
        material.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        material.SetFloat("_ZWrite", 0f);
        material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        material.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent + 5;
        return material;
    }

    // Soft cloudy mist, thicker toward the edges and the bottom of the glass.
    private static Texture2D MistTexture()
    {
        const int size = 128;
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Repeat };
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float u = (float)x / size, v = (float)y / size;
                float cloud = Mathf.PerlinNoise(u * 6f, v * 6f) * 0.6f + Mathf.PerlinNoise(u * 19f + 3f, v * 19f + 7f) * 0.4f;
                float alpha = Mathf.Clamp01(0.55f + cloud * 0.6f);
                texture.SetPixel(x, y, new Color(1f, 1f, 1f, alpha));
            }
        }
        texture.Apply();
        return texture;
    }

    // Dust with dark specks and splats (bugs, dried drops).
    private static Texture2D DirtTexture()
    {
        const int size = 256;
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Repeat };
        var random = new System.Random(8642);
        var alpha = new float[size * size];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
                alpha[y * size + x] = 0.25f + 0.35f * Mathf.PerlinNoise(x * 0.03f + 11f, y * 0.03f + 5f);
        }
        for (int s = 0; s < 260; s++)
        {
            int cx = random.Next(size), cy = random.Next(size);
            float radius = 1f + (float)random.NextDouble() * (random.NextDouble() < 0.15 ? 5f : 2f);
            for (int dy = -6; dy <= 6; dy++)
            {
                for (int dx = -6; dx <= 6; dx++)
                {
                    float d = Mathf.Sqrt(dx * dx + dy * dy);
                    if (d > radius)
                        continue;
                    int px = (cx + dx + size) % size, py = (cy + dy + size) % size;
                    alpha[py * size + px] = Mathf.Max(alpha[py * size + px], Mathf.Lerp(1f, 0.6f, d / radius));
                }
            }
        }
        for (int i = 0; i < alpha.Length; i++)
        {
            float dark = alpha[i] > 0.8f ? 0.55f : 1f;
            texture.SetPixel(i % size, i / size, new Color(dark, dark, dark, alpha[i]));
        }
        texture.Apply();
        return texture;
    }
}
