using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

// The time of day and the weather, run by the server and shown the same on every peer.
// The clock runs at secondsPerHour (80 s - the tachograph's game hour, a whole day in 32 min);
// the server writes it out every second and each peer runs it on between, snapping back if it
// drifts. The weather (sunny / cloudy / rainy, changed from the dev tools, P) blends in over
// blendSeconds: the sun (warm low, white high; the moon at night), the sky, the ambient light
// and fog, the clouds overhead, rain falling around the camera with its sound (muffled inside
// the bus), the road turning wet and glossy and drying off after. Fog thickens with distance
// (exponential squared), so the far hills fade into the haze. The ground and foliage shaders
// read the wetness and the wind from globals set here. With the sun low and clear the bloom
// warms and strengthens and a lens flare comes in (the scene volume's profile, a runtime copy).
public class WorldEnvironment : NetworkBehaviour
{
    public enum Weather : byte { Sunny, Cloudy, Rainy, Snowy }

    public static WorldEnvironment Instance { get; private set; }

    [Header("Clock")]
    [SerializeField] private float secondsPerHour = 80f;
    [SerializeField] private float startHour = 9f;
    [SerializeField] private float sunriseHour = 6f;
    [SerializeField] private float sunsetHour = 20f;

    [Header("Scene")]
    [SerializeField] private Light sun;
    [SerializeField] private Material skyTemplate;      // Skybox/Procedural, copied at runtime
    [SerializeField] private GameObject[] cloudModels;  // Cloud_* meshes; placeholder puffs without
    [SerializeField] private int cloudCount = 46;
    [SerializeField] private float cloudRadius = 850f;
    [SerializeField] private float cloudAltitude = 380f;

    [Header("Weather")]
    [SerializeField] private float blendSeconds = 10f;
    [SerializeField] private float rainPerSecond = 5000f;
    [SerializeField] private float wetSeconds = 25f;
    [SerializeField] private float drySeconds = 120f;

    private readonly NetworkVariable<float> netHour = new NetworkVariable<float>(9f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<float> netTimeScale = new NetworkVariable<float>(1f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<byte> netWeather = new NetworkVariable<byte>(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    private float hour;
    private float writeTimer;
    private float lastNetHour = -1f, lastNetHourAt;
    private float cloudiness = 0.15f; // 0 clear .. 1 overcast
    private float rain;               // 0 .. 1
    private float wetness;            // the road, 0 .. 1
    private float snow;               // snowfall, 0 .. 1
    private float snowCover;          // snow lying on the ground and the road (ice), 0 .. 1
    private ParticleSystem snowParticles;
    private static readonly int SnowId = Shader.PropertyToID("_MuavinSnow");
    private Material sky;
    private Transform cloudRoot;
    private readonly List<Renderer> clouds = new List<Renderer>();
    private Material cloudMaterial;
    // Overcast: a fog-coloured shell inside the far clip, drawn over the sky (the procedural sky
    // alone only turns sunset-orange when thickened).
    private Transform overcastDome;
    private Material overcastMaterial;
    private ParticleSystem rainParticles;
    private Material rainMaterial;
    private AudioSource rainSound;
    private AudioLowPassFilter rainMuffle;
    private readonly List<(Material material, float dry)> roads = new List<(Material, float)>();
    private Bloom bloom;
    private ScreenSpaceLensFlare lensFlare;
    private float bloomBase;
    private Color bloomTintBase = Color.white;

    private static readonly int WetnessId = Shader.PropertyToID("_MuavinWetness");
    private static readonly int WindId = Shader.PropertyToID("_MuavinWind");
    private static readonly int RainId = Shader.PropertyToID("_MuavinRain");
    private static readonly int WindDirId = Shader.PropertyToID("_MuavinWindDir");
    private static readonly int WindowsLitId = Shader.PropertyToID("_MuavinWindowsLit");
    private static readonly int ShopsLitId = Shader.PropertyToID("_MuavinShopsLit");

    public float Hour => hour;
    public float TimeScale => netTimeScale.Value;
    // 0..1: the driver's sun visor down in the bus the local player drives (DashPanel sets it).
    public static float SunVisor { get; private set; }
    private static object sunVisorBy;

    public static void SetSunVisor(object by, bool down)
    {
        if (down)
        {
            sunVisorBy = by;
            SunVisor = 1f;
        }
        else if (sunVisorBy == by || sunVisorBy == null)
        {
            sunVisorBy = null;
            SunVisor = 0f;
        }
    }
    public Weather CurrentWeather => (Weather)netWeather.Value;
    // 0 in daylight, 1 at night - for headlights and such.
    public float Darkness { get; private set; }
    public float Rain => rain;
    public float Snow => snow;

    // How much grip the road gives (1 dry): a little less wet, far less on packed snow and ice.
    // Vehicle scales its tires' friction by it; TrafficManager drives slower for it.
    public static float RoadGrip => Instance == null ? 1f
        : Mathf.Lerp(Mathf.Lerp(1f, 0.95f, Instance.wetness), 0.72f, Instance.snowCover); // a coach on good tires: careful, not skating
    public float Wetness => wetness;
    // 0..1: how thick the morning mist is now.
    public float MorningMist { get; private set; }
    [SerializeField, Range(0f, 1f)] private float morningMistStrength = 0.85f;
    public string ClockText => $"{Mathf.FloorToInt(hour):00}:{Mathf.FloorToInt(hour % 1f * 60f):00}";

    public static string WeatherName(Weather weather) => weather switch
    {
        Weather.Cloudy => "Bulutlu",
        Weather.Rainy => "Yağmurlu",
        Weather.Snowy => "Karlı",
        _ => "Güneşli",
    };

    private void Awake()
    {
        Instance = this;
        hour = startHour;
    }

    public override void OnNetworkSpawn()
    {
        if (IsServer)
            netHour.Value = startHour;
        hour = netHour.Value;
        cloudiness = TargetCloudiness(CurrentWeather);
        rain = CurrentWeather == Weather.Rainy ? 1f : 0f;
        wetness = rain;
    }

    private void Start()
    {
        if (skyTemplate != null)
        {
            sky = new Material(skyTemplate);
            RenderSettings.skybox = sky;
        }
        if (sun != null)
            RenderSettings.sun = sun;
        RenderSettings.ambientMode = AmbientMode.Trilight;
        RenderSettings.fog = true;
        RenderSettings.fogMode = FogMode.ExponentialSquared;
        FindPostEffects();
        BuildClouds();
        BuildRain();
        BuildSnow();
        FindRoads();
        Apply();
    }

    // Dev tools (P).
    [Rpc(SendTo.Server)]
    public void SetWeatherServerRpc(byte weather) => netWeather.Value = (byte)Mathf.Clamp(weather, 0, 3);

    [Rpc(SendTo.Server)]
    public void SetHourServerRpc(float value)
    {
        hour = Mathf.Repeat(value, 24f);
        netHour.Value = hour;
    }

    [Rpc(SendTo.Server)]
    public void SetTimeScaleServerRpc(float scale) => netTimeScale.Value = Mathf.Clamp(scale, 0f, 600f);

    private void Update()
    {
        float dt = Time.deltaTime;
        float scale = IsSpawned ? netTimeScale.Value : 1f;
        hour = Mathf.Repeat(hour + dt * scale / Mathf.Max(1f, secondsPerHour), 24f);
        if (IsSpawned && IsServer)
        {
            writeTimer -= dt;
            if (writeTimer <= 0f)
            {
                writeTimer = 1f;
                netHour.Value = hour;
            }
        }
        else if (IsSpawned)
        {
            // The server's hour as of now: what it last sent, moved on by the time since it came
            // (compared as it stood, a second-old value pulled the clock back every frame at a
            // high time scale - the sun stepping back and forth).
            if (netHour.Value != lastNetHour)
            {
                lastNetHour = netHour.Value;
                lastNetHourAt = Time.time;
            }
            float serverHour = Mathf.Repeat(lastNetHour + (Time.time - lastNetHourAt) * scale / Mathf.Max(1f, secondsPerHour), 24f);
            if (Mathf.Abs(Mathf.DeltaAngle(hour * 15f, serverHour * 15f)) > 0.02f * 15f)
                hour = serverHour; // drifted (or the time was set) - catch up
        }

        Weather weather = IsSpawned ? CurrentWeather : Weather.Sunny;
        float step = dt / Mathf.Max(0.1f, blendSeconds);
        cloudiness = Mathf.MoveTowards(cloudiness, TargetCloudiness(weather), step);
        rain = Mathf.MoveTowards(rain, weather == Weather.Rainy ? 1f : 0f, step);
        snow = Mathf.MoveTowards(snow, weather == Weather.Snowy ? 1f : 0f, step);
        // Snow settles over a couple of minutes and melts (to wet road) far slower.
        snowCover = snow > 0.3f
            ? Mathf.MoveTowards(snowCover, 1f, dt / 120f)
            : Mathf.MoveTowards(snowCover, 0f, dt / 300f);
        wetness = rain > 0.3f
            ? Mathf.MoveTowards(wetness, 1f, dt / wetSeconds)
            : Mathf.MoveTowards(wetness, 0f, dt / drySeconds);
        Apply();
    }

    private static float TargetCloudiness(Weather weather) => weather switch
    {
        Weather.Cloudy => 0.7f,
        Weather.Rainy => 1f,
        Weather.Snowy => 0.9f,
        _ => 0.15f,
    };

    private void Apply()
    {
        // The sun's height: up at sunrise, highest midway, down at sunset (degrees).
        float day = Mathf.InverseLerp(sunriseHour, sunsetHour, hour);
        bool up = hour > sunriseHour && hour < sunsetHour;
        float elevation = up ? Mathf.Sin(day * Mathf.PI) * 62f : -Mathf.Sin(Mathf.Repeat((hour - sunsetHour) / (24f - sunsetHour + sunriseHour), 1f) * Mathf.PI) * 30f;
        float daylight = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-6f, 12f, elevation));
        // Sunrise and sunset under a clear sky: strongest with the sun a few degrees up.
        float golden = Mathf.InverseLerp(-1f, 3f, elevation) * (1f - Mathf.InverseLerp(6f, 22f, elevation)) * (1f - cloudiness);
        Darkness = 1f - Mathf.InverseLerp(0.15f, 0.6f, daylight);
        float overcast = cloudiness;
        // Twilight: the sun just under the horizon - the sky going violet-blue.
        float twilight = Mathf.InverseLerp(-8f, -2f, elevation) * (1f - Mathf.InverseLerp(-1f, 3f, elevation)) * (1f - 0.7f * cloudiness);
        // Morning mist: thick around sunrise, burnt off by mid-morning; thinner in rain (which
        // brings its own murk).
        MorningMist = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(sunriseHour - 1.2f, sunriseHour, hour))
                      * (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(sunriseHour + 1.8f, sunriseHour + 3.5f, hour)))
                      * (1f - 0.6f * rain) * morningMistStrength;

        if (sun != null)
        {
            float lowSun = 1f - Mathf.InverseLerp(4f, 30f, elevation);
            Color sunColor = Color.Lerp(new Color(1f, 0.96f, 0.9f), new Color(1f, 0.58f, 0.32f), lowSun);
            Color moonColor = new Color(0.55f, 0.65f, 1f);
            float sunIntensity = 2f * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-1f, 10f, elevation)) * (1f - 0.75f * overcast) * (1f - 0.45f * MorningMist);
            float moonIntensity = 0.22f * Mathf.InverseLerp(-1f, -8f, elevation) * (1f - 0.7f * overcast);
            // Light travels west in the morning, north at noon, east in the evening.
            float travel = 270f + day * 180f;
            if (sunIntensity >= moonIntensity)
            {
                sun.transform.rotation = Quaternion.Euler(Mathf.Max(elevation, 2f), travel, 0f);
                sun.color = sunColor;
                sun.intensity = sunIntensity;
            }
            else
            {
                sun.transform.rotation = Quaternion.Euler(40f, 200f, 0f);
                sun.color = moonColor;
                sun.intensity = moonIntensity;
            }
            sun.shadowStrength = Mathf.Lerp(0.95f, 0.25f, Mathf.Max(overcast, MorningMist * 0.7f));
        }

        // Ambient and fog: blue-white by day, grey under clouds, dark blue at night.
        Color skyDay = Color.Lerp(new Color(0.55f, 0.65f, 0.8f), new Color(0.55f, 0.57f, 0.6f), overcast);
        Color night = new Color(0.075f, 0.085f, 0.13f); // moonlit, not pitch black
        float dim = Mathf.Lerp(1f, 0.7f, overcast * rain + overcast * 0.2f);
        RenderSettings.ambientSkyColor = Color.Lerp(night, skyDay * dim, daylight);
        Color equator = Color.Lerp(night * 0.8f, skyDay * 0.75f * dim, daylight);
        // Low sun: the horizon glows warm; twilight: violet.
        equator = Color.Lerp(equator, new Color(0.95f, 0.55f, 0.38f) * 0.8f, golden * 0.55f);
        equator = Color.Lerp(equator, new Color(0.32f, 0.26f, 0.45f), twilight * 0.5f);
        RenderSettings.ambientEquatorColor = equator;
        RenderSettings.ambientGroundColor = Color.Lerp(night * 0.5f, new Color(0.3f, 0.28f, 0.25f) * dim, daylight);
        RenderSettings.reflectionIntensity = Mathf.Lerp(0.15f, 1f, daylight);
        Color haze = Color.Lerp(new Color(0.72f, 0.8f, 0.9f), new Color(0.6f, 0.62f, 0.65f), overcast);
        Color fog = Color.Lerp(new Color(0.03f, 0.035f, 0.06f), haze * dim, daylight);
        fog = Color.Lerp(fog, new Color(1f, 0.66f, 0.48f) * Mathf.Lerp(0.5f, 0.95f, daylight), golden * 0.6f); // sunset haze
        fog = Color.Lerp(fog, new Color(0.24f, 0.2f, 0.36f), twilight * 0.45f);
        fog = Color.Lerp(fog, new Color(0.82f, 0.84f, 0.86f) * Mathf.Lerp(0.35f, 1f, daylight), MorningMist * 0.85f); // pale mist
        RenderSettings.fogColor = fog;
        // Where the fog all but hides things (~93%): far on a clear day, closer under cloud and
        // rain, and down to a couple of hundred meters in the morning mist.
        float fogEnd = Mathf.Lerp(Mathf.Lerp(1100f, 850f, overcast), 520f, rain);
        fogEnd = Mathf.Lerp(fogEnd, 150f, MorningMist);
        // No further than the graphics quality draws the world (RouteCulling stops at
        // GraphicsQuality.MaxViewRange): the fog closes in before its edge.
        fogEnd = Mathf.Min(fogEnd, GraphicsQuality.MaxViewRange * 0.8f);
        RenderSettings.fogDensity = 1.63f / fogEnd;
        RenderSettings.fogStartDistance = 0f;
        RenderSettings.fogEndDistance = fogEnd;

        if (sky != null)
        {
            sky.SetFloat("_Exposure", Mathf.Lerp(0.06f, Mathf.Lerp(1.3f, 0.75f, overcast), daylight));
            sky.SetColor("_SkyTint", Color.Lerp(Color.Lerp(new Color(0.5f, 0.5f, 0.5f), new Color(0.52f, 0.42f, 0.6f), twilight),
                new Color(0.42f, 0.43f, 0.45f), overcast));
            // A thicker atmosphere reddens the low sun's sky (the procedural sky does the rest).
            sky.SetFloat("_AtmosphereThickness", Mathf.Lerp(1f, 1.7f, Mathf.Max(golden, twilight * 0.8f)));
            sky.SetFloat("_SunSize", Mathf.Lerp(0.04f, 0f, overcast));
            sky.SetColor("_GroundColor", Color.Lerp(night, haze * 0.8f, daylight));
        }

        if (overcastMaterial != null)
        {
            Color shell = RenderSettings.fogColor;
            shell.a = Mathf.Lerp(0f, 0.93f, Mathf.InverseLerp(0.25f, 1f, overcast));
            overcastMaterial.SetColor("_BaseColor", shell);
            overcastDome.gameObject.SetActive(shell.a > 0.01f);
        }
        UpdateClouds(daylight);
        UpdateRain();
        // Unlit streaks: only as bright as the light around (lit by the headlights' glare at night).
        if (rainMaterial != null)
            rainMaterial.SetColor("_BaseColor", Color.white * Mathf.Lerp(0.18f, 1f, daylight));
        foreach (var road in roads)
            road.material.SetFloat("_Smoothness", Mathf.Lerp(road.dry, 0.82f, wetness));

        Shader.SetGlobalFloat(WetnessId, Mathf.Max(wetness, snowCover * 0.3f));
        Shader.SetGlobalFloat(SnowId, snowCover);
        Shader.SetGlobalFloat(RainId, rain);
        Shader.SetGlobalFloat(WindId, Mathf.Lerp(0.35f, 0.9f, cloudiness) + rain * 0.5f);
        float windAngle = (35f + Mathf.Sin(Time.time * 0.013f) * 40f) * Mathf.Deg2Rad;
        Shader.SetGlobalVector(WindDirId, new Vector4(Mathf.Cos(windAngle), 0f, Mathf.Sin(windAngle), 0f));
        // The buildings' windows after dark (MuavinSim/Window): a few lit, more in the evening.
        float dusk = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.2f, 0.7f, Darkness));
        Shader.SetGlobalFloat(WindowsLitId, WindowsLitShare(hour) * dusk);
        Shader.SetGlobalFloat(ShopsLitId, (hour > 8f && hour < 22.5f ? 0.9f : 0.12f) * dusk);

        // The driver's sun visor down (DashPanel, on the bus the local player drives) takes most
        // of the low sun's glare out of the view.
        float shade = 1f - 0.85f * SunVisor;
        if (bloom != null)
        {
            bloom.intensity.Override(bloomBase * (1f + 0.9f * golden * shade));
            bloom.tint.Override(Color.Lerp(bloomTintBase, new Color(1f, 0.82f, 0.62f), golden * 0.7f * shade));
        }
        if (lensFlare != null)
            lensFlare.intensity.Override(0.9f * golden * shade);
    }

    // The share of the buildings' windows lit at night, by the hour: most in the evening, fewer
    // toward midnight, only a few in the small hours, some early risers before dawn.
    private static float WindowsLitShare(float hour)
    {
        if (hour >= 17f && hour < 23f)
            return 0.22f;
        if (hour >= 23f)
            return Mathf.Lerp(0.22f, 0.1f, hour - 23f);
        if (hour < 1f)
            return Mathf.Lerp(0.1f, 0.05f, hour);
        if (hour < 5f)
            return 0.05f;
        if (hour < 7f)
            return Mathf.Lerp(0.05f, 0.12f, (hour - 5f) / 2f);
        return 0.15f;
    }

    // The global volume's bloom and a lens flare, in a runtime copy of its profile.
    private void FindPostEffects()
    {
        foreach (Volume volume in FindObjectsByType<Volume>())
        {
            if (!volume.isGlobal || volume.sharedProfile == null)
                continue;
            VolumeProfile profile = volume.profile; // instanced: the asset stays as it is
            if (profile.TryGet(out bloom))
            {
                bloomBase = bloom.intensity.value;
                bloomTintBase = bloom.tint.overrideState ? bloom.tint.value : Color.white;
                // A far headlight or lamp is a pixel or two of very bright light: unclamped, the
                // bloom flared up whenever one crossed a pixel (a flash out in the dark at night).
                bloom.clamp.Override(12f);
                bloom.highQualityFiltering.Override(true);
            }
            if (!profile.TryGet(out lensFlare))
                lensFlare = profile.Add<ScreenSpaceLensFlare>(true);
            lensFlare.active = true;
            lensFlare.intensity.Override(0f);
            Grade(profile);
            return;
        }
    }

    // The game's look, between real and drawn: a little more contrast and colour than the camera
    // gives, the shadows a touch cool and the light a touch warm (the way a photograph of a
    // sunny Anatolian road looks), so the flat-coloured models sit together with the textured
    // road. Over the scene's own settings, in the runtime copy.
    private static void Grade(VolumeProfile profile)
    {
        T Get<T>() where T : VolumeComponent
        {
            if (!profile.TryGet(out T component))
                component = profile.Add<T>(true);
            component.active = true;
            return component;
        }
        ColorAdjustments color = Get<ColorAdjustments>();
        color.contrast.Override(16f);
        color.saturation.Override(12f);
        color.postExposure.Override(0.25f);
        ShadowsMidtonesHighlights tones = Get<ShadowsMidtonesHighlights>();
        tones.shadows.Override(new Vector4(0.96f, 0.99f, 1.06f, -0.02f));
        tones.midtones.Override(new Vector4(1f, 1f, 1f, 0f));
        tones.highlights.Override(new Vector4(1.04f, 1.0f, 0.95f, 0.02f));
        WhiteBalance balance = Get<WhiteBalance>();
        balance.temperature.Override(5f);
        Vignette vignette = Get<Vignette>();
        vignette.intensity.Override(0.2f);
        vignette.smoothness.Override(0.45f);
    }

    // A ring of clouds over the camera, the more of them shown the cloudier, darker with rain.
    private void BuildClouds()
    {
        cloudRoot = new GameObject("Clouds").transform;

        GameObject dome = RuntimeMaterials.Primitive(PrimitiveType.Sphere);
        Destroy(dome.GetComponent<Collider>());
        dome.name = "OvercastDome";
        dome.transform.SetParent(cloudRoot, false);
        dome.transform.localScale = Vector3.one * OvercastRadius * 2f; // kept inside the far clip (UpdateClouds)
        Renderer domeRenderer = dome.GetComponent<Renderer>();
        domeRenderer.shadowCastingMode = ShadowCastingMode.Off;
        domeRenderer.receiveShadows = false;
        if (RuntimeMaterials.UnlitTransparent != null)
        {
            overcastMaterial = new Material(RuntimeMaterials.UnlitTransparent);
            overcastMaterial.SetFloat("_Surface", 1f);
            overcastMaterial.SetFloat("_Blend", 0f);
            overcastMaterial.SetFloat("_Cull", (float)CullMode.Front); // seen from inside
            overcastMaterial.SetOverrideTag("RenderType", "Transparent");
            overcastMaterial.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            overcastMaterial.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            overcastMaterial.SetFloat("_ZWrite", 0f);
            overcastMaterial.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            overcastMaterial.renderQueue = 2501; // first after the sky, under every other transparent
            domeRenderer.sharedMaterial = overcastMaterial;
        }
        overcastDome = dome.transform;
        cloudMaterial = new Material(RuntimeMaterials.LitEmission);
        cloudMaterial.SetFloat("_Smoothness", 0f);
        var random = new System.Random(7);
        for (int i = 0; i < cloudCount; i++)
        {
            GameObject cloud;
            bool model = cloudModels != null && cloudModels.Length > 0;
            if (model)
            {
                cloud = Instantiate(cloudModels[i % cloudModels.Length], cloudRoot);
            }
            else
            {
                cloud = new GameObject("Cloud");
                cloud.transform.SetParent(cloudRoot, false);
                int puffs = 4 + random.Next(4);
                for (int p = 0; p < puffs; p++)
                {
                    GameObject puff = RuntimeMaterials.Primitive(PrimitiveType.Sphere);
                    Destroy(puff.GetComponent<Collider>());
                    puff.transform.SetParent(cloud.transform, false);
                    puff.transform.localPosition = new Vector3((float)(random.NextDouble() - 0.5) * 2.4f, (float)random.NextDouble() * 0.35f, (float)(random.NextDouble() - 0.5) * 1.2f);
                    float size = 0.8f + (float)random.NextDouble() * 0.8f;
                    puff.transform.localScale = new Vector3(size * 1.3f, size * 0.6f, size);
                }
            }
            float angle = (float)random.NextDouble() * Mathf.PI * 2f;
            float distance = Mathf.Sqrt((float)random.NextDouble()) * cloudRadius;
            cloud.transform.localPosition = new Vector3(Mathf.Cos(angle) * distance, cloudAltitude + (float)random.NextDouble() * 120f, Mathf.Sin(angle) * distance);
            cloud.transform.localRotation = Quaternion.Euler(0f, (float)random.NextDouble() * 360f, 0f);
            float scale = model ? 0.7f + (float)random.NextDouble() * 0.7f : 70f + (float)random.NextDouble() * 70f;
            cloud.transform.localScale = Vector3.one * scale;
            foreach (Renderer renderer in cloud.GetComponentsInChildren<Renderer>())
            {
                renderer.sharedMaterial = cloudMaterial;
                renderer.shadowCastingMode = ShadowCastingMode.Off;
                renderer.receiveShadows = false;
                clouds.Add(renderer);
            }
        }
    }

    // The overcast shell's radius at most - and always just inside the camera's far plane.
    // RouteCulling pulls the far plane in with the fog (710 m in rain, 900 m at the lowest
    // quality, 260 m in the morning mist): a 900 m shell beyond it was clipped away in the
    // middle of the view (where its depth is greatest) and drawn only toward the edges - a
    // clear patch in an overcast sky wherever one looked up.
    private const float OvercastRadius = 900f;

    private void UpdateClouds(float daylight)
    {
        Camera camera = Camera.main;
        if (cloudRoot == null)
            return;
        if (camera != null)
        {
            Vector3 position = camera.transform.position;
            cloudRoot.position = new Vector3(position.x, 0f, position.z);
            if (overcastDome != null)
            {
                overcastDome.position = position;
                float diameter = Mathf.Min(OvercastRadius, camera.farClipPlane * 0.9f) * 2f;
                if (Mathf.Abs(overcastDome.localScale.x - diameter) > 1f)
                    overcastDome.localScale = Vector3.one * diameter;
            }
        }
        int shown = Mathf.RoundToInt(clouds.Count * Mathf.Lerp(0.15f, 1f, cloudiness));
        for (int i = 0; i < clouds.Count; i++)
            clouds[i].enabled = i < shown;
        Color white = Color.Lerp(new Color(1f, 1f, 1f), new Color(0.5f, 0.52f, 0.55f), rain * 0.8f + cloudiness * 0.2f);
        cloudMaterial.SetColor("_BaseColor", white);
        cloudMaterial.EnableKeyword("_EMISSION");
        cloudMaterial.SetColor("_EmissionColor", white * Mathf.Lerp(0.02f, 0.45f, daylight) * (1f - rain * 0.5f));
    }

    // Streaks in a box over the camera (world space, so the bus drives through them), stopped by
    // whatever they hit - the bus's roof keeps the cabin dry.
    private void BuildRain()
    {
        GameObject rainObject = new GameObject("Rain");
        rainObject.transform.SetParent(transform, false);
        rainParticles = rainObject.AddComponent<ParticleSystem>();
        rainParticles.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = rainParticles.main;
        main.loop = true;
        main.startLifetime = 1.4f;
        main.startSpeed = 0f;
        main.startSize = 0.025f;
        main.startColor = new Color(0.75f, 0.8f, 0.88f, 0.4f);
        main.gravityModifier = 0f;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.maxParticles = 12000;
        var velocity = rainParticles.velocityOverLifetime;
        velocity.enabled = true;
        velocity.space = ParticleSystemSimulationSpace.World;
        velocity.x = new ParticleSystem.MinMaxCurve(-0.6f, 0.6f);
        velocity.y = new ParticleSystem.MinMaxCurve(-17f, -14f);
        velocity.z = new ParticleSystem.MinMaxCurve(-0.6f, 0.6f);
        var shape = rainParticles.shape;
        shape.shapeType = ParticleSystemShapeType.Box;
        shape.scale = new Vector3(44f, 1f, 44f);
        var emission = rainParticles.emission;
        emission.rateOverTime = 0f;
        var collision = rainParticles.collision;
        collision.enabled = true;
        collision.type = ParticleSystemCollisionType.World;
        collision.mode = ParticleSystemCollisionMode.Collision3D;
        collision.quality = ParticleSystemCollisionQuality.Low;
        collision.lifetimeLoss = 1f;
        collision.radiusScale = 0.5f;
        // Only the world's still things stop a drop (roofs, canopies, the ground): the moving ones
        // cost the most to test and gain nothing - the buses' insides are kept clear anyway
        // (KeepOutOfBuses), and a drop through a passing car's roof isn't seen.
        collision.enableDynamicColliders = false;
        var renderer = rainObject.GetComponent<ParticleSystemRenderer>();
        renderer.renderMode = ParticleSystemRenderMode.Stretch;
        renderer.velocityScale = 0.035f;
        renderer.lengthScale = 1f;
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        if (RuntimeMaterials.ParticlesTransparent != null)
        {
            var material = new Material(RuntimeMaterials.ParticlesTransparent);
            material.SetFloat("_Surface", 1f);
            material.SetFloat("_Blend", 0f);
            material.SetOverrideTag("RenderType", "Transparent");
            material.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            material.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            material.SetFloat("_ZWrite", 0f);
            material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            material.renderQueue = (int)RenderQueue.Transparent;
            material.SetColor("_BaseColor", Color.white);
            renderer.sharedMaterial = material;
            rainMaterial = material;
        }
        rainParticles.Play();

        // Rainfall: broadband hiss with a soft low patter, as a 2D loop.
        int length = ProceduralAudio.SampleRate * 4;
        var random = new System.Random(4242);
        float[] hiss = ProceduralAudio.BandNoise(length, 500f, 7000f, random);
        float[] patter = ProceduralAudio.BandNoise(length, 80f, 600f, random);
        for (int i = 0; i < length; i++)
            hiss[i] = hiss[i] * 0.7f + patter[i] * 0.5f;
        rainSound = rainObject.AddComponent<AudioSource>();
        rainSound.clip = ProceduralAudio.ToClip("Rain", hiss, 0.8f);
        rainSound.loop = true;
        rainSound.spatialBlend = 0f;
        rainSound.volume = 0f;
        rainSound.Play();
        rainMuffle = rainObject.AddComponent<AudioLowPassFilter>();
        rainMuffle.cutoffFrequency = 22000f;
    }

    // Snowfall: slow, drifting flakes around the camera (like the rain, softer and wider).
    private void BuildSnow()
    {
        GameObject snowObject = new GameObject("Snow");
        snowObject.transform.SetParent(transform, false);
        snowParticles = snowObject.AddComponent<ParticleSystem>();
        snowParticles.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = snowParticles.main;
        main.loop = true;
        main.startLifetime = 9f;
        main.startSpeed = 0f;
        main.startSize = new ParticleSystem.MinMaxCurve(0.03f, 0.07f);
        main.startColor = new Color(1f, 1f, 1f, 0.85f);
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.maxParticles = 16000;
        var velocity = snowParticles.velocityOverLifetime;
        velocity.enabled = true;
        velocity.space = ParticleSystemSimulationSpace.World;
        velocity.x = new ParticleSystem.MinMaxCurve(-0.8f, 0.8f);
        velocity.y = new ParticleSystem.MinMaxCurve(-1.6f, -0.9f);
        velocity.z = new ParticleSystem.MinMaxCurve(-0.8f, 0.8f);
        var noise = snowParticles.noise;
        noise.enabled = true;
        noise.strength = 0.6f;
        noise.frequency = 0.4f;
        var shape = snowParticles.shape;
        shape.shapeType = ParticleSystemShapeType.Box;
        shape.scale = new Vector3(50f, 1f, 50f);
        var emission = snowParticles.emission;
        emission.rateOverTime = 0f;
        var collision = snowParticles.collision;
        collision.enabled = true;
        collision.type = ParticleSystemCollisionType.World;
        collision.mode = ParticleSystemCollisionMode.Collision3D;
        collision.quality = ParticleSystemCollisionQuality.Low;
        collision.lifetimeLoss = 1f;
        collision.enableDynamicColliders = false;
        var renderer = snowObject.GetComponent<ParticleSystemRenderer>();
        renderer.renderMode = ParticleSystemRenderMode.Billboard;
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        if (rainMaterial != null)
            renderer.sharedMaterial = rainMaterial; // the same soft white particle
        snowParticles.Play();
    }

    private void UpdateRain()
    {
        if (rainParticles == null)
            return;
        Camera camera = Camera.main;
        if (camera != null)
        {
            Vector3 position = camera.transform.position;
            Vector3 ahead = Vector3.ProjectOnPlane(camera.transform.forward, Vector3.up) * 8f;
            rainParticles.transform.position = position + ahead + Vector3.up * 14f;
        }
        var emission = rainParticles.emission;
        emission.rateOverTime = rainPerSecond * rain * GraphicsQuality.ParticleShare;
        if (snowParticles != null)
        {
            snowParticles.transform.position = rainParticles.transform.position - Vector3.up * 4f;
            var snowEmission = snowParticles.emission;
            snowEmission.rateOverTime = 1800f * snow * GraphicsQuality.ParticleShare;
        }

        KeepOutOfBuses(rainParticles, rain);
        KeepOutOfBuses(snowParticles, snow);

        bool sheltered = camera != null && BusInterior.FindContaining(camera.transform.position) != null;
        rainSound.volume = rain * (sheltered ? 0.5f : 0.38f);
        rainMuffle.cutoffFrequency = Mathf.Lerp(rainMuffle.cutoffFrequency, sheltered ? 1400f : 22000f, 0.1f);
    }

    // No rain or snow in a bus: the falling drops met its thin roof collider only now and then
    // (fast, at low collision quality, on a moving body) and fell through into the cabin - any
    // inside a bus near the camera now go.
    private ParticleSystem.Particle[] fallBuffer;
    private readonly List<BusInterior> nearBuses = new List<BusInterior>();
    // The players' cars near by: their hull box (no cabin volume of their own) - flakes blown
    // in sideways through the windows were seen inside.
    private readonly List<(Transform car, Bounds box)> nearCars = new List<(Transform, Bounds)>();

    private void KeepOutOfBuses(ParticleSystem fall, float amount)
    {
        if (fall == null || amount <= 0.01f || fall.particleCount == 0)
            return;
        nearBuses.Clear();
        Vector3 around = fall.transform.position;
        foreach (BusInterior bus in BusInterior.All)
        {
            if (bus == null || !bus.isActiveAndEnabled)
                continue;
            Vector3 offset = bus.transform.position - around;
            offset.y = 0f;
            if (offset.sqrMagnitude < 45f * 45f)
                nearBuses.Add(bus);
        }
        nearCars.Clear();
        foreach (Vehicle vehicle in Vehicle.All)
        {
            if (vehicle == null || !vehicle.IsCar || !vehicle.isActiveAndEnabled || !vehicle.TryGetComponent(out BoxCollider hull))
                continue;
            Vector3 offset = vehicle.transform.position - around;
            offset.y = 0f;
            if (offset.sqrMagnitude < 45f * 45f)
                nearCars.Add((vehicle.transform, new Bounds(hull.center, hull.size)));
        }
        if (nearBuses.Count == 0 && nearCars.Count == 0)
            return;
        if (fallBuffer == null || fallBuffer.Length < fall.main.maxParticles)
            fallBuffer = new ParticleSystem.Particle[fall.main.maxParticles];
        int count = fall.GetParticles(fallBuffer);
        bool changed = false;
        for (int i = 0; i < count; i++)
        {
            Vector3 position = fallBuffer[i].position;
            bool inside = false;
            foreach (BusInterior bus in nearBuses)
            {
                if (bus.Contains(position))
                {
                    inside = true;
                    break;
                }
            }
            if (!inside)
            {
                foreach ((Transform car, Bounds box) in nearCars)
                {
                    if (box.Contains(car.InverseTransformPoint(position)))
                    {
                        inside = true;
                        break;
                    }
                }
            }
            if (inside)
            {
                fallBuffer[i].remainingLifetime = 0f;
                changed = true;
            }
        }
        if (changed)
            fall.SetParticles(fallBuffer, count);
    }

    // The road's own materials (copies), to make glossy while wet.
    private void FindRoads()
    {
        var copies = new Dictionary<Material, Material>();
        foreach (Renderer renderer in FindObjectsByType<Renderer>())
        {
            Material[] materials = renderer.sharedMaterials;
            bool changed = false;
            for (int i = 0; i < materials.Length; i++)
            {
                Material source = materials[i];
                if (source == null || !source.HasProperty("_Smoothness"))
                    continue;
                string name = source.name;
                if (!name.Contains("Asphalt") && !name.Contains("Road"))
                    continue;
                if (!copies.TryGetValue(source, out Material copy))
                {
                    copy = new Material(source) { name = source.name + " (wet)" };
                    copies[source] = copy;
                    roads.Add((copy, source.GetFloat("_Smoothness")));
                }
                materials[i] = copy;
                changed = true;
            }
            if (changed)
                renderer.sharedMaterials = materials;
        }
    }
}
