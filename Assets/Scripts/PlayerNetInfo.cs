using System.Collections.Generic;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

// Who a player is to the others: their name (their profile's, sent by the owner) floating over
// their head, and their ping (the server's round trip to them, for the ESC menu's player list).
// The name tags can be turned off (ESC menu, saved per machine).
public class PlayerNetInfo : NetworkBehaviour
{
    private const string ShowNamesKey = "Settings.ShowNames";
    private const float TagHeight = 2.08f;
    private const float TagRange = 45f;

    public static readonly List<PlayerNetInfo> All = new List<PlayerNetInfo>();

    public static bool ShowNames
    {
        get => PlayerPrefs.GetInt(ShowNamesKey, 1) == 1;
        set
        {
            PlayerPrefs.SetInt(ShowNamesKey, value ? 1 : 0);
            SaveVault.Commit(soon: true);
        }
    }

    private readonly NetworkVariable<FixedString64Bytes> playerName = new NetworkVariable<FixedString64Bytes>(
        default, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    private readonly NetworkVariable<ushort> ping = new NetworkVariable<ushort>();
    // The uniform this player wears (Uniforms, their own profile's).
    private readonly NetworkVariable<byte> uniform = new NetworkVariable<byte>(
        0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

    private Transform nameTag;
    private TextMesh tagText, tagShadow;
    private float pingTimer;

    public string PlayerName => playerName.Value.IsEmpty ? $"Oyuncu {OwnerClientId + 1}" : playerName.Value.ToString();
    public int Ping => ping.Value;
    public bool IsHostPlayer => OwnerClientId == NetworkManager.ServerClientId;

    public override void OnNetworkSpawn()
    {
        All.Add(this);
        if (IsOwner)
        {
            localSpawnTime = Time.unscaledTime;
            playerName.Value = Fit(PlayerProfile.Name);
            uniform.Value = (byte)PlayerProfile.Uniform;
            PlayerProfile.UniformChanged += SendUniform;
        }
        else
        {
            BuildTag();
            // Someone arriving while this player is already in (not the ones found here on
            // joining): told once their name comes through.
            announceJoin = localSpawnTime >= 0f && Time.unscaledTime - localSpawnTime > 3f;
        }
        playerName.OnValueChanged += OnNameChanged;
        OnNameChanged(default, playerName.Value);
        uniform.OnValueChanged += OnUniformChanged;
        OnUniformChanged(0, uniform.Value);
    }

    private void SendUniform()
    {
        if (IsOwner && IsSpawned)
            uniform.Value = (byte)PlayerProfile.Uniform;
    }

    private void OnUniformChanged(byte previous, byte current)
    {
        HumanAppearance appearance = GetComponentInChildren<HumanAppearance>(true);
        if (appearance != null)
            appearance.SetUniform(current);
    }

    public override void OnNetworkDespawn()
    {
        All.Remove(this);
        playerName.OnValueChanged -= OnNameChanged;
        uniform.OnValueChanged -= OnUniformChanged;
        PlayerProfile.UniformChanged -= SendUniform;
        if (IsOwner)
        {
            localSpawnTime = -1f;
            return;
        }
        // Gone mid-game (left, dropped, removed) - not everyone vanishing as this game ends.
        NetworkManager network = NetworkManager;
        if (network != null && network.IsListening && !network.ShutdownInProgress)
            TripHud.Toast($"{PlayerName} oyundan ayrıldı.", WorldIcons.Kind.Info);
    }

    private static float localSpawnTime = -1f;
    private bool announceJoin;

    // This player's voice over the bus's PA (CabinVoice): to everyone else.
    public void SendVoice(byte[] chunk)
    {
        if (IsOwner && IsSpawned)
            VoiceRpc(chunk);
    }

    [Rpc(SendTo.NotMe)]
    private void VoiceRpc(byte[] chunk) => CabinVoice.Receive(OwnerClientId, chunk);

    // As much of the name as fits the 61 bytes (UTF-8: Turkish letters take two).
    private static FixedString64Bytes Fit(string name)
    {
        var fixedName = new FixedString64Bytes();
        foreach (char c in name ?? "")
        {
            if (fixedName.Append(c) != FormatError.None)
                break;
        }
        return fixedName;
    }

    private void OnNameChanged(FixedString64Bytes _, FixedString64Bytes now)
    {
        if (announceJoin && !now.IsEmpty)
        {
            announceJoin = false;
            TripHud.Toast($"{PlayerName} oyuna katıldı.", WorldIcons.Kind.Info);
        }
        if (tagText == null)
            return;
        tagText.text = PlayerName;
        tagShadow.text = PlayerName;
    }

    private void BuildTag()
    {
        nameTag = new GameObject("NameTag").transform;
        nameTag.SetParent(transform, false);
        nameTag.localPosition = new Vector3(0f, TagHeight, 0f);
        tagShadow = MakeText("Shadow", new Color(0f, 0f, 0f, 0.75f), new Vector3(0.012f, -0.012f, 0.01f));
        tagText = MakeText("Text", Color.white, Vector3.zero);
    }

    private TextMesh MakeText(string name, Color color, Vector3 offset)
    {
        var go = new GameObject(name);
        go.transform.SetParent(nameTag, false);
        go.transform.localPosition = offset;
        TextMesh text = go.AddComponent<TextMesh>();
        text.font = UiTheme.Font;
        text.fontSize = 64;
        text.characterSize = 0.018f;
        text.anchor = TextAnchor.LowerCenter;
        text.alignment = TextAlignment.Center;
        text.fontStyle = FontStyle.Bold;
        text.color = color;
        go.GetComponent<MeshRenderer>().sharedMaterial = UiTheme.Text3DMaterial;
        return text;
    }

    private void Update()
    {
        if (!IsServer)
            return;
        pingTimer -= Time.unscaledDeltaTime;
        if (pingTimer > 0f)
            return;
        pingTimer = 1f;
        ulong rtt = IsHostPlayer ? 0 : NetworkManager.NetworkConfig.NetworkTransport.GetCurrentRtt(OwnerClientId);
        ping.Value = (ushort)Mathf.Min(rtt, 9999);
    }

    // The nameTag faces the camera and grows a little with distance so it stays readable; beyond
    // range (or turned off) it's hidden.
    private void LateUpdate()
    {
        if (nameTag == null)
            return;
        Camera cam = Camera.main;
        float distance = cam != null ? Vector3.Distance(cam.transform.position, nameTag.position) : float.MaxValue;
        bool show = ShowNames && distance < TagRange;
        if (nameTag.gameObject.activeSelf != show)
            nameTag.gameObject.SetActive(show);
        if (!show)
            return;
        nameTag.rotation = cam.transform.rotation;
        nameTag.localScale = Vector3.one * Mathf.Clamp(distance / 7f, 1f, 3f);
    }
}
