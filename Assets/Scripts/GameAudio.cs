using UnityEngine;
using UnityEngine.UI;

// The game's own sounds outside the world: the volume settings (master is AudioListener's,
// music/radio and effects here), menu clicks on every button (hooked as buttons appear), the
// level-up and end-of-trip jingles, and the menu music with fades. Builds itself at startup.
public class GameAudio : MonoBehaviour
{
    private const string MusicKey = "Settings.MusicVolume";
    private const string EffectsKey = "Settings.EffectsVolume";

    private static GameAudio instance;
    private AudioSource ui;
    private AudioSource music;
    private AudioClip click;
    private AudioClip levelUp;
    private AudioClip tripEnd;
    private AudioClip chimeInfo, chimeSuccess, chimeWarning, chimePenalty;
    private AudioClip coin, tick, cabin;
    private float lastChime;
    private float musicTarget;
    private float musicLevel;
    private float scanTimer;

    public static float MusicVolume
    {
        get => PlayerPrefs.GetFloat(MusicKey, 0.6f);
        set { PlayerPrefs.SetFloat(MusicKey, Mathf.Clamp01(value)); SaveVault.Commit(soon: true); }
    }

    public static float EffectsVolume
    {
        get => PlayerPrefs.GetFloat(EffectsKey, 0.8f);
        set { PlayerPrefs.SetFloat(EffectsKey, Mathf.Clamp01(value)); SaveVault.Commit(soon: true); }
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Create()
    {
        GameObject root = new GameObject("GameAudio");
        DontDestroyOnLoad(root);
        instance = root.AddComponent<GameAudio>();
    }

    private void Awake()
    {
        ui = gameObject.AddComponent<AudioSource>();
        ui.playOnAwake = false;
        ui.spatialBlend = 0f;
        music = gameObject.AddComponent<AudioSource>();
        music.playOnAwake = false;
        music.loop = true;
        music.spatialBlend = 0f;
        music.volume = 0f;
        click = BuildClick();
        levelUp = Resources.Load<AudioClip>("Audio/UI/LevelUp");
        tripEnd = Resources.Load<AudioClip>("Audio/UI/TripEnd");
        chimeInfo = Chime("ChimeInfo", 0.5f, 1046.5f);
        coin = Coin("Coin");
        tick = BuildTick();
        chimeSuccess = Chime("ChimeSuccess", 0.5f, 659.3f, 987.8f);
        chimeWarning = Chime("ChimeWarning", 0.9f, 587.3f, 587.3f);
        chimePenalty = Chime("ChimePenalty", 1.6f, 392f, 311.1f);
    }

    public static void Click() => Play(instance != null ? instance.click : null, 0.5f);
    public static void LevelUp() => Play(instance != null ? instance.levelUp : null, 0.9f);
    public static void TripEnd() => Play(instance != null ? instance.tripEnd : null, 0.8f);

    // The HUD notices' chime by kind (TripHud.Toast) - at most one every 0.3 s.
    public static void Notify(WorldIcons.Kind kind)
    {
        if (instance == null || Time.unscaledTime - instance.lastChime < 0.3f)
            return;
        instance.lastChime = Time.unscaledTime;
        AudioClip clip = kind switch
        {
            WorldIcons.Kind.Success => instance.chimeSuccess,
            WorldIcons.Kind.Warning => instance.chimeWarning,
            WorldIcons.Kind.Penalty or WorldIcons.Kind.Unhappy => instance.chimePenalty,
            _ => instance.chimeInfo,
        };
        Play(clip, 0.35f);
    }

    // The bus's PA before an announcement: a soft three-note chime, heard in the cabin.
    public static void CabinChime(Vector3 at)
    {
        if (instance == null)
            return;
        instance.cabin ??= Chime("CabinChime", 0.2f, 784f, 659.3f, 523.3f);
        AudioSource.PlayClipAtPoint(instance.cabin, at + Vector3.up * 2.5f, 0.7f * EffectsVolume);
    }

    // Money made: a bright two-ping coin. A counting tick for the report's numbers.
    public static void Coin() => Play(instance != null ? instance.coin : null, 0.4f);
    public static void Tick() => Play(instance != null ? instance.tick : null, 0.25f);

    public static void Play(AudioClip clip, float volume)
    {
        if (instance != null && clip != null)
            instance.ui.PlayOneShot(clip, volume * EffectsVolume);
    }

    // Menu music in (fading up) or out.
    public static void PlayMusic(AudioClip clip)
    {
        if (instance == null || clip == null)
            return;
        if (instance.music.clip != clip)
        {
            instance.music.clip = clip;
            instance.music.Play();
        }
        instance.musicTarget = 1f;
    }

    public static void StopMusic() { if (instance != null) instance.musicTarget = 0f; }

    private void Update()
    {
        musicLevel = Mathf.MoveTowards(musicLevel, musicTarget, Time.unscaledDeltaTime / 1.5f);
        music.volume = musicLevel * MusicVolume * 0.7f;
        if (musicLevel <= 0f && music.isPlaying && musicTarget <= 0f)
            music.Stop();

        // Every button gets the click (new ones as menus are built).
        scanTimer -= Time.unscaledDeltaTime;
        if (scanTimer > 0f)
            return;
        scanTimer = 0.5f;
        foreach (Button button in FindObjectsByType<Button>(FindObjectsInactive.Include))
        {
            if (button.GetComponent<ClickSoundHooked>() != null)
                continue;
            button.gameObject.AddComponent<ClickSoundHooked>();
            button.onClick.AddListener(Click);
        }
    }

    // One or two soft bell notes (a sine with a quiet octave, quick attack, ringing tail);
    // grit > 0 adds odd harmonics - warnings and penalties sound buzzier.
    private static AudioClip Chime(string name, float grit, params float[] notes)
    {
        const float gap = 0.11f, ring = 0.45f;
        float seconds = gap * (notes.Length - 1) + ring;
        int length = Mathf.RoundToInt(seconds * ProceduralAudio.SampleRate);
        float[] samples = new float[length];
        for (int n = 0; n < notes.Length; n++)
        {
            int start = Mathf.RoundToInt(n * gap * ProceduralAudio.SampleRate);
            for (int i = start; i < length; i++)
            {
                float t = (float)(i - start) / ProceduralAudio.SampleRate;
                float w = 2f * Mathf.PI * notes[n] * t;
                float tone = Mathf.Sin(w) + 0.25f * Mathf.Sin(2f * w) + grit * (0.18f * Mathf.Sin(3f * w) + 0.08f * Mathf.Sin(5f * w));
                float envelope = Mathf.Clamp01(t / 0.004f) * Mathf.Exp(-t / (ring * 0.32f)) * Mathf.Clamp01((seconds - (float)i / ProceduralAudio.SampleRate) / 0.03f);
                samples[i] += tone * envelope;
            }
        }
        return ProceduralAudio.ToClip(name, samples, 0.6f);
    }

    private static AudioClip Coin(string name)
    {
        int rate = ProceduralAudio.SampleRate;
        int length = Mathf.RoundToInt(0.45f * rate);
        float[] samples = new float[length];
        (float at, float hz)[] pings = { (0f, 2637f), (0.07f, 3520f) };
        foreach (var (at, hz) in pings)
        {
            int s = Mathf.RoundToInt(at * rate);
            for (int i = s; i < length; i++)
            {
                float t = (float)(i - s) / rate;
                float w = 2f * Mathf.PI * hz * t;
                samples[i] += (Mathf.Sin(w) + 0.3f * Mathf.Sin(w * 2.76f)) * Mathf.Exp(-t / 0.09f) * Mathf.Clamp01(t / 0.002f);
            }
        }
        return ProceduralAudio.ToClip(name, samples, 0.6f);
    }

    private static AudioClip BuildTick()
    {
        int length = Mathf.RoundToInt(0.025f * ProceduralAudio.SampleRate);
        float[] samples = new float[length];
        for (int i = 0; i < length; i++)
        {
            float t = (float)i / ProceduralAudio.SampleRate;
            samples[i] = Mathf.Sin(2f * Mathf.PI * 2400f * t) * Mathf.Exp(-t / 0.004f);
        }
        return ProceduralAudio.ToClip("Tick", samples, 0.5f);
    }

    // A soft, short UI tick.
    private static AudioClip BuildClick()
    {
        int length = Mathf.RoundToInt(0.05f * ProceduralAudio.SampleRate);
        float[] samples = new float[length];
        for (int i = 0; i < length; i++)
        {
            float t = (float)i / ProceduralAudio.SampleRate;
            samples[i] = (Mathf.Sin(2f * Mathf.PI * 1800f * t) * 0.6f + Mathf.Sin(2f * Mathf.PI * 900f * t) * 0.4f) * Mathf.Exp(-t / 0.008f);
        }
        return ProceduralAudio.ToClip("UiClick", samples, 0.6f);
    }

    private class ClickSoundHooked : MonoBehaviour { }
}
