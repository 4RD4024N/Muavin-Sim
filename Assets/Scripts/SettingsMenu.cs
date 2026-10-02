using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

public class SettingsMenu : MonoBehaviour
{
    private const string SensitivityPrefKey = "Settings.MouseSensitivity";
    private const string VolumePrefKey = "Settings.MasterVolume";

    [SerializeField] private GameObject panelRoot;
    [SerializeField] private Slider sensitivitySlider;
    [SerializeField] private Text sensitivityValueText;
    [SerializeField] private Slider volumeSlider;
    [SerializeField] private Text volumeValueText;
    [SerializeField] private Text fpsText;
    [SerializeField] private Text positionText;
    [SerializeField] private Button resetPositionButton;
    [SerializeField] private Button closeButton;
    // The world (WorldEnvironment): sunny / cloudy / rainy, the hour, how fast time runs.
    [SerializeField] private Text environmentText;
    [SerializeField] private Button[] weatherButtons = new Button[0];
    [SerializeField] private Slider hourSlider;
    [SerializeField] private Button[] speedButtons = new Button[0];
    private static readonly float[] TimeSpeeds = { 1f, 10f, 60f, 0f };

    private float fpsTimer;
    private int fpsFrames;
    private float fps;

    private void Awake()
    {
        panelRoot.SetActive(false);

        float savedSensitivity = PlayerPrefs.GetFloat(SensitivityPrefKey, 3f);
        float savedVolume = PlayerPrefs.GetFloat(VolumePrefKey, 1f);

        AudioListener.volume = savedVolume;

        if (sensitivitySlider != null)
        {
            sensitivitySlider.minValue = 0.5f;
            sensitivitySlider.maxValue = 10f;
            sensitivitySlider.value = savedSensitivity;
            sensitivitySlider.onValueChanged.AddListener(OnSensitivityChanged);
        }

        if (volumeSlider != null)
        {
            volumeSlider.minValue = 0f;
            volumeSlider.maxValue = 1f;
            volumeSlider.value = savedVolume;
            volumeSlider.onValueChanged.AddListener(OnVolumeChanged);
        }

        if (resetPositionButton != null)
            resetPositionButton.onClick.AddListener(OnResetPositionClicked);

        if (closeButton != null)
            closeButton.onClick.AddListener(CloseMenu);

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
        if (hourSlider != null)
        {
            hourSlider.minValue = 0f;
            hourSlider.maxValue = 24f;
            hourSlider.onValueChanged.AddListener(value => WorldEnvironment.Instance?.SetHourServerRpc(value));
        }

        UpdateSensitivityLabel(savedSensitivity);
        UpdateVolumeLabel(savedVolume);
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

        if (Keyboard.current != null && Keyboard.current.pKey.wasPressedThisFrame)
            ToggleMenu();

        if (panelRoot.activeSelf)
            RefreshDevTools();
    }

    private void ToggleMenu()
    {
        bool opening = !panelRoot.activeSelf;
        panelRoot.SetActive(opening);

        Cursor.lockState = opening ? CursorLockMode.None : CursorLockMode.Locked;
        Cursor.visible = opening;

        if (!opening)
            return;

        PlayerController local = GetLocalPlayer();
        if (local == null || sensitivitySlider == null)
            return;

        sensitivitySlider.SetValueWithoutNotify(local.MouseSensitivity);
        UpdateSensitivityLabel(local.MouseSensitivity);
    }

    private void CloseMenu()
    {
        panelRoot.SetActive(false);
        Cursor.lockState = CursorLockMode.Locked;
        Cursor.visible = false;
    }

    private void OnSensitivityChanged(float value)
    {
        UpdateSensitivityLabel(value);
        PlayerPrefs.SetFloat(SensitivityPrefKey, value);

        PlayerController local = GetLocalPlayer();
        if (local != null)
            local.MouseSensitivity = value;
    }

    private void OnVolumeChanged(float value)
    {
        UpdateVolumeLabel(value);
        AudioListener.volume = value;
        PlayerPrefs.SetFloat(VolumePrefKey, value);
    }

    private void OnResetPositionClicked()
    {
        PlayerController local = GetLocalPlayer();
        if (local != null)
            local.ResetPosition();
    }

    private void RefreshDevTools()
    {
        if (fpsText != null)
            fpsText.text = $"FPS: {fps:0}";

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
            positionText.text = "Position: (no local player)";
            return;
        }

        Vector3 pos = local.transform.position;
        positionText.text = $"Position: ({pos.x:0.0}, {pos.y:0.0}, {pos.z:0.0})";
    }

    private static PlayerController GetLocalPlayer()
    {
        NetworkManager networkManager = NetworkManager.Singleton;
        if (networkManager == null || networkManager.LocalClient == null || networkManager.LocalClient.PlayerObject == null)
            return null;

        return networkManager.LocalClient.PlayerObject.GetComponent<PlayerController>();
    }

    private void UpdateSensitivityLabel(float value)
    {
        if (sensitivityValueText != null)
            sensitivityValueText.text = $"Mouse Sensitivity: {value:0.0}";
    }

    private void UpdateVolumeLabel(float value)
    {
        if (volumeValueText != null)
            volumeValueText.text = $"Volume: {Mathf.RoundToInt(value * 100f)}%";
    }
}
