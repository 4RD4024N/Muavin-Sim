using UnityEngine;

// The cabin's air: its temperature drifts toward the outside's - faster with a cab window down
// or a door open, a little with fresh air coming in (recirculation off) - and, with the engine
// running, the climate pulls it toward its set point as hard as the fan blows, heating or
// cooling. Every peer works it out from the same synced switches (Vehicle.Cabin) so the dash's
// display agrees; the passengers' mood reads it on the server (Passenger). Also the fan's
// whoosh, the wind through an open window, and the windows' glass sliding down where the bus
// model has them as parts of their own (Window_Driver_L / Window_Driver_R).
[RequireComponent(typeof(Vehicle))]
public class BusClimate : MonoBehaviour
{
    public const float ComfortLow = 19f, ComfortHigh = 25f;

    [SerializeField] private float baseLeak = 0.0015f;      // per second, toward the outside
    [SerializeField] private float freshAirLeak = 0.002f;   // recirculation off
    [SerializeField] private float windowLeak = 0.01f;      // each window down
    [SerializeField] private float doorLeak = 0.012f;       // a door open
    [SerializeField] private float fanPull = 0.004f;        // per fan step, toward the set point

    private static readonly string[] LeftWindowNames = { "Window_Driver_L", "Window_DriverLeft" };
    private static readonly string[] RightWindowNames = { "Window_Driver_R", "Window_DriverRight" };

    private Vehicle vehicle;
    private AudioSource fan, wind;
    private readonly Transform[] glass = new Transform[2];
    private readonly Vector3[] glassClosed = new Vector3[2];
    private readonly float[] glassDrop = new float[2];
    private readonly float[] glassShown = new float[2];

    public float CabinTemperature { get; private set; } = float.NaN;
    public float OutsideTemperature { get; private set; } = float.NaN;

    // 0 comfortable .. 1 far too hot or too cold.
    public float Discomfort => float.IsNaN(CabinTemperature) ? 0f
        : Mathf.Clamp01(Mathf.Max(CabinTemperature - ComfortHigh, ComfortLow - CabinTemperature) / 6f);
    public bool TooHot => CabinTemperature > ComfortHigh;

    private void Awake()
    {
        vehicle = GetComponent<Vehicle>();
    }

    private void Start()
    {
        glass[0] = FindPart(LeftWindowNames);
        glass[1] = FindPart(RightWindowNames);
        for (int i = 0; i < glass.Length; i++)
        {
            if (glass[i] == null)
                continue;
            glassClosed[i] = glass[i].localPosition;
            Renderer pane = glass[i].GetComponentInChildren<Renderer>();
            float height = pane != null ? pane.bounds.size.y : 0.6f;
            // Down by most of its height, along the bus's up, in the pane's parent space.
            glassDrop[i] = height * 0.85f;
        }

        Vector3 dash = vehicle.DriverEyePosition;
        fan = Loop("ClimateFan", dash + transform.up * 0.3f, ProceduralAudio.BandNoise(ProceduralAudio.SampleRate, 250f, 2600f, new System.Random(5150)));
        wind = Loop("WindowWind", dash - transform.forward * 0.4f, ProceduralAudio.BandNoise(ProceduralAudio.SampleRate, 120f, 1800f, new System.Random(5151)));
    }

    private AudioSource Loop(string name, Vector3 position, float[] samples)
    {
        GameObject host = new GameObject(name);
        host.transform.SetParent(transform, true);
        host.transform.position = position;
        return ProceduralAudio.AddLoopSource(host, ProceduralAudio.ToClip(name, samples, 0.6f), 1.5f, 25f);
    }

    private Transform FindPart(string[] names)
    {
        foreach (Transform part in GetComponentsInChildren<Transform>(true))
        {
            foreach (string name in names)
            {
                if (part.name == name)
                    return part;
            }
        }
        return null;
    }

    private void Update()
    {
        float dt = Time.deltaTime;
        Vehicle.CabinSettings cabin = vehicle.Cabin;

        float outside = Outside();
        OutsideTemperature = float.IsNaN(OutsideTemperature) ? outside : Mathf.MoveTowards(OutsideTemperature, outside, dt * 0.05f);
        if (float.IsNaN(CabinTemperature))
            CabinTemperature = Mathf.Lerp(OutsideTemperature, 22f, 0.6f); // it's been parked with the heat on a while

        bool running = vehicle.EngineRunning;
        float leak = baseLeak + (cabin.Recirculate ? 0f : freshAirLeak)
            + (cabin.WindowLeft ? windowLeak : 0f) + (cabin.WindowRight ? windowLeak : 0f)
            + (vehicle.DoorsOpen ? doorLeak : 0f);
        float pull = running ? cabin.Fan * fanPull : 0f;
        float change = leak * (OutsideTemperature - CabinTemperature) + pull * (cabin.Temperature - CabinTemperature);
        CabinTemperature += Mathf.Clamp(change, -0.5f, 0.5f) * dt;

        // The fan's whoosh with its step; the wind through an open window with the speed.
        float speed = Mathf.Abs(vehicle.ForwardSpeed);
        if (fan != null)
            SetLoop(fan, running ? cabin.Fan / (float)Vehicle.CabinSettings.FanMax * 0.22f : 0f, 0.8f + cabin.Fan * 0.08f);
        int open = (cabin.WindowLeft ? 1 : 0) + (cabin.WindowRight ? 1 : 0);
        if (wind != null)
            SetLoop(wind, open * 0.22f * Mathf.InverseLerp(2f, 25f, speed), 0.75f + Mathf.Clamp01(speed / 30f) * 0.5f);

        PoseGlass(0, cabin.WindowLeft, dt);
        PoseGlass(1, cabin.WindowRight, dt);
    }

    private static void SetLoop(AudioSource source, float volume, float pitch)
    {
        source.volume = Mathf.MoveTowards(source.volume, volume, Time.deltaTime * 0.8f);
        source.pitch = pitch;
        if (source.volume > 0.001f && !source.isPlaying)
            source.Play();
        else if (source.volume <= 0.001f && source.isPlaying)
            source.Stop();
    }

    // The glass slides down (about 3 s all the way) or back up.
    private void PoseGlass(int i, bool down, float dt)
    {
        if (glass[i] == null)
            return;
        glassShown[i] = Mathf.MoveTowards(glassShown[i], down ? 1f : 0f, dt / 3f);
        Vector3 drop = glass[i].parent != null
            ? glass[i].parent.InverseTransformVector(transform.up * glassDrop[i])
            : transform.up * glassDrop[i];
        glass[i].localPosition = glassClosed[i] - drop * glassShown[i];
    }

    // The air outside (°C): the season's weather and the time of day - warmest at three in the
    // afternoon.
    private static float Outside()
    {
        WorldEnvironment world = WorldEnvironment.Instance;
        if (world == null)
            return 20f;
        float baseline = world.CurrentWeather switch
        {
            WorldEnvironment.Weather.Sunny => 25f,
            WorldEnvironment.Weather.Cloudy => 18f,
            WorldEnvironment.Weather.Rainy => 12f,
            _ => -2f,
        };
        return baseline + 5f * Mathf.Cos((world.Hour - 15f) / 24f * 2f * Mathf.PI);
    }
}
