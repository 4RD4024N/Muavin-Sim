using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

// The title screen and the loading screen. On start (and back from a game) a camera circles
// the bus at the terminal under the title, with the menu music: Continue, New career (name and
// company - the company goes on the bus), Multiplayer (the LAN lobby, MultiplayerMenu),
// Settings (ESC's panel) and Quit. Starting or joining a game shows a loading screen with
// tips until the player is in and the trip is set up. Builds itself, persists across reloads.
public class MainMenu : MonoBehaviour
{
    private static MainMenu instance;
    public static bool Visible => instance != null && instance.state != State.Hidden;

    private enum State { Title, Profile, Lobby, Loading, Hidden }
    private State state = State.Hidden;

    internal static readonly string[] Tips = // also on the in-game loading screen (LoadingScreen)
    {
        "Yolcuların bagajlarını yüklemeden kalkma - otogarda bağaj bölmesinin kapağını yanına gidip E ile aç.",
        "Durağa yanaşırken sağ sinyal (X), kalkarken sol sinyal (Z) ver; yolcular fark eder.",
        "Retarder (fare tekerleği) yokuş aşağı frenleri korur ve yakıt yakmaz.",
        "Motoru 1100-1400 devirde tutmak en az yakıtı yakar.",
        "Çay isteyen yolcuyu bekletme: turuncu fincan ikonu bir isteği gösterir.",
        "Takografı unutma: 4,5 saat sürüşten sonra 45 dakika mola zorunlu.",
        "Yağmurda yol kayar, farlar ve silecekler kendiliğinden çalışır.",
        "Molada yolcu sayımı yapmadan yola çıkarsan birini geride bırakabilirsin.",
        "Yakıt otogarda ve mola tesisinde, otobüsün arkasındaki pompadan alınır.",
        "ESC ayarlar, H kontroller, T yetenek ağacı.",
        "Otogardaki OTOBÜS GALERİSİ'nden daha büyük ve güçlü otobüsler alabilirsin - büyük otobüs, uzun hatta daha çok bilet.",
        "Küçük otobüsün tek bagaj bölmesi var: bavulları öndeki bölmeye yerleştir.",
    };

    private Canvas canvas;
    private GameObject titleRoot, profileRoot, lobryBar, loadingRoot;
    private Text profileLine, profileWarning, loadingTip, loadingStatus;
    private RectTransform loadingFill;
    private InputField nameField, companyField;
    private Button continueButton;
    private Camera orbitCamera;
    private float orbitAngle;
    private float loadingStarted;
    private bool wasInGame;
    private static string droppedReason;
    private bool joining;
    private const float JoinGiveUpSeconds = 45f;
    private float tipTimer;
    private int tipIndex;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Create()
    {
        GameObject root = new GameObject("MainMenu");
        DontDestroyOnLoad(root);
        instance = root.AddComponent<MainMenu>();
        SceneManager.sceneLoaded += (_, _) => instance.ShowTitle();
    }

    private void Awake()
    {
        Build();
        ShowTitle();
    }

    // --- Back to the title from a game (ESC menu) ---

    // A join that SteamHub started (an invite, a code): the loading screen, from wherever we are.
    public static void ShowJoining()
    {
        if (instance == null)
            return;
        instance.joining = true;
        instance.BeginLoading();
    }

    // A Steam join that failed before connecting: why, in the lobby (or on the title).
    public static void ReportJoinProblem(string reason)
    {
        if (instance == null)
            return;
        MultiplayerMenu lobby = FindAnyObjectByType<MultiplayerMenu>(FindObjectsInactive.Include);
        if (instance.state == State.Lobby && lobby != null)
        {
            lobby.ReportJoinFailure(reason);
            instance.SetState(State.Lobby);
            return;
        }
        droppedReason = reason;
        if (instance.state == State.Title)
            instance.SetState(State.Title);
        else
            TripHud.Toast(reason, WorldIcons.Kind.Warning);
    }

    public static void ReturnToMainMenu()
    {
        if (instance != null)
            instance.StartCoroutine(instance.Return());
    }

    // The game's network manager shut down and gone first (a frame), then the scene reloaded -
    // it brings its own manager, which the old one would otherwise unregister as it dies.
    private System.Collections.IEnumerator Return()
    {
        SetState(State.Loading);
        loadingStatus.text = "Ana menüye dönülüyor...";
        SteamHub.LeaveLobby();
        NetworkManager manager = NetworkManager.Singleton;
        if (manager != null)
        {
            manager.Shutdown();
            Destroy(manager.gameObject);
        }
        yield return null;
        yield return null;
        SceneManager.LoadScene(SceneManager.GetActiveScene().name);
    }

    // A client whose game ended under it (kicked by the host, the host left, the connection
    // lost) goes back to the title instead of standing in a dead world.
    private void WatchConnection()
    {
        NetworkManager manager = NetworkManager.Singleton;
        bool inGame = manager != null && manager.IsListening;
        if (wasInGame && !inGame && state == State.Hidden)
        {
            string reason = manager != null ? manager.DisconnectReason : null;
            droppedReason = string.IsNullOrEmpty(reason) ? "Oyunla bağlantı koptu." : reason;
            ReturnToMainMenu();
        }
        wasInGame = inGame && state == State.Hidden;
    }

    // --- States ---

    private void ShowTitle()
    {
        if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening)
        {
            SetState(State.Hidden);
            return;
        }
        SetState(State.Title);
        GameAudio.PlayMusic(Resources.Load<AudioClip>("Audio/Music/MenuTheme"));
    }

    private void SetState(State next)
    {
        state = next;
        titleRoot.SetActive(next == State.Title);
        profileRoot.SetActive(next == State.Profile);
        lobryBar.SetActive(next == State.Lobby);
        loadingRoot.SetActive(next == State.Loading);
        canvas.enabled = next != State.Hidden;
        SetLobbyVisible(next == State.Lobby);
        bool menuCamera = next == State.Title || next == State.Profile || next == State.Lobby;
        SetOrbitCamera(menuCamera);
        if (next != State.Hidden)
        {
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }
        if (next == State.Title)
        {
            continueButton.gameObject.SetActive(PlayerProfile.Exists);
            profileLine.text = PlayerProfile.Exists
                ? $"Muavin <b>{PlayerProfile.Name}</b>  ·  {PlayerProfile.Company}  ·  Seviye {CareerProgress.Level}  ·  Kasa {CareerProgress.Money} TL  ·  {BusCatalog.Get(Fleet.Active).name}"
                : "Yeni bir kariyere başla";
            if (!string.IsNullOrEmpty(droppedReason))
            {
                profileLine.text = $"<color=#F0A040>{droppedReason}</color>\n" + profileLine.text;
                droppedReason = null;
            }
        }
    }

    private static void SetLobbyVisible(bool visible)
    {
        MultiplayerMenu lobby = FindAnyObjectByType<MultiplayerMenu>(FindObjectsInactive.Include);
        if (lobby != null)
            lobby.SetVisible(visible);
    }

    private void StartGame()
    {
        // The line first, on its own screen; the game only then (nobody stands about behind it).
        StartLinePicker.Ask(() =>
        {
            MultiplayerMenu lobby = FindAnyObjectByType<MultiplayerMenu>(FindObjectsInactive.Include);
            if (lobby == null || !lobby.StartPrivateHost())
                return;
            BeginLoading();
        });
    }

    private void BeginLoading()
    {
        GameAudio.StopMusic();
        loadingStarted = Time.unscaledTime;
        tipIndex = Random.Range(0, Tips.Length);
        loadingTip.text = Tips[tipIndex];
        tipTimer = 0f;
        SetState(State.Loading);
    }

    private void Update()
    {
        UpdateMenuEar();
        WatchConnection();
        switch (state)
        {
            case State.Title:
            case State.Profile:
            case State.Lobby:
                OrbitBus();
                // Joined (or hosted) from the lobby: on to loading.
                if (state == State.Lobby && NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening
                    && !NetworkManager.Singleton.ShutdownInProgress)
                {
                    joining = !NetworkManager.Singleton.IsServer;
                    BeginLoading();
                }
                break;
            case State.Loading:
                UpdateLoading();
                break;
        }
    }

    private void UpdateLoading()
    {
        float elapsed = Time.unscaledTime - loadingStarted;
        tipTimer += Time.unscaledDeltaTime;
        if (tipTimer > 4f)
        {
            tipTimer = 0f;
            tipIndex = (tipIndex + 1) % Tips.Length;
            loadingTip.text = Tips[tipIndex];
        }

        NetworkManager manager = NetworkManager.Singleton;
        bool player = manager != null && manager.LocalClient != null && manager.LocalClient.PlayerObject != null;
        bool trip = TripManager.Instance != null && TripManager.Instance.IsSpawned;
        float progress = Mathf.Clamp01((player ? 0.45f : elapsed * 0.1f) + (trip ? 0.35f : 0f) + Mathf.Clamp01((elapsed - 1f) / 2f) * 0.2f);
        loadingFill.anchorMax = new Vector2(progress, 1f);
        loadingStatus.text = !player ? "Otogara bağlanılıyor..." : !trip ? "Sefer hazırlanıyor..." : "Yolcular perona geliyor...";

        // In once the player is there (the trip a little later at most): never into a world
        // the player hasn't arrived in.
        if (player && (trip && elapsed > 3f || elapsed > 20f))
        {
            joining = false;
            SetState(State.Hidden);
            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;
            return;
        }

        // Connected but the world never came (a host that stopped answering mid-sync): give up.
        if (manager != null && manager.IsListening && !player && elapsed > JoinGiveUpSeconds)
        {
            manager.Shutdown();
            LoadingFailed("Oyun yüklenemedi - odayı kuran oyuncuyla bağlantı çok yavaş ya da koptu.");
            return;
        }

        if (manager == null || (!manager.IsListening && elapsed > 1f))
            LoadingFailed(manager != null ? manager.DisconnectReason : null); // the connection failed
    }

    // A join that fell through goes back to the lobby with the reason (wrong password, full
    // room, a different game version, nobody answering at that address); a game of one's own
    // back to the title.
    private void LoadingFailed(string reason)
    {
        SteamHub.LeaveLobby();
        bool wasJoining = joining;
        joining = false;
        if (string.IsNullOrEmpty(reason))
            reason = wasJoining
                ? "Odaya bağlanılamadı - oda kapanmış olabilir ya da güvenlik duvarı bağlantıyı engelliyor."
                : "Oyun başlatılamadı.";
        if (wasJoining)
        {
            MultiplayerMenu lobby = FindAnyObjectByType<MultiplayerMenu>(FindObjectsInactive.Include);
            if (lobby != null)
            {
                lobby.ReportJoinFailure(reason);
                SetState(State.Lobby);
                return;
            }
        }
        droppedReason = reason;
        ShowTitle();
    }

    // --- The camera circling the bus behind the title ---

    private void SetOrbitCamera(bool on)
    {
        if (on && orbitCamera == null)
        {
            // Its own root (not under this canvas, which moves itself about).
            GameObject cameraObject = new GameObject("MenuCamera");
            DontDestroyOnLoad(cameraObject);
            orbitCamera = cameraObject.AddComponent<Camera>();
            orbitCamera.depth = 50f;
            orbitCamera.fieldOfView = 50f;
            orbitCamera.farClipPlane = 1500f;
            menuEar = cameraObject.AddComponent<AudioListener>();
            orbitCamera.GetUniversalAdditionalCameraData().renderPostProcessing = true;
        }
        if (orbitCamera != null)
        {
            // Off, it stops drawing but keeps its ear until another camera has one (UpdateMenuEar):
            // between the menu and the player's own camera - hosting, joining, loading - there was
            // no listener at all, and Unity said so every frame.
            orbitCamera.gameObject.SetActive(true);
            orbitCamera.enabled = on;
            if (menuEar != null)
                menuEar.enabled = on || !OtherEarListening();
        }
    }

    private AudioListener menuEar;
    private float nextEarCheck;

    // Four times a second: the menu's ear on only while it's the menu or nobody else hears - the
    // player's camera taken over, or gone for a moment (a bus swapped under it).
    private void UpdateMenuEar()
    {
        if (menuEar == null || orbitCamera == null || orbitCamera.enabled || Time.unscaledTime < nextEarCheck)
            return;
        nextEarCheck = Time.unscaledTime + 0.25f;
        bool wanted = !OtherEarListening();
        if (menuEar.enabled != wanted)
            menuEar.enabled = wanted;
    }

    private bool OtherEarListening()
    {
        foreach (AudioListener ear in FindObjectsByType<AudioListener>())
        {
            if (ear != menuEar && ear.isActiveAndEnabled)
                return true;
        }
        return false;
    }

    private void OrbitBus()
    {
        if (orbitCamera == null)
            return;
        Vehicle bus = Vehicle.ServiceBus;
        Vector3 center = bus != null ? bus.transform.position + Vector3.up * 1.8f : Vector3.up * 2f;
        orbitAngle += Time.unscaledDeltaTime * 4f;
        Quaternion around = Quaternion.Euler(0f, orbitAngle, 0f);
        Vector3 offset = around * new Vector3(0f, 3.2f, -19f);
        orbitCamera.transform.SetPositionAndRotation(center + offset, Quaternion.LookRotation(center - (center + offset)));
    }

    // --- Building the screens ---

    private void Build()
    {
        canvas = gameObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 5; // under the settings panel (10), over the lobby (0)
        CanvasScaler scaler = gameObject.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;
        gameObject.AddComponent<GraphicRaycaster>();

        // Title
        titleRoot = Panel("Title", transform, Vector2.zero, Vector2.one, new Color(0, 0, 0, 0));
        GameObject shade = Panel("Shade", titleRoot.transform, new Vector2(0f, 0f), new Vector2(0.48f, 1f), new Color(0.02f, 0.03f, 0.05f, 0.72f));
        Label(shade.transform, "MUAVİN SİM", 112, FontStyle.Bold, TextAnchor.UpperLeft, new Vector2(0f, 1f), new Vector2(90f, -110f), new Vector2(900f, 140f), UiTheme.TextPrimary);
        Label(shade.transform, "Şehirlerarası otobüs muavinliği", 32, FontStyle.Normal, TextAnchor.UpperLeft, new Vector2(0f, 1f), new Vector2(96f, -250f), new Vector2(900f, 50f), UiTheme.Accent);
        profileLine = Label(shade.transform, "", 24, FontStyle.Normal, TextAnchor.UpperLeft, new Vector2(0f, 1f), new Vector2(96f, -310f), new Vector2(820f, 40f), UiTheme.TextMuted);
        float y = -420f;
        continueButton = MenuButton(shade.transform, "Devam Et", ref y, StartGameOrProfile);
        MenuButton(shade.transform, "Yeni Kariyer", ref y, () => SetState(State.Profile));
        MenuButton(shade.transform, "Çok Oyunculu", ref y, () =>
        {
            if (!PlayerProfile.Exists)
                PlayerProfile.Save("Muavin", "Anadolu Turizm");
            SetState(State.Lobby);
        });
        MenuButton(shade.transform, "Ayarlar", ref y, SettingsMenu.OpenSettings);
        MenuButton(shade.transform, "Çıkış", ref y, Application.Quit);
        Label(titleRoot.transform, "v0.9  ·  Ankara - Kırıkkale", 18, FontStyle.Normal, TextAnchor.LowerRight, new Vector2(1f, 0f), new Vector2(-24f, 18f), new Vector2(600f, 30f), UiTheme.TextMuted);

        // New career: name and company
        profileRoot = Panel("Profile", transform, Vector2.zero, Vector2.one, new Color(0.02f, 0.03f, 0.05f, 0.6f));
        GameObject card = Panel("Card", profileRoot.transform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), UiTheme.Background);
        RectTransform cardRect = (RectTransform)card.transform;
        cardRect.sizeDelta = new Vector2(720f, 560f);
        UiTheme.ApplyPanelStyle(card.GetComponent<Image>(), UiTheme.Background);
        Label(card.transform, "Yeni kariyer", 44, FontStyle.Bold, TextAnchor.UpperCenter, new Vector2(0.5f, 1f), new Vector2(0f, -36f), new Vector2(640f, 60f), UiTheme.TextPrimary);
        Label(card.transform, "Muavinin adı", 22, FontStyle.Normal, TextAnchor.UpperLeft, new Vector2(0.5f, 1f), new Vector2(0f, -130f), new Vector2(560f, 30f), UiTheme.TextMuted);
        nameField = Field(card.transform, new Vector2(0f, -170f), "Örn. Mehmet");
        Label(card.transform, "Otobüs firmasının adı (otobüsün üstüne yazılır)", 22, FontStyle.Normal, TextAnchor.UpperLeft, new Vector2(0.5f, 1f), new Vector2(0f, -250f), new Vector2(560f, 30f), UiTheme.TextMuted);
        companyField = Field(card.transform, new Vector2(0f, -290f), "Örn. Kırıkkale Ekspres");
        profileWarning = Label(card.transform, "", 20, FontStyle.Normal, TextAnchor.UpperCenter, new Vector2(0.5f, 1f), new Vector2(0f, -370f), new Vector2(600f, 50f), UiTheme.Warning);
        float py = -440f;
        Button start = MenuButton(card.transform, "Kariyere başla", ref py, () =>
        {
            CareerProgress.NewCareer(); // money, level, skills and buses from scratch
            PlayerProfile.Save(nameField.text, companyField.text);
            StartGame();
        }, centered: true);
        Button back = MenuButton(card.transform, "Geri", ref py, () => SetState(State.Title), centered: true);
        ((RectTransform)start.transform).anchoredPosition = new Vector2(-150f, -470f);
        ((RectTransform)back.transform).anchoredPosition = new Vector2(150f, -470f);
        ((RectTransform)start.transform).sizeDelta = ((RectTransform)back.transform).sizeDelta = new Vector2(260f, 60f);
        profileRoot.AddComponent<ProfileWarning>().Bind(() =>
            profileWarning.text = PlayerProfile.Exists ? $"Kayıtlı kariyer ({PlayerProfile.Name}, seviye {CareerProgress.Level}) silinip yeniden başlanacak." : "");

        // In the lobby: a way back
        lobryBar = Panel("LobbyBar", transform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Color(0, 0, 0, 0));
        float ly = -30f;
        Button lobbyBack = MenuButton(lobryBar.transform, "Ana menüye dön", ref ly, () => SetState(State.Title));
        RectTransform lobbyRect = (RectTransform)lobbyBack.transform;
        lobbyRect.anchorMin = lobbyRect.anchorMax = lobbyRect.pivot = new Vector2(0f, 1f);
        lobbyRect.anchoredPosition = new Vector2(30f, -30f);
        lobbyRect.sizeDelta = new Vector2(240f, 56f);

        // Loading
        loadingRoot = Panel("Loading", transform, Vector2.zero, Vector2.one, new Color(0.03f, 0.04f, 0.06f, 1f));
        Label(loadingRoot.transform, "MUAVİN SİM", 72, FontStyle.Bold, TextAnchor.MiddleCenter, new Vector2(0.5f, 0.5f), new Vector2(0f, 160f), new Vector2(1200f, 100f), UiTheme.TextPrimary);
        loadingStatus = Label(loadingRoot.transform, "", 26, FontStyle.Normal, TextAnchor.MiddleCenter, new Vector2(0.5f, 0.5f), new Vector2(0f, 40f), new Vector2(1200f, 40f), UiTheme.TextMuted);
        GameObject bar = Panel("Bar", loadingRoot.transform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), UiTheme.Surface);
        RectTransform barRect = (RectTransform)bar.transform;
        barRect.sizeDelta = new Vector2(700f, 14f);
        barRect.anchoredPosition = new Vector2(0f, -10f);
        UiTheme.ApplyFieldStyle(bar.GetComponent<Image>(), UiTheme.Surface);
        GameObject fill = Panel("Fill", bar.transform, Vector2.zero, new Vector2(0f, 1f), UiTheme.Accent);
        UiTheme.ApplyFieldStyle(fill.GetComponent<Image>(), UiTheme.Accent);
        loadingFill = (RectTransform)fill.transform;
        Label(loadingRoot.transform, "İPUCU", 20, FontStyle.Bold, TextAnchor.MiddleCenter, new Vector2(0.5f, 0f), new Vector2(0f, 250f), new Vector2(1200f, 30f), UiTheme.Accent);
        loadingTip = Label(loadingRoot.transform, "", 26, FontStyle.Normal, TextAnchor.UpperCenter, new Vector2(0.5f, 0f), new Vector2(0f, 150f), new Vector2(1300f, 80f), UiTheme.TextPrimary);
    }

    private void StartGameOrProfile()
    {
        if (PlayerProfile.Exists)
            StartGame();
        else
            SetState(State.Profile);
    }

    private static GameObject Panel(string name, Transform parent, Vector2 anchorMin, Vector2 anchorMax, Color color)
    {
        GameObject panel = new GameObject(name, typeof(RectTransform), typeof(Image));
        panel.transform.SetParent(parent, false);
        RectTransform rect = (RectTransform)panel.transform;
        rect.anchorMin = anchorMin;
        rect.anchorMax = anchorMax;
        rect.offsetMin = rect.offsetMax = Vector2.zero;
        Image image = panel.GetComponent<Image>();
        image.color = color;
        image.raycastTarget = color.a > 0.01f;
        return panel;
    }

    private static Text Label(Transform parent, string content, int size, FontStyle style, TextAnchor alignment, Vector2 anchor, Vector2 position, Vector2 box, Color color)
    {
        GameObject obj = new GameObject("Label", typeof(RectTransform));
        obj.transform.SetParent(parent, false);
        RectTransform rect = (RectTransform)obj.transform;
        rect.anchorMin = rect.anchorMax = anchor;
        rect.pivot = new Vector2(anchor.x, anchor.y);
        rect.anchoredPosition = position;
        rect.sizeDelta = box;
        Text text = obj.AddComponent<Text>();
        text.font = UiTheme.Font;
        text.fontSize = size;
        text.fontStyle = style;
        text.alignment = alignment;
        text.color = color;
        text.supportRichText = true;
        text.raycastTarget = false;
        text.text = content;
        return text;
    }

    private static Button MenuButton(Transform parent, string label, ref float y, UnityEngine.Events.UnityAction onClick, bool centered = false)
    {
        GameObject obj = new GameObject(label, typeof(RectTransform), typeof(Image), typeof(Button));
        obj.transform.SetParent(parent, false);
        RectTransform rect = (RectTransform)obj.transform;
        Vector2 anchor = centered ? new Vector2(0.5f, 1f) : new Vector2(0f, 1f);
        rect.anchorMin = rect.anchorMax = rect.pivot = anchor;
        rect.anchoredPosition = new Vector2(centered ? 0f : 96f, y);
        rect.sizeDelta = new Vector2(420f, 64f);
        Button button = obj.GetComponent<Button>();
        UiTheme.ApplyButtonStyle(button, obj.GetComponent<Image>());
        obj.GetComponent<Image>().color = new Color(0.16f, 0.2f, 0.28f, 0.92f);
        ColorBlock colors = button.colors;
        colors.highlightedColor = new Color(1.6f, 1.7f, 2f, 1f);
        button.colors = colors;
        Text text = Label(obj.transform, label, 28, FontStyle.Bold, TextAnchor.MiddleLeft, new Vector2(0f, 0.5f), new Vector2(28f, 0f), new Vector2(380f, 60f), UiTheme.TextPrimary);
        ((RectTransform)text.transform).pivot = new Vector2(0f, 0.5f);
        button.onClick.AddListener(onClick);
        y -= 80f;
        return button;
    }

    private static InputField Field(Transform parent, Vector2 position, string placeholder)
    {
        GameObject obj = new GameObject("Field", typeof(RectTransform), typeof(Image), typeof(InputField));
        obj.transform.SetParent(parent, false);
        RectTransform rect = (RectTransform)obj.transform;
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 1f);
        rect.anchoredPosition = position;
        rect.sizeDelta = new Vector2(560f, 56f);
        UiTheme.ApplyFieldStyle(obj.GetComponent<Image>(), UiTheme.SurfaceRaised);
        Text text = Label(obj.transform, "", 26, FontStyle.Normal, TextAnchor.MiddleLeft, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(520f, 50f), UiTheme.TextPrimary);
        text.supportRichText = false;
        Text hint = Label(obj.transform, placeholder, 26, FontStyle.Italic, TextAnchor.MiddleLeft, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(520f, 50f), UiTheme.TextMuted);
        InputField field = obj.GetComponent<InputField>();
        field.textComponent = text;
        field.placeholder = hint;
        field.characterLimit = 28;
        return field;
    }

    // Refreshes the overwrite warning whenever the profile card opens.
    private class ProfileWarning : MonoBehaviour
    {
        private System.Action refresh;
        public void Bind(System.Action action) => refresh = action;
        private void OnEnable() => refresh?.Invoke();
    }
}
