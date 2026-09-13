using System.IO;
using System.Reflection;
using Unity.Netcode;
using Unity.Netcode.Components;
using Unity.Netcode.Transports.UTP;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

public static class PlayerSceneSetup
{
    private const string PlayerPrefabPath = "Assets/Prefabs/Player.prefab";
    private const BindingFlags PrivateInstance = BindingFlags.NonPublic | BindingFlags.Instance;

    [MenuItem("Tools/Set Up Multiplayer Foundation")]
    public static void SetupPlayer()
    {
        AssetDatabase.ImportAsset("Assets/InputSystem_Actions.inputactions", ImportAssetOptions.ForceUpdate);
        AssetDatabase.Refresh();
        AssetDatabase.SaveAssets();

        const string scenePath = "Assets/Scenes/SampleScene.unity";
        Scene scene = EditorSceneManager.GetActiveScene();
        if (scene.path != scenePath)
            scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);

        if (GameObject.Find("Ground") == null)
        {
            GameObject ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
            ground.name = "Ground";
            ground.transform.position = Vector3.zero;
            ground.transform.localScale = new Vector3(5f, 1f, 5f);
        }

        // These used to be static scene objects for single-player testing.
        // Players are now spawned at runtime from the network prefab instead.
        DestroyIfExists("Player");
        DestroyIfExists("Main Camera");

        SetupInteractables();

        GameObject playerPrefab = BuildPlayerPrefab();
        Transform[] spawnPoints = SetupSpawnPoints();
        SetupNetworkManager(playerPrefab, spawnPoints);

        SetupEventSystem();
        SetupSettingsMenu();

        EditorSceneManager.MarkSceneDirty(scene);
        bool saved = EditorSceneManager.SaveScene(scene, scenePath);
        AssetDatabase.SaveAssets();

        if (!saved)
            Debug.LogError("Scene save failed.");

        Debug.Log("Multiplayer foundation setup complete.");
    }

    private static void DestroyIfExists(string name)
    {
        GameObject existing = GameObject.Find(name);
        if (existing != null)
            Object.DestroyImmediate(existing);
    }

    private static GameObject BuildPlayerPrefab()
    {
        GameObject player = new GameObject("Player");

        CharacterController controller = player.AddComponent<CharacterController>();
        controller.center = new Vector3(0f, 1f, 0f);
        controller.height = 2f;
        controller.radius = 0.5f;

        GameObject body = GameObject.CreatePrimitive(PrimitiveType.Capsule);
        body.name = "Body";
        body.transform.SetParent(player.transform, false);
        body.transform.localPosition = new Vector3(0f, 1f, 0f);
        Object.DestroyImmediate(body.GetComponent<CapsuleCollider>());

        GameObject cameraRig = new GameObject("CameraRig");
        cameraRig.transform.SetParent(player.transform, false);
        cameraRig.transform.localPosition = new Vector3(0f, 1.6f, 0f);

        GameObject camObj = new GameObject("Main Camera");
        camObj.tag = "MainCamera";
        Camera cam = camObj.AddComponent<Camera>();
        camObj.AddComponent<AudioListener>();
        camObj.transform.SetParent(cameraRig.transform, false);
        camObj.transform.localPosition = new Vector3(0f, 2f, -6f);
        camObj.transform.localEulerAngles = new Vector3(15f, 0f, 0f);

        // Only the owning client's rig gets enabled at runtime (see PlayerController.OnNetworkSpawn),
        // so remote players don't fight over Camera.main / AudioListener.
        cameraRig.SetActive(false);

        GameObject promptRoot = SetupInteractionPromptUI(player.transform, out Text promptText);

        player.AddComponent<NetworkObject>();
        NetworkTransform netTransform = player.AddComponent<NetworkTransform>();
        netTransform.AuthorityMode = NetworkTransform.AuthorityModes.Owner;

        var playerControllerType = typeof(PlayerController);
        var comp = player.AddComponent(playerControllerType);

        playerControllerType.GetField("cameraTransform", PrivateInstance)?.SetValue(comp, cam.transform);
        playerControllerType.GetField("visualBody", PrivateInstance)?.SetValue(comp, body.transform);
        playerControllerType.GetField("cameraRigRoot", PrivateInstance)?.SetValue(comp, cameraRig);
        playerControllerType.GetField("interactionPromptRoot", PrivateInstance)?.SetValue(comp, promptRoot);
        playerControllerType.GetField("interactionPromptText", PrivateInstance)?.SetValue(comp, promptText);

        Directory.CreateDirectory("Assets/Prefabs");
        GameObject prefab = PrefabUtility.SaveAsPrefabAsset(player, PlayerPrefabPath, out bool success);
        Object.DestroyImmediate(player);

        if (!success)
            Debug.LogError("Failed to save Player prefab.");

        return prefab;
    }

    private static GameObject SetupInteractionPromptUI(Transform parent, out Text promptText)
    {
        GameObject canvasObj = new GameObject("InteractionPromptCanvas");
        canvasObj.transform.SetParent(parent, false);
        Canvas canvas = canvasObj.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvasObj.AddComponent<CanvasScaler>();

        GameObject textObj = new GameObject("PromptText");
        textObj.transform.SetParent(canvasObj.transform, false);

        RectTransform rect = textObj.AddComponent<RectTransform>();
        rect.anchorMin = new Vector2(0.5f, 0.5f);
        rect.anchorMax = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = new Vector2(0f, -80f);
        rect.sizeDelta = new Vector2(400f, 40f);

        Text text = textObj.AddComponent<Text>();
        text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        text.fontSize = 24;
        text.alignment = TextAnchor.MiddleCenter;
        text.color = Color.white;
        text.text = "Interact";

        canvasObj.SetActive(false);
        promptText = text;
        return canvasObj;
    }

    private static void SetupInteractables()
    {
        DestroyIfExists("Interactables");

        GameObject root = new GameObject("Interactables");

        GameObject colorCube = GameObject.CreatePrimitive(PrimitiveType.Cube);
        colorCube.name = "InteractableCube_Color";
        colorCube.transform.SetParent(root.transform, false);
        colorCube.transform.position = new Vector3(4f, 0.5f, 2f);
        var colorToggle = colorCube.AddComponent<ColorToggleInteractable>();
        SetPrompt(colorToggle, "Press E to change color");

        GameObject rotateCube = GameObject.CreatePrimitive(PrimitiveType.Cube);
        rotateCube.name = "InteractableCube_Rotate";
        rotateCube.transform.SetParent(root.transform, false);
        rotateCube.transform.position = new Vector3(-4f, 0.5f, 2f);
        var rotateInteractable = rotateCube.AddComponent<RotateInteractable>();
        SetPrompt(rotateInteractable, "Press E to rotate");

        GameObject lamp = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        lamp.name = "InteractableLamp";
        lamp.transform.SetParent(root.transform, false);
        lamp.transform.position = new Vector3(0f, 1f, 5f);

        GameObject lampLightObj = new GameObject("Light");
        lampLightObj.transform.SetParent(lamp.transform, false);
        lampLightObj.transform.localPosition = Vector3.zero;
        Light lampLight = lampLightObj.AddComponent<Light>();
        lampLight.type = LightType.Point;
        lampLight.range = 8f;
        lampLight.intensity = 3f;
        lampLight.enabled = false;

        var lightToggle = lamp.AddComponent<LightToggleInteractable>();
        SetPrompt(lightToggle, "Press E to toggle light");
    }

    private static void SetPrompt(Interactable interactable, string prompt)
    {
        typeof(Interactable).GetField("prompt", PrivateInstance)?.SetValue(interactable, prompt);
    }

    private static Transform[] SetupSpawnPoints()
    {
        DestroyIfExists("SpawnPoints");

        GameObject root = new GameObject("SpawnPoints");
        Vector3[] positions =
        {
            new Vector3(6f, 1f, 0f),
            new Vector3(-6f, 1f, 0f),
            new Vector3(0f, 1f, 6f),
            new Vector3(0f, 1f, -6f),
        };

        var spawnPoints = new Transform[positions.Length];
        for (int i = 0; i < positions.Length; i++)
        {
            GameObject spawnPoint = new GameObject($"SpawnPoint_{i}");
            spawnPoint.transform.SetParent(root.transform, false);
            spawnPoint.transform.position = positions[i];
            spawnPoints[i] = spawnPoint.transform;
        }

        return spawnPoints;
    }

    private static void SetupNetworkManager(GameObject playerPrefab, Transform[] spawnPoints)
    {
        DestroyIfExists("NetworkManager");

        GameObject nmObj = new GameObject("NetworkManager");
        NetworkManager networkManager = nmObj.AddComponent<NetworkManager>();
        UnityTransport transport = nmObj.AddComponent<UnityTransport>();
        transport.SetConnectionData("127.0.0.1", 7777, "0.0.0.0");

        networkManager.NetworkConfig = new NetworkConfig
        {
            PlayerPrefab = playerPrefab,
            ConnectionApproval = true,
            NetworkTransport = transport,
        };

        NetworkGameManager gameManager = nmObj.AddComponent<NetworkGameManager>();
        typeof(NetworkGameManager).GetField("spawnPoints", PrivateInstance)?.SetValue(gameManager, spawnPoints);

        nmObj.AddComponent<NetworkBootstrap>();
    }

    private static void SetupEventSystem()
    {
        DestroyIfExists("EventSystem");

        GameObject eventSystemObj = new GameObject("EventSystem");
        eventSystemObj.AddComponent<EventSystem>();
        eventSystemObj.AddComponent<InputSystemUIInputModule>();
    }

    private static void SetupSettingsMenu()
    {
        DestroyIfExists("SettingsCanvas");

        GameObject canvasObj = new GameObject("SettingsCanvas");
        Canvas canvas = canvasObj.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvasObj.AddComponent<CanvasScaler>();
        canvasObj.AddComponent<GraphicRaycaster>();

        GameObject backdrop = new GameObject("Backdrop", typeof(RectTransform), typeof(Image));
        backdrop.transform.SetParent(canvasObj.transform, false);
        RectTransform backdropRect = backdrop.GetComponent<RectTransform>();
        backdropRect.anchorMin = Vector2.zero;
        backdropRect.anchorMax = Vector2.one;
        backdropRect.sizeDelta = Vector2.zero;
        backdrop.GetComponent<Image>().color = new Color(0f, 0f, 0f, 0.75f);

        GameObject panel = new GameObject("Panel", typeof(RectTransform), typeof(Image));
        panel.transform.SetParent(backdrop.transform, false);
        RectTransform panelRect = panel.GetComponent<RectTransform>();
        panelRect.anchorMin = new Vector2(0.5f, 0.5f);
        panelRect.anchorMax = new Vector2(0.5f, 0.5f);
        panelRect.sizeDelta = new Vector2(420f, 460f);
        panel.GetComponent<Image>().color = new Color(0.12f, 0.12f, 0.14f, 0.95f);

        VerticalLayoutGroup layout = panel.AddComponent<VerticalLayoutGroup>();
        layout.padding = new RectOffset(20, 20, 20, 20);
        layout.spacing = 10f;
        layout.childAlignment = TextAnchor.UpperCenter;
        layout.childForceExpandHeight = false;
        layout.childForceExpandWidth = true;
        layout.childControlHeight = false;
        layout.childControlWidth = true;

        CreateLabel(panel.transform, "Settings", 28, FontStyle.Bold);
        Text sensitivityLabel = CreateLabel(panel.transform, "Mouse Sensitivity", 16, FontStyle.Normal);
        Slider sensitivitySlider = CreateSlider(panel.transform, "SensitivitySlider", 0.5f, 10f, 3f);
        Text volumeLabel = CreateLabel(panel.transform, "Volume", 16, FontStyle.Normal);
        Slider volumeSlider = CreateSlider(panel.transform, "VolumeSlider", 0f, 1f, 1f);

        CreateLabel(panel.transform, "Dev Tools", 20, FontStyle.Bold);
        Text fpsText = CreateLabel(panel.transform, "FPS: --", 16, FontStyle.Normal);
        Text positionText = CreateLabel(panel.transform, "Position: (-, -, -)", 16, FontStyle.Normal);
        Button resetPositionButton = CreateButton(panel.transform, "Reset Position");
        Button closeButton = CreateButton(panel.transform, "Close (P)");

        canvasObj.SetActive(true);

        SettingsMenu menu = canvasObj.AddComponent<SettingsMenu>();
        var menuType = typeof(SettingsMenu);
        menuType.GetField("panelRoot", PrivateInstance)?.SetValue(menu, backdrop);
        menuType.GetField("sensitivitySlider", PrivateInstance)?.SetValue(menu, sensitivitySlider);
        menuType.GetField("sensitivityValueText", PrivateInstance)?.SetValue(menu, sensitivityLabel);
        menuType.GetField("volumeSlider", PrivateInstance)?.SetValue(menu, volumeSlider);
        menuType.GetField("volumeValueText", PrivateInstance)?.SetValue(menu, volumeLabel);
        menuType.GetField("fpsText", PrivateInstance)?.SetValue(menu, fpsText);
        menuType.GetField("positionText", PrivateInstance)?.SetValue(menu, positionText);
        menuType.GetField("resetPositionButton", PrivateInstance)?.SetValue(menu, resetPositionButton);
        menuType.GetField("closeButton", PrivateInstance)?.SetValue(menu, closeButton);
    }

    private static Text CreateLabel(Transform parent, string content, int fontSize, FontStyle style)
    {
        GameObject textObj = new GameObject("Label", typeof(RectTransform));
        textObj.transform.SetParent(parent, false);

        LayoutElement layoutElement = textObj.AddComponent<LayoutElement>();
        layoutElement.preferredHeight = fontSize + 12f;

        Text text = textObj.AddComponent<Text>();
        text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        text.fontSize = fontSize;
        text.fontStyle = style;
        text.alignment = TextAnchor.MiddleCenter;
        text.color = Color.white;
        text.text = content;

        return text;
    }

    private static Slider CreateSlider(Transform parent, string name, float minValue, float maxValue, float value)
    {
        GameObject sliderObj = new GameObject(name, typeof(RectTransform));
        sliderObj.transform.SetParent(parent, false);

        LayoutElement layoutElement = sliderObj.AddComponent<LayoutElement>();
        layoutElement.preferredHeight = 24f;

        GameObject background = new GameObject("Background", typeof(RectTransform), typeof(Image));
        background.transform.SetParent(sliderObj.transform, false);
        RectTransform bgRect = background.GetComponent<RectTransform>();
        bgRect.anchorMin = new Vector2(0f, 0.25f);
        bgRect.anchorMax = new Vector2(1f, 0.75f);
        bgRect.sizeDelta = Vector2.zero;
        background.GetComponent<Image>().color = new Color(1f, 1f, 1f, 0.2f);

        GameObject fillArea = new GameObject("Fill Area", typeof(RectTransform));
        fillArea.transform.SetParent(sliderObj.transform, false);
        RectTransform fillAreaRect = fillArea.GetComponent<RectTransform>();
        fillAreaRect.anchorMin = new Vector2(0f, 0.25f);
        fillAreaRect.anchorMax = new Vector2(1f, 0.75f);
        fillAreaRect.offsetMin = new Vector2(5f, 0f);
        fillAreaRect.offsetMax = new Vector2(-5f, 0f);

        GameObject fill = new GameObject("Fill", typeof(RectTransform), typeof(Image));
        fill.transform.SetParent(fillArea.transform, false);
        RectTransform fillRect = fill.GetComponent<RectTransform>();
        fillRect.anchorMin = Vector2.zero;
        fillRect.anchorMax = new Vector2(0f, 1f);
        fillRect.sizeDelta = new Vector2(10f, 0f);
        fill.GetComponent<Image>().color = new Color(0.3f, 0.6f, 1f, 1f);

        GameObject handleArea = new GameObject("Handle Slide Area", typeof(RectTransform));
        handleArea.transform.SetParent(sliderObj.transform, false);
        RectTransform handleAreaRect = handleArea.GetComponent<RectTransform>();
        handleAreaRect.anchorMin = Vector2.zero;
        handleAreaRect.anchorMax = Vector2.one;
        handleAreaRect.offsetMin = new Vector2(10f, 0f);
        handleAreaRect.offsetMax = new Vector2(-10f, 0f);

        GameObject handle = new GameObject("Handle", typeof(RectTransform), typeof(Image));
        handle.transform.SetParent(handleArea.transform, false);
        RectTransform handleRect = handle.GetComponent<RectTransform>();
        handleRect.sizeDelta = new Vector2(20f, 0f);
        handle.GetComponent<Image>().color = Color.white;

        Slider slider = sliderObj.AddComponent<Slider>();
        slider.targetGraphic = handle.GetComponent<Image>();
        slider.fillRect = fillRect;
        slider.handleRect = handleRect;
        slider.direction = Slider.Direction.LeftToRight;
        slider.minValue = minValue;
        slider.maxValue = maxValue;
        slider.value = value;

        return slider;
    }

    private static Button CreateButton(Transform parent, string label)
    {
        GameObject buttonObj = new GameObject(label + " Button", typeof(RectTransform), typeof(Image));
        buttonObj.transform.SetParent(parent, false);

        LayoutElement layoutElement = buttonObj.AddComponent<LayoutElement>();
        layoutElement.preferredHeight = 36f;
        buttonObj.GetComponent<Image>().color = new Color(0.25f, 0.25f, 0.3f, 1f);

        Button button = buttonObj.AddComponent<Button>();
        button.targetGraphic = buttonObj.GetComponent<Image>();

        GameObject textObj = new GameObject("Text", typeof(RectTransform));
        textObj.transform.SetParent(buttonObj.transform, false);
        RectTransform textRect = textObj.GetComponent<RectTransform>();
        textRect.anchorMin = Vector2.zero;
        textRect.anchorMax = Vector2.one;
        textRect.sizeDelta = Vector2.zero;

        Text text = textObj.AddComponent<Text>();
        text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        text.fontSize = 16;
        text.alignment = TextAnchor.MiddleCenter;
        text.color = Color.white;
        text.text = label;

        return button;
    }
}
