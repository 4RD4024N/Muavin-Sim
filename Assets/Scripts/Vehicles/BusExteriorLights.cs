using UnityEngine;

// The bus's lights, on every peer from WorldEnvironment: the headlights (two spots at the lamps,
// lenses lit) while the engine runs and it's getting dark or raining; after dark the cabin's
// ceiling lights (their glow, plus a few real lights down the aisle) and a soft light on the
// instrument cluster. The headlights throw a dipped beam (a cookie made here): a flat-topped
// pool of light, cut off sharply at the horizon and reaching a little higher on the
// roadside, brightest just under the cut. The main beam (U, Vehicle.HighBeam) adds a long,
// narrower pool over it while the lights are on; the flasher (Y held, Vehicle.Flashing) shows
// it whenever the engine runs, day or night. At the back: the tail lamps glow with the
// headlights and brighten when braking (with a red light on the road behind), and reversing
// lights the reverse lamps white with a light on the road behind - from the synced brake and gear.
[RequireComponent(typeof(Vehicle))]
public class BusExteriorLights : MonoBehaviour
{
    [SerializeField] private Light[] headlights = new Light[0];   // dipped beam
    [SerializeField] private Light[] highBeams = new Light[0];    // main beam
    [SerializeField] private Renderer lensRenderer;     // Lights_Head, glowing brighter when on
    [SerializeField] private Renderer[] dashHighBeam = new Renderer[0]; // the cluster's blue lamp, if the model has one
    [SerializeField] private Renderer[] tailLamps = new Renderer[0];     // red position lenses (Lights_Tail)
    [SerializeField] private Renderer[] brakeLamps = new Renderer[0];    // red brake lenses (Lights_Brake; none: the tail lenses brighten)
    [SerializeField] private Renderer[] reverseLamps = new Renderer[0];  // white lenses (Lights_Reverse, or stand-ins)
    [SerializeField] private Light[] brakeGlows = new Light[0];
    [SerializeField] private Light[] reverseLights = new Light[0];
    [SerializeField] private float brakeGlowIntensity = 3f;
    [SerializeField] private float reverseIntensity = 70f;
    // The lamps sit 0.8 m up and meet the road at a grazing angle (5% of the beam at 15 m), so
    // they take this much; the cookies hold the near road back and throw the light ahead.
    [SerializeField] private float lowBeamIntensity = 12000f;
    [SerializeField] private float highBeamIntensity = 26000f;
    [SerializeField] private float darknessOn = 0.35f;
    [SerializeField] private float rainOn = 0.3f;
    [SerializeField] private Light[] cabinLights = new Light[0];
    [SerializeField] private Renderer[] ceilingRenderers = new Renderer[0]; // Bus_CeilingLight parts
    [SerializeField] private Light clusterLight;
    [SerializeField] private float cabinIntensity = 0.9f;
    [SerializeField] private float cabinDarkness = 0.4f;
    // By day the windows light the cabin from all round, which the sun and the sky alone don't
    // reach far inside (the hull shades it): the cabin's lamps as a soft cool fill instead,
    // fading out toward evening as the lamps themselves come on.
    [SerializeField] private float daylightFill = 0.3f;
    private static readonly Color DaylightColor = new Color(0.9f, 0.95f, 1f), LampColor = new Color(1f, 0.95f, 0.88f);

    private Vehicle vehicle;
    private Material lens;
    private Color lensBase;
    private float level;
    // How bright its headlights are now (0 off, 1 dipped, up to ~1.6 with the main beam).
    public float HeadlightLevel => level + highLevel * 0.6f;
    private float highLevel;
    private float brakeLevel;
    private float reverseLevel;
    private Material[] tailGlass = new Material[0];
    private Material[] brakeGlass = new Material[0];
    private Material[] reverseGlass = new Material[0];
    private float cabin = -1f;
    private Material[] ceilingGlass = new Material[0];
    private Material[] ledStrips = new Material[0]; // Bus_CeilingLight_LED: the ambient strip (BusMods)

    // Fitted by BusModsVisual: the headlamps' tint and strength, and the strip's color (null: it
    // lights white with the ceiling).
    private Color headlightColor = new Color(1f, 0.9f, 0.74f);
    private float headlightBoost = 1f;
    private Color? ambient;
    private bool stripWasOff;

    // The light switch on the dash (Vehicle.Cabin.Lights): parking lamps only, dipped beam, or
    // automatic (after dark or in rain / snow). The fog lamps: a pair low at the front - the
    // model's Lights_Fog_Front* lenses if it has them, else under the headlamps - and the rear
    // one brightening the tail lenses (or the model's Lights_Fog_Rear*).
    [SerializeField] private float fogIntensityShare = 0.3f; // of the dipped beam's
    private float parkLevel, fogFrontLevel, fogRearLevel;
    private Light[] fogLights = new Light[0];
    private Material[] fogFrontGlass = new Material[0];
    private Material[] fogRearGlass = new Material[0];

    public bool HeadlampsOn => level > 0.5f;

    public void SetMods(Color headlamp, float boost, Color? strip)
    {
        headlightColor = headlamp;
        headlightBoost = boost;
        ambient = strip;
        foreach (Light light in headlights)
        {
            if (light != null)
                light.color = headlamp;
        }
        foreach (Light light in highBeams)
        {
            if (light != null)
                light.color = headlamp;
        }
        cabin = -1f; // the strip relit
    }

    private void Awake()
    {
        vehicle = GetComponent<Vehicle>();
        if (lensRenderer != null)
        {
            lens = lensRenderer.material;
            lensBase = lens.IsKeywordEnabled("_EMISSION") ? lens.GetColor("_EmissionColor") : Color.black;
            lens.EnableKeyword("_EMISSION");
        }
        var glass = new System.Collections.Generic.List<Material>();
        var strips = new System.Collections.Generic.List<Material>();
        foreach (Renderer part in ceilingRenderers)
        {
            if (part == null)
                continue;
            foreach (Material material in part.materials)
            {
                if (!material.name.StartsWith("Bus_CeilingLight"))
                    continue;
                material.EnableKeyword("_EMISSION");
                if (material.name.StartsWith("Bus_CeilingLight_LED"))
                    strips.Add(material);
                else
                    glass.Add(material);
            }
        }
        ceilingGlass = glass.ToArray();
        ledStrips = strips.ToArray();

        Texture2D beam = DippedBeamCookie(256);
        foreach (Light light in headlights)
        {
            if (light != null && light.type == LightType.Spot)
                light.cookie = beam;
        }
        foreach (Renderer lamp in dashHighBeam)
        {
            if (lamp == null)
                continue;
            Material own = lamp.material;
            own.EnableKeyword("_EMISSION");
            own.SetColor("_EmissionColor", Color.black);
        }
        tailGlass = OwnGlass(tailLamps);
        brakeGlass = OwnGlass(brakeLamps);
        reverseGlass = OwnGlass(reverseLamps);
        Texture2D main = MainBeamCookie(256);
        foreach (Light light in highBeams)
        {
            if (light != null && light.type == LightType.Spot)
                light.cookie = main;
        }
        BuildFogLamps();
    }

    private void BuildFogLamps()
    {
        var front = new System.Collections.Generic.List<Renderer>();
        var rear = new System.Collections.Generic.List<Renderer>();
        foreach (Renderer part in GetComponentsInChildren<Renderer>(true))
        {
            if (part.name.StartsWith("Lights_Fog_Front"))
                front.Add(part);
            else if (part.name.StartsWith("Lights_Fog_Rear"))
                rear.Add(part);
        }
        fogFrontGlass = OwnGlass(front.ToArray());
        fogRearGlass = OwnGlass(rear.ToArray());

        // Where they shine from: the model's lenses, or 35 cm under each dipped headlamp.
        var origins = new System.Collections.Generic.List<Vector3>();
        foreach (Renderer lens in front)
            origins.Add(lens.bounds.center);
        if (origins.Count == 0)
        {
            foreach (Light headlamp in headlights)
            {
                if (headlamp != null && origins.Count < 2)
                    origins.Add(headlamp.transform.position - transform.up * 0.35f);
            }
        }
        Quaternion aim = Quaternion.LookRotation(-transform.right, transform.up) * Quaternion.Euler(7f, 0f, 0f); // ahead, a little down
        var lights = new System.Collections.Generic.List<Light>();
        foreach (Vector3 origin in origins)
        {
            GameObject lamp = new GameObject("FogLamp");
            lamp.transform.SetParent(transform, false);
            lamp.transform.SetPositionAndRotation(origin - transform.right * 0.05f, aim);
            Light light = lamp.AddComponent<Light>();
            light.type = LightType.Spot;
            light.spotAngle = 95f;
            light.innerSpotAngle = 60f;
            light.range = 28f;
            light.color = new Color(1f, 0.93f, 0.78f);
            light.shadows = LightShadows.None;
            light.enabled = false;
            lights.Add(light);
        }
        fogLights = lights.ToArray();
    }

    // Spot cookies, light's view: u to the right, v up, the axis at the center; v is the tangent
    // of the angle off the axis over the tangent of the spot's half angle. The road ahead lies in
    // a thin band under the axis (from a lamp 0.8 m up, 5 m out is ~0.16 below it, 40 m out just
    // above it): the beam rises steeply across that band - exp(steepness * v) - so the far road
    // gets as much light as the near, as a real headlamp's pattern does.

    // Dipped: the lamps tilt down 4 degrees in a 60-degree spot, so the horizon is at v = 0.12
    // and the cut just under it; on the right half the cut climbs 15 degrees out from the center
    // (traffic keeps right). Nothing above the cut.
    private static Texture2D DippedBeamCookie(int size) => BeamCookie(size, "DippedBeamCookie", (u, v) =>
    {
        float cut = 0.1f + (u > 0f ? Mathf.Min(u, 0.35f) * Mathf.Tan(15f * Mathf.Deg2Rad) : 0f);
        float below = Mathf.Clamp01((cut - v) / 0.012f);
        float rise = Mathf.Exp(18f * Mathf.Min(0f, v - (cut - 0.015f)));
        return below * rise * Mathf.Exp(-u * u / 0.45f);
    });

    // Main beam: level, a 40-degree spot - the far road around the axis, wide to the sides.
    private static Texture2D MainBeamCookie(int size) => BeamCookie(size, "MainBeamCookie", (u, v) =>
    {
        float rise = Mathf.Exp(14f * Mathf.Min(0f, v + 0.02f));
        float above = Mathf.Exp(-Mathf.Max(0f, v + 0.02f) * Mathf.Max(0f, v + 0.02f) / 0.02f);
        return rise * above * Mathf.Exp(-u * u / 0.35f);
    });

    private static Texture2D BeamCookie(int size, string name, System.Func<float, float, float> pattern)
    {
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false, true)
        {
            name = name,
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
        };
        var pixels = new Color[size * size];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float u = (x + 0.5f) / size * 2f - 1f;
                float v = (y + 0.5f) / size * 2f - 1f;
                float round = Mathf.Clamp01((1f - Mathf.Sqrt(u * u + v * v)) / 0.2f); // the spot's own edge
                float value = Mathf.Clamp01(pattern(u, v)) * round;
                pixels[y * size + x] = new Color(value, value, value, value);
            }
        }
        texture.SetPixels(pixels);
        texture.Apply(false, true);
        return texture;
    }

    // Each lens's own lit copy of its material.
    private static Material[] OwnGlass(Renderer[] lamps)
    {
        var glass = new System.Collections.Generic.List<Material>();
        foreach (Renderer lamp in lamps)
        {
            if (lamp == null)
                continue;
            Material own = lamp.material;
            own.EnableKeyword("_EMISSION");
            own.SetColor("_EmissionColor", Color.black);
            glass.Add(own);
        }
        return glass.ToArray();
    }

    private void UpdateRearLamps()
    {
        bool running = vehicle.EngineRunning;
        bool braking = running && vehicle.BrakeAmount > 0.05f;
        bool reversing = running && vehicle.Gear == -1;
        brakeLevel = Mathf.MoveTowards(brakeLevel, braking ? 1f : 0f, Time.deltaTime * 15f);
        reverseLevel = Mathf.MoveTowards(reverseLevel, reversing ? 1f : 0f, Time.deltaTime * 10f);
        // Tail: dim with the headlamps; the brake lenses bright while braking (the tail lenses
        // themselves when the model has no separate ones).
        Color red = new Color(1f, 0.025f, 0.015f);
        bool ownBrakes = brakeGlass.Length > 0;
        float tail = Mathf.Max(level, parkLevel);
        // The rear fog lamp: its own lenses, or the tail lenses much brighter.
        float rearFog = fogRearGlass.Length > 0 ? 0f : 2.2f * fogRearLevel;
        foreach (Material glass in tailGlass)
            glass.SetColor("_EmissionColor", red * (0.5f * tail + rearFog + (ownBrakes ? 0f : 2.6f * brakeLevel)));
        foreach (Material glass in fogRearGlass)
            glass.SetColor("_EmissionColor", red * (3f * fogRearLevel));
        foreach (Material glass in brakeGlass)
            glass.SetColor("_EmissionColor", red * (2.8f * brakeLevel));
        foreach (Material glass in reverseGlass)
            glass.SetColor("_EmissionColor", new Color(1f, 0.97f, 0.92f) * (4f * reverseLevel));
        foreach (Light glow in brakeGlows)
        {
            if (glow == null)
                continue;
            glow.enabled = brakeLevel > 0.01f;
            glow.intensity = brakeGlowIntensity * brakeLevel;
        }
        foreach (Light light in reverseLights)
        {
            if (light == null)
                continue;
            light.enabled = reverseLevel > 0.01f;
            light.intensity = reverseIntensity * reverseLevel;
        }
    }

    private void Update()
    {
        UpdateRearLamps();
        WorldEnvironment world = WorldEnvironment.Instance;
        Vehicle.CabinSettings settings = vehicle.Cabin;
        bool wanted = world != null && (world.Darkness > darknessOn || world.Rain > rainOn || world.Snow > rainOn);
        bool on = vehicle.EngineRunning && (settings.Lights == Vehicle.CabinSettings.LightsDipped
                                            || (settings.Lights == Vehicle.CabinSettings.LightsAuto && wanted));
        // Parking lamps run off the battery: someone at the wheel is enough.
        bool park = on || ((vehicle.IsOccupied || vehicle.EngineRunning) && settings.Lights != Vehicle.CabinSettings.LightsOff);
        // The main beam only over dipped headlamps; the flasher always.
        bool main = vehicle.EngineRunning && ((on && vehicle.HighBeam) || vehicle.Flashing);
        level = Mathf.MoveTowards(level, on ? 1f : 0f, Time.deltaTime * 4f);
        parkLevel = Mathf.MoveTowards(parkLevel, park ? 1f : 0f, Time.deltaTime * 4f);
        fogFrontLevel = Mathf.MoveTowards(fogFrontLevel, park && settings.FogFront ? 1f : 0f, Time.deltaTime * 4f);
        fogRearLevel = Mathf.MoveTowards(fogRearLevel, park && settings.FogRear ? 1f : 0f, Time.deltaTime * 4f);
        foreach (Light light in fogLights)
        {
            if (light == null)
                continue;
            light.enabled = fogFrontLevel > 0.01f;
            light.intensity = lowBeamIntensity * fogIntensityShare * fogFrontLevel;
        }
        foreach (Material glass in fogFrontGlass)
            glass.SetColor("_EmissionColor", new Color(1f, 0.93f, 0.78f) * (4f * fogFrontLevel));
        highLevel = Mathf.MoveTowards(highLevel, main ? 1f : 0f, Time.deltaTime * 12f); // the flasher is quick
        foreach (Light light in headlights)
        {
            if (light == null)
                continue;
            light.enabled = level > 0.01f;
            light.intensity = lowBeamIntensity * headlightBoost * level;
        }
        foreach (Light light in highBeams)
        {
            if (light == null)
                continue;
            light.enabled = highLevel > 0.01f;
            light.intensity = highBeamIntensity * headlightBoost * highLevel;
        }
        if (lens != null)
            lens.SetColor("_EmissionColor", Color.Lerp(lensBase, headlightColor * 4f * headlightBoost, level)
                + headlightColor * (0.5f * parkLevel * (1f - level)) // the parking lamps' glow
                + new Color(0.9f, 0.95f, 1f) * (6f * highLevel));
        foreach (Renderer lamp in dashHighBeam)
        {
            if (lamp != null)
                lamp.material.SetColor("_EmissionColor", new Color(0.15f, 0.35f, 1f) * (3f * highLevel));
        }

        float cabinTarget = vehicle.CabinLights == Vehicle.CabinLightMode.On ? 1f
            : vehicle.CabinLights == Vehicle.CabinLightMode.Off ? 0f
            : world != null ? Mathf.InverseLerp(cabinDarkness - 0.1f, cabinDarkness + 0.1f, world.Darkness) : 0f;
        // The passengers' reading lamps (the dash's rocker): a soft glow down the cabin on their own.
        if (vehicle.Cabin.ReadingLights)
            cabinTarget = Mathf.Max(cabinTarget, 0.35f);
        if (clusterLight != null)
        {
            clusterLight.enabled = cabin > 0.01f && vehicle.EngineRunning;
            clusterLight.intensity = 0.1f * Mathf.Max(0f, cabin); // a soft glow, not a lamp
        }
        // The ambient strip: on in the dark while the engine runs, whatever the ceiling lamps do -
        // unless its switch on the dash is off.
        bool stripOff = vehicle.Cabin.AmbientOff;
        if (ambient.HasValue && ledStrips.Length > 0)
        {
            float glow = vehicle.EngineRunning && world != null ? Mathf.InverseLerp(0.25f, 0.5f, world.Darkness) : 0f;
            float strip = stripOff ? 0.03f : Mathf.Lerp(0.1f, 1.6f, Mathf.Max(glow, Mathf.Max(0f, cabin) * 0.5f));
            foreach (Material material in ledStrips)
                material.SetColor("_EmissionColor", ambient.Value * strip);
        }
        else if (stripOff != stripWasOff)
        {
            // The plain strip follows the ceiling lamps (below) - switched, it's set at once.
            foreach (Material material in ledStrips)
                material.SetColor("_EmissionColor", new Color(1f, 0.96f, 0.9f) * (stripOff ? 0.03f : Mathf.Lerp(0.15f, 2.2f, Mathf.Max(0f, cabin))));
        }
        stripWasOff = stripOff;
        float fill = world != null ? daylightFill * (1f - world.Darkness) * (1f - Mathf.Clamp01(cabin)) : 0f;
        foreach (Light light in cabinLights)
        {
            if (light == null)
                continue;
            float lamp = cabinIntensity * Mathf.Max(0f, cabin);
            // Not over the cab: by day a lamp there only shone on the gauges' glass and the windscreen.
            float near = vehicle != null ? Vector3.Distance(light.transform.position, vehicle.DriverEyePosition) : 99f;
            float fillHere = fill * Mathf.InverseLerp(2.5f, 4.5f, near);
            light.enabled = lamp + fillHere > 0.01f;
            light.intensity = lamp + fillHere;
            light.color = Color.Lerp(DaylightColor, LampColor, lamp / Mathf.Max(0.001f, lamp + fillHere));
        }
        if (Mathf.Approximately(cabin, cabinTarget))
            return;
        cabin = Mathf.MoveTowards(Mathf.Max(0f, cabin), cabinTarget, Time.deltaTime * 2f);
        foreach (Material material in ceilingGlass)
            material.SetColor("_EmissionColor", new Color(1f, 0.96f, 0.9f) * Mathf.Lerp(0.15f, 2.2f, cabin));
        if (!ambient.HasValue)
        {
            foreach (Material material in ledStrips)
                material.SetColor("_EmissionColor", new Color(1f, 0.96f, 0.9f) * (stripOff ? 0.03f : Mathf.Lerp(0.15f, 2.2f, Mathf.Max(0f, cabin))));
        }
    }
}
