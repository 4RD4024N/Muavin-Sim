using System;
using Steamworks;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using UnityEngine;

// Playing with Steam friends without a release: Steam (App ID 480, Valve's open test app -
// "Spacewar" in the friends list) runs the game's lobby and carries the game over its relays
// (SteamTransport), so nobody opens ports or types addresses.
//   Host: "Steam ile oda kur" - a friends-only lobby; invite from Steam (Shift+Tab, or the ESC
//         menu's button), or share the lobby's code.
//   Join: accept the invite in Steam (with the game running), right-click a friend in the game
//         → "Oyuna katıl", or type the host's code in the lobby.
// Steam not running (or no Steam DLL): everything here is off and the LAN game is unchanged.
public class SteamHub : MonoBehaviour
{
    public const uint AppId = 480;
    private const string HostKey = "muavin_host";

    private static SteamHub instance;
    public static bool Available { get; private set; }
    public static CSteamID Lobby { get; private set; } = CSteamID.Nil;
    public static bool InLobby => Lobby != CSteamID.Nil;
    public static string LobbyCode => InLobby ? Lobby.m_SteamID.ToString() : "";
    public static string LastError { get; private set; } = "";

    private Callback<GameLobbyJoinRequested_t> joinRequested;
    private CallResult<LobbyCreated_t> lobbyCreated;
    private CallResult<LobbyEnter_t> lobbyEntered;
    private int maxPlayers = 4;

    // Before the scene: the menus it builds ask whether Steam is there.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Create()
    {
        GameObject root = new GameObject("SteamHub");
        DontDestroyOnLoad(root);
        instance = root.AddComponent<SteamHub>();
    }

    private void Awake()
    {
        try
        {
            Available = SteamAPI.Init();
            if (!Available)
                LastError = "Steam açık değil (ya da giriş yapılmamış).";
        }
        catch (Exception e)
        {
            Available = false;
            LastError = "Steam kitaplığı yüklenemedi.";
            Debug.LogWarning($"[Steam] {e.Message}");
        }
        if (!Available)
            return;
        joinRequested = Callback<GameLobbyJoinRequested_t>.Create(request => JoinLobby(request.m_steamIDLobby));
        lobbyCreated = CallResult<LobbyCreated_t>.Create(OnLobbyCreated);
        lobbyEntered = CallResult<LobbyEnter_t>.Create(OnLobbyEntered);
        Debug.Log($"[Steam] {SteamFriends.GetPersonaName()} olarak bağlı (App ID {AppId}).");
    }

    private void Start()
    {
        // Launched by Steam from an invite: +connect_lobby <id>.
        string[] args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "+connect_lobby" && ulong.TryParse(args[i + 1], out ulong lobby))
                JoinLobby(new CSteamID(lobby));
        }
    }

    private void Update()
    {
        if (Available)
            SteamAPI.RunCallbacks();
    }

    private void OnApplicationQuit()
    {
        if (!Available)
            return;
        LeaveLobby();
        SteamAPI.Shutdown();
    }

    // --- Hosting ---

    // A game of one's own, carried by Steam, and a friends-only lobby for it.
    public static bool HostGame()
    {
        if (instance == null || !Available)
            return false;
        NetworkManager network = NetworkManager.Singleton;
        if (network == null || network.IsListening)
            return false;
        UseSteamTransport(network, 0);
        NetworkGameManager game = network.GetComponent<NetworkGameManager>();
        game?.SetRoomPassword(string.Empty);
        instance.maxPlayers = game != null ? game.MaxPlayers : 4;
        network.NetworkConfig.ConnectionData = NetworkGameManager.BuildPayload(string.Empty);
        if (!network.StartHost())
        {
            LastError = "Steam oyunu başlatılamadı.";
            return false;
        }
        instance.lobbyCreated.Set(SteamMatchmaking.CreateLobby(ELobbyType.k_ELobbyTypeFriendsOnly, instance.maxPlayers));
        return true;
    }

    private void OnLobbyCreated(LobbyCreated_t result, bool failed)
    {
        if (failed || result.m_eResult != EResult.k_EResultOK)
        {
            TripHud.Toast("Steam lobisi kurulamadı - davet edemezsin, ama kodla da katılınamaz.", WorldIcons.Kind.Warning);
            return;
        }
        Lobby = new CSteamID(result.m_ulSteamIDLobby);
        SteamMatchmaking.SetLobbyData(Lobby, HostKey, SteamUser.GetSteamID().m_SteamID.ToString());
        SteamFriends.SetRichPresence("connect", $"+connect_lobby {LobbyCode}");
        GUIUtility.systemCopyBuffer = LobbyCode;
        TripHud.Toast($"Steam odası hazır. Arkadaşlarını davet et (ESC menüsü ya da Shift+Tab). Kod: {LobbyCode} (panoya kopyalandı)", WorldIcons.Kind.Success);
    }

    // The Steam friends list over the game (needs the Steam overlay).
    public static void InviteFriends()
    {
        if (Available && InLobby)
            SteamFriends.ActivateGameOverlayInviteDialog(Lobby);
    }

    // --- Joining ---

    public static bool JoinByCode(string code)
    {
        if (!Available || !ulong.TryParse((code ?? "").Trim(), out ulong id))
            return false;
        JoinLobby(new CSteamID(id));
        return true;
    }

    private static void JoinLobby(CSteamID lobby)
    {
        if (instance == null || !Available)
            return;
        NetworkManager network = NetworkManager.Singleton;
        if (network != null && network.IsListening)
        {
            TripHud.Toast("Zaten bir oyundasın - katılmak için önce ana menüye dön.", WorldIcons.Kind.Info);
            return;
        }
        instance.lobbyEntered.Set(SteamMatchmaking.JoinLobby(lobby));
    }

    private void OnLobbyEntered(LobbyEnter_t result, bool failed)
    {
        if (failed || result.m_EChatRoomEnterResponse != (uint)EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess)
        {
            MainMenu.ReportJoinProblem("Steam odasına girilemedi (kod yanlış ya da oda kapanmış).");
            return;
        }
        var lobby = new CSteamID(result.m_ulSteamIDLobby);
        if (!ulong.TryParse(SteamMatchmaking.GetLobbyData(lobby, HostKey), out ulong host))
        {
            SteamMatchmaking.LeaveLobby(lobby);
            MainMenu.ReportJoinProblem("Bu Steam odası bir Muavin oyunu değil.");
            return;
        }
        if (host == SteamUser.GetSteamID().m_SteamID)
            return; // our own room
        Lobby = lobby;
        NetworkManager network = NetworkManager.Singleton;
        if (network == null)
            return;
        UseSteamTransport(network, host);
        network.NetworkConfig.ConnectionData = NetworkGameManager.BuildPayload(string.Empty);
        if (!network.StartClient())
        {
            LeaveLobby();
            MainMenu.ReportJoinProblem("Steam üzerinden bağlanılamadı.");
            return;
        }
        MainMenu.ShowJoining();
    }

    public static void LeaveLobby()
    {
        if (!Available || !InLobby)
            return;
        SteamMatchmaking.LeaveLobby(Lobby);
        SteamFriends.ClearRichPresence();
        Lobby = CSteamID.Nil;
    }

    // The NetworkManager talking over Steam from now on (the scene's own manager comes back with
    // the UnityTransport after going back to the title).
    private static void UseSteamTransport(NetworkManager network, ulong host)
    {
        if (!network.TryGetComponent(out SteamTransport transport))
            transport = network.gameObject.AddComponent<SteamTransport>();
        transport.HostSteamId = host;
        network.NetworkConfig.NetworkTransport = transport;
    }

    public static bool IsSteamGame
    {
        get
        {
            NetworkManager network = NetworkManager.Singleton;
            return network != null && network.IsListening && network.NetworkConfig.NetworkTransport is SteamTransport;
        }
    }

    // A LAN game (MultiplayerMenu): back on the UnityTransport, even after a Steam join that
    // failed without the scene being reloaded.
    public static void UseLanTransport(NetworkManager network)
    {
        if (network != null && network.TryGetComponent(out UnityTransport lan))
            network.NetworkConfig.NetworkTransport = lan;
    }
}
