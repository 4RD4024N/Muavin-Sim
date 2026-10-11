using UnityEngine;

// A vehicle's tire noise, layered as driving simulators do it (Assetto Corsa's tyre events work
// this way): not one squeal turned up and down but three seamless loops (ProceduralAudio), each
// faded in over its own range of how far past their grip the tires are working and pitched by how
// fast the contact patch rubs over the road - the speed the tread blocks stick and let go at, and
// so the pitch of their song (the loops matched to recordings of real tires, ProceduralAudio):
//   scrub  - at the edge of the grip (0.6-1 of the peak): a grainy rush, the tire talking;
//   squeal - past the peak (1-2.5): the howl, rising in pitch as the slip and the rubbing grow;
//   skid   - sliding outright (from 1.8: locked, a big drift): a rough, chattering roar, lower.
// All of it louder as the wheel is pressed harder (the outside wheel in a bend, the front under
// braking) and as more wheels join in. Quick to come in, slower to die away. A bus's big tires
// pitch the lot lower. Plain class: its sources are on whatever it's given (a vehicle, a traffic
// car it's moved to). The sound comes from the wheel doing the sliding (Place: the rear of a car
// whose tail is out, the front of one pushing on), and a tire letting go all at once - pulling
// away hard, a shift under power, a quick flick - gives a short chirp first.
public class TireSoundMixer
{
    private static AudioClip scrubClip, squealClip, skidClip, chirpClip;
    private readonly AudioSource scrub, squeal, skid, chirp;
    private float scrubLevel, squealLevel, skidLevel;
    private float slip, rub;
    private float clock, grippedAt = -10f, chirpedAt = -10f;

    public float Loudness => Mathf.Max(scrubLevel, Mathf.Max(squealLevel, skidLevel));

    public TireSoundMixer(Transform host, string name)
    {
        // Unity null too: runtime clips go with the scene.
        if (scrubClip == null)
            scrubClip = ProceduralAudio.TireScrub("TireScrub", 805);
        if (squealClip == null)
            squealClip = ProceduralAudio.TireSqueal("TireSqueal", 808);
        if (skidClip == null)
            skidClip = ProceduralAudio.TireSkid("TireSkid", 812);
        if (chirpClip == null)
            chirpClip = ProceduralAudio.TireChirp("TireChirp", 815);
        scrub = Layer(host, name + "Scrub", scrubClip);
        squeal = Layer(host, name + "Squeal", squealClip);
        skid = Layer(host, name + "Skid", skidClip);
        chirp = Layer(host, name + "Chirp", null);
        chirp.loop = false;
    }

    // Where the sound comes from, on its host (the sliding wheel's place), eased there.
    public void Place(Vector3 localPosition, float dt)
    {
        float k = 1f - Mathf.Exp(-dt / 0.15f);
        foreach (AudioSource source in new[] { scrub, squeal, skid, chirp })
        {
            if (source != null)
                source.transform.localPosition = Vector3.Lerp(source.transform.localPosition, localPosition, k);
        }
    }

    private static AudioSource Layer(Transform host, string name, AudioClip clip)
    {
        GameObject layer = new GameObject(name);
        layer.transform.SetParent(host, false);
        // Full out to 14 m: a tire screaming carries.
        AudioSource source = ProceduralAudio.AddLoopSource(layer, clip, 14f, 180f);
        source.volume = 0f;
        return source;
    }

    // Moved to another car (the traffic's few mixers go to the cars squealing nearest).
    public void MoveTo(Transform host, Vector3 localPosition)
    {
        foreach (AudioSource source in new[] { scrub, squeal, skid, chirp })
        {
            if (source != null && source.transform.parent != host)
            {
                source.transform.SetParent(host, false);
                source.transform.localPosition = localPosition;
            }
        }
    }

    // slipOverPeak: the tire's slip over its grip (1: the peak); rubSpeed: m/s the patch rubs the
    // road; load: how hard it's pressed (1: its share of the weight); sliding: how many wheels are
    // past their grip; heavy: a bus's or a truck's tires; volume: the game's effects volume.
    public void Update(float slipOverPeak, float rubSpeed, float load, int sliding, bool heavy, float volume, float dt)
    {
        // Let go all at once (gripping a moment ago, well past the peak now, rubbing): the chirp.
        clock += dt;
        if (slipOverPeak < 0.85f)
            grippedAt = clock;
        if (slipOverPeak > 1.3f && clock - grippedAt < 0.2f && rubSpeed > 1.5f && clock - chirpedAt > 0.5f && chirp != null)
        {
            chirpedAt = clock;
            chirp.pitch = (heavy ? 0.78f : 1f) * Random.Range(0.92f, 1.08f);
            chirp.PlayOneShot(chirpClip, Mathf.Clamp01(0.9f * Mathf.Clamp(Mathf.Sqrt(Mathf.Max(0f, load)), 0.6f, 1.3f) * volume));
        }

        // Eased: in at once, away over a quarter second (no flutter from one physics step to the next).
        slip = Mathf.MoveTowards(slip, slipOverPeak, dt * (slipOverPeak > slip ? 30f : 6f));
        rub = Mathf.MoveTowards(rub, rubSpeed, dt * (rubSpeed > rub ? 120f : 40f));

        // Heard only rubbing: a tire standing still on a slope is wound up but makes no sound.
        float moving = Smooth(0.3f, 2f, rub);
        float scrubWant = Smooth(0.6f, 1f, slip) * (1f - 0.65f * Smooth(1.3f, 2.2f, slip)) * moving;
        float squealWant = Smooth(0.95f, 1.5f, slip) * (1f - 0.6f * Smooth(2.2f, 3.4f, slip)) * Smooth(0.5f, 2.5f, rub);
        float skidWant = Smooth(1.8f, 3f, slip) * Smooth(1f, 5f, rub);
        float k = 1f - Mathf.Exp(-dt / 0.05f);
        scrubLevel = Mathf.Lerp(scrubLevel, scrubWant, k);
        squealLevel = Mathf.Lerp(squealLevel, squealWant, k);
        skidLevel = Mathf.Lerp(skidLevel, skidWant, k);

        // Louder pressed harder, and with more wheels singing.
        float gain = Mathf.Clamp(Mathf.Sqrt(Mathf.Max(0f, load)), 0.6f, 1.35f) * (0.75f + 0.25f * Mathf.Clamp01((sliding - 1) / 2f)) * volume;
        float pitchBase = heavy ? 0.78f : 1f;
        float rubbing = Mathf.Clamp01(rub / 15f);
        Set(scrub, scrubLevel * 0.6f * gain, pitchBase * (0.85f + 0.3f * rubbing));
        Set(squeal, squealLevel * 1f * gain, pitchBase * (0.88f + 0.12f * Mathf.Clamp01((slip - 1f) / 2f) + 0.22f * rubbing));
        Set(skid, skidLevel * 0.95f * gain, pitchBase * (0.8f + 0.3f * Mathf.Clamp01(rub / 20f)));
    }

    public void Silence()
    {
        scrubLevel = squealLevel = skidLevel = 0f;
        slip = rub = 0f;
        Set(scrub, 0f, 1f);
        Set(squeal, 0f, 1f);
        Set(skid, 0f, 1f);
    }

    private static void Set(AudioSource source, float volume, float pitch)
    {
        if (source == null)
            return;
        volume = Mathf.Min(volume, 1f);
        source.volume = volume;
        source.pitch = pitch;
        if (volume > 0.004f && !source.isPlaying)
        {
            source.timeSamples = Random.Range(0, source.clip.samples);
            source.Play();
        }
        else if (volume <= 0.004f && source.isPlaying)
            source.Stop();
    }

    private static float Smooth(float from, float to, float x)
    {
        float t = Mathf.Clamp01((x - from) / (to - from));
        return t * t * (3f - 2f * t);
    }
}
