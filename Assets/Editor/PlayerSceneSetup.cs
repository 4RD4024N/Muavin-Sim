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
        SetupBusModel();

        GameObject playerPrefab = BuildPlayerPrefab();
        Transform[] spawnPoints = SetupSpawnPoints();
        SetupNetworkManager(playerPrefab, spawnPoints);

        SetupEventSystem();
        SetupSettingsMenu();
        SetupMultiplayerMenu();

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

        GameObject humanoidRoot = BuildHumanoidVisual(player.transform,
            out Transform leftShoulder, out Transform rightShoulder,
            out Transform leftHip, out Transform rightHip);

        HumanoidLimbAnimator limbAnimator = humanoidRoot.AddComponent<HumanoidLimbAnimator>();
        var animatorType = typeof(HumanoidLimbAnimator);
        animatorType.GetField("movementRoot", PrivateInstance)?.SetValue(limbAnimator, player.transform);
        animatorType.GetField("leftShoulder", PrivateInstance)?.SetValue(limbAnimator, leftShoulder);
        animatorType.GetField("rightShoulder", PrivateInstance)?.SetValue(limbAnimator, rightShoulder);
        animatorType.GetField("leftHip", PrivateInstance)?.SetValue(limbAnimator, leftHip);
        animatorType.GetField("rightHip", PrivateInstance)?.SetValue(limbAnimator, rightHip);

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
        GameObject chargeBarRoot = SetupThrowChargeBarUI(player.transform, out Image chargeBarFill, out RectTransform chargeBarRect);

        GameObject holdPointObj = new GameObject("HoldPoint");
        holdPointObj.transform.SetParent(camObj.transform, false);
        holdPointObj.transform.localPosition = new Vector3(0f, -0.15f, 1f);

        player.AddComponent<NetworkObject>();
        NetworkTransform netTransform = player.AddComponent<NetworkTransform>();
        netTransform.AuthorityMode = NetworkTransform.AuthorityModes.Owner;

        var playerControllerType = typeof(PlayerController);
        var comp = player.AddComponent(playerControllerType);

        playerControllerType.GetField("cameraTransform", PrivateInstance)?.SetValue(comp, cam.transform);
        playerControllerType.GetField("visualBody", PrivateInstance)?.SetValue(comp, humanoidRoot.transform);
        playerControllerType.GetField("cameraRigRoot", PrivateInstance)?.SetValue(comp, cameraRig);
        playerControllerType.GetField("interactionPromptRoot", PrivateInstance)?.SetValue(comp, promptRoot);
        playerControllerType.GetField("interactionPromptText", PrivateInstance)?.SetValue(comp, promptText);
        playerControllerType.GetField("holdPoint", PrivateInstance)?.SetValue(comp, holdPointObj.transform);
        playerControllerType.GetField("throwChargeBarRoot", PrivateInstance)?.SetValue(comp, chargeBarRoot);
        playerControllerType.GetField("throwChargeBarFill", PrivateInstance)?.SetValue(comp, chargeBarFill);
        playerControllerType.GetField("throwChargeBarRect", PrivateInstance)?.SetValue(comp, chargeBarRect);

        Directory.CreateDirectory("Assets/Prefabs");
        GameObject prefab = PrefabUtility.SaveAsPrefabAsset(player, PlayerPrefabPath, out bool success);
        Object.DestroyImmediate(player);

        if (!success)
            Debug.LogError("Failed to save Player prefab.");

        return prefab;
    }

    // Low-poly humanoid built from primitives: a torso/head plus four pivoted limb
    // segments (shoulders/hips) so HumanoidLimbAnimator can swing them for a basic
    // walk cycle. The root's own pivot sits at ground level (feet), so PlayerController
    // can scale it vertically for crouch without distorting proportions.
    private static GameObject BuildHumanoidVisual(
        Transform parent,
        out Transform leftShoulder, out Transform rightShoulder,
        out Transform leftHip, out Transform rightHip)
    {
        GameObject root = new GameObject("HumanoidRoot");
        root.transform.SetParent(parent, false);

        GameObject torso = GameObject.CreatePrimitive(PrimitiveType.Capsule);
        torso.name = "Torso";
        torso.transform.SetParent(root.transform, false);
        torso.transform.localPosition = new Vector3(0f, 1.35f, 0f);
        torso.transform.localScale = new Vector3(0.56f, 0.35f, 0.56f);
        Object.DestroyImmediate(torso.GetComponent<CapsuleCollider>());

        GameObject head = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        head.name = "Head";
        head.transform.SetParent(root.transform, false);
        head.transform.localPosition = new Vector3(0f, 1.86f, 0f);
        head.transform.localScale = Vector3.one * 0.38f;
        Object.DestroyImmediate(head.GetComponent<SphereCollider>());

        leftShoulder = CreateLimbSegment(root.transform, "LeftArm", new Vector3(-0.34f, 1.62f, 0f), 0.62f, 0.11f);
        rightShoulder = CreateLimbSegment(root.transform, "RightArm", new Vector3(0.34f, 1.62f, 0f), 0.62f, 0.11f);
        leftHip = CreateLimbSegment(root.transform, "LeftLeg", new Vector3(-0.15f, 1f, 0f), 1f, 0.14f);
        rightHip = CreateLimbSegment(root.transform, "RightLeg", new Vector3(0.15f, 1f, 0f), 1f, 0.14f);

        return root;
    }

    // Creates a pivot at the joint position with a capsule hanging below it, so
    // rotating the returned pivot swings the limb like a pendulum from the joint.
    private static Transform CreateLimbSegment(Transform parent, string name, Vector3 localPivotPosition, float length, float radius)
    {
        GameObject pivotObj = new GameObject(name + "Pivot");
        pivotObj.transform.SetParent(parent, false);
        pivotObj.transform.localPosition = localPivotPosition;

        GameObject segment = GameObject.CreatePrimitive(PrimitiveType.Capsule);
        segment.name = name;
        segment.transform.SetParent(pivotObj.transform, false);
        segment.transform.localPosition = new Vector3(0f, -length * 0.5f, 0f);
        segment.transform.localScale = new Vector3(radius / 0.5f, length / 2f, radius / 0.5f);
        Object.DestroyImmediate(segment.GetComponent<CapsuleCollider>());

        return pivotObj.transform;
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

    // Middle-of-screen bar shown while G is held to charge a throw: fills green,
    // then turns red and shakes as the charge nears the 3-second max (see PlayerController).
    private static GameObject SetupThrowChargeBarUI(Transform parent, out Image fillImage, out RectTransform fillRect)
    {
        GameObject canvasObj = new GameObject("ThrowChargeCanvas");
        canvasObj.transform.SetParent(parent, false);
        Canvas canvas = canvasObj.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvasObj.AddComponent<CanvasScaler>();

        GameObject background = new GameObject("Background", typeof(RectTransform), typeof(Image));
        background.transform.SetParent(canvasObj.transform, false);
        RectTransform backgroundRect = background.GetComponent<RectTransform>();
        backgroundRect.anchorMin = new Vector2(0.5f, 0.5f);
        backgroundRect.anchorMax = new Vector2(0.5f, 0.5f);
        backgroundRect.anchoredPosition = Vector2.zero;
        backgroundRect.sizeDelta = new Vector2(300f, 22f);
        background.GetComponent<Image>().color = new Color(0f, 0f, 0f, 0.5f);

        GameObject fill = new GameObject("Fill", typeof(RectTransform), typeof(Image));
        fill.transform.SetParent(background.transform, false);
        RectTransform fillRectTransform = fill.GetComponent<RectTransform>();
        fillRectTransform.anchorMin = Vector2.zero;
        fillRectTransform.anchorMax = Vector2.one;
        fillRectTransform.offsetMin = new Vector2(3f, 3f);
        fillRectTransform.offsetMax = new Vector2(-3f, -3f);

        Image fillImageComponent = fill.GetComponent<Image>();
        fillImageComponent.color = Color.green;
        fillImageComponent.type = Image.Type.Filled;
        fillImageComponent.fillMethod = Image.FillMethod.Horizontal;
        fillImageComponent.fillOrigin = (int)Image.OriginHorizontal.Left;
        fillImageComponent.fillAmount = 0f;

        canvasObj.SetActive(false);
        fillImage = fillImageComponent;
        fillRect = backgroundRect;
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
        colorCube.AddComponent<NetworkObject>();
        var colorToggle = colorCube.AddComponent<ColorToggleInteractable>();
        SetPrompt(colorToggle, "Press E to change color");

        GameObject rotateCube = GameObject.CreatePrimitive(PrimitiveType.Cube);
        rotateCube.name = "InteractableCube_Rotate";
        rotateCube.transform.SetParent(root.transform, false);
        rotateCube.transform.position = new Vector3(-4f, 0.5f, 2f);
        rotateCube.AddComponent<NetworkObject>();
        var rotateInteractable = rotateCube.AddComponent<RotateInteractable>();
        SetPrompt(rotateInteractable, "Press E to rotate");

        GameObject lamp = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        lamp.name = "InteractableLamp";
        lamp.transform.SetParent(root.transform, false);
        lamp.transform.position = new Vector3(0f, 1f, 5f);
        lamp.AddComponent<NetworkObject>();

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

        GameObject pickupCrate = GameObject.CreatePrimitive(PrimitiveType.Cube);
        pickupCrate.name = "PickupCrate";
        pickupCrate.transform.SetParent(root.transform, false);
        pickupCrate.transform.position = new Vector3(2f, 0.5f, -3f);
        pickupCrate.transform.localScale = Vector3.one * 0.6f;
        SetupPickupNetworking(pickupCrate);
        Rigidbody crateBody = pickupCrate.AddComponent<Rigidbody>();
        crateBody.mass = 3f;
        var pickupCrateInteractable = pickupCrate.AddComponent<PickupInteractable>();
        SetPrompt(pickupCrateInteractable, "Press E to pick up");

        GameObject pickupBall = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        pickupBall.name = "PickupBall";
        pickupBall.transform.SetParent(root.transform, false);
        pickupBall.transform.position = new Vector3(-2f, 0.5f, -3f);
        pickupBall.transform.localScale = Vector3.one * 0.5f;
        SetupPickupNetworking(pickupBall);
        Rigidbody ballBody = pickupBall.AddComponent<Rigidbody>();
        ballBody.mass = 1f;
        var pickupBallInteractable = pickupBall.AddComponent<PickupInteractable>();
        SetPrompt(pickupBallInteractable, "Press E to pick up");
    }

    // Pickups get their own transform authority (owner-authoritative, whoever is
    // currently holding/throwing them) and must not let Netcode auto-revert the
    // local hand-attach reparenting PickupInteractable does per-peer at runtime.
    private static void SetupPickupNetworking(GameObject pickup)
    {
        NetworkObject networkObject = pickup.AddComponent<NetworkObject>();
        networkObject.AutoObjectParentSync = false;

        NetworkTransform pickupTransform = pickup.AddComponent<NetworkTransform>();
        pickupTransform.AuthorityMode = NetworkTransform.AuthorityModes.Owner;
    }

    private static void SetPrompt(Interactable interactable, string prompt)
    {
        typeof(Interactable).GetField("prompt", PrivateInstance)?.SetValue(interactable, prompt);
    }

    // Places the default bus model (Assets/Models/Otobus1.glb, imported via glTFast)
    // as static scene decoration, well clear of spawn points and interactables.
    // Static since it's baked into the shared scene file - every client sees the
    // same placement with no networking needed, same as the Ground plane.
    private static void SetupBusModel()
    {
        DestroyIfExists("Bus");

        GameObject busAsset = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Models/Otobus1.glb");
        if (busAsset == null)
        {
            Debug.LogWarning("Bus model not found at Assets/Models/Otobus1.glb - skipping placement.");
            return;
        }

        GameObject bus = (GameObject)PrefabUtility.InstantiatePrefab(busAsset);
        bus.name = "Bus";
        bus.transform.position = new Vector3(0f, 0f, -14f);
        bus.transform.rotation = Quaternion.identity;

        // Bounding box measured from the imported model: ~12.23 x 3.40 x 3.09 (meters),
        // pivot at ground level. A single box collider is enough to block players
        // without building compound mesh colliders for the model's many sub-meshes.
        BoxCollider collider = bus.AddComponent<BoxCollider>();
        collider.center = new Vector3(-0.07f, 1.70f, 0f);
        collider.size = new Vector3(12.23f, 3.40f, 3.09f);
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

        nmObj.AddComponent<RoomBroadcastService>();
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

    // Replaces typing a raw IP address: a LAN server list (browse / create room /
    // password prompt) shown at scene start, driven by MultiplayerMenu at runtime.
    private static void SetupMultiplayerMenu()
    {
        DestroyIfExists("MultiplayerCanvas");

        GameObject canvasObj = new GameObject("MultiplayerCanvas");
        Canvas canvas = canvasObj.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;

        // This is the first screen every player sees, so it needs to scale with the
        // window/monitor instead of staying a fixed pixel size (which would look tiny
        // on a 4K display or overflow a small one). MatchWidthOrHeight at 0.5 balances
        // scaling by width and height so panels stay proportional on both wide and
        // narrow aspect ratios.
        CanvasScaler scaler = canvasObj.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
        scaler.matchWidthOrHeight = 0.5f;

        canvasObj.AddComponent<GraphicRaycaster>();

        GameObject backdrop = new GameObject("Backdrop", typeof(RectTransform), typeof(Image));
        backdrop.transform.SetParent(canvasObj.transform, false);
        RectTransform backdropRect = backdrop.GetComponent<RectTransform>();
        backdropRect.anchorMin = Vector2.zero;
        backdropRect.anchorMax = Vector2.one;
        backdropRect.sizeDelta = Vector2.zero;
        backdrop.GetComponent<Image>().color = new Color(0.05f, 0.05f, 0.07f, 0.95f);

        RoomDiscoveryClient discoveryClient = backdrop.AddComponent<RoomDiscoveryClient>();

        GameObject browsePanel = new GameObject("BrowsePanel", typeof(RectTransform), typeof(Image));
        browsePanel.transform.SetParent(backdrop.transform, false);
        RectTransform browseRect = browsePanel.GetComponent<RectTransform>();
        browseRect.anchorMin = new Vector2(0.5f, 0.5f);
        browseRect.anchorMax = new Vector2(0.5f, 0.5f);
        browseRect.sizeDelta = new Vector2(460f, 480f);
        browsePanel.GetComponent<Image>().color = new Color(0.12f, 0.12f, 0.14f, 0.95f);

        VerticalLayoutGroup browseLayout = browsePanel.AddComponent<VerticalLayoutGroup>();
        browseLayout.padding = new RectOffset(20, 20, 20, 20);
        browseLayout.spacing = 10f;
        browseLayout.childAlignment = TextAnchor.UpperCenter;
        browseLayout.childForceExpandHeight = false;
        browseLayout.childForceExpandWidth = true;
        browseLayout.childControlHeight = false;
        browseLayout.childControlWidth = true;

        CreateLabel(browsePanel.transform, "Multiplayer", 28, FontStyle.Bold);
        Text statusText = CreateLabel(browsePanel.transform, string.Empty, 14, FontStyle.Italic);

        GameObject scrollViewObj = new GameObject("RoomScrollView", typeof(RectTransform), typeof(Image), typeof(ScrollRect));
        scrollViewObj.transform.SetParent(browsePanel.transform, false);
        LayoutElement scrollLayoutElement = scrollViewObj.AddComponent<LayoutElement>();
        scrollLayoutElement.preferredHeight = 300f;
        scrollViewObj.GetComponent<Image>().color = new Color(0f, 0f, 0f, 0.25f);

        GameObject viewport = new GameObject("Viewport", typeof(RectTransform), typeof(Image), typeof(Mask));
        viewport.transform.SetParent(scrollViewObj.transform, false);
        RectTransform viewportRect = viewport.GetComponent<RectTransform>();
        viewportRect.anchorMin = Vector2.zero;
        viewportRect.anchorMax = Vector2.one;
        viewportRect.sizeDelta = Vector2.zero;
        viewportRect.pivot = new Vector2(0f, 1f);
        viewport.GetComponent<Image>().color = Color.white;
        viewport.GetComponent<Mask>().showMaskGraphic = false;

        GameObject content = new GameObject("Content", typeof(RectTransform));
        content.transform.SetParent(viewport.transform, false);
        RectTransform contentRect = content.GetComponent<RectTransform>();
        contentRect.anchorMin = new Vector2(0f, 1f);
        contentRect.anchorMax = new Vector2(1f, 1f);
        contentRect.pivot = new Vector2(0f, 1f);
        contentRect.sizeDelta = Vector2.zero;

        VerticalLayoutGroup contentLayout = content.AddComponent<VerticalLayoutGroup>();
        contentLayout.spacing = 4f;
        contentLayout.childForceExpandHeight = false;
        contentLayout.childForceExpandWidth = true;
        contentLayout.childControlHeight = true;
        contentLayout.childControlWidth = true;

        ContentSizeFitter contentFitter = content.AddComponent<ContentSizeFitter>();
        contentFitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        ScrollRect scrollRect = scrollViewObj.GetComponent<ScrollRect>();
        scrollRect.horizontal = false;
        scrollRect.vertical = true;
        scrollRect.movementType = ScrollRect.MovementType.Clamped;
        scrollRect.viewport = viewportRect;
        scrollRect.content = contentRect;

        GameObject browseButtonRow = new GameObject("ButtonRow", typeof(RectTransform));
        browseButtonRow.transform.SetParent(browsePanel.transform, false);
        LayoutElement browseButtonRowLayout = browseButtonRow.AddComponent<LayoutElement>();
        browseButtonRowLayout.preferredHeight = 40f;
        HorizontalLayoutGroup browseButtonLayout = browseButtonRow.AddComponent<HorizontalLayoutGroup>();
        browseButtonLayout.spacing = 10f;
        browseButtonLayout.childForceExpandWidth = true;
        browseButtonLayout.childControlWidth = true;

        Button createRoomButton = CreateButton(browseButtonRow.transform, "Create Room");

        GameObject createPanel = new GameObject("CreatePanel", typeof(RectTransform), typeof(Image));
        createPanel.transform.SetParent(backdrop.transform, false);
        RectTransform createRect = createPanel.GetComponent<RectTransform>();
        createRect.anchorMin = new Vector2(0.5f, 0.5f);
        createRect.anchorMax = new Vector2(0.5f, 0.5f);
        createRect.sizeDelta = new Vector2(420f, 400f);
        createPanel.GetComponent<Image>().color = new Color(0.12f, 0.12f, 0.14f, 0.95f);

        VerticalLayoutGroup createLayout = createPanel.AddComponent<VerticalLayoutGroup>();
        createLayout.padding = new RectOffset(20, 20, 20, 20);
        createLayout.spacing = 10f;
        createLayout.childAlignment = TextAnchor.UpperCenter;
        createLayout.childForceExpandHeight = false;
        createLayout.childForceExpandWidth = true;
        createLayout.childControlHeight = false;
        createLayout.childControlWidth = true;

        CreateLabel(createPanel.transform, "Create Room", 24, FontStyle.Bold);
        CreateLabel(createPanel.transform, "Room Name", 14, FontStyle.Normal);
        InputField roomNameInput = CreateInputField(createPanel.transform, "Player's Room", false);
        Toggle passwordToggle = CreateToggle(createPanel.transform, "Password Protected");
        CreateLabel(createPanel.transform, "Password", 14, FontStyle.Normal);
        InputField roomPasswordInput = CreateInputField(createPanel.transform, "Password", true);
        roomPasswordInput.interactable = false;
        Button startHostingButton = CreateButton(createPanel.transform, "Start Hosting");
        Button backFromCreateButton = CreateButton(createPanel.transform, "Back");

        GameObject passwordPromptPanel = new GameObject("PasswordPromptPanel", typeof(RectTransform), typeof(Image));
        passwordPromptPanel.transform.SetParent(backdrop.transform, false);
        RectTransform promptRect = passwordPromptPanel.GetComponent<RectTransform>();
        promptRect.anchorMin = new Vector2(0.5f, 0.5f);
        promptRect.anchorMax = new Vector2(0.5f, 0.5f);
        promptRect.sizeDelta = new Vector2(360f, 220f);
        passwordPromptPanel.GetComponent<Image>().color = new Color(0.12f, 0.12f, 0.14f, 0.95f);

        VerticalLayoutGroup promptLayout = passwordPromptPanel.AddComponent<VerticalLayoutGroup>();
        promptLayout.padding = new RectOffset(20, 20, 20, 20);
        promptLayout.spacing = 10f;
        promptLayout.childAlignment = TextAnchor.UpperCenter;
        promptLayout.childForceExpandHeight = false;
        promptLayout.childForceExpandWidth = true;
        promptLayout.childControlHeight = false;
        promptLayout.childControlWidth = true;

        CreateLabel(passwordPromptPanel.transform, "Enter Password", 22, FontStyle.Bold);
        InputField joinPasswordInput = CreateInputField(passwordPromptPanel.transform, "Password", true);
        Button confirmJoinPasswordButton = CreateButton(passwordPromptPanel.transform, "Join");
        Button cancelJoinPasswordButton = CreateButton(passwordPromptPanel.transform, "Cancel");

        canvasObj.SetActive(true);

        MultiplayerMenu menu = canvasObj.AddComponent<MultiplayerMenu>();
        var menuType = typeof(MultiplayerMenu);
        menuType.GetField("panelRoot", PrivateInstance)?.SetValue(menu, backdrop);
        menuType.GetField("discoveryClient", PrivateInstance)?.SetValue(menu, discoveryClient);
        menuType.GetField("browsePanel", PrivateInstance)?.SetValue(menu, browsePanel);
        menuType.GetField("createPanel", PrivateInstance)?.SetValue(menu, createPanel);
        menuType.GetField("passwordPromptPanel", PrivateInstance)?.SetValue(menu, passwordPromptPanel);
        menuType.GetField("roomListContent", PrivateInstance)?.SetValue(menu, content.transform);
        menuType.GetField("statusText", PrivateInstance)?.SetValue(menu, statusText);
        menuType.GetField("openCreatePanelButton", PrivateInstance)?.SetValue(menu, createRoomButton);
        menuType.GetField("backFromCreateButton", PrivateInstance)?.SetValue(menu, backFromCreateButton);
        menuType.GetField("roomNameInput", PrivateInstance)?.SetValue(menu, roomNameInput);
        menuType.GetField("roomPasswordToggle", PrivateInstance)?.SetValue(menu, passwordToggle);
        menuType.GetField("roomPasswordInput", PrivateInstance)?.SetValue(menu, roomPasswordInput);
        menuType.GetField("startHostingButton", PrivateInstance)?.SetValue(menu, startHostingButton);
        menuType.GetField("joinPasswordInput", PrivateInstance)?.SetValue(menu, joinPasswordInput);
        menuType.GetField("confirmJoinPasswordButton", PrivateInstance)?.SetValue(menu, confirmJoinPasswordButton);
        menuType.GetField("cancelJoinPasswordButton", PrivateInstance)?.SetValue(menu, cancelJoinPasswordButton);
    }

    private static InputField CreateInputField(Transform parent, string placeholder, bool isPassword)
    {
        GameObject fieldObj = new GameObject(placeholder + "Field", typeof(RectTransform), typeof(Image));
        fieldObj.transform.SetParent(parent, false);

        LayoutElement layoutElement = fieldObj.AddComponent<LayoutElement>();
        layoutElement.preferredHeight = 32f;
        fieldObj.GetComponent<Image>().color = new Color(1f, 1f, 1f, 0.15f);

        GameObject textArea = new GameObject("Text", typeof(RectTransform));
        textArea.transform.SetParent(fieldObj.transform, false);
        RectTransform textRect = textArea.GetComponent<RectTransform>();
        textRect.anchorMin = Vector2.zero;
        textRect.anchorMax = Vector2.one;
        textRect.offsetMin = new Vector2(8f, 4f);
        textRect.offsetMax = new Vector2(-8f, -4f);

        Text text = textArea.AddComponent<Text>();
        text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        text.fontSize = 16;
        text.alignment = TextAnchor.MiddleLeft;
        text.color = Color.white;

        GameObject placeholderObj = new GameObject("Placeholder", typeof(RectTransform));
        placeholderObj.transform.SetParent(fieldObj.transform, false);
        RectTransform placeholderRect = placeholderObj.GetComponent<RectTransform>();
        placeholderRect.anchorMin = Vector2.zero;
        placeholderRect.anchorMax = Vector2.one;
        placeholderRect.offsetMin = new Vector2(8f, 4f);
        placeholderRect.offsetMax = new Vector2(-8f, -4f);

        Text placeholderText = placeholderObj.AddComponent<Text>();
        placeholderText.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        placeholderText.fontSize = 16;
        placeholderText.fontStyle = FontStyle.Italic;
        placeholderText.alignment = TextAnchor.MiddleLeft;
        placeholderText.color = new Color(1f, 1f, 1f, 0.5f);
        placeholderText.text = placeholder;

        InputField inputField = fieldObj.AddComponent<InputField>();
        inputField.targetGraphic = fieldObj.GetComponent<Image>();
        inputField.textComponent = text;
        inputField.placeholder = placeholderText;
        if (isPassword)
            inputField.contentType = InputField.ContentType.Password;

        return inputField;
    }

    private static Toggle CreateToggle(Transform parent, string label)
    {
        GameObject toggleObj = new GameObject(label + "Toggle", typeof(RectTransform));
        toggleObj.transform.SetParent(parent, false);

        LayoutElement toggleLayoutElement = toggleObj.AddComponent<LayoutElement>();
        toggleLayoutElement.preferredHeight = 26f;

        GameObject background = new GameObject("Background", typeof(RectTransform), typeof(Image));
        background.transform.SetParent(toggleObj.transform, false);
        RectTransform bgRect = background.GetComponent<RectTransform>();
        bgRect.anchorMin = new Vector2(0f, 0.5f);
        bgRect.anchorMax = new Vector2(0f, 0.5f);
        bgRect.anchoredPosition = new Vector2(12f, 0f);
        bgRect.sizeDelta = new Vector2(20f, 20f);
        background.GetComponent<Image>().color = new Color(1f, 1f, 1f, 0.2f);

        GameObject checkmark = new GameObject("Checkmark", typeof(RectTransform), typeof(Image));
        checkmark.transform.SetParent(background.transform, false);
        RectTransform checkRect = checkmark.GetComponent<RectTransform>();
        checkRect.anchorMin = Vector2.zero;
        checkRect.anchorMax = Vector2.one;
        checkRect.offsetMin = new Vector2(3f, 3f);
        checkRect.offsetMax = new Vector2(-3f, -3f);
        checkmark.GetComponent<Image>().color = new Color(0.3f, 0.8f, 0.4f, 1f);

        GameObject labelObj = new GameObject("Label", typeof(RectTransform));
        labelObj.transform.SetParent(toggleObj.transform, false);
        RectTransform labelRect = labelObj.GetComponent<RectTransform>();
        labelRect.anchorMin = new Vector2(0f, 0f);
        labelRect.anchorMax = new Vector2(1f, 1f);
        labelRect.offsetMin = new Vector2(32f, 0f);
        labelRect.offsetMax = Vector2.zero;

        Text labelText = labelObj.AddComponent<Text>();
        labelText.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        labelText.fontSize = 16;
        labelText.alignment = TextAnchor.MiddleLeft;
        labelText.color = Color.white;
        labelText.text = label;

        Toggle toggle = toggleObj.AddComponent<Toggle>();
        toggle.targetGraphic = background.GetComponent<Image>();
        toggle.graphic = checkmark.GetComponent<Image>();
        toggle.isOn = false;

        return toggle;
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
