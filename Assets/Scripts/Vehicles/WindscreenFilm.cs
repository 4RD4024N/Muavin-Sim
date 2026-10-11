using UnityEngine;

// What else is on the windscreen besides the rain (every peer, from the synced switches):
// - mist on the inside: the glass fogs up when it's much colder than the cabin and the air is
//   damp (rain, snow, wet roads, morning mist, a full bus) and nothing moves the air over it -
//   recirculating, the fan off or the engine off. The demister clears it in seconds; fresh air
//   from the fan, slowly; an open window helps.
// - dirt on the outside: road dust at speed, bugs on a warm dry day, spray and slush off a wet
//   road - cell by cell over the glass, kept by the server (Vehicle.GlassDirt...). The washer
//   (its button on the dash, the wipers coming on with it) and rain only get the wipers' swept
//   area cleaner, never spotless; the top, the corners and what's dried on come off with the
//   rest stops' brush and bucket.
// Laid over the glass on the plane WindscreenRain measured; the washer's spray from below it.
[RequireComponent(typeof(Vehicle))]
public class WindscreenFilm : MonoBehaviour
{
    [SerializeField] private float fogRise = 0.012f;     // per second, recirculating on a cold wet day
    [SerializeField] private float demistRate = 0.09f;   // per second, the demister on
    // Fast enough to see on a trip (a warm day's motorway leg bugs it up in ~5 min, any road dusts
    // it in ~15): slower, the glass hardly showed it and the rest stops' wash had nothing to do.
    [SerializeField] private float bugRate = 0.0035f;    // per second at highway speed on a warm dry day
    [SerializeField] private float mudRate = 0.003f;     // per second at speed on a soaked road
    [SerializeField] private float washRate = 0.25f;     // per second, squirting with the wipers going
    [SerializeField] private float dustRate = 0.0011f;   // per second at highway speed, any weather
    private const float WashFloor = 0.15f;               // the haze the washer leaves on the swept area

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
    // Overall (the cells' average while the bus is networked, this peer's own estimate before).
    public float Dirt => vehicle != null && vehicle.HasGlassCells ? cachedAverage : localDirt;
    private float localDirt, cachedAverage;
    private Texture2D grimeMask;
    private Color32[] dirtPattern;
    private bool grimeStale = true;
    private float grimeRebuildAt;
    // The brush's foam: a sheet over the dirt, masked cell by cell like it (VehicleGlass).
    private Renderer foam;
    private Material foamMaterial;
    private Texture2D foamMask;
    private Color32[] foamPattern;
    private int foamPatternSize;
    private bool foamStale = true;
    private float foamRebuildAt;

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
        grime = Sheet("Dirt", 0.003f / scale, grimeMaterial, wholeGlass: true);
        vehicle.GlassDirtList.OnListChanged += _ => grimeStale = true;
        foamMaterial = FilmMaterial("WindscreenFoam", null, new Color(1f, 1f, 1f, 0f));
        foamMaterial.renderQueue += 1; // over the dirt
        foam = Sheet("Foam", 0.006f / scale, foamMaterial, wholeGlass: true);
        vehicle.GlassFoamList.OnListChanged += _ => foamStale = true;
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
        float dust = dustRate * Mathf.InverseLerp(8f, 25f, speed);
        bool wiping = wipers != null && wipers.Running;
        float cleaning = (settings.Washing && wiping ? washRate : 0f) + (wiping ? 0.01f * rain : 0f);
        localDirt = Mathf.Clamp01(localDirt + (bugs + mud + dust - cleaning) * dt);
        if (vehicle.IsServer && vehicle.IsSpawned)
        {
            vehicle.ServerSoilGlass((bugs + mud + dust) * dt);
            vehicle.ServerWashGlass(cleaning * dt, WashFloor);
            vehicle.ServerFoamStep(dt, wiping && (settings.Washing || rain > 0.3f));
        }

        Show(mist, mistMaterial, Fog * 0.8f);
        UpdateGrime();
        UpdateFoam();
        UpdateWasher(settings.Washing);
    }

    // The grime drawn from the cells: a mask over the dirt pattern, rebuilt when they change (a
    // few times a second at most).
    private void UpdateGrime()
    {
        if (grime == null)
            return;
        if (!vehicle.HasGlassCells)
        {
            Show(grime, grimeMaterial, localDirt * 0.75f);
            return;
        }
        if (!grimeStale || Time.time < grimeRebuildAt)
            return;
        grimeStale = false;
        grimeRebuildAt = Time.time + 0.15f;
        cachedAverage = vehicle.GlassDirtAverage;
        BuildGrimeMask();
        Show(grime, grimeMaterial, cachedAverage > 0.01f ? 0.85f : 0f);
    }

    // The dirt pattern (tiled across the glass at its own scale) times each cell's dirt, eased
    // between cells.
    private void BuildGrimeMask()
    {
        const int width = 192, height = 112;
        if (grimeMask == null)
        {
            grimeMask = new Texture2D(width, height, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, name = "WindscreenGrime" };
            grimeMaterial.SetTexture("_BaseMap", grimeMask);
            Texture2D pattern = DirtTexture();
            dirtPattern = pattern.GetPixels32();
            Destroy(pattern);
        }
        var pixels = new Color32[width * height];
        float tilesX = glass.GlassHalfSize.x / Mathf.Max(0.01f, glass.GlassHalfSize.y) * 1.6f, tilesY = 1.6f;
        for (int y = 0; y < height; y++)
        {
            float v = (y + 0.5f) / height;
            float cellY = v * Vehicle.GlassRows - 0.5f;
            int r0 = Mathf.Clamp(Mathf.FloorToInt(cellY), 0, Vehicle.GlassRows - 1), r1 = Mathf.Min(r0 + 1, Vehicle.GlassRows - 1);
            float ty = Mathf.Clamp01(cellY - r0);
            for (int x = 0; x < width; x++)
            {
                float u = (x + 0.5f) / width;
                float cellX = u * Vehicle.GlassColumns - 0.5f;
                int c0 = Mathf.Clamp(Mathf.FloorToInt(cellX), 0, Vehicle.GlassColumns - 1), c1 = Mathf.Min(c0 + 1, Vehicle.GlassColumns - 1);
                float tx = Mathf.Clamp01(cellX - c0);
                float dirt = Mathf.Lerp(Mathf.Lerp(vehicle.GlassDirtCell(c0, r0), vehicle.GlassDirtCell(c1, r0), tx),
                    Mathf.Lerp(vehicle.GlassDirtCell(c0, r1), vehicle.GlassDirtCell(c1, r1), tx), ty);
                int px = (int)(u * tilesX * 256f) & 255, py = (int)(v * tilesY * 256f) & 255;
                Color32 p = dirtPattern[py * 256 + px];
                pixels[y * width + x] = new Color32(p.r, p.g, p.b, (byte)Mathf.Clamp(p.a * dirt * 0.9f, 0f, 255f));
            }
        }
        grimeMask.SetPixels32(pixels);
        grimeMask.Apply(false);
    }

    // The foam drawn from its cells: where the brush went, suds; rinsed or dried, gone.
    private void UpdateFoam()
    {
        if (foam == null || !foamStale || Time.time < foamRebuildAt)
            return;
        foamStale = false;
        foamRebuildAt = Time.time + 0.1f;
        if (!vehicle.AnyGlassFoam)
        {
            Show(foam, foamMaterial, 0f);
            return;
        }
        const int width = 192, height = 112;
        if (foamMask == null)
        {
            foamMask = new Texture2D(width, height, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, name = "WindscreenFoamMask" };
            foamMaterial.SetTexture("_BaseMap", foamMask);
            // The foam picture (Resources/WashKit/WindscreenFoam), whatever its import settings
            // (copied through the GPU when it isn't readable); drawn here without one.
            Texture2D source = Resources.Load<Texture2D>("WashKit/WindscreenFoam");
            Texture2D pattern = source != null ? Readable(source, 256) : FoamTexture();
            foamPatternSize = pattern.width;
            foamPattern = pattern.GetPixels32();
            if (pattern != source)
                Destroy(pattern);
        }
        var pixels = new Color32[width * height];
        float tilesX = glass.GlassHalfSize.x * 2f / 0.4f, tilesY = glass.GlassHalfSize.y * 2f / 0.4f; // the pattern is ~40 cm across
        int n = foamPatternSize;
        for (int y = 0; y < height; y++)
        {
            float v = (y + 0.5f) / height;
            float cellY = v * Vehicle.GlassRows - 0.5f;
            int r0 = Mathf.Clamp(Mathf.FloorToInt(cellY), 0, Vehicle.GlassRows - 1), r1 = Mathf.Min(r0 + 1, Vehicle.GlassRows - 1);
            float ty = Mathf.Clamp01(cellY - r0);
            for (int x = 0; x < width; x++)
            {
                float u = (x + 0.5f) / width;
                float cellX = u * Vehicle.GlassColumns - 0.5f;
                int c0 = Mathf.Clamp(Mathf.FloorToInt(cellX), 0, Vehicle.GlassColumns - 1), c1 = Mathf.Min(c0 + 1, Vehicle.GlassColumns - 1);
                float tx = Mathf.Clamp01(cellX - c0);
                float amount = Mathf.Lerp(Mathf.Lerp(vehicle.GlassFoamCell(c0, r0), vehicle.GlassFoamCell(c1, r0), tx),
                    Mathf.Lerp(vehicle.GlassFoamCell(c0, r1), vehicle.GlassFoamCell(c1, r1), tx), ty);
                int px = (int)(u * tilesX * n) % n, py = (int)(v * tilesY * n) % n;
                Color32 p = foamPattern[py * n + px];
                // Thin foam shows only its densest suds; thick foam fills in.
                float alpha = Mathf.Clamp01((p.a / 255f - (1f - amount) * 0.7f) * 1.6f) * Mathf.Clamp01(amount * 3f);
                pixels[y * width + x] = new Color32(p.r, p.g, p.b, (byte)(alpha * 235f));
            }
        }
        foamMask.SetPixels32(pixels);
        foamMask.Apply(false);
        Show(foam, foamMaterial, 1f);
    }

    // A square copy of 'texture' at 'size' that the CPU can read (a blit through a render target).
    private static Texture2D Readable(Texture2D texture, int size)
    {
        RenderTexture target = RenderTexture.GetTemporary(size, size, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        RenderTexture before = RenderTexture.active;
        Graphics.Blit(texture, target);
        RenderTexture.active = target;
        var copy = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Repeat };
        copy.ReadPixels(new Rect(0, 0, size, size), 0, 0);
        copy.Apply();
        RenderTexture.active = before;
        RenderTexture.ReleaseTemporary(target);
        return copy;
    }

    // Car-shampoo suds: bubbles of many sizes in clumps over a thin film (alpha = how dense).
    private static Texture2D FoamTexture()
    {
        const int size = 256;
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Repeat };
        var random = new System.Random(5150);
        var alpha = new float[size * size];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
                alpha[y * size + x] = 0.35f * Mathf.PerlinNoise(x * 0.025f + 3f, y * 0.025f + 9f);
        }
        for (int b = 0; b < 900; b++)
        {
            int cx = random.Next(size), cy = random.Next(size);
            float clump = Mathf.PerlinNoise(cx * 0.02f + 40f, cy * 0.02f + 17f);
            if (random.NextDouble() > clump * 1.4f)
                continue;
            float radius = 1.5f + (float)random.NextDouble() * (random.NextDouble() < 0.2 ? 7f : 3f);
            int reach = Mathf.CeilToInt(radius) + 1;
            for (int dy = -reach; dy <= reach; dy++)
            {
                for (int dx = -reach; dx <= reach; dx++)
                {
                    float d = Mathf.Sqrt(dx * dx + dy * dy) / radius;
                    if (d > 1f)
                        continue;
                    // A bubble: a bright rim, a clearer middle.
                    float bubble = Mathf.Lerp(0.55f, 1f, Mathf.SmoothStep(0f, 1f, d));
                    int px = (cx + dx + size) % size, py = (cy + dy + size) % size;
                    alpha[py * size + px] = Mathf.Max(alpha[py * size + px], bubble);
                }
            }
        }
        for (int i = 0; i < alpha.Length; i++)
        {
            float shade = Mathf.Lerp(0.88f, 1f, alpha[i]);
            texture.SetPixel(i % size, i / size, new Color(shade, shade, Mathf.Min(1f, shade + 0.04f), alpha[i]));
        }
        texture.Apply();
        return texture;
    }

    private void OnDestroy()
    {
        if (grimeMask != null)
            Destroy(grimeMask);
        if (foamMask != null)
            Destroy(foamMask);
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
        // The glass's outer face as a plane the jets' drops stop on (the windscreen has no
        // collider of its own - without it they flew on through into the cabin).
        GameObject face = new GameObject("WasherGlassPlane");
        face.transform.SetParent(transform, false);
        // Through the glass's low part, where the jets strike it (a raked screen stands further
        // out at the bottom than at its middle): never behind the glass there.
        Vector2 struck = new Vector2(0f, -glass.GlassHalfSize.y * 0.8f);
        float depthThere = glass.GlassDepth(struck);
        face.transform.localPosition = glass.GlassCenter + glass.GlassUp * struck.y
            + glass.GlassNormal * ((float.IsNaN(depthThere) ? 0f : depthThere) + 0.005f / scale);
        face.transform.localRotation = Quaternion.FromToRotation(Vector3.up, glass.GlassNormal);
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
            // Onto the glass and no further: they stop there, run a moment and are gone.
            ParticleSystem.CollisionModule collision = spray.collision;
            collision.enabled = true;
            collision.type = ParticleSystemCollisionType.Planes;
            collision.SetPlane(0, face.transform);
            collision.dampen = 1f;
            collision.bounce = 0f;
            collision.lifetimeLoss = 0.7f;
            collision.radiusScale = 0.5f;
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
    // 'wholeGlass': its texture spans the glass once (0-1), not tiled at the glass's aspect.
    private Renderer Sheet(string name, float offset, Material material, bool wholeGlass = false)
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
                uvs[i] = wholeGlass ? new Vector2((float)x / columns, (float)y / rows)
                    : new Vector2((float)x / columns * (half.x / Mathf.Max(0.01f, half.y)), (float)y / rows);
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
