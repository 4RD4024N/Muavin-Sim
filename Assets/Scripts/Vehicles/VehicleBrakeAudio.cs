using UnityEngine;

// Light brake squeal, synthesized at startup as one seamless one-second loop: a high tone
// with a slow wobble (the pad vibrating), stick-slip chatter in its loudness, and pad
// friction hiss. Plays while braking with the bus rolling - strongest at low speed, as the
// bus comes to a stop, like real bus brakes; nearly silent when stopped.
public class VehicleBrakeAudio : MonoBehaviour
{
    [SerializeField] private Vehicle vehicle;
    [SerializeField] private float volume = 0.1f;
    // Speed (m/s) where the squeal is fullest; it fades toward standstill and at speed.
    [SerializeField] private float loudestSpeed = 3f;
    [SerializeField, Range(0f, 1f)] private float squealAtSpeed = 0.35f;

    private const int SampleRate = ProceduralAudio.SampleRate;

    private AudioSource source;
    private float smoothedVolume;

    private void Awake()
    {
        if (vehicle == null)
            vehicle = GetComponentInParent<Vehicle>();
        source = ProceduralAudio.AddLoopSource(gameObject, BuildSquealLoop(), 3f, 60f);
    }

    private void Update()
    {
        if (vehicle == null)
            return;

        float speed = Mathf.Abs(vehicle.ForwardSpeed);
        float nearStop = Mathf.Clamp01(speed / 0.8f);                    // silent once stopped
        float atSpeed = Mathf.Lerp(1f, squealAtSpeed, Mathf.InverseLerp(loudestSpeed, 20f, speed));
        float target = volume * vehicle.BrakeAmount * nearStop * atSpeed;
        smoothedVolume = Mathf.Lerp(smoothedVolume, target, 1f - Mathf.Exp(-10f * Time.deltaTime));

        if (smoothedVolume < 0.002f)
        {
            if (source.isPlaying)
                source.Stop();
            return;
        }
        if (!source.isPlaying)
            source.Play();

        source.volume = smoothedVolume;
        // Pitch drops a touch as the wheels slow down.
        source.pitch = Mathf.Lerp(0.94f, 1.06f, Mathf.InverseLerp(0f, 12f, speed));
    }

    private AudioClip BuildSquealLoop()
    {
        int length = SampleRate; // one second: every tone below is whole hertz
        float[] samples = new float[length];
        var random = new System.Random(777);
        float[] hiss = ProceduralAudio.BandNoise(length, 2000f, 8000f, random);

        const float toneHz = 3150f, partialHz = 4720f;   // squeal and an inharmonic partial
        const float wobbleHz = 5f, wobbleDepth = 35f;    // pad vibration (frequency wobble)
        float chatterPhase = (float)random.NextDouble() * Mathf.PI * 2f;
        float partialPhase = (float)random.NextDouble() * Mathf.PI * 2f;

        for (int i = 0; i < length; i++)
        {
            float t = (float)i / SampleRate;
            // Frequency modulation: phase of f0 + depth*sin(2*pi*fm*t).
            float wobble = -(wobbleDepth / wobbleHz) * Mathf.Cos(2f * Mathf.PI * wobbleHz * t);
            float tone = Mathf.Sin(2f * Mathf.PI * (toneHz * t + wobble));
            float partial = Mathf.Sin(2f * Mathf.PI * (partialHz * t + wobble * 1.5f) + partialPhase);
            // Stick-slip chatter: uneven loudness at 13 Hz, swelling at 3 Hz.
            float chatter = 0.65f + 0.35f * Mathf.Sin(2f * Mathf.PI * 13f * t + chatterPhase) * Mathf.Sin(2f * Mathf.PI * 3f * t);
            samples[i] = chatter * (0.7f * tone + 0.25f * partial) + 0.3f * hiss[i];
        }

        return ProceduralAudio.ToClip("BrakeSquealLoop", samples, 0.8f);
    }
}
