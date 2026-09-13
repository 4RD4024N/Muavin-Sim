using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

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

        var playerControllerType = typeof(PlayerController);
        if (playerControllerType != null)
        {
            var comp = player.AddComponent(playerControllerType);
            var cameraField = playerControllerType.GetField("cameraTransform",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            if (cameraField != null)
                cameraField.SetValue(comp, cam.transform);

            var bodyField = playerControllerType.GetField("visualBody",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            if (bodyField != null)
                bodyField.SetValue(comp, body.transform);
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
}
