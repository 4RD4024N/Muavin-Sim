using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

// The conductor's voice over the bus's PA: while N is held (CabinAnnouncer) the microphone is
// recorded, cut into 100 ms pieces at 16 kHz, squeezed to 8-bit µ-law (16 KB/s) and sent to
// every other peer (PlayerNetInfo.VoiceRpc), where it plays from a speaker in that bus's cabin -
// filtered thin like a PA - heard throughout the bus and faintly just outside it. The radio
// turns down while someone speaks. The speaker's own machine plays it too (quieter), from the
// same speaker - the announcement is heard in the game, not just sent. Over the voice the PA's
// own sound: a faint hiss, now and then a crackle, and the key's click as it opens.
public class CabinVoice : MonoBehaviour
{
    public const int Rate = 16000;
    private const int ChunkSamples = Rate / 10;     // 100 ms
    private const int MaxQueued = Rate * 3 / 2;     // 1.5 s: more and the oldest goes (no growing delay)
    private const int StartBuffered = Rate / 8;     // 125 ms of voice before it starts (rides out jitter)

    private static CabinVoice instance;

    private AudioClip microphone;
    private string device;
    private int deviceRate;
    private int readPosition;
    private readonly List<float> captured = new List<float>();
    private bool capturing;

    // One voice channel per peer speaking (two at once mix).
    private class Speaker
    {
        public AudioSource source;
        public readonly Queue<float> samples = new Queue<float>();
        public bool started;
        public float lastHeard;
        public bool own;                                       // this machine's own voice
        public readonly System.Random noise = new System.Random(); // the audio thread's (not UnityEngine.Random)
        public int crackle;                                    // samples of crackle left
        public int click;                                      // samples of the key's click left
    }
    private readonly Dictionary<ulong, Speaker> speakers = new Dictionary<ulong, Speaker>();

    public static bool Available => Microphone.devices.Length > 0;
    public static bool Capturing => instance != null && instance.capturing;
    // Someone's voice is playing here now (BusRadio turns down).
    public static bool Talking { get; private set; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Create()
    {
        GameObject root = new GameObject("CabinVoice");
        DontDestroyOnLoad(root);
        instance = root.AddComponent<CabinVoice>();
    }

    // --- Talking (this machine) ---

    public static bool StartTalking()
    {
        if (instance == null || !Available || instance.capturing)
            return false;
        // The microphone picked in the settings (AudioDevices) - freed from the settings' level
        // meter if that has it.
        AudioDevices.StopMicPreview();
        instance.device = AudioDevices.InputDevice;
        if (instance.device == null)
            return false;
        Microphone.GetDeviceCaps(instance.device, out int min, out int max);
        instance.deviceRate = min == 0 && max == 0 ? Rate : Mathf.Clamp(Rate, min, max);
        instance.microphone = Microphone.Start(instance.device, true, 1, instance.deviceRate);
        if (instance.microphone == null)
            return false;
        instance.readPosition = 0;
        instance.captured.Clear();
        instance.capturing = true;
        return true;
    }

    public static void StopTalking()
    {
        if (instance == null || !instance.capturing)
            return;
        instance.capturing = false;
        instance.Flush(final: true);
        Microphone.End(instance.device);
        instance.microphone = null;
    }

    private void Update()
    {
        if (capturing)
            Capture();
        bool talking = false;
        foreach (Speaker speaker in speakers.Values)
            talking |= Time.unscaledTime - speaker.lastHeard < 0.4f;
        Talking = talking;
    }

    private void Capture()
    {
        int position = Microphone.GetPosition(device);
        int total = microphone.samples;
        int count = (position - readPosition + total) % total;
        if (count <= 0)
            return;
        // GetData wraps round the looping clip by itself.
        var chunk = new float[count];
        microphone.GetData(chunk, readPosition);
        readPosition = position;
        AppendResampled(chunk);
        Flush(final: false);
    }

    // To Rate, by linear interpolation, if the device records at another rate.
    private void AppendResampled(float[] samples)
    {
        if (deviceRate == Rate)
        {
            captured.AddRange(samples);
            return;
        }
        float step = deviceRate / (float)Rate;
        for (float i = 0f; i < samples.Length - 1; i += step)
        {
            int a = (int)i;
            captured.Add(Mathf.Lerp(samples[a], samples[a + 1], i - a));
        }
    }

    private void Flush(bool final)
    {
        NetworkManager network = NetworkManager.Singleton;
        PlayerNetInfo me = network != null && network.LocalClient != null && network.LocalClient.PlayerObject != null
            ? network.LocalClient.PlayerObject.GetComponent<PlayerNetInfo>() : null;
        while (captured.Count >= ChunkSamples || (final && captured.Count > 0))
        {
            int n = Mathf.Min(ChunkSamples, captured.Count);
            var bytes = new byte[n];
            for (int i = 0; i < n; i++)
                bytes[i] = MuLawEncode(captured[i]);
            captured.RemoveRange(0, n);
            if (me != null)
                me.SendVoice(bytes);
            // Heard here too, over the bus's PA (the same speaker and filters as for the others).
            if (network != null && network.IsListening)
                Receive(network.LocalClientId, bytes);
        }
    }

    // --- Hearing (every other peer) ---

    public static void Receive(ulong from, byte[] data)
    {
        if (instance == null || data == null || data.Length == 0)
            return;
        Speaker speaker = instance.SpeakerFor(from);
        if (speaker == null)
            return;
        lock (speaker.samples)
        {
            foreach (byte b in data)
                speaker.samples.Enqueue(MuLawDecode(b));
            while (speaker.samples.Count > MaxQueued)
                speaker.samples.Dequeue();
        }
        speaker.lastHeard = Time.unscaledTime;
    }

    // The voice channel for 'from', its speaker in the cabin of the bus in service (moved over
    // when the bus is swapped for another).
    private Speaker SpeakerFor(ulong from)
    {
        Vehicle bus = Vehicle.ServiceBus;
        if (bus == null)
            return null;
        if (!speakers.TryGetValue(from, out Speaker speaker))
        {
            speaker = new Speaker();
            speakers[from] = speaker;
        }
        if (speaker.source == null || speaker.source.transform.parent != bus.transform)
        {
            if (speaker.source != null)
                Destroy(speaker.source.gameObject);
            var holder = new GameObject($"CabinPA_{from}");
            holder.transform.SetParent(bus.transform, false);
            BusInterior cabin = bus.GetComponent<BusInterior>();
            holder.transform.position = cabin != null ? Vector3.Lerp(cabin.FrontDoorWorld, bus.transform.position, 0.5f) + bus.transform.up * 2.2f
                                                      : bus.transform.position + bus.transform.up * 2.5f;
            AudioSource source = holder.AddComponent<AudioSource>();
            Speaker owner = speaker;
            source.clip = AudioClip.Create($"Voice_{from}", Rate, 1, Rate, true, data => Read(owner, data));
            source.loop = true;
            source.spatialBlend = 0.45f; // all through the cabin, a little placed
            source.minDistance = 6f;
            source.maxDistance = 35f;
            source.rolloffMode = AudioRolloffMode.Linear;
            source.dopplerLevel = 0f;
            holder.AddComponent<AudioHighPassFilter>().cutoffFrequency = 320f;
            holder.AddComponent<AudioLowPassFilter>().cutoffFrequency = 3800f;
            holder.AddComponent<AudioDistortionFilter>().distortionLevel = 0.18f;
            source.Play();
            speaker.source = source;
        }
        NetworkManager network = NetworkManager.Singleton;
        speaker.own = network != null && from == network.LocalClientId;
        // One's own voice quieter (it's heard through the head too, and a loud copy feeds back).
        speaker.source.volume = Mathf.Clamp01(GameAudio.EffectsVolume * (speaker.own ? 0.7f : 1.4f));
        return speaker;
    }

    // The audio thread: the next samples of this voice, silence while there's none (and until
    // enough has come in to start smoothly).
    private static void Read(Speaker speaker, float[] data)
    {
        lock (speaker.samples)
        {
            if (!speaker.started && speaker.samples.Count >= StartBuffered)
            {
                speaker.started = true;
                speaker.click = Rate / 40; // the PA keyed: a short click and pop
            }
            System.Random noise = speaker.noise;
            for (int i = 0; i < data.Length; i++)
            {
                if (speaker.started && speaker.samples.Count > 0)
                {
                    float voice = speaker.samples.Dequeue();
                    // The PA: a faint hiss under the voice, a crackle now and then.
                    float hiss = ((float)noise.NextDouble() - 0.5f) * 0.018f;
                    if (speaker.crackle <= 0 && noise.NextDouble() < 0.00012)
                        speaker.crackle = noise.Next(Rate / 200, Rate / 40);
                    float crack = 0f;
                    if (speaker.crackle > 0)
                    {
                        speaker.crackle--;
                        crack = ((float)noise.NextDouble() - 0.5f) * (noise.NextDouble() < 0.3 ? 0.35f : 0.06f);
                    }
                    float key = 0f;
                    if (speaker.click > 0)
                    {
                        speaker.click--;
                        key = ((float)noise.NextDouble() - 0.5f) * 0.4f * speaker.click / (Rate / 40f);
                    }
                    data[i] = Mathf.Clamp(voice * 1.15f + hiss + crack + key, -1f, 1f);
                }
                else
                {
                    data[i] = 0f;
                    speaker.started = false;
                }
            }
        }
    }

    // --- µ-law (G.711) ---

    private static byte MuLawEncode(float sample)
    {
        const int bias = 0x84, clip = 32635;
        int pcm = Mathf.Clamp(Mathf.RoundToInt(sample * 32767f), -32768, 32767);
        int sign = (pcm >> 8) & 0x80;
        if (sign != 0)
            pcm = -pcm;
        if (pcm > clip)
            pcm = clip;
        pcm += bias;
        int exponent = 7;
        for (int mask = 0x4000; (pcm & mask) == 0 && exponent > 0; mask >>= 1)
            exponent--;
        int mantissa = (pcm >> (exponent + 3)) & 0x0F;
        return (byte)~(sign | (exponent << 4) | mantissa);
    }

    private static float MuLawDecode(byte value)
    {
        int u = ~value & 0xFF;
        int sign = u & 0x80;
        int exponent = (u >> 4) & 0x07;
        int mantissa = u & 0x0F;
        int pcm = (((mantissa << 3) + 0x84) << exponent) - 0x84;
        return (sign != 0 ? -pcm : pcm) / 32768f;
    }
}
