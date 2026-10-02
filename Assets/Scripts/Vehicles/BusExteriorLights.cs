using UnityEngine;

// The bus's lights, on every peer from WorldEnvironment: the headlights (two spots at the lamps,
// lenses lit) while the engine runs and it's getting dark or raining; after dark the cabin's
// ceiling lights (their glow, plus a few real lights down the aisle) and a soft light on the
// instrument cluster.
[RequireComponent(typeof(Vehicle))]
public class BusExteriorLights : MonoBehaviour
{
    [SerializeField] private Light[] headlights = new Light[0];
    [SerializeField] private Renderer lensRenderer;     // Lights_Head, glowing brighter when on
    [SerializeField] private float intensity = 6f;
    [SerializeField] private float darknessOn = 0.35f;
    [SerializeField] private float rainOn = 0.3f;
    [SerializeField] private Light[] cabinLights = new Light[0];
    [SerializeField] private Renderer[] ceilingRenderers = new Renderer[0]; // Bus_CeilingLight parts
    [SerializeField] private Light clusterLight;
    [SerializeField] private float cabinIntensity = 1.4f;
    [SerializeField] private float cabinDarkness = 0.4f;

    private Vehicle vehicle;
    private Material lens;
    private Color lensBase;
    private float level;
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
    }

    private void Update()
    {
        WorldEnvironment world = WorldEnvironment.Instance;
        bool on = vehicle.EngineRunning && world != null && (world.Darkness > darknessOn || world.Rain > rainOn);
        level = Mathf.MoveTowards(level, on ? 1f : 0f, Time.deltaTime * 4f);
        foreach (Light light in headlights)
        {
            if (light == null)
                continue;
            light.enabled = level > 0.01f;
            light.intensity = intensity * level;
        }
        if (lens != null)
            lens.SetColor("_EmissionColor", Color.Lerp(lensBase, new Color(1f, 0.95f, 0.85f) * 4f, level));

        float cabinTarget = world != null ? Mathf.InverseLerp(cabinDarkness - 0.1f, cabinDarkness + 0.1f, world.Darkness) : 0f;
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
            material.SetColor("_EmissionColor", new Color(1f, 0.95f, 0.88f) * Mathf.Lerp(0.15f, 2.5f, cabin));
    }
}
