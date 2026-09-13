using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

public static class PlayerSceneSetup
{
    [MenuItem("Tools/Set Up Walkable Player")]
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

        GameObject existingPlayer = GameObject.Find("Player");
        if (existingPlayer != null)
            Object.DestroyImmediate(existingPlayer);

        GameObject player = new GameObject("Player");
        player.transform.position = new Vector3(0f, 1f, 0f);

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

        Camera existingMainCamera = Camera.main;
        Camera cam;
        if (existingMainCamera != null)
        {
            existingMainCamera.transform.SetParent(cameraRig.transform, false);
            existingMainCamera.transform.localPosition = new Vector3(0f, 2f, -6f);
            existingMainCamera.transform.localEulerAngles = new Vector3(15f, 0f, 0f);
            cam = existingMainCamera;
        }
        else
        {
            GameObject camObj = new GameObject("Main Camera");
            camObj.tag = "MainCamera";
            cam = camObj.AddComponent<Camera>();
            camObj.AddComponent<AudioListener>();
            camObj.transform.SetParent(cameraRig.transform, false);
            camObj.transform.localPosition = new Vector3(0f, 2f, -6f);
            camObj.transform.localEulerAngles = new Vector3(15f, 0f, 0f);
        }

        SetupInteractables();
        GameObject promptRoot = SetupInteractionPromptUI(out Text promptText);

        var playerControllerType = typeof(PlayerController);
        if (playerControllerType != null)
        {
            var comp = player.AddComponent(playerControllerType);
            var bindingFlags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;

            playerControllerType.GetField("cameraTransform", bindingFlags)?.SetValue(comp, cam.transform);
            playerControllerType.GetField("visualBody", bindingFlags)?.SetValue(comp, body.transform);
            playerControllerType.GetField("interactionPromptRoot", bindingFlags)?.SetValue(comp, promptRoot);
            playerControllerType.GetField("interactionPromptText", bindingFlags)?.SetValue(comp, promptText);
        }
        else
        {
            Debug.LogError("PlayerController type not found. Compilation may have failed.");
        }

        EditorSceneManager.MarkSceneDirty(scene);
        bool saved = EditorSceneManager.SaveScene(scene, scenePath);
        AssetDatabase.SaveAssets();

        if (!saved)
            Debug.LogError("Scene save failed.");

        Debug.Log("Player setup complete.");
    }

    private static void SetupInteractables()
    {
        GameObject existingInteractables = GameObject.Find("Interactables");
        if (existingInteractables != null)
            Object.DestroyImmediate(existingInteractables);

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
        var promptField = typeof(Interactable).GetField("prompt",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        promptField?.SetValue(interactable, prompt);
    }

    private static GameObject SetupInteractionPromptUI(out Text promptText)
    {
        GameObject existingCanvas = GameObject.Find("InteractionPromptCanvas");
        if (existingCanvas != null)
            Object.DestroyImmediate(existingCanvas);

        GameObject canvasObj = new GameObject("InteractionPromptCanvas");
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
}
