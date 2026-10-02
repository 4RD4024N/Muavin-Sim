using System;
using System.Text;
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

        OnPasswordToggleChanged(roomPasswordToggle != null && roomPasswordToggle.isOn);
        ShowBrowsePanel();

        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
    }

    private void OnEnable()
    {
        if (NetworkManager.Singleton == null)
            return;

        NetworkManager.Singleton.OnClientConnectedCallback += OnClientConnected;
        NetworkManager.Singleton.OnClientDisconnectCallback += OnClientDisconnected;
    }

    private void OnDisable()
    {
        if (NetworkManager.Singleton == null)
            return;

        NetworkManager.Singleton.OnClientConnectedCallback -= OnClientConnected;
        NetworkManager.Singleton.OnClientDisconnectCallback -= OnClientDisconnected;
    }

    private void Update()
    {
        RefreshBroadcastPlayerCount();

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
        if (visible)
            ShowBrowsePanel();
    }

    // A game of one's own from the title screen: hosted, not advertised on the LAN, no password.
    public bool StartPrivateHost()
    {
        NetworkManager networkManager = NetworkManager.Singleton;
        if (networkManager == null || networkManager.IsListening)
            return false;
        networkManager.GetComponent<NetworkGameManager>()?.SetRoomPassword(string.Empty);
        networkManager.NetworkConfig.ConnectionData = Array.Empty<byte>();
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
        if (joinPasswordInput != null) joinPasswordInput.text = string.Empty;
    }

    private void OnPasswordToggleChanged(bool isOn)
    {
        if (roomPasswordInput != null)
            roomPasswordInput.interactable = isOn;
    }

    private void OnStartHostingClicked()
    {
        NetworkManager networkManager = NetworkManager.Singleton;
        if (networkManager == null)
            return;

        string roomName = roomNameInput != null && !string.IsNullOrWhiteSpace(roomNameInput.text)
            ? roomNameInput.text.Trim()
            : "Muavin odası";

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
        networkManager.NetworkConfig.ConnectionData = string.IsNullOrEmpty(passwordHash)
            ? Array.Empty<byte>()
            : Encoding.UTF8.GetBytes(passwordHash);

        if (!networkManager.StartHost())
        {
            SetStatus("Oda açılamadı.");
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

        for (int i = roomListContent.childCount - 1; i >= 0; i--)
            Destroy(roomListContent.GetChild(i).gameObject);

        foreach (RoomInfo room in discoveryClient.Rooms)
            CreateRoomRow(room);
    }

    private void CreateRoomRow(RoomInfo room)
    {
        GameObject row = new GameObject(room.Name + "Row", typeof(RectTransform), typeof(Image));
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

        string nameLabel = room.HasPassword ? room.Name + " (Locked)" : room.Name;
        CreateRowLabel(row.transform, nameLabel, 170f);
        CreateRowLabel(row.transform, $"{room.PlayerCount}/{room.MaxPlayers}", 55f);
        CreateRowLabel(row.transform, $"{room.Ping} ms", 55f);

        Button joinButton = CreateSmallButton(row.transform, "Katıl", 70f);
        bool isFull = room.PlayerCount >= room.MaxPlayers;
        joinButton.interactable = !isFull;

        RoomInfo capturedRoom = room;
        joinButton.onClick.AddListener(() => OnJoinClicked(capturedRoom));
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

        transport.SetConnectionData(room.Address, room.Port);
        networkManager.NetworkConfig.ConnectionData = string.IsNullOrEmpty(passwordHash)
            ? Array.Empty<byte>()
            : Encoding.UTF8.GetBytes(passwordHash);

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
        SetStatus(string.IsNullOrEmpty(reason) ? "Odaya bağlanılamadı." : reason);
        ShowBrowsePanel();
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
