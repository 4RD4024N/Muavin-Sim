using UnityEngine;

// Diesel engine sound: a real V8 idle at low revs, crossfading into a synthesized loop as
// the rpm climbs, both pitched by the engine rpm and opened up by the throttle.
//
// The recorded clips (Resources/Audio) are cut from Assets/Sounds/Neoplan V8 Mercedes OM 442
// LA Sound.mp3, away from the people talking in it: EngineIdle_V8 is a seamless loop of the
// bass-heavy idle (~670 rpm, 35-39 s), TurboWhistle the turbo's own whistle (after the
// throttle blips at 16-21 s) moved to a steady 2.8 kHz with its wobble and 2nd harmonic kept.
// Without them the engine and whistle are fully synthesized.
//
// The synthesized loop is a V8 four-stroke like the recording, "recorded" at recordedRpm:
// firing pulses (a low thump plus a short diesel clatter), a heavy rumble at the crank and
// firing orders, and exhaust noise pulsing with the firings. Every component repeats exactly
// within the loop - frequencies are whole multiples of 1/loopLength, pulses wrap around the
// end, noise is filtered circularly - so the loop point is inaudible.
[RequireComponent(typeof(AudioSource))]
[RequireComponent(typeof(AudioLowPassFilter))]
public class VehicleEngineAudio : MonoBehaviour
{
    [SerializeField] private Vehicle vehicle;
    [SerializeField] private float recordedRpm = 1200f;
    [SerializeField] private float loopSeconds = 2f;
    [SerializeField] private float volume = 0.8f;
    // Volume and brightness off-throttle (x) vs full throttle (y): a gentle high cut that
    // opens up a little with the throttle, so the engine sounds deep and a bit distant.
    [SerializeField] private Vector2 loadVolume = new Vector2(0.55f, 1f);
    [SerializeField] private Vector2 loadCutoffHz = new Vector2(900f, 3200f);
    // Low resonance: a soft roll-off with no bump at the cutoff.
    [SerializeField] private float cutoffResonanceQ = 0.7f;

    [Header("Recorded engine")]
    // The recorded idle plays alone up to recordedFadeRpm.x and hands over to the synthesized
    // loop by recordedFadeRpm.y (pitched much further it would sound sped up). The clip idles
    // at ~670 rpm; a higher recordedIdleRpm plays it lower, for a deeper engine.
    [SerializeField] private float recordedIdleRpm = 720f;
    [SerializeField] private float recordedVolume = 0.9f;
    [SerializeField] private Vector2 recordedFadeRpm = new Vector2(950f, 1500f);

    [Header("Turbo whistle")]
    // A whistle from the engine bay: faint at idle (~1.45 kHz), climbing to ~5 kHz and getting
    // louder as it spools up with rpm and load, lagging behind the engine like a real turbo.
    // It pulses slightly with the firings (turboPulseDepth), and is masked by a high cut so it
    // sits behind the engine rather than on top of it.
    [SerializeField] private float turboVolume = 0.12f;
    [SerializeField] private float turboCutoffHz = 2600f;
    [SerializeField, Range(0f, 1f)] private float turboIdleLevel = 0.45f;
    [SerializeField] private Vector2 turboPitch = new Vector2(0.52f, 1.78f);
    [SerializeField, Range(0f, 1f)] private float turboPulseDepth = 0.12f;
    [SerializeField] private float turboSpoolUpSeconds = 1.2f;
    [SerializeField] private float turboSpoolDownSeconds = 0.6f;

    [Header("Exhaust")]
    // Deep exhaust note under the engine: a low boom and puff of air on every firing, a bit
    // louder under load. Same timing and pitch as the engine loop.
    [SerializeField] private float exhaustVolume = 0.4f;
    [SerializeField] private Vector2 exhaustLoad = new Vector2(0.6f, 1f);
    // Muffled: a soft high cut, opening up a little with the throttle.
    [SerializeField] private Vector2 exhaustCutoffHz = new Vector2(380f, 700f);

    [Header("Gear shift hiss")]
    // The short air hiss of the automated gearbox's pneumatic shifter on every gear change.
    [SerializeField] private float shiftHissVolume = 0.22f;

    private const int SampleRate = ProceduralAudio.SampleRate;
    private const int Cylinders = 8;
    private const string RecordedIdlePath = "Audio/EngineIdle_V8";
    private const string RecordedTurboPath = "Audio/TurboWhistle";

    // Small fixed differences between cylinders give the uneven diesel beat.
    private static readonly float[] CylinderStrength = { 1f, 0.9f, 1.06f, 0.94f, 1.03f, 0.88f, 0.97f, 1.04f };

    private AudioSource source;
    private AudioSource recordedSource;
    private AudioLowPassFilter recordedLowPass;
    private AudioSource turboSource;
    private AudioPulseModulator turboPulse;
    private AudioSource exhaustSource;
    private AudioLowPassFilter exhaustLowPass;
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
        lowPass.lowpassResonanceQ = cutoffResonanceQ;
        source = ProceduralAudio.AddLoopSource(gameObject, BuildLoop(), 6f, 150f);

        AudioClip recordedIdle = Resources.Load<AudioClip>(RecordedIdlePath);
        if (recordedIdle != null)
        {
            GameObject recorded = new GameObject("RecordedEngineSound");
            recorded.transform.SetParent(transform, false);
            recordedSource = ProceduralAudio.AddLoopSource(recorded, recordedIdle, 6f, 150f);
            recordedLowPass = recorded.AddComponent<AudioLowPassFilter>();
            recordedLowPass.lowpassResonanceQ = cutoffResonanceQ;
        }

        // Own child object: the engine's low-pass filter would muffle the whistle otherwise.
        GameObject turbo = new GameObject("TurboSound");
        turbo.transform.SetParent(transform, false);
        AudioClip recordedTurbo = Resources.Load<AudioClip>(RecordedTurboPath);
        turboSource = ProceduralAudio.AddLoopSource(turbo, recordedTurbo != null ? recordedTurbo : BuildTurboLoop(), 4f, 80f);
        turboPulse = turbo.AddComponent<AudioPulseModulator>();
        AudioLowPassFilter turboLowPass = turbo.AddComponent<AudioLowPassFilter>();
        turboLowPass.cutoffFrequency = turboCutoffHz;
        turboLowPass.lowpassResonanceQ = cutoffResonanceQ;

        GameObject exhaust = new GameObject("ExhaustSound");
        exhaust.transform.SetParent(transform, false);
        exhaustSource = ProceduralAudio.AddLoopSource(exhaust, BuildExhaustLoop(), 6f, 150f);
        exhaustLowPass = exhaust.AddComponent<AudioLowPassFilter>();
        exhaustLowPass.lowpassResonanceQ = cutoffResonanceQ;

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
            if (recordedSource != null && recordedSource.isPlaying)
                recordedSource.Stop();
            return;
        }
        if (!source.isPlaying)
        {
            // Started together so the engine and exhaust firings stay in step.
            source.Play();
            exhaustSource.Play();
            if (recordedSource != null)
                recordedSource.Play();
        }
        if (!turboSource.isPlaying)
            turboSource.Play();

        // Equal-power crossfade from the recorded idle to the synthesized loop.
        float recordedShare = recordedSource != null
            ? 1f - Mathf.InverseLerp(recordedFadeRpm.x, recordedFadeRpm.y, smoothedRpm) : 0f;
        float loadLevel = running * Mathf.Lerp(loadVolume.x, loadVolume.y, smoothedLoad);
        float cutoff = Mathf.Lerp(loadCutoffHz.x, loadCutoffHz.y, smoothedLoad);

        source.pitch = Mathf.Max(0.3f, smoothedRpm / recordedRpm);
        source.volume = volume * loadLevel * Mathf.Sqrt(1f - recordedShare);
        lowPass.cutoffFrequency = cutoff;

        if (recordedSource != null)
        {
            recordedSource.pitch = Mathf.Max(0.3f, smoothedRpm / recordedIdleRpm);
            recordedSource.volume = recordedVolume * loadLevel * Mathf.Sqrt(recordedShare);
            recordedLowPass.cutoffFrequency = cutoff;
        }

        exhaustSource.pitch = source.pitch;
        exhaustSource.volume = exhaustVolume * running * Mathf.Lerp(exhaustLoad.x, exhaustLoad.y, smoothedLoad);
        exhaustLowPass.cutoffFrequency = Mathf.Lerp(exhaustCutoffHz.x, exhaustCutoffHz.y, smoothedLoad);

        turboSource.pitch = Mathf.Lerp(turboPitch.x, turboPitch.y, turboSpool);
        turboSource.volume = turboVolume * running * Mathf.Lerp(turboIdleLevel, 1f, turboSpool);
        turboPulse.Set(smoothedRpm / 60f * Cylinders / 2f, turboPulseDepth);
    }

    // Exhaust loop at recordedRpm, same length and firing times as the engine loop: each
    // firing is a low boom (~80-100 Hz at recordedRpm, ~40-50 Hz at idle) plus a puff of
    // low-passed air.
    private AudioClip BuildExhaustLoop()
    {
        int length = Mathf.RoundToInt(loopSeconds * SampleRate);
        float[] samples = new float[length];
        var random = new System.Random(5678);

        float firingHz = recordedRpm / 60f * Cylinders / 2f;
        int firings = Mathf.RoundToInt(firingHz * loopSeconds);
        float firingInterval = (float)length / firings;

        float[] air = ProceduralAudio.WhiteNoise(length, random);
        ProceduralAudio.CircularLowPass(air, 600f);
        ProceduralAudio.CircularLowPass(air, 600f);
        float[] envelope = new float[length];

        int pulseLength = Mathf.RoundToInt(0.08f * SampleRate);
        const float attackSeconds = 0.002f;
        for (int f = 0; f < firings; f++)
        {
            float strength = CylinderStrength[f % Cylinders] * (0.9f + 0.2f * (float)random.NextDouble());
            int start = Mathf.RoundToInt((f + 0.5f) * firingInterval);
            float boomHz = 80f + 20f * (float)random.NextDouble();
            for (int i = 0; i < pulseLength; i++)
            {
                float t = (float)i / SampleRate;
                float attack = t < attackSeconds ? 0.5f - 0.5f * Mathf.Cos(Mathf.PI * t / attackSeconds) : 1f;
                int index = (start + i) % length;
                samples[index] += strength * attack * Mathf.Sin(2f * Mathf.PI * boomHz * t) * Mathf.Exp(-t / 0.035f);
                envelope[index] += strength * attack * Mathf.Exp(-t / 0.015f);
            }
        }

        for (int i = 0; i < length; i++)
            samples[i] += air[i] * (0.15f + envelope[i]) * 4f; // heavily filtered noise is quiet

        ProceduralAudio.CircularHighPass(samples, 45f);
        ProceduralAudio.CircularHighPass(samples, 45f);
        return ProceduralAudio.ToClip("ExhaustLoop", samples, 0.9f);
    }

    // A short burst of compressed air with a ~0.3 s tail, kept below the sharpest hiss.
    private static AudioClip BuildShiftHiss() => ProceduralAudio.AirHiss("ShiftHiss", 0.45f, 0.12f, 1200f, 4500f, 2468);

    // One second of turbo whistle: one clean tone with a faint octave and a breath of air -
    // no second, beating tone, which made it a whine rather than a whistle. All tones are
    // whole hertz, so one second loops seamlessly.
    private AudioClip BuildTurboLoop()
    {
        int length = SampleRate;
        float[] samples = new float[length];
        var random = new System.Random(4321);

        float[] noise = ProceduralAudio.BandNoise(length, 2400f, 3400f, random); // air around the tone

        float overtonePhase = (float)random.NextDouble() * Mathf.PI * 2f;
        for (int i = 0; i < length; i++)
        {
            float t = (float)i / SampleRate;
            samples[i] = Mathf.Sin(2f * Mathf.PI * 2800f * t)
                         + 0.03f * Mathf.Sin(2f * Mathf.PI * 5600f * t + overtonePhase)
                         + 0.05f * noise[i];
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

        // Exhaust noise: white noise, low-passed circularly (loop-safe).
        float[] noise = ProceduralAudio.WhiteNoise(length, random);
        ProceduralAudio.CircularLowPass(noise, 2200f);

        // Firing envelope, used both for the pulses and to make the exhaust noise chug.
        float[] envelope = new float[length];

        for (int f = 0; f < firings; f++)
        {
            float strength = CylinderStrength[f % Cylinders] * (0.92f + 0.16f * (float)random.NextDouble());
            // Half an interval in, so no pulse starts right at the loop point.
            int start = Mathf.RoundToInt((f + 0.5f) * firingInterval + (float)(random.NextDouble() - 0.5) * 12f);
            float thumpHz = 120f + 40f * (float)random.NextDouble();
            float clatterHz = 1600f + 800f * (float)random.NextDouble();
            float clatterPhase = (float)random.NextDouble() * Mathf.PI * 2f;

            int pulseLength = Mathf.RoundToInt(0.035f * SampleRate);
            const float attackSeconds = 0.001f; // soft onset, so pulses don't click
            for (int i = 0; i < pulseLength; i++)
            {
                float t = (float)i / SampleRate;
                float attack = t < attackSeconds ? 0.5f - 0.5f * Mathf.Cos(Mathf.PI * t / attackSeconds) : 1f;
                float thump = attack * Mathf.Sin(2f * Mathf.PI * thumpHz * t) * Mathf.Exp(-t / 0.007f);
                float clatter = attack * Mathf.Sin(2f * Mathf.PI * clatterHz * t + clatterPhase) * Mathf.Exp(-t / 0.0018f)
                                * (0.6f + 0.4f * (float)random.NextDouble());
                int index = (start + i) % length;
                if (index < 0)
                    index += length;
                samples[index] += strength * (0.45f * thump + 0.1f * clatter);
                envelope[index] += strength * Mathf.Exp(-t / 0.006f);
            }
        }

        // Engine orders (multiples of crank speed): the crank and half-firing orders give the
        // V8's thick burble under the firing fundamental (4th order, 80 Hz at recordedRpm) and
        // its harmonics. All are whole multiples of 1/loopSeconds.
        float[] orders = { 1f, 2f, 4f, 8f, 12f, 16f };
        float[] orderGain = { 0.08f, 0.11f, 0.12f, 0.06f, 0.03f, 0.02f };
        for (int o = 0; o < orders.Length; o++)
        {
            float hz = Mathf.Round(crankHz * orders[o] * loopSeconds) / loopSeconds;
            float phase = (float)random.NextDouble() * Mathf.PI * 2f;
            for (int i = 0; i < length; i++)
                samples[i] += orderGain[o] * Mathf.Sin(2f * Mathf.PI * hz * i / SampleRate + phase);
        }

        for (int i = 0; i < length; i++)
            samples[i] += noise[i] * (0.08f + 0.9f * envelope[i]) * 0.55f;

        // Only sub-audible rumble below the crank order is taken out.
        ProceduralAudio.CircularHighPass(samples, 18f);
        return ProceduralAudio.ToClip("DieselEngineLoop", samples, 0.9f);
    }
}
