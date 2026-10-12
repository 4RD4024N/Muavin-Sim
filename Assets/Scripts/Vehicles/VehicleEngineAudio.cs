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
// A growl layer underneath (a low, uneven burble of the firings) and a diesel clatter layer
// on top (the direct-injection knock), both their own loops firing in step with the engine's.
//
// The synthesized loop is a V8 four-stroke like the recording, "recorded" at recordedRpm:
// firing pulses (a low thump plus a short diesel clatter), a heavy rumble at the crank and
// firing orders, and exhaust noise pulsing with the firings. Every component repeats exactly
// within the loop - frequencies are whole multiples of 1/loopLength, pulses wrap around the
// end, noise is filtered circularly - so the loop point is inaudible.
//
// A car has none of the diesel's parts: its own petrol engine instead (ProceduralAudio.CarEngine
// - a turbo four, a turbo five or a cross-plane V8, by the car), an engine side and a tailpipe
// side, and no air-shifted gearbox.
//
// An electric bus (BusCatalog.Spec.electric) has none of that: its motor's whine and the
// inverter's high tone rising with the road speed (louder pulling or regenerating), a soft
// hum of pumps and the air-con while it's powered, and a chime when it's switched on.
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

    [Header("Growl")]
    // The big diesel's grumble: a low, uneven burble of every firing (the V8's lopsided beat,
    // some cylinders pushing harder than others) under the engine, loudest at low revs and
    // under load. Firing for firing with the engine loop; its own deep high cut.
    [SerializeField] private float growlVolume = 0.45f;
    [SerializeField] private Vector2 growlCutoffHz = new Vector2(260f, 480f);
    [SerializeField] private Vector2 growlLoad = new Vector2(0.75f, 1.2f);

    [Header("Diesel clatter")]
    // The direct-injection diesel's knock: a sharp metallic tick on every firing (combustion
    // knock ringing through the block) with the injector's faint click just before it. Its own
    // source, so the engine's high cut doesn't swallow it; loudest at idle and low revs, where a
    // real diesel rattles most, and drowned out higher up.
    [SerializeField] private float clatterVolume = 0.15f;
    [SerializeField] private Vector2 clatterRpmFade = new Vector2(900f, 1900f);
    [SerializeField, Range(0f, 1f)] private float clatterHighRpmLevel = 0.35f;
    [SerializeField] private float clatterCutoffHz = 7000f;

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
    private AudioSource clatterSource;
    private AudioSource growlSource;
    private AudioLowPassFilter growlLowPass;
    private AudioLowPassFilter exhaustLowPass;
    private AudioSource shiftSource;
    private AudioClip shiftHiss;
    // The starter cranking the engine over when it's switched on; the engine's own sound comes
    // in as it catches.
    private AudioClip starter;
    private bool wasRunning;
    private float crankUntil;
    private const float CrankSeconds = 0.85f;
    private int lastGear;
    private AudioLowPassFilter lowPass;
    private float smoothedRpm;
    private float smoothedLoad;
    private float turboSpool;
    private AudioSource motorSource;   // electric
    private AudioSource humSource;     // electric
    private AudioClip powerOnChime;
    private ProceduralAudio.CarEngineLayout carEngine; // a car's (null on a bus)

    // Each car its own engine.
    private static ProceduralAudio.CarEngineLayout CarEngineOf(string id) => id switch
    {
        "Car_Coupe" => ProceduralAudio.CarEngineLayout.CrossPlaneV8,
        "Car_Rally" => ProceduralAudio.CarEngineLayout.InlineFive,
        _ => ProceduralAudio.CarEngineLayout.InlineFour,
    };

    private void Awake()
    {
        if (vehicle == null)
            vehicle = GetComponentInParent<Vehicle>();
        Car car = GetComponentInParent<Car>();
        if (car != null)
        {
            carEngine = CarEngineOf(car.Id);
            recordedRpm = ProceduralAudio.CarEngineRpm;
            shiftHissVolume = 0f;
        }

        lowPass = GetComponent<AudioLowPassFilter>();
        lowPass.lowpassResonanceQ = cutoffResonanceQ;
        int seed = car != null ? car.Id.GetHashCode() & 0xffff : 0;
        source = ProceduralAudio.AddLoopSource(gameObject,
            carEngine != null ? ProceduralAudio.CarEngine("CarEngineLoop", carEngine, false, seed) : BuildLoop(), 6f, 150f);

        AudioClip recordedIdle = carEngine != null ? null : Resources.Load<AudioClip>(RecordedIdlePath);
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
        exhaustSource = ProceduralAudio.AddLoopSource(exhaust,
            carEngine != null ? ProceduralAudio.CarEngine("CarExhaustLoop", carEngine, true, seed + 1) : BuildExhaustLoop(), 6f, 150f);
        exhaustLowPass = exhaust.AddComponent<AudioLowPassFilter>();
        exhaustLowPass.lowpassResonanceQ = cutoffResonanceQ;

        GameObject growl = new GameObject("EngineGrowlSound");
        growl.transform.SetParent(transform, false);
        growlSource = ProceduralAudio.AddLoopSource(growl, carEngine != null ? null : BuildGrowlLoop(), 6f, 150f);
        growlLowPass = growl.AddComponent<AudioLowPassFilter>();
        growlLowPass.lowpassResonanceQ = 1.1f; // a little body at the cutoff

        GameObject clatter = new GameObject("DieselClatterSound");
        clatter.transform.SetParent(transform, false);
        clatterSource = ProceduralAudio.AddLoopSource(clatter, carEngine != null ? null : BuildClatterLoop(), 3f, 60f);
        AudioLowPassFilter clatterLowPass = clatter.AddComponent<AudioLowPassFilter>();
        clatterLowPass.cutoffFrequency = clatterCutoffHz;
        clatterLowPass.lowpassResonanceQ = cutoffResonanceQ;

        GameObject shift = new GameObject("ShiftHissSound");
        shift.transform.SetParent(transform, false);
        shiftSource = ProceduralAudio.AddLoopSource(shift, null, 3f, 50f);
        shiftSource.loop = false;
        shiftSource.volume = 1f;
        shiftHiss = BuildShiftHiss();
        starter = BuildStarter();

        GameObject motor = new GameObject("ElectricMotorSound");
        motor.transform.SetParent(transform, false);
        motorSource = ProceduralAudio.AddLoopSource(motor, BuildElectricMotorLoop(), 4f, 90f);
        GameObject hum = new GameObject("ElectricHumSound");
        hum.transform.SetParent(transform, false);
        humSource = ProceduralAudio.AddLoopSource(hum, BuildElectricHumLoop(), 3f, 40f);
        powerOnChime = BuildPowerOnChime();
        if (vehicle != null)
            lastGear = vehicle.Gear;
    }

    private void Update()
    {
        if (vehicle == null)
            return;

        bool engineOn = vehicle.EngineRunning;
        if (vehicle.IsElectric)
        {
            UpdateElectric(engineOn);
            return;
        }
        if (motorSource.isPlaying)
            motorSource.Stop();
        if (humSource.isPlaying)
            humSource.Stop();
        if (engineOn && !wasRunning && smoothedRpm < 50f)
        {
            crankUntil = Time.time + CrankSeconds;
            shiftSource.pitch = Random.Range(0.96f, 1.04f);
            shiftSource.PlayOneShot(starter, 0.9f);
        }
        wasRunning = engineOn;
        float targetRpm = Time.time < crankUntil ? 0f
            : vehicle.EngineRunning || vehicle.SoundRpm > 1f ? vehicle.SoundRpm : 0f;
        smoothedRpm = Mathf.Lerp(smoothedRpm, targetRpm, 1f - Mathf.Exp(-12f * Time.deltaTime));
        smoothedLoad = Mathf.Lerp(smoothedLoad, vehicle.Accelerator, 1f - Mathf.Exp(-6f * Time.deltaTime));

        // Fades out as the engine spins down below idle (start/stop).
        float running = Mathf.Clamp01(smoothedRpm / Mathf.Max(1f, vehicle.SoundIdleRpm));

        // The turbo's whistle follows the drivetrain's boost (already lagging like a turbo),
        // plus a little of the rpm (the shaft spins with exhaust flow even unloaded).
        float spoolTarget = running < 0.01f ? 0f
            : Mathf.Clamp01(0.75f * vehicle.TurboBoostBar / Mathf.Max(0.1f, vehicle.MaxBoostBar)
                            + 0.25f * Mathf.InverseLerp(900f, vehicle.SoundRedlineRpm, smoothedRpm));
        float spoolTime = spoolTarget > turboSpool ? turboSpoolUpSeconds * 0.3f : turboSpoolDownSeconds;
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
            if (clatterSource.isPlaying)
                clatterSource.Stop();
            if (growlSource.isPlaying)
                growlSource.Stop();
            if (recordedSource != null && recordedSource.isPlaying)
                recordedSource.Stop();
            return;
        }
        if (!source.isPlaying)
        {
            // Started together so the engine and exhaust firings stay in step.
            source.Play();
            exhaustSource.Play();
            clatterSource.Play();
            growlSource.Play();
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

        // The bus's own voice (BusCatalog.Voice): pitch, knock, rumble, boom, whistle.
        BusCatalog.Voice voice = vehicle.Voice;
        float voicePitch = voice.pitch > 0f ? voice.pitch : 1f;
        float loud = voice.loudness > 0f ? voice.loudness : 1f;
        loadLevel *= loud;
        cutoff *= voice.brightness > 0f ? voice.brightness : 1f;

        source.pitch = Mathf.Max(0.3f, smoothedRpm / recordedRpm * voicePitch);
        source.volume = volume * loadLevel * Mathf.Sqrt(1f - recordedShare);
        lowPass.cutoffFrequency = cutoff;

        if (recordedSource != null)
        {
            recordedSource.pitch = Mathf.Max(0.3f, smoothedRpm / recordedIdleRpm * voicePitch);
            recordedSource.volume = recordedVolume * loadLevel * Mathf.Sqrt(recordedShare);
            recordedLowPass.cutoffFrequency = cutoff;
        }

        exhaustSource.pitch = source.pitch;
        exhaustSource.volume = exhaustVolume * running * loud * voice.exhaust * Mathf.Lerp(exhaustLoad.x, exhaustLoad.y, smoothedLoad);
        // A car's pipe is open (a sports exhaust), not a coach's muffled stack.
        exhaustLowPass.cutoffFrequency = Mathf.Lerp(exhaustCutoffHz.x, exhaustCutoffHz.y, smoothedLoad) * (carEngine != null ? 2.6f : 1f);

        growlSource.pitch = source.pitch;
        float lowRevs = 1f - 0.35f * Mathf.InverseLerp(1300f, 2000f, smoothedRpm);
        growlSource.volume = carEngine != null ? 0f : growlVolume * running * loud * voice.growl * lowRevs * Mathf.Lerp(growlLoad.x, growlLoad.y, smoothedLoad);
        growlLowPass.cutoffFrequency = Mathf.Lerp(growlCutoffHz.x, growlCutoffHz.y, smoothedLoad);

        clatterSource.pitch = source.pitch;
        float clatterRpm = Mathf.Lerp(1f, clatterHighRpmLevel, Mathf.InverseLerp(clatterRpmFade.x, clatterRpmFade.y, smoothedRpm));
        clatterSource.volume = carEngine != null ? 0f : clatterVolume * running * loud * voice.clatter * clatterRpm * Mathf.Lerp(0.85f, 1.15f, smoothedLoad);

        // The whistle climbs over a narrower range than before - a full sweep on every throttle
        // blip read as a siren-like "viuw".
        turboSource.pitch = Mathf.Lerp(turboPitch.x, Mathf.Min(turboPitch.y, 1.35f), turboSpool) * Mathf.Lerp(1f, voicePitch, 0.5f);
        turboSource.volume = turboVolume * 0.7f * running * voice.turbo * Mathf.Lerp(turboIdleLevel, 1f, turboSpool);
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

    // The growl loop at recordedRpm, firing for firing with the engine loop: each firing a
    // deep push of low noise and a thump (~45-70 Hz at recordedRpm), strengths uneven from
    // cylinder to cylinder with a lope every other pair - the grumble - over a steady rumble
    // at the crank and half-firing orders.
    private AudioClip BuildGrowlLoop()
    {
        int length = Mathf.RoundToInt(loopSeconds * SampleRate);
        float[] samples = new float[length];
        var random = new System.Random(2468);

        float crankHz = recordedRpm / 60f;
        float firingHz = crankHz * Cylinders / 2f;
        int firings = Mathf.RoundToInt(firingHz * loopSeconds);
        float firingInterval = (float)length / firings;
        float[] low = ProceduralAudio.BandNoise(length, 35f, 320f, random);

        int pulseLength = Mathf.RoundToInt(0.06f * SampleRate);
        for (int f = 0; f < firings; f++)
        {
            float lope = (f / 2) % 2 == 0 ? 1.2f : 0.8f; // pairs of firings a bit heavier, then lighter
            float strength = CylinderStrength[f % Cylinders] * lope * (0.75f + 0.5f * (float)random.NextDouble());
            int start = Mathf.RoundToInt((f + 0.5f) * firingInterval);
            float thumpHz = 45f + 25f * (float)random.NextDouble();
            for (int i = 0; i < pulseLength; i++)
            {
                float t = (float)i / SampleRate;
                float attack = Mathf.Clamp01(t / 0.004f);
                int index = (start + i) % length;
                samples[index] += strength * attack * (low[index] * 2.2f * Mathf.Exp(-t / 0.022f)
                                                       + 0.7f * Mathf.Sin(2f * Mathf.PI * thumpHz * t) * Mathf.Exp(-t / 0.03f));
            }
        }

        // The steady rumble under it: crank, 2nd and half-firing orders (whole loop multiples).
        float[] orders = { 1f, 2f, 3f };
        float[] gains = { 0.18f, 0.22f, 0.12f };
        for (int o = 0; o < orders.Length; o++)
        {
            float hz = Mathf.Round(crankHz * orders[o] * loopSeconds) / loopSeconds;
            float phase = (float)random.NextDouble() * Mathf.PI * 2f;
            for (int i = 0; i < length; i++)
                samples[i] += gains[o] * Mathf.Sin(2f * Mathf.PI * hz * i / SampleRate + phase);
        }

        ProceduralAudio.CircularHighPass(samples, 25f);
        return ProceduralAudio.ToClip("EngineGrowlLoop", samples, 0.9f);
    }

    // The clatter loop at recordedRpm, firing for firing with the engine loop: per firing an
    // injector click ~3 ms early (a tiny high tick) and the knock - a crack of bright noise and a
    // few inharmonic block resonances ringing for a few milliseconds - varying a little from
    // cylinder to cylinder like a real engine's uneven rattle.
    private AudioClip BuildClatterLoop()
    {
        int length = Mathf.RoundToInt(loopSeconds * SampleRate);
        float[] samples = new float[length];
        var random = new System.Random(9012);

        float firingHz = recordedRpm / 60f * Cylinders / 2f;
        int firings = Mathf.RoundToInt(firingHz * loopSeconds);
        float firingInterval = (float)length / firings;
        float[] crack = ProceduralAudio.BandNoise(length, 1800f, 7500f, random);
        float[] tick = ProceduralAudio.BandNoise(length, 5000f, 9000f, random);
        float[] ring = { 2350f, 3720f, 5180f, 6600f };
        float[] ringGain = { 0.5f, 0.35f, 0.25f, 0.12f };

        int knockLength = Mathf.RoundToInt(0.014f * SampleRate);
        int tickLength = Mathf.RoundToInt(0.0015f * SampleRate);
        int tickLead = Mathf.RoundToInt(0.003f * SampleRate);
        for (int f = 0; f < firings; f++)
        {
            float strength = CylinderStrength[f % Cylinders] * (0.75f + 0.5f * (float)random.NextDouble());
            int start = Mathf.RoundToInt((f + 0.5f) * firingInterval);
            float detune = 0.94f + 0.12f * (float)random.NextDouble();
            for (int i = 0; i < knockLength; i++)
            {
                float t = (float)i / SampleRate;
                float attack = Mathf.Clamp01(t / 0.0003f);
                float value = crack[(start + i) % length] * Mathf.Exp(-t / 0.0012f) * 1.2f;
                for (int r = 0; r < ring.Length; r++)
                    value += ringGain[r] * Mathf.Sin(2f * Mathf.PI * ring[r] * detune * t) * Mathf.Exp(-t / (0.004f - r * 0.0006f));
                samples[(start + i) % length] += strength * attack * value;
            }
            float tickStrength = 0.25f * (0.8f + 0.4f * (float)random.NextDouble());
            int tickStart = (start - tickLead + length) % length;
            for (int i = 0; i < tickLength; i++)
            {
                float t = (float)i / SampleRate;
                samples[(tickStart + i) % length] += tickStrength * tick[(tickStart + i) % length] * Mathf.Exp(-t / 0.0004f);
            }
        }

        ProceduralAudio.CircularHighPass(samples, 900f); // no low end: that's the engine's
        return ProceduralAudio.ToClip("DieselClatterLoop", samples, 0.85f);
    }

    // A short burst of compressed air with a ~0.3 s tail, kept below the sharpest hiss.
    // A starter motor: an electric whine climbing as it spins up, the engine's compression
    // strokes pulling it down in a "rur-rur-rur" (and a thump each), then the catch - a quick
    // cough - with the whine fading out under it.
    private static AudioClip BuildStarter()
    {
        int rate = ProceduralAudio.SampleRate;
        float seconds = CrankSeconds + 0.35f;
        int length = Mathf.RoundToInt(seconds * rate);
        float[] samples = new float[length];
        float[] grind = ProceduralAudio.BandNoise(length, 300f, 2500f, new System.Random(77));
        double phase = 0;
        for (int i = 0; i < length; i++)
        {
            float t = (float)i / rate;
            float cranking = Mathf.Clamp01((CrankSeconds + 0.12f - t) / 0.15f);
            float strokes = 4.5f + t * 3f; // compressions per second, speeding up
            float stroke = Mathf.Repeat(t * strokes, 1f);
            float load = 1f - 0.35f * Mathf.Exp(-stroke * 6f); // slowed at each compression
            float hz = (140f + 90f * Mathf.Clamp01(t / 0.4f)) * load;
            phase += 2.0 * System.Math.PI * hz / rate;
            float whine = Mathf.Sin((float)phase) * 0.5f + Mathf.Sin((float)phase * 2f) * 0.3f + Mathf.Sin((float)phase * 3f) * 0.15f;
            float thump = Mathf.Sin(2f * Mathf.PI * 55f * t) * Mathf.Exp(-stroke / 0.08f);
            float body = (whine * 0.6f + grind[i] * 0.5f) * (0.55f + 0.45f * (1f - Mathf.Exp(-stroke * 4f))) + thump * 0.9f;
            float catchT = t - CrankSeconds;
            float cough = catchT > 0f ? grind[(i * 7) % length] * Mathf.Exp(-catchT / 0.07f) * 1.4f + Mathf.Sin(2f * Mathf.PI * 40f * catchT) * Mathf.Exp(-catchT / 0.12f) * 1.2f : 0f;
            samples[i] = body * cranking * Mathf.Clamp01(t / 0.02f) + cough * Mathf.Clamp01((seconds - t) / 0.05f);
        }
        return ProceduralAudio.ToClip("Starter", samples, 0.8f);
    }

    private static AudioClip BuildShiftHiss() => ProceduralAudio.AirHiss("ShiftHiss", 0.45f, 0.12f, 1200f, 4500f, 2468);

    // One second of turbo whistle: one clean tone with a faint octave and a breath of air -
    // no second, beating tone, which made it a whine rather than a whistle. All tones are
    // whole hertz, so one second loops seamlessly.
    // --- Electric ---

    private float motorLevel;

    private void UpdateElectric(bool powered)
    {
        // Nothing of the diesel.
        foreach (AudioSource diesel in new[] { source, recordedSource, turboSource, exhaustSource, clatterSource, growlSource })
        {
            if (diesel != null && diesel.isPlaying)
                diesel.Stop();
        }
        if (powered && !wasRunning)
            shiftSource.PlayOneShot(powerOnChime, 0.35f);
        wasRunning = powered;
        smoothedRpm = 0f;

        if (!powered)
        {
            motorLevel = 0f;
            if (motorSource.isPlaying)
                motorSource.Stop();
            if (humSource.isPlaying)
                humSource.Stop();
            return;
        }
        if (!motorSource.isPlaying)
            motorSource.Play();
        if (!humSource.isPlaying)
            humSource.Play();

        // The motor turns with the wheels: its tones climb with the speed. Pulling - or braking
        // with the motor as a generator - makes it sing louder.
        float kmh = Mathf.Abs(vehicle.ForwardSpeed) * 3.6f;
        float work = Mathf.Max(vehicle.Accelerator, Mathf.Clamp01(vehicle.BrakeAmount + (vehicle.RetarderEngaged ? 0.5f : 0f)) * 0.6f);
        smoothedLoad = Mathf.Lerp(smoothedLoad, work, 1f - Mathf.Exp(-5f * Time.deltaTime));
        float moving = Mathf.Clamp01(kmh / 6f);
        float target = moving * (0.12f + 0.28f * Mathf.Clamp01(kmh / 60f)) + smoothedLoad * (0.15f + 0.45f * moving);
        motorLevel = Mathf.Lerp(motorLevel, target, 1f - Mathf.Exp(-6f * Time.deltaTime));
        motorSource.pitch = Mathf.Clamp(0.3f + kmh / 75f, 0.3f, 2.2f);
        motorSource.volume = volume * 0.55f * motorLevel;
        humSource.volume = volume * 0.18f;
    }

    // The traction motor and its inverter: a motor tone with a few harmonics (pitched with the
    // speed), the inverter's switching whine an octave and more above, and the air of the
    // cooling fan. 1 s long at whole-hertz frequencies, so it loops seamlessly.
    private static AudioClip BuildElectricMotorLoop()
    {
        int length = SampleRate;
        float[] samples = new float[length];
        var random = new System.Random(8642);
        float[] air = ProceduralAudio.BandNoise(length, 500f, 2200f, random);
        for (int i = 0; i < length; i++)
        {
            float t = (float)i / SampleRate;
            float motor = Mathf.Sin(2f * Mathf.PI * 190f * t)
                          + 0.45f * Mathf.Sin(2f * Mathf.PI * 380f * t + 0.7f)
                          + 0.22f * Mathf.Sin(2f * Mathf.PI * 570f * t + 1.9f);
            float inverter = 0.32f * Mathf.Sin(2f * Mathf.PI * 1330f * t)
                             + 0.12f * Mathf.Sin(2f * Mathf.PI * 2660f * t + 0.4f)
                             * (0.8f + 0.2f * Mathf.Sin(2f * Mathf.PI * 7f * t)); // a slight warble
            samples[i] = motor + inverter + 0.25f * air[i];
        }
        return ProceduralAudio.ToClip("ElectricMotorLoop", samples, 0.7f);
    }

    // Powered and standing: the coolant pumps and the air-con compressor, a low soft hum.
    private static AudioClip BuildElectricHumLoop()
    {
        int length = SampleRate;
        float[] samples = new float[length];
        var random = new System.Random(9753);
        float[] noise = ProceduralAudio.WhiteNoise(length, random);
        ProceduralAudio.CircularLowPass(noise, 900f);
        for (int i = 0; i < length; i++)
        {
            float t = (float)i / SampleRate;
            samples[i] = Mathf.Sin(2f * Mathf.PI * 100f * t) + 0.35f * Mathf.Sin(2f * Mathf.PI * 300f * t) + 0.6f * noise[i];
        }
        return ProceduralAudio.ToClip("ElectricHumLoop", samples, 0.5f);
    }

    // Switched on: two soft rising notes.
    private static AudioClip BuildPowerOnChime()
    {
        int length = Mathf.RoundToInt(0.42f * SampleRate);
        float[] samples = new float[length];
        for (int i = 0; i < length; i++)
        {
            float t = (float)i / SampleRate;
            float first = t < 0.2f ? Mathf.Sin(2f * Mathf.PI * 880f * t) * Mathf.Exp(-t / 0.08f) : 0f;
            float t2 = t - 0.16f;
            float second = t2 > 0f ? Mathf.Sin(2f * Mathf.PI * 1320f * t2) * Mathf.Exp(-t2 / 0.1f) : 0f;
            samples[i] = (first + second) * Mathf.Clamp01(t / 0.004f);
        }
        return ProceduralAudio.ToClip("PowerOnChime", samples, 0.6f);
    }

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
