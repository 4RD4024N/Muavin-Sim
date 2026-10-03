using UnityEngine;

// Light brake squeal, synthesized at startup as one seamless one-second loop: a steady high
// tone (no pitch wobble - a fast one read as a siren's "viuw viuw"), a little stick-slip
// unevenness in its loudness, and pad friction hiss. Kept quiet. Plays while braking with the bus rolling - strongest at low speed, as the
// bus comes to a stop, like real bus brakes; nearly silent when stopped.
public class VehicleBrakeAudio : MonoBehaviour
{
    [SerializeField] private Vehicle vehicle;
    [SerializeField] private float volume = 0.1f;
    // Speed (m/s) where the squeal is fullest; it fades toward standstill and at speed.
    [SerializeField] private float loudestSpeed = 3f;
    [SerializeField, Range(0f, 1f)] private float squealAtSpeed = 0.35f;

    private const int SampleRate = ProceduralAudio.SampleRate;
    private const float MaxVolume = 0.035f; // the scene may carry an older, louder setting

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
        float target = Mathf.Min(volume, MaxVolume) * vehicle.BrakeAmount * nearStop * atSpeed;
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
        // Pitch drops a touch as the wheels slow down (smoothly - no wavering).
        source.pitch = Mathf.Lerp(source.pitch, Mathf.Lerp(0.97f, 1.03f, Mathf.InverseLerp(0f, 12f, speed)), 1f - Mathf.Exp(-2f * Time.deltaTime));
    }

    private AudioClip BuildSquealLoop()
    {
        int length = SampleRate; // one second: every tone below is whole hertz
        float[] samples = new float[length];
        var random = new System.Random(777);
        float[] hiss = ProceduralAudio.BandNoise(length, 2000f, 8000f, random);

        const float toneHz = 2900f, partialHz = 4350f;   // squeal and an inharmonic partial
        const float wobbleHz = 1f, wobbleDepth = 2f;     // barely any pitch movement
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
            float chatter = 0.85f + 0.15f * Mathf.Sin(2f * Mathf.PI * 13f * t + chatterPhase);
            samples[i] = chatter * (0.45f * tone + 0.15f * partial) + 0.45f * hiss[i];
        }

        return ProceduralAudio.ToClip("BrakeSquealLoop", samples, 0.8f);
    }
}
