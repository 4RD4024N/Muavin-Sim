using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

// The bus's radio: off, Muavin FM (pop), Türkü Radyo, Haber Radyo (news bulletins), Arabesk or
// Yol Pop. The conductor switches it at the dashboard unit (E, RadioUnit), the driver with R or
// the head unit's own buttons and volume knob on the dash (DashPanel); the channel and the volume
// are shared, each peer plays it from the cab's speaker. A channel opens with its ident and a
// sting, then plays its tracks (Resources/Audio/Radio/<channel>) in a shuffled order - the news
// with a sting between bulletins and a short pause. Volume: the knob, times the music slider.
[RequireComponent(typeof(Vehicle))]
public class BusRadio : NetworkBehaviour
{
    public static readonly string[] Names = { "Kapalı", "Muavin FM 98.4", "Türkü Radyo 101.2", "Haber Radyo 89.6", "Arabesk 95.4", "Yol Pop 102.8" };
    private static readonly string[] Folders = { null, "MuavinFM", "Turku", "Haber", "Arabesk", "Pop" };
    private static readonly string[] Idents = { null, "Ident_MuavinFM", "Ident_Turku", "Ident_Haber", "Ident_Arabesk", "Ident_Pop" };
    private static readonly string[][] Tracks =
    {
        new string[0],
        new[] { "YolArkadasi", "GeceSeferi", "Sila", "SabahYolu", "Mola" },
        new[] { "HicazYol", "UssakBozkir", "HalayYolu", "UzunHava" },
        new[] { "Haber_01", "Haber_02", "Haber_03", "Haber_04", "Haber_05", "Haber_06" },
        new[] { "Gurbet", "Yaralarim", "SonOtobus" },
        new[] { "YolaCikiyorum", "CamKenari", "Muavin" },
    };

    [SerializeField] private Transform speakerPoint;
    [SerializeField] private TextMesh display;
    [SerializeField] private float volume = 0.8f;

    // The channel, when it was tuned (server time) and the seed its programme was shuffled with:
    // every peer works out the same programme from these and plays where it stands now, so
    // everyone in the bus hears the same song at the same moment (a late joiner too) - not each
    // machine its own shuffle.
    private readonly NetworkVariable<byte> channel = new NetworkVariable<byte>(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<double> tunedAt = new NetworkVariable<double>(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<int> seed = new NetworkVariable<int>(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    // The volume knob (0..VolumeMax) and the station it comes back on when switched on again.
    public const int VolumeMax = 10;
    private readonly NetworkVariable<byte> knobVolume = new NetworkVariable<byte>(8, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<byte> lastChannel = new NetworkVariable<byte>(1, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    private Vehicle vehicle;
    private AudioSource speaker;
    private AudioClip sting;

    // The programme as worked out so far: each item a clip (null: a pause) from its start, in
    // seconds since tuning.
    private readonly List<(AudioClip clip, double start, double length)> programme = new List<(AudioClip, double, double)>();
    private double programmeEnd;
    private System.Random shuffle;
    private bool opened;
    private int programmeChannel = -1;
    private double programmeTunedAt = -1;
    private int programmeSeed;

    public int Channel => channel.Value;
    public string ChannelName => Names[Mathf.Clamp(channel.Value, 0, Names.Length - 1)];
    public int Volume => knobVolume.Value;

    // The station's name shown elsewhere (the head unit's screen on the dash) - the old one blanked.
    public void SetDisplay(TextMesh screen)
    {
        if (display != null && display != screen)
            display.text = "";
        display = screen;
    }

    private void Awake()
    {
        vehicle = GetComponent<Vehicle>();
        GameObject speakerObject = new GameObject("RadioSpeaker");
        speakerObject.transform.SetParent(speakerPoint != null ? speakerPoint : transform, false);
        speaker = ProceduralAudio.AddLoopSource(speakerObject, null, 2f, 18f);
        speaker.loop = false;
        speaker.spatialBlend = 0.7f; // the cab is small: mostly "around you", a little placed
        speakerObject.AddComponent<AudioHighPassFilter>().cutoffFrequency = 140f;
        speakerObject.AddComponent<AudioLowPassFilter>().cutoffFrequency = 7500f;
        sting = Resources.Load<AudioClip>("Audio/Radio/RadioSting");
    }

    // The driver's R (the conductor uses the unit with E).
    private void Update()
    {
        if (vehicle.IsDrivenByLocalPlayer && UnityEngine.InputSystem.Keyboard.current != null
            && UnityEngine.InputSystem.Keyboard.current.rKey.wasPressedThisFrame && !UiFocus.GameInputBlocked)
            NextChannelServerRpc();

        int wanted = IsSpawned ? channel.Value : 0;
        if (display != null)
            display.text = wanted == 0 ? "" : Names[wanted].ToUpperInvariant();
        float knob = IsSpawned ? (float)knobVolume.Value / VolumeMax : 0.8f;
        speaker.volume = volume * knob * GameAudio.MusicVolume * (CabinVoice.Talking ? 0.3f : 1f); // down under an announcement

        if (wanted != programmeChannel || tunedAt.Value != programmeTunedAt || seed.Value != programmeSeed)
            StartProgramme(wanted);
        if (wanted == 0)
        {
            if (speaker.isPlaying)
                speaker.Stop();
            return;
        }

        // Where the programme stands now.
        double now = NetworkManager.ServerTime.Time - tunedAt.Value;
        while (programmeEnd <= now + 1.0)
            AddRound();
        while (programme.Count > 1 && programme[0].start + programme[0].length <= now)
            programme.RemoveAt(0);
        (AudioClip clip, double start, double length) item = programme[0];
        if (now < item.start || item.clip == null)
        {
            if (speaker.isPlaying)
                speaker.Stop(); // a pause between bulletins
            return;
        }
        float at = Mathf.Clamp((float)(now - item.start), 0f, Mathf.Max(0f, item.clip.length - 0.05f));
        if (speaker.clip != item.clip || !speaker.isPlaying)
        {
            speaker.clip = item.clip;
            speaker.time = at;
            speaker.Play();
        }
        else if (Mathf.Abs(speaker.time - at) > 0.6f)
        {
            speaker.time = at; // drifted from the shared clock
        }
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void NextChannelServerRpc() => Tune((channel.Value + 1) % Names.Length);

    // The head unit's previous / next: round the stations (on, if it was off).
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void StepChannelServerRpc(int step)
    {
        int stations = Names.Length - 1;
        int from = channel.Value == 0 ? lastChannel.Value : channel.Value;
        Tune(channel.Value == 0 ? from : 1 + ((from - 1 + step) % stations + stations) % stations);
    }

    // Its power button: off, or back on the station it was on.
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void TogglePowerServerRpc() => Tune(channel.Value == 0 ? Mathf.Clamp(lastChannel.Value, 1, Names.Length - 1) : 0);

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void SetVolumeServerRpc(int value) => knobVolume.Value = (byte)Mathf.Clamp(value, 0, VolumeMax);

    private void Tune(int to)
    {
        channel.Value = (byte)to;
        if (to != 0)
            lastChannel.Value = (byte)to;
        tunedAt.Value = NetworkManager.ServerTime.Time;
        seed.Value = Random.Range(1, int.MaxValue);
        ToastClientRpc(to == 0 ? "Radyo kapatıldı" : $"Radyo: {Names[to]}");
    }

    private void StartProgramme(int which)
    {
        programmeChannel = which;
        programmeTunedAt = tunedAt.Value;
        programmeSeed = seed.Value;
        programme.Clear();
        programmeEnd = 0;
        opened = false;
        shuffle = new System.Random(seed.Value);
        speaker.Stop();
        speaker.clip = null;
    }

    private void Add(AudioClip clip, double length)
    {
        programme.Add((clip, programmeEnd, length));
        programmeEnd += length;
    }

    // The channel's ident and a sting the first time, then its tracks once through in a shuffled
    // order - the news with a pause and a sting after each bulletin.
    private void AddRound()
    {
        int which = programmeChannel;
        if (!opened)
        {
            opened = true;
            AudioClip ident = Resources.Load<AudioClip>("Audio/Radio/Idents/" + Idents[which]);
            if (ident != null)
                Add(ident, ident.length);
            if (sting != null)
                Add(sting, sting.length);
        }
        var clips = new List<AudioClip>();
        foreach (string name in Tracks[which])
        {
            AudioClip clip = Resources.Load<AudioClip>($"Audio/Radio/{Folders[which]}/{name}");
            if (clip != null)
                clips.Add(clip);
        }
        // Any extra tracks dropped into the folder too (by name, the same order everywhere).
        var extras = new List<AudioClip>(Resources.LoadAll<AudioClip>($"Audio/Radio/{Folders[which]}"));
        extras.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
        foreach (AudioClip extra in extras)
        {
            if (!clips.Contains(extra))
                clips.Add(extra);
        }
        for (int i = clips.Count - 1; i > 0; i--)
        {
            int j = shuffle.Next(i + 1);
            (clips[i], clips[j]) = (clips[j], clips[i]);
        }
        foreach (AudioClip clip in clips)
        {
            Add(clip, clip.length);
            if (which == 3)
            {
                Add(null, 1.5 + shuffle.NextDouble() * 2.0); // a breath between bulletins
                if (sting != null)
                    Add(sting, sting.length);
            }
        }
        if (clips.Count == 0)
            Add(null, 60.0); // nothing to play on this channel: silence, checked again later
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void ToastClientRpc(string message) => TripHud.Toast(message, WorldIcons.Kind.Info);
}
