using UnityEngine;

// Helpers for the vehicle's synthesized sound loops. Loops stay seamless as long as every
// tone is a whole multiple of 1/loopLength and noise goes through CircularLowPass.
public static class ProceduralAudio
{
    public const int SampleRate = 44100;

    public static float[] WhiteNoise(int length, System.Random random)
    {
        float[] noise = new float[length];
        for (int i = 0; i < length; i++)
            noise[i] = (float)(random.NextDouble() * 2.0 - 1.0);
        return noise;
    }

    // One-pole low-pass run twice around the loop, keeping the second lap, so the output is
    // periodic (no jump where the loop wraps).
    public static void CircularLowPass(float[] data, float cutoffHz)
    {
        float alpha = 1f - Mathf.Exp(-2f * Mathf.PI * cutoffHz / SampleRate);
        float state = 0f;
        float[] output = new float[data.Length];
        for (int lap = 0; lap < 2; lap++)
        {
            for (int i = 0; i < data.Length; i++)
            {
                state += alpha * (data[i] - state);
                output[i] = state;
            }
        }
        System.Array.Copy(output, data, data.Length);
    }

    // First-order high-pass (the input minus its circular low-pass), loop-safe.
    public static void CircularHighPass(float[] data, float cutoffHz)
    {
        float[] low = (float[])data.Clone();
        CircularLowPass(low, cutoffHz);
        for (int i = 0; i < data.Length; i++)
            data[i] -= low[i];
    }

    // Noise between lowHz and highHz (circular, so still loop-safe).
    public static float[] BandNoise(int length, float lowHz, float highHz, System.Random random)
    {
        float[] noise = WhiteNoise(length, random);
        float[] low = (float[])noise.Clone();
        CircularLowPass(low, lowHz);
        for (int i = 0; i < length; i++)
            noise[i] -= low[i];
        CircularLowPass(noise, highHz);
        return noise;
    }

    // A burst of compressed air (gear shifter, door valves): bright noise with a quick attack
    // and an exponential tail, faded to silence at the very end.
    public static AudioClip AirHiss(string name, float seconds, float decaySeconds, float lowHz, float highHz, int seed)
    {
        int length = Mathf.RoundToInt(seconds * SampleRate);
        float[] samples = BandNoise(length, lowHz, highHz, new System.Random(seed));
        for (int i = 0; i < length; i++)
        {
            float t = (float)i / SampleRate;
            float attack = Mathf.Clamp01(t / 0.01f);
            float release = Mathf.Clamp01((seconds - t) / 0.05f);
            samples[i] *= attack * Mathf.Exp(-t / decaySeconds) * release;
        }
        return ToClip(name, samples, 0.9f);
    }

    // A hose's jet, held on: water hissing out of the nozzle with a low splashing rush under it,
    // its strength wavering a little. Made to loop with no seam: the noise is filtered round the
    // clip (CircularLowPass/HighPass wrap its ends into each other) and the wavering is a sum of
    // slow waves that each fit the clip's length a whole number of times - no fade, no pulse.
    public static AudioClip HoseLoop(string name, float seconds, int seed)
    {
        int length = Mathf.RoundToInt(seconds * SampleRate);
        var random = new System.Random(seed);
        float[] hiss = BandNoise(length, 1200f, 9000f, random);
        float[] rush = BandNoise(length, 120f, 900f, random);
        float[] phases = { (float)random.NextDouble() * 6.283f, (float)random.NextDouble() * 6.283f, (float)random.NextDouble() * 6.283f };
        for (int i = 0; i < length; i++)
        {
            float u = (float)i / length * 2f * Mathf.PI; // once round the clip
            float waver = 1f + 0.07f * Mathf.Sin(u * 3f + phases[0]) + 0.05f * Mathf.Sin(u * 7f + phases[1]) + 0.03f * Mathf.Sin(u * 17f + phases[2]);
            float splash = 0.6f + 0.4f * (0.5f + 0.5f * Mathf.Sin(u * 11f + phases[1]));
            hiss[i] = (hiss[i] * 0.8f + rush[i] * 0.55f * splash) * waver;
        }
        return ToClip(name, hiss, 0.8f);
    }

    // A latch letting go and a panel shifting (luggage bay doors, the engine cover): a dull
    // knock - a low thump under a short burst of low-mid noise - no air in it.
    public static AudioClip Clunk(string name, float seconds, int seed)
    {
        int length = Mathf.RoundToInt(seconds * SampleRate);
        float[] samples = BandNoise(length, 90f, 1100f, new System.Random(seed));
        for (int i = 0; i < length; i++)
        {
            float t = (float)i / SampleRate;
            float attack = Mathf.Clamp01(t / 0.003f);
            float release = Mathf.Clamp01((seconds - t) / 0.03f);
            float thump = Mathf.Sin(2f * Mathf.PI * 72f * t) * Mathf.Exp(-t / 0.09f) * 1.4f;
            samples[i] = (samples[i] * Mathf.Exp(-t / 0.045f) + thump) * attack * release;
        }
        return ToClip(name, samples, 0.8f);
    }

    // --- The tire's loops (TireSoundMixer) ---
    //
    // Matched to recordings of real tires squealing and drifting (measured: their spectrum, the
    // pitch's wander, the loudness' flutter): a tire's squeal is a noisy tone, not a hiss - nearly
    // all of it between 600 and 1500 Hz (above 2.5 kHz there's next to nothing), one strong howl
    // (730-1120 Hz) with a weak octave over it, its pitch wandering ±5% slowly and jittering
    // quickly, its loudness fluttering deeply (by about half) at 3-8 Hz and faster as the tread
    // grabs and lets go; a drift two of them at once, two tires a fifth or so apart. Each loop is
    // 2 s and seamless: every steady rate a whole number of cycles over it, everything random
    // filtered round it.
    private const float TireLoopSeconds = 2f;

    private static float Whole(float hz) => Mathf.Round(hz * TireLoopSeconds) / TireLoopSeconds;

    // Noise between lowHz and highHz with steep sides (each edge three filters deep, 18 dB an
    // octave): the narrow band a tire's howl spreads over. Loop-safe.
    public static float[] NarrowNoise(int length, float lowHz, float highHz, System.Random random)
    {
        float[] noise = WhiteNoise(length, random);
        for (int i = 0; i < 3; i++)
            CircularHighPass(noise, lowHz);
        for (int i = 0; i < 3; i++)
            CircularLowPass(noise, highHz);
        return Normalized(noise);
    }

    // A smooth random wander (white noise low-passed twice at 'hz'), standard deviation 1. Loop-safe.
    public static float[] Wander(int length, float hz, System.Random random)
    {
        float[] wander = WhiteNoise(length, random);
        CircularLowPass(wander, hz);
        CircularLowPass(wander, hz);
        return Normalized(wander);
    }

    private static float[] Normalized(float[] data)
    {
        double sum = 0.0;
        foreach (float value in data)
            sum += value * value;
        float scale = 1f / Mathf.Max(1e-9f, Mathf.Sqrt((float)(sum / data.Length)));
        for (int i = 0; i < data.Length; i++)
            data[i] *= scale;
        return data;
    }

    // The squeal: a howl at 1 kHz and a second tire's at 1.22 kHz under it, each wandering on its
    // own, a weak octave, a little noise in the howl's band, fluttering.
    public static AudioClip TireSqueal(string name, int seed)
    {
        int length = Mathf.RoundToInt(TireLoopSeconds * SampleRate);
        var random = new System.Random(seed);
        float[] jitter = Wander(length, 6f, random), jitter2 = Wander(length, 6f, random);
        float[] hiss = NarrowNoise(length, 700f, 1400f, random);
        float[] flutter = Wander(length, 22f, random);
        float tone = Whole(1000f), second = Whole(1220f), slow = Whole(0.5f), beat = Whole(6.5f);
        float[] samples = new float[length];
        for (int i = 0; i < length; i++)
        {
            float t = (float)i / SampleRate;
            float a = 2f * Mathf.PI * tone * t + 2.2f * jitter[i] + 50f / slow * Mathf.Sin(2f * Mathf.PI * slow * t);
            float b = 2f * Mathf.PI * second * t + 2.2f * jitter2[i] - 40f / slow * Mathf.Sin(2f * Mathf.PI * slow * t + 2f);
            float howl = Mathf.Sin(a) + 0.12f * Mathf.Sin(2f * a + 0.7f) + 0.04f * Mathf.Sin(3f * a + 1.3f)
                         + 0.45f * (Mathf.Sin(b) + 0.1f * Mathf.Sin(2f * b));
            float grip = Mathf.Clamp(0.5f + 0.28f * flutter[i] + 0.22f * Mathf.Sin(2f * Mathf.PI * beat * t), 0.08f, 1.4f);
            samples[i] = (howl * 0.8f + hiss[i] * 0.16f) * grip;
        }
        return ToClip(name, Thicker(samples, 1.7f), 0.95f);
    }

    // Sliding outright (locked up, a big drift): a lower howl at 730 Hz with a stronger octave,
    // more of its band's noise, chattering deeper and faster.
    public static AudioClip TireSkid(string name, int seed)
    {
        int length = Mathf.RoundToInt(TireLoopSeconds * SampleRate);
        var random = new System.Random(seed);
        float[] jitter = Wander(length, 8f, random);
        float[] roar = NarrowNoise(length, 480f, 1100f, random);
        float[] flutter = Wander(length, 28f, random);
        float tone = Whole(730f), slow = Whole(1f), beat = Whole(5.5f), chatter = Whole(20.5f);
        float[] samples = new float[length];
        for (int i = 0; i < length; i++)
        {
            float t = (float)i / SampleRate;
            float a = 2f * Mathf.PI * tone * t + 3f * jitter[i] + 35f / slow * Mathf.Sin(2f * Mathf.PI * slow * t);
            float howl = Mathf.Sin(a) + 0.25f * Mathf.Sin(2f * a + 0.3f) + 0.08f * Mathf.Sin(3f * a + 0.9f);
            float grip = Mathf.Clamp(0.45f + 0.3f * flutter[i]
                + 0.25f * Mathf.Sin(2f * Mathf.PI * beat * t) * (0.6f + 0.4f * Mathf.Sin(2f * Mathf.PI * chatter * t)), 0.05f, 1.5f);
            samples[i] = (howl * 0.75f + roar[i] * 0.24f) * grip;
        }
        return ToClip(name, Thicker(samples, 1.8f), 0.95f);
    }

    // At the edge of the grip: no howl yet - a grainy rush in the same band, a faint whine in it,
    // breathing.
    public static AudioClip TireScrub(string name, int seed)
    {
        int length = Mathf.RoundToInt(TireLoopSeconds * SampleRate);
        var random = new System.Random(seed);
        float[] grain = NarrowNoise(length, 420f, 1300f, random);
        float[] jitter = Wander(length, 5f, random);
        float[] swell = Wander(length, 10f, random);
        float tone = Whole(880f), breath = Whole(3.5f);
        float[] samples = new float[length];
        for (int i = 0; i < length; i++)
        {
            float t = (float)i / SampleRate;
            float whine = Mathf.Sin(2f * Mathf.PI * tone * t + 5f * jitter[i]);
            float level = Mathf.Clamp(0.7f + 0.2f * swell[i] + 0.1f * Mathf.Sin(2f * Mathf.PI * breath * t), 0.2f, 1.4f);
            samples[i] = (grain[i] * 0.8f + whine * 0.35f) * level;
        }
        return ToClip(name, Thicker(samples, 1.5f), 0.95f);
    }

    // A tire's chirp as it lets go all at once (pulling away hard, a shift under power, a quick
    // flick): a short yelp of the squeal's howl, sliding down in pitch, over a scrape.
    public static AudioClip TireChirp(string name, int seed)
    {
        var random = new System.Random(seed);
        float seconds = 0.2f;
        int length = Mathf.RoundToInt(seconds * SampleRate);
        float[] scrape = NarrowNoise(length, 650f, 1500f, random);
        float[] samples = new float[length];
        double phase = 0.0;
        for (int i = 0; i < length; i++)
        {
            float t = (float)i / SampleRate;
            float hz = Mathf.Lerp(1180f, 920f, t / seconds);
            phase += 2.0 * System.Math.PI * hz / SampleRate;
            float envelope = Mathf.Clamp01(t / 0.004f) * Mathf.Exp(-t / 0.06f) * Mathf.Clamp01((seconds - t) / 0.02f);
            samples[i] = (Mathf.Sin((float)phase) + 0.15f * Mathf.Sin(2f * (float)phase) + scrape[i] * 0.25f) * envelope;
        }
        return ToClip(name, Thicker(samples, 1.6f), 0.95f);
    }

    // Soft clipping (tanh) toward the peak: the loudness' deep flutter keeps its shape but the
    // whole sits louder for the same peak - a tire's scream is dense, not spiky.
    private static float[] Thicker(float[] samples, float drive)
    {
        float peak = 1e-6f;
        foreach (float value in samples)
            peak = Mathf.Max(peak, Mathf.Abs(value));
        for (int i = 0; i < samples.Length; i++)
            samples[i] = (float)System.Math.Tanh(drive * samples[i] / peak);
        return samples;
    }

    // --- A car's exhaust popping (CarExhaustPops) ---

    // One bang out of the tailpipe (unburnt fuel going off in the hot exhaust - the deep "pat" of
    // an anti-lag or a 2-step): a heavy thump dropping in pitch as the pressure wave leaves, a
    // punch in the low mids, only a short edge of crack on its front, the pipe ringing a moment -
    // soft-clipped hard, so it's dense and loud, a boom rather than a click.
    public static AudioClip ExhaustPop(string name, int seed)
    {
        var random = new System.Random(seed);
        float seconds = 0.2f;
        int length = Mathf.RoundToInt(seconds * SampleRate);
        float[] crack = WhiteNoise(length, random);
        CircularHighPass(crack, 1100f);
        CircularLowPass(crack, 8000f);
        Normalized(crack);
        float[] punch = NarrowNoise(length, 280f, 1300f, random);
        float from = 105f + (float)random.NextDouble() * 35f, to = 42f + (float)random.NextDouble() * 10f;
        float ring = 380f + (float)random.NextDouble() * 160f; // the pipe's own note
        float[] samples = new float[length];
        double phase = 0.0;
        for (int i = 0; i < length; i++)
        {
            float t = (float)i / SampleRate;
            float hz = Mathf.Lerp(to, from, Mathf.Exp(-t / 0.02f));
            phase += 2.0 * System.Math.PI * hz / SampleRate;
            float attack = Mathf.Clamp01(t / 0.0003f);
            float bite = crack[i] * Mathf.Exp(-t / 0.004f) * 2f;
            float body = punch[i] * Mathf.Exp(-t / 0.02f) * 2.2f;
            float thump = Mathf.Sin((float)phase) * Mathf.Exp(-t / 0.035f) * 1.1f;
            float pipe = Mathf.Sin(2f * Mathf.PI * ring * t) * Mathf.Exp(-t / 0.03f) * 0.25f;
            float release = Mathf.Clamp01((seconds - t) / 0.015f);
            samples[i] = (bite + body + thump + pipe) * attack * release;
        }
        return ToClip(name, Thicker(samples, 2.4f), 0.97f);
    }

    // A burble off the throttle: a few deep, uneven pops (2-4 over ~0.35 s), dying away.
    public static AudioClip ExhaustCrackle(string name, int seed)
    {
        var random = new System.Random(seed);
        float seconds = 0.42f;
        int length = Mathf.RoundToInt(seconds * SampleRate);
        float[] grit = WhiteNoise(length, random);
        CircularHighPass(grit, 900f);
        CircularLowPass(grit, 7000f);
        float[] samples = new float[length];
        int count = 2 + random.Next(3);
        float at = 0.005f;
        for (int k = 0; k < count && at < seconds - 0.05f; k++)
        {
            float size = (0.35f + 0.65f * (float)random.NextDouble()) * Mathf.Exp(-at / 0.25f);
            float decay = 0.002f + 0.004f * (float)random.NextDouble();
            float hz = 55f + 45f * (float)random.NextDouble();
            int start = Mathf.RoundToInt(at * SampleRate);
            for (int i = start; i < length; i++)
            {
                float t = (float)(i - start) / SampleRate;
                if (t > 0.1f)
                    break;
                float thump = Mathf.Sin(2f * Mathf.PI * hz * t) * Mathf.Exp(-t / 0.025f) * 0.8f;
                samples[i] += (grit[i] * Mathf.Exp(-t / decay) * 2.4f + thump) * size * Mathf.Clamp01(t / 0.0003f);
            }
            at += 0.06f + 0.09f * (float)random.NextDouble();
        }
        for (int i = 0; i < length; i++)
            samples[i] *= Mathf.Clamp01((seconds - (float)i / SampleRate) / 0.02f);
        return ToClip(name, Thicker(samples, 1.9f), 0.95f);
    }

    // --- A car's petrol engine (VehicleEngineAudio, for the cars) ---

    // What makes one engine sound like itself: how many cylinders and when they fire in the
    // four-stroke cycle (a fraction of it each), how hard each one's pulse lands (a cross-plane
    // V8's two banks breathing unevenly is its burble; an inline five's odd count its warble),
    // the ring of each pulse at CarEngineRpm, how much raspy noise rides on it, the engine
    // orders (crank multiples) humming underneath, and how hard it's all driven (buzz).
    public class CarEngineLayout
    {
        public int Cylinders;
        public float[] Offsets;        // fraction of the cycle each cylinder fires at
        public float[] Strength;       // per cylinder
        public float PulseHz, PulseDecay;  // the engine side's ring per firing (s)
        public float RaspHz, Rasp;     // noise per firing: its top, its level
        public float[] Orders, OrderGains;
        public float Drive;            // tanh drive: higher, buzzier
        public float BoomHz, BoomDecay, ExhaustNoiseHz; // the tailpipe side

        static float[] Even(int n) { var o = new float[n]; for (int i = 0; i < n; i++) o[i] = (float)i / n; return o; }

        // A hot hatch's turbo four: busy, even and raspy - a high buzz.
        public static readonly CarEngineLayout InlineFour = new CarEngineLayout
        {
            Cylinders = 4, Offsets = Even(4), Strength = new[] { 1f, 0.96f, 1.03f, 0.98f },
            PulseHz = 460f, PulseDecay = 0.0035f, RaspHz = 5200f, Rasp = 0.75f,
            Orders = new[] { 1f, 2f, 4f, 6f }, OrderGains = new[] { 0.03f, 0.26f, 0.12f, 0.07f },
            Drive = 2.4f, BoomHz = 150f, BoomDecay = 0.016f, ExhaustNoiseHz = 1400f,
        };

        // A rally car's turbo five: the odd count fires every 144°, the cylinders a little
        // uneven - the warble over a gruff note between a four's and a six's.
        public static readonly CarEngineLayout InlineFive = new CarEngineLayout
        {
            Cylinders = 5, Offsets = Even(5), Strength = new[] { 1.1f, 0.88f, 1.02f, 1.14f, 0.86f },
            PulseHz = 320f, PulseDecay = 0.0055f, RaspHz = 3800f, Rasp = 0.5f,
            Orders = new[] { 0.5f, 1.5f, 2.5f, 5f, 7.5f }, OrderGains = new[] { 0.07f, 0.06f, 0.24f, 0.1f, 0.04f },
            Drive = 1.8f, BoomHz = 108f, BoomDecay = 0.024f, ExhaustNoiseHz = 1000f,
        };

        // A grand tourer's cross-plane V8: firings evenly round the crank, but each bank's
        // exhaust gets them unevenly (left-right-left-left-right-left-right-right) - the deep,
        // lumpy burble.
        public static readonly CarEngineLayout CrossPlaneV8 = new CarEngineLayout
        {
            Cylinders = 8,
            Offsets = new[] { 0f, 0.127f, 0.25f, 0.372f, 0.5f, 0.627f, 0.75f, 0.872f },
            Strength = new[] { 1.2f, 0.8f, 1.2f, 1.2f, 0.8f, 1.2f, 0.8f, 0.8f },
            PulseHz = 230f, PulseDecay = 0.007f, RaspHz = 2600f, Rasp = 0.35f,
            Orders = new[] { 0.5f, 1f, 2f, 4f, 8f }, OrderGains = new[] { 0.06f, 0.1f, 0.14f, 0.2f, 0.06f },
            Drive = 1.4f, BoomHz = 68f, BoomDecay = 0.036f, ExhaustNoiseHz = 700f,
        };
    }

    public const float CarEngineRpm = 3000f;   // the loops are "recorded" at this
    private const float CarEngineLoopSeconds = 2f; // 50 whole four-stroke cycles at 3000 rpm

    // One engine loop: the engine side (exhaust = false: the ring and rasp of each firing, the
    // orders) or the tailpipe side (exhaust = true: a low boom and a puff of air per firing).
    // Every part repeats within the loop: the cycles fit it whole, pulses wrap round the end,
    // noise is filtered circularly, the orders are whole multiples of 1/loop.
    public static AudioClip CarEngine(string name, CarEngineLayout engine, bool exhaust, int seed)
    {
        int length = Mathf.RoundToInt(CarEngineLoopSeconds * SampleRate);
        float[] samples = new float[length];
        var random = new System.Random(seed);
        float crankHz = CarEngineRpm / 60f;
        int cycles = Mathf.RoundToInt(crankHz / 2f * CarEngineLoopSeconds);
        float cycleSamples = (float)length / cycles;

        float[] rasp = WhiteNoise(length, random);
        CircularLowPass(rasp, exhaust ? engine.ExhaustNoiseHz : engine.RaspHz);
        CircularLowPass(rasp, exhaust ? engine.ExhaustNoiseHz : engine.RaspHz);
        CircularHighPass(rasp, exhaust ? 60f : 300f);
        Normalized(rasp);

        float decay = exhaust ? engine.BoomDecay : engine.PulseDecay;
        int pulseLength = Mathf.RoundToInt(decay * 7f * SampleRate);
        for (int c = 0; c < cycles; c++)
        {
            for (int k = 0; k < engine.Cylinders; k++)
            {
                float strength = engine.Strength[k] * (0.93f + 0.14f * (float)random.NextDouble());
                int start = Mathf.RoundToInt((c + engine.Offsets[k] + 0.5f / engine.Cylinders) * cycleSamples
                                             + (float)(random.NextDouble() - 0.5) * 8f);
                float hz = (exhaust ? engine.BoomHz : engine.PulseHz) * (0.94f + 0.12f * (float)random.NextDouble());
                for (int i = 0; i < pulseLength; i++)
                {
                    float t = (float)i / SampleRate;
                    float attack = Mathf.Clamp01(t / 0.0008f);
                    float ring = Mathf.Sin(2f * Mathf.PI * hz * t) * Mathf.Exp(-t / decay);
                    int index = ((start + i) % length + length) % length;
                    float puff = rasp[index] * Mathf.Exp(-t / (decay * (exhaust ? 0.6f : 0.8f)));
                    samples[index] += strength * attack * (ring + (exhaust ? 0.45f : engine.Rasp) * puff);
                }
            }
        }

        // The orders under it (the exhaust side only the low ones, deeper).
        for (int o = 0; o < engine.Orders.Length; o++)
        {
            if (exhaust && engine.Orders[o] > 4f)
                continue;
            float hz = Mathf.Round(crankHz * engine.Orders[o] * CarEngineLoopSeconds) / CarEngineLoopSeconds;
            float phase = (float)random.NextDouble() * Mathf.PI * 2f;
            float gain = engine.OrderGains[o] * (exhaust ? 1.4f : 1f);
            for (int i = 0; i < length; i++)
                samples[i] += gain * Mathf.Sin(2f * Mathf.PI * hz * i / SampleRate + phase);
        }

        CircularHighPass(samples, exhaust ? 30f : 40f);
        return ToClip(name, Thicker(samples, exhaust ? 1.3f : engine.Drive), 0.9f);
    }

    public static AudioClip ToClip(string name, float[] samples, float peakLevel)
    {
        float mean = 0f;
        foreach (float s in samples)
            mean += s;
        mean /= samples.Length;
        float peak = 0.0001f;
        for (int i = 0; i < samples.Length; i++)
        {
            samples[i] -= mean;
            peak = Mathf.Max(peak, Mathf.Abs(samples[i]));
        }
        for (int i = 0; i < samples.Length; i++)
            samples[i] *= peakLevel / peak;

        AudioClip clip = AudioClip.Create(name, samples.Length, 1, SampleRate, false);
        clip.SetData(samples, 0);
        return clip;
    }

    public static AudioSource AddLoopSource(GameObject host, AudioClip clip, float minDistance, float maxDistance)
    {
        AudioSource source = host.GetComponent<AudioSource>();
        if (source == null)
            source = host.AddComponent<AudioSource>();
        source.clip = clip;
        source.loop = true;
        source.playOnAwake = false;
        source.spatialBlend = 1f;
        source.dopplerLevel = 0f; // network-replicated motion would make it warble
        source.rolloffMode = AudioRolloffMode.Logarithmic;
        source.minDistance = minDistance;
        source.maxDistance = maxDistance;
        source.volume = 0f;
        return source;
    }
}
