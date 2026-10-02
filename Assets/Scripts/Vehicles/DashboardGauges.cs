using UnityEngine;

// The analog instruments behind the wheel - speedometer, tachometer and turbo boost - their
// needles turned from the bus's own numbers on every peer (speed and rpm are synced; the boost
// follows rpm and throttle with a turbo's lag). Each needle rests pointing straight up (the
// middle of its dial) and sweeps clockwise as the driver sees it, minAngle..maxAngle from there.
// Switching the engine on, the needles sweep to full and back, the way a real cluster tests.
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
    [SerializeField] private float needleSmoothing = 0.08f;

    [Header("Turbo")]
    [SerializeField] private float maxBoostBar = 2.4f;
    [SerializeField] private float idleBoostBar = 0.08f;
    [SerializeField] private float boostOnsetRpm = 800f;
    [SerializeField] private float fullBoostRpm = 1700f;
    [SerializeField] private float spoolUpSeconds = 0.9f;
    [SerializeField] private float spoolDownSeconds = 0.35f;
    [SerializeField] private float sweepSeconds = 1.4f;

    private Vehicle vehicle;
    private float boostBar;
    private bool wasRunning;
    private float sweepStart = -10f;

    private void Awake()
    {
        vehicle = GetComponent<Vehicle>();
        foreach (Gauge gauge in Gauges)
        {
            if (gauge.needle != null)
                gauge.rest = gauge.needle.localRotation;
        }
    }

    private Gauge[] Gauges => new[] { speed, rpm, boost };

    private void LateUpdate()
    {
        float dt = Time.deltaTime;
        bool running = vehicle.EngineRunning;
        if (running && !wasRunning)
            sweepStart = Time.time;
        wasRunning = running;

        float engineRpm = running ? vehicle.EngineRpm : 0f;
        float boostTarget = running
            ? Mathf.Max(idleBoostBar, maxBoostBar * Mathf.Pow(Mathf.InverseLerp(boostOnsetRpm, fullBoostRpm, engineRpm), 1.3f)
                                      * Mathf.Lerp(0.15f, 1f, vehicle.Accelerator))
            : 0f;
        float spool = boostTarget > boostBar ? spoolUpSeconds : spoolDownSeconds;
        boostBar = Mathf.Lerp(boostBar, boostTarget, 1f - Mathf.Exp(-dt / spool));

        // The self-test: up to full and back down, then the real readings.
        float sweep = (Time.time - sweepStart) / sweepSeconds;
        float test = sweep < 1f ? Mathf.Sin(sweep * Mathf.PI) : 0f;

        Show(speed, Mathf.Abs(vehicle.ForwardSpeed) * 3.6f, test, dt);
        Show(rpm, engineRpm, test, dt);
        Show(boost, boostBar, test, dt);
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
