using UnityEngine;

// Chops an AudioSource's output at a set rate - used on the turbo whistle so it pulses with
// the engine's firings (exhaust pulses drive the turbine), like in real recordings where the
// whistle carries sidebands at the firing frequency. Runs on the audio thread.
[RequireComponent(typeof(AudioSource))]
public class AudioPulseModulator : MonoBehaviour
{
    // Set from the main thread; read by OnAudioFilterRead.
    private volatile float frequencyHz;
    private volatile float depth;

    private double phase;
    private int sampleRate;

    public void Set(float frequency, float modulationDepth)
    {
        frequencyHz = frequency;
        depth = Mathf.Clamp01(modulationDepth);
    }

    private void Awake() => sampleRate = AudioSettings.outputSampleRate;

    private void OnAudioFilterRead(float[] data, int channels)
    {
        float d = depth;
        double step = 2.0 * System.Math.PI * frequencyHz / Mathf.Max(1, sampleRate);
        for (int i = 0; i < data.Length; i += channels)
        {
            float gain = 1f - d * 0.5f * (1f + (float)System.Math.Sin(phase));
            for (int c = 0; c < channels; c++)
                data[i + c] *= gain;
            phase += step;
            if (phase > 2.0 * System.Math.PI)
                phase -= 2.0 * System.Math.PI;
        }
    }
}
