using UnityEngine;

// Diesel engine sound, synthesized at startup (no audio asset needed) as one seamless loop
// "recorded" at recordedRpm, then pitched by the engine rpm and opened up by the throttle.
//
// The loop is a six-cylinder four-stroke: firing pulses (a low thump plus a short diesel
// clatter), a low rumble at the crank/firing orders, and exhaust noise pulsing with the
// firings. Every component repeats exactly within the loop - frequencies are whole
// multiples of 1/loopLength, pulses wrap around the end, noise is filtered circularly - so
// the loop point is inaudible.
//
// Tuned against Assets/Sounds/Military Diesel Truck Turbo Whistle.mp3 by comparing octave-band
// spectra: at idle the turbo whistle (~1.45 kHz) is as loud as the engine, whose energy sits
// at ~120 Hz-1 kHz with little deep bass; spooled up, the whistle climbs to ~5 kHz and leads.
[RequireComponent(typeof(AudioSource))]
[RequireComponent(typeof(AudioLowPassFilter))]
public class VehicleEngineAudio : MonoBehaviour
{
    [SerializeField] private Vehicle vehicle;
    [SerializeField] private float recordedRpm = 1200f;
    [SerializeField] private float loopSeconds = 2f;
    [SerializeField] private float volume = 0.8f;
    // Volume and brightness off-throttle (x) vs full throttle (y).
    [SerializeField] private Vector2 loadVolume = new Vector2(0.55f, 1f);
    [SerializeField] private Vector2 loadCutoffHz = new Vector2(2900f, 11000f);

    [Header("Turbo whistle")]
    // A high whine from the engine bay: clearly there at idle (~1.45 kHz), climbing to ~5 kHz
    // and getting louder as it spools up with rpm and load, lagging behind the engine like a
    // real turbo. It pulses with the firings (turboPulseDepth).
    [SerializeField] private float turboVolume = 0.41f;
    [SerializeField, Range(0f, 1f)] private float turboIdleLevel = 0.63f;
    [SerializeField] private Vector2 turboPitch = new Vector2(0.52f, 1.78f);
    [SerializeField, Range(0f, 1f)] private float turboPulseDepth = 0.35f;
    [SerializeField] private float turboSpoolUpSeconds = 1.2f;
    [SerializeField] private float turboSpoolDownSeconds = 0.6f;

    [Header("Exhaust")]
    // Deep exhaust note under the engine: a low boom and puff of air on every firing, a bit
    // louder under load. Same timing and pitch as the engine loop.
    [SerializeField] private float exhaustVolume = 0.2f;
    [SerializeField] private Vector2 exhaustLoad = new Vector2(0.6f, 1f);

    [Header("Gear shift hiss")]
    // The short air hiss of the automated gearbox's pneumatic shifter on every gear change.
    [SerializeField] private float shiftHissVolume = 0.35f;

    private const int SampleRate = ProceduralAudio.SampleRate;
    private const int Cylinders = 6;

    private AudioSource source;
    private AudioSource turboSource;
    private AudioPulseModulator turboPulse;
    private AudioSource exhaustSource;
    private AudioSource shiftSource;
    private AudioClip shiftHiss;
    private int lastGear;
    private AudioLowPassFilter lowPass;
    private float smoothedRpm;
    private float smoothedLoad;
    private float turboSpool;

    private void Awake()
    {
        if (vehicle == null)
            vehicle = GetComponentInParent<Vehicle>();

        lowPass = GetComponent<AudioLowPassFilter>();
        source = ProceduralAudio.AddLoopSource(gameObject, BuildLoop(), 6f, 150f);

        // Own child object: the engine's low-pass filter would muffle the whistle otherwise.
        GameObject turbo = new GameObject("TurboSound");
        turbo.transform.SetParent(transform, false);
        turboSource = ProceduralAudio.AddLoopSource(turbo, BuildTurboLoop(), 4f, 80f);
        turboPulse = turbo.AddComponent<AudioPulseModulator>();

        GameObject exhaust = new GameObject("ExhaustSound");
        exhaust.transform.SetParent(transform, false);
        exhaustSource = ProceduralAudio.AddLoopSource(exhaust, BuildExhaustLoop(), 6f, 150f);

        GameObject shift = new GameObject("ShiftHissSound");
        shift.transform.SetParent(transform, false);
        shiftSource = ProceduralAudio.AddLoopSource(shift, null, 3f, 50f);
        shiftSource.loop = false;
        shiftSource.volume = 1f;
        shiftHiss = BuildShiftHiss();
        if (vehicle != null)
            lastGear = vehicle.Gear;
    }

    private void Update()
    {
        if (vehicle == null)
            return;

        float targetRpm = vehicle.EngineRunning || vehicle.EngineRpm > 1f ? vehicle.EngineRpm : 0f;
        smoothedRpm = Mathf.Lerp(smoothedRpm, targetRpm, 1f - Mathf.Exp(-12f * Time.deltaTime));
        smoothedLoad = Mathf.Lerp(smoothedLoad, vehicle.Accelerator, 1f - Mathf.Exp(-6f * Time.deltaTime));

        // Fades out as the engine spins down below idle (start/stop).
        float running = Mathf.Clamp01(smoothedRpm / Mathf.Max(1f, vehicle.IdleRpm));

        // Turbo speed follows rpm and load with lag (quicker to wind down than up).
        float spoolTarget = running < 0.01f ? 0f
            : Mathf.InverseLerp(900f, vehicle.RedlineRpm, smoothedRpm) * Mathf.Lerp(0.25f, 1f, smoothedLoad);
        float spoolTime = spoolTarget > turboSpool ? turboSpoolUpSeconds : turboSpoolDownSeconds;
        turboSpool = Mathf.Lerp(turboSpool, spoolTarget, 1f - Mathf.Exp(-Time.deltaTime / Mathf.Max(0.01f, spoolTime)));

        int gear = vehicle.Gear;
        if (gear != lastGear)
        {
            lastGear = gear;
            if (running > 0.5f)
            {
                shiftSource.pitch = Random.Range(0.9f, 1.1f);
                shiftSource.PlayOneShot(shiftHiss, shiftHissVolume);
            }
        }

        if (running < 0.01f)
        {
            if (source.isPlaying)
                source.Stop();
            if (turboSource.isPlaying)
                turboSource.Stop();
            if (exhaustSource.isPlaying)
                exhaustSource.Stop();
            return;
        }
        if (!source.isPlaying)
        {
            // Started together so the engine and exhaust firings stay in step.
            source.Play();
            exhaustSource.Play();
        }
        if (!turboSource.isPlaying)
            turboSource.Play();

        source.pitch = Mathf.Max(0.3f, smoothedRpm / recordedRpm);
        source.volume = volume * running * Mathf.Lerp(loadVolume.x, loadVolume.y, smoothedLoad);
        lowPass.cutoffFrequency = Mathf.Lerp(loadCutoffHz.x, loadCutoffHz.y, smoothedLoad);

        exhaustSource.pitch = source.pitch;
        exhaustSource.volume = exhaustVolume * running * Mathf.Lerp(exhaustLoad.x, exhaustLoad.y, smoothedLoad);

        turboSource.pitch = Mathf.Lerp(turboPitch.x, turboPitch.y, turboSpool);
        turboSource.volume = turboVolume * running * Mathf.Lerp(turboIdleLevel, 1f, turboSpool);
        turboPulse.Set(smoothedRpm / 60f * Cylinders / 2f, turboPulseDepth);
    }

    // Exhaust loop at recordedRpm, same length and firing times as the engine loop: each
    // firing is a low boom (~165-205 Hz at recordedRpm, ~80-100 Hz at idle) plus a puff of
    // low-passed air.
    private AudioClip BuildExhaustLoop()
    {
        int length = Mathf.RoundToInt(loopSeconds * SampleRate);
        float[] samples = new float[length];
        var random = new System.Random(5678);

        float firingHz = recordedRpm / 60f * Cylinders / 2f;
        int firings = Mathf.RoundToInt(firingHz * loopSeconds);
        float firingInterval = (float)length / firings;
        float[] cylinderStrength = { 1f, 0.9f, 1.06f, 0.94f, 1.03f, 0.88f };

        float[] air = ProceduralAudio.WhiteNoise(length, random);
        ProceduralAudio.CircularLowPass(air, 760f);
        ProceduralAudio.CircularLowPass(air, 760f);
        float[] envelope = new float[length];

        int pulseLength = Mathf.RoundToInt(0.08f * SampleRate);
        const float attackSeconds = 0.002f;
        for (int f = 0; f < firings; f++)
        {
            float strength = cylinderStrength[f % Cylinders] * (0.9f + 0.2f * (float)random.NextDouble());
            int start = Mathf.RoundToInt((f + 0.5f) * firingInterval);
            float boomHz = 165f + 40f * (float)random.NextDouble();
            for (int i = 0; i < pulseLength; i++)
            {
                float t = (float)i / SampleRate;
                float attack = t < attackSeconds ? 0.5f - 0.5f * Mathf.Cos(Mathf.PI * t / attackSeconds) : 1f;
                int index = (start + i) % length;
                samples[index] += strength * attack * Mathf.Sin(2f * Mathf.PI * boomHz * t) * Mathf.Exp(-t / 0.025f);
                envelope[index] += strength * attack * Mathf.Exp(-t / 0.015f);
            }
        }

        for (int i = 0; i < length; i++)
            samples[i] += air[i] * (0.15f + envelope[i]) * 4f; // heavily filtered noise is quiet

        ProceduralAudio.CircularHighPass(samples, 190f);
        ProceduralAudio.CircularHighPass(samples, 190f);
        return ProceduralAudio.ToClip("ExhaustLoop", samples, 0.9f);
    }

    // A short burst of compressed air: bright noise with a quick attack and ~0.3 s tail.
    private static AudioClip BuildShiftHiss()
    {
        int length = Mathf.RoundToInt(0.45f * SampleRate);
        var random = new System.Random(2468);
        float[] samples = ProceduralAudio.BandNoise(length, 1500f, 9000f, random);
        for (int i = 0; i < length; i++)
        {
            float t = (float)i / SampleRate;
            float attack = Mathf.Clamp01(t / 0.01f);
            float release = Mathf.Clamp01((0.45f - t) / 0.05f); // fade the very end to silence
            samples[i] *= attack * Mathf.Exp(-t / 0.12f) * release;
        }
        return ProceduralAudio.ToClip("ShiftHiss", samples, 0.9f);
    }

    // One second of turbo whine: two close tones (a slow shimmer between them), a faint
    // overtone and airy noise. All tones are whole hertz, so one second loops seamlessly.
    private AudioClip BuildTurboLoop()
    {
        int length = SampleRate;
        float[] samples = new float[length];
        var random = new System.Random(4321);

        float[] noise = ProceduralAudio.BandNoise(length, 1500f, 7000f, random); // a little air

        float overtonePhase = (float)random.NextDouble() * Mathf.PI * 2f;
        for (int i = 0; i < length; i++)
        {
            float t = (float)i / SampleRate;
            samples[i] = 0.6f * Mathf.Sin(2f * Mathf.PI * 2800f * t)
                         + 0.35f * Mathf.Sin(2f * Mathf.PI * 2807f * t)
                         + 0.04f * Mathf.Sin(2f * Mathf.PI * 5600f * t + overtonePhase)
                         + 0.12f * noise[i];
        }

        return ProceduralAudio.ToClip("TurboWhineLoop", samples, 0.8f);
    }

    private AudioClip BuildLoop()
    {
        int length = Mathf.RoundToInt(loopSeconds * SampleRate);
        float[] samples = new float[length];
        var random = new System.Random(1234); // same sound every run

        float crankHz = recordedRpm / 60f;
        float firingHz = crankHz * Cylinders / 2f;
        int firings = Mathf.RoundToInt(firingHz * loopSeconds);
        float firingInterval = (float)length / firings;

        // Small fixed differences between cylinders give the uneven diesel beat.
        float[] cylinderStrength = { 1f, 0.9f, 1.06f, 0.94f, 1.03f, 0.88f };

        // Exhaust noise: white noise, low-passed circularly (loop-safe).
        float[] noise = ProceduralAudio.WhiteNoise(length, random);
        ProceduralAudio.CircularLowPass(noise, 3700f);

        // Firing envelope, used both for the pulses and to make the exhaust noise chug.
        float[] envelope = new float[length];

        for (int f = 0; f < firings; f++)
        {
            float strength = cylinderStrength[f % Cylinders] * (0.92f + 0.16f * (float)random.NextDouble());
            // Half an interval in, so no pulse starts right at the loop point.
            int start = Mathf.RoundToInt((f + 0.5f) * firingInterval + (float)(random.NextDouble() - 0.5) * 12f);
            float thumpHz = 300f + 75f * (float)random.NextDouble();
            float clatterHz = 2100f + 1050f * (float)random.NextDouble();
            float clatterPhase = (float)random.NextDouble() * Mathf.PI * 2f;

            int pulseLength = Mathf.RoundToInt(0.035f * SampleRate);
            const float attackSeconds = 0.001f; // soft onset, so pulses don't click
            for (int i = 0; i < pulseLength; i++)
            {
                float t = (float)i / SampleRate;
                float attack = t < attackSeconds ? 0.5f - 0.5f * Mathf.Cos(Mathf.PI * t / attackSeconds) : 1f;
                float thump = attack * Mathf.Sin(2f * Mathf.PI * thumpHz * t) * Mathf.Exp(-t / 0.004f);
                float clatter = attack * Mathf.Sin(2f * Mathf.PI * clatterHz * t + clatterPhase) * Mathf.Exp(-t / 0.0018f)
                                * (0.6f + 0.4f * (float)random.NextDouble());
                int index = (start + i) % length;
                if (index < 0)
                    index += length;
                samples[index] += strength * (0.35f * thump + 0.3f * clatter);
                envelope[index] += strength * Mathf.Exp(-t / 0.006f);
            }
        }

        // Engine orders (multiples of crank speed): firing harmonics, where most of the
        // engine's tone is. All are whole multiples of 1/loopSeconds.
        float[] orders = { 6f, 9f, 12f, 18f };
        float[] orderGain = { 0.015f, 0.048f, 0.05f, 0.1f };
        for (int o = 0; o < orders.Length; o++)
        {
            float hz = Mathf.Round(crankHz * orders[o] * loopSeconds) / loopSeconds;
            float phase = (float)random.NextDouble() * Mathf.PI * 2f;
            for (int i = 0; i < length; i++)
                samples[i] += orderGain[o] * Mathf.Sin(2f * Mathf.PI * hz * i / SampleRate + phase);
        }

        for (int i = 0; i < length; i++)
            samples[i] += noise[i] * (0.08f + 0.9f * envelope[i]) * 0.55f;

        // Little deep bass, like the reference (the exhaust layer carries the undertone).
        ProceduralAudio.CircularHighPass(samples, 260f);
        ProceduralAudio.CircularHighPass(samples, 260f);
        return ProceduralAudio.ToClip("DieselEngineLoop", samples, 0.9f);
    }
}
