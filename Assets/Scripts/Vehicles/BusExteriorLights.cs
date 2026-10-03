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
    [SerializeField] private float cabinIntensity = 1.6f;
    [SerializeField] private float cabinDarkness = 0.4f;

    private Vehicle vehicle;
    private Material lens;
    private Color lensBase;
    private float level;
    private float highLevel;
    private float brakeLevel;
    private float reverseLevel;
    private Material[] tailGlass = new Material[0];
    private Material[] brakeGlass = new Material[0];
    private Material[] reverseGlass = new Material[0];
    private float cabin = -1f;
    private Material[] ceilingGlass = new Material[0];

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
        foreach (Renderer part in ceilingRenderers)
        {
            if (part == null)
                continue;
            foreach (Material material in part.materials)
            {
                if (!material.name.StartsWith("Bus_CeilingLight"))
                    continue;
                material.EnableKeyword("_EMISSION");
                glass.Add(material);
            }
        }
        ceilingGlass = glass.ToArray();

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
        foreach (Material glass in tailGlass)
            glass.SetColor("_EmissionColor", red * (0.5f * level + (ownBrakes ? 0f : 2.6f * brakeLevel)));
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
        bool on = vehicle.EngineRunning && world != null && (world.Darkness > darknessOn || world.Rain > rainOn);
        bool main = vehicle.EngineRunning && ((on && vehicle.HighBeam) || vehicle.Flashing);
        level = Mathf.MoveTowards(level, on ? 1f : 0f, Time.deltaTime * 4f);
        highLevel = Mathf.MoveTowards(highLevel, main ? 1f : 0f, Time.deltaTime * 12f); // the flasher is quick
        foreach (Light light in headlights)
        {
            if (light == null)
                continue;
            light.enabled = level > 0.01f;
            light.intensity = lowBeamIntensity * level;
        }
        foreach (Light light in highBeams)
        {
            if (light == null)
                continue;
            light.enabled = highLevel > 0.01f;
            light.intensity = highBeamIntensity * highLevel;
        }
        if (lens != null)
            lens.SetColor("_EmissionColor", Color.Lerp(lensBase, new Color(1f, 0.95f, 0.85f) * 4f, level)
                + new Color(0.9f, 0.95f, 1f) * (6f * highLevel));
        foreach (Renderer lamp in dashHighBeam)
        {
            if (lamp != null)
                lamp.material.SetColor("_EmissionColor", new Color(0.15f, 0.35f, 1f) * (3f * highLevel));
        }

        float cabinTarget = vehicle.CabinLights == Vehicle.CabinLightMode.On ? 1f
            : vehicle.CabinLights == Vehicle.CabinLightMode.Off ? 0f
            : world != null ? Mathf.InverseLerp(cabinDarkness - 0.1f, cabinDarkness + 0.1f, world.Darkness) : 0f;
        if (clusterLight != null)
        {
            clusterLight.enabled = cabin > 0.01f && vehicle.EngineRunning;
            clusterLight.intensity = 0.1f * Mathf.Max(0f, cabin); // a soft glow, not a lamp
        }
        if (Mathf.Approximately(cabin, cabinTarget))
            return;
        cabin = Mathf.MoveTowards(Mathf.Max(0f, cabin), cabinTarget, Time.deltaTime * 2f);
        foreach (Light light in cabinLights)
        {
            if (light == null)
                continue;
            light.enabled = cabin > 0.01f;
            light.intensity = cabinIntensity * cabin;
        }
        foreach (Material material in ceilingGlass)
            material.SetColor("_EmissionColor", new Color(1f, 0.96f, 0.9f) * Mathf.Lerp(0.15f, 4f, cabin));
    }
}
