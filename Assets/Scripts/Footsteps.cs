using UnityEngine;

// Footsteps for a walking figure (players and passengers), heard on every peer: a step each
// stride while it moves on the ground - measured against what it stands in (the bus it's a
// child of), so riding along isn't walking. A hollow knock on the bus floor, a gritty scuff
// outside. The clips are synthesized once and shared.
public class Footsteps : MonoBehaviour
{
    [SerializeField] private float volume = 0.4f;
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
            floorSteps = new AudioClip[8];
            groundSteps = new AudioClip[8];
            for (int i = 0; i < 8; i++)
            {
                floorSteps[i] = Step($"StepFloor{i}", false, 500 + i);
                groundSteps[i] = Step($"StepGround{i}", true, 700 + i);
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

    // A shoe coming down: the heel (a dull, toneless knock - low-passed noise, not a sine, which
    // rings like a drum - with a faint click on top), then the sole rolling onto the toe a few
    // tens of milliseconds later, softer. Outside the step also crunches: a scatter of tiny
    // bright grains (grit on the asphalt). Each variant has its own timings and colour so the
    // walk doesn't sound like one sample on repeat.
    private static AudioClip Step(string name, bool outside, int seed)
    {
        var random = new System.Random(seed);
        float Range(float min, float max) => min + (float)random.NextDouble() * (max - min);
        const float seconds = 0.15f;
        int rate = ProceduralAudio.SampleRate;
        int length = Mathf.RoundToInt(seconds * rate);

        float bodyHz = outside ? Range(420f, 560f) : Range(230f, 300f);   // the knock's darkness
        float bodyDecay = outside ? Range(0.012f, 0.016f) : Range(0.018f, 0.024f);
        float toeAt = Range(0.045f, 0.07f);
        float toeLevel = Range(0.35f, 0.55f);
        float clickLevel = outside ? 0.22f : 0.12f;

        float[] body = ProceduralAudio.WhiteNoise(length, random);
        LowPass(body, bodyHz);
        LowPass(body, bodyHz);
        float[] click = ProceduralAudio.WhiteNoise(length, random);
        HighPass(click, 2500f);
        float[] grit = new float[length];
        if (outside)
        {
            // Sparse grains, thinning out over the step, each a tiny bright tick.
            for (int i = 0; i < length; i++)
            {
                float t = (float)i / rate;
                if (random.NextDouble() < 0.006 * Mathf.Exp(-t / 0.05f))
                    grit[i] = Range(-1f, 1f);
            }
            HighPass(grit, 1800f);
            LowPass(grit, 6500f);
        }

        float[] samples = new float[length];
        for (int i = 0; i < length; i++)
        {
            float t = (float)i / rate;
            float heel = Contact(t, 0f, bodyDecay);
            float toe = Contact(t, toeAt, bodyDecay * 0.8f) * toeLevel;
            float knock = body[i] * (heel + toe);
            float tick = click[i] * (Contact(t, 0f, 0.003f) + Contact(t, toeAt, 0.0025f) * toeLevel) * clickLevel;
            float crunch = grit[i] * 3.5f * Mathf.Clamp01(t / 0.004f);
            float release = Mathf.Clamp01((seconds - t) / 0.015f);
            samples[i] = (knock + tick + crunch) * release;
        }
        return ProceduralAudio.ToClip(name, samples, 0.6f);
    }

    // An impact starting at 'start': a 1.5 ms rise, then an exponential fall.
    private static float Contact(float t, float start, float decay)
    {
        float since = t - start;
        if (since < 0f)
            return 0f;
        return Mathf.Clamp01(since / 0.0015f) * Mathf.Exp(-since / decay);
    }

    // One-pole filters run once forward (a one-shot, unlike the loops' circular ones, so the
    // tail never wraps round into the attack).
    private static void LowPass(float[] data, float cutoffHz)
    {
        float alpha = 1f - Mathf.Exp(-2f * Mathf.PI * cutoffHz / ProceduralAudio.SampleRate);
        float state = 0f;
        for (int i = 0; i < data.Length; i++)
        {
            state += alpha * (data[i] - state);
            data[i] = state;
        }
    }

    private static void HighPass(float[] data, float cutoffHz)
    {
        float[] low = (float[])data.Clone();
        LowPass(low, cutoffHz);
        for (int i = 0; i < data.Length; i++)
            data[i] -= low[i];
    }
}
