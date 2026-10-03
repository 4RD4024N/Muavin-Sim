using UnityEngine;

// The world's background sound, on every peer: the loudspeaker announcements at the current
// stop (a terminal or a rest stop) (Resources/Audio/Announcements,
// each after a two-tone chime, through a PA's narrow band), and birds by day - chirps around
// the listener, none at night or in the rain, quieter from inside the bus.
public class AmbientSound : MonoBehaviour
{
    [SerializeField] private float announcementVolume = 0.9f;
    [SerializeField] private Vector2 announcementGap = new Vector2(35f, 75f);
    [SerializeField] private float birdVolume = 0.25f;
    [SerializeField] private Vector2 birdGap = new Vector2(1.5f, 6f);

    private AudioSource speaker;
    private AudioSource birds;
    private AudioClip chime;
    private AudioClip[] terminalLines;
    private AudioClip[] restLines;
    private AudioClip[] chirps;
    private float nextAnnouncement;
    private float nextBird;
    private int lastLine = -1;

    private void Start()
    {
        GameObject speakerObject = new GameObject("TerminalSpeaker");
        speakerObject.transform.SetParent(transform, false);
        speaker = ProceduralAudio.AddLoopSource(speakerObject, null, 12f, 140f);
        speaker.loop = false;
        speakerObject.AddComponent<AudioHighPassFilter>().cutoffFrequency = 380f;
        speakerObject.AddComponent<AudioLowPassFilter>().cutoffFrequency = 4200f;
        speakerObject.AddComponent<AudioReverbFilter>().reverbPreset = AudioReverbPreset.Hangar;
        chime = BuildChime();
        terminalLines = Load("Audio/Announcements/Anons_0", 7);
        restLines = new[] { Resources.Load<AudioClip>("Audio/Announcements/Mola_01") };

        GameObject birdObject = new GameObject("Birds");
        birdObject.transform.SetParent(transform, false);
        birds = ProceduralAudio.AddLoopSource(birdObject, null, 4f, 60f);
        birds.loop = false;
        chirps = new[] { BuildChirp(1, 3200f, 4600f, 3), BuildChirp(2, 2400f, 3600f, 5), BuildChirp(3, 4200f, 2800f, 2), BuildChirp(4, 2800f, 5200f, 4) };
        nextAnnouncement = Time.time + 8f;
    }

    private static AudioClip[] Load(string prefix, int count)
    {
        var clips = new System.Collections.Generic.List<AudioClip>();
        for (int i = 1; i <= count; i++)
        {
            AudioClip clip = Resources.Load<AudioClip>(prefix + i);
            if (clip != null)
                clips.Add(clip);
        }
        return clips.ToArray();
    }

    private void Update()
    {
        TripManager trip = TripManager.Instance;
        WorldEnvironment world = WorldEnvironment.Instance;
        Camera camera = Camera.main;
        Vector3 listener = camera != null ? camera.transform.position : Vector3.zero;
        bool inBus = camera != null && BusInterior.FindContaining(listener) != null;

        // The speakers at a stop with people. (The synthesized crowd murmur that played here
        // was a hiss of filtered noise - dropped.)
        bool atStop = trip != null && trip.IsSpawned && trip.CurrentStop != TripManager.StopKind.None;
        if (atStop)
            speaker.transform.position = trip.StopPosition + Vector3.up * 6f;

        if (atStop && Time.time >= nextAnnouncement && !speaker.isPlaying)
        {
            bool rest = trip.CurrentStop == TripManager.StopKind.RestStop;
            AudioClip[] lines = rest ? restLines : terminalLines;
            nextAnnouncement = Time.time + Random.Range(announcementGap.x, announcementGap.y) * (rest ? 1.5f : 1f);
            if (lines.Length > 0 && lines[0] != null)
            {
                int pick = Random.Range(0, lines.Length);
                if (pick == lastLine && lines.Length > 1)
                    pick = (pick + 1) % lines.Length;
                lastLine = pick;
                speaker.PlayOneShot(chime, announcementVolume * 0.8f);
                StartCoroutine(SayLater(lines[pick], chime.length + 0.3f));
            }
        }

        // Birds: by day, dry, now and then somewhere around the listener.
        bool birdTime = world == null || (world.Darkness < 0.35f && world.Rain < 0.25f);
        if (birdTime && Time.time >= nextBird)
        {
            nextBird = Time.time + Random.Range(birdGap.x, birdGap.y);
            Vector2 around = Random.insideUnitCircle.normalized * Random.Range(12f, 35f);
            birds.transform.position = listener + new Vector3(around.x, Random.Range(4f, 12f), around.y);
            birds.pitch = Random.Range(0.85f, 1.2f);
            birds.PlayOneShot(chirps[Random.Range(0, chirps.Length)], birdVolume * (inBus ? 0.35f : 1f) * Random.Range(0.6f, 1f));
        }
    }

    private System.Collections.IEnumerator SayLater(AudioClip line, float delay)
    {
        yield return new WaitForSeconds(delay);
        speaker.PlayOneShot(line, announcementVolume);
    }

    // The terminal PA's "ding-dong".
    private static AudioClip BuildChime()
    {
        int rate = ProceduralAudio.SampleRate;
        int length = Mathf.RoundToInt(1.6f * rate);
        float[] samples = new float[length];
        (float start, float hz)[] notes = { (0f, 659.3f), (0.45f, 523.3f) };
        foreach (var (start, hz) in notes)
        {
            int s = Mathf.RoundToInt(start * rate);
            for (int i = s; i < length; i++)
            {
                float t = (float)(i - s) / rate;
                samples[i] += (Mathf.Sin(2f * Mathf.PI * hz * t) + 0.3f * Mathf.Sin(2f * Mathf.PI * hz * 2f * t) * Mathf.Exp(-t / 0.2f))
                              * Mathf.Exp(-t / 0.6f) * Mathf.Clamp01(t / 0.005f);
            }
        }
        return ProceduralAudio.ToClip("PaChime", samples, 0.8f);
    }

    // A bird's phrase: a few quick whistles sweeping between two pitches.
    private static AudioClip BuildChirp(int seed, float fromHz, float toHz, int notes)
    {
        int rate = ProceduralAudio.SampleRate;
        var random = new System.Random(seed);
        float noteLength = 0.07f + (float)random.NextDouble() * 0.06f;
        float gap = 0.04f + (float)random.NextDouble() * 0.05f;
        int length = Mathf.RoundToInt((noteLength + gap) * notes * rate + rate * 0.1f);
        float[] samples = new float[length];
        double phase = 0;
        for (int n = 0; n < notes; n++)
        {
            int s = Mathf.RoundToInt(n * (noteLength + gap) * rate);
            int count = Mathf.RoundToInt(noteLength * rate);
            float wobble = 0.9f + (float)random.NextDouble() * 0.2f;
            for (int i = 0; i < count && s + i < length; i++)
            {
                float k = (float)i / count;
                float hz = Mathf.Lerp(fromHz, toHz, k) * wobble;
                phase += 2.0 * System.Math.PI * hz / rate;
                float env = Mathf.Sin(Mathf.PI * k);
                samples[s + i] += (float)System.Math.Sin(phase) * env * env;
            }
        }
        return ProceduralAudio.ToClip($"Chirp{seed}", samples, 0.8f);
    }
}
