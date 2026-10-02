using UnityEngine;

// The bus's sounds besides the engine, on every peer from Vehicle's synced state:
//   - tire roar rising with speed, a hiss of spray on a wet road (WorldEnvironment);
//   - wind, growing with the square of the speed;
//   - the retarder's whine while it holds the bus back;
//   - the air brakes: a "pssh" as the service brake lets go after a firm stop, and the
//     handbrake's loud dump of air when it's pulled (a shorter one when it's let off).
// From inside the bus (the listener in its cabin) the road noises are muffled and quieter.
[RequireComponent(typeof(Vehicle))]
public class BusRoadAudio : MonoBehaviour
{
    [SerializeField] private float rollingVolume = 0.35f;
    [SerializeField] private float sprayVolume = 0.3f;
    [SerializeField] private float windVolume = 0.3f;
    [SerializeField] private float retarderVolume = 0.25f;
    [SerializeField] private float brakeHissVolume = 0.35f;
    [SerializeField] private float handbrakeVolume = 0.55f;
    [SerializeField] private float insideCutoffHz = 900f;
    [SerializeField, Range(0f, 1f)] private float insideLevel = 0.55f;

    private Vehicle vehicle;
    private AudioSource rolling, spray, wind, retarder, air;
    private AudioLowPassFilter rollingFilter, sprayFilter, windFilter;
    private AudioClip brakeRelease, handbrakeOn, handbrakeOff;
    private float brakeHeld;
    private float hissCooldown;
    private bool lastHandbrake;
    private float inside;

    private void Awake()
    {
        vehicle = GetComponent<Vehicle>();
        var random = new System.Random(777);
        int seconds = 3 * ProceduralAudio.SampleRate;

        // Tires: a broad low roar with a little tread hum in it.
        float[] roar = ProceduralAudio.BandNoise(seconds, 90f, 1100f, random);
        float[] hum = ProceduralAudio.BandNoise(seconds, 180f, 260f, random);
        for (int i = 0; i < seconds; i++)
            roar[i] += hum[i] * 0.8f;
        rolling = Loop("TireRoll", ProceduralAudio.ToClip("TireRoll", roar, 0.8f), 3f, 60f, out rollingFilter);
        // Wet road: bright spray noise.
        spray = Loop("TireSpray", ProceduralAudio.ToClip("TireSpray", ProceduralAudio.BandNoise(seconds, 1200f, 7000f, random), 0.8f), 3f, 50f, out sprayFilter);
        // Wind: soft, low-mid rush.
        wind = Loop("Wind", ProceduralAudio.ToClip("Wind", ProceduralAudio.BandNoise(seconds, 250f, 1800f, random), 0.8f), 4f, 60f, out windFilter);
        // Retarder: the hydraulic whine of its rotor, a low hum with a tone on top.
        float[] whine = ProceduralAudio.BandNoise(ProceduralAudio.SampleRate, 300f, 700f, random);
        for (int i = 0; i < whine.Length; i++)
            whine[i] = whine[i] * 0.6f + 0.4f * Mathf.Sin(2f * Mathf.PI * 520f * i / ProceduralAudio.SampleRate);
        retarder = Loop("RetarderWhine", ProceduralAudio.ToClip("RetarderWhine", whine, 0.7f), 3f, 40f, out _);

        GameObject airObject = new GameObject("AirBrakes");
        airObject.transform.SetParent(transform, false);
        air = ProceduralAudio.AddLoopSource(airObject, null, 3f, 60f);
        air.loop = false;
        brakeRelease = ProceduralAudio.AirHiss("BrakeRelease", 0.7f, 0.18f, 900f, 6000f, 3141);
        handbrakeOn = ProceduralAudio.AirHiss("HandbrakeOn", 1.2f, 0.4f, 400f, 5000f, 2718);
        handbrakeOff = ProceduralAudio.AirHiss("HandbrakeOff", 0.5f, 0.12f, 1200f, 6000f, 1618);
        lastHandbrake = vehicle.Handbrake;
    }

    private AudioSource Loop(string name, AudioClip clip, float minDistance, float maxDistance, out AudioLowPassFilter filter)
    {
        GameObject host = new GameObject(name);
        host.transform.SetParent(transform, false);
        AudioSource source = ProceduralAudio.AddLoopSource(host, clip, minDistance, maxDistance);
        source.volume = 0f;
        source.timeSamples = Random.Range(0, clip.samples); // the loops don't line up
        filter = host.AddComponent<AudioLowPassFilter>();
        filter.cutoffFrequency = 22000f;
        source.Play();
        return source;
    }

    private void Update()
    {
        float dt = Time.deltaTime;
        float speed = Mathf.Abs(vehicle.ForwardSpeed);
        AudioListener listener = FindListener();
        bool cabin = listener != null && BusInterior.FindContaining(listener.transform.position) != null;
        inside = Mathf.MoveTowards(inside, cabin ? 1f : 0f, dt * 4f);
        float muffle = Mathf.Lerp(1f, insideLevel, inside);
        float cutoff = Mathf.Lerp(22000f, insideCutoffHz, inside);

        float wet = WorldEnvironment.Instance != null ? WorldEnvironment.Instance.Wetness : 0f;
        float roll = Mathf.Pow(Mathf.Clamp01(speed / 25f), 0.8f);
        rolling.volume = rollingVolume * roll * (1f + 0.3f * wet) * muffle;
        rolling.pitch = 0.6f + speed / 40f;
        spray.volume = sprayVolume * wet * Mathf.Clamp01(speed / 18f) * muffle;
        spray.pitch = 0.8f + speed / 60f;
        float rush = Mathf.Clamp01((speed - 5f) / 30f);
        wind.volume = windVolume * rush * rush * muffle;
        wind.pitch = 0.8f + speed / 60f;
        rollingFilter.cutoffFrequency = sprayFilter.cutoffFrequency = windFilter.cutoffFrequency = cutoff;

        retarder.volume = retarderVolume * vehicle.RetarderLoad * Mathf.Lerp(1f, 0.7f, inside);
        retarder.pitch = 0.6f + speed / 30f;

        // Air brakes: let go after holding them firmly a moment.
        hissCooldown -= dt;
        float brake = vehicle.BrakeAmount;
        if (brake > 0.3f)
        {
            brakeHeld += dt;
        }
        else if (brake < 0.1f)
        {
            if (brakeHeld > 0.4f && hissCooldown <= 0f)
            {
                air.pitch = Random.Range(0.92f, 1.08f);
                air.PlayOneShot(brakeRelease, brakeHissVolume * Mathf.Clamp01(brakeHeld / 1.5f + 0.4f));
                hissCooldown = 1.5f;
            }
            brakeHeld = 0f;
        }

        bool handbrake = vehicle.Handbrake;
        if (handbrake != lastHandbrake && vehicle.IsOccupied)
        {
            air.pitch = Random.Range(0.95f, 1.05f);
            air.PlayOneShot(handbrake ? handbrakeOn : handbrakeOff, handbrakeVolume);
        }
        lastHandbrake = handbrake;
    }

    private static AudioListener cachedListener;

    private static AudioListener FindListener()
    {
        if (cachedListener == null || !cachedListener.isActiveAndEnabled)
            cachedListener = FindAnyObjectByType<AudioListener>();
        return cachedListener;
    }
}
