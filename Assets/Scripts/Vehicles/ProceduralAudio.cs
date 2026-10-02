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
