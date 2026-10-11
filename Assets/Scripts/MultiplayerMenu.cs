using System;
using System.Collections.Generic;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using UnityEngine;
using UnityEngine.UI;

// Replaces typing a host's raw IP address: players browse a live LAN server list
// (built from RoomDiscoveryClient) and pick a room to join, or create their own
// room with a name and an optional password.
public class MultiplayerMenu : MonoBehaviour
{
    private const float RowRefreshInterval = 0.5f;
    private const int RoomNameLimit = 32;
    private const ushort DefaultGamePort = 7777;

    [SerializeField] private GameObject panelRoot;
    [SerializeField] private RoomDiscoveryClient discoveryClient;
    [SerializeField] private GameObject browsePanel;
    [SerializeField] private GameObject createPanel;
    [SerializeField] private GameObject passwordPromptPanel;
    [SerializeField] private Transform roomListContent;
    [SerializeField] private Text statusText;
    [SerializeField] private Button openCreatePanelButton;
    [SerializeField] private Button backFromCreateButton;
    [SerializeField] private InputField roomNameInput;
    [SerializeField] private Toggle roomPasswordToggle;
    [SerializeField] private InputField roomPasswordInput;
    [SerializeField] private Button startHostingButton;
    [SerializeField] private InputField joinPasswordInput;
    [SerializeField] private Button confirmJoinPasswordButton;
    [SerializeField] private Button cancelJoinPasswordButton;

    private RoomInfo pendingJoinRoom;
    private bool joinInProgress;
    private float rowRefreshTimer;
    private NetworkManager subscribedManager;
    private string failureMessage;
    private InputField directAddressInput;

    private void Awake()
    {
        if (roomPasswordToggle != null)
            roomPasswordToggle.onValueChanged.AddListener(OnPasswordToggleChanged);
        if (openCreatePanelButton != null)
            openCreatePanelButton.onClick.AddListener(ShowCreatePanel);
        if (backFromCreateButton != null)
            backFromCreateButton.onClick.AddListener(ShowBrowsePanel);
        if (startHostingButton != null)
            startHostingButton.onClick.AddListener(OnStartHostingClicked);
        if (confirmJoinPasswordButton != null)
            confirmJoinPasswordButton.onClick.AddListener(OnConfirmJoinPassword);
        if (cancelJoinPasswordButton != null)
            cancelJoinPasswordButton.onClick.AddListener(CancelJoinPassword);

        if (roomNameInput != null)
            roomNameInput.characterLimit = RoomNameLimit;

        BuildDirectJoinRow();
        OnPasswordToggleChanged(roomPasswordToggle != null && roomPasswordToggle.isOn);
        ShowBrowsePanel();

        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
    }

    private void OnEnable() => Subscribe();

    private void OnDisable() => Unsubscribe();

    // NetworkManager.Singleton may not be set yet when this enables (sibling Awake order isn't
    // guaranteed), so the callbacks are attached to whichever manager is current, as soon as
    // there is one.
    private void Subscribe()
    {
        NetworkManager networkManager = NetworkManager.Singleton;
        if (networkManager == subscribedManager)
            return;
        Unsubscribe();
        if (networkManager == null)
            return;
        networkManager.OnClientConnectedCallback += OnClientConnected;
        networkManager.OnClientDisconnectCallback += OnClientDisconnected;
        subscribedManager = networkManager;
    }

    private void Unsubscribe()
    {
        if (subscribedManager != null)
        {
            subscribedManager.OnClientConnectedCallback -= OnClientConnected;
            subscribedManager.OnClientDisconnectCallback -= OnClientDisconnected;
        }
        subscribedManager = null;
    }

    private void Update()
    {
        Subscribe();
        RefreshBroadcastPlayerCount();
        RefreshSteamRow();

        if (discoveryClient == null || browsePanel == null || !browsePanel.activeInHierarchy)
            return;

        rowRefreshTimer += Time.unscaledDeltaTime;
        if (rowRefreshTimer < RowRefreshInterval)
            return;

        rowRefreshTimer = 0f;
        RefreshRoomList();
    }

    // Keeps the room's advertised player count live for anyone still browsing the
    // server list, including after this menu is hidden for the local host.
    private void RefreshBroadcastPlayerCount()
    {
        NetworkManager networkManager = NetworkManager.Singleton;
        if (networkManager == null || !networkManager.IsHost)
            return;

        RoomBroadcastService broadcastService = networkManager.GetComponent<RoomBroadcastService>();
        if (broadcastService != null)
            broadcastService.SetPlayerCount(networkManager.ConnectedClientsIds.Count);
    }

    // The title screen (MainMenu) shows the lobby only when Multiplayer is chosen.
    public void SetVisible(bool visible)
    {
        if (panelRoot != null)
            panelRoot.SetActive(visible);
        if (!visible)
            return;
        ShowBrowsePanel();
        // Why the last join failed, kept until the lobby is shown again.
        if (!string.IsNullOrEmpty(failureMessage))
            SetStatus(failureMessage);
        failureMessage = null;
    }

    // From MainMenu, when a join it was showing the loading screen for fell through.
    public void ReportJoinFailure(string reason)
    {
        joinInProgress = false;
        pendingJoinRoom = null;
        failureMessage = string.IsNullOrEmpty(reason) ? "Odaya bağlanılamadı." : reason;
    }

    // A game of one's own from the title screen: hosted, not advertised on the LAN, no password.
    public bool StartPrivateHost()
    {
        NetworkManager networkManager = NetworkManager.Singleton;
        if (networkManager == null || networkManager.IsListening)
            return false;
        networkManager.GetComponent<NetworkGameManager>()?.SetRoomPassword(string.Empty);
        SteamHub.UseLanTransport(networkManager);
        networkManager.NetworkConfig.ConnectionData = NetworkGameManager.BuildPayload(string.Empty);
        if (!networkManager.StartHost())
            return false;
        joinInProgress = false;
        CloseMenuForGameplay();
        return true;
    }

    private void ShowBrowsePanel()
    {
        SetStatus(string.Empty);
        if (browsePanel != null) browsePanel.SetActive(true);
        if (createPanel != null) createPanel.SetActive(false);
        if (passwordPromptPanel != null) passwordPromptPanel.SetActive(false);
        RefreshRoomList();
    }

    private void ShowCreatePanel()
    {
        if (browsePanel != null) browsePanel.SetActive(false);
        if (createPanel != null) createPanel.SetActive(true);
        if (passwordPromptPanel != null) passwordPromptPanel.SetActive(false);
    }

    private void ShowPasswordPrompt()
    {
        if (browsePanel != null) browsePanel.SetActive(false);
        if (createPanel != null) createPanel.SetActive(false);
        if (passwordPromptPanel != null) passwordPromptPanel.SetActive(true);
        if (joinPasswordInput != null)
        {
            joinPasswordInput.text = string.Empty;
            // A room joined by address may or may not have a password.
            if (joinPasswordInput.placeholder is Text hint)
                hint.text = pendingJoinRoom != null && !pendingJoinRoom.HasPassword ? "Şifre (yoksa boş bırak)" : "Şifre";
        }
    }

    private void OnPasswordToggleChanged(bool isOn)
    {
        if (roomPasswordInput != null)
            roomPasswordInput.interactable = isOn;
    }

    private void OnStartHostingClicked() => StartLinePicker.Ask(StartHostingRoom); // the line first

    private void StartHostingRoom()
    {
        NetworkManager networkManager = NetworkManager.Singleton;
        if (networkManager == null)
            return;

        string roomName = roomNameInput != null && !string.IsNullOrWhiteSpace(roomNameInput.text)
            ? roomNameInput.text.Trim()
            : "Muavin odası";
        if (roomName.Length > RoomNameLimit)
            roomName = roomName.Substring(0, RoomNameLimit);

        bool wantsPassword = roomPasswordToggle != null && roomPasswordToggle.isOn;
        string password = roomPasswordInput != null ? roomPasswordInput.text : string.Empty;
        string passwordHash = wantsPassword && !string.IsNullOrEmpty(password)
            ? PasswordUtility.Hash(password)
            : string.Empty;

        NetworkGameManager gameManager = networkManager.GetComponent<NetworkGameManager>();
        RoomBroadcastService broadcastService = networkManager.GetComponent<RoomBroadcastService>();
        UnityTransport transport = networkManager.GetComponent<UnityTransport>();

        if (gameManager != null)
            gameManager.SetRoomPassword(passwordHash);

        // The host also runs its own connection through the approval check, so give
        // it the same payload it expects from joiners or it would reject itself.
        networkManager.NetworkConfig.ConnectionData = NetworkGameManager.BuildPayload(passwordHash);

        if (networkManager.IsListening)
            return;
        SteamHub.UseLanTransport(networkManager);
        if (!networkManager.StartHost())
        {
            ushort port = transport != null ? transport.ConnectionData.Port : DefaultGamePort;
            SetStatus($"Oda açılamadı - {port} portunu başka bir program (ya da açık kalmış başka bir oyun penceresi) kullanıyor olabilir.");
            return;
        }

        if (broadcastService != null && transport != null && gameManager != null)
        {
            broadcastService.Configure(roomName, !string.IsNullOrEmpty(passwordHash), gameManager.MaxPlayers, transport.ConnectionData.Port);
            broadcastService.BeginBroadcasting();
        }

        // StartHost() invokes OnClientConnectedCallback synchronously for the host's
        // own client, but only if this component's OnEnable already subscribed to it
        // (order relative to NetworkManager.Awake setting Singleton isn't guaranteed).
        // Close explicitly here so the create panel always vanishes once hosting begins.
        joinInProgress = false;
        CloseMenuForGameplay();
    }

    private void RefreshRoomList()
    {
        if (roomListContent == null || discoveryClient == null)
            return;

        // Rows are updated in place, not rebuilt: a row destroyed between pressing and
        // releasing its Katıl button would swallow the click.
        var gone = new List<string>();
        foreach (KeyValuePair<string, RoomRow> pair in roomRows)
        {
            if (pair.Value.Root == null || !discoveryClient.RoomsByKey.ContainsKey(pair.Key))
                gone.Add(pair.Key);
        }
        foreach (string key in gone)
        {
            if (roomRows[key].Root != null)
                Destroy(roomRows[key].Root);
            roomRows.Remove(key);
        }

        foreach (KeyValuePair<string, RoomInfo> pair in discoveryClient.RoomsByKey)
        {
            if (!roomRows.TryGetValue(pair.Key, out RoomRow row))
            {
                row = CreateRoomRow(pair.Key);
                roomRows[pair.Key] = row;
            }
            RoomInfo room = pair.Value;
            row.Name.text = room.HasPassword ? room.Name + " (Şifreli)" : room.Name;
            row.Players.text = $"{room.PlayerCount}/{room.MaxPlayers}";
            row.Ping.text = $"{room.Ping} ms";
            row.Join.interactable = room.PlayerCount < room.MaxPlayers;
        }
    }

    private class RoomRow
    {
        public GameObject Root;
        public Text Name, Players, Ping;
        public Button Join;
    }

    private readonly Dictionary<string, RoomRow> roomRows = new Dictionary<string, RoomRow>();

    private RoomRow CreateRoomRow(string key)
    {
        GameObject row = new GameObject("RoomRow", typeof(RectTransform), typeof(Image));
        row.transform.SetParent(roomListContent, false);
        UiTheme.ApplyFieldStyle(row.GetComponent<Image>(), UiTheme.SurfaceRaised);

        LayoutElement rowLayout = row.AddComponent<LayoutElement>();
        rowLayout.preferredHeight = 36f;

        HorizontalLayoutGroup layout = row.AddComponent<HorizontalLayoutGroup>();
        layout.padding = new RectOffset(10, 10, 4, 4);
        layout.spacing = 8f;
        layout.childAlignment = TextAnchor.MiddleLeft;
        layout.childForceExpandHeight = true;
        layout.childForceExpandWidth = false;
        layout.childControlWidth = false;
        layout.childControlHeight = true;

        var made = new RoomRow
        {
            Root = row,
            Name = CreateRowLabel(row.transform, string.Empty, 170f),
            Players = CreateRowLabel(row.transform, string.Empty, 55f),
            Ping = CreateRowLabel(row.transform, string.Empty, 55f),
            Join = CreateSmallButton(row.transform, "Katıl", 70f),
        };
        made.Join.onClick.AddListener(() =>
        {
            // The room as last heard (address, password) at the moment of the click.
            if (discoveryClient != null && discoveryClient.RoomsByKey.TryGetValue(key, out RoomInfo room))
                OnJoinClicked(room);
        });
        return made;
    }

    private void OnJoinClicked(RoomInfo room)
    {
        if (room.HasPassword)
        {
            pendingJoinRoom = room;
            ShowPasswordPrompt();
            return;
        }

        BeginJoin(room, string.Empty);
    }

    private void OnConfirmJoinPassword()
    {
        if (pendingJoinRoom == null)
            return;

        string password = joinPasswordInput != null ? joinPasswordInput.text : string.Empty;
        BeginJoin(pendingJoinRoom, PasswordUtility.Hash(password));
    }

    private void CancelJoinPassword()
    {
        pendingJoinRoom = null;
        ShowBrowsePanel();
    }

    private void BeginJoin(RoomInfo room, string passwordHash)
    {
        NetworkManager networkManager = NetworkManager.Singleton;
        UnityTransport transport = networkManager != null ? networkManager.GetComponent<UnityTransport>() : null;
        if (networkManager == null || transport == null)
            return;

        // A second click while the first join is still connecting.
        if (networkManager.IsListening)
            return;

        SteamHub.UseLanTransport(networkManager);
        transport.SetConnectionData(room.Address, room.Port);
        networkManager.NetworkConfig.ConnectionData = NetworkGameManager.BuildPayload(passwordHash);

        pendingJoinRoom = null;
        joinInProgress = true;
        SetStatus($"{room.Name} odasına bağlanılıyor...");

        if (!networkManager.StartClient())
        {
            joinInProgress = false;
            SetStatus("Bağlantı başlatılamadı.");
            ShowBrowsePanel();
        }
    }

    private void OnClientConnected(ulong clientId)
    {
        if (NetworkManager.Singleton != null && clientId != NetworkManager.Singleton.LocalClientId)
            return;

        joinInProgress = false;
        CloseMenuForGameplay();
    }

    private void OnClientDisconnected(ulong clientId)
    {
        if (NetworkManager.Singleton != null && clientId != NetworkManager.Singleton.LocalClientId)
            return;

        if (!joinInProgress)
            return;

        joinInProgress = false;
        string reason = NetworkManager.Singleton != null ? NetworkManager.Singleton.DisconnectReason : string.Empty;
        ShowBrowsePanel(); // clears the status line, so the reason goes on after it
        SetStatus(string.IsNullOrEmpty(reason) ? "Odaya bağlanılamadı." : reason);
    }

    // --- Joining by address: over a VPN (Radmin, Hamachi, ZeroTier) or a forwarded port on
    // the internet, for when the room doesn't turn up in the list ---

    private void BuildDirectJoinRow()
    {
        if (browsePanel == null || directAddressInput != null)
            return;

        // Room for the extra row in the fixed-size panel.
        Transform scrollView = browsePanel.transform.Find("RoomScrollView");
        if (scrollView != null && scrollView.TryGetComponent(out LayoutElement scrollLayout))
            scrollLayout.preferredHeight = Mathf.Min(scrollLayout.preferredHeight, 210f); // room for the IP and Steam rows

        GameObject row = new GameObject("DirectJoinRow", typeof(RectTransform));
        row.transform.SetParent(browsePanel.transform, false);
        Transform buttonRow = browsePanel.transform.Find("ButtonRow");
        if (buttonRow != null)
            row.transform.SetSiblingIndex(buttonRow.GetSiblingIndex());
        row.GetComponent<RectTransform>().sizeDelta = new Vector2(0f, 36f);
        LayoutElement rowLayout = row.AddComponent<LayoutElement>();
        rowLayout.preferredHeight = 36f;
        HorizontalLayoutGroup layout = row.AddComponent<HorizontalLayoutGroup>();
        layout.spacing = 8f;
        layout.childForceExpandWidth = false;
        layout.childForceExpandHeight = true;
        layout.childControlWidth = true;
        layout.childControlHeight = true;

        directAddressInput = CreateAddressField(row.transform);
        Button connectButton = CreateSmallButton(row.transform, "IP ile katıl", 110f);
        connectButton.onClick.AddListener(OnDirectJoinClicked);
        BuildSteamRow(row.transform);
    }

    // --- Steam: a game with friends through Steam (SteamHub), no ports or addresses ---

    private InputField steamCodeInput;
    private Button steamHostButton, steamJoinButton;
    private bool steamShownAvailable;

    // Steam can come up after the menu was built: the row follows it.
    private void RefreshSteamRow()
    {
        if (steamCodeInput == null || steamShownAvailable == SteamHub.Available)
            return;
        steamShownAvailable = SteamHub.Available;
        if (steamCodeInput.placeholder is Text hint)
            hint.text = steamShownAvailable ? "Steam oda kodu" : "Steam kapalı";
        steamHostButton.interactable = steamJoinButton.interactable = steamCodeInput.interactable = steamShownAvailable;
    }

    private void BuildSteamRow(Transform after)
    {
        GameObject row = new GameObject("SteamRow", typeof(RectTransform));
        row.transform.SetParent(after.parent, false);
        row.transform.SetSiblingIndex(after.GetSiblingIndex() + 1);
        row.GetComponent<RectTransform>().sizeDelta = new Vector2(0f, 36f);
        row.AddComponent<LayoutElement>().preferredHeight = 36f;
        HorizontalLayoutGroup layout = row.AddComponent<HorizontalLayoutGroup>();
        layout.spacing = 8f;
        layout.childForceExpandWidth = false;
        layout.childForceExpandHeight = true;
        layout.childControlWidth = true;
        layout.childControlHeight = true;

        Button hostButton = CreateSmallButton(row.transform, "Steam ile oda kur", 150f);
        steamCodeInput = CreateAddressField(row.transform);
        if (steamCodeInput.placeholder is Text hint)
            hint.text = SteamHub.Available ? "Steam oda kodu" : "Steam kapalı";
        steamCodeInput.contentType = InputField.ContentType.IntegerNumber;
        steamCodeInput.characterLimit = 20;
        Button joinButton = CreateSmallButton(row.transform, "Steam ile katıl", 130f);

        hostButton.interactable = joinButton.interactable = steamCodeInput.interactable = SteamHub.Available;
        steamHostButton = hostButton;
        steamJoinButton = joinButton;
        steamShownAvailable = SteamHub.Available;
        hostButton.onClick.AddListener(() => StartLinePicker.Ask(() =>
        {
            if (SteamHub.HostGame())
            {
                joinInProgress = false;
                CloseMenuForGameplay();
            }
            else
            {
                SetStatus(string.IsNullOrEmpty(SteamHub.LastError) ? "Steam oyunu başlatılamadı." : SteamHub.LastError);
            }
        }));
        joinButton.onClick.AddListener(() =>
        {
            if (SteamHub.JoinByCode(steamCodeInput.text))
                SetStatus("Steam odasına bağlanılıyor...");
            else
                SetStatus("Arkadaşının verdiği Steam oda kodunu yaz (yalnızca rakamlar).");
        });
    }

    private void OnDirectJoinClicked()
    {
        string entry = directAddressInput != null ? directAddressInput.text.Trim() : string.Empty;
        if (!TryParseAddress(entry, out string address, out ushort port))
        {
            SetStatus("Geçerli bir adres yaz: ör. 26.12.34.56 ya da 26.12.34.56:7777");
            return;
        }

        // The address alone doesn't tell whether the room has a password: ask, blank for none.
        pendingJoinRoom = new RoomInfo { Name = entry, Address = address, Port = port, HasPassword = false };
        ShowPasswordPrompt();
    }

    // "1.2.3.4", "1.2.3.4:7777" or a host name (a dynamic DNS address), as an IPv4 address -
    // the transport only takes IP addresses.
    private static bool TryParseAddress(string entry, out string address, out ushort port)
    {
        address = entry;
        port = DefaultGamePort;
        if (string.IsNullOrEmpty(entry))
            return false;

        int colon = entry.LastIndexOf(':');
        if (colon > 0 && entry.IndexOf(':') == colon)
        {
            if (!ushort.TryParse(entry.Substring(colon + 1), out port) || port == 0)
                return false;
            address = entry.Substring(0, colon).Trim();
        }

        if (System.Net.IPAddress.TryParse(address, out System.Net.IPAddress parsed))
        {
            address = parsed.ToString();
            return parsed.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork;
        }

        try
        {
            foreach (System.Net.IPAddress candidate in System.Net.Dns.GetHostAddresses(address))
            {
                if (candidate.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                {
                    address = candidate.ToString();
                    return true;
                }
            }
        }
        catch (Exception)
        {
            // Unknown host: reported as an invalid address.
        }
        return false;
    }

    private static InputField CreateAddressField(Transform parent)
    {
        GameObject fieldObj = new GameObject("AddressField", typeof(RectTransform), typeof(Image));
        fieldObj.transform.SetParent(parent, false);
        LayoutElement layoutElement = fieldObj.AddComponent<LayoutElement>();
        layoutElement.flexibleWidth = 1f;
        UiTheme.ApplyFieldStyle(fieldObj.GetComponent<Image>(), UiTheme.SurfaceRaised);

        Text text = CreateFieldText(fieldObj.transform, "Text", UiTheme.TextPrimary, FontStyle.Normal);
        Text placeholder = CreateFieldText(fieldObj.transform, "Placeholder", UiTheme.TextMuted, FontStyle.Italic);
        placeholder.text = "IP adresi (ör. 26.12.34.56)";

        InputField inputField = fieldObj.AddComponent<InputField>();
        inputField.targetGraphic = fieldObj.GetComponent<Image>();
        inputField.textComponent = text;
        inputField.placeholder = placeholder;
        inputField.characterLimit = 64;
        return inputField;
    }

    private static Text CreateFieldText(Transform parent, string name, Color color, FontStyle style)
    {
        GameObject textObj = new GameObject(name, typeof(RectTransform));
        textObj.transform.SetParent(parent, false);
        RectTransform rect = textObj.GetComponent<RectTransform>();
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = new Vector2(8f, 4f);
        rect.offsetMax = new Vector2(-8f, -4f);

        Text text = textObj.AddComponent<Text>();
        text.font = UiTheme.Font;
        text.fontSize = 15;
        text.fontStyle = style;
        text.alignment = TextAnchor.MiddleLeft;
        text.color = color;
        text.supportRichText = false;
        return text;
    }

    private void CloseMenuForGameplay()
    {
        if (panelRoot != null)
            panelRoot.SetActive(false);

        Cursor.lockState = CursorLockMode.Locked;
        Cursor.visible = false;
    }

    private void SetStatus(string message)
    {
        if (statusText != null)
            statusText.text = message;
    }

    private static Text CreateRowLabel(Transform parent, string content, float width)
    {
        GameObject textObj = new GameObject("Label", typeof(RectTransform));
        textObj.transform.SetParent(parent, false);

        LayoutElement layoutElement = textObj.AddComponent<LayoutElement>();
        layoutElement.preferredWidth = width;

        Text text = textObj.AddComponent<Text>();
        text.font = UiTheme.Font;
        text.fontSize = 14;
        text.alignment = TextAnchor.MiddleLeft;
        text.color = UiTheme.TextPrimary;
        text.supportRichText = false; // room names are typed by other players
        text.text = content;

        return text;
    }

    private static Button CreateSmallButton(Transform parent, string label, float width)
    {
        GameObject buttonObj = new GameObject(label + "Button", typeof(RectTransform), typeof(Image));
        buttonObj.transform.SetParent(parent, false);

        LayoutElement layoutElement = buttonObj.AddComponent<LayoutElement>();
        layoutElement.preferredWidth = width;

        Button button = buttonObj.AddComponent<Button>();
        button.targetGraphic = buttonObj.GetComponent<Image>();
        UiTheme.ApplyButtonStyle(button, buttonObj.GetComponent<Image>());

        GameObject textObj = new GameObject("Text", typeof(RectTransform));
        textObj.transform.SetParent(buttonObj.transform, false);
        RectTransform textRect = textObj.GetComponent<RectTransform>();
        textRect.anchorMin = Vector2.zero;
        textRect.anchorMax = Vector2.one;
        textRect.sizeDelta = Vector2.zero;

        Text text = textObj.AddComponent<Text>();
        text.font = UiTheme.Font;
        text.fontSize = 14;
        text.alignment = TextAnchor.MiddleCenter;
        text.color = Color.white;
        text.text = label;

        return button;
    }
}
