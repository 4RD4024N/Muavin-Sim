using UnityEngine;

// The analog instruments behind the wheel - speedometer, tachometer and turbo boost - their
// needles turned from the bus's own numbers on every peer (speed, rpm and the drivetrain's
// boost are synced). Each needle rests pointing straight up (the middle of its dial) and
// sweeps clockwise as the driver sees it, minAngle..maxAngle from there.
// Switching the engine on, the needles sweep to full and back, the way a real cluster tests,
// and the cluster's backlight (the dials' marks and needles) and the dash screen come on with
// a short flicker; they go dark with the engine.
[RequireComponent(typeof(Vehicle))]
public class DashboardGauges : MonoBehaviour
{
    [System.Serializable]
    public class Gauge
    {
        public Transform needle;
        public Vector3 axis = Vector3.back;   // needle-local, pointing at the driver
        public float min;
        public float max = 1f;
        public float minAngle = -135f;
        public float maxAngle = 135f;
        [HideInInspector] public Quaternion rest;
        [HideInInspector] public float shown;
        [HideInInspector] public float velocity;
    }

    [SerializeField] private Gauge speed = new Gauge { max = 160f };      // km/h
    [SerializeField] private Gauge rpm = new Gauge { max = 3000f };       // 1/min
    [SerializeField] private Gauge boost = new Gauge { max = 3f };        // bar
    [SerializeField] private Gauge fuel = new Gauge { max = 1f, minAngle = -60f, maxAngle = 60f }; // tank share
    [SerializeField] private float needleSmoothing = 0.08f;
    [SerializeField] private float sweepSeconds = 1.4f;

    private Vehicle vehicle;
    private bool wasRunning;
    private float sweepStart = -10f;

    // Backlit materials (instances) with their full emission.
    private static readonly string[] BacklitMaterials = { "Gauge_Marks", "Gauge_Needle", "Bus_Screen" };
    private static readonly int EmissionColor = Shader.PropertyToID("_EmissionColor");
    private readonly System.Collections.Generic.List<(Material material, Color on)> backlit = new System.Collections.Generic.List<(Material, Color)>();
    private float backlight = -1f;

    private void FindBacklights()
    {
        foreach (Renderer renderer in GetComponentsInChildren<Renderer>(true))
        {
            Material[] shared = renderer.sharedMaterials;
            bool any = false;
            foreach (Material m in shared)
                any |= m != null && System.Array.IndexOf(BacklitMaterials, m.name) >= 0;
            if (!any)
                continue;
            Material[] instances = renderer.materials;
            for (int i = 0; i < instances.Length; i++)
            {
                if (shared[i] == null || System.Array.IndexOf(BacklitMaterials, shared[i].name) < 0 || !instances[i].HasProperty(EmissionColor))
                    continue;
                Color on = instances[i].GetColor(EmissionColor);
                if (shared[i].name == "Bus_Screen")
                    on = new Color(0.12f, 0.3f, 0.55f); // a dim blue glow
                instances[i].EnableKeyword("_EMISSION");
                backlit.Add((instances[i], on));
            }
        }
    }

    private void UpdateBacklight(bool running, float dt)
    {
        // On: a flicker over the first 0.35 s (as the voltage settles), then full.
        float since = Time.time - sweepStart;
        float target = !running ? 0f : since < 0.35f ? (Mathf.PerlinNoise(since * 40f, 0.5f) > 0.45f ? 1.2f : 0.3f) : 1f;
        float next = running ? (since < 0.35f ? target : Mathf.MoveTowards(Mathf.Max(0f, backlight), target, dt * 4f)) : Mathf.MoveTowards(backlight, 0f, dt * 2.5f);
        if (Mathf.Approximately(next, backlight))
            return;
        backlight = next;
        foreach (var (material, on) in backlit)
            material.SetColor(EmissionColor, on * backlight);
    }

    private void Awake()
    {
        vehicle = GetComponent<Vehicle>();
        tank = GetComponent<BusFuel>();
        FindBacklights();
        foreach (Gauge gauge in Gauges)
        {
            if (gauge.needle != null)
                gauge.rest = gauge.needle.localRotation;
        }
    }

    private Gauge[] Gauges => new[] { speed, rpm, boost, fuel };
    private BusFuel tank;

    private void LateUpdate()
    {
        float dt = Time.deltaTime;
        bool running = vehicle.EngineRunning;
        if (running && !wasRunning)
            sweepStart = Time.time;
        wasRunning = running;
        UpdateBacklight(running, dt);

        float engineRpm = running ? vehicle.EngineRpm : 0f;
        float boostBar = running ? vehicle.TurboBoostBar : 0f;

        // The self-test: up to full and back down, then the real readings.
        float sweep = (Time.time - sweepStart) / sweepSeconds;
        float test = sweep < 1f ? Mathf.Sin(sweep * Mathf.PI) : 0f;

        Show(speed, Mathf.Abs(vehicle.ForwardSpeed) * 3.6f, test, dt);
        Show(rpm, engineRpm, test, dt);
        Show(boost, boostBar, test, dt);
        Show(fuel, tank != null && running ? tank.Share : 0f, test, dt);
    }

    private void Show(Gauge gauge, float value, float test, float dt)
    {
        if (gauge.needle == null)
            return;
        float t = Mathf.Clamp01(Mathf.InverseLerp(gauge.min, gauge.max, value));
        t = Mathf.Max(t, test);
        gauge.shown = Mathf.SmoothDamp(gauge.shown, t, ref gauge.velocity, needleSmoothing, Mathf.Infinity, dt);
        float angle = Mathf.Lerp(gauge.minAngle, gauge.maxAngle, gauge.shown);
        gauge.needle.localRotation = gauge.rest * Quaternion.AngleAxis(angle, gauge.axis);
    }
}
