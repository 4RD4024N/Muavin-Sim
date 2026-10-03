using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

// Two panels on one canvas:
//   ESC - the game's settings (mouse, volumes, first-person field of view, third-person camera
//         distance) with resume, the controls card, back to the main menu and quit;
//   P   - the developer tools (weather and time, career, bus and road shortcuts, FPS).
public class SettingsMenu : MonoBehaviour
{
    private const string SensitivityPrefKey = "Settings.MouseSensitivity";
    private const string VolumePrefKey = "Settings.MasterVolume";

    public static SettingsMenu Instance { get; private set; }

    [Header("Settings (ESC)")]
    [SerializeField] private GameObject settingsRoot;
    [SerializeField] private Slider sensitivitySlider;
    [SerializeField] private Text sensitivityValueText;
    [SerializeField] private Slider volumeSlider;
    [SerializeField] private Text volumeValueText;
    [SerializeField] private Slider musicSlider;
    [SerializeField] private Text musicValueText;
    [SerializeField] private Slider effectsSlider;
    [SerializeField] private Text effectsValueText;
    [SerializeField] private Slider fovSlider;
    [SerializeField] private Text fovValueText;
    [SerializeField] private Slider distanceSlider;
    [SerializeField] private Text distanceValueText;
    [SerializeField] private Button headBobButton;
    [SerializeField] private Button namesButton;
    [SerializeField] private Button resumeButton;
    [SerializeField] private Button controlsButton;
    [SerializeField] private Button mainMenuButton;
    [SerializeField] private Button quitButton;

    [Header("Developer tools (P)")]
    [SerializeField] private GameObject devRoot;
    [SerializeField] private Text fpsText;
    [SerializeField] private Text positionText;
    [SerializeField] private Button resetPositionButton;
    [SerializeField] private Button devCloseButton;
    // The world (WorldEnvironment): sunny / cloudy / rainy, the hour, how fast time runs.
    [SerializeField] private Text environmentText;
    [SerializeField] private Button[] weatherButtons = new Button[0];
    [SerializeField] private Slider hourSlider;
    [SerializeField] private Button[] speedButtons = new Button[0];
    private static readonly float[] TimeSpeeds = { 1f, 10f, 60f, 0f };
    // Career (this machine's): +1000 / +10000 / -1000 TL; level +1 / -1 / a fresh start.
    [SerializeField] private Text careerText;
    [SerializeField] private Button[] moneyButtons = new Button[0];
    [SerializeField] private Button[] levelButtons = new Button[0];
    // The bus in service, any of the catalog (no buying, no level needed), and a whole new game.
    [SerializeField] private Text busText;
    [SerializeField] private Button[] busButtons = new Button[0];
    private float resetArmedUntil = -1f;
    private static readonly int[] MoneySteps = { 1000, 10000, -1000 };
    // The bus and the road (the server's): one per DevCommands.Command, in its order.
    [SerializeField] private Button[] commandButtons = new Button[0];

    // In a game, everyone playing beside the settings (PlayerListPanel).
    private PlayerListPanel playerList;
    private RectTransform settingsCard;

    private float fpsTimer;
    private int fpsFrames;
    private float fps;

    public static bool AnyOpen => Instance != null && (Instance.settingsRoot.activeSelf || Instance.devRoot.activeSelf);

    private void Awake()
    {
        Instance = this;
        settingsRoot.SetActive(false);
        devRoot.SetActive(false);

        float savedSensitivity = PlayerPrefs.GetFloat(SensitivityPrefKey, 3f);
        float savedVolume = PlayerPrefs.GetFloat(VolumePrefKey, 1f);
        AudioListener.volume = savedVolume;

        Setup(sensitivitySlider, 0.5f, 10f, savedSensitivity, OnSensitivityChanged);
        Setup(volumeSlider, 0f, 1f, savedVolume, OnVolumeChanged);
        Setup(musicSlider, 0f, 1f, GameAudio.MusicVolume, value => { GameAudio.MusicVolume = value; UpdateLabels(); });
        Setup(effectsSlider, 0f, 1f, GameAudio.EffectsVolume, value => { GameAudio.EffectsVolume = value; UpdateLabels(); });
        Setup(fovSlider, 50f, 100f, PlayerController.FieldOfView, value =>
        {
            PlayerController.FieldOfView = Mathf.Round(value);
            GetLocalPlayer()?.ApplyViewSettings();
            UpdateLabels();
        });
        Setup(distanceSlider, 0.6f, 2f, PlayerController.CameraDistance, value =>
        {
            PlayerController.CameraDistance = value;
            GetLocalPlayer()?.ApplyViewSettings();
            UpdateLabels();
        });
        if (fovSlider != null)
            fovSlider.wholeNumbers = true;

        headBobButton?.onClick.AddListener(() => { PlayerController.HeadBob = !PlayerController.HeadBob; UpdateLabels(); });
        namesButton?.onClick.AddListener(() => { PlayerNetInfo.ShowNames = !PlayerNetInfo.ShowNames; UpdateLabels(); });
        settingsCard = settingsRoot.transform.Find("SettingsCard") as RectTransform;
        playerList = PlayerListPanel.Build(settingsRoot.transform, new Vector2(320f, 0f), new Vector2(600f, 880f));
        resumeButton?.onClick.AddListener(CloseAll);
        controlsButton?.onClick.AddListener(() => { CloseAll(); ControlsHelp.Show(); });
        mainMenuButton?.onClick.AddListener(() => { CloseAll(); MainMenu.ReturnToMainMenu(); });
        quitButton?.onClick.AddListener(Application.Quit);

        resetPositionButton?.onClick.AddListener(OnResetPositionClicked);
        devCloseButton?.onClick.AddListener(CloseAll);
        for (int i = 0; i < weatherButtons.Length; i++)
        {
            byte weather = (byte)i;
            weatherButtons[i]?.onClick.AddListener(() => WorldEnvironment.Instance?.SetWeatherServerRpc(weather));
        }
        for (int i = 0; i < speedButtons.Length && i < TimeSpeeds.Length; i++)
        {
            float speed = TimeSpeeds[i];
            speedButtons[i]?.onClick.AddListener(() => WorldEnvironment.Instance?.SetTimeScaleServerRpc(speed));
        }
        for (int i = 0; i < moneyButtons.Length && i < MoneySteps.Length; i++)
        {
            int amount = MoneySteps[i];
            moneyButtons[i]?.onClick.AddListener(() => CareerProgress.DevAddMoney(amount));
        }
        if (levelButtons.Length > 0)
            levelButtons[0]?.onClick.AddListener(() => CareerProgress.DevChangeLevel(1));
        if (levelButtons.Length > 1)
            levelButtons[1]?.onClick.AddListener(() => CareerProgress.DevChangeLevel(-1));
        if (levelButtons.Length > 2)
            levelButtons[2]?.onClick.AddListener(OnResetGame);
        if (busButtons.Length > 0)
            busButtons[0]?.onClick.AddListener(() => DevCycleBus(-1));
        if (busButtons.Length > 1)
            busButtons[1]?.onClick.AddListener(() => DevCycleBus(1));
        for (int i = 0; i < commandButtons.Length; i++)
        {
            var command = (DevCommands.Command)i;
            commandButtons[i]?.onClick.AddListener(() => DevCommands.Instance?.Run(command));
        }
        if (hourSlider != null)
        {
            hourSlider.minValue = 0f;
            hourSlider.maxValue = 24f;
            hourSlider.onValueChanged.AddListener(value => WorldEnvironment.Instance?.SetHourServerRpc(value));
        }
        UpdateLabels();
    }

    private static void Setup(Slider slider, float min, float max, float value, UnityEngine.Events.UnityAction<float> changed)
    {
        if (slider == null)
            return;
        slider.minValue = min;
        slider.maxValue = max;
        slider.SetValueWithoutNotify(value);
        slider.onValueChanged.AddListener(changed);
    }

    private void Update()
    {
        fpsFrames++;
        fpsTimer += Time.unscaledDeltaTime;
        if (fpsTimer >= 0.5f)
        {
            fps = fpsFrames / fpsTimer;
            fpsFrames = 0;
            fpsTimer = 0f;
        }

        Keyboard keyboard = Keyboard.current;
        if (keyboard != null && keyboard.escapeKey.wasPressedThisFrame)
        {
            if (devRoot.activeSelf || settingsRoot.activeSelf)
                CloseAll();
            else if (!MainMenu.Visible && !GarageMenu.Visible && GarageMenu.ClosedFrame != Time.frameCount)
                OpenSettings();
        }
        if (keyboard != null && keyboard.pKey.wasPressedThisFrame && InGame && !MainMenu.Visible)
        {
            if (devRoot.activeSelf)
                CloseAll();
            else
                Open(devRoot);
        }

        if (devRoot.activeSelf)
            RefreshDevTools();
    }

    private static bool InGame => NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening;

    // From the main menu or ESC.
    public static void OpenSettings()
    {
        if (Instance != null)
            Instance.Open(Instance.settingsRoot);
    }

    private void Open(GameObject root)
    {
        settingsRoot.SetActive(root == settingsRoot);
        devRoot.SetActive(root == devRoot);
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
        // The in-game buttons only in the game - and the players beside the settings.
        mainMenuButton?.gameObject.SetActive(InGame);
        playerList.gameObject.SetActive(InGame);
        if (settingsCard != null)
            settingsCard.anchoredPosition = new Vector2(InGame ? -310f : 0f, 0f);
        PlayerController local = GetLocalPlayer();
        if (local != null && sensitivitySlider != null)
            sensitivitySlider.SetValueWithoutNotify(local.MouseSensitivity);
        UpdateLabels();
    }

    private void CloseAll()
    {
        settingsRoot.SetActive(false);
        devRoot.SetActive(false);
        if (InGame && !MainMenu.Visible)
        {
            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;
        }
    }

    private void OnSensitivityChanged(float value)
    {
        PlayerPrefs.SetFloat(SensitivityPrefKey, value);
        SaveVault.Commit(soon: true);
        PlayerController local = GetLocalPlayer();
        if (local != null)
            local.MouseSensitivity = value;
        UpdateLabels();
    }

    private void OnVolumeChanged(float value)
    {
        AudioListener.volume = value;
        PlayerPrefs.SetFloat(VolumePrefKey, value);
        SaveVault.Commit(soon: true);
        UpdateLabels();
    }

    private void OnResetPositionClicked()
    {
        GetLocalPlayer()?.ResetPosition();
    }

    private void UpdateLabels()
    {
        if (sensitivityValueText != null && sensitivitySlider != null)
            sensitivityValueText.text = $"Fare hassasiyeti: {sensitivitySlider.value:0.0}";
        if (volumeValueText != null && volumeSlider != null)
            volumeValueText.text = $"Ana ses: %{Mathf.RoundToInt(volumeSlider.value * 100f)}";
        if (musicValueText != null)
            musicValueText.text = $"Müzik ve radyo: %{Mathf.RoundToInt(GameAudio.MusicVolume * 100f)}";
        if (effectsValueText != null)
            effectsValueText.text = $"Efekt sesleri: %{Mathf.RoundToInt(GameAudio.EffectsVolume * 100f)}";
        if (fovValueText != null)
            fovValueText.text = $"Görüş açısı (FPS): {PlayerController.FieldOfView:0}°";
        if (distanceValueText != null)
            distanceValueText.text = $"Kamera uzaklığı (TPS): x{PlayerController.CameraDistance:0.00}";
        Text headBobLabel = headBobButton != null ? headBobButton.GetComponentInChildren<Text>() : null;
        if (headBobLabel != null)
            headBobLabel.text = $"Kafa sallanması: {(PlayerController.HeadBob ? "Açık" : "Kapalı")}";
        Text namesLabel = namesButton != null ? namesButton.GetComponentInChildren<Text>() : null;
        if (namesLabel != null)
            namesLabel.text = $"Oyuncu isimleri: {(PlayerNetInfo.ShowNames ? "Açık" : "Kapalı")}";
    }

    // The previous / next bus of the catalog into service now (the host's: it's put in the
    // fleet too). At the terminal before setting off the boarding starts over with it.
    private static void DevCycleBus(int step)
    {
        Vehicle bus = FindAnyObjectByType<Vehicle>();
        TripManager trip = TripManager.Instance;
        if (bus == null || !bus.IsSpawned || trip == null)
            return;
        if (!bus.IsServer)
        {
            TripHud.Toast("Otobüsü sadece oyunu kuran değiştirebilir.", WorldIcons.Kind.Info);
            return;
        }
        int count = BusCatalog.All.Length;
        int index = ((bus.BusModel + step) % count + count) % count;
        Fleet.DevGrant(index);
        trip.DevForceBus(index);
    }

    // Two presses within 3 s: money, level, skills, buses and the guide from scratch (the
    // profile's name and company kept), and back to the title.
    private void OnResetGame()
    {
        Text label = levelButtons.Length > 2 && levelButtons[2] != null ? levelButtons[2].GetComponentInChildren<Text>() : null;
        if (Time.unscaledTime > resetArmedUntil)
        {
            resetArmedUntil = Time.unscaledTime + 3f;
            if (label != null)
                label.text = "Emin misin? Tekrar bas";
            return;
        }
        resetArmedUntil = -1f;
        if (label != null)
            label.text = "Oyunu sıfırla";
        CareerProgress.NewCareer();
        CloseAll();
        MainMenu.ReturnToMainMenu();
    }

    private void RefreshDevTools()
    {
        if (resetArmedUntil > 0f && Time.unscaledTime > resetArmedUntil && levelButtons.Length > 2 && levelButtons[2] != null)
        {
            resetArmedUntil = -1f;
            Text label = levelButtons[2].GetComponentInChildren<Text>();
            if (label != null)
                label.text = "Oyunu sıfırla";
        }
        if (busText != null)
        {
            Vehicle bus = FindAnyObjectByType<Vehicle>();
            BusCatalog.Spec spec = bus != null && bus.IsSpawned ? bus.Spec : BusCatalog.Get(Fleet.Active);
            int index = bus != null && bus.IsSpawned ? bus.BusModel : Fleet.Active;
            busText.text = $"Otobüs: {index + 1}/{BusCatalog.All.Length} {spec.name} - {spec.seats} koltuk, {spec.horsepower:0} hp, {spec.topKmh:0} km/s";
        }
        if (fpsText != null)
            fpsText.text = $"FPS: {fps:0}";

        if (careerText != null)
        {
            int level = CareerProgress.Level;
            careerText.text = $"Seviye {level} ({CareerProgress.Xp}/{CareerProgress.XpForLevel(level + 1)} XP) - Kasa: {CareerProgress.Money} TL";
        }

        WorldEnvironment world = WorldEnvironment.Instance;
        if (world != null && world.IsSpawned)
        {
            if (environmentText != null)
            {
                string speed = world.TimeScale <= 0f ? "durdu" : $"x{world.TimeScale:0}";
                environmentText.text = $"Saat {world.ClockText} ({speed}) - Hava: {WorldEnvironment.WeatherName(world.CurrentWeather)}";
            }
            if (hourSlider != null)
                hourSlider.SetValueWithoutNotify(world.Hour);
        }

        if (positionText == null)
            return;
        PlayerController local = GetLocalPlayer();
        if (local == null)
        {
            positionText.text = "Konum: (oyuncu yok)";
            return;
        }
        Vector3 pos = local.transform.position;
        positionText.text = $"Konum: ({pos.x:0.0}, {pos.y:0.0}, {pos.z:0.0})";
    }

    private static PlayerController GetLocalPlayer()
    {
        NetworkManager networkManager = NetworkManager.Singleton;
        if (networkManager == null || networkManager.LocalClient == null || networkManager.LocalClient.PlayerObject == null)
            return null;
        return networkManager.LocalClient.PlayerObject.GetComponent<PlayerController>();
    }
}
