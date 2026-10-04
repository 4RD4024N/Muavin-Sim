using UnityEngine;

// The bus's turn signals, hazards and horn, on every peer from Vehicle's synced state (Z / X /
// B, K at the wheel). The lamps blink - the model's Blinker_* lenses outside and the cluster's
// Lamp_Turn_* inside (or placeholder lenses at the corners), each with a small amber light
// that falls on the road and the body around it - with the flasher relay's "tik-tak" in the cab; the horn is a two-tone air horn from the front. On the server a horn blast makes
// the car ahead in the bus's lane move over (TrafficManager), and the stop rules check the
// signals (TripManager).
[RequireComponent(typeof(Vehicle))]
public class BusSignals : MonoBehaviour
{
    [SerializeField] private Renderer[] leftLamps = new Renderer[0];
    [SerializeField] private Renderer[] rightLamps = new Renderer[0];
    [SerializeField] private Renderer[] dashLeft = new Renderer[0];
    [SerializeField] private Renderer[] dashRight = new Renderer[0];
    [SerializeField] private Renderer[] dashRetarder = new Renderer[0];
    [SerializeField] private Renderer[] dashHandbrake = new Renderer[0];
    [SerializeField] private Renderer[] dashLowFuel = new Renderer[0];
    [SerializeField] private Transform hornPoint;
    [SerializeField] private Transform tickPoint;
    [SerializeField] private float blinksPerSecond = 1.5f;
    [SerializeField] private float hornVolume = 0.9f;
    [SerializeField] private float tickVolume = 0.7f;
    [SerializeField] private float glowIntensity = 2.2f;
    [SerializeField] private float glowRange = 3.2f;

    private static readonly Color Amber = new Color(1f, 0.5f, 0.05f) * 6f;
    private static readonly Color Green = new Color(0.2f, 1f, 0.3f) * 3f;
    private static readonly Color Red = new Color(1f, 0.12f, 0.08f) * 3f;

    private Vehicle vehicle;
    private BusFuel fuel;
    private AudioSource horn;
    private AudioSource tick;
    private AudioClip tickOn, tickOff;
    private bool lastBlink;
    private Light[] leftGlow = new Light[0];
    private Light[] rightGlow = new Light[0];
    private bool lastHorn;

    private void Awake()
    {
        vehicle = GetComponent<Vehicle>();
        fuel = GetComponent<BusFuel>();
        foreach (Renderer[] set in new[] { leftLamps, rightLamps, dashLeft, dashRight, dashRetarder, dashHandbrake, dashLowFuel })
        {
            foreach (Renderer lamp in set)
            {
                if (lamp == null)
                    continue;
                Material own = lamp.material; // this lamp's own copy, lit on its own
                own.EnableKeyword("_EMISSION");
                own.SetColor("_EmissionColor", Color.black);
            }
        }

        leftGlow = Glows(leftLamps);
        rightGlow = Glows(rightLamps);

        GameObject hornObject = new GameObject("HornSound");
        hornObject.transform.SetParent(hornPoint != null ? hornPoint : transform, false);
        horn = ProceduralAudio.AddLoopSource(hornObject, BuildHorn(), 8f, 300f);
        horn.volume = hornVolume;
        hornClips[0] ??= horn.clip;
        if (hornType != 0)
        {
            int fitted = hornType;
            hornType = 0;
            SetHorn(fitted);
        }

        GameObject tickObject = new GameObject("BlinkerTick");
        tickObject.transform.SetParent(tickPoint != null ? tickPoint : transform, false);
        tick = ProceduralAudio.AddLoopSource(tickObject, null, 0.5f, 6f);
        tick.loop = false;
        tickOn = BuildRelay("RelayTick", 1, true);
        tickOff = BuildRelay("RelayTock", 2, false);
    }

    private void Update()
    {
        Vehicle.Signal signal = vehicle.CurrentSignal;
        bool blinking = signal != Vehicle.Signal.Off;
        bool on = blinking && Mathf.Repeat(Time.time * blinksPerSecond, 1f) < 0.5f;
        bool left = on && (signal == Vehicle.Signal.Left || signal == Vehicle.Signal.Hazard);
        bool right = on && (signal == Vehicle.Signal.Right || signal == Vehicle.Signal.Hazard);
        Light(leftLamps, left, Amber);
        Light(rightLamps, right, Amber);
        foreach (Light glow in leftGlow)
            glow.enabled = left;
        foreach (Light glow in rightGlow)
            glow.enabled = right;
        Light(dashLeft, left, Green);
        Light(dashRight, right, Green);
        Light(dashRetarder, vehicle.RetarderEngaged && Mathf.Abs(vehicle.ForwardSpeed) > 1.5f, Amber * 0.6f);
        Light(dashHandbrake, vehicle.Handbrake, Red);
        Light(dashLowFuel, fuel != null && fuel.Share < 0.15f, Amber * 0.6f);

        if (blinking && on != lastBlink)
            tick.PlayOneShot(on ? tickOn : tickOff, tickVolume);
        lastBlink = on;

        bool hornOn = vehicle.Horn;
        float hornPitch = vehicle.Spec.voice.horn;
        horn.pitch = hornType != 0 ? 1f : hornPitch > 0f ? hornPitch : 1f; // the bus's own horn (BusCatalog.Voice), unless one's fitted
        if (hornOn && !horn.isPlaying)
            horn.Play();
        else if (!hornOn && horn.isPlaying)
            horn.Stop();
        if (hornOn && !lastHorn && vehicle.IsServer)
            TrafficManager.Instance?.ServerHonk();
        lastHorn = hornOn;
    }

    private static void Light(Renderer[] lamps, bool on, Color color)
    {
        foreach (Renderer lamp in lamps)
        {
            if (lamp != null)
                lamp.material.SetColor("_EmissionColor", on ? color : Color.black);
        }
    }

    // A small amber light just off each lens (pushed out from the bus's middle), lighting the
    // road and the body around it while the lamp is on.
    // A small amber spot just outside each lens, aimed out from the face of the body it sits on
    // (front, back or side) and down at the road - a point light shone through the body and lit
    // up the cabin, a spot has nothing behind it.
    private Light[] Glows(Renderer[] lamps)
    {
        var glows = new System.Collections.Generic.List<Light>();
        BoxCollider hull = GetComponent<BoxCollider>();
        Vector3 hullCenter = hull != null ? hull.center : Vector3.zero;
        Vector3 hullHalf = hull != null ? hull.size * 0.5f : new Vector3(6.6f, 1.9f, 1.27f);
        foreach (Renderer lamp in lamps)
        {
            if (lamp == null)
                continue;
            Vector3 at = lamp.bounds.center;
            // Which face: the axis the lamp sits furthest out along, relative to the hull's size.
            Vector3 local = transform.InverseTransformPoint(at) - hullCenter;
            Vector3 face = Mathf.Abs(local.x) / Mathf.Max(0.01f, hullHalf.x) > Mathf.Abs(local.z) / Mathf.Max(0.01f, hullHalf.z)
                ? new Vector3(Mathf.Sign(local.x), 0f, 0f)
                : new Vector3(0f, 0f, Mathf.Sign(local.z));
            Vector3 outward = transform.TransformDirection(face);
            GameObject glowObject = new GameObject("BlinkerGlow");
            glowObject.transform.SetParent(lamp.transform, false);
            glowObject.transform.SetPositionAndRotation(at + outward * 0.06f,
                Quaternion.LookRotation(outward - transform.up * 0.7f, transform.up));
            Light glow = glowObject.AddComponent<Light>();
            glow.type = LightType.Spot;
            glow.spotAngle = 110f;
            glow.innerSpotAngle = 50f;
            glow.color = new Color(1f, 0.55f, 0.1f);
            glow.intensity = glowIntensity;
            glow.range = glowRange;
            glow.shadows = LightShadows.None;
            glow.enabled = false;
            glows.Add(glow);
        }
        return glows.ToArray();
    }

    // The horn fitted (BusMods): 0 the standard two-tone, 1 a deep three-tone truck air horn,
    // 2 a melody horn - its tune plays on while the button's held.
    private int hornType;
    private static readonly AudioClip[] hornClips = new AudioClip[3];

    public void SetHorn(int type)
    {
        type = Mathf.Clamp(type, 0, 2);
        if (horn == null)
        {
            hornType = type; // fitted once the horn's made (Start)
            return;
        }
        if (type == hornType && horn.clip == hornClips[type] && horn.clip != null)
            return;
        hornType = type;
        if (hornClips[type] == null)
            hornClips[type] = type == 1 ? BuildHorn(new[] { 196f, 247f, 294f }, "AirHornDeep") : type == 2 ? BuildMelodyHorn() : BuildHorn();
        bool playing = horn.isPlaying;
        horn.Stop();
        horn.clip = hornClips[type];
        if (playing)
            horn.Play();
    }

    // A melody horn (as on Anatolian coaches): a bright two-reed tone stepping through a short
    // tune - eight notes over two seconds, looping.
    private static AudioClip BuildMelodyHorn()
    {
        int rate = ProceduralAudio.SampleRate;
        float[] notes = { 523f, 659f, 784f, 659f, 523f, 659f, 784f, 1047f };
        int perNote = rate / 4;
        float[] samples = new float[perNote * notes.Length];
        double phase = 0.0, phase2 = 0.0;
        for (int n = 0; n < notes.Length; n++)
        {
            for (int i = 0; i < perNote; i++)
            {
                float attack = Mathf.Clamp01(i / (0.01f * rate)) * Mathf.Clamp01((perNote - i) / (0.015f * rate));
                float value = 0f;
                for (int h = 1; h <= 6; h++)
                    value += (float)(System.Math.Sin(phase * h) + 0.6 * System.Math.Sin(phase2 * h)) / (h * h);
                phase += 2.0 * System.Math.PI * notes[n] / rate;
                phase2 += 2.0 * System.Math.PI * notes[n] * 1.5 / rate;
                samples[n * perNote + i] = value * attack;
            }
        }
        return ProceduralAudio.ToClip("MelodyHorn", samples, 0.75f);
    }

    // A truck/coach air horn: two reedy tones a third apart (a sawtooth's harmonics, softened),
    // a little flutter, one second that loops.
    private static AudioClip BuildHorn() => BuildHorn(new[] { 311f, 392f }, "AirHorn");

    private static AudioClip BuildHorn(float[] tones, string name)
    {
        // One second that loops seamlessly: the tones are whole hertz and the reed's 7 Hz flutter
        // whole cycles, and each tone's phase is summed sample by sample (its pitch wavers by the
        // flutter but doesn't drift) - so it ends exactly where it began.
        int rate = ProceduralAudio.SampleRate;
        int length = rate;
        float[] samples = new float[length];
        double[] phase = new double[tones.Length];
        for (int i = 0; i < length; i++)
        {
            double t = (double)i / rate;
            double flutter = 1.0 + 0.004 * System.Math.Sin(2.0 * System.Math.PI * 7.0 * t);
            float value = 0f;
            for (int k = 0; k < tones.Length; k++)
            {
                for (int h = 1; h <= 8; h++)
                    value += (float)System.Math.Sin(phase[k] * h) / (h * Mathf.Sqrt(h));
                phase[k] += 2.0 * System.Math.PI * tones[k] * flutter / rate;
            }
            samples[i] = value;
        }
        return ProceduralAudio.ToClip(name, samples, 0.8f);
    }

    // The flasher relay behind the dashboard: "tik" as it pulls in (a crisp snap of the contact
    // and a bright ring of its little metal frame) and a softer, duller "tak" as it drops out -
    // each with a hollow knock of the plastic housing under it.
    private static AudioClip BuildRelay(string name, int seed, bool pullIn)
    {
        int rate = ProceduralAudio.SampleRate;
        int length = Mathf.RoundToInt(0.06f * rate);
        var random = new System.Random(seed);
        float[] snap = ProceduralAudio.BandNoise(length, pullIn ? 2500f : 1500f, pullIn ? 9000f : 5000f, random);
        float[] rings = pullIn ? new[] { 2350f, 4100f, 6200f } : new[] { 1650f, 2900f };
        float[] ringGains = pullIn ? new[] { 0.6f, 0.4f, 0.2f } : new[] { 0.5f, 0.3f };
        float housingHz = pullIn ? 520f : 380f;
        float[] samples = new float[length];
        for (int i = 0; i < length; i++)
        {
            float t = (float)i / rate;
            float value = snap[i] * Mathf.Exp(-t / (pullIn ? 0.0006f : 0.001f)) * 1.6f;
            for (int r = 0; r < rings.Length; r++)
                value += ringGains[r] * Mathf.Sin(2f * Mathf.PI * rings[r] * t) * Mathf.Exp(-t / (pullIn ? 0.004f : 0.006f));
            value += 0.55f * Mathf.Sin(2f * Mathf.PI * housingHz * t) * Mathf.Exp(-t / 0.012f);
            samples[i] = value * Mathf.Clamp01((0.06f - t) / 0.01f);
        }
        return ProceduralAudio.ToClip(name, samples, pullIn ? 0.8f : 0.6f);
    }
}
