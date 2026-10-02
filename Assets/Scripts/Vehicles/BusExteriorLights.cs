using UnityEngine;

// The bus's headlights: two spot lights at the lamps, on (with the lenses lit) while the engine
// runs and it's getting dark or raining (WorldEnvironment), on every peer.
[RequireComponent(typeof(Vehicle))]
public class BusExteriorLights : MonoBehaviour
{
    [SerializeField] private Light[] headlights = new Light[0];
    [SerializeField] private Renderer lensRenderer;     // Lights_Head, glowing brighter when on
    [SerializeField] private float intensity = 6f;
    [SerializeField] private float darknessOn = 0.35f;
    [SerializeField] private float rainOn = 0.3f;

    private Vehicle vehicle;
    private Material lens;
    private Color lensBase;
    private float level;

    private void Awake()
    {
        vehicle = GetComponent<Vehicle>();
        if (lensRenderer != null)
        {
            lens = lensRenderer.material;
            lensBase = lens.IsKeywordEnabled("_EMISSION") ? lens.GetColor("_EmissionColor") : Color.black;
            lens.EnableKeyword("_EMISSION");
        }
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
    }
}
