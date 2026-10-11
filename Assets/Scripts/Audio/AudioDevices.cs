using System.Collections.Generic;
using UnityEngine;

// The sound devices picked in the settings (SettingsMenu): the microphone the PA records from
// (CabinVoice), and the device the game plays on. Unity always plays on Windows' default and has
// no way to choose another; for one the game's whole mix is taken at the listener (AudioListenerTap,
// kept on whichever listener is hearing), Unity's own output left silent, and the mix played on
// the chosen device through Windows' own audio (WasapiOutput). The master volume is applied at the
// tap then (the listener's own volume held at 1, so it can't count twice). A device that goes
// (unplugged) drops back to Windows' default. The microphone's level is shown while the settings
// are open, to see it's the right one.
public class AudioDevices : MonoBehaviour
{
    private const string OutputKey = "Settings.AudioOutput";
    private const string InputKey = "Settings.AudioInput";

    private static AudioDevices instance;
    // Read on the audio thread.
    private static volatile WasapiOutput.Player player;
    private static volatile float master = 1f;
    private static volatile int tapChannels;
    private int playerChannels;

    private static List<WasapiOutput.Device> outputs = new List<WasapiOutput.Device>();
    private float nextListenerCheck;

    // The microphone shown in the settings.
    private static AudioClip preview;
    private static string previewDevice;
    public static float MicLevel { get; private set; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Create()
    {
        if (instance != null || Application.isBatchMode)
            return;
        GameObject root = new GameObject("AudioDevices");
        DontDestroyOnLoad(root);
        instance = root.AddComponent<AudioDevices>();
    }

    private void Start()
    {
        if (!string.IsNullOrEmpty(OutputId))
            Route(OutputId);
    }

    private void OnDestroy()
    {
        StopMicPreview();
        Stop();
    }

    // --- Output ---

    // Windows' active output devices, read afresh (the settings, as they open).
    public static List<WasapiOutput.Device> RefreshOutputs()
    {
        outputs = WasapiOutput.List(out _);
        return outputs;
    }

    public static List<WasapiOutput.Device> Outputs => outputs;

    // The device picked ("": Windows' default).
    public static string OutputId => PlayerPrefs.GetString(OutputKey, "");

    public static string OutputName
    {
        get
        {
            string id = OutputId;
            if (string.IsNullOrEmpty(id))
                return "Windows varsayılanı";
            foreach (WasapiOutput.Device device in outputs)
            {
                if (device.Id == id)
                    return device.Name;
            }
            return "Windows varsayılanı";
        }
    }

    public static void SelectOutput(string id)
    {
        PlayerPrefs.SetString(OutputKey, id ?? "");
        SaveVault.Commit(soon: true);
        if (instance == null)
            return;
        if (string.IsNullOrEmpty(id))
            instance.Stop();
        else
            instance.Route(id);
    }

    public static void SetMasterVolume(float value)
    {
        master = Mathf.Clamp01(value);
        AudioListener.volume = player != null ? 1f : master;
    }

    private void Route(string id)
    {
        Stop();
        int channels = tapChannels > 0 ? tapChannels : SpeakerChannels(AudioSettings.GetConfiguration().speakerMode);
        playerChannels = channels;
        player = new WasapiOutput.Player(id, AudioSettings.outputSampleRate, channels);
        AudioListener.volume = 1f;
        EnsureTap();
    }

    private void Stop()
    {
        WasapiOutput.Player old = player;
        player = null;
        old?.Dispose();
        AudioListener.volume = master;
    }

    private static int SpeakerChannels(AudioSpeakerMode mode)
    {
        switch (mode)
        {
            case AudioSpeakerMode.Mono: return 1;
            case AudioSpeakerMode.Quad: return 4;
            case AudioSpeakerMode.Surround: return 5;
            case AudioSpeakerMode.Mode5point1: return 6;
            case AudioSpeakerMode.Mode7point1: return 8;
            default: return 2;
        }
    }

    private void Update()
    {
        WasapiOutput.Player current = player;
        if (current != null)
        {
            if (current.Failed)
            {
                Debug.LogWarning($"[Audio] Çıkış cihazı kullanılamadı ({current.Error}) - Windows varsayılanına dönüldü.");
                PlayerPrefs.SetString(OutputKey, "");
                Stop();
                TripHud.Toast("Seçilen ses çıkışı kullanılamıyor - Windows'un varsayılan cihazına dönüldü.");
            }
            else if (tapChannels > 0 && tapChannels != playerChannels)
                Route(OutputId); // the mix has another channel count than was guessed: opened again for it
        }
        if (Time.unscaledTime >= nextListenerCheck)
        {
            nextListenerCheck = Time.unscaledTime + 0.5f;
            EnsureTap();
        }
        if (preview != null)
            MeasureMic();
    }

    // The tap on every enabled listener (the one hearing changes: the menu's, the player's).
    private static void EnsureTap()
    {
        foreach (AudioListener ear in FindObjectsByType<AudioListener>())
        {
            if (ear.isActiveAndEnabled && !ear.TryGetComponent(out AudioListenerTap _))
                ear.gameObject.AddComponent<AudioListenerTap>();
        }
    }

    // The game's finished mix, every audio block, from the tap on the listener (the audio thread):
    // to the chosen device, Unity's own output silenced.
    public static void OnMix(float[] data, int channels)
    {
        tapChannels = channels;
        WasapiOutput.Player target = player;
        if (target == null)
            return;
        float volume = master;
        if (volume < 0.999f)
        {
            for (int i = 0; i < data.Length; i++)
                data[i] *= volume;
        }
        target.Write(data, data.Length);
        System.Array.Clear(data, 0, data.Length); // Windows' default device hears nothing
    }

    // --- Input ---

    public static string[] Inputs => Microphone.devices;

    // The microphone picked, if it's still there; else the first one (null: none at all).
    public static string InputDevice
    {
        get
        {
            string[] devices = Microphone.devices;
            if (devices.Length == 0)
                return null;
            string saved = PlayerPrefs.GetString(InputKey, "");
            foreach (string device in devices)
            {
                if (device == saved)
                    return device;
            }
            return devices[0];
        }
    }

    public static void SelectInput(string device)
    {
        PlayerPrefs.SetString(InputKey, device ?? "");
        SaveVault.Commit(soon: true);
        if (preview != null)
        {
            StopMicPreview();
            StartMicPreview();
        }
    }

    // Listening to the picked microphone for its level (not while the PA has it).
    public static void StartMicPreview()
    {
        if (preview != null || CabinVoice.Capturing)
            return;
        previewDevice = InputDevice;
        if (previewDevice == null)
            return;
        preview = Microphone.Start(previewDevice, true, 1, 16000);
        MicLevel = 0f;
    }

    public static void StopMicPreview()
    {
        if (preview == null)
            return;
        Microphone.End(previewDevice);
        preview = null;
        MicLevel = 0f;
    }

    private static readonly float[] micWindow = new float[800]; // 50 ms at 16 kHz

    private static void MeasureMic()
    {
        int position = Microphone.GetPosition(previewDevice);
        if (position <= 0)
            return;
        int start = position - micWindow.Length;
        if (start < 0)
            start += preview.samples;
        preview.GetData(micWindow, start);
        float peak = 0f;
        foreach (float sample in micWindow)
            peak = Mathf.Max(peak, Mathf.Abs(sample));
        // Shown in decibels-ish (quiet talk reads mid-way), falling off gently.
        float level = Mathf.Clamp01(1f + Mathf.Log10(Mathf.Max(peak, 1e-4f)) / 2.5f);
        MicLevel = Mathf.Max(level, MicLevel - Time.unscaledDeltaTime * 1.5f);
    }
}
