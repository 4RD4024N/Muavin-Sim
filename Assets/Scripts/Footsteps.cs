using UnityEngine;

// Footsteps for a walking figure (players and passengers), heard on every peer: a step each
// stride while it moves on the ground - measured against what it stands in (the bus it's a
// child of), so riding along isn't walking. A hollow knock on the bus floor, a gritty scuff
// outside. The clips are synthesized once and shared.
public class Footsteps : MonoBehaviour
{
    [SerializeField] private float volume = 0.55f;
    [SerializeField] private float strideLength = 0.75f;

    private static AudioClip[] floorSteps;
    private static AudioClip[] groundSteps;

    private AudioSource source;
    private PlayerController player;
    private Passenger passenger;
    private Transform lastParent;
    private Vector3 lastLocal;
    private float travelled;
    private int next;

    // Set from outside (the player's crouch) - softer, shorter strides.
    public bool Quiet { get; set; }

    public void Configure(float stepVolume) => volume = stepVolume;

    private void Awake()
    {
        // Unity null too: runtime clips held only by static fields are unloaded with the scene
        // (back to the title and into another game).
        if (floorSteps == null || floorSteps[0] == null || groundSteps[0] == null)
        {
            floorSteps = new AudioClip[4];
            groundSteps = new AudioClip[4];
            for (int i = 0; i < 4; i++)
            {
                floorSteps[i] = Step($"StepFloor{i}", 140f + i * 12f, 180f, 1600f, 0.06f, 500 + i);
                groundSteps[i] = Step($"StepGround{i}", 90f + i * 9f, 600f, 5200f, 0.08f, 700 + i);
            }
        }
        source = gameObject.AddComponent<AudioSource>();
        source.playOnAwake = false;
        source.spatialBlend = 1f;
        source.dopplerLevel = 0f;
        source.rolloffMode = AudioRolloffMode.Logarithmic;
        source.minDistance = 1.5f;
        source.maxDistance = 25f;
        player = GetComponent<PlayerController>();
        passenger = GetComponent<Passenger>();
    }

    private void LateUpdate()
    {
        Transform parent = transform.parent;
        Vector3 local = parent != null ? parent.InverseTransformPoint(transform.position) : transform.position;
        if (parent != lastParent)
        {
            // Got on or off: start over.
            lastParent = parent;
            lastLocal = local;
            return;
        }
        Vector3 moved = local - lastLocal;
        lastLocal = local;
        moved.y = 0f;
        float distance = moved.magnitude;
        float speed = distance / Mathf.Max(Time.deltaTime, 0.0001f);

        bool idle = speed < 0.3f || speed > 9f // standing, or carried / teleported
            || (player != null && (player.IsSeated || player.KnockedDown))
            || (passenger != null && passenger.IsSeated);
        if (idle || !Physics.Raycast(transform.position + Vector3.up * 0.3f, Vector3.down, out RaycastHit ground, 0.6f, ~0, QueryTriggerInteraction.Ignore))
        {
            travelled = Mathf.Min(travelled, strideLength * 0.6f); // the first step comes quickly
            return;
        }
        travelled += distance;
        float stride = Quiet ? strideLength * 0.7f : strideLength;
        if (travelled < stride)
            return;
        travelled = 0f;

        bool onBus = ground.collider.GetComponentInParent<Vehicle>() != null;
        AudioClip[] set = onBus ? floorSteps : groundSteps;
        next = (next + 1 + Random.Range(0, set.Length - 1)) % set.Length;
        source.pitch = Random.Range(0.92f, 1.08f) * (speed > 4f ? 1.06f : 1f);
        float loud = volume * (Quiet ? 0.4f : 1f) * Mathf.Lerp(0.75f, 1.15f, Mathf.InverseLerp(1f, 6f, speed));
        source.PlayOneShot(set[next], loud * GameAudio.EffectsVolume);
    }

    // A heel strike: a low thump under a short burst of filtered noise.
    private static AudioClip Step(string name, float thumpHz, float lowHz, float highHz, float decay, int seed)
    {
        const float seconds = 0.16f;
        int length = Mathf.RoundToInt(seconds * ProceduralAudio.SampleRate);
        float[] samples = ProceduralAudio.BandNoise(length, lowHz, highHz, new System.Random(seed));
        for (int i = 0; i < length; i++)
        {
            float t = (float)i / ProceduralAudio.SampleRate;
            float attack = Mathf.Clamp01(t / 0.002f);
            float release = Mathf.Clamp01((seconds - t) / 0.02f);
            float thump = Mathf.Sin(2f * Mathf.PI * thumpHz * t) * Mathf.Exp(-t / 0.035f) * 0.9f;
            // A second, softer contact (the toe) 40 ms after the heel.
            float toe = t > 0.04f ? Mathf.Exp(-(t - 0.04f) / (decay * 0.5f)) * 0.35f : 0f;
            samples[i] = (samples[i] * (Mathf.Exp(-t / decay) + toe) + thump) * attack * release;
        }
        return ProceduralAudio.ToClip(name, samples, 0.7f);
    }
}
