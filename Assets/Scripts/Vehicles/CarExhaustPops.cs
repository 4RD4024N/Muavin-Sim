using UnityEngine;

// A car's exhaust popping and burbling (not a bus's - BusExhaust adds it to cars only): fuel
// lighting in the hot pipe when the throttle shuts at high revs. Out of the model's Point_Exhaust,
// heard by everyone (from the synced gear, throttle and rpm):
//   a gear up at high revs on the throttle - a bang or two as the ignition cuts for the shift;
//   the throttle snapped shut high in the revs - a ragged burble of crackles, longer the higher
//     it was revving, now and then a bang in it;
//   coasting down off the throttle with the revs still up, or a gear down - a crackle now and then;
//   standing on full throttle (held on the handbrake or the brake, or in neutral) - the 2-step:
//     the limiter cutting the sparks and the fuel going off in the pipe, a deep bang 4-7 times a
//     second, now and then two together (and a short run of them pulling away on full throttle);
//   on the limiter on the move, foot down - a bang now and then as it cuts in.
// Loud and deep ("pat... pat"), not a patter. The rally car pops most, the coupe less, the hatch least. Sounds
// made once (ProceduralAudio).
public class CarExhaustPops : MonoBehaviour
{
    private static AudioClip[] pops, crackles;
    private Vehicle vehicle;
    private AudioSource voice;
    private float character; // how much it pops: 0.4 hatch .. 1 rally

    private int lastGear;
    private float lastAccelerator, peakAccelerator;
    private float burbleUntil, burbleLength, nextCrackle, nextPopAt = -1f;
    private int popsQueued;
    private float nextBang; // the 2-step's / the limiter's next one
    private const float Loud = 1.6f; // the bangs over everything else's level (PlayOneShot's scale may pass 1)

    private void Start()
    {
        vehicle = GetComponent<Vehicle>();
        Transform outlet = null;
        foreach (Transform t in GetComponentsInChildren<Transform>(true))
        {
            if (t.name == "Point_Exhaust")
                outlet = t;
        }
        if (vehicle == null || !vehicle.IsCar)
        {
            enabled = false;
            return;
        }
        if (pops == null || pops[0] == null) // Unity null too: runtime clips go with the scene
        {
            pops = new AudioClip[4];
            for (int i = 0; i < pops.Length; i++)
                pops[i] = ProceduralAudio.ExhaustPop("ExhaustPop" + i, 3100 + i);
            crackles = new AudioClip[5];
            for (int i = 0; i < crackles.Length; i++)
                crackles[i] = ProceduralAudio.ExhaustCrackle("ExhaustCrackle" + i, 3200 + i);
        }
        GameObject host = new GameObject("ExhaustPops");
        host.transform.SetParent(outlet != null ? outlet : transform, false);
        voice = host.AddComponent<AudioSource>();
        voice.playOnAwake = false;
        voice.spatialBlend = 1f;
        voice.rolloffMode = AudioRolloffMode.Logarithmic;
        voice.minDistance = 8f;
        voice.maxDistance = 250f;
        voice.dopplerLevel = 0.3f;
        character = vehicle.BodyModel == "Car_Rally" ? 1f : vehicle.BodyModel == "Car_Coupe" ? 0.75f : 0.45f;
        lastGear = vehicle.Gear;
    }

    private void Update()
    {
        float now = Time.time;
        bool running = vehicle.EngineRunning;
        int gear = vehicle.Gear;
        float accelerator = vehicle.Accelerator;
        float rpm = vehicle.EngineRpm;
        float revs = Mathf.InverseLerp(vehicle.IdleRpm, vehicle.RedlineRpm, rpm); // 0 idle .. 1 redline
        bool moving = Mathf.Abs(vehicle.ForwardSpeed) > 3f;
        peakAccelerator = accelerator > 0.05f ? Mathf.Max(peakAccelerator * 0.98f, accelerator) : peakAccelerator;

        if (running && gear > 0)
        {
            // Up a gear at high revs, foot down: the ignition cut's bang (or two).
            if (gear > lastGear && lastGear > 0 && revs > 0.55f && lastAccelerator > 0.6f)
            {
                popsQueued = Random.value < 0.35f + 0.3f * character ? 2 : 1;
                nextPopAt = now + Random.Range(0.02f, 0.06f);
            }
            // Down a gear off the throttle (the revs jump): a crackle.
            else if (gear < lastGear && accelerator < 0.05f && revs > 0.35f && Random.value < 0.3f + 0.4f * character)
                Pop(0.6f);

            // The throttle snapped shut high in the revs: a burble, longer the higher.
            if (lastAccelerator > 0.45f && accelerator < 0.05f && peakAccelerator > 0.5f && revs > 0.42f)
            {
                burbleLength = Mathf.Lerp(0.35f, 1.3f, Mathf.InverseLerp(0.42f, 0.95f, revs)) * Mathf.Lerp(0.7f, 1.2f, character);
                burbleUntil = now + burbleLength;
                nextCrackle = now + Random.Range(0.03f, 0.08f);
                peakAccelerator = 0f;
            }
        }
        else
            burbleUntil = 0f;

        // The 2-step: standing (or only just moving off) on full throttle. The limiter on the move.
        bool launch = running && gear >= 0 && accelerator > 0.85f && Mathf.Abs(vehicle.ForwardSpeed) < 1.5f;
        bool limiter = running && gear > 0 && accelerator > 0.85f && revs > 0.96f;
        if ((launch || limiter) && now >= nextBang)
        {
            Pop(Random.Range(0.85f, 1.15f));
            if (Random.value < 0.08f + 0.1f * character)
            {
                popsQueued = Mathf.Max(popsQueued, 1); // a double
                nextPopAt = now + Random.Range(0.02f, 0.035f);
            }
            nextBang = now + (launch ? Random.Range(0.14f, 0.26f) : Random.Range(0.2f, 0.4f)) / Mathf.Lerp(0.85f, 1.15f, character);
        }

        if (nextPopAt > 0f && now >= nextPopAt && popsQueued > 0)
        {
            Pop(0.85f);
            popsQueued--;
            nextPopAt = popsQueued > 0 ? now + Random.Range(0.07f, 0.13f) : -1f;
        }

        if (now < burbleUntil && accelerator < 0.05f)
        {
            if (now >= nextCrackle)
            {
                float left = (burbleUntil - now) / Mathf.Max(0.1f, burbleLength); // dying away
                float level = 0.45f + 0.5f * left;
                if (Random.value < 0.6f)
                    Pop(level * 0.8f);
                else
                    Crackle(level);
                nextCrackle = now + Random.Range(0.22f, 0.45f) / Mathf.Lerp(0.85f, 1.15f, character);
            }
        }
        else if (running && gear > 0 && moving && accelerator < 0.05f && revs > 0.38f && now >= nextCrackle)
        {
            // Coasting down on the engine with the revs up: a crackle now and then.
            if (Random.value < 0.2f * character)
                Pop(0.35f + 0.25f * revs);
            nextCrackle = now + Random.Range(0.8f, 1.8f);
        }

        lastGear = gear;
        lastAccelerator = accelerator;
    }

    private void Pop(float level)
    {
        voice.pitch = Random.Range(0.85f, 1.15f);
        voice.PlayOneShot(pops[Random.Range(0, pops.Length)], level * Loud * Mathf.Lerp(0.75f, 1f, character) * GameAudio.EffectsVolume);
    }

    private void Crackle(float level)
    {
        voice.pitch = Random.Range(0.9f, 1.2f);
        voice.PlayOneShot(crackles[Random.Range(0, crackles.Length)], level * Loud * Mathf.Lerp(0.75f, 1f, character) * GameAudio.EffectsVolume);
    }
}
