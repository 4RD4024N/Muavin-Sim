using System.Collections.Generic;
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

    // People (players and NPCs): 1.75m tall - the humanoid rig is authored ~2.05m tall with
    // its hips at 1m, so hips end up at HumanFigureScale (keep Passenger.HipHeight in sync).
    private const float HumanHeight = 1.75f;
    private const float HumanFigureScale = 0.85f;
    // NPCs are narrowed side to side to fit one bus seat (~0.47m wide): 0.77m -> ~0.46m
    // across the shoulders/arms.
    private const float NpcWidthScale = 0.6f;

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

        DestroyMissingPrefabInstances(scene);

        // The fixed route goes first: it has a "Ground" of its own.
        DestroyIfExists(RouteRootName);
        bool fixedRoute = AssetDatabase.LoadAssetAtPath<GameObject>(RouteModelPath) != null;

        GameObject ground = GameObject.Find("Ground");
        if (fixedRoute)
        {
            // The route brings its own ground (and climbs and dips through the plane's height).
            if (ground != null)
                Object.DestroyImmediate(ground);
        }
        else
        {
            if (ground == null)
            {
                ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
                ground.name = "Ground";
                ground.transform.position = Vector3.zero;
            }
            // 5x the original scale (5 -> 25, i.e. a 250x250m plane) so the drivable bus has
            // room to actually go somewhere instead of driving off the edge in a few seconds.
            ground.transform.localScale = new Vector3(25f, 1f, 25f);
        }

        // These used to be static scene objects for single-player testing.
        // Players are now spawned at runtime from the network prefab instead.
        DestroyIfExists("Player");
        DestroyIfExists("Main Camera");

        // The early test objects (cubes, lamp, crate, ball) sat on the route's start - gone.
        DestroyIfExists("Interactables");
        SetupDrinkProps();
        Transform busBoardingPoint = SetupBusModel();
        if (fixedRoute)
            SetupFixedRoute();
        var (smallBag, cabinBag, largeBag) = BaggageSceneSetup.SetupBaggageData();
        BaggageSceneSetup.SpawnBagPool(smallBag, cabinBag, largeBag);
        SetupNpcFollowers(busBoardingPoint);

        // The trip (departure time, stops, rest break, report) - a pre-placed NetworkObject
        // like everything else here.
        DestroyIfExists("TripManager");
        GameObject trip = new GameObject("TripManager");
        trip.AddComponent<NetworkObject>();
        TripManager tripManager = trip.AddComponent<TripManager>();
        typeof(TripManager).GetField("stopModel", PrivateInstance)?.SetValue(tripManager, BuildBusStopPrefab());
        typeof(TripManager).GetField("restStopModel", PrivateInstance)?.SetValue(tripManager, BuildRestStopPrefab());
        typeof(TripManager).GetField("terminalModel", PrivateInstance)?.SetValue(tripManager, BuildTerminalPrefab());
        // The police checkpoint model when there is one (placeholder shapes otherwise).
        typeof(TripManager).GetField("policeModel", PrivateInstance)?.SetValue(tripManager,
            AssetDatabase.LoadAssetAtPath<GameObject>(PoliceCheckpointModelPath));
        // The terminals' tire shop when there is a model for it.
        typeof(TripManager).GetField("tireShopModel", PrivateInstance)?.SetValue(tripManager,
            AssetDatabase.LoadAssetAtPath<GameObject>(TireShopModelPath));
        // The rest stop's market counter when there is a model for it.
        typeof(TripManager).GetField("marketModel", PrivateInstance)?.SetValue(tripManager,
            AssetDatabase.LoadAssetAtPath<GameObject>(MarketStandModelPath));

        // Traffic on the route around the bus (server-driven, a pre-placed NetworkObject).
        DestroyIfExists("Traffic");
        GameObject traffic = new GameObject("Traffic");
        traffic.AddComponent<NetworkObject>();
        TrafficManager trafficManager = traffic.AddComponent<TrafficManager>();
        var trafficModels = new GameObject[System.Enum.GetValues(typeof(TrafficManager.Model)).Length];
        for (int i = 0; i < trafficModels.Length; i++)
            trafficModels[i] = AssetDatabase.LoadAssetAtPath<GameObject>($"{TrafficModelFolder}/Traffic_{(TrafficManager.Model)i}.glb");
        typeof(TrafficManager).GetField("models", PrivateInstance)?.SetValue(trafficManager, trafficModels);

        GameObject playerPrefab = BuildPlayerPrefab();
        Transform[] spawnPoints = SetupSpawnPoints();
        SetupNetworkManager(playerPrefab, spawnPoints);

        SetupEventSystem();
        SetupSettingsMenu();
        SetupSkillTreeMenu();
        SetupTicketMenu();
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

    // GameObject.Find can't locate a "Missing Prefab" stub by name - Unity doesn't resolve
    // its name override once the source prefab asset is gone, so a stale reference like this
    // (left behind by a deleted/replaced model, e.g. the old Otobus1.glb -> Bus_Big.glb swap)
    // survives every DestroyIfExists("Bus") call and keeps reappearing as a scene-load
    // warning. Root-level scene objects are enumerated directly instead, since a missing
    // prefab has no usable component to search by.
    private static void DestroyMissingPrefabInstances(Scene scene)
    {
        foreach (GameObject root in scene.GetRootGameObjects())
        {
            if (PrefabUtility.GetPrefabInstanceStatus(root) == PrefabInstanceStatus.MissingAsset)
                Object.DestroyImmediate(root);
        }
    }

    private static GameObject BuildPlayerPrefab()
    {
        GameObject player = new GameObject("Player");

        // Sized to fit inside the bus: the aisle is ~0.57m wide and the cabin ~1.8m high.
        // stepOffset/slopeLimit let it get up the door-stair ramps (~55 degrees) from the ground.
        CharacterController controller = player.AddComponent<CharacterController>();
        controller.center = new Vector3(0f, HumanHeight * 0.5f, 0f);
        controller.height = HumanHeight;
        controller.radius = 0.22f;
        controller.skinWidth = 0.03f;
        controller.stepOffset = 0.45f;
        controller.slopeLimit = 60f;

        GameObject humanoidRoot = BuildHumanoid(player.transform, player.transform);

        GameObject cameraRig = new GameObject("CameraRig");
        cameraRig.transform.SetParent(player.transform, false);
        cameraRig.transform.localPosition = new Vector3(0f, 1.5f, 0f);

        GameObject camObj = new GameObject("Main Camera");
        camObj.tag = "MainCamera";
        Camera cam = camObj.AddComponent<Camera>();
        cam.nearClipPlane = 0.05f; // close to the bus walls without seeing through them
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

        NetworkObject playerNetworkObject = player.AddComponent<NetworkObject>();
        // Lets a client reparent their own player object without the server's involvement
        // - needed so PlayerController.EnterVehicle/ExitVehicle can seat the local player
        // under a Vehicle's driver seat directly (see OnTransformParentChanged in Netcode's
        // NetworkObject, which otherwise reverts any reparent attempted by a non-owner).
        playerNetworkObject.AllowOwnerToParent = true;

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
    // A person under 'parent': the Human model (with HumanAppearance to dress it) or, without
    // it, the placeholder capsules - plus the HumanoidLimbAnimator driving its joints from how
    // 'movementRoot' moves.
    private const string HumanModelPath = "Assets/Models/people/Human.glb";
    private const string PeopleMaterialFolder = "Assets/Materials/People";

    private static GameObject BuildHumanoid(Transform parent, Transform movementRoot, float placeholderWidthScale = 1f)
    {
        // The rigged, animated figure when there is one.
        GameObject rigged = AssetDatabase.LoadAssetAtPath<GameObject>(RiggedHumanModelPath);
        if (rigged != null)
            return BuildRiggedHuman(parent, movementRoot, rigged);

        Transform leftShoulder, rightShoulder, leftHip, rightHip, leftKnee = null, rightKnee = null;
        GameObject root;
        GameObject model = AssetDatabase.LoadAssetAtPath<GameObject>(HumanModelPath);
        if (model != null)
        {
            root = BuildHumanModel(parent, model, out leftShoulder, out rightShoulder, out leftHip, out rightHip, out leftKnee, out rightKnee);
        }
        else
        {
            Debug.LogWarning($"Human model not found at {HumanModelPath} - using placeholder capsules.");
            root = BuildHumanoidVisual(parent, out leftShoulder, out rightShoulder, out leftHip, out rightHip, placeholderWidthScale);
        }

        HumanoidLimbAnimator limbAnimator = root.AddComponent<HumanoidLimbAnimator>();
        var animatorType = typeof(HumanoidLimbAnimator);
        animatorType.GetField("movementRoot", PrivateInstance)?.SetValue(limbAnimator, movementRoot);
        animatorType.GetField("leftShoulder", PrivateInstance)?.SetValue(limbAnimator, leftShoulder);
        animatorType.GetField("rightShoulder", PrivateInstance)?.SetValue(limbAnimator, rightShoulder);
        animatorType.GetField("leftHip", PrivateInstance)?.SetValue(limbAnimator, leftHip);
        animatorType.GetField("rightHip", PrivateInstance)?.SetValue(limbAnimator, rightHip);
        animatorType.GetField("leftKnee", PrivateInstance)?.SetValue(limbAnimator, leftKnee);
        animatorType.GetField("rightKnee", PrivateInstance)?.SetValue(limbAnimator, rightKnee);
        return root;
    }

    // HumanRigged.glb: one skinned figure on an armature, with its animation clips (Idle, Walk,
    // Run, TurnLeft, TurnRight, Jump, Fall, CrouchIdle, CrouchWalk, Sit, Carry). Same height,
    // hip height, variant parts and material names as Human.glb, so HumanAppearance dresses it
    // the same way; HumanAnimator plays the clips on its Animator from how it moves.
    private const string RiggedHumanModelPath = "Assets/Models/people/HumanRigged.glb";

    private static GameObject BuildRiggedHuman(Transform parent, Transform movementRoot, GameObject model)
    {
        GameObject root = new GameObject("HumanoidRoot");
        root.transform.SetParent(parent, false);

        GameObject instance = (GameObject)PrefabUtility.InstantiatePrefab(model);
        PrefabUtility.UnpackPrefabInstance(instance, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
        instance.name = "Figure";
        instance.transform.SetParent(root.transform, false);
        instance.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
        ApplyModelMaterials(instance.transform, PeopleMaterialFolder);
        foreach (SkinnedMeshRenderer skinned in instance.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            skinned.updateWhenOffscreen = true; // bounds follow the pose (sitting, crouching)

        // The clips' paths start at the glTF scene root, where the importer puts the Animator.
        Animator animator = instance.GetComponentInChildren<Animator>(true);
        if (animator == null)
            animator = instance.AddComponent<Animator>();
        animator.runtimeAnimatorController = null;
        animator.applyRootMotion = false;
        animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;

        var clips = new AnimationClip[System.Enum.GetValues(typeof(HumanAnimator.Clip)).Length];
        AnimationClip carry = null;
        var found = new List<string>();
        foreach (Object asset in AssetDatabase.LoadAllAssetsAtPath(RiggedHumanModelPath))
        {
            if (!(asset is AnimationClip clip) || clip.name.StartsWith("__preview__"))
                continue;
            string name = clip.name.Contains("|") ? clip.name.Substring(clip.name.LastIndexOf('|') + 1) : clip.name;
            found.Add(name);
            if (string.Equals(name, "Carry", System.StringComparison.OrdinalIgnoreCase))
                carry = clip;
            else if (System.Enum.TryParse(name, true, out HumanAnimator.Clip slot))
                clips[(int)slot] = clip;
        }

        HumanAnimator humanAnimator = root.AddComponent<HumanAnimator>();
        var type = typeof(HumanAnimator);
        type.GetField("animator", PrivateInstance)?.SetValue(humanAnimator, animator);
        type.GetField("movementRoot", PrivateInstance)?.SetValue(humanAnimator, movementRoot);
        type.GetField("clips", PrivateInstance)?.SetValue(humanAnimator, clips);
        type.GetField("carryClip", PrivateInstance)?.SetValue(humanAnimator, carry);
        root.AddComponent<HumanAppearance>();

        var missing = new List<string>();
        foreach (HumanAnimator.Clip slot in System.Enum.GetValues(typeof(HumanAnimator.Clip)))
        {
            if (clips[(int)slot] == null)
                missing.Add(slot.ToString());
        }
        if (carry == null)
            missing.Add("Carry");
        if (missing.Count > 0)
            Debug.LogWarning($"[Human] HumanRigged.glb clips: {string.Join(", ", found)} - missing: {string.Join(", ", missing)}.");
        return root;
    }

    // Human.glb is authored at the real height (1.75 m, hips at 0.85 m - Passenger.HipHeight)
    // and narrow enough for a bus seat, so it goes in at scale 1 and isn't narrowed. Its
    // materials become project-owned copies (like the bus); HumanAppearance recolors them per
    // person with property blocks.
    private static GameObject BuildHumanModel(Transform parent, GameObject model,
        out Transform leftShoulder, out Transform rightShoulder, out Transform leftHip, out Transform rightHip,
        out Transform leftKnee, out Transform rightKnee)
    {
        GameObject root = new GameObject("HumanoidRoot");
        root.transform.SetParent(parent, false);

        GameObject instance = (GameObject)PrefabUtility.InstantiatePrefab(model);
        PrefabUtility.UnpackPrefabInstance(instance, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
        instance.name = "Figure";
        instance.transform.SetParent(root.transform, false);
        instance.transform.localPosition = Vector3.zero;
        instance.transform.localRotation = Quaternion.identity;
        ApplyModelMaterials(instance.transform, PeopleMaterialFolder);

        leftShoulder = FindDeep(instance.transform, "Pivot_LeftShoulder");
        rightShoulder = FindDeep(instance.transform, "Pivot_RightShoulder");
        leftHip = FindDeep(instance.transform, "Pivot_LeftHip");
        rightHip = FindDeep(instance.transform, "Pivot_RightHip");
        leftKnee = FindDeep(instance.transform, "Pivot_LeftKnee");
        rightKnee = FindDeep(instance.transform, "Pivot_RightKnee");

        root.AddComponent<HumanAppearance>();
        return root;
    }

    // Placeholder figure: capsules and a sphere.
    private static GameObject BuildHumanoidVisual(
        Transform parent,
        out Transform leftShoulder, out Transform rightShoulder,
        out Transform leftHip, out Transform rightHip,
        float widthScale = 1f)
    {
        GameObject root = new GameObject("HumanoidRoot");
        root.transform.SetParent(parent, false);

        // The rig below is authored ~2.05m tall; scaled to HumanHeight so people fit the bus.
        // A separate child keeps this scale when crouching rescales the root. widthScale
        // narrows it along X only - the axis the limbs swing around, so swinging and the
        // seated pose don't skew.
        GameObject figure = new GameObject("Figure");
        figure.transform.SetParent(root.transform, false);
        figure.transform.localScale = new Vector3(HumanFigureScale * widthScale, HumanFigureScale, HumanFigureScale);

        GameObject torso = GameObject.CreatePrimitive(PrimitiveType.Capsule);
        torso.name = "Torso";
        torso.transform.SetParent(figure.transform, false);
        torso.transform.localPosition = new Vector3(0f, 1.35f, 0f);
        torso.transform.localScale = new Vector3(0.56f, 0.35f, 0.56f);
        Object.DestroyImmediate(torso.GetComponent<CapsuleCollider>());

        GameObject head = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        head.name = "Head";
        head.transform.SetParent(figure.transform, false);
        head.transform.localPosition = new Vector3(0f, 1.86f, 0f);
        head.transform.localScale = Vector3.one * 0.38f;
        Object.DestroyImmediate(head.GetComponent<SphereCollider>());

        leftShoulder = CreateLimbSegment(figure.transform, "LeftArm", new Vector3(-0.34f, 1.62f, 0f), 0.62f, 0.11f);
        rightShoulder = CreateLimbSegment(figure.transform, "RightArm", new Vector3(0.34f, 1.62f, 0f), 0.62f, 0.11f);
        leftHip = CreateLimbSegment(figure.transform, "LeftLeg", new Vector3(-0.15f, 1f, 0f), 1f, 0.14f);
        rightHip = CreateLimbSegment(figure.transform, "RightLeg", new Vector3(0.15f, 1f, 0f), 1f, 0.14f);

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

    // The passenger pool: static, pre-placed NetworkObjects (same pattern as the bus - not
    // spawned from a prefab at runtime), parked in a row far from play. TripManager puts some
    // of them on every trip with a fresh name and ticket; the rest stay hidden. Each reuses
    // BuildHumanoidVisual/HumanoidLimbAnimator for the same low-poly look as the player, and
    // NpcFollower walks them through the trip (server-authoritative).
    private const int PassengerPoolSize = 12;
    private static readonly Vector3 PassengerPoolPosition = new Vector3(-100f, 0f, -80f);

    private static void SetupNpcFollowers(Transform busBoardingPoint)
    {
        DestroyIfExists("NpcFollowers");

        GameObject root = new GameObject("NpcFollowers");
        for (int i = 0; i < PassengerPoolSize; i++)
        {
            Vector3 position = PassengerPoolPosition + new Vector3(0f, 0f, i * 1.5f);
            SetupNpcFollower(root.transform, $"NpcFollower_{i}", position, $"Yolcu {i + 1}", default, busBoardingPoint);
        }
    }

    private static void SetupNpcFollower(Transform parent, string name, Vector3 position, string passengerName, PassengerTicket ticket, Transform busBoardingPoint)
    {
        GameObject npc = new GameObject(name);
        npc.transform.SetParent(parent, false);
        npc.transform.position = position;

        CharacterController controller = npc.AddComponent<CharacterController>();
        controller.center = new Vector3(0f, HumanHeight * 0.5f, 0f);
        controller.height = HumanHeight;
        controller.radius = 0.3f;

        BuildHumanoid(npc.transform, npc.transform, NpcWidthScale);

        npc.AddComponent<NetworkObject>();

        // Server-authoritative (no owner needed - see NpcFollower), unlike the player's
        // own Owner-authority NetworkTransform.
        NetworkTransform netTransform = npc.AddComponent<NetworkTransform>();
        netTransform.AuthorityMode = NetworkTransform.AuthorityModes.Server;

        NpcFollower follower = npc.AddComponent<NpcFollower>();
        typeof(NpcFollower).GetField("boardingPoint", PrivateInstance)?.SetValue(follower, busBoardingPoint);

        PassengerTicketHolder ticketHolder = npc.AddComponent<PassengerTicketHolder>();
        typeof(PassengerTicketHolder).GetField("passengerName", PrivateInstance)?.SetValue(ticketHolder, passengerName);
        typeof(PassengerTicketHolder).GetField("initialTicket", PrivateInstance)?.SetValue(ticketHolder, ticket);
        SetPrompt(ticketHolder, "Press E to view ticket");

        npc.AddComponent<Passenger>();

        // Keeps a seated passenger aimable (their CharacterController is switched off in the
        // seat); thin enough that the conductor's camera in the aisle stays outside it.
        CapsuleCollider aimCapsule = npc.AddComponent<CapsuleCollider>();
        aimCapsule.isTrigger = true;
        aimCapsule.center = new Vector3(0f, HumanHeight * 0.5f, 0f);
        aimCapsule.height = HumanHeight;
        aimCapsule.radius = 0.3f;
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

    private static void SetPrompt(Interactable interactable, string prompt)
    {
        typeof(Interactable).GetField("prompt", PrivateInstance)?.SetValue(interactable, prompt);
    }

    // Bus_Big.glb: a real-size coach (13.3 x 2.5 x 3.8m), its parts under a "Bus_Coach_HD"
    // node. It's authored with its length along Z (front at -Z) and the doors on the right,
    // but the rest of the game reads the bus with its front at local -X and its width along Z
    // (Vehicle, VehicleWheel, BusInterior, RoadGenerator): the parts are moved onto a plain
    // "Bus" root a quarter turn round, which puts the front at -X and the door side at +Z.
    private const string BusModelPath = "Assets/Models/busses/Bus_Big.glb";
    private static readonly Quaternion ModelToBus = Quaternion.Euler(0f, 90f, 0f);

    // Model parts the scene is built from.
    private const string BusBodyName = "Bus_Body";
    private const string BusFloorName = "Int_Floors";
    private const string DriverSeatName = "Seat_Driver";
    private const string GalleyName = "Int_Galley";
    private const string DoorLeafPrefix = "Door_";
    private const string PassengerDoorName = "Door_Middle";
    private const string CrewDoorMarker = "Trigger_FrontDoor"; // on the ground outside the front door
    private const string FrontDoorName = "Door_Front";
    // Luggage bays under the deck: the model's BayVolume_* boxes. C is left out - the middle
    // stairwell takes up its door side. Bay doors: the BayDoor_* parts.
    private static readonly string[] LuggageBayNames = { "BayVolume_A", "BayVolume_B" };
    private const string BayDoorPrefix = "BayDoor_";
    private const float BayCellSize = 0.14f;
    private const string SteeringWheelName = "Steering_Wheel";
    // Solid inside the cabin: as one box each, or one box per separate piece of the mesh
    // (their combined bounds would fill the cabin).
    private static readonly string[] SolidParts = { "Seat_Driver", "Seat_Muavin" };
    private static readonly string[] SolidPieceParts = { "Int_Dashboard", "Int_Partitions" };

    // The front pair steers; the drive and tag axles behind it don't.
    private static readonly string[] FrontWheelNames = { "Wheel_Front_L", "Wheel_Front_R" };
    private static readonly string[] AllWheelNames =
    {
        "Wheel_Front_L", "Wheel_Front_R",
        "Wheel_Drive_L", "Wheel_Drive_R",
        "Wheel_Tag_L", "Wheel_Tag_R",
    };

    // Returns the passenger boarding point (outside the passenger door) so SetupNpcFollowers
    // can send fully-delivered passengers there to board - null if the bus model wasn't found.
    private static Transform SetupBusModel()
    {
        DestroyIfExists("Bus");

        GameObject busAsset = AssetDatabase.LoadAssetAtPath<GameObject>(BusModelPath);
        if (busAsset == null)
        {
            Debug.LogWarning($"Bus model not found at {BusModelPath} - skipping placement.");
            return null;
        }

        GameObject bus = new GameObject("Bus");
        bus.transform.SetPositionAndRotation(new Vector3(0f, 0f, -14f), Quaternion.identity);

        // Unpacked so the parts can leave the imported hierarchy (Unity refuses to reparent
        // inside a live prefab instance); the wrapper nodes left behind, and the model's stray
        // "Empty", are dropped.
        GameObject model = (GameObject)PrefabUtility.InstantiatePrefab(busAsset);
        PrefabUtility.UnpackPrefabInstance(model, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
        model.transform.SetPositionAndRotation(bus.transform.position, ModelToBus);
        Transform modelBody = FindDeep(model.transform, BusBodyName);
        if (modelBody == null)
        {
            Debug.LogWarning($"Bus model has no '{BusBodyName}' part - skipping placement.");
            Object.DestroyImmediate(model);
            Object.DestroyImmediate(bus);
            return null;
        }
        Transform partsRoot = modelBody.parent;
        while (partsRoot.childCount > 0)
            partsRoot.GetChild(0).SetParent(bus.transform, true);
        Object.DestroyImmediate(model);

        ApplyBusMaterials(bus.transform);

        // Renderer.bounds can read stale values right after a transform change until the
        // transform caches catch up - sync so the bounds below see the parts where they are.
        Physics.SyncTransforms();

        Transform floorTransform = bus.transform.Find(BusFloorName);
        Bounds hullBounds = CombinedRendererBounds(bus.transform.Find(BusBodyName).gameObject, floorTransform);

        // The hull box starts at wheel-center height, not at the body's bottom: the wheel
        // suspension holds the bus up, and a hull collider resting in the ground at ride height
        // makes the physics engine shove it out of the ground every step (launch).
        float wheelCenterHeight = float.MinValue;
        foreach (string wheelName in AllWheelNames)
        {
            Transform wheelNode = bus.transform.Find(wheelName);
            if (wheelNode != null)
                wheelCenterHeight = Mathf.Max(wheelCenterHeight, CombinedRendererBounds(wheelNode.gameObject, null).center.y);
        }
        Bounds colliderBounds = hullBounds;
        if (wheelCenterHeight > colliderBounds.min.y && wheelCenterHeight < colliderBounds.max.y)
            colliderBounds.SetMinMax(new Vector3(colliderBounds.min.x, wheelCenterHeight, colliderBounds.min.z), colliderBounds.max);

        // BoxCollider sizes are local: divide the world size back by the bus scale.
        Vector3 lossyScale = bus.transform.lossyScale;
        BoxCollider collider = bus.AddComponent<BoxCollider>();
        collider.center = bus.transform.InverseTransformPoint(colliderBounds.center);
        collider.size = new Vector3(
            colliderBounds.size.x / Mathf.Max(0.0001f, lossyScale.x),
            colliderBounds.size.y / Mathf.Max(0.0001f, lossyScale.y),
            colliderBounds.size.z / Mathf.Max(0.0001f, lossyScale.z));
        // Only a size reference now (Vehicle inertia, RoadGenerator bumpers): the colliders
        // that actually collide follow the model and are built in BuildBusColliders.
        collider.enabled = false;

        Rigidbody body = bus.AddComponent<Rigidbody>();
        body.mass = 8000f;
        body.linearDamping = 0.002f; // Vehicle applies real air drag and rolling resistance
        body.angularDamping = 0.5f; // tire grip does the real yaw damping now
        body.useGravity = true;
        // No rotation locks: the wheels' springs and anti-roll bars keep it level (see
        // Vehicle.cs), which is what lets it dive under braking and lean in corners.
        body.constraints = RigidbodyConstraints.None;
        // Continuous (not Discrete) collision detection + interpolation: a big, fast, heavy
        // box moving at speed on Discrete detection can tunnel a few centimeters into
        // whatever it hits before the next physics step notices, and the resulting
        // penetration-correction impulse is what was launching the bus into the air on
        // impact. Continuous checks for that overlap mid-sweep instead of after the fact,
        // so collisions resolve with a normal, small contact response. Interpolation just
        // smooths the visual result between fixed steps.
        body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
        body.interpolation = RigidbodyInterpolation.Interpolate;

        // Raycast wheels (see VehicleWheel): suspension, drive and grip all come from each
        // wheel's ground contact. Each wheel's spring is sized for an equal share of the mass.
        const float suspensionTravel = 0.3f;
        Vector3 hullUp = bus.transform.up;
        int wheelCount = 0;
        foreach (string wheelName in AllWheelNames)
        {
            if (bus.transform.Find(wheelName) != null)
                wheelCount++;
        }
        float massPerWheel = body.mass / Mathf.Max(1, wheelCount);

        var steerableWheels = new List<VehicleWheel>();
        var allWheels = new List<VehicleWheel>();
        foreach (string wheelName in AllWheelNames)
        {
            Transform wheelTransform = bus.transform.Find(wheelName);
            if (wheelTransform == null)
            {
                Debug.LogWarning($"Bus wheel '{wheelName}' not found - skipping.");
                continue;
            }

            bool isFront = System.Array.IndexOf(FrontWheelNames, wheelName) >= 0;
            VehicleWheel wheel = VehicleWheel.Create(bus.transform, wheelTransform, isFront, wheelName,
                hullUp, suspensionTravel, massPerWheel);
            allWheels.Add(wheel);
            if (isFront)
                steerableWheels.Add(wheel);
        }

        NetworkObject networkObject = bus.AddComponent<NetworkObject>();
        networkObject.AutoObjectParentSync = false;

        NetworkTransform netTransform = bus.AddComponent<NetworkTransform>();
        netTransform.AuthorityMode = NetworkTransform.AuthorityModes.Owner;

        // Driver seat on the model's own; the driver gets out through the front door, onto the
        // ground a step out from its marker.
        GameObject driverSeatObj = new GameObject("DriverSeat");
        driverSeatObj.transform.SetParent(bus.transform, false);
        Transform modelDriverSeat = bus.transform.Find(DriverSeatName);
        if (modelDriverSeat != null)
        {
            Bounds seatBounds = CombinedRendererBounds(modelDriverSeat.gameObject, null);
            driverSeatObj.transform.position = new Vector3(
                seatBounds.center.x, seatBounds.min.y + seatBounds.size.y * 0.35f, seatBounds.center.z);
        }
        else
        {
            driverSeatObj.transform.position = hullBounds.center + new Vector3(-hullBounds.extents.x * 0.8f, 0f, -hullBounds.extents.z * 0.5f);
        }

        GameObject exitPointObj = new GameObject("ExitPoint");
        exitPointObj.transform.SetParent(bus.transform, false);
        Transform crewDoor = bus.transform.Find(CrewDoorMarker);
        Vector3 exitPosition = crewDoor != null ? crewDoor.position : new Vector3(driverSeatObj.transform.position.x, hullBounds.min.y, hullBounds.max.z);
        exitPosition.z = exitPosition.z > hullBounds.center.z ? hullBounds.max.z + 1f : hullBounds.min.z - 1f;
        exitPosition.y += 0.1f;
        exitPointObj.transform.position = exitPosition;

        Vehicle vehicle = bus.AddComponent<Vehicle>();
        SetPrompt(vehicle, "Press E to drive");
        typeof(Vehicle).GetField("driverSeat", PrivateInstance)?.SetValue(vehicle, driverSeatObj.transform);
        typeof(Vehicle).GetField("exitPoint", PrivateInstance)?.SetValue(vehicle, exitPointObj.transform);
        typeof(Vehicle).GetField("steerableWheels", PrivateInstance)?.SetValue(vehicle, steerableWheels.ToArray());
        typeof(Vehicle).GetField("allWheels", PrivateInstance)?.SetValue(vehicle, allWheels.ToArray());
        typeof(Vehicle).GetField("hullExtents", PrivateInstance)?.SetValue(vehicle, collider);

        // Engine sound from the rear engine bay (the front faces -X, so the rear is +X).
        GameObject engineSound = new GameObject("EngineSound");
        engineSound.transform.SetParent(bus.transform, false);
        engineSound.transform.position = new Vector3(hullBounds.max.x - 1f, wheelCenterHeight + 0.5f, hullBounds.center.z);
        VehicleEngineAudio engineAudio = engineSound.AddComponent<VehicleEngineAudio>();
        typeof(VehicleEngineAudio).GetField("vehicle", PrivateInstance)?.SetValue(engineAudio, vehicle);

        // Brake squeal from wheel height, mid-bus.
        GameObject brakeSound = new GameObject("BrakeSound");
        brakeSound.transform.SetParent(bus.transform, false);
        brakeSound.transform.position = new Vector3(hullBounds.center.x, wheelCenterHeight, hullBounds.center.z);
        VehicleBrakeAudio brakeAudio = brakeSound.AddComponent<VehicleBrakeAudio>();
        typeof(VehicleBrakeAudio).GetField("vehicle", PrivateInstance)?.SetValue(brakeAudio, vehicle);

        // The road: the fixed route (SetupFixedRoute), generating is on hold. The props kit
        // still gives the speed signs by the radars.
        RoadGenerator road = bus.AddComponent<RoadGenerator>();
        typeof(RoadGenerator).GetField("propsKit", PrivateInstance)?.SetValue(road, BuildRoadsidePropsPrefab());

        return SetupBusInterior(bus, hullBounds, wheelCenterHeight);
    }

    // The Ankara - Kırıkkale route (Assets/Models/environment/AnkaraKirikkale_Road.glb): the
    // road the bus drives instead of the generated one. Both carriageways, shoulders, median
    // and the ground either side get colliders; the guardrails stay visual, since stops stand
    // on the right shoulder where the rail runs. The bus's carriageway center line is read
    // from Road_Asphalt (a strip: left and right edge per cross-section), handed to the bus's
    // RoadGenerator, and the bus is parked on it at the start, in the right lane.
    public const string PoliceCheckpointModelPath = "Assets/Models/environment/PoliceCheckpoint.glb";
    public const string MarketStandModelPath = "Assets/Models/stops/MarketStand.glb";
    public const string TireShopModelPath = "Assets/Models/stops/TireShop.glb";
    public const string ServiceVanModelPath = "Assets/Models/vehicles/ServiceVan.glb";
    public const string TireMechanicModelPath = "Assets/Models/people/TireMechanic.glb";
    public const string SupplyCrateModelPath = "Assets/Models/equipments/SupplyCrate.glb";
    public const string TrafficModelFolder = "Assets/Models/vehicles/traffic";
    public const string RouteModelPath = "Assets/Models/environment/AnkaraKirikkale_Road.glb";
    private const string RouteRootName = "Route_AnkaraKirikkale";
    private const float RouteStartDistance = 40f;
    private static readonly string[] RouteColliderParts =
    {
        "Road_Asphalt", "Road_Asphalt_Opp", "Road_Shoulder_R", "Road_Shoulder_L_in", "Road_Shoulder_Opp_in",
        "Road_Shoulder_Opp_out", "Road_Median", "Median_Barrier", "Ground", "Ground_Fill",
    };

    private static void SetupFixedRoute()
    {
        GameObject bus = GameObject.Find("Bus");
        RoadGenerator road = bus != null ? bus.GetComponent<RoadGenerator>() : null;
        GameObject routeAsset = AssetDatabase.LoadAssetAtPath<GameObject>(RouteModelPath);
        if (road == null || routeAsset == null)
            return;

        // A prefab instance (not unpacked): the model has ~26,000 objects, which the scene
        // file then only references.
        GameObject route = (GameObject)PrefabUtility.InstantiatePrefab(routeAsset);
        route.name = RouteRootName;
        route.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);

        int colliders = 0;
        foreach (string part in RouteColliderParts)
        {
            Transform node = FindDeep(route.transform, part);
            if (node == null)
                continue;
            foreach (MeshFilter filter in node.GetComponentsInChildren<MeshFilter>(true))
            {
                MeshCollider collider = filter.gameObject.AddComponent<MeshCollider>();
                collider.sharedMesh = filter.sharedMesh;
                colliders++;
            }
        }

        Vector3[] centerLine = RouteCenterLine(route.transform, out float width);
        if (centerLine == null)
        {
            Debug.LogError("[Route] Couldn't read the center line from Road_Asphalt - the bus has no road.");
            return;
        }

        SetupRouteBuildings(route, centerLine);

        typeof(RoadGenerator).GetField("fixedRoute", PrivateInstance)?.SetValue(road, centerLine);
        typeof(RoadGenerator).GetField("fixedRouteRoot", PrivateInstance)?.SetValue(road, route);
        typeof(RoadGenerator).GetField("roadWidth", PrivateInstance)?.SetValue(road, width);
        typeof(RoadGenerator).GetField("fixedRouteStart", PrivateInstance)?.SetValue(road, RouteStartDistance);

        // The bus at the start, hull centered in the right lane, facing along the road.
        if (RoadGenerator.RoutePose(centerLine, RouteStartDistance, width * 0.25f, out Vector3 point, out Vector3 direction))
        {
            BoxCollider hull = bus.GetComponent<BoxCollider>();
            Quaternion rotation = Quaternion.LookRotation(Vector3.Cross(Vector3.up, direction), Vector3.up); // local -X forward
            Vector3 hullOffset = hull != null ? rotation * new Vector3(hull.center.x, 0f, hull.center.z) : Vector3.zero;
            bus.transform.SetPositionAndRotation(point - hullOffset + Vector3.up * 0.05f, rotation);
        }

        float length = 0f;
        for (int i = 1; i < centerLine.Length; i++)
            length += Vector3.Distance(centerLine[i - 1], centerLine[i]);
        Debug.Log($"[Route] {RouteRootName}: {centerLine.Length} points, {length / 1000f:0.0} km, carriageway {width:0.0} m, " +
                  $"{colliders} colliders, bus at {bus.transform.position}.");
    }

    // The route's buildings: its "Buildings" mesh is one mesh of plain boxes (walls by color -
    // Bld_Wall0-4, Bld_Industrial, Bld_Mosque - and roofs, Bld_Roof). Each connected piece is a
    // building: its footprint (the smallest rectangle around it), base, wall height (3.1 m a
    // floor) and kind pick one of the Bld_* models, scaled to the plot and copied side by side
    // along its long side, front toward the road, walls in the box's color. The boxes are
    // hidden; RouteBuildings builds the models at startup.
    private const string BuildingModelFolder = "Assets/Models/environment/buildings";

    private enum BuildingModel { ShopRow, House2, Apartment3, Apartment4, Apartment5, Apartment8, Public, Workshop, Warehouse, Mosque }

    // Each model's footprint (width along its X, depth along Z) and wall height, as authored.
    private static readonly Vector3[] BuildingModelSizes =
    {
        new Vector3(16f, 3.5f, 12f), new Vector3(20f, 6.6f, 14f), new Vector3(20f, 9.7f, 14f), new Vector3(20f, 12.8f, 14f),
        new Vector3(20f, 15.9f, 14f), new Vector3(24f, 25.2f, 18f), new Vector3(40f, 9.7f, 18f), new Vector3(28f, 7.1f, 16f),
        new Vector3(60f, 7.6f, 40f), new Vector3(19f, 9f, 16f),
    };

    private struct RouteBox
    {
        public Vector2 center, along; // footprint center (x, z) and its long side's direction
        public float width, depth, baseY, wallHeight;
        public string kind;
        public Color color;
    }

    private static void SetupRouteBuildings(GameObject route, Vector3[] centerLine)
    {
        // The import splits the mesh by material: roofs on "Buildings", each wall color on a
        // child of it.
        Transform boxes = FindDeep(route.transform, "Buildings");
        MeshFilter[] filters = boxes != null ? boxes.GetComponentsInChildren<MeshFilter>(true) : new MeshFilter[0];
        var models = new GameObject[BuildingModelSizes.Length];
        int found = 0;
        for (int i = 0; i < models.Length; i++)
        {
            models[i] = AssetDatabase.LoadAssetAtPath<GameObject>($"{BuildingModelFolder}/Bld_{(BuildingModel)i}.glb");
            if (models[i] != null)
                found++;
        }
        if (filters.Length == 0 || found == 0)
        {
            Debug.LogWarning("[Route] No Buildings mesh or no Bld_* models - the route keeps its box buildings.");
            return;
        }

        List<RouteBox> plots = ReadRouteBoxes(filters);
        var placements = new List<RouteBuildings.Placement>();
        var counts = new int[models.Length];
        int skipped = 0;
        foreach (RouteBox plot in plots)
        {
            BuildingModel choice = ChooseBuildingModel(plot);
            if (models[(int)choice] == null)
                continue;
            Vector3 size = BuildingModelSizes[(int)choice];

            // Front (the model's +Z) toward the road: across the long side, whichever way the
            // nearest bit of road is.
            Vector2 across = new Vector2(-plot.along.y, plot.along.x);
            Vector2 toRoad = NearestRoadPoint(centerLine, plot.center) - plot.center;
            if (Vector2.Dot(across, toRoad) < 0f)
                across = -across;
            float yaw = Mathf.Atan2(across.x, across.y) * Mathf.Rad2Deg;

            // Copies side by side along the long side (and rows back to back on deep plots).
            int columns = Mathf.Max(1, Mathf.RoundToInt(plot.width / size.x));
            int rows = Mathf.Max(1, Mathf.RoundToInt(plot.depth / size.z));
            float tileWidth = plot.width / columns, tileDepth = plot.depth / rows;
            Vector3 scale = new Vector3(
                Mathf.Clamp(tileWidth / size.x, 0.5f, 2f),
                Mathf.Clamp(plot.wallHeight / size.y, 0.4f, 3f),
                Mathf.Clamp(tileDepth / size.z, 0.5f, 2f));
            Color tint = plot.kind.StartsWith("Bld_Wall") ? plot.color : new Color(0f, 0f, 0f, 0f);
            for (int c = 0; c < columns; c++)
            {
                for (int r = 0; r < rows; r++)
                {
                    Vector2 spot = plot.center
                                   + plot.along * ((c - (columns - 1) * 0.5f) * tileWidth)
                                   - across * ((r - (rows - 1) * 0.5f) * tileDepth);
                    if (ReachesRoad(centerLine, spot, plot.along * (size.x * scale.x * 0.5f), across * (size.z * scale.z * 0.5f)))
                    {
                        skipped++; // the route has a few boxes on its junctions
                        continue;
                    }
                    placements.Add(new RouteBuildings.Placement
                    {
                        model = (int)choice,
                        position = new Vector3(spot.x, plot.baseY, spot.y),
                        yaw = yaw,
                        scale = scale,
                        wallTint = tint,
                    });
                    counts[(int)choice]++;
                }
            }
        }

        if (placements.Count == 0)
        {
            Debug.LogWarning($"[Route] {plots.Count} boxes read, none placed - the route keeps its box buildings.");
            return;
        }
        boxes.gameObject.SetActive(false);
        GameObject holder = new GameObject("RouteBuildings");
        holder.transform.SetParent(route.transform, false);
        RouteBuildings buildings = holder.AddComponent<RouteBuildings>();
        typeof(RouteBuildings).GetField("models", PrivateInstance)?.SetValue(buildings, models);
        typeof(RouteBuildings).GetField("placements", PrivateInstance)?.SetValue(buildings, placements.ToArray());

        string summary = "";
        for (int i = 0; i < counts.Length; i++)
            summary += $"{(BuildingModel)i} {counts[i]}{(models[i] == null ? " (no model)" : "")}, ";
        Debug.Log($"[Route] {plots.Count} buildings -> {placements.Count} models ({skipped} left out, on the road): {summary.TrimEnd(',', ' ')}.");
    }

    // Residential boxes by floor count (wide low ones are copies of the house or the public
    // building), industrial by size, and the mosques.
    private static BuildingModel ChooseBuildingModel(RouteBox plot)
    {
        if (plot.kind == "Bld_Mosque")
            return BuildingModel.Mosque;
        if (plot.kind == "Bld_Industrial")
            return plot.width * plot.depth > 1200f ? BuildingModel.Warehouse : BuildingModel.Workshop;
        int floors = Mathf.RoundToInt(plot.wallHeight / 3.1f);
        if (floors <= 1)
            return BuildingModel.ShopRow;
        if (floors == 2)
            return BuildingModel.House2;
        if (floors == 3)
            return plot.width > 40f ? BuildingModel.Public : BuildingModel.Apartment3;
        if (floors == 4)
            return BuildingModel.Apartment4;
        if (floors == 5)
            return BuildingModel.Apartment5;
        return BuildingModel.Apartment8;
    }

    // Whether a footprint (center, half extents along and across) reaches onto the road band:
    // from the far shoulder of the opposite carriageway (28.5 m left of the center line) to
    // the right guardrail (9.3 m right), plus a meter.
    private static bool ReachesRoad(Vector3[] centerLine, Vector2 center, Vector2 halfAlong, Vector2 halfAcross)
    {
        for (int k = 0; k < 9; k++)
        {
            Vector2 p = center + halfAlong * ((k % 3) - 1) + halfAcross * ((k / 3) - 1);
            float best = float.MaxValue, side = 0f;
            for (int i = 0; i + 1 < centerLine.Length; i++)
            {
                Vector2 a = new Vector2(centerLine[i].x, centerLine[i].z);
                Vector2 ab = new Vector2(centerLine[i + 1].x, centerLine[i + 1].z) - a, ap = p - a;
                if (ap.sqrMagnitude > 10000f)
                    continue; // > 100 m away
                float t = Mathf.Clamp01(Vector2.Dot(ap, ab) / Mathf.Max(0.0001f, ab.sqrMagnitude));
                Vector2 off = ap - ab * t;
                if (off.sqrMagnitude < best)
                {
                    best = off.sqrMagnitude;
                    side = Vector2.Dot(off, new Vector2(ab.y, -ab.x).normalized); // + right of travel
                }
            }
            if (best < float.MaxValue && side > -29.5f && side < 10.3f)
                return true;
        }
        return false;
    }

    private static Vector2 NearestRoadPoint(Vector3[] centerLine, Vector2 point)
    {
        Vector2 best = point;
        float bestDistance = float.MaxValue;
        for (int i = 0; i < centerLine.Length; i++)
        {
            Vector2 p = new Vector2(centerLine[i].x, centerLine[i].z);
            float distance = (p - point).sqrMagnitude;
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = p;
            }
        }
        return best;
    }

    // The boxes in the route's Buildings meshes, one per connected piece (vertices that share
    // a triangle, or a position - a building's walls and roof are in different meshes).
    private static List<RouteBox> ReadRouteBoxes(MeshFilter[] filters)
    {
        var vertexList = new List<Vector3>();
        var parts = new List<(int first, Mesh mesh, Material[] materials)>();
        var allMaterials = new List<Material>();
        foreach (MeshFilter filter in filters)
        {
            MeshRenderer renderer = filter.GetComponent<MeshRenderer>();
            if (filter.sharedMesh == null || renderer == null)
                continue;
            parts.Add((vertexList.Count, filter.sharedMesh, renderer.sharedMaterials));
            allMaterials.AddRange(renderer.sharedMaterials);
            Matrix4x4 toWorld = filter.transform.localToWorldMatrix;
            foreach (Vector3 v in filter.sharedMesh.vertices)
                vertexList.Add(toWorld.MultiplyPoint3x4(v));
        }
        Vector3[] vertices = vertexList.ToArray();

        var parent = new int[vertices.Length];
        for (int i = 0; i < parent.Length; i++)
            parent[i] = i;
        int Find(int a)
        {
            while (parent[a] != a)
                a = parent[a] = parent[parent[a]];
            return a;
        }
        void Union(int a, int b)
        {
            a = Find(a);
            b = Find(b);
            if (a != b)
                parent[a] = b;
        }

        var materialOf = new string[vertices.Length];
        foreach ((int first, Mesh mesh, Material[] materials) in parts)
        {
            for (int s = 0; s < mesh.subMeshCount; s++)
            {
                string name = s < materials.Length && materials[s] != null ? materials[s].name : "";
                int[] triangles = mesh.GetTriangles(s);
                for (int t = 0; t < triangles.Length; t += 3)
                {
                    int a = first + triangles[t], b = first + triangles[t + 1], c = first + triangles[t + 2];
                    Union(a, b);
                    Union(b, c);
                    materialOf[a] = materialOf[b] = materialOf[c] = name;
                }
            }
        }
        var byPosition = new Dictionary<Vector3Int, int>();
        for (int i = 0; i < vertices.Length; i++)
        {
            Vector3Int key = Vector3Int.RoundToInt(vertices[i] * 100f);
            if (byPosition.TryGetValue(key, out int other))
                Union(i, other);
            else
                byPosition[key] = i;
        }

        var pieces = new Dictionary<int, List<int>>();
        for (int i = 0; i < vertices.Length; i++)
        {
            if (materialOf[i] == null)
                continue;
            int root = Find(i);
            if (!pieces.TryGetValue(root, out List<int> list))
                pieces[root] = list = new List<int>();
            list.Add(i);
        }

        var colors = new Dictionary<string, Color>();
        foreach (Material material in allMaterials)
        {
            if (material != null && !colors.ContainsKey(material.name))
                colors[material.name] = material.HasProperty("baseColorFactor") ? material.GetColor("baseColorFactor")
                    : material.HasProperty("_BaseColor") ? material.GetColor("_BaseColor") : Color.white;
        }

        var boxes = new List<RouteBox>();
        foreach (List<int> piece in pieces.Values)
        {
            string kind = null;
            float baseY = float.MaxValue, wallTop = float.MinValue;
            Vector2 mean = Vector2.zero;
            foreach (int i in piece)
            {
                baseY = Mathf.Min(baseY, vertices[i].y);
                if (materialOf[i] != "Bld_Roof")
                {
                    wallTop = Mathf.Max(wallTop, vertices[i].y);
                    kind ??= materialOf[i];
                }
                mean += new Vector2(vertices[i].x, vertices[i].z);
            }
            if (kind == null)
                continue; // a stray roof
            mean /= piece.Count;

            // The smallest rectangle around the footprint, at whole degrees.
            float bestArea = float.MaxValue;
            RouteBox box = default;
            for (int degrees = 0; degrees < 90; degrees++)
            {
                float a = degrees * Mathf.Deg2Rad;
                Vector2 u = new Vector2(Mathf.Cos(a), Mathf.Sin(a)), v = new Vector2(-u.y, u.x);
                float minU = float.MaxValue, maxU = float.MinValue, minV = float.MaxValue, maxV = float.MinValue;
                foreach (int i in piece)
                {
                    Vector2 p = new Vector2(vertices[i].x, vertices[i].z) - mean;
                    float pu = Vector2.Dot(p, u), pv = Vector2.Dot(p, v);
                    minU = Mathf.Min(minU, pu); maxU = Mathf.Max(maxU, pu);
                    minV = Mathf.Min(minV, pv); maxV = Mathf.Max(maxV, pv);
                }
                float lengthU = maxU - minU, lengthV = maxV - minV;
                if (lengthU * lengthV >= bestArea)
                    continue;
                bestArea = lengthU * lengthV;
                box.center = mean + u * ((minU + maxU) * 0.5f) + v * ((minV + maxV) * 0.5f);
                box.along = lengthU >= lengthV ? u : v;
                box.width = Mathf.Max(lengthU, lengthV);
                box.depth = Mathf.Min(lengthU, lengthV);
            }
            box.baseY = baseY;
            box.wallHeight = wallTop - baseY;
            box.kind = kind;
            box.color = colors.TryGetValue(kind, out Color color) ? color : Color.white;
            boxes.Add(box);
        }
        return boxes;
    }

    // Road_Asphalt's vertices run edge, edge per cross-section (the second and later sections
    // repeated for flat shading): the midpoint of each pair is the center line. Null when the
    // mesh isn't laid out like that. Ordered from the route's "00.00km_depart" marker.
    private static Vector3[] RouteCenterLine(Transform route, out float width)
    {
        width = 0f;
        Transform asphalt = FindDeep(route, "Road_Asphalt");
        MeshFilter filter = asphalt != null ? asphalt.GetComponentInChildren<MeshFilter>(true) : null;
        if (filter == null || filter.sharedMesh == null)
            return null;

        Matrix4x4 toWorld = filter.transform.localToWorldMatrix;
        var edges = new List<Vector3>();
        foreach (Vector3 vertex in filter.sharedMesh.vertices)
        {
            Vector3 world = toWorld.MultiplyPoint3x4(vertex);
            if (edges.Count == 0 || (world - edges[edges.Count - 1]).sqrMagnitude > 1e-6f)
                edges.Add(world);
        }
        if (edges.Count < 4 || edges.Count % 2 != 0)
            return null;

        var center = new Vector3[edges.Count / 2];
        float minWidth = float.MaxValue, maxWidth = 0f, sum = 0f;
        for (int i = 0; i < center.Length; i++)
        {
            Vector3 a = edges[2 * i], b = edges[2 * i + 1];
            center[i] = (a + b) * 0.5f;
            float w = new Vector2(a.x - b.x, a.z - b.z).magnitude;
            minWidth = Mathf.Min(minWidth, w);
            maxWidth = Mathf.Max(maxWidth, w);
            sum += w;
        }
        if (maxWidth - minWidth > 0.5f)
            return null;
        width = sum / center.Length;

        Transform depart = null;
        foreach (Transform child in route)
        {
            if (child.name.StartsWith("00.00km"))
                depart = child;
        }
        if (depart != null && Vector3.Distance(depart.position, center[center.Length - 1]) < Vector3.Distance(depart.position, center[0]))
            System.Array.Reverse(center);
        return center;
    }

    // The tachograph: the driving-time recorder on the bus, and its unit on the dashboard just
    // right of the steering wheel, screen turned to the driver (the Tachograph.glb model, or a
    // small black box). The bus is unrotated here: front -X, right (door side) +Z.
    public const string TachographModelPath = "Assets/Models/equipments/Tachograph.glb";

    // The bus's outside hatches (BusHatches): every luggage bay door, paired with the bay
    // behind it (by where they overlap along the bus), and the engine cover at the back - the
    // model's EngineHatch, or a placeholder panel on the lower back until the model has one.
    // Each gets a trigger box that moves with it (BusHatch, E); the engine (the model's
    // Engine_* parts, or the space behind the cover) gets EngineAccess. The bus is unrotated
    // here: front -X, back +X, the door side +Z.
    private const string EngineHatchName = "EngineHatch";
    private const string EnginePartPrefix = "Engine_";

    private static void SetupHatches(GameObject bus, List<GameObject> bayDoors, List<Bounds> bays, Bounds hull, float groundY)
    {
        Transform busTransform = bus.transform;
        var hatches = new List<Transform>();
        var labels = new List<string>();
        var bayOf = new List<int>();
        foreach (GameObject door in bayDoors)
        {
            Bounds b = CombinedRendererBounds(door, null);
            int bay = -1;
            float best = 0.2f;
            for (int i = 0; i < bays.Count; i++)
            {
                float overlap = Mathf.Min(b.max.x, bays[i].max.x) - Mathf.Max(b.min.x, bays[i].min.x);
                if (overlap > best)
                {
                    best = overlap;
                    bay = i;
                }
            }
            hatches.Add(door.transform);
            labels.Add(bay >= 0 ? "Bagaj" : "Servis");
            bayOf.Add(bay);
        }

        // The engine cover: the model's, or a dark panel over the lower back.
        Transform engineHatch = busTransform.Find(EngineHatchName);
        if (engineHatch == null)
        {
            GameObject panel = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Object.DestroyImmediate(panel.GetComponent<Collider>());
            panel.name = EngineHatchName;
            panel.transform.SetParent(busTransform, false);
            panel.transform.position = new Vector3(hull.max.x + 0.03f, groundY + 1.0f, hull.center.z);
            Vector3 lossy = busTransform.lossyScale;
            panel.transform.localScale = new Vector3(0.04f / lossy.x, 1.05f / lossy.y, 2.0f / lossy.z);
            panel.GetComponent<Renderer>().sharedMaterial = GetOrCreateLitMaterial("Bus_EngineHatch", new Color(0.18f, 0.18f, 0.2f));
            engineHatch = panel.transform;
        }
        int engineIndex = hatches.Count;
        hatches.Add(engineHatch);
        labels.Add("Motor");
        bayOf.Add(-1);

        // A trigger box on each hatch, a little proud of it, moving with it.
        for (int i = 0; i < hatches.Count; i++)
        {
            Bounds b = CombinedRendererBounds(hatches[i].gameObject, null);
            b.Expand(new Vector3(0.12f, 0.02f, 0.12f));
            GameObject trigger = new GameObject("HatchTrigger");
            trigger.transform.SetParent(hatches[i], false);
            trigger.transform.SetPositionAndRotation(b.center, busTransform.rotation);
            BoxCollider box = trigger.AddComponent<BoxCollider>();
            box.isTrigger = true;
            Vector3 lossy = trigger.transform.lossyScale;
            box.size = new Vector3(b.size.x / lossy.x, b.size.y / lossy.y, b.size.z / lossy.z);
            BusHatch hatch = trigger.AddComponent<BusHatch>();
            typeof(BusHatch).GetField("index", PrivateInstance)?.SetValue(hatch, i);
            SetPrompt(hatch, $"E - {labels[i]} kapağı");
        }

        // The engine: its parts in the model, or just behind the cover.
        Bounds engine = new Bounds();
        bool hasEngine = false;
        foreach (Transform part in busTransform)
        {
            // Not the bay's walls (Engine_Bay) - they span the whole compartment.
            if (!part.name.StartsWith(EnginePartPrefix) || part.name.StartsWith(EnginePartPrefix + "Bay")
                || part.GetComponentInChildren<Renderer>() == null)
                continue;
            Bounds b = CombinedRendererBounds(part.gameObject, null);
            if (hasEngine)
                engine.Encapsulate(b);
            else
                engine = b;
            hasEngine = true;
        }
        Bounds cover = CombinedRendererBounds(engineHatch.gameObject, null);
        if (!hasEngine)
            engine = new Bounds(cover.center - new Vector3(0.5f, 0f, 0f), new Vector3(0.9f, cover.size.y, cover.size.z));
        // Reaching out to the opening, so it's what's aimed at through it (not the body).
        engine.Encapsulate(new Vector3(cover.max.x + 0.15f, engine.center.y, engine.center.z));
        GameObject access = new GameObject("EngineAccess");
        access.transform.SetParent(busTransform, false);
        access.transform.SetPositionAndRotation(engine.center, busTransform.rotation);
        BoxCollider accessBox = access.AddComponent<BoxCollider>();
        accessBox.isTrigger = true;
        Vector3 accessScale = access.transform.lossyScale;
        accessBox.size = new Vector3(engine.size.x / accessScale.x, engine.size.y / accessScale.y, engine.size.z / accessScale.z);
        accessBox.enabled = false; // BusHatches turns it on while the cover is up
        EngineAccess engineAccess = access.AddComponent<EngineAccess>();
        SetPrompt(engineAccess, "E - Motor");

        BusHatches hatchesComponent = bus.GetComponent<BusHatches>() ?? bus.AddComponent<BusHatches>();
        var type = typeof(BusHatches);
        type.GetField("hatches", PrivateInstance)?.SetValue(hatchesComponent, hatches.ToArray());
        type.GetField("labels", PrivateInstance)?.SetValue(hatchesComponent, labels.ToArray());
        type.GetField("bayOfHatch", PrivateInstance)?.SetValue(hatchesComponent, bayOf.ToArray());
        type.GetField("engineHatch", PrivateInstance)?.SetValue(hatchesComponent, engineIndex);
        type.GetField("engineAccess", PrivateInstance)?.SetValue(hatchesComponent, accessBox);
        if (bus.GetComponent<BusEngine>() == null)
            bus.AddComponent<BusEngine>();
        Debug.Log($"[Hatches] {hatches.Count} hatches: {string.Join(", ", hatches.ConvertAll(h => h.name))}; bays {string.Join(",", bayOf)}; engine {(hasEngine ? "model" : "placeholder space")}.");
    }

    // The refreshment depot: a small compartment by the middle door - on the left climbing the
    // steps in, set into the stairwell's rear wall under the galley - with the main box the
    // crates for the counter come from (RefreshmentDepot). The model, or a placeholder cabinet.
    // Depot space: +Z out of the opening (toward the stairs, the bus's front), +X toward the
    // door side, origin at the bottom-center of the opening.
    public const string RefreshmentDepotModelPath = "Assets/Models/equipments/RefreshmentDepot.glb";
    public const string DepotCrateModelPath = "Assets/Models/equipments/DepotCrate.glb";
    private static readonly Vector3 DepotOpeningLocal = new Vector3(1.13f, 0.7f, 0.65f); // bus space
    private static readonly Vector3 DepotSize = new Vector3(0.6f, 0.8f, 0.64f); // top just under the galley floor (1.53)

    private static void SetupRefreshmentDepot(GameObject bus)
    {
        Transform busTransform = bus.transform;
        GameObject depot = new GameObject("RefreshmentDepot");
        depot.transform.SetParent(busTransform, false);
        depot.transform.SetPositionAndRotation(busTransform.TransformPoint(DepotOpeningLocal),
            Quaternion.LookRotation(busTransform.TransformDirection(Vector3.left), busTransform.up));
        Vector3 lossy = busTransform.lossyScale;
        depot.transform.localScale = new Vector3(1f / lossy.x, 1f / lossy.y, 1f / lossy.z);

        Vector3? label = new Vector3(0f, DepotSize.y - 0.07f, 0.005f);
        GameObject model = AssetDatabase.LoadAssetAtPath<GameObject>(RefreshmentDepotModelPath);
        if (model != null)
        {
            GameObject instance = (GameObject)PrefabUtility.InstantiatePrefab(model, depot.transform);
            instance.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
            foreach (Collider collider in instance.GetComponentsInChildren<Collider>(true))
                Object.DestroyImmediate(collider);
            Transform point = FindDeep(instance.transform, "Point_SignText");
            label = point != null ? depot.transform.InverseTransformPoint(point.position) : (Vector3?)null;
        }
        else
        {
            // An open-fronted cabinet with a shelf, the main box on its floor, goods above.
            Color panel = new Color(0.78f, 0.78f, 0.8f);
            float w = DepotSize.x, h = DepotSize.y, d = DepotSize.z;
            PlaceProp(Primitive(PrimitiveType.Cube, depot.transform, new Vector3(w, h, 0.02f), panel), new Vector3(0f, h * 0.5f, -d + 0.01f));
            PlaceProp(Primitive(PrimitiveType.Cube, depot.transform, new Vector3(0.02f, h, d), panel), new Vector3(-w * 0.5f + 0.01f, h * 0.5f, -d * 0.5f));
            PlaceProp(Primitive(PrimitiveType.Cube, depot.transform, new Vector3(0.02f, h, d), panel), new Vector3(w * 0.5f - 0.01f, h * 0.5f, -d * 0.5f));
            PlaceProp(Primitive(PrimitiveType.Cube, depot.transform, new Vector3(w, 0.02f, d), panel), new Vector3(0f, h - 0.01f, -d * 0.5f));
            PlaceProp(Primitive(PrimitiveType.Cube, depot.transform, new Vector3(w, 0.02f, d), panel), new Vector3(0f, 0.01f, -d * 0.5f));
            PlaceProp(Primitive(PrimitiveType.Cube, depot.transform, new Vector3(w - 0.04f, 0.015f, d - 0.04f), panel * 0.9f), new Vector3(0f, 0.47f, -d * 0.5f));
            PlaceProp(Primitive(PrimitiveType.Cube, depot.transform, new Vector3(0.42f, 0.3f, 0.4f), DrinkTypes.DisplayColor(DrinkType.Supplies)), new Vector3(0f, 0.17f, -0.3f));
            Color[] goods = { DrinkTypes.DisplayColor(DrinkType.Water), DrinkTypes.DisplayColor(DrinkType.Juice), DrinkTypes.DisplayColor(DrinkType.Cake), DrinkTypes.DisplayColor(DrinkType.Soda) };
            for (int i = 0; i < goods.Length; i++)
                PlaceProp(Primitive(PrimitiveType.Cube, depot.transform, new Vector3(0.11f, 0.14f, 0.2f), goods[i]), new Vector3(-0.2f + i * 0.13f, 0.55f, -0.35f));
        }

        if (label.HasValue)
        {
            // Reads from the stairs (a TextMesh reads from its -Z side, so it's turned round).
            GameObject textObj = new GameObject("DepotLabel");
            textObj.transform.SetParent(depot.transform, false);
            textObj.transform.SetLocalPositionAndRotation(label.Value + new Vector3(0f, 0f, 0.005f), Quaternion.Euler(0f, 180f, 0f));
            Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            TextMesh text = textObj.AddComponent<TextMesh>();
            text.font = font;
            text.text = "İKRAM DEPOSU";
            text.fontSize = 60;
            text.characterSize = 0.006f;
            text.anchor = TextAnchor.MiddleCenter;
            text.color = new Color(0.1f, 0.1f, 0.12f);
            textObj.GetComponent<MeshRenderer>().sharedMaterial = font.material;
        }

        // Aimed at to use it: the compartment's inside.
        BoxCollider volume = depot.AddComponent<BoxCollider>();
        volume.center = new Vector3(0f, DepotSize.y * 0.5f, -DepotSize.z * 0.5f);
        volume.size = DepotSize;
        RefreshmentDepot interactable = depot.AddComponent<RefreshmentDepot>();
        SetPrompt(interactable, "İkram deposu");
    }

    private static void SetupTachograph(GameObject bus, Transform steeringWheel)
    {
        Tachograph tachograph = bus.GetComponent<Tachograph>() ?? bus.AddComponent<Tachograph>();
        // The refreshments on board, restocked from the rest stop's market.
        if (bus.GetComponent<RefreshmentStock>() == null)
            bus.AddComponent<RefreshmentStock>();
        // Tire wear and blowouts, the roadside service's van and mechanic.
        TireSystem tires = bus.GetComponent<TireSystem>() ?? bus.AddComponent<TireSystem>();
        typeof(TireSystem).GetField("serviceVanModel", PrivateInstance)?.SetValue(tires, AssetDatabase.LoadAssetAtPath<GameObject>(ServiceVanModelPath));
        typeof(TireSystem).GetField("mechanicModel", PrivateInstance)?.SetValue(tires, AssetDatabase.LoadAssetAtPath<GameObject>(TireMechanicModelPath));
        if (steeringWheel == null)
            return;

        // On top of the dashboard piece nearest a spot 0.7 m right of the wheel (the center
        // console, clear of the wheel's rim), worked out from the dashboard's collider boxes.
        Transform busTransform = bus.transform;
        Vector3 wheelLocal = busTransform.InverseTransformPoint(steeringWheel.position);
        Vector3 target = wheelLocal + new Vector3(0f, 0f, 0.7f);
        Vector3 spotLocal = target;
        float best = float.MaxValue;
        var dashboard = new List<Bounds>();
        foreach (BoxCollider box in busTransform.GetComponentsInChildren<BoxCollider>(true))
        {
            if (box.name != "Int_Dashboard")
                continue;
            Bounds local = new Bounds(busTransform.InverseTransformPoint(box.transform.TransformPoint(box.center)), Vector3.zero);
            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = box.center + Vector3.Scale(box.size * 0.5f, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                local.Encapsulate(busTransform.InverseTransformPoint(box.transform.TransformPoint(corner)));
            }
            dashboard.Add(local);
        }
        foreach (Bounds local in dashboard)
        {
            if (local.max.y < wheelLocal.y - 0.45f || local.max.y > wheelLocal.y + 0.1f)
                continue; // under the floor line of sight, or above the wheel
            Vector3 onTop = new Vector3(
                Mathf.Clamp(target.x, local.min.x + 0.12f, local.max.x - 0.12f),
                local.max.y,
                Mathf.Clamp(target.z, local.min.z + 0.12f, local.max.z - 0.12f));
            float distance = new Vector2(onTop.x - target.x, onTop.z - target.z).magnitude;
            if (distance < best)
            {
                best = distance;
                spotLocal = onTop;
            }
        }
        // Pieces overlap: it sits on the highest one under it.
        foreach (Bounds local in dashboard)
        {
            if (spotLocal.x >= local.min.x && spotLocal.x <= local.max.x && spotLocal.z >= local.min.z && spotLocal.z <= local.max.z
                && local.max.y <= wheelLocal.y + 0.1f)
                spotLocal.y = Mathf.Max(spotLocal.y, local.max.y);
        }
        Vector3 spot = busTransform.TransformPoint(spotLocal);
        Transform eye = busTransform.Find("Point_DriverEye");
        Vector3 toDriver = (eye != null ? eye.position : steeringWheel.position + busTransform.right) - spot;
        toDriver.y = 0f;

        GameObject unit = new GameObject("Tachograph");
        unit.transform.SetParent(busTransform, false);
        unit.transform.SetPositionAndRotation(spot, Quaternion.LookRotation(toDriver, Vector3.up)); // +Z at the driver
        Vector3 lossy = busTransform.lossyScale;
        unit.transform.localScale = new Vector3(1f / lossy.x, 1f / lossy.y, 1f / lossy.z);

        // The screen text: at the model's Point_Display, or on the box's face. A TextMesh reads
        // from its -Z side, so it's turned round to face the driver.
        Vector3 screen = new Vector3(0f, 0.035f, 0.071f);
        GameObject model = AssetDatabase.LoadAssetAtPath<GameObject>(TachographModelPath);
        if (model != null)
        {
            GameObject instance = (GameObject)PrefabUtility.InstantiatePrefab(model, unit.transform);
            instance.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
            foreach (Collider collider in instance.GetComponentsInChildren<Collider>(true))
                Object.DestroyImmediate(collider);
            Transform point = FindDeep(instance.transform, "Point_Display");
            if (point != null)
                screen = unit.transform.InverseTransformPoint(point.position);
        }
        else
        {
            GameObject box = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Object.DestroyImmediate(box.GetComponent<Collider>());
            box.name = "Unit";
            box.transform.SetParent(unit.transform, false);
            box.transform.localPosition = new Vector3(0f, 0.035f, 0f);
            box.transform.localScale = new Vector3(0.2f, 0.07f, 0.14f);
            box.GetComponent<Renderer>().sharedMaterial = GetOrCreateLitMaterial("Tachograph_Body", new Color(0.05f, 0.05f, 0.06f));
        }

        GameObject textObj = new GameObject("Display");
        textObj.transform.SetParent(unit.transform, false);
        textObj.transform.SetLocalPositionAndRotation(screen + new Vector3(0f, 0f, 0.002f), Quaternion.Euler(0f, 180f, 0f));
        Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        TextMesh text = textObj.AddComponent<TextMesh>();
        text.font = font;
        text.fontSize = 60;
        text.characterSize = 0.0014f;
        text.anchor = TextAnchor.MiddleCenter;
        text.alignment = TextAlignment.Center;
        text.color = new Color(0.55f, 1f, 0.55f);
        text.text = "TAKOGRAF";
        textObj.GetComponent<MeshRenderer>().sharedMaterial = font.material;
        typeof(Tachograph).GetField("display", PrivateInstance)?.SetValue(tachograph, text);
    }

    private static Transform FindDeep(Transform root, string name)
    {
        if (root.name == name)
            return root;
        foreach (Transform child in root)
        {
            Transform found = FindDeep(child, name);
            if (found != null)
                return found;
        }
        return null;
    }

    // Seats, model-shaped colliders and the refreshment stands, all measured from the model.
    // The bus is unrotated here, so world axes are its axes: length along X (front at -X),
    // width along Z. Returns the passenger boarding point just outside the passenger door.
    private static Transform SetupBusInterior(GameObject bus, Bounds hullBounds, float wheelCenterHeight)
    {
        Transform busTransform = bus.transform;

        float groundY = float.MaxValue;
        foreach (string wheelName in AllWheelNames)
        {
            Transform wheelNode = busTransform.Find(wheelName);
            if (wheelNode != null)
                groundY = Mathf.Min(groundY, CombinedRendererBounds(wheelNode.gameObject, null).min.y);
        }
        if (groundY == float.MaxValue)
            groundY = busTransform.position.y;

        // The floor mesh holds the deck, the driver's area and every step of the stairs.
        Transform floor = busTransform.Find(BusFloorName);
        List<Bounds> floorFaces = floor != null ? UpwardFaces(floor) : new List<Bounds>();
        float floorY = floor != null
            ? CombinedRendererBounds(floor.gameObject, null).max.y
            : hullBounds.min.y + 1.3f;

        // Seats, numbered as in the model. The aisle is the gap between the two sides' blocks
        // (a bench across the back spans it).
        float centerZ = hullBounds.center.z;
        List<SeatBlock> seatBlocks = FindSeatBlocks(busTransform);
        var seatBlockBounds = new List<Bounds>();
        float leftInner = float.MinValue;  // aisle edge of the -Z side seats
        float rightInner = float.MaxValue; // aisle edge of the +Z side seats
        float seatingFront = float.MaxValue;
        foreach (SeatBlock block in seatBlocks)
        {
            Bounds b = block.bounds;
            seatBlockBounds.Add(b);
            seatingFront = Mathf.Min(seatingFront, b.min.x);
            if (b.size.z > hullBounds.size.z * 0.6f)
                continue;
            if (b.center.z < centerZ)
                leftInner = Mathf.Max(leftInner, b.max.z);
            else
                rightInner = Mathf.Min(rightInner, b.min.z);
        }
        if (leftInner == float.MinValue || rightInner == float.MaxValue || rightInner - leftInner < 0.2f)
        {
            leftInner = centerZ - 0.25f;
            rightInner = centerZ + 0.25f;
        }
        if (seatingFront == float.MaxValue)
            seatingFront = hullBounds.min.x + 2f;
        float aisleZ = (leftInner + rightInner) * 0.5f;
        float aisleHalfWidth = Mathf.Max(0.05f, (rightInner - leftInner) * 0.5f - 0.1f);

        // One seat point per number, on the cushion (ahead of the backrest), numbered from the
        // bus's left to its right within a block - "Seat_02-03": 2 on the aisle, 3 at the window.
        GameObject seatsRoot = new GameObject("PassengerSeats");
        seatsRoot.transform.SetParent(busTransform, false);
        var seatsByNumber = new SortedDictionary<int, Transform>();
        Quaternion facingFront = Quaternion.LookRotation(Vector3.left, Vector3.up);
        foreach (SeatBlock block in seatBlocks)
        {
            Bounds b = block.bounds;
            float hipY = SeatCushionTop(block.part, b) + 0.04f;
            float x = b.min.x + b.size.x * 0.32f;
            for (int i = 0; i < block.count; i++)
            {
                int number = block.first + i;
                GameObject seat = new GameObject($"Seat_{number}");
                seat.transform.SetParent(seatsRoot.transform, false);
                seat.transform.SetPositionAndRotation(
                    new Vector3(x, hipY, b.min.z + b.size.z * (i + 0.5f) / block.count), facingFront);
                seatsByNumber[number] = seat.transform;
            }
        }
        var seats = new List<Transform>(seatsByNumber.Values);
        int expectedNumber = 1;
        foreach (int number in seatsByNumber.Keys)
        {
            if (number != expectedNumber++)
            {
                Debug.LogWarning("[BusInterior] The model's seat numbers don't run 1..N without gaps - tickets and labels number the seats in order instead.");
                break;
            }
        }

        // Doors: the model's "Door_*" leaves. Passengers use the middle one; the front one is
        // the crew's (the driver gets out there).
        var doorLeaves = new List<Transform>();
        foreach (Transform part in busTransform)
        {
            if (part.name.StartsWith(DoorLeafPrefix) && part.GetComponentInChildren<MeshRenderer>() != null)
                doorLeaves.Add(part);
        }
        if (doorLeaves.Count == 0)
            Debug.LogWarning($"[BusInterior] No '{DoorLeafPrefix}*' door parts in the model - the bus has no way in.");
        Transform passengerDoor = busTransform.Find(PassengerDoorName);
        if (passengerDoor == null && doorLeaves.Count > 0)
            passengerDoor = doorLeaves[doorLeaves.Count - 1];
        Bounds doorBounds = passengerDoor != null
            ? CombinedRendererBounds(passengerDoor.gameObject, null)
            : new Bounds(new Vector3(hullBounds.center.x, floorY, hullBounds.max.z), new Vector3(0.9f, 2f, 0.1f));
        float doorSide = doorBounds.center.z < centerZ ? -1f : 1f;
        float hullFaceZ = doorSide < 0f ? hullBounds.min.z : hullBounds.max.z;
        float doorX = doorBounds.center.x;

        // Its stairs: the floor faces below the deck within the doorway.
        float stairsFootY = floorY;
        float stairsInnerZ = hullFaceZ;
        foreach (Bounds face in FacesInDoorway(floorFaces, doorBounds, aisleZ, floorY - 0.05f))
        {
            stairsFootY = Mathf.Min(stairsFootY, face.max.y);
            stairsInnerZ = doorSide > 0f ? Mathf.Min(stairsInnerZ, face.min.z) : Mathf.Max(stairsInnerZ, face.max.z);
        }

        // Luggage bays (a Blender empty's box spans -1..1 on each axis).
        var bays = new List<Bounds>();
        foreach (string bayName in LuggageBayNames)
        {
            Transform marker = busTransform.Find(bayName);
            if (marker == null)
            {
                Debug.LogWarning($"[BusInterior] No '{bayName}' in the model - that luggage bay is left out.");
                continue;
            }
            Bounds bay = new Bounds(marker.TransformPoint(new Vector3(-1f, -1f, -1f)), Vector3.zero);
            for (int corner = 1; corner < 8; corner++)
                bay.Encapsulate(marker.TransformPoint(new Vector3((corner & 1) != 0 ? 1f : -1f, (corner & 2) != 0 ? 1f : -1f, (corner & 4) != 0 ? 1f : -1f)));
            bays.Add(bay);
        }

        var doorPanels = new List<GameObject>();
        Collider driverSeatCollider = BuildBusColliders(busTransform, hullBounds, groundY, wheelCenterHeight,
            seatBlockBounds, floorFaces, doorLeaves, bays, aisleZ, doorPanels);
        for (int i = 0; i < bays.Count; i++)
            CreateLuggageBay(busTransform, i, bays[i]);
        typeof(Vehicle).GetField("driverSeatCollider", PrivateInstance)?.SetValue(bus.GetComponent<Vehicle>(), driverSeatCollider);

        // The steering wheel: turned with the front wheels, and aimed at (like the driver
        // seat) to take the wheel from inside the bus.
        Transform steeringWheel = busTransform.Find(SteeringWheelName);
        if (steeringWheel != null)
        {
            typeof(Vehicle).GetField("steeringWheel", PrivateInstance)?.SetValue(bus.GetComponent<Vehicle>(), steeringWheel);
            if (driverSeatCollider != null)
            {
                Bounds wheelBounds = CombinedRendererBounds(steeringWheel.gameObject, null);
                Vector3 pad = Vector3.one * 0.03f;
                BoxCollider wheelBox = AddWorldBox(driverSeatCollider.transform.parent, SteeringWheelName, wheelBounds.min - pad, wheelBounds.max + pad);
                typeof(Vehicle).GetField("steeringWheelCollider", PrivateInstance)?.SetValue(bus.GetComponent<Vehicle>(), wheelBox);
            }
        }
        SetupTachograph(bus, steeringWheel);
        SetupRefreshmentDepot(bus);

        Transform rideCenter = CreateBusPoint(busTransform, "RideCenter",
            new Vector3(hullBounds.center.x, floorY, aisleZ));

        // Where the player counts as "inside" (and rides along): the whole hull, from just
        // above the ground (the bottom of the door stairs) to the roof.
        Bounds cabinWorld = new Bounds();
        cabinWorld.SetMinMax(new Vector3(hullBounds.min.x, groundY + 0.15f, hullBounds.min.z), hullBounds.max);

        BusInterior interior = bus.AddComponent<BusInterior>();
        var interiorType = typeof(BusInterior);
        interiorType.GetField("seats", PrivateInstance)?.SetValue(interior, seats.ToArray());
        interiorType.GetField("cabinVolume", PrivateInstance)?.SetValue(interior, LocalBounds(busTransform, cabinWorld.min, cabinWorld.max));
        interiorType.GetField("rideCenter", PrivateInstance)?.SetValue(interior, rideCenter);

        // Boarding walk through the passenger door: outside -> foot of the stairs -> top of
        // the stairs -> aisle.
        Vector3 doorOutside = new Vector3(doorX, groundY, hullFaceZ + doorSide * 1.2f);
        Vector3[] doorToAisle =
        {
            busTransform.InverseTransformPoint(new Vector3(doorX, stairsFootY, hullFaceZ)),
            busTransform.InverseTransformPoint(new Vector3(doorX, floorY, stairsInnerZ - doorSide * 0.1f)),
            busTransform.InverseTransformPoint(new Vector3(doorX, floorY, aisleZ)),
        };
        Vector3 footprintMin = busTransform.InverseTransformPoint(hullBounds.min);
        Vector3 footprintMax = busTransform.InverseTransformPoint(hullBounds.max);
        interiorType.GetField("doorOutside", PrivateInstance)?.SetValue(interior, busTransform.InverseTransformPoint(doorOutside));

        // The front door on the body's side at ground level: what gets lined up with a stop's
        // Point_BusDoor. Measured from the model (5.7 m ahead of the center, 1.3 m right);
        // those numbers if the model has no front door.
        Transform frontDoor = busTransform.Find(FrontDoorName);
        Vector3 frontDoorLocal = new Vector3(-5.7f, groundY, 1.3f);
        if (frontDoor != null)
        {
            Bounds frontBounds = CombinedRendererBounds(frontDoor.gameObject, null);
            float frontSide = frontBounds.center.z < centerZ ? hullBounds.min.z : hullBounds.max.z;
            frontDoorLocal = busTransform.InverseTransformPoint(new Vector3(frontBounds.center.x, groundY, frontSide));
        }
        interiorType.GetField("frontDoorOutside", PrivateInstance)?.SetValue(interior, frontDoorLocal);
        Debug.Log($"[BusInterior] Front door {-frontDoorLocal.x:0.00} m ahead of the center, {frontDoorLocal.z:0.00} m to the right.");
        interiorType.GetField("doorToAisle", PrivateInstance)?.SetValue(interior, doorToAisle);
        interiorType.GetField("aisleZ", PrivateInstance)?.SetValue(interior, busTransform.InverseTransformPoint(new Vector3(0f, 0f, aisleZ)).z);
        interiorType.GetField("footprint", PrivateInstance)?.SetValue(interior, Rect.MinMaxRect(
            Mathf.Min(footprintMin.x, footprintMax.x), Mathf.Min(footprintMin.z, footprintMax.z),
            Mathf.Max(footprintMin.x, footprintMax.x), Mathf.Max(footprintMin.z, footprintMax.z)));
        interiorType.GetField("doorPanels", PrivateInstance)?.SetValue(interior, doorPanels.ToArray());
        var bayDoors = new List<GameObject>();
        foreach (Transform part in busTransform)
        {
            if (part.name.StartsWith(BayDoorPrefix) && part.GetComponentInChildren<MeshRenderer>() != null)
                bayDoors.Add(part.gameObject);
        }
        // The bay doors no longer open with the passenger doors (F): each is its own hatch,
        // opened from beside it (E) - with the engine cover (BusHatches).
        interiorType.GetField("bayDoors", PrivateInstance)?.SetValue(interior, new GameObject[0]);
        SetupHatches(bus, bayDoors, bays, hullBounds, groundY);

        // Refreshments on the galley counter; without one, stands at the front of the aisle.
        Transform galley = busTransform.Find(GalleyName);
        if (galley != null)
        {
            BuildGalleyDispensers(busTransform, galley, floorY, aisleZ);
        }
        else
        {
            float standX = seatingFront - 0.3f;
            CreateStand(busTransform, "TeaDispenser", DrinkType.Tea, new Vector3(standX, floorY, aisleZ - aisleHalfWidth - 0.3f), "E - Çay al");
            CreateStand(busTransform, "WaterDispenser", DrinkType.Water, new Vector3(standX, floorY, aisleZ + aisleHalfWidth + 0.3f), "E - Su al");
            CreateStand(busTransform, "CologneDispenser", DrinkType.Cologne, new Vector3(standX - 0.5f, floorY, aisleZ - aisleHalfWidth - 0.3f), "E - Kolonya al");
            CreateStand(busTransform, "CakeDispenser", DrinkType.Cake, new Vector3(standX - 0.5f, floorY, aisleZ + aisleHalfWidth + 0.3f), "E - Kek al");
            CreateStand(busTransform, "JuiceDispenser", DrinkType.Juice, new Vector3(standX - 1f, floorY, aisleZ - aisleHalfWidth - 0.3f), "E - Meyve suyu al");
            CreateStand(busTransform, "SodaDispenser", DrinkType.Soda, new Vector3(standX - 1f, floorY, aisleZ + aisleHalfWidth + 0.3f), "E - Soda al");
        }

        Debug.Log($"[BusInterior] {seats.Count} seats in {seatBlocks.Count} blocks, aisle z={aisleZ:0.00} (±{aisleHalfWidth:0.00}), floor y={floorY:0.00}, " +
                  $"{doorLeaves.Count} doors, {bays.Count} luggage bays, passenger door on {(doorSide < 0f ? "-Z" : "+Z")} side at x={doorX:0.00} (stairs from y={stairsFootY:0.00}), galley {(galley != null ? "found" : "missing")}.");

        // Passengers queue outside the door; NpcFollower seats them once the bus stands still.
        return CreateBusPoint(busTransform, "PassengerBoardingPoint",
            new Vector3(doorX, groundY, hullFaceZ + doorSide * 1.5f));
    }

    // A stowing grid filling a luggage bay (whole cells, centered), on the bay floor. Its
    // BusCompartmentData asset is written next to the bag data.
    private static void CreateLuggageBay(Transform bus, int index, Bounds bay)
    {
        char letter = (char)('A' + index);
        Vector3Int grid = new Vector3Int(
            Mathf.Max(1, Mathf.FloorToInt(bay.size.x / BayCellSize)),
            Mathf.Max(1, Mathf.FloorToInt(bay.size.z / BayCellSize)),
            Mathf.Max(1, Mathf.FloorToInt(bay.size.y / BayCellSize)));
        BusCompartmentData data = BaggageSceneSetup.CreateCompartmentData($"BusCompartment_Bay{letter}", "Bus_Big", grid, BayCellSize);

        GameObject bayObj = new GameObject($"LuggageBay_{letter}");
        bayObj.transform.SetParent(bus, false);
        Vector3 used = new Vector3(grid.x, 0f, grid.y) * BayCellSize;
        bayObj.transform.SetPositionAndRotation(
            new Vector3(bay.center.x - used.x * 0.5f, bay.min.y, bay.center.z - used.z * 0.5f), bus.rotation);

        BaggageCompartment compartment = bayObj.AddComponent<BaggageCompartment>();
        typeof(BaggageCompartment).GetField("compartmentData", PrivateInstance)?.SetValue(compartment, data);
        typeof(BaggageCompartment).GetField("index", PrivateInstance)?.SetValue(compartment, index);
    }

    // A passenger seat part, named after the seat numbers it holds: "Seat_07" (one seat),
    // "Seat_02-03" (a double), "Seat_28-32_RearBench" (five across).
    private struct SeatBlock
    {
        public Transform part;
        public Bounds bounds;
        public int first;
        public int count;
    }

    private static readonly System.Text.RegularExpressions.Regex SeatBlockName =
        new System.Text.RegularExpressions.Regex(@"^Seat_(\d+)(?:-(\d+))?");

    private static List<SeatBlock> FindSeatBlocks(Transform bus)
    {
        var blocks = new List<SeatBlock>();
        foreach (Transform part in bus)
        {
            var match = SeatBlockName.Match(part.name);
            if (!match.Success || part.GetComponentInChildren<MeshRenderer>() == null)
                continue;
            int first = int.Parse(match.Groups[1].Value);
            int last = match.Groups[2].Success ? int.Parse(match.Groups[2].Value) : first;
            blocks.Add(new SeatBlock
            {
                part = part,
                bounds = CombinedRendererBounds(part.gameObject, null),
                first = first,
                count = Mathf.Max(1, last - first + 1),
            });
        }
        return blocks;
    }

    // Height of a seat's cushion: the highest upward face in the front half of the seat,
    // below the backrest's top.
    private static float SeatCushionTop(Transform part, Bounds bounds)
    {
        float best = float.MinValue;
        foreach (Bounds face in UpwardFaces(part))
        {
            if (face.center.x < bounds.min.x + bounds.size.x * 0.55f && face.max.y < bounds.min.y + 0.9f)
                best = Mathf.Max(best, face.max.y);
        }
        return best > bounds.min.y + 0.25f ? best : bounds.min.y + bounds.size.y * 0.43f;
    }

    // World bounds of each upward-facing triangle of a part (floor, stair treads, counter
    // tops), one per distinct rectangle - both triangles of a quad give the same one.
    private static List<Bounds> UpwardFaces(Transform part)
    {
        var faces = new List<Bounds>();
        var seen = new HashSet<(Vector3Int, Vector3Int)>();
        foreach (MeshFilter filter in part.GetComponentsInChildren<MeshFilter>())
        {
            Mesh mesh = filter.sharedMesh;
            if (mesh == null)
                continue;
            Vector3[] vertices = mesh.vertices;
            Vector3[] normals = mesh.normals;
            int[] triangles = mesh.triangles;
            bool hasNormals = normals.Length == vertices.Length;
            Matrix4x4 toWorld = filter.transform.localToWorldMatrix;
            for (int t = 0; t + 2 < triangles.Length; t += 3)
            {
                Vector3 a = toWorld.MultiplyPoint3x4(vertices[triangles[t]]);
                Vector3 b = toWorld.MultiplyPoint3x4(vertices[triangles[t + 1]]);
                Vector3 c = toWorld.MultiplyPoint3x4(vertices[triangles[t + 2]]);
                Vector3 normal = Vector3.Cross(b - a, c - a);
                if (normal.sqrMagnitude < 1e-10f)
                    continue;
                normal.Normalize();
                // Which way the face points comes from the mesh's own normals (winding flips
                // with the import's axis conversion).
                if (hasNormals)
                {
                    Vector3 meshNormal = toWorld.MultiplyVector(normals[triangles[t]] + normals[triangles[t + 1]] + normals[triangles[t + 2]]);
                    if (Vector3.Dot(meshNormal, normal) < 0f)
                        normal = -normal;
                }
                else
                {
                    normal.y = Mathf.Abs(normal.y);
                }
                if (normal.y < 0.9f)
                    continue;

                Bounds face = new Bounds(a, Vector3.zero);
                face.Encapsulate(b);
                face.Encapsulate(c);
                if (seen.Add((Vector3Int.RoundToInt(face.min * 100f), Vector3Int.RoundToInt(face.max * 100f))))
                    faces.Add(face);
            }
        }
        return faces;
    }

    // World bounds of each separate piece of a part's mesh (triangles joined by shared corners).
    private static List<Bounds> MeshPieces(Transform part)
    {
        var pieces = new List<Bounds>();
        foreach (MeshFilter filter in part.GetComponentsInChildren<MeshFilter>())
        {
            Mesh mesh = filter.sharedMesh;
            if (mesh == null)
                continue;
            Vector3[] vertices = mesh.vertices;
            int[] triangles = mesh.triangles;
            Matrix4x4 toWorld = filter.transform.localToWorldMatrix;

            var world = new Vector3[vertices.Length];
            var root = new int[vertices.Length];
            var byPosition = new Dictionary<Vector3Int, int>();
            for (int i = 0; i < vertices.Length; i++)
            {
                world[i] = toWorld.MultiplyPoint3x4(vertices[i]);
                root[i] = i;
                Vector3Int key = Vector3Int.RoundToInt(world[i] * 1000f);
                if (byPosition.TryGetValue(key, out int samePosition))
                    Union(root, i, samePosition);
                else
                    byPosition[key] = i;
            }
            for (int t = 0; t + 2 < triangles.Length; t += 3)
            {
                Union(root, triangles[t], triangles[t + 1]);
                Union(root, triangles[t], triangles[t + 2]);
            }

            var boundsByPiece = new Dictionary<int, Bounds>();
            foreach (int index in triangles)
            {
                int piece = FindRoot(root, index);
                if (boundsByPiece.TryGetValue(piece, out Bounds bounds))
                {
                    bounds.Encapsulate(world[index]);
                    boundsByPiece[piece] = bounds;
                }
                else
                {
                    boundsByPiece[piece] = new Bounds(world[index], Vector3.zero);
                }
            }
            pieces.AddRange(boundsByPiece.Values);
        }
        return pieces;
    }

    private static int FindRoot(int[] root, int i)
    {
        while (root[i] != i)
        {
            root[i] = root[root[i]];
            i = root[i];
        }
        return i;
    }

    private static void Union(int[] root, int a, int b)
    {
        a = FindRoot(root, a);
        b = FindRoot(root, b);
        if (a != b)
            root[a] = b;
    }

    // Floor faces lower than belowY within a doorway's width, on its side of the aisle: the
    // door's stairs.
    private static IEnumerable<Bounds> FacesInDoorway(List<Bounds> floorFaces, Bounds door, float aisleZ, float belowY)
    {
        float side = Mathf.Sign(door.center.z - aisleZ);
        foreach (Bounds face in floorFaces)
        {
            float overlap = Mathf.Min(face.max.x, door.max.x) - Mathf.Max(face.min.x, door.min.x);
            if (face.max.y < belowY && overlap > Mathf.Min(face.size.x, door.size.x) * 0.5f && (face.center.z - aisleZ) * side > 0f)
                yield return face;
        }
    }

    // Colliders shaped after the model, so the bus can be walked into: a shell of walls (open
    // at the doors, and below the deck where the luggage bays are), roof, a slab under every floor and step surface of the model (the steps
    // are at most ~26cm, which the CharacterController climbs as they are), a bottom plate so
    // nobody falls through to the road, and boxes for the seats, the driver's area and the
    // partitions. All children of the bus Rigidbody, so they collide with the world as one
    // body. The door leaves get their own collider and go into doorPanels. Returns the driver
    // seat's collider.
    private const float WallThickness = 0.1f;

    private static Collider BuildBusColliders(Transform bus, Bounds hull, float groundY, float wallBottom,
        List<Bounds> seatBlocks, List<Bounds> floorFaces, List<Transform> doorLeaves, List<Bounds> bays, float aisleZ, List<GameObject> doorPanels)
    {
        GameObject root = new GameObject("Colliders");
        root.transform.SetParent(bus, false);
        Transform parent = root.transform;
        float top = hull.max.y;

        // Door openings, along each side.
        var doorBounds = new List<Bounds>();
        var leftOpenings = new List<Vector2>();
        var rightOpenings = new List<Vector2>();
        foreach (Transform leaf in doorLeaves)
        {
            Bounds b = CombinedRendererBounds(leaf.gameObject, null);
            doorBounds.Add(b);
            (b.center.z < hull.center.z ? leftOpenings : rightOpenings).Add(new Vector2(b.min.x - 0.05f, b.max.x + 0.05f));
        }

        // Shell.
        AddWorldBox(parent, "Roof", new Vector3(hull.min.x, top - 0.15f, hull.min.z), hull.max);
        AddWorldBox(parent, "FrontWall", new Vector3(hull.min.x, wallBottom, hull.min.z), new Vector3(hull.min.x + WallThickness, top, hull.max.z));
        AddWorldBox(parent, "RearWall", new Vector3(hull.max.x - WallThickness, wallBottom, hull.min.z), new Vector3(hull.max.x, top, hull.max.z));
        // Side walls in two bands: below the deck they're also open at the luggage bays (both
        // sides), above it only at the doors.
        float bayTop = wallBottom;
        var bayOpenings = new List<Vector2>();
        foreach (Bounds bay in bays)
        {
            bayOpenings.Add(new Vector2(bay.min.x, bay.max.x));
            bayTop = Mathf.Max(bayTop, bay.max.y);
        }
        var leftLow = new List<Vector2>(leftOpenings);
        leftLow.AddRange(bayOpenings);
        var rightLow = new List<Vector2>(rightOpenings);
        rightLow.AddRange(bayOpenings);
        Vector2 hullSpan = new Vector2(hull.min.x, hull.max.x);
        if (bayTop > wallBottom)
        {
            foreach (Vector2 span in SubtractSpans(hullSpan, leftLow))
                AddWorldBox(parent, "LeftWall", new Vector3(span.x, wallBottom, hull.min.z), new Vector3(span.y, bayTop, hull.min.z + WallThickness));
            foreach (Vector2 span in SubtractSpans(hullSpan, rightLow))
                AddWorldBox(parent, "RightWall", new Vector3(span.x, wallBottom, hull.max.z - WallThickness), new Vector3(span.y, bayTop, hull.max.z));
        }
        foreach (Vector2 span in SubtractSpans(hullSpan, leftOpenings))
            AddWorldBox(parent, "LeftWall", new Vector3(span.x, bayTop, hull.min.z), new Vector3(span.y, top, hull.min.z + WallThickness));
        foreach (Vector2 span in SubtractSpans(hullSpan, rightOpenings))
            AddWorldBox(parent, "RightWall", new Vector3(span.x, bayTop, hull.max.z - WallThickness), new Vector3(span.y, top, hull.max.z));

        // Each door leaf blocks its opening while shut; BusInterior slides it open.
        for (int i = 0; i < doorLeaves.Count; i++)
        {
            Bounds b = doorBounds[i];
            bool left = b.center.z < hull.center.z;
            Vector3 min = new Vector3(b.min.x - 0.05f, groundY + 0.35f, left ? hull.min.z : hull.max.z - 0.06f);
            Vector3 max = new Vector3(b.max.x + 0.05f, top - 0.15f, left ? hull.min.z + 0.06f : hull.max.z);
            AddDoorCollider(doorLeaves[i], min, max);
            doorPanels.Add(doorLeaves[i].gameObject);
        }

        // Floors and steps: a slab under each upward face of the floor mesh.
        foreach (Bounds face in floorFaces)
        {
            if (face.size.x < 0.05f || face.size.z < 0.05f)
                continue;
            AddWorldBox(parent, "Floor", new Vector3(face.min.x, face.max.y - 0.12f, face.min.z), face.max);
        }

        // Bottom plate at wheel-center height, open under the lowest steps of each doorway so
        // they can be reached from the ground.
        var stairwells = new List<Rect>();
        foreach (Bounds door in doorBounds)
        {
            float outerZ = door.center.z < hull.center.z ? hull.min.z : hull.max.z;
            float innerZ = outerZ;
            foreach (Bounds face in FacesInDoorway(floorFaces, door, aisleZ, wallBottom + 0.25f))
                innerZ = outerZ > hull.center.z ? Mathf.Min(innerZ, face.min.z) : Mathf.Max(innerZ, face.max.z);
            if (!Mathf.Approximately(innerZ, outerZ))
                stairwells.Add(Rect.MinMaxRect(door.min.x, Mathf.Min(innerZ, outerZ), door.max.x, Mathf.Max(innerZ, outerZ)));
        }
        Rect footprint = Rect.MinMaxRect(hull.min.x, hull.min.z, hull.max.x, hull.max.z);
        foreach (Rect piece in SubtractRects(footprint, stairwells))
            AddWorldBox(parent, "BottomPlate", new Vector3(piece.xMin, wallBottom, piece.yMin), new Vector3(piece.xMax, wallBottom + 0.1f, piece.yMax));

        foreach (Bounds block in seatBlocks)
            AddWorldBox(parent, "Seats", block.min, block.max);

        Collider driverSeatCollider = null;
        foreach (string name in SolidParts)
        {
            Transform part = bus.Find(name);
            if (part == null)
                continue;
            Bounds b = CombinedRendererBounds(part.gameObject, null);
            BoxCollider box = AddWorldBox(parent, name, b.min, b.max);
            if (name == DriverSeatName)
                driverSeatCollider = box;
        }
        foreach (string name in SolidPieceParts)
        {
            Transform part = bus.Find(name);
            if (part == null)
                continue;
            foreach (Bounds piece in MeshPieces(part))
            {
                // Flat panels get some thickness.
                Vector3 pad = Vector3.Max(Vector3.zero, Vector3.one * 0.04f - piece.size) * 0.5f;
                AddWorldBox(parent, name, piece.min - pad, piece.max + pad);
            }
        }

        return driverSeatCollider;
    }

    // A collider over a door's opening, on the leaf so it moves with it (axis-aligned with the
    // bus, whatever the leaf's own rotation).
    private static void AddDoorCollider(Transform leaf, Vector3 worldMin, Vector3 worldMax)
    {
        GameObject colliderObj = new GameObject("DoorCollider");
        colliderObj.transform.SetParent(leaf, false);
        colliderObj.transform.SetPositionAndRotation((worldMin + worldMax) * 0.5f, leaf.root.rotation);
        BoxCollider box = colliderObj.AddComponent<BoxCollider>();
        Vector3 lossy = colliderObj.transform.lossyScale;
        Vector3 size = worldMax - worldMin;
        box.size = new Vector3(Mathf.Abs(size.x / lossy.x), Mathf.Abs(size.y / lossy.y), Mathf.Abs(size.z / lossy.z));
    }

    // Axis-aligned box given in world space (the bus is unrotated at build time); the size is
    // divided by the bus scale since BoxCollider sizes are local.
    private static BoxCollider AddWorldBox(Transform parent, string name, Vector3 worldMin, Vector3 worldMax)
    {
        GameObject obj = new GameObject(name);
        obj.transform.SetParent(parent, false);
        obj.transform.position = (worldMin + worldMax) * 0.5f;
        BoxCollider box = obj.AddComponent<BoxCollider>();
        Vector3 lossy = obj.transform.lossyScale;
        Vector3 size = worldMax - worldMin;
        box.size = new Vector3(Mathf.Abs(size.x) / lossy.x, Mathf.Abs(size.y) / lossy.y, Mathf.Abs(size.z) / lossy.z);
        return box;
    }

    // 1D: a span minus some openings.
    private static List<Vector2> SubtractSpans(Vector2 span, List<Vector2> holes)
    {
        var result = new List<Vector2> { span };
        foreach (Vector2 hole in holes)
        {
            var next = new List<Vector2>();
            foreach (Vector2 piece in result)
            {
                if (hole.y <= piece.x || hole.x >= piece.y)
                {
                    next.Add(piece);
                    continue;
                }
                if (hole.x > piece.x)
                    next.Add(new Vector2(piece.x, hole.x));
                if (hole.y < piece.y)
                    next.Add(new Vector2(hole.y, piece.y));
            }
            result = next;
        }
        return result;
    }

    // 2D (floor plan): a rectangle minus some holes, as a set of non-overlapping rectangles.
    private static List<Rect> SubtractRects(Rect area, List<Rect> holes)
    {
        var result = new List<Rect> { area };
        foreach (Rect hole in holes)
        {
            var next = new List<Rect>();
            foreach (Rect piece in result)
            {
                float xMin = Mathf.Max(piece.xMin, hole.xMin), xMax = Mathf.Min(piece.xMax, hole.xMax);
                float yMin = Mathf.Max(piece.yMin, hole.yMin), yMax = Mathf.Min(piece.yMax, hole.yMax);
                if (xMax - xMin < 0.05f || yMax - yMin < 0.05f)
                {
                    next.Add(piece); // no real overlap
                    continue;
                }
                if (xMin > piece.xMin)
                    next.Add(Rect.MinMaxRect(piece.xMin, piece.yMin, xMin, piece.yMax));
                if (xMax < piece.xMax)
                    next.Add(Rect.MinMaxRect(xMax, piece.yMin, piece.xMax, piece.yMax));
                if (yMin > piece.yMin)
                    next.Add(Rect.MinMaxRect(xMin, piece.yMin, xMax, yMin));
                if (yMax < piece.yMax)
                    next.Add(Rect.MinMaxRect(xMin, yMax, xMax, piece.yMax));
            }
            result = next;
        }
        return result;
    }

    private static Bounds LocalBounds(Transform space, Vector3 worldMin, Vector3 worldMax)
    {
        Bounds bounds = new Bounds(space.InverseTransformPoint(worldMin), Vector3.zero);
        bounds.Encapsulate(space.InverseTransformPoint(worldMax));
        return bounds;
    }

    private static Transform CreateBusPoint(Transform bus, string name, Vector3 worldPosition)
    {
        GameObject point = new GameObject(name);
        point.transform.SetParent(bus, false);
        point.transform.position = worldPosition;
        return point.transform;
    }

    // Resources/DrinkProps: the models for what's in hand (DrinkVisual loads it at runtime).
    private static void SetupDrinkProps()
    {
        const string path = "Assets/Resources/DrinkProps.asset";
        if (!AssetDatabase.IsValidFolder("Assets/Resources"))
            AssetDatabase.CreateFolder("Assets", "Resources");
        DrinkProps props = AssetDatabase.LoadAssetAtPath<DrinkProps>(path);
        if (props == null)
        {
            props = ScriptableObject.CreateInstance<DrinkProps>();
            AssetDatabase.CreateAsset(props, path);
        }
        props.cupModel = AssetDatabase.LoadAssetAtPath<GameObject>(CupModelPath);
        props.cupMaterial = GetOrCreateLitMaterial("Cup", new Color(0.95f, 0.95f, 0.92f));
        props.cupHeight = CupHeight;
        props.heldModels = new[]
        {
            // Tea on its saucer; the tea fills the glass above its thick base, below the rim.
            new DrinkProps.HeldModel
            {
                drink = DrinkType.Tea, model = LoadModel(TeaGlassModelPath), height = TeaGlassHeight,
                liquidBottom = 0.018f, liquidTop = 0.088f, liquidDiameter = 0.034f,
            },
            new DrinkProps.HeldModel { drink = DrinkType.Water, model = LoadModel(WaterBottleModelPath), height = 0.17f },
            new DrinkProps.HeldModel { drink = DrinkType.Cologne, model = LoadModel(CologneModelPath), material = CologneMaterial(), height = CologneHeight },
            new DrinkProps.HeldModel { drink = DrinkType.Cake, model = LoadModel(CakeModelPath), height = 0.03f },
            new DrinkProps.HeldModel { drink = DrinkType.Juice, model = LoadModel(JuiceBoxModelPath), height = 0.101f },
            new DrinkProps.HeldModel { drink = DrinkType.Soda, model = LoadModel(SodaBottleModelPath), height = 0.13f },
            new DrinkProps.HeldModel { drink = DrinkType.Supplies, model = LoadModel(SupplyCrateModelPath), height = 0.22f },
            new DrinkProps.HeldModel { drink = DrinkType.CounterRefill, model = LoadModel(DepotCrateModelPath), height = 0.164f },
        };
        EditorUtility.SetDirty(props);
    }

    public const string KettleModelPath = "Assets/Models/equipments/Kettle.glb";
    public const string CupModelPath = "Assets/Models/equipments/Cartoon_Cup.glb";
    public const float CupHeight = 0.09f;
    public const string CologneModelPath = "Assets/Models/equipments/Cologne.glb";
    public const float CologneHeight = 0.15f;
    public const string TeaGlassModelPath = "Assets/Models/equipments/Tea_Glass.glb";
    public const float TeaGlassHeight = 0.099f;
    public const string WaterBottleModelPath = "Assets/Models/equipments/Water_Bottle.glb";
    public const string WaterDispenserModelPath = "Assets/Models/equipments/Water_Dispenser.glb";
    public const string CakeModelPath = "Assets/Models/equipments/Cake_Wrapped.glb";
    public const string JuiceBoxModelPath = "Assets/Models/equipments/Juice_Box.glb";
    public const string SodaBottleModelPath = "Assets/Models/equipments/Soda_Bottle.glb";
    public const string ServingTrayModelPath = "Assets/Models/equipments/Serving_Tray.glb";

    private static GameObject LoadModel(string path) => AssetDatabase.LoadAssetAtPath<GameObject>(path);

    // The cologne model has no material of its own: pale lemon-green, like lemon kolonya.
    private static Material CologneMaterial() => GetOrCreateLitMaterial("Cologne", new Color(0.8f, 0.93f, 0.55f));

    // Tea, water, cologne, cake, juice and soda side by side along the model's galley counter, front to back:
    // each an invisible, aimable section of the counter with its things on top, lined up along
    // the aisle-side edge.
    private static void BuildGalleyDispensers(Transform bus, Transform galley, float floorY, float aisleZ)
    {
        Bounds g = CombinedRendererBounds(galley.gameObject, null);

        // The counter top: the highest upward face covering most of the galley.
        float top = floorY + 0.95f;
        float bestTop = float.MinValue;
        foreach (Bounds face in UpwardFaces(galley))
        {
            if (face.size.x * face.size.z > g.size.x * g.size.z * 0.5f)
                bestTop = Mathf.Max(bestTop, face.max.y);
        }
        if (bestTop > floorY + 0.5f)
            top = bestTop;

        float aisleSide = Mathf.Sign(aisleZ - g.center.z);
        float propsZ = (aisleSide > 0f ? g.max.z : g.min.z) - aisleSide * 0.25f;
        var stands = new (string name, DrinkType drink, string prompt)[]
        {
            ("TeaDispenser", DrinkType.Tea, "E - Çay al"),
            ("WaterDispenser", DrinkType.Water, "E - Su al"),
            ("CologneDispenser", DrinkType.Cologne, "E - Kolonya al"),
            ("CakeDispenser", DrinkType.Cake, "E - Kek al"),
            ("JuiceDispenser", DrinkType.Juice, "E - Meyve suyu al"),
            ("SodaDispenser", DrinkType.Soda, "E - Soda al"),
        };
        float width = g.size.x / stands.Length;
        for (int i = 0; i < stands.Length; i++)
        {
            Bounds section = new Bounds();
            section.SetMinMax(new Vector3(g.min.x + width * i, floorY, g.min.z), new Vector3(g.min.x + width * (i + 1), top, g.max.z));
            CreateDispenser(bus, stands[i].name, stands[i].drink, section, false,
                new Vector3(section.center.x, top, propsZ), stands[i].prompt);
        }
    }

    // A free-standing serving stand (for a bus model without a galley).
    private static void CreateStand(Transform bus, string name, DrinkType drink, Vector3 floorPosition, string prompt)
    {
        const float counterHeight = 0.95f;
        Bounds counter = new Bounds(floorPosition + Vector3.up * counterHeight * 0.5f, new Vector3(0.42f, counterHeight, 0.36f));
        CreateDispenser(bus, name, drink, counter, true, floorPosition + Vector3.up * counterHeight, prompt);
    }

    // A serving counter (the aimable, solid part with the RefreshmentDispenser - a visible box,
    // or an invisible one over part of the model) and what's on it - the kettle and tea
    // glasses, a water jug and cups, cologne bottles - around propsWorld. Built in world units
    // under a root that cancels the bus scale.
    private static void CreateDispenser(Transform bus, string name, DrinkType drink, Bounds counterWorld, bool visibleCounter, Vector3 propsWorld, string prompt)
    {
        GameObject root = new GameObject(name);
        root.transform.SetParent(bus, false);
        root.transform.position = new Vector3(counterWorld.center.x, counterWorld.min.y, counterWorld.center.z);
        Vector3 lossy = bus.lossyScale;
        root.transform.localScale = new Vector3(1f / lossy.x, 1f / lossy.y, 1f / lossy.z);

        GameObject counter;
        if (visibleCounter)
        {
            counter = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Color counterColor = drink switch
            {
                DrinkType.Tea => new Color(0.45f, 0.3f, 0.2f),
                DrinkType.Water => new Color(0.75f, 0.85f, 0.95f),
                DrinkType.Cologne => new Color(0.55f, 0.75f, 0.5f),
                _ => new Color(0.6f, 0.45f, 0.3f),
            };
            counter.GetComponent<Renderer>().sharedMaterial = GetOrCreateLitMaterial($"Stand_{drink}", counterColor);
        }
        else
        {
            counter = new GameObject();
            counter.AddComponent<BoxCollider>();
        }
        counter.name = "Counter";
        counter.transform.SetParent(root.transform, false);
        counter.transform.localScale = counterWorld.size;
        counter.transform.localPosition = new Vector3(0f, counterWorld.size.y * 0.5f, 0f);

        RefreshmentDispenser refreshment = counter.AddComponent<RefreshmentDispenser>();
        typeof(RefreshmentDispenser).GetField("drinkType", PrivateInstance)?.SetValue(refreshment, drink);
        SetPrompt(refreshment, prompt);

        Transform top = new GameObject("OnTop").transform;
        top.SetParent(root.transform, false);
        top.position = propsWorld;
        // What's handed out stands here, one child per item; CounterShelf shows as many as the
        // counter has (RefreshmentStock). The kettle, water dispenser and tray stay on 'top'.
        Transform items = new GameObject("Items").transform;
        items.SetParent(top, false);
        CounterShelf shelf = root.AddComponent<CounterShelf>();
        typeof(CounterShelf).GetField("drink", PrivateInstance)?.SetValue(shelf, drink);
        typeof(CounterShelf).GetField("items", PrivateInstance)?.SetValue(shelf, items);

        // Laid out front to back across the counter (the galley sections are narrow).
        GameObject cupModel = LoadModel(CupModelPath);
        Material cupMaterial = GetOrCreateLitMaterial("Cup", new Color(0.95f, 0.95f, 0.92f));
        switch (drink)
        {
            case DrinkType.Tea:
                GameObject kettleModel = LoadModel(KettleModelPath);
                if (kettleModel != null)
                    PlaceProp(ModelFit.Instantiate(kettleModel, top, 0.26f, null, "Kettle"), new Vector3(0f, 0f, -0.1f));
                else
                    PlaceProp(Primitive(PrimitiveType.Cylinder, top, new Vector3(0.16f, 0.13f, 0.16f), Color.gray), new Vector3(0f, 0.13f, -0.1f));
                GameObject teaGlass = LoadModel(TeaGlassModelPath);
                if (teaGlass != null)
                    AddModels(items, teaGlass, TeaGlassHeight, null, "TeaGlass", new Vector3(0f, 0f, 0.06f), new Vector3(0f, 0f, 0.175f), new Vector3(0f, 0f, 0.29f));
                else
                    AddCups(items, cupModel, cupMaterial, new Vector3(0f, 0f, 0.06f), new Vector3(0f, 0f, 0.15f), new Vector3(0f, 0f, 0.24f));
                break;
            case DrinkType.Water:
                GameObject waterDispenser = LoadModel(WaterDispenserModelPath);
                if (waterDispenser != null)
                    PlaceProp(ModelFit.Instantiate(waterDispenser, top, 0.28f, null, "WaterDispenser"), new Vector3(0f, 0f, -0.08f));
                else
                    PlaceProp(Primitive(PrimitiveType.Cylinder, top, new Vector3(0.16f, 0.18f, 0.16f), new Color(0.55f, 0.8f, 1f)), new Vector3(0f, 0.18f, -0.08f));
                AddItems(items, drink, WaterBottleModelPath, 0.17f, null, new Vector3(0f, 0f, 0.06f), new Vector3(0f, 0f, 0.13f), new Vector3(0f, 0f, 0.2f));
                break;
            case DrinkType.Cologne:
                AddItems(items, drink, CologneModelPath, CologneHeight, CologneMaterial(), new Vector3(0f, 0f, -0.1f), Vector3.zero, new Vector3(0f, 0f, 0.1f));
                break;
            case DrinkType.Cake:
                AddItems(items, drink, CakeModelPath, 0.03f, null, new Vector3(0f, 0f, -0.07f), Vector3.zero, new Vector3(0f, 0f, 0.07f));
                break;
            case DrinkType.Juice:
                // Juice boxes on the serving tray, turned lengthwise across the counter.
                float trayFloor = 0f;
                GameObject tray = LoadModel(ServingTrayModelPath);
                if (tray != null)
                {
                    GameObject placed = ModelFit.Instantiate(tray, top, 0.02f, null, "ServingTray");
                    placed.transform.localRotation = Quaternion.Euler(0f, 90f, 0f);
                    trayFloor = 0.004f;
                }
                AddItems(items, drink, JuiceBoxModelPath, 0.101f, null,
                    new Vector3(0f, trayFloor, -0.08f), new Vector3(0f, trayFloor, 0f), new Vector3(0f, trayFloor, 0.08f));
                break;
            default:
                AddItems(items, drink, SodaBottleModelPath, 0.13f, null, new Vector3(0f, 0f, -0.06f), Vector3.zero, new Vector3(0f, 0f, 0.06f));
                break;
        }
    }

    // The item's model at each position, or a small primitive in its color.
    private static void AddItems(Transform parent, DrinkType drink, string modelPath, float height, Material material, params Vector3[] positions)
    {
        GameObject model = LoadModel(modelPath);
        if (model != null)
        {
            AddModels(parent, model, height, material, drink.ToString(), positions);
            return;
        }
        foreach (Vector3 position in positions)
            PlaceProp(Primitive(PrimitiveType.Cylinder, parent, new Vector3(0.05f, 0.05f, 0.05f), DrinkTypes.DisplayColor(drink)), position + Vector3.up * 0.05f);
    }

    private static void AddModels(Transform parent, GameObject model, float height, Material material, string name, params Vector3[] positions)
    {
        foreach (Vector3 position in positions)
            PlaceProp(ModelFit.Instantiate(model, parent, height, material, name), position);
    }

    private static void AddCups(Transform parent, GameObject cupModel, Material material, params Vector3[] positions)
    {
        foreach (Vector3 position in positions)
        {
            if (cupModel != null)
                PlaceProp(ModelFit.Instantiate(cupModel, parent, CupHeight, material, "Cup"), position);
            else
                PlaceProp(Primitive(PrimitiveType.Cylinder, parent, new Vector3(0.06f, CupHeight * 0.5f, 0.06f), Color.white), position + Vector3.up * CupHeight * 0.5f);
        }
    }

    private static void PlaceProp(GameObject prop, Vector3 localPosition) => prop.transform.localPosition = localPosition;

    // Decorative primitive with no collider (the counter is what's aimed at and bumped into).
    private static GameObject Primitive(PrimitiveType shape, Transform parent, Vector3 scale, Color color)
    {
        GameObject prop = GameObject.CreatePrimitive(shape);
        Object.DestroyImmediate(prop.GetComponent<Collider>());
        prop.transform.SetParent(parent, false);
        prop.transform.localScale = scale;
        prop.GetComponent<Renderer>().sharedMaterial = GetOrCreateLitMaterial($"Prop_{ColorUtility.ToHtmlStringRGB(color)}", color);
        return prop;
    }

    // The model's materials as project-owned URP Lit copies (Assets/Materials/Bus/<name>):
    // glTFast's own live inside the .glb import, which re-exporting the model can regenerate
    // or break (pink bus). Each copy is made once from the model's color, metalness and
    // roughness; edits made to it afterwards are kept.
    private const string BusMaterialFolder = "Assets/Materials/Bus";
    private const string StopMaterialFolder = "Assets/Materials/Stop";

    private static void ApplyBusMaterials(Transform bus) => ApplyModelMaterials(bus, BusMaterialFolder);

    private static void ApplyModelMaterials(Transform model, string folder)
    {
        var copies = new Dictionary<Material, Material>();
        foreach (Renderer renderer in model.GetComponentsInChildren<Renderer>(true))
        {
            Material[] materials = renderer.sharedMaterials;
            for (int i = 0; i < materials.Length; i++)
            {
                Material source = materials[i];
                if (source == null)
                    continue;
                if (!copies.TryGetValue(source, out Material copy))
                {
                    copy = GetOrCreateModelMaterial(source, folder);
                    copies[source] = copy;
                }
                materials[i] = copy;
            }
            renderer.sharedMaterials = materials;
        }
    }

    private static Material GetOrCreateModelMaterial(Material source, string folder)
    {
        string name = string.Join("_", source.name.Split(Path.GetInvalidFileNameChars()));
        if (AssetDatabase.LoadAssetAtPath<Material>($"{folder}/{name}.mat") is Material existing)
            return existing;

        Color color = source.HasProperty("baseColorFactor") ? source.GetColor("baseColorFactor")
            : source.HasProperty("_BaseColor") ? source.GetColor("_BaseColor")
            : Color.white;
        Material material = GetOrCreateLitMaterial(name, color, folder);
        material.SetFloat("_Metallic", FloatProperty(source, 0f, "metallicFactor", "_Metallic"));
        material.SetFloat("_Smoothness", 1f - FloatProperty(source, 0.5f, "roughnessFactor"));
        // Every surface of the model is double-sided (the body shell is seen from inside too).
        material.SetFloat("_Cull", (float)UnityEngine.Rendering.CullMode.Off);
        if (color.a < 0.99f)
            MakeTransparent(material);
        EditorUtility.SetDirty(material);
        return material;
    }

    private static float FloatProperty(Material material, float fallback, params string[] names)
    {
        foreach (string name in names)
        {
            if (material.HasProperty(name))
                return material.GetFloat(name);
        }
        return fallback;
    }

    // URP Lit switched to alpha-blended (the window glass).
    private static void MakeTransparent(Material material)
    {
        material.SetFloat("_Surface", 1f);
        material.SetFloat("_Blend", 0f);
        material.SetOverrideTag("RenderType", "Transparent");
        material.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
        material.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        material.SetFloat("_SrcBlendAlpha", (float)UnityEngine.Rendering.BlendMode.One);
        material.SetFloat("_DstBlendAlpha", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        material.SetFloat("_ZWrite", 0f);
        material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        material.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
    }

    private static Material GetOrCreateLitMaterial(string name, Color color, string folder = BusMaterialFolder)
    {
        string path = $"{folder}/{name}.mat";
        Material material = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (material != null)
            return material;

        if (!AssetDatabase.IsValidFolder("Assets/Materials"))
            AssetDatabase.CreateFolder("Assets", "Materials");
        if (!AssetDatabase.IsValidFolder(folder))
            AssetDatabase.CreateFolder("Assets/Materials", Path.GetFileName(folder));

        Shader shader = Shader.Find("Universal Render Pipeline/Lit");
        material = shader != null
            ? new Material(shader)
            : new Material(UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline.defaultMaterial);
        material.name = name;
        material.color = color; // URP Lit's [MainColor] is _BaseColor
        AssetDatabase.CreateAsset(material, path);
        return material;
    }

    // The bus stop, as a prefab made from Assets/Models/stops/BusStop.glb: project-owned
    // materials (like the bus) and box colliders on its solid parts (the model has none).
    // TripManager places it so its Point_BusDoor meets the bus's front door.
    private const string BusStopModelPath = "Assets/Models/stops/BusStop.glb";
    private const string BusStopPrefabPath = "Assets/Prefabs/BusStop.prefab";
    private static readonly string[] SolidStopParts =
    {
        "Platform", "Bench", "TrashBin", "SignPole", "SignPanel", "Detail_TicketBooth", "Detail_Timetable", "Detail_Planter",
    };

    private static GameObject BuildBusStopPrefab() =>
        BuildStopPrefab(BusStopModelPath, BusStopPrefabPath, "BusStop", SolidStopParts, "stops use placeholder shapes");

    // The rest stop (Assets/Models/stops/RestStop.glb), the same way. Its tea garden and benches
    // stay walk-through: passengers head for them on the break. The buildings get a box per
    // separate piece of their mesh - one box round the market would fill in the canopy in front
    // of its door, where people stand.
    private const string RestStopModelPath = "Assets/Models/stops/RestStop.glb";
    private const string RestStopPrefabPath = "Assets/Prefabs/RestStop.prefab";
    private static readonly string[] SolidRestStopParts = { "Platform", "Plaza", "Building", "WC", "Pylon" };
    private static readonly string[] PiecewiseRestStopParts = { "Building", "WC" };

    private static GameObject BuildRestStopPrefab() =>
        BuildStopPrefab(RestStopModelPath, RestStopPrefabPath, "RestStop", SolidRestStopParts, "rest stops use the bus stop", PiecewiseRestStopParts);

    // The big terminal (otogar) at both ends of a line (Assets/Models/stops/BusTerminal.glb), the
    // same way: its floors, platforms, buildings, columns and parked buses are solid (buildings
    // a box per separate piece, so their courtyards and halls stay open).
    private const string TerminalModelPath = "Assets/Models/stops/BusTerminal.glb";
    private const string TerminalPrefabPath = "Assets/Prefabs/BusTerminal.prefab";
    private static readonly string[] SolidTerminalParts = { "Ground", "Platform", "Building", "Column", "ParkedBus", "Kiosk", "Wall" };
    private static readonly string[] PiecewiseTerminalParts = { "Building", "Wall", "Platform" };

    private static GameObject BuildTerminalPrefab() =>
        BuildStopPrefab(TerminalModelPath, TerminalPrefabPath, "BusTerminal", SolidTerminalParts, "terminals use the bus stop", PiecewiseTerminalParts);

    private static GameObject BuildStopPrefab(string modelPath, string prefabPath, string name, string[] solidParts, string fallback,
        string[] piecewiseParts = null)
    {
        GameObject asset = AssetDatabase.LoadAssetAtPath<GameObject>(modelPath);
        if (asset == null)
        {
            Debug.LogWarning($"{name} model not found at {modelPath} - {fallback}.");
            return null;
        }

        GameObject instance = (GameObject)PrefabUtility.InstantiatePrefab(asset);
        PrefabUtility.UnpackPrefabInstance(instance, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
        instance.name = name;
        instance.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
        ApplyModelMaterials(instance.transform, StopMaterialFolder);
        Physics.SyncTransforms();

        // One box per solid part (its whole renderer bounds) - named parts only, not their
        // glTF sub-nodes, so nothing gets boxed twice.
        foreach (Transform part in instance.GetComponentsInChildren<Transform>(true))
        {
            string partName = part.name;
            bool solid = System.Array.Exists(solidParts, prefix => partName.StartsWith(prefix));
            bool insideSolid = part.parent != null && System.Array.Exists(solidParts, prefix => part.parent.name.StartsWith(prefix));
            if (!solid || insideSolid || part.GetComponentInChildren<Renderer>() == null)
                continue;
            if (piecewiseParts != null && System.Array.Exists(piecewiseParts, prefix => partName.StartsWith(prefix)))
            {
                foreach (Bounds piece in MeshPieces(part))
                {
                    Vector3 pad = Vector3.Max(Vector3.zero, Vector3.one * 0.04f - piece.size) * 0.5f; // flat panels get some thickness
                    AddWorldBox(instance.transform, $"{partName}_Collider", piece.min - pad, piece.max + pad);
                }
                continue;
            }
            Bounds b = CombinedRendererBounds(part.gameObject, null);
            AddWorldBox(instance.transform, $"{partName}_Collider", b.min, b.max);
        }

        GameObject prefab = PrefabUtility.SaveAsPrefabAsset(instance, prefabPath);
        Object.DestroyImmediate(instance);
        return prefab;
    }

    // The roadside props (Assets/Models/environment/RoadsideProps.glb) as a prefab with
    // project-owned materials: one Prop_* child per prop, which RoadGenerator copies along the
    // road. Visual only - no colliders.
    private const string RoadsidePropsModelPath = "Assets/Models/environment/RoadsideProps.glb";
    private const string RoadsidePropsPrefabPath = "Assets/Prefabs/RoadsideProps.prefab";
    private const string EnvironmentMaterialFolder = "Assets/Materials/Environment";

    private static GameObject BuildRoadsidePropsPrefab()
    {
        GameObject asset = AssetDatabase.LoadAssetAtPath<GameObject>(RoadsidePropsModelPath);
        if (asset == null)
        {
            Debug.LogWarning($"Roadside props not found at {RoadsidePropsModelPath} - the road has no props.");
            return null;
        }

        GameObject instance = (GameObject)PrefabUtility.InstantiatePrefab(asset);
        PrefabUtility.UnpackPrefabInstance(instance, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
        instance.name = "RoadsideProps";
        instance.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
        ApplyModelMaterials(instance.transform, EnvironmentMaterialFolder);
        foreach (Renderer renderer in instance.GetComponentsInChildren<Renderer>(true))
            renderer.shadowCastingMode = renderer.name.StartsWith("Prop_Tree") || renderer.transform.parent.name.StartsWith("Prop_Tree")
                ? UnityEngine.Rendering.ShadowCastingMode.On
                : UnityEngine.Rendering.ShadowCastingMode.Off;

        // The props may sit under a scene root node: bring every Prop_* up to the top.
        foreach (Transform prop in instance.GetComponentsInChildren<Transform>(true))
        {
            if (prop.name.StartsWith("Prop_") && prop.parent != instance.transform)
                prop.SetParent(instance.transform, true);
        }

        GameObject prefab = PrefabUtility.SaveAsPrefabAsset(instance, RoadsidePropsPrefabPath);
        Object.DestroyImmediate(instance);
        return prefab;
    }

    // The road pieces (Assets/Models/environment/RoadModules.glb) as a prefab: project-owned
    // materials, and each mesh replaced by a saved copy - RoadGenerator reads the vertices at
    // run time to bend them along the road, which the import's own meshes don't allow in a build.
    private const string RoadModulesModelPath = "Assets/Models/environment/RoadModules.glb";
    private const string RoadModulesPrefabPath = "Assets/Prefabs/RoadModules.prefab";
    private const string RoadModuleMeshFolder = "Assets/Prefabs/RoadModuleMeshes";

    private static GameObject BuildRoadModulesPrefab()
    {
        GameObject asset = AssetDatabase.LoadAssetAtPath<GameObject>(RoadModulesModelPath);
        if (asset == null)
        {
            Debug.LogWarning($"Road modules not found at {RoadModulesModelPath} - the road is drawn plain.");
            return null;
        }

        GameObject instance = (GameObject)PrefabUtility.InstantiatePrefab(asset);
        PrefabUtility.UnpackPrefabInstance(instance, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
        instance.name = "RoadModules";
        instance.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
        ApplyModelMaterials(instance.transform, EnvironmentMaterialFolder);

        // Every Road_* at the top, whatever scene node the export put them under.
        foreach (Transform module in instance.GetComponentsInChildren<Transform>(true))
        {
            if (module.name.StartsWith("Road_") && module.parent != instance.transform)
                module.SetParent(instance.transform, true);
        }

        if (!AssetDatabase.IsValidFolder(RoadModuleMeshFolder))
            AssetDatabase.CreateFolder("Assets/Prefabs", Path.GetFileName(RoadModuleMeshFolder));
        foreach (MeshFilter filter in instance.GetComponentsInChildren<MeshFilter>(true))
        {
            if (filter.sharedMesh == null)
                continue;
            string path = $"{RoadModuleMeshFolder}/{filter.gameObject.name}.asset";
            AssetDatabase.DeleteAsset(path);
            Mesh copy = Object.Instantiate(filter.sharedMesh);
            copy.name = filter.gameObject.name;
            AssetDatabase.CreateAsset(copy, path);
            filter.sharedMesh = copy;
        }

        GameObject prefab = PrefabUtility.SaveAsPrefabAsset(instance, RoadModulesPrefabPath);
        Object.DestroyImmediate(instance);
        return prefab;
    }

    private static Bounds CombinedRendererBounds(GameObject primary, Transform extra)
    {
        Renderer[] renderers = primary.GetComponentsInChildren<Renderer>();
        Bounds bounds = renderers.Length > 0 ? renderers[0].bounds : new Bounds(primary.transform.position, Vector3.one);
        foreach (Renderer r in renderers)
            bounds.Encapsulate(r.bounds);

        if (extra != null)
        {
            foreach (Renderer r in extra.GetComponentsInChildren<Renderer>())
                bounds.Encapsulate(r.bounds);
        }

        return bounds;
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
        // Gameplay overlays (Settings/SkillTree) must render above the lobby screen
        // (MultiplayerCanvas, sortingOrder 0) - otherwise, with every overlay canvas tied
        // at the default sortingOrder, stacking falls back to creation order and whichever
        // canvas was built last (MultiplayerCanvas) draws on top, hiding these even once
        // their panel is toggled active.
        canvas.sortingOrder = 10;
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

    // Ticket overlay: opened by PassengerTicketHolder.Interact() (E on an NPC), not a
    // global hotkey like Settings/SkillTree - same backdrop/panel chrome, just triggered
    // from TicketMenu.ShowFor() instead of an Update() key check.
    private static void SetupTicketMenu()
    {
        DestroyIfExists("TicketCanvas");

        GameObject canvasObj = new GameObject("TicketCanvas");
        Canvas canvas = canvasObj.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 10;
        canvasObj.AddComponent<CanvasScaler>();
        canvasObj.AddComponent<GraphicRaycaster>();

        GameObject backdrop = new GameObject("Backdrop", typeof(RectTransform), typeof(Image));
        backdrop.transform.SetParent(canvasObj.transform, false);
        RectTransform backdropRect = backdrop.GetComponent<RectTransform>();
        backdropRect.anchorMin = Vector2.zero;
        backdropRect.anchorMax = Vector2.one;
        backdropRect.sizeDelta = Vector2.zero;
        backdrop.GetComponent<Image>().color = UiTheme.BackgroundDim;

        GameObject panel = new GameObject("Panel", typeof(RectTransform), typeof(Image));
        panel.transform.SetParent(backdrop.transform, false);
        RectTransform panelRect = panel.GetComponent<RectTransform>();
        panelRect.anchorMin = new Vector2(0.5f, 0.5f);
        panelRect.anchorMax = new Vector2(0.5f, 0.5f);
        // Tall enough for the worst case (4 bags, the max a passenger can now have) without
        // the body text area needing to shrink below what fits all of them at once.
        panelRect.sizeDelta = new Vector2(420f, 420f);
        UiTheme.ApplyPanelStyle(panel.GetComponent<Image>(), UiTheme.Background);

        VerticalLayoutGroup layout = panel.AddComponent<VerticalLayoutGroup>();
        layout.padding = new RectOffset(20, 20, 20, 20);
        layout.spacing = 10f;
        layout.childAlignment = TextAnchor.UpperCenter;
        layout.childForceExpandHeight = false;
        layout.childForceExpandWidth = true;
        layout.childControlHeight = false;
        layout.childControlWidth = true;

        Text titleText = CreateLabel(panel.transform, "Yolcu - Uçak Bileti", 24, FontStyle.Bold);

        GameObject bodyObj = new GameObject("BodyText", typeof(RectTransform));
        bodyObj.transform.SetParent(panel.transform, false);
        // The layout group above has childControlHeight = false (title/body/button all
        // need their own explicit sizes, not layout-stretched ones), so LayoutElement's
        // preferredHeight alone is only a hint the layout never actually applies to this
        // RectTransform - it was silently staying at RectTransform's default 100x100
        // sizeDelta, which cut the body text off after roughly one line. Setting
        // sizeDelta directly gives it the real height up front, matching what
        // preferredHeight already declared, so 2-3 bag entries render in full instead of
        // only the first one being visible.
        RectTransform bodyRect = bodyObj.GetComponent<RectTransform>();
        bodyRect.sizeDelta = new Vector2(0f, 280f);
        LayoutElement bodyLayout = bodyObj.AddComponent<LayoutElement>();
        bodyLayout.preferredHeight = 280f;
        Text bodyText = bodyObj.AddComponent<Text>();
        bodyText.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        bodyText.fontSize = 18;
        bodyText.alignment = TextAnchor.UpperLeft;
        bodyText.color = UiTheme.TextPrimary;
        bodyText.text = string.Empty;

        Button closeButton = CreateButton(panel.transform, "Kapat");

        canvasObj.SetActive(true);
        backdrop.SetActive(false);

        TicketMenu menu = canvasObj.AddComponent<TicketMenu>();
        var menuType = typeof(TicketMenu);
        menuType.GetField("panelRoot", PrivateInstance)?.SetValue(menu, backdrop);
        menuType.GetField("titleText", PrivateInstance)?.SetValue(menu, titleText);
        menuType.GetField("bodyText", PrivateInstance)?.SetValue(menu, bodyText);
        menuType.GetField("closeButton", PrivateInstance)?.SetValue(menu, closeButton);
    }

    // Skill tree overlay (T to open) - the static chrome (backdrop/panel/title/close
    // button/empty TreeArea) is built here, same as SettingsMenu's panel; the node buttons
    // and connector lines themselves are data-driven and built at runtime by SkillTreeMenu
    // from a SkillTreeData asset, the same way MultiplayerMenu builds its room rows at
    // runtime from RoomInfo data instead of baking them into the scene.
    private static void SetupSkillTreeMenu()
    {
        DestroyIfExists("SkillTreeCanvas");

        GameObject canvasObj = new GameObject("SkillTreeCanvas");
        Canvas canvas = canvasObj.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        // Same reasoning as SettingsCanvas: must draw above the lobby screen
        // (MultiplayerCanvas, sortingOrder 0), or T would toggle the panel active while it
        // stays hidden behind the lobby until the player hosts/joins and it closes.
        canvas.sortingOrder = 10;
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
        panelRect.sizeDelta = new Vector2(920f, 700f);
        panel.GetComponent<Image>().color = new Color(0.12f, 0.12f, 0.14f, 0.95f);

        Text title = CreateLabel(panel.transform, "Yetenekler", 28, FontStyle.Bold);
        RectTransform titleRect = title.GetComponent<RectTransform>();
        titleRect.anchorMin = new Vector2(0.5f, 1f);
        titleRect.anchorMax = new Vector2(0.5f, 1f);
        titleRect.anchoredPosition = new Vector2(0f, -30f);
        titleRect.sizeDelta = new Vector2(400f, 40f);

        Text pointsText = CreateLabel(panel.transform, "Yetenek puanı: 0", 18, FontStyle.Normal);
        RectTransform pointsRect = pointsText.GetComponent<RectTransform>();
        pointsRect.anchorMin = new Vector2(0.5f, 1f);
        pointsRect.anchorMax = new Vector2(0.5f, 1f);
        pointsRect.anchoredPosition = new Vector2(0f, -75f);
        pointsRect.sizeDelta = new Vector2(800f, 30f);

        GameObject treeAreaObj = new GameObject("TreeArea", typeof(RectTransform));
        treeAreaObj.transform.SetParent(panel.transform, false);
        RectTransform treeAreaRect = treeAreaObj.GetComponent<RectTransform>();
        treeAreaRect.anchorMin = new Vector2(0.5f, 0.5f);
        treeAreaRect.anchorMax = new Vector2(0.5f, 0.5f);
        treeAreaRect.anchoredPosition = new Vector2(0f, -10f);
        treeAreaRect.sizeDelta = new Vector2(840f, 460f);

        GameObject buttonRow = new GameObject("ButtonRow", typeof(RectTransform));
        buttonRow.transform.SetParent(panel.transform, false);
        RectTransform buttonRowRect = buttonRow.GetComponent<RectTransform>();
        buttonRowRect.anchorMin = new Vector2(0f, 0f);
        buttonRowRect.anchorMax = new Vector2(1f, 0f);
        buttonRowRect.pivot = new Vector2(0.5f, 0f);
        buttonRowRect.offsetMin = new Vector2(20f, 20f);
        buttonRowRect.offsetMax = new Vector2(-20f, 64f);

        HorizontalLayoutGroup buttonRowLayout = buttonRow.AddComponent<HorizontalLayoutGroup>();
        buttonRowLayout.spacing = 12f;
        buttonRowLayout.childForceExpandWidth = true;
        buttonRowLayout.childForceExpandHeight = true;
        buttonRowLayout.childControlWidth = true;
        buttonRowLayout.childControlHeight = true;

        Button resetButton = CreateButton(buttonRow.transform, "Sıfırla (puanlar iade)");
        Button closeButton = CreateButton(buttonRow.transform, "Kapat (T)");

        canvasObj.SetActive(true);

        SkillTreeData treeData = CreateDefaultSkillTreeData();

        SkillTreeMenu menu = canvasObj.AddComponent<SkillTreeMenu>();
        var menuType = typeof(SkillTreeMenu);
        menuType.GetField("panelRoot", PrivateInstance)?.SetValue(menu, backdrop);
        menuType.GetField("treeArea", PrivateInstance)?.SetValue(menu, treeAreaRect);
        menuType.GetField("treeData", PrivateInstance)?.SetValue(menu, treeData);
        menuType.GetField("pointsText", PrivateInstance)?.SetValue(menu, pointsText);
        menuType.GetField("resetButton", PrivateInstance)?.SetValue(menu, resetButton);
        menuType.GetField("closeButton", PrivateInstance)?.SetValue(menu, closeButton);
    }

    // The conductor's skills: a free root and three branches - service, baggage, the road -
    // each node a real effect (see Skills). Points come from levelling up (CareerProgress).
    //
    // Built purely in memory (no AssetDatabase.CreateAsset/Refresh) rather than as a saved
    // .asset - creating a brand-new folder and forcing a refresh in the middle of this
    // setup method risked triggering a script reimport/domain reload mid-execution, which
    // would abort SetupPlayer() partway through and leave half-built UI objects behind.
    // Unity still serializes this instance fine as an object embedded in the scene once
    // SkillTreeMenu references it.
    private static SkillTreeData CreateDefaultSkillTreeData()
    {
        SkillTreeData data = ScriptableObject.CreateInstance<SkillTreeData>();

        data.nodes = new[]
        {
            new SkillNodeDefinition { id = "root", displayName = "Muavin Adayı", description = "İşe başladın.", position = new Vector2(0f, 175f), prerequisiteIds = new string[0], cost = 0 },

            new SkillNodeDefinition { id = Skills.PatientPassengers, displayName = "Sabırlı Yolcular", description = "İstekler %40 daha uzun bekler.", position = new Vector2(-280f, 60f), prerequisiteIds = new[] { "root" }, cost = 1 },
            new SkillNodeDefinition { id = Skills.SteadyTray, displayName = "Dengeli Tepsi", description = "İçecekler %40 daha az dökülür.", position = new Vector2(-280f, -55f), prerequisiteIds = new[] { Skills.PatientPassengers }, cost = 1 },
            new SkillNodeDefinition { id = Skills.WarmWelcome, displayName = "Güler Yüz", description = "Bahşişler iki katı.", position = new Vector2(-280f, -170f), prerequisiteIds = new[] { Skills.SteadyTray }, cost = 2 },

            new SkillNodeDefinition { id = Skills.QuickFeet, displayName = "Çevik Adımlar", description = "%15 daha hızlı yürür ve koşarsın.", position = new Vector2(0f, 60f), prerequisiteIds = new[] { "root" }, cost = 1 },
            new SkillNodeDefinition { id = Skills.TidyHold, displayName = "Düzenli Bagaj", description = "Bagaj beklemek yolcuyu %70 daha az kızdırır.", position = new Vector2(0f, -55f), prerequisiteIds = new[] { Skills.QuickFeet }, cost = 1 },
            new SkillNodeDefinition { id = Skills.BaggageMaster, displayName = "Bagaj Ustası", description = "Teslim edilen her bagaja +25 TL.", position = new Vector2(0f, -170f), prerequisiteIds = new[] { Skills.TidyHold }, cost = 2 },

            new SkillNodeDefinition { id = Skills.SmoothRide, displayName = "Yumuşak Sürüş", description = "Sert sürüş yolcuyu %40 daha az üzer.", position = new Vector2(280f, 60f), prerequisiteIds = new[] { "root" }, cost = 1 },
            new SkillNodeDefinition { id = Skills.KnowsTheTimetable, displayName = "Tarife Bilgisi", description = "Varış süresine +60 sn.", position = new Vector2(280f, -55f), prerequisiteIds = new[] { Skills.SmoothRide }, cost = 1 },
            new SkillNodeDefinition { id = Skills.FamiliarFace, displayName = "Tanıdık Yüz", description = "Radar cezaları yarıya iner.", position = new Vector2(280f, -170f), prerequisiteIds = new[] { Skills.KnowsTheTimetable }, cost = 2 },
        };

        return data;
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
        backdrop.GetComponent<Image>().color = UiTheme.BackgroundDim;

        RoomDiscoveryClient discoveryClient = backdrop.AddComponent<RoomDiscoveryClient>();

        GameObject browsePanel = new GameObject("BrowsePanel", typeof(RectTransform), typeof(Image));
        browsePanel.transform.SetParent(backdrop.transform, false);
        RectTransform browseRect = browsePanel.GetComponent<RectTransform>();
        browseRect.anchorMin = new Vector2(0.5f, 0.5f);
        browseRect.anchorMax = new Vector2(0.5f, 0.5f);
        browseRect.sizeDelta = new Vector2(460f, 480f);
        UiTheme.ApplyPanelStyle(browsePanel.GetComponent<Image>(), UiTheme.Background);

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
        UiTheme.ApplyFieldStyle(scrollViewObj.GetComponent<Image>(), UiTheme.BackgroundDim);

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
        UiTheme.ApplyPanelStyle(createPanel.GetComponent<Image>(), UiTheme.Background);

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
        UiTheme.ApplyPanelStyle(passwordPromptPanel.GetComponent<Image>(), UiTheme.Background);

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
        layoutElement.preferredHeight = 36f;
        UiTheme.ApplyFieldStyle(fieldObj.GetComponent<Image>(), UiTheme.SurfaceRaised);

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
        text.color = UiTheme.TextPrimary;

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
        placeholderText.color = UiTheme.TextMuted;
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
        UiTheme.ApplyFieldStyle(background.GetComponent<Image>(), UiTheme.SurfaceRaised);

        GameObject checkmark = new GameObject("Checkmark", typeof(RectTransform), typeof(Image));
        checkmark.transform.SetParent(background.transform, false);
        RectTransform checkRect = checkmark.GetComponent<RectTransform>();
        checkRect.anchorMin = Vector2.zero;
        checkRect.anchorMax = Vector2.one;
        checkRect.offsetMin = new Vector2(3f, 3f);
        checkRect.offsetMax = new Vector2(-3f, -3f);
        UiTheme.ApplyFieldStyle(checkmark.GetComponent<Image>(), UiTheme.Accent);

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
        labelText.color = UiTheme.TextPrimary;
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
        // Bold labels are headers/titles; non-bold ones are secondary info (status lines,
        // field captions) - dimming only the latter keeps a clear visual hierarchy without
        // needing every call site to specify its own color.
        text.color = style == FontStyle.Bold ? UiTheme.TextPrimary : UiTheme.TextMuted;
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
        layoutElement.preferredHeight = 40f;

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
        text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        text.fontSize = 16;
        text.fontStyle = FontStyle.Bold;
        text.alignment = TextAnchor.MiddleCenter;
        text.color = Color.white;
        text.text = label;

        return button;
    }
}
