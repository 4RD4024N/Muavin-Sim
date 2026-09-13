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
