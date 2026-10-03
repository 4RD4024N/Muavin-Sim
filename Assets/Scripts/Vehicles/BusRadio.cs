using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

// The bus's radio: off, Muavin FM (pop), Türkü Radyo, Haber Radyo (news bulletins), Arabesk or
// Yol Pop. The conductor switches it at the dashboard unit (E, RadioUnit) and the driver with R;
// the channel is shared, each peer plays it from the cab's speaker. A channel opens with its
// ident and a sting, then plays its tracks (Resources/Audio/Radio/<channel>) in a shuffled
// order - the news with a sting between bulletins and a short pause. Volume: the music slider.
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

    private readonly NetworkVariable<byte> channel = new NetworkVariable<byte>(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    private Vehicle vehicle;
    private AudioSource speaker;
    private AudioClip sting;
    private readonly Queue<AudioClip> playlist = new Queue<AudioClip>();
    private int playing = -1;
    private float gapUntil;

    public int Channel => channel.Value;
    public string ChannelName => Names[Mathf.Clamp(channel.Value, 0, Names.Length - 1)];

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
            && UnityEngine.InputSystem.Keyboard.current.rKey.wasPressedThisFrame)
            NextChannelServerRpc();

        int wanted = IsSpawned ? channel.Value : 0;
        if (wanted != playing)
            Tune(wanted);
        if (display != null)
            display.text = wanted == 0 ? "" : Names[wanted].ToUpperInvariant();

        speaker.volume = volume * GameAudio.MusicVolume;
        if (playing <= 0 || speaker.isPlaying || Time.time < gapUntil)
            return;
        if (playlist.Count == 0)
            Refill(playing, false);
        if (playlist.Count == 0)
            return;
        AudioClip next = playlist.Dequeue();
        speaker.clip = next;
        speaker.Play();
        // The news: a breath between items.
        if (playing == 3 && next != sting)
            gapUntil = Time.time + next.length + Random.Range(1.5f, 3.5f);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void NextChannelServerRpc()
    {
        channel.Value = (byte)((channel.Value + 1) % Names.Length);
        ToastClientRpc(channel.Value == 0 ? "Radyo kapatıldı" : $"Radyo: {Names[channel.Value]}");
    }

    private void Tune(int wanted)
    {
        playing = wanted;
        speaker.Stop();
        playlist.Clear();
        gapUntil = 0f;
        if (wanted > 0)
            Refill(wanted, true);
    }

    private void Refill(int which, bool opening)
    {
        if (opening)
        {
            AudioClip ident = Resources.Load<AudioClip>("Audio/Radio/Idents/" + Idents[which]);
            if (ident != null)
                playlist.Enqueue(ident);
            if (sting != null)
                playlist.Enqueue(sting);
        }
        var clips = new List<AudioClip>();
        foreach (string name in Tracks[which])
        {
            AudioClip clip = Resources.Load<AudioClip>($"Audio/Radio/{Folders[which]}/{name}");
            if (clip != null)
                clips.Add(clip);
        }
        // Any extra tracks dropped into the folder too.
        foreach (AudioClip extra in Resources.LoadAll<AudioClip>($"Audio/Radio/{Folders[which]}"))
        {
            if (!clips.Contains(extra))
                clips.Add(extra);
        }
        for (int i = clips.Count - 1; i > 0; i--)
        {
            int j = Random.Range(0, i + 1);
            (clips[i], clips[j]) = (clips[j], clips[i]);
        }
        foreach (AudioClip clip in clips)
        {
            playlist.Enqueue(clip);
            if (which == 3 && sting != null)
                playlist.Enqueue(sting);
        }
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void ToastClientRpc(string message) => TripHud.Toast(message, WorldIcons.Kind.Info);
}
