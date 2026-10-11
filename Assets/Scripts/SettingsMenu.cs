using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

// Two panels on one canvas:
//   ESC - the game's settings (mouse, volumes, the sound output and the microphone, first-person
//         field of view, third-person camera distance) with resume, the controls card, back to
//         the main menu and quit;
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
    private Button graphicsButton;
    private Button shaderRecordButton;
    private Button perfButton;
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

    private Button inviteButton;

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
        AudioDevices.SetMasterVolume(savedVolume);

        Setup(sensitivitySlider, 0.1f, 10f, savedSensitivity, OnSensitivityChanged);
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
        if (headBobButton != null)
        {
            // The graphics quality (GraphicsQuality): Düşük / Orta / Yüksek, in turn.
            graphicsButton = Instantiate(headBobButton.gameObject, headBobButton.transform.parent).GetComponent<Button>();
            graphicsButton.transform.SetSiblingIndex(headBobButton.transform.GetSiblingIndex());
            graphicsButton.onClick.RemoveAllListeners();
            graphicsButton.onClick.AddListener(() => { GraphicsQuality.Cycle(); UpdateLabels(); });
        }
        namesButton?.onClick.AddListener(() => { PlayerNetInfo.ShowNames = !PlayerNetInfo.ShowNames; UpdateLabels(); });
        settingsCard = settingsRoot.transform.Find("SettingsCard") as RectTransform;
        AddDeviceButtons();
        playerList = PlayerListPanel.Build(settingsRoot.transform, new Vector2(320f, 0f), new Vector2(600f, 880f));
        resumeButton?.onClick.AddListener(CloseAll);
        controlsButton?.onClick.AddListener(() => { CloseAll(); ControlsHelp.Show(); });
        if (controlsButton != null)
        {
            // In a Steam game: the friends list to invite from, and the room's code to share.
            inviteButton = Instantiate(controlsButton.gameObject, controlsButton.transform.parent).GetComponent<Button>();
            inviteButton.transform.SetSiblingIndex(controlsButton.transform.GetSiblingIndex() + 1);
            inviteButton.onClick.RemoveAllListeners();
            inviteButton.onClick.AddListener(() =>
            {
                GUIUtility.systemCopyBuffer = SteamHub.LobbyCode;
                SteamHub.InviteFriends();
                TripHud.Toast($"Steam oda kodu panoya kopyalandı: {SteamHub.LobbyCode}", WorldIcons.Kind.Info);
            });
            inviteButton.gameObject.SetActive(false);
        }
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
        RelabelPowerButtons();
        AddDevExtras();
        // Taller than the screen (900 high): the rows scroll inside the card instead of running
        // off its bottom.
        MakeScrollable(devRoot.transform.Find("DevCard") as RectTransform, 840f);
        MakeScrollable(settingsCard, 860f); // with the Steam button it may not fit either
        UpdateLabels();
    }

    // The sound devices (AudioDevices), under the volumes: a click goes to the next one. The
    // microphone's row shows its level while the card is open - to see it hears you.
    private Button outputButton, inputButton;

    private void AddDeviceButtons()
    {
        if (headBobButton == null || effectsSlider == null || settingsCard == null)
            return;
        Transform row = effectsSlider.transform;
        while (row.parent != null && row.parent != settingsCard)
            row = row.parent;
        if (row.parent != settingsCard)
            return;
        outputButton = CloneButton(headBobButton, "");
        outputButton.transform.SetSiblingIndex(row.GetSiblingIndex() + 1);
        outputButton.onClick.AddListener(() =>
        {
            var devices = AudioDevices.Outputs;
            int at = devices.FindIndex(device => device.Id == AudioDevices.OutputId); // -1: Windows' default
            AudioDevices.SelectOutput(at + 1 < devices.Count ? devices[at + 1].Id : "");
            UpdateLabels();
        });
        inputButton = CloneButton(headBobButton, "");
        inputButton.transform.SetSiblingIndex(outputButton.transform.GetSiblingIndex() + 1);
        inputButton.onClick.AddListener(() =>
        {
            string[] devices = AudioDevices.Inputs;
            if (devices.Length == 0)
                return;
            int at = System.Array.IndexOf(devices, AudioDevices.InputDevice);
            AudioDevices.SelectInput(devices[(at + 1) % devices.Length]);
            UpdateLabels();
        });
    }

    private static string Short(string name, int most = 34) => name.Length <= most ? name : name.Substring(0, most - 1) + "…";

    private void UpdateDeviceLabels()
    {
        Text output = outputButton != null ? outputButton.GetComponentInChildren<Text>() : null;
        if (output != null)
            output.text = $"Ses çıkışı: {Short(AudioDevices.OutputName)}";
        Text input = inputButton != null ? inputButton.GetComponentInChildren<Text>() : null;
        if (input != null)
        {
            string device = AudioDevices.InputDevice;
            int bars = Mathf.RoundToInt(AudioDevices.MicLevel * 8f);
            input.text = device == null ? "Mikrofon: bulunamadı"
                : $"Mikrofon: {Short(device, 28)}  <color=#6BE38A>{new string('|', bars)}</color><color=#555A66>{new string('|', 8 - bars)}</color>";
        }
    }

    // The scene's panel was built with "Güç -%20 / +%25": now 100 hp and 100 Nm at a time.
    private void RelabelPowerButtons()
    {
        foreach ((DevCommands.Command command, string label) in new[] { (DevCommands.Command.PowerDown, "-100 hp / -100 Nm"), (DevCommands.Command.PowerUp, "+100 hp / +100 Nm") })
        {
            int i = (int)command;
            Text text = i < commandButtons.Length && commandButtons[i] != null ? commandButtons[i].GetComponentInChildren<Text>() : null;
            if (text != null)
                text.text = label;
        }
    }

    // Tools added after the scene's panel was built: snow, and the road's events.
    private void AddDevExtras()
    {
        if (weatherButtons.Length > 0 && weatherButtons[weatherButtons.Length - 1] != null)
        {
            Button snow = CloneButton(weatherButtons[weatherButtons.Length - 1], "Karlı");
            snow.onClick.AddListener(() => WorldEnvironment.Instance?.SetWeatherServerRpc((byte)WorldEnvironment.Weather.Snowy));
        }
        Button template = commandButtons.Length > 0 ? commandButtons[commandButtons.Length - 1] : null;
        if (template == null)
            return;
        Transform row = template.transform.parent;
        AddCommandRow(row, (DevCommands.Command.AccidentAhead, "Kaza (ileride)"), (DevCommands.Command.BreakdownAhead, "Arıza (ileride)"));
        AddCommandRow(row, (DevCommands.Command.RoadsideStopAhead, "Ara durak (ileride)"), (DevCommands.Command.LosePassenger, "Yolcu kaybolsun"));
        AddCommandRow(row, (DevCommands.Command.SkipAhead, "10 km ileri"), (DevCommands.Command.OtherRoute, "Diğer güzergâh"));
        AddCommandRow(row, (DevCommands.Command.PassengerTrouble, "Yolcu olayı"), (DevCommands.Command.TollAhead, "Gişe (ileride)"));
        AddCommandRow(row, (DevCommands.Command.SummonCarHatch, "Şimşek GTi getir"), (DevCommands.Command.SummonCarCoupe, "Kartal GT getir"));
        AddCommandRow(row, (DevCommands.Command.SummonCarRally, "Boran RS getir"));

        // Recording the shaders a play-through uses, to make them in advance (ShaderWarmup).
        Transform shaderRow = Instantiate(row.gameObject, row.parent).transform;
        shaderRow.SetSiblingIndex(row.GetSiblingIndex() + 1);
        Button[] shaderButtons = shaderRow.GetComponentsInChildren<Button>(true);
        for (int i = 0; i < shaderButtons.Length; i++)
        {
            shaderButtons[i].onClick.RemoveAllListeners();
            shaderButtons[i].gameObject.SetActive(i == 0);
        }
        if (shaderButtons.Length > 0)
        {
            shaderRecordButton = shaderButtons[0];
            shaderRecordButton.onClick.AddListener(() => { ShaderWarmup.ToggleRecording(); UpdateLabels(); });
        }

        // The game measured from start to stop, the report written to a file (PerfCapture) -
        // works in a build.
        Transform perfRow = Instantiate(row.gameObject, row.parent).transform;
        perfRow.SetSiblingIndex(shaderRow.GetSiblingIndex() + 1);
        Button[] perfButtons = perfRow.GetComponentsInChildren<Button>(true);
        for (int i = 0; i < perfButtons.Length; i++)
        {
            perfButtons[i].onClick.RemoveAllListeners();
            perfButtons[i].gameObject.SetActive(i == 0);
        }
        if (perfButtons.Length > 0)
        {
            perfButton = perfButtons[0];
            perfButton.onClick.AddListener(() => { PerfCapture.Toggle(); UpdateLabels(); });
        }
    }

    // A copy of the row 'like' (its buttons relabelled, wired to these commands), after the rows.
    private static void AddCommandRow(Transform like, params (DevCommands.Command command, string label)[] buttons)
    {
        Transform row = Instantiate(like.gameObject, like.parent).transform;
        row.SetSiblingIndex(like.GetSiblingIndex() + 1);
        Button[] copies = row.GetComponentsInChildren<Button>(true);
        for (int i = 0; i < copies.Length; i++)
        {
            copies[i].onClick.RemoveAllListeners();
            if (i >= buttons.Length)
            {
                copies[i].gameObject.SetActive(false);
                continue;
            }
            DevCommands.Command command = buttons[i].command;
            copies[i].onClick.AddListener(() => DevCommands.Instance?.Run(command));
            Text label = copies[i].GetComponentInChildren<Text>();
            if (label != null)
                label.text = buttons[i].label;
        }
    }

    private static Button CloneButton(Button like, string label)
    {
        Button copy = Instantiate(like.gameObject, like.transform.parent).GetComponent<Button>();
        copy.onClick.RemoveAllListeners();
        Text text = copy.GetComponentInChildren<Text>();
        if (text != null)
            text.text = label;
        return copy;
    }

    // The card keeps its size up to maxHeight; its rows go into a scrolling list inside it.
    private static void MakeScrollable(RectTransform card, float maxHeight)
    {
        if (card == null || card.sizeDelta.y <= maxHeight || !card.TryGetComponent(out VerticalLayoutGroup layout))
            return;
        RectOffset padding = layout.padding;
        float spacing = layout.spacing;
        var rows = new System.Collections.Generic.List<Transform>();
        foreach (Transform child in card)
            rows.Add(child);
        DestroyImmediate(layout);
        card.sizeDelta = new Vector2(card.sizeDelta.x, maxHeight);

        var viewport = new GameObject("Viewport", typeof(RectTransform), typeof(Image), typeof(RectMask2D)).GetComponent<RectTransform>();
        viewport.SetParent(card, false);
        viewport.anchorMin = Vector2.zero;
        viewport.anchorMax = Vector2.one;
        viewport.offsetMin = new Vector2(padding.left, padding.bottom);
        viewport.offsetMax = new Vector2(-padding.right, -padding.top);
        viewport.GetComponent<Image>().color = new Color(0f, 0f, 0f, 0f); // catches the scroll wheel

        var content = new GameObject("Content", typeof(RectTransform)).GetComponent<RectTransform>();
        content.SetParent(viewport, false);
        content.anchorMin = new Vector2(0f, 1f);
        content.anchorMax = new Vector2(1f, 1f);
        content.pivot = new Vector2(0.5f, 1f);
        content.sizeDelta = Vector2.zero;
        VerticalLayoutGroup list = content.gameObject.AddComponent<VerticalLayoutGroup>();
        list.spacing = spacing;
        list.childAlignment = TextAnchor.UpperCenter;
        list.childForceExpandHeight = false;
        list.childForceExpandWidth = true;
        list.childControlHeight = true;
        list.childControlWidth = true;
        content.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        foreach (Transform row in rows)
            row.SetParent(content, false);

        ScrollRect scroll = card.gameObject.AddComponent<ScrollRect>();
        scroll.viewport = viewport;
        scroll.content = content;
        scroll.horizontal = false;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.scrollSensitivity = 40f;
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
            // The skill tree or a ticket on screen: ESC closes that, it doesn't open this over it.
            else if (!SkillTreeMenu.CloseIfOpen() && !TicketMenu.CloseIfOpen()
                     && !MainMenu.Visible && !GarageMenu.Visible && GarageMenu.ClosedFrame != Time.frameCount
                     && !LiveryEditor.Visible && LiveryEditor.ClosedFrame != Time.frameCount)
                OpenSettings();
        }
        if (keyboard != null && keyboard.pKey.wasPressedThisFrame && InGame && !MainMenu.Visible && !UiFocus.Typing)
        {
            if (devRoot.activeSelf)
                CloseAll();
            else if (settingsRoot.activeSelf || !UiFocus.MenuOpen) // not over the skill tree, a ticket, the garage
                Open(devRoot);
        }

        if (devRoot.activeSelf)
            RefreshDevTools();
        if (settingsRoot.activeSelf)
            UpdateDeviceLabels(); // the microphone's level, live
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
        if (root == settingsRoot)
        {
            AudioDevices.RefreshOutputs(); // a headset plugged in since
            AudioDevices.StartMicPreview();
        }
        else
            AudioDevices.StopMicPreview();
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
        // The in-game buttons only in the game - and the players beside the settings.
        mainMenuButton?.gameObject.SetActive(InGame);
        if (inviteButton != null)
        {
            bool steam = InGame && SteamHub.IsSteamGame && SteamHub.InLobby;
            inviteButton.gameObject.SetActive(steam);
            Text label = inviteButton.GetComponentInChildren<Text>();
            if (steam && label != null)
                label.text = $"Steam'den davet et (kod: {SteamHub.LobbyCode})";
        }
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
        AudioDevices.StopMicPreview();
        settingsRoot.SetActive(false);
        devRoot.SetActive(false);
        // Back to the game - unless something under it still wants the mouse (the trip report).
        if (InGame && !UiFocus.MenuOpen)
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
        AudioDevices.SetMasterVolume(value);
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
        Text shaderLabel = shaderRecordButton != null ? shaderRecordButton.GetComponentInChildren<Text>() : null;
        if (shaderLabel != null)
            shaderLabel.text = ShaderWarmup.Recording ? "Shader kaydını bitir (kaydediliyor...)" : "Shader kaydı başlat";
        Text perfLabel = perfButton != null ? perfButton.GetComponentInChildren<Text>() : null;
        if (perfLabel != null)
            perfLabel.text = PerfCapture.Running ? "Performans ölçümünü bitir (ölçülüyor...)" : "Performans ölçümü başlat";
        Text graphicsLabel = graphicsButton != null ? graphicsButton.GetComponentInChildren<Text>() : null;
        if (graphicsLabel != null)
            graphicsLabel.text = $"Grafik kalitesi: {GraphicsQuality.Name(GraphicsQuality.Current)}";
        Text headBobLabel = headBobButton != null ? headBobButton.GetComponentInChildren<Text>() : null;
        if (headBobLabel != null)
            headBobLabel.text = $"Kafa sallanması: {(PlayerController.HeadBob ? "Açık" : "Kapalı")}";
        Text namesLabel = namesButton != null ? namesButton.GetComponentInChildren<Text>() : null;
        if (namesLabel != null)
            namesLabel.text = $"Oyuncu isimleri: {(PlayerNetInfo.ShowNames ? "Açık" : "Kapalı")}";
        UpdateDeviceLabels();
    }

    // The previous / next bus of the catalog into service now (the host's: it's put in the
    // fleet too). At the terminal before setting off the boarding starts over with it.
    private static void DevCycleBus(int step)
    {
        Vehicle bus = Vehicle.ServiceBus;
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
            Vehicle bus = Vehicle.ServiceBus;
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
