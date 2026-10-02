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
    private float musicTarget;
    private float musicLevel;
    private float scanTimer;

    public static float MusicVolume
    {
        get => PlayerPrefs.GetFloat(MusicKey, 0.6f);
        set { PlayerPrefs.SetFloat(MusicKey, Mathf.Clamp01(value)); PlayerPrefs.Save(); }
    }

    public static float EffectsVolume
    {
        get => PlayerPrefs.GetFloat(EffectsKey, 0.8f);
        set { PlayerPrefs.SetFloat(EffectsKey, Mathf.Clamp01(value)); PlayerPrefs.Save(); }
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
    }

    public static void Click() => Play(instance != null ? instance.click : null, 0.5f);
    public static void LevelUp() => Play(instance != null ? instance.levelUp : null, 0.9f);
    public static void TripEnd() => Play(instance != null ? instance.tripEnd : null, 0.8f);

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
