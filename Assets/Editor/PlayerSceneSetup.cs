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
        SetupRuntimeMaterials();

        // The fixed routes go first: they have a "Ground" of their own.
        foreach (RouteDef def in Routes)
            DestroyRootIfExists(def.root);
        DestroyIfExists("Routes");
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
            SetupRoutes();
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
        typeof(TripManager).GetField("terminalPropsModel", PrivateInstance)?.SetValue(tripManager,
            AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Models/stops/TerminalProps.glb"));
        // Things passengers hold (PassengerLife copies them from here).
        DestroyIfExists("PropKit");
        GameObject propKit = new GameObject("PropKit");
        PropKit kitComponent = propKit.AddComponent<PropKit>();
        typeof(PropKit).GetField("eventProps", PrivateInstance)?.SetValue(kitComponent,
            AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Models/equipments/PassengerEventProps.glb"));
        typeof(PropKit).GetField("passengerProps", PrivateInstance)?.SetValue(kitComponent,
            AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Models/equipments/PassengerProps.glb"));
        typeof(TripManager).GetField("teaGlassModel", PrivateInstance)?.SetValue(tripManager,
            AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Models/equipments/Tea_Glass.glb"));
        typeof(TripManager).GetField("radarModel", PrivateInstance)?.SetValue(tripManager,
            AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Models/environment/SpeedRadar.glb"));
        // The checkpoint's officer: a person to copy (inactive here), walked by PoliceOfficer.
        GameObject officerTemplate = new GameObject("PoliceOfficerTemplate");
        officerTemplate.transform.SetParent(trip.transform, false);
        BuildHumanoid(officerTemplate.transform, officerTemplate.transform);
        officerTemplate.SetActive(false);
        typeof(TripManager).GetField("officerTemplate", PrivateInstance)?.SetValue(tripManager, officerTemplate);
        // The terminals' tire shop when there is a model for it.
        typeof(TripManager).GetField("tireShopModel", PrivateInstance)?.SetValue(tripManager,
            AssetDatabase.LoadAssetAtPath<GameObject>(TireShopModelPath));
        // The rest stop's market counter when there is a model for it.
        typeof(TripManager).GetField("marketModel", PrivateInstance)?.SetValue(tripManager,
            AssetDatabase.LoadAssetAtPath<GameObject>(MarketStandModelPath));
        // The terminals' and rest stops' diesel pump when there is a model for it.
        typeof(TripManager).GetField("fuelStationModel", PrivateInstance)?.SetValue(tripManager,
            AssetDatabase.LoadAssetAtPath<GameObject>(FuelStationModelPath));
        // And the electric buses' charger beside it.
        typeof(TripManager).GetField("chargerModel", PrivateInstance)?.SetValue(tripManager,
            AssetDatabase.LoadAssetAtPath<GameObject>(ChargerModelPath));
        // The terminals' sellers, the rest stops' fountain and tea garden, the motorway toll.
        typeof(TripManager).GetField("vendorsModel", PrivateInstance)?.SetValue(tripManager,
            AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Models/stops/TerminalVendors.glb"));
        typeof(TripManager).GetField("restStopExtrasModel", PrivateInstance)?.SetValue(tripManager,
            AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Models/stops/RestStopExtras.glb"));
        typeof(TripManager).GetField("tollModel", PrivateInstance)?.SetValue(tripManager,
            AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Models/environment/TollPlaza.glb"));

        SetupEnvironment();
        SetupPostProcessing();
        SetupWorldLook();

        // Traffic on the route around the bus (server-driven, a pre-placed NetworkObject).
        DestroyIfExists("Traffic");
        GameObject traffic = new GameObject("Traffic");
        traffic.AddComponent<NetworkObject>();
        TrafficManager trafficManager = traffic.AddComponent<TrafficManager>();
        var trafficModels = new GameObject[System.Enum.GetValues(typeof(TrafficManager.Model)).Length];
        for (int i = 0; i < trafficModels.Length; i++)
            trafficModels[i] = AssetDatabase.LoadAssetAtPath<GameObject>($"{TrafficModelFolder}/Traffic_{(TrafficManager.Model)i}.glb");
        typeof(TrafficManager).GetField("models", PrivateInstance)?.SetValue(trafficManager, trafficModels);

        GameObject[] busPrefabs = BuildBusPrefabs();
        GameObject builtBus = GameObject.Find("Bus");
        if (builtBus != null)
            BusSeatMerge.Merge(builtBus, "Bus_Big"); // the scene's own bus too
        typeof(TripManager).GetField("busPrefabs", PrivateInstance)?.SetValue(tripManager, busPrefabs);

        GameObject playerPrefab = BuildPlayerPrefab();
        Transform[] spawnPoints = SetupSpawnPoints();
        SetupNetworkManager(playerPrefab, spawnPoints, busPrefabs);

        SetupEventSystem();
        SetupSettingsMenu();
        SetupSkillTreeMenu();
        SetupTicketMenu();
        SetupMultiplayerMenu();

        foreach (GameObject root in scene.GetRootGameObjects())
            KeepWhenOwnerLeaves(root);

        EditorSceneManager.MarkSceneDirty(scene);
        bool saved = EditorSceneManager.SaveScene(scene, scenePath);
        AssetDatabase.SaveAssets();

        if (!saved)
            Debug.LogError("Scene save failed.");

        Debug.Log("Multiplayer foundation setup complete.");
    }

    // The world's network objects stay when the client owning them leaves (driving the bus,
    // holding a bag or a glass): Netcode would otherwise despawn them with that client - the
    // whole bus gone. They go back to the server instead (Vehicle frees the wheel).
    private static void KeepWhenOwnerLeaves(GameObject root)
    {
        foreach (NetworkObject networkObject in root.GetComponentsInChildren<NetworkObject>(true))
            networkObject.DontDestroyWithOwner = true;
    }

    private static void DestroyIfExists(string name)
    {
        GameObject existing = GameObject.Find(name);
        if (existing != null)
            Object.DestroyImmediate(existing);
    }

    // The same for a root object that may be switched off (GameObject.Find skips those): the
    // routes that aren't the road at the start.
    private static void DestroyRootIfExists(string name)
    {
        DestroyIfExists(name);
        foreach (GameObject root in SceneManager.GetActiveScene().GetRootGameObjects())
        {
            if (root != null && root.name == name)
                Object.DestroyImmediate(root);
        }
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
        // The scene volume's post-processing (bloom, grading, vignette) and smoothed edges.
        var cameraData = UnityEngine.Rendering.Universal.CameraExtensions.GetUniversalAdditionalCameraData(cam);
        cameraData.renderPostProcessing = true;
        cameraData.antialiasing = UnityEngine.Rendering.Universal.AntialiasingMode.SubpixelMorphologicalAntiAliasing;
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
        player.AddComponent<PlayerNetInfo>(); // name tag and ping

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
    private const int PassengerPoolSize = 44; // the biggest bus full (BusCatalog: the flagship seats 44)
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
        text.font = UiTheme.Font;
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

    internal static void SetPrompt(Interactable interactable, string prompt)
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
    // Luggage bays under the deck: the model's BayVolume_* boxes, front to back by their letter
    // (A, B, C, D... - as many as the model has). Bay doors: the BayDoor_* parts.
    private const string LuggageBayPrefix = "BayVolume_";
    private const string BayDoorPrefix = "BayDoor_";
    private const float BayCellSize = 0.14f;
    private const string SteeringWheelName = "Steering_Wheel";
    // Solid inside the cabin: as one box each, or one box per separate piece of the mesh
    // (their combined bounds would fill the cabin).
    private static readonly string[] SolidParts = { "Seat_Driver", "Seat_Muavin", "Platform_Muavin" };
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
    private static Transform SetupBusModel(string modelPath = BusModelPath)
    {
        DestroyIfExists("Bus");

        GameObject busAsset = AssetDatabase.LoadAssetAtPath<GameObject>(modelPath);
        if (busAsset == null)
        {
            Debug.LogWarning($"Bus model not found at {modelPath} - skipping placement.");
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

        SetupMuavinSeat(bus.transform, hullBounds);

        GameObject exitPointObj = new GameObject("ExitPoint");
        exitPointObj.transform.SetParent(bus.transform, false);
        Transform crewDoor = bus.transform.Find(CrewDoorMarker);
        Vector3 exitPosition = crewDoor != null ? crewDoor.position : new Vector3(driverSeatObj.transform.position.x, hullBounds.min.y, hullBounds.max.z);
        exitPosition.z = exitPosition.z > hullBounds.center.z ? hullBounds.max.z + 1f : hullBounds.min.z - 1f;
        exitPosition.y += 0.1f;
        exitPointObj.transform.position = exitPosition;

        Vehicle vehicle = bus.AddComponent<Vehicle>();
        SetPrompt(vehicle, "E - Direksiyona geç");
        typeof(Vehicle).GetField("bodyModel", PrivateInstance)?.SetValue(vehicle, Path.GetFileNameWithoutExtension(modelPath));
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
        engineSound.GetComponent<AudioSource>().playOnAwake = false; // its clip is made at run time; it starts it itself
        typeof(VehicleEngineAudio).GetField("vehicle", PrivateInstance)?.SetValue(engineAudio, vehicle);

        // Brake squeal from wheel height, mid-bus.
        GameObject brakeSound = new GameObject("BrakeSound");
        brakeSound.transform.SetParent(bus.transform, false);
        brakeSound.transform.position = new Vector3(hullBounds.center.x, wheelCenterHeight, hullBounds.center.z);
        VehicleBrakeAudio brakeAudio = brakeSound.AddComponent<VehicleBrakeAudio>();
        typeof(VehicleBrakeAudio).GetField("vehicle", PrivateInstance)?.SetValue(brakeAudio, vehicle);

        // The road: the fixed routes (SetupRoutes), generating is on hold. The props kit
        // still gives the speed signs by the radars.
        RoadGenerator road = bus.AddComponent<RoadGenerator>();
        typeof(RoadGenerator).GetField("propsKit", PrivateInstance)?.SetValue(road, BuildRoadsidePropsPrefab());

        return SetupBusInterior(bus, hullBounds, wheelCenterHeight);
    }

    // The Ankara - Kırıkkale route (Assets/Models/environment/AnkaraKirikkale_Road_v2.glb): the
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
    // v2: the same road (same origin) with its surroundings in detail - added lanes on the
    // shoulders, bridges, tunnels, overpasses and slip roads.
    public const string RouteModelPath = "Assets/Models/environment/AnkaraKirikkale_Road_v2.glb";
    private const string RouteRootName = "Route_AnkaraKirikkale";
    private const float RouteStartDistance = 40f;
    private static readonly string[] RouteColliderParts =
    {
        "Road_Asphalt", "Road_Asphalt_Opp", "Road_Shoulder_R", "Road_Shoulder_L_in", "Road_Shoulder_Opp_in",
        "Road_Shoulder_Opp_out", "Road_Median", "Median_Barrier", "Ground", "Ground_Fill",
        "Road_Lane_Add_R", "Road_Lane_Add_L", "Median_Shared", "Median_Barrier_Shared",
    };

    // What no stop may stand on (RoutePath.noStops), and how far right of the center line it
    // has to come to count: the shoulder's added lane and slip roads, overpass piers and
    // embankments on the right; bridges and tunnels whichever side.
    private static readonly (string part, float from, float to)[] NoStopParts =
    {
        ("Ramps", 5f, 50f), ("Overpass_Embankments", 5f, 50f), ("Overpass_Structure", 5f, 50f),
        ("Bridge_Piers", 5f, 50f), ("Bridge_Decks", -30f, 50f), ("Tunnel_Structures", -30f, 50f),
    };
    private const float NoStopMargin = 45f; // along the road each way (a rest stop is ~40 m long)
    private const float AddedLaneTaper = 90f; // where an added lane narrows to nothing

    public const string RoadSignsModelPath = "Assets/Models/environment/RoadSigns.glb";

    // The routes the lines run on (TripManager.Line.route), in RouteSet order. A long route
    // comes in sections, a model each (Blender's export: each section's origin at its own
    // start), laid end to end here by their center lines.
    private struct RouteDef
    {
        public string root, title;
        public string[] sections;
        public float townUntil;
        // 0: one frame (the world's origin never moves on it). 6 km keeps the bus within ~4 km of
        // its frame's origin (half a frame, plus the origin's rounding to 1024 m): float steps of
        // 0.24 mm - at 30 km frames (14 km out, ~1 mm steps) the cabin shook against the camera.
        public float frameLength;
    }

    private static readonly RouteDef[] Routes =
    {
        new RouteDef
        {
            root = RouteRootName, title = "Ankara - Kırıkkale", sections = new[] { RouteModelPath }, townUntil = 16000f, frameLength = 6000f,
        },
        new RouteDef
        {
            root = "Route_AnkaraEskisehir", title = "Ankara - Eskişehir",
            sections = new[]
            {
                "Assets/Models/environment/AnkaraEskisehir/AnkaraEskisehir_P1_Road.glb",
                "Assets/Models/environment/AnkaraEskisehir/AnkaraEskisehir_P2_Road.glb",
                "Assets/Models/environment/AnkaraEskisehir/AnkaraEskisehir_P3_Road.glb",
                "Assets/Models/environment/AnkaraEskisehir/AnkaraEskisehir_P4A_Road.glb",
                "Assets/Models/environment/AnkaraEskisehir/AnkaraEskisehir_P4B_Road.glb",
            },
            townUntil = 13500f, // Sincan: P1 ends at 13.64 km since the km 7 loop went (2026-10-06 models)
            frameLength = 6000f,
        },
    };

    private const string RoutePathFolder = "Assets/Routes";

    // Every route: its model(s) under a root with colliders and buildings, its road read into a
    // RoutePath asset, all in a RouteSet ("Routes"). The first is the road at the start (the bus
    // parked at its terminal); the others' roots are switched off until a line needs them.
    private static void SetupRoutes()
    {
        GameObject bus = GameObject.Find("Bus");
        RoadGenerator road = bus != null ? bus.GetComponent<RoadGenerator>() : null;
        if (road == null)
            return;
        if (!AssetDatabase.IsValidFolder(RoutePathFolder))
            AssetDatabase.CreateFolder("Assets", "Routes");

        var entries = new List<RouteSet.Entry>();
        foreach (RouteDef def in Routes)
        {
            RoutePath path = BuildRoute(def, out GameObject root);
            if (path == null)
            {
                if (root != null)
                    Object.DestroyImmediate(root);
                continue;
            }
            entries.Add(new RouteSet.Entry { path = path, root = root });
        }
        if (entries.Count == 0)
        {
            Debug.LogError("[Route] No route could be read - the bus has no road.");
            return;
        }

        DestroyIfExists("Routes");
        GameObject holder = new GameObject("Routes");
        RouteSet set = holder.AddComponent<RouteSet>();
        typeof(RouteSet).GetField("routes", PrivateInstance)?.SetValue(set, entries.ToArray());
        for (int i = 0; i < entries.Count; i++)
            entries[i].root.SetActive(i == 0);

        // Road signs along the active one (RouteSigns, built at run time from the center line).
        DestroyIfExists("RouteSigns");
        GameObject signs = new GameObject("RouteSigns");
        RouteSigns routeSigns = signs.AddComponent<RouteSigns>();
        typeof(RouteSigns).GetField("signsModel", PrivateInstance)?.SetValue(routeSigns, AssetDatabase.LoadAssetAtPath<GameObject>(RoadSignsModelPath));

        // The bus carries no route of its own any more (prefabs copy it): RouteSet has them.
        RoutePath first = entries[0].path;
        typeof(RoadGenerator).GetField("fixedRoute", PrivateInstance)?.SetValue(road, new Vector3[0]);
        typeof(RoadGenerator).GetField("fixedRouteRoot", PrivateInstance)?.SetValue(road, null);
        typeof(RoadGenerator).GetField("roadWidth", PrivateInstance)?.SetValue(road, first.width);
        typeof(RoadGenerator).GetField("fixedRouteStart", PrivateInstance)?.SetValue(road, RouteStartDistance);

        // The bus at the first route's start, hull centered in the right lane, facing along it.
        if (RoadGenerator.RoutePose(first.points, RouteStartDistance, first.width * 0.25f, out Vector3 point, out Vector3 direction))
        {
            BoxCollider hull = bus.GetComponent<BoxCollider>();
            Quaternion rotation = Quaternion.LookRotation(Vector3.Cross(Vector3.up, direction), Vector3.up); // local -X forward
            Vector3 hullOffset = hull != null ? rotation * new Vector3(hull.center.x, 0f, hull.center.z) : Vector3.zero;
            bus.transform.SetPositionAndRotation(point - hullOffset + Vector3.up * 0.05f, rotation);
        }
        Debug.Log($"[Route] {entries.Count} routes; bus at {bus.transform.position}.");
        // Each route a prefab loaded only while it's the road (RouteSet.Load): not all of them in memory.
        RouteResources.Convert(set);
    }

    // One route: its section models laid end to end under 'root', colliders, buildings, and its
    // road (center line, frames) saved as a RoutePath. Null when a model is missing or its road
    // can't be read.
    private static RoutePath BuildRoute(RouteDef def, out GameObject root)
    {
        DestroyRootIfExists(def.root);
        root = null;
        var models = new List<GameObject>();
        foreach (string section in def.sections)
        {
            GameObject model = AssetDatabase.LoadAssetAtPath<GameObject>(section);
            if (model == null)
            {
                Debug.LogWarning($"[Route] {def.title}: no model at {section} - route left out.");
                return null;
            }
            models.Add(model);
        }

        // One model: it is the root (as the scene always had it). Several: a root holding them.
        bool single = models.Count == 1;
        if (!single)
        {
            root = new GameObject(def.root);
            root.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
        }

        var line = new List<Vector3>();
        var sectionStartIndex = new List<int>();
        float width = 0f;
        int colliders = 0;
        for (int s = 0; s < models.Count; s++)
        {
            // A prefab instance (not unpacked): a model has thousands of objects, which the
            // scene file then only references.
            GameObject section = (GameObject)PrefabUtility.InstantiatePrefab(models[s]);
            if (single)
            {
                root = section;
                section.name = def.root;
            }
            else
            {
                section.name = System.IO.Path.GetFileNameWithoutExtension(def.sections[s]);
                section.transform.SetParent(root.transform, false);
            }
            section.transform.localPosition = Vector3.zero;
            section.transform.localRotation = Quaternion.identity;

            foreach (string part in RouteColliderParts)
            {
                Transform node = FindDeep(section.transform, part);
                if (node == null)
                    continue;
                foreach (MeshFilter filter in node.GetComponentsInChildren<MeshFilter>(true))
                {
                    MeshCollider collider = filter.gameObject.AddComponent<MeshCollider>();
                    collider.sharedMesh = filter.sharedMesh;
                    colliders++;
                }
            }

            // Its road where it is now (at the root's origin), running on from the last one's
            // end: the section moved so its first point is there.
            Vector3? after = line.Count > 0 ? line[line.Count - 1] : (Vector3?)null;
            Vector3[] own = RouteCenterLine(section.transform, out float sectionWidth, after);
            if (own == null)
            {
                Debug.LogError($"[Route] {def.title}: couldn't read the center line of {section.name} from Road_Asphalt.");
                Object.DestroyImmediate(root);
                root = null;
                return null;
            }
            Vector3 shift = after.HasValue ? after.Value - own[0] : Vector3.zero;
            section.transform.localPosition = shift;
            sectionStartIndex.Add(line.Count);
            for (int i = 0; i < own.Length; i++)
            {
                Vector3 p = own[i] + shift;
                if (line.Count > 0 && (p - line[line.Count - 1]).sqrMagnitude < 0.25f)
                    continue; // the joint, both sections' point
                line.Add(p);
            }
            width = Mathf.Max(width, sectionWidth);
            Debug.Log($"[Route] {def.title} / {section.name}: {own.Length} points, placed at {shift}, " +
                      $"{(after.HasValue ? $"joint gap {(own[0] + shift - after.Value).magnitude:0.00} m" : "start")}.");
        }

        Vector3[] centerLine = line.ToArray();
        // The far terrain once every section is in place: at the joints a section's terrain lies
        // under the next one's ground too.
        for (int s = 0; s < models.Count; s++)
        {
            Transform section = single ? root.transform : root.transform.GetChild(s);
            SinkUnderRoad(section, def.sections[s], root.transform);
            SinkFarTerrain(section, def.sections[s], line, root.transform);
        }
        // Buildings section by section, each against its own stretch of road (and a bit of its
        // neighbors'), placed in its own space.
        var sections = new List<Transform>();
        if (single)
            sections.Add(root.transform);
        else
        {
            foreach (Transform child in root.transform)
                sections.Add(child);
        }
        for (int s = 0; s < sections.Count; s++)
        {
            int from = Mathf.Max(0, sectionStartIndex[s] - 200);
            int to = Mathf.Min(centerLine.Length, (s + 1 < sectionStartIndex.Count ? sectionStartIndex[s + 1] : centerLine.Length) + 200);
            var stretch = new Vector3[to - from];
            System.Array.Copy(centerLine, from, stretch, 0, stretch.Length);
            SetupRouteBuildings(sections[s].gameObject, stretch);
        }

        // Distances along it (flat, as RoadGenerator counts them), and the frames: the first at
        // zero (where the trips start) and half as long, so it reaches no farther from its origin
        // than the others do from theirs; the others centered on their stretch, in whole 1024 m
        // steps (the ground texture's tiling).
        var distances = new float[centerLine.Length];
        for (int i = 1; i < centerLine.Length; i++)
        {
            Vector3 d = centerLine[i] - centerLine[i - 1];
            distances[i] = distances[i - 1] + new Vector2(d.x, d.z).magnitude;
        }
        float length = distances[distances.Length - 1];
        var starts = new List<float> { 0f };
        var origins = new List<Vector3> { Vector3.zero };
        if (def.frameLength > 0f)
        {
            int frames = Mathf.Max(1, Mathf.CeilToInt(length / def.frameLength));
            float step = length / frames;
            for (int f = 1; f <= frames; f++)
            {
                float start = (f - 0.5f) * step, end = Mathf.Min(length, start + step);
                Bounds box = new Bounds();
                bool any = false;
                for (int i = 0; i < centerLine.Length; i++)
                {
                    if (distances[i] < start || distances[i] > end)
                        continue;
                    if (!any)
                        box = new Bounds(centerLine[i], Vector3.zero);
                    box.Encapsulate(centerLine[i]);
                    any = true;
                }
                starts.Add(start);
                origins.Add(new Vector3(Mathf.Round(box.center.x / 1024f) * 1024f, 0f, Mathf.Round(box.center.z / 1024f) * 1024f));
            }
        }

        string assetPath = $"{RoutePathFolder}/{def.root.Replace("Route_", "")}.asset";
        RoutePath path = AssetDatabase.LoadAssetAtPath<RoutePath>(assetPath);
        if (path == null)
        {
            path = ScriptableObject.CreateInstance<RoutePath>();
            AssetDatabase.CreateAsset(path, assetPath);
        }
        path.title = def.title;
        path.points = centerLine;
        path.width = width;
        path.startDistance = RouteStartDistance;
        path.townUntil = def.townUntil;
        path.sectionStarts = starts.ToArray();
        path.sectionOrigins = origins.ToArray();
        path.noStops = NoStopStretches(root.transform, centerLine, distances, out Vector2[] addedLane);
        path.addedLaneRight = addedLane;
        path.addedLaneWidth = 3f;
        EditorUtility.SetDirty(path);
        AssetDatabase.SaveAssets();

        float farthest = 0f;
        for (int i = 0; i < centerLine.Length; i++)
        {
            Vector3 origin = origins[0];
            for (int f = starts.Count - 1; f >= 0; f--)
            {
                if (distances[i] >= starts[f])
                {
                    origin = origins[f];
                    break;
                }
            }
            farthest = Mathf.Max(farthest, new Vector2(centerLine[i].x - origin.x, centerLine[i].z - origin.z).magnitude);
        }
        Debug.Log($"[Route] {def.title}: {centerLine.Length} points, {length / 1000f:0.0} km, carriageway {width:0.0} m, " +
                  $"{colliders} colliders, {starts.Count} frames (farthest from its origin {farthest / 1000f:0.0} km) -> {assetPath}.");
        return path;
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
                        // In the holder's space (it sits at the route model's origin).
                        position = route.transform.InverseTransformPoint(new Vector3(spot.x, plot.baseY, spot.y)),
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
    // A section's coarse far terrain (Terrain_Far: the land out to the horizon) also lies under
    // the detailed ground along the road, and where the road runs in a cutting it pokes up
    // through the road and the near ground. So every vertex of it over the near ground (the
    // route's own ground, road and median - their colliders) is sunk 2 m under it: hidden there,
    // and the same as before beyond. A copy of the mesh, saved next to the model (Generated/).
    // Its triangles are mostly ~110 m, but some span kilometers - right over the road, their
    // corners far out where nothing covers them: those near the road are split (to ~100 m)
    // first, so their middles can sink too.
    private const float FarTerrainSplitEdge = 100f;
    private const float FarTerrainSplitReach = 700f; // from the road's center line

    private static void SinkFarTerrain(Transform section, string modelPath, List<Vector3> roadLine, Transform route)
    {
        Transform far = FindDeep(section, "Terrain_Far");
        MeshFilter filter = far != null ? far.GetComponentInChildren<MeshFilter>(true) : null;
        if (filter == null || filter.sharedMesh == null || filter.sharedMesh.subMeshCount != 1)
            return;
        Physics.SyncTransforms();
        Mesh source = filter.sharedMesh;
        Matrix4x4 toWorld = filter.transform.localToWorldMatrix, toLocal = filter.transform.worldToLocalMatrix;

        // The road's points on a 200 m grid, for "how far from the road" (world x/z).
        const float cell = 200f;
        var grid = new Dictionary<Vector2Int, List<Vector2>>();
        foreach (Vector3 p in roadLine)
        {
            var key = new Vector2Int(Mathf.FloorToInt(p.x / cell), Mathf.FloorToInt(p.z / cell));
            if (!grid.TryGetValue(key, out List<Vector2> list))
                grid[key] = list = new List<Vector2>();
            list.Add(new Vector2(p.x, p.z));
        }
        bool NearRoad(Vector3 world, float reach)
        {
            Vector2 at = new Vector2(world.x, world.z);
            int r = Mathf.CeilToInt(reach / cell);
            var key = new Vector2Int(Mathf.FloorToInt(at.x / cell), Mathf.FloorToInt(at.y / cell));
            for (int x = -r; x <= r; x++)
            {
                for (int y = -r; y <= r; y++)
                {
                    if (!grid.TryGetValue(new Vector2Int(key.x + x, key.y + y), out List<Vector2> list))
                        continue;
                    foreach (Vector2 p in list)
                    {
                        if ((p - at).sqrMagnitude < reach * reach)
                            return true;
                    }
                }
            }
            return false;
        }

        // Split: long-edged triangles that come near the road, into four (edge midpoints shared
        // between neighbors), again until short enough.
        var positions = new List<Vector3>(source.vertices);
        Vector2[] sourceUv = source.uv;
        var uvs = sourceUv != null && sourceUv.Length == positions.Count ? new List<Vector2>(sourceUv) : null;
        var midpoints = new Dictionary<long, int>();
        int Midpoint(int a, int b)
        {
            long key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
            if (midpoints.TryGetValue(key, out int index))
                return index;
            index = positions.Count;
            positions.Add((positions[a] + positions[b]) * 0.5f);
            uvs?.Add((uvs[a] + uvs[b]) * 0.5f);
            midpoints[key] = index;
            return index;
        }
        var triangles = new List<int>();
        var pending = new Stack<(int a, int b, int c, int depth)>();
        int[] sourceTriangles = source.triangles;
        for (int t = sourceTriangles.Length - 3; t >= 0; t -= 3)
            pending.Push((sourceTriangles[t], sourceTriangles[t + 1], sourceTriangles[t + 2], 0));
        int split = 0;
        while (pending.Count > 0)
        {
            (int a, int b, int c, int depth) = pending.Pop();
            Vector3 pa = toWorld.MultiplyPoint3x4(positions[a]), pb = toWorld.MultiplyPoint3x4(positions[b]), pc = toWorld.MultiplyPoint3x4(positions[c]);
            float longest = Mathf.Max((pa - pb).magnitude, Mathf.Max((pb - pc).magnitude, (pc - pa).magnitude));
            bool near = depth < 7 && longest > FarTerrainSplitEdge
                        && (NearRoad((pa + pb + pc) / 3f, FarTerrainSplitReach + longest * 0.5f));
            if (!near)
            {
                triangles.Add(a);
                triangles.Add(b);
                triangles.Add(c);
                continue;
            }
            split++;
            int ab = Midpoint(a, b), bc = Midpoint(b, c), ca = Midpoint(c, a);
            pending.Push((a, ab, ca, depth + 1));
            pending.Push((ab, b, bc, depth + 1));
            pending.Push((ca, bc, c, depth + 1));
            pending.Push((ab, bc, ca, depth + 1));
        }
        Vector3[] vertices = positions.ToArray();

        int sunk = 0;
        var covered = new bool[vertices.Length];
        for (int i = 0; i < vertices.Length; i++)
        {
            Vector3 world = toWorld.MultiplyPoint3x4(vertices[i]);
            float lowest = float.MaxValue;
            foreach (RaycastHit hit in Physics.RaycastAll(new Vector3(world.x, world.y + 400f, world.z), Vector3.down, 1200f, ~0, QueryTriggerInteraction.Ignore))
            {
                if (!hit.collider.transform.IsChildOf(route) || hit.collider.name.StartsWith("Terrain_Far"))
                    continue;
                lowest = Mathf.Min(lowest, hit.point.y);
            }
            covered[i] = lowest != float.MaxValue;
            if (lowest == float.MaxValue || world.y < lowest - 2f)
                continue;
            world.y = lowest - 2f;
            vertices[i] = toLocal.MultiplyPoint3x4(world);
            sunk++;
        }
        // Wholly under the near ground (every corner covered): it can't be seen there - and in a
        // cutting, a triangle across the road from its banks to both sides rose over it.
        int dropped = 0;
        var kept = new List<int>(triangles.Count);
        for (int k = 0; k < triangles.Count; k += 3)
        {
            if (covered[triangles[k]] && covered[triangles[k + 1]] && covered[triangles[k + 2]])
            {
                dropped++;
                continue;
            }
            kept.Add(triangles[k]);
            kept.Add(triangles[k + 1]);
            kept.Add(triangles[k + 2]);
        }
        triangles = kept;
        if (sunk == 0 && split == 0 && dropped == 0)
            return;

        string folder = $"{Path.GetDirectoryName(modelPath).Replace('\\', '/')}/Generated";
        if (!AssetDatabase.IsValidFolder(folder))
            AssetDatabase.CreateFolder(Path.GetDirectoryName(modelPath).Replace('\\', '/'), "Generated");
        string assetPath = $"{folder}/{Path.GetFileNameWithoutExtension(modelPath)}_TerrainFar.asset";
        var mesh = new Mesh { name = $"{source.name} (sunk under the road)" };
        mesh.indexFormat = vertices.Length > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
        mesh.vertices = vertices;
        if (uvs != null)
            mesh.SetUVs(0, uvs);
        mesh.SetTriangles(triangles, 0);
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        AssetDatabase.DeleteAsset(assetPath);
        AssetDatabase.CreateAsset(mesh, assetPath);
        filter.sharedMesh = mesh;
        Debug.Log($"[Route] {section.name}: far terrain - {split} triangles split near the road, sunk under the near ground at {sunk} of {vertices.Length} vertices, {dropped} triangles under it dropped -> {assetPath}.");
    }

    // The near ground (and overpass embankments) standing up through the road here and there -
    // where the model's ground follows the land and the road was cut into it: every vertex of
    // theirs that lies under the road's own surfaces (Road_*, the median) and above them is put
    // just under them. Their colliders take the new shape too.
    private static readonly string[] SunkUnderRoadParts = { "Ground", "Ground_Fill", "Overpass_Embankments" };

    private static void SinkUnderRoad(Transform section, string modelPath, Transform route)
    {
        Physics.SyncTransforms();
        int total = 0, meshes = 0;
        foreach (string part in SunkUnderRoadParts)
        {
            Transform node = FindDeep(section, part);
            if (node == null)
                continue;
            int piece = 0;
            foreach (MeshFilter filter in node.GetComponentsInChildren<MeshFilter>(true))
            {
                if (filter.sharedMesh == null || filter.sharedMesh.subMeshCount != 1)
                    continue;
                Mesh source = filter.sharedMesh;
                Matrix4x4 toWorld = filter.transform.localToWorldMatrix, toLocal = filter.transform.worldToLocalMatrix;

                // The road's surface under a point, near its height (not a bridge far over it).
                float RoadUnder(Vector3 world)
                {
                    float road = float.MinValue;
                    foreach (RaycastHit hit in Physics.RaycastAll(new Vector3(world.x, world.y + 60f, world.z), Vector3.down, 120f, ~0, QueryTriggerInteraction.Ignore))
                    {
                        string name = hit.collider.name;
                        if (!hit.collider.transform.IsChildOf(route) || !(name.StartsWith("Road_") || name.StartsWith("Median")))
                            continue;
                        if (Mathf.Abs(hit.point.y - world.y) < 8f && (road == float.MinValue || Mathf.Abs(hit.point.y - world.y) < Mathf.Abs(road - world.y)))
                            road = hit.point.y;
                    }
                    return road;
                }
                bool Pokes(Vector3 world)
                {
                    float road = RoadUnder(world);
                    return road != float.MinValue && world.y > road - 0.02f;
                }

                // Triangles reaching over the road from its banks (corners outside it, the middle
                // over it): split until short, so their middles can go under it too.
                var positions = new List<Vector3>(source.vertices);
                Vector2[] sourceUv = source.uv;
                var uvs = sourceUv != null && sourceUv.Length == positions.Count ? new List<Vector2>(sourceUv) : null;
                var midpoints = new Dictionary<long, int>();
                int Midpoint(int a, int b)
                {
                    long key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
                    if (midpoints.TryGetValue(key, out int index))
                        return index;
                    index = positions.Count;
                    positions.Add((positions[a] + positions[b]) * 0.5f);
                    uvs?.Add((uvs[a] + uvs[b]) * 0.5f);
                    midpoints[key] = index;
                    return index;
                }
                var triangles = new List<int>();
                var pending = new Stack<(int a, int b, int c, int depth)>();
                int[] sourceTriangles = source.triangles;
                for (int k = sourceTriangles.Length - 3; k >= 0; k -= 3)
                    pending.Push((sourceTriangles[k], sourceTriangles[k + 1], sourceTriangles[k + 2], 0));
                int split = 0;
                while (pending.Count > 0)
                {
                    (int a, int b, int c, int depth) = pending.Pop();
                    Vector3 pa = toWorld.MultiplyPoint3x4(positions[a]), pb = toWorld.MultiplyPoint3x4(positions[b]), pc = toWorld.MultiplyPoint3x4(positions[c]);
                    float longest = Mathf.Max((pa - pb).magnitude, Mathf.Max((pb - pc).magnitude, (pc - pa).magnitude));
                    bool over = depth < 6 && longest > 3f && (Pokes((pa + pb + pc) / 3f) || Pokes((pa + pb) * 0.5f) || Pokes((pb + pc) * 0.5f) || Pokes((pc + pa) * 0.5f));
                    if (!over)
                    {
                        triangles.Add(a);
                        triangles.Add(b);
                        triangles.Add(c);
                        continue;
                    }
                    split++;
                    int ab = Midpoint(a, b), bc = Midpoint(b, c), ca = Midpoint(c, a);
                    pending.Push((a, ab, ca, depth + 1));
                    pending.Push((ab, b, bc, depth + 1));
                    pending.Push((ca, bc, c, depth + 1));
                    pending.Push((ab, bc, ca, depth + 1));
                }
                Vector3[] vertices = positions.ToArray();
                int sunk = 0;
                for (int i = 0; i < vertices.Length; i++)
                {
                    Vector3 world = toWorld.MultiplyPoint3x4(vertices[i]);
                    float road = RoadUnder(world);
                    if (road == float.MinValue || world.y < road - 0.02f)
                        continue;
                    world.y = road - 0.06f;
                    vertices[i] = toLocal.MultiplyPoint3x4(world);
                    sunk++;
                }
                if (sunk == 0 && split == 0)
                    continue;
                string folder = $"{Path.GetDirectoryName(modelPath).Replace('\\', '/')}/Generated";
                if (!AssetDatabase.IsValidFolder(folder))
                    AssetDatabase.CreateFolder(Path.GetDirectoryName(modelPath).Replace('\\', '/'), "Generated");
                string assetPath = $"{folder}/{Path.GetFileNameWithoutExtension(modelPath)}_{part}_{piece++}.asset";
                var mesh = new Mesh { name = $"{source.name} (under the road)" };
                mesh.indexFormat = vertices.Length > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
                mesh.vertices = vertices;
                if (uvs != null)
                    mesh.SetUVs(0, uvs);
                mesh.SetTriangles(triangles, 0);
                mesh.RecalculateNormals();
                mesh.RecalculateBounds();
                AssetDatabase.DeleteAsset(assetPath);
                AssetDatabase.CreateAsset(mesh, assetPath);
                filter.sharedMesh = mesh;
                if (filter.TryGetComponent(out MeshCollider collider))
                    collider.sharedMesh = mesh;
                total += sunk;
                meshes++;
            }
        }
        if (total > 0)
            Debug.Log($"[Route] {section.name}: ground under the road at {total} vertices ({meshes} meshes).");
    }

    // The stretches of the route (meters along it, merged) where something of NoStopParts comes
    // into the stops' strip on the right; and where the added lane on the right shoulder runs
    // (its tapers - the ends where it narrows - are no-stop too).
    private static Vector2[] NoStopStretches(Transform route, Vector3[] centerLine, float[] distances, out Vector2[] addedLane)
    {
        const float cell = 50f;
        var grid = new Dictionary<Vector2Int, List<int>>();
        for (int i = 0; i < centerLine.Length; i++)
        {
            var key = new Vector2Int(Mathf.FloorToInt(centerLine[i].x / cell), Mathf.FloorToInt(centerLine[i].z / cell));
            if (!grid.TryGetValue(key, out List<int> list))
                grid[key] = list = new List<int>();
            list.Add(i);
        }

        // Every vertex of 'part' between 'from' and 'to' meters right of the center line: how
        // far along the route it is.
        List<float> Along(string part, float from, float to)
        {
            var found = new List<float>();
            foreach (Transform node in route.GetComponentsInChildren<Transform>(true))
            {
                if (node.name != part)
                    continue;
                foreach (MeshFilter filter in node.GetComponentsInChildren<MeshFilter>(true))
                {
                    if (filter.sharedMesh == null)
                        continue;
                    Matrix4x4 toWorld = filter.transform.localToWorldMatrix;
                    foreach (Vector3 local in filter.sharedMesh.vertices)
                    {
                        Vector3 v = toWorld.MultiplyPoint3x4(local);
                        var key = new Vector2Int(Mathf.FloorToInt(v.x / cell), Mathf.FloorToInt(v.z / cell));
                        int best = -1;
                        float bestDistance = float.MaxValue;
                        for (int x = -2; x <= 2; x++)
                        {
                            for (int y = -2; y <= 2; y++)
                            {
                                if (!grid.TryGetValue(new Vector2Int(key.x + x, key.y + y), out List<int> list))
                                    continue;
                                foreach (int i in list)
                                {
                                    float d = new Vector2(v.x - centerLine[i].x, v.z - centerLine[i].z).sqrMagnitude;
                                    if (d < bestDistance)
                                    {
                                        bestDistance = d;
                                        best = i;
                                    }
                                }
                            }
                        }
                        if (best < 0 || Mathf.Abs(v.y - centerLine[best].y) > 25f)
                            continue;
                        Vector3 dir = centerLine[Mathf.Min(best + 1, centerLine.Length - 1)] - centerLine[Mathf.Max(best - 1, 0)];
                        Vector3 right = Vector3.Cross(Vector3.up, new Vector3(dir.x, 0f, dir.z)).normalized;
                        float side = Vector3.Dot(v - centerLine[best], right);
                        if (side >= from && side <= to)
                            found.Add(distances[best]);
                    }
                }
            }
            return found;
        }

        List<Vector2> Merge(List<Vector2> ranges, float gap)
        {
            ranges.Sort((a, b) => a.x.CompareTo(b.x));
            var merged = new List<Vector2>();
            foreach (Vector2 range in ranges)
            {
                if (merged.Count > 0 && range.x <= merged[merged.Count - 1].y + gap)
                    merged[merged.Count - 1] = new Vector2(merged[merged.Count - 1].x, Mathf.Max(merged[merged.Count - 1].y, range.y));
                else
                    merged.Add(range);
            }
            return merged;
        }

        var blocked = new List<Vector2>();
        string partsFound = "";
        foreach ((string part, float from, float to) in NoStopParts)
        {
            List<float> at = Along(part, from, to);
            if (at.Count > 0)
                partsFound += $"{part} {at.Count}, ";
            foreach (float d in at)
                blocked.Add(new Vector2(d - NoStopMargin, d + NoStopMargin));
        }

        // The added lane: where its vertices are (they come every few meters along it), its
        // full-width part (the tapers trimmed off - and kept clear of stops).
        var lane = new List<Vector2>();
        foreach (float d in Along("Road_Lane_Add_R", 5f, 12.5f))
            lane.Add(new Vector2(d, d));
        var lanes = new List<Vector2>();
        float last = distances[distances.Length - 1];
        foreach (Vector2 range in Merge(lane, 40f))
        {
            // At the route's very start or end it runs on past it: no taper there.
            bool fromStart = range.x < 100f, toEnd = range.y > last - 100f;
            float from = fromStart ? -100f : range.x + AddedLaneTaper;
            float to = toEnd ? last + 100f : range.y - AddedLaneTaper;
            if (!fromStart)
                blocked.Add(new Vector2(range.x - 30f, range.x + AddedLaneTaper));
            if (!toEnd)
                blocked.Add(new Vector2(range.y - AddedLaneTaper, range.y + 30f));
            if (to - from > 60f)
                lanes.Add(new Vector2(from, to));
        }
        addedLane = lanes.ToArray();

        List<Vector2> merged2 = Merge(blocked, 30f);
        string list2 = "";
        foreach (Vector2 range in merged2)
            list2 += $"{range.x / 1000f:0.00}-{range.y / 1000f:0.00} ";
        string laneList = "";
        foreach (Vector2 range in lanes)
            laneList += $"{range.x / 1000f:0.00}-{range.y / 1000f:0.00} ";
        Debug.Log($"[Route] no stops on {merged2.Count} stretches ({partsFound.TrimEnd(',', ' ')}): {list2}");
        Debug.Log($"[Route] added lane on the right on {lanes.Count} stretches: {laneList}");
        return merged2.ToArray();
    }

    // 'after': the section runs on from this point (the last section's end) - the end nearer to
    // it is its start (and the departure marker isn't looked for).
    private static Vector3[] RouteCenterLine(Transform route, out float width, Vector3? after = null)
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

        if (after.HasValue)
        {
            // A later section: exported with its origin at its start (where the last one ended).
            Vector3 start = route.position;
            if (Vector3.Distance(start, center[center.Length - 1]) < Vector3.Distance(start, center[0]))
                System.Array.Reverse(center);
            return center;
        }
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

    // The tachograph: the driving-time recorder on the bus, and its unit in the overhead console
    // over the driver - at the front of the ceiling just behind the windscreen's top, set into
    // the console's underside with its screen turned down to the driver's eye (the Tachograph.glb
    // model in OverheadConsole.glb, or a small black box under a dark housing). The bus is
    // unrotated here: front -X, right (door side) +Z. The dashboard's center console beside the
    // wheel (DashConsole, where the unit used to sit) is the radio's.
    public const string TachographModelPath = "Assets/Models/equipments/Tachograph.glb";
    public const string OverheadConsoleModelPath = "Assets/Models/equipments/OverheadConsole.glb";
    // The conductor's call board (ServiceCallDisplay): under the ceiling just right of the
    // overhead console, facing the seats - the ServiceDisplay.glb model (its 0.56 x 0.22 m screen
    // at Point_Display), or a flat dark panel with a black glass.
    public const string ServiceDisplayModelPath = "Assets/Models/equipments/ServiceDisplay.glb";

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

        // The company name across the back, where it lands on the engine cover, goes on the
        // cover itself - else it's left hanging in the air when the cover slides up.
        BusLivery livery = bus.GetComponent<BusLivery>();
        TextMesh[] signs = livery != null ? (TextMesh[])typeof(BusLivery).GetField("letters", PrivateInstance)?.GetValue(livery) : null;
        if (signs != null)
        {
            Bounds coverBounds = CombinedRendererBounds(engineHatch.gameObject, null);
            coverBounds.Expand(new Vector3(0.1f, 0f, 0f));
            foreach (TextMesh sign in signs)
            {
                // Only the back one (the sides face along Z).
                if (sign == null || Mathf.Abs(Vector3.Dot(sign.transform.forward, busTransform.right)) < 0.7f)
                    continue;
                Vector3 p = sign.transform.position;
                bool onCover = p.y > coverBounds.min.y && p.y < coverBounds.max.y
                               && p.z > coverBounds.min.z && p.z < coverBounds.max.z
                               && Mathf.Abs(p.x - coverBounds.max.x) < 0.12f;
                if (onCover)
                    sign.transform.SetParent(engineHatch, true);
                Debug.Log($"[Livery] back sign {(onCover ? "on the engine cover" : "on the body")} (cover {coverBounds.min:F2}..{coverBounds.max:F2}, sign {p:F2}).");
            }
        }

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
        MountHatchDetails(busTransform, hatches);
        Debug.Log($"[Hatches] {hatches.Count} hatches: {string.Join(", ", hatches.ConvertAll(h => h.name))}; bays {string.Join(",", bayOf)}; engine {(hasEngine ? "model" : "placeholder space")}.");
    }

    // Details modeled on a hatch but in the body's own meshes - the amber side markers on the bay
    // doors, the plate and tail-lamp pieces on the engine cover - would hang in the air with the
    // hatch up. Their triangles lying on a hatch's outer face are cut out of the body mesh into a
    // piece riding on the hatch. The meshes go to HatchDetailsAssetPath (rebuilt every setup).
    // A model whose details are already children of their hatch has nothing to move.
    private static string HatchDetailsAssetPath => CurrentBusModel == "Bus_Big"
        ? "Assets/Models/busses/Generated/BusHatchDetails.asset"
        : $"Assets/Models/busses/Generated/{CurrentBusModel}_HatchDetails.asset";
    private static readonly string[] BodyFixedPrefixes =
    {
        "Bus_Body", "Bus_Glass", "Int_", "Engine_", "WheelWells", "Door_", "Seat", "Steering", "Gauge", "BayDoor", EngineHatchName,
    };

    private static void MountHatchDetails(Transform busTransform, List<Transform> hatches)
    {
        // Each hatch's outer face (world = bus axes here): its outline, from just inside its
        // inner face to 10 cm out from it, on its thinnest axis.
        var regions = new List<(Transform hatch, Bounds slab)>();
        Bounds body = CombinedRendererBounds(busTransform.gameObject, null);
        foreach (Transform hatch in hatches)
        {
            Bounds b = CombinedRendererBounds(hatch.gameObject, null);
            int axis = b.size.x <= b.size.y && b.size.x <= b.size.z ? 0 : b.size.y <= b.size.z ? 1 : 2;
            float sign = Mathf.Sign(b.center[axis] - body.center[axis]);
            Vector3 min = b.min + Vector3.one * 0.005f, max = b.max - Vector3.one * 0.005f;
            float inner = sign > 0f ? b.min[axis] : b.max[axis];
            min[axis] = sign > 0f ? inner - 0.01f : inner - 0.10f;
            max[axis] = sign > 0f ? inner + 0.10f : inner + 0.01f;
            var slab = new Bounds();
            slab.SetMinMax(min, max);
            regions.Add((hatch, slab));
        }

        var meshes = new List<Mesh>();
        int moved = 0;
        foreach (MeshFilter filter in busTransform.GetComponentsInChildren<MeshFilter>(true))
        {
            Mesh mesh = filter.sharedMesh;
            if (mesh == null || AssetDatabase.GetAssetPath(mesh) != BusModelPath)
                continue;
            if (hatches.Exists(h => filter.transform.IsChildOf(h)) || System.Array.Exists(BodyFixedPrefixes, p => filter.name.StartsWith(p)))
                continue;
            Renderer renderer = filter.GetComponent<Renderer>();
            if (renderer == null)
                continue;

            Vector3[] vertices = mesh.vertices;
            Mesh remainder = null;
            for (int sub = 0; sub < mesh.subMeshCount; sub++)
            {
                int[] triangles = mesh.GetTriangles(sub);
                var keep = new List<int>(triangles.Length);
                var pieces = new Dictionary<int, List<int>>();
                for (int t = 0; t < triangles.Length; t += 3)
                {
                    int region = -1;
                    for (int r = 0; r < regions.Count && region < 0; r++)
                    {
                        bool inside = true;
                        for (int k = 0; k < 3 && inside; k++)
                            inside = regions[r].slab.Contains(filter.transform.TransformPoint(vertices[triangles[t + k]]));
                        if (inside)
                            region = r;
                    }
                    List<int> target = keep;
                    if (region >= 0 && !pieces.TryGetValue(region, out target))
                        pieces[region] = target = new List<int>();
                    target.Add(triangles[t]);
                    target.Add(triangles[t + 1]);
                    target.Add(triangles[t + 2]);
                }
                if (pieces.Count == 0)
                    continue;

                if (remainder == null)
                {
                    remainder = Object.Instantiate(mesh);
                    remainder.name = $"{filter.name}_Body";
                    meshes.Add(remainder);
                }
                remainder.SetTriangles(keep, sub);
                Material material = sub < renderer.sharedMaterials.Length ? renderer.sharedMaterials[sub] : renderer.sharedMaterial;
                foreach (var piece in pieces)
                {
                    Transform hatch = regions[piece.Key].hatch;
                    Mesh pieceMesh = Object.Instantiate(mesh);
                    pieceMesh.name = $"{filter.name}_{sub}_On{hatch.name}";
                    pieceMesh.subMeshCount = 1;
                    pieceMesh.SetTriangles(piece.Value, 0);
                    pieceMesh.RecalculateBounds();
                    meshes.Add(pieceMesh);

                    GameObject pieceObject = new GameObject(pieceMesh.name);
                    pieceObject.transform.SetParent(hatch, false);
                    pieceObject.transform.SetPositionAndRotation(filter.transform.position, filter.transform.rotation);
                    Vector3 hatchScale = hatch.lossyScale;
                    Vector3 filterScale = filter.transform.lossyScale;
                    pieceObject.transform.localScale = new Vector3(filterScale.x / hatchScale.x, filterScale.y / hatchScale.y, filterScale.z / hatchScale.z);
                    pieceObject.AddComponent<MeshFilter>().sharedMesh = pieceMesh;
                    pieceObject.AddComponent<MeshRenderer>().sharedMaterial = material;
                    moved += piece.Value.Count / 3;
                }
            }
            if (remainder != null)
            {
                remainder.RecalculateBounds();
                filter.sharedMesh = remainder;
            }
        }

        AssetDatabase.DeleteAsset(HatchDetailsAssetPath);
        if (meshes.Count > 0)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(HatchDetailsAssetPath));
            AssetDatabase.CreateAsset(meshes[0], HatchDetailsAssetPath);
            for (int i = 1; i < meshes.Count; i++)
                AssetDatabase.AddObjectToAsset(meshes[i], HatchDetailsAssetPath);
            AssetDatabase.SaveAssets();
        }
        Debug.Log($"[Hatches] {moved} detail triangles mounted on their hatches ({meshes.Count} meshes).");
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
        // Under the galley's front end, wherever the model has its galley (Bus_Big's starts
        // 3 cm behind the opening; the others' sit further forward or back) - at a fixed spot
        // it ended up inside the stairs or a wall on most of the fleet.
        Vector3 opening = DepotOpeningLocal;
        Transform galley = busTransform.Find(GalleyName);
        if (galley != null && galley.GetComponentInChildren<Renderer>() != null)
        {
            Bounds g = CombinedRendererBounds(galley.gameObject, null);
            float galleyFront = float.MaxValue;
            foreach (Vector3 corner in new[] { g.min, g.max, new Vector3(g.min.x, g.min.y, g.max.z), new Vector3(g.max.x, g.min.y, g.min.z) })
                galleyFront = Mathf.Min(galleyFront, busTransform.InverseTransformPoint(corner).x);
            opening.x = galleyFront - 0.03f;
        }
        depot.transform.SetPositionAndRotation(busTransform.TransformPoint(opening),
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
            Font font = UiTheme.Font;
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
        Transform busTransform = bus.transform;
        Vector3 lossy = busTransform.lossyScale;
        Vector3 unscale = new Vector3(1f / lossy.x, 1f / lossy.y, 1f / lossy.z);

        // The dashboard's center console, 0.7 m right of the wheel (clear of its rim): an anchor
        // there for the radio (SetupBusRadioAndLivery), turned to the driver.
        Vector3 consoleSpot = DashboardConsoleSpot(busTransform, steeringWheel, out Vector3 toDriverFlat);
        Transform dashConsole = CreateBusPoint(busTransform, "DashConsole", consoleSpot);
        dashConsole.rotation = Quaternion.LookRotation(toDriverFlat, Vector3.up);

        // The overhead console: at the front of the ceiling over the driver, hanging just behind
        // the windscreen's top - the model, or a dark housing. The unit is set into its underside
        // at the back, turned down at the driver's eye.
        Vector3 eyeLocal = DriverEyeLocal(busTransform, steeringWheel);
        Vector3 eye = busTransform.TransformPoint(eyeLocal);
        FrontCeilingLocal(busTransform, eyeLocal, eyeLocal.z, out float frontX, out float ceilingY);
        GameObject console = new GameObject("OverheadConsole");
        console.transform.SetParent(busTransform, false);
        console.transform.SetPositionAndRotation(busTransform.TransformPoint(new Vector3(frontX + 0.28f, ceilingY, eyeLocal.z)),
            Quaternion.LookRotation(busTransform.right, Vector3.up)); // +Z to the rear: at the driver
        console.transform.localScale = unscale;
        Transform mount = null;
        GameObject consoleModel = AssetDatabase.LoadAssetAtPath<GameObject>(OverheadConsoleModelPath);
        if (consoleModel != null)
        {
            // Its origin is the middle of its top (on the ceiling); Point_Tachograph is where the
            // unit's middle goes, posed as the unit is to sit (its +Z the screen's way).
            GameObject instance = (GameObject)PrefabUtility.InstantiatePrefab(consoleModel, console.transform);
            instance.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
            foreach (Collider collider in instance.GetComponentsInChildren<Collider>(true))
                Object.DestroyImmediate(collider);
            mount = FindDeep(instance.transform, "Point_Tachograph");
        }
        else
        {
            GameObject housing = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Object.DestroyImmediate(housing.GetComponent<Collider>());
            housing.name = "Housing";
            housing.transform.SetParent(console.transform, false);
            housing.transform.localPosition = new Vector3(0f, -0.07f, 0f); // its top a hair into the ceiling
            housing.transform.localScale = new Vector3(0.46f, 0.16f, 0.34f);
            housing.GetComponent<Renderer>().sharedMaterial = GetOrCreateLitMaterial("Tachograph_Body", new Color(0.05f, 0.05f, 0.06f));
        }
        Vector3 unitCenter;
        Quaternion unitRotation;
        if (mount != null)
        {
            unitCenter = mount.position;
            unitRotation = mount.rotation;
        }
        else
        {
            // Half set into the housing's rear bottom edge, its screen out below it, turned down
            // at the eye (25-45 degrees).
            unitCenter = console.transform.TransformPoint(new Vector3(0f, -0.15f, 0.17f));
            unitRotation = TurnedDownAt(unitCenter, eye, 25f, 45f);
        }

        GameObject unit = new GameObject("Tachograph");
        unit.transform.SetParent(busTransform, false);
        unit.transform.SetPositionAndRotation(unitCenter, unitRotation); // the unit's middle, +Z at the driver
        unit.transform.localScale = unscale;

        // The screen text: at the model's Point_Display, or on the box's face. A TextMesh reads
        // from its -Z side, so it's turned round to face the driver.
        Vector3 screen = new Vector3(0f, 0f, 0.0745f);
        GameObject model = AssetDatabase.LoadAssetAtPath<GameObject>(TachographModelPath);
        if (model != null)
        {
            GameObject instance = (GameObject)PrefabUtility.InstantiatePrefab(model, unit.transform);
            instance.transform.SetLocalPositionAndRotation(new Vector3(0f, -0.0375f, 0f), Quaternion.identity); // its origin is its bottom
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
            box.transform.localScale = new Vector3(0.21f, 0.075f, 0.147f);
            box.GetComponent<Renderer>().sharedMaterial = GetOrCreateLitMaterial("Tachograph_Body", new Color(0.05f, 0.05f, 0.06f));
        }

        GameObject textObj = new GameObject("Display");
        textObj.transform.SetParent(unit.transform, false);
        textObj.transform.SetLocalPositionAndRotation(screen + new Vector3(0f, 0f, 0.002f), Quaternion.Euler(0f, 180f, 0f));
        Font font = UiTheme.Font;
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
        Debug.Log($"[Tachograph] in the overhead console ({(consoleModel != null ? "model" : "housing")}), {(mount != null ? "at Point_Tachograph" : "turned down at the eye")}.");
    }

    // The conductor's call board over the front of the cabin: a screen under the ceiling just
    // right of the driver's overhead console, facing the seats and tilted down a little - the
    // model, or a flat dark panel with a black glass. Its rows (the seat's number, an arrow,
    // what's wanted) and its scroll bar are laid out on the screen here; ServiceCallDisplay
    // lights and scrolls them.
    private static void SetupServiceCallDisplay(GameObject bus, Transform steeringWheel)
    {
        ServiceCallDisplay board = bus.GetComponent<ServiceCallDisplay>() ?? bus.AddComponent<ServiceCallDisplay>();
        if (steeringWheel == null)
            return;
        Transform busTransform = bus.transform;
        Vector3 lossy = busTransform.lossyScale;
        Vector3 unscale = new Vector3(1f / lossy.x, 1f / lossy.y, 1f / lossy.z);
        Vector3 eye = DriverEyeLocal(busTransform, steeringWheel);
        float z = eye.z + 0.57f; // past the overhead console's side: its half width, a gap, half its own
        FrontCeilingLocal(busTransform, eye, z, out float frontX, out float ceilingY);
        // The panel's middle, its top just under the ceiling. The seats are to the rear (+X) and
        // below; the text reads from the pivot's -Z side, so +Z points the other way, 12 degrees
        // up from level.
        Vector3 center = busTransform.TransformPoint(new Vector3(frontX + 0.32f, ceilingY - 0.15f, z));
        Vector3 toSeats = (busTransform.right * Mathf.Cos(12f * Mathf.Deg2Rad) - Vector3.up * Mathf.Sin(12f * Mathf.Deg2Rad)).normalized;
        GameObject pivot = new GameObject("ServiceDisplay");
        pivot.transform.SetParent(busTransform, false);
        pivot.transform.SetPositionAndRotation(center, Quaternion.LookRotation(-toSeats, Vector3.up));
        pivot.transform.localScale = unscale;

        Vector3 screen = new Vector3(0f, 0f, -0.027f);
        GameObject model = AssetDatabase.LoadAssetAtPath<GameObject>(ServiceDisplayModelPath);
        if (model != null)
        {
            // Its origin is the middle of its top (on the ceiling), its screen on its +Z side -
            // turned round here, the seats being on the pivot's -Z side.
            GameObject instance = (GameObject)PrefabUtility.InstantiatePrefab(model, pivot.transform);
            instance.transform.SetLocalPositionAndRotation(new Vector3(0f, 0.15f, 0f), Quaternion.Euler(0f, 180f, 0f));
            foreach (Collider collider in instance.GetComponentsInChildren<Collider>(true))
                Object.DestroyImmediate(collider);
            Transform point = FindDeep(instance.transform, "Point_Display");
            if (point != null)
                screen = pivot.transform.InverseTransformPoint(point.position);
        }
        else
        {
            GameObject panel = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Object.DestroyImmediate(panel.GetComponent<Collider>());
            panel.name = "Panel";
            panel.transform.SetParent(pivot.transform, false);
            panel.transform.localScale = new Vector3(0.62f, 0.28f, 0.05f);
            panel.GetComponent<Renderer>().sharedMaterial = GetOrCreateLitMaterial("CallDisplay_Body", new Color(0.09f, 0.09f, 0.1f));
            GameObject glass = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Object.DestroyImmediate(glass.GetComponent<Collider>());
            glass.name = "Glass";
            glass.transform.SetParent(pivot.transform, false);
            glass.transform.localPosition = new Vector3(0f, 0f, -0.025f);
            glass.transform.localScale = new Vector3(0.56f, 0.22f, 0.004f);
            glass.GetComponent<Renderer>().sharedMaterial = GetOrCreateLitMaterial("CallDisplay_Glass", new Color(0.02f, 0.02f, 0.025f));
        }

        // Six rows down the screen (ServiceCallDisplay.Rows), 3.4 cm apart, with a seventh under
        // the bottom edge that scrolls in: the seat's number ending at one column, the arrow,
        // what's wanted starting at the next - 3.2 cm letters. Down the right edge the scroll
        // bar's track and thumb (unit squares, their meshes made at run time, sized by scale).
        Font font = UiTheme.Font;
        int rowCount = ServiceCallDisplay.Rows + 1;
        var seats = new TextMesh[rowCount];
        var arrows = new MeshRenderer[rowCount];
        var wants = new TextMesh[rowCount];
        float front = screen.z - 0.002f;
        float topY = screen.y + (ServiceCallDisplay.Rows - 1) * 0.5f * ServiceCallDisplay.RowPitch;
        for (int i = 0; i < rowCount; i++)
        {
            float y = topY - i * ServiceCallDisplay.RowPitch;
            seats[i] = BoardText(pivot.transform, $"Seat_{i + 1}", new Vector3(screen.x - 0.175f, y, front), TextAnchor.MiddleRight, font);
            arrows[i] = BoardLed(pivot.transform, $"Arrow_{i + 1}", new Vector3(screen.x - 0.145f, y, front), Vector3.one * 0.8f, "CallDisplay_Led", ServiceCallDisplay.Led);
            wants[i] = BoardText(pivot.transform, $"Want_{i + 1}", new Vector3(screen.x - 0.115f, y, front), TextAnchor.MiddleLeft, font);
        }
        float barHeight = (ServiceCallDisplay.Rows - 1) * ServiceCallDisplay.RowPitch + ServiceCallDisplay.LetterSize;
        Vector3 barAt = new Vector3(screen.x + 0.262f, screen.y, front);
        Color trackColor = new Color(ServiceCallDisplay.Led.r * 0.28f, ServiceCallDisplay.Led.g * 0.28f, ServiceCallDisplay.Led.b * 0.28f);
        MeshRenderer track = BoardLed(pivot.transform, "ScrollTrack", barAt, new Vector3(0.006f, barHeight, 1f), "CallDisplay_Track", trackColor);
        MeshRenderer thumb = BoardLed(pivot.transform, "ScrollThumb", barAt, new Vector3(0.006f, barHeight * 0.5f, 1f), "CallDisplay_Led", ServiceCallDisplay.Led);
        var type = typeof(ServiceCallDisplay);
        type.GetField("seats", PrivateInstance)?.SetValue(board, seats);
        type.GetField("arrows", PrivateInstance)?.SetValue(board, arrows);
        type.GetField("wants", PrivateInstance)?.SetValue(board, wants);
        type.GetField("scrollTrack", PrivateInstance)?.SetValue(board, track);
        type.GetField("scrollThumb", PrivateInstance)?.SetValue(board, thumb);
        Debug.Log($"[Call display] {(model != null ? "model" : "placeholder panel")} under the front of the ceiling, {ServiceCallDisplay.Rows} rows + 1 scrolling in, scroll bar.");
    }

    // A lit shape on the board (an arrow, the scroll bar's parts): an empty mesh filter -
    // ServiceCallDisplay gives it its mesh and its blended LED material at run time - with a
    // lit material of the colour so it reads in the editor too.
    private static MeshRenderer BoardLed(Transform pivot, string name, Vector3 local, Vector3 scale, string materialName, Color color)
    {
        GameObject shape = new GameObject(name);
        shape.transform.SetParent(pivot, false);
        shape.transform.localPosition = local;
        shape.transform.localScale = scale;
        shape.AddComponent<MeshFilter>();
        MeshRenderer renderer = shape.AddComponent<MeshRenderer>();
        renderer.sharedMaterial = GetOrCreateLitMaterial(materialName, color);
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        return renderer;
    }

    private static TextMesh BoardText(Transform pivot, string name, Vector3 local, TextAnchor anchor, Font font)
    {
        GameObject textObj = new GameObject(name);
        textObj.transform.SetParent(pivot, false);
        textObj.transform.localPosition = local;
        TextMesh text = textObj.AddComponent<TextMesh>();
        text.font = font;
        text.fontSize = 64;
        text.fontStyle = FontStyle.Bold;
        text.characterSize = ServiceCallDisplay.LetterSize / (text.fontSize * 0.1f); // 3.2 cm letters
        text.anchor = anchor;
        text.alignment = anchor == TextAnchor.MiddleRight ? TextAlignment.Right : TextAlignment.Left;
        text.color = ServiceCallDisplay.Led;
        text.text = "";
        textObj.GetComponent<MeshRenderer>().sharedMaterial = font.material;
        return text;
    }

    // The driver's eye, bus space: Point_DriverEye, or a guess over the wheel.
    private static Vector3 DriverEyeLocal(Transform busTransform, Transform steeringWheel)
    {
        Transform eye = FindDeep(busTransform, "Point_DriverEye");
        Vector3 world = eye != null ? eye.position : steeringWheel.position + busTransform.right * 0.45f + Vector3.up * 0.4f;
        return busTransform.InverseTransformPoint(world);
    }

    // The front of the cabin's ceiling, bus space: where the windscreen's top edge is (x, from
    // the glass's vertices about its middle) and how high the ceiling's underside is 0.3 m
    // behind it at 'z' (the ceiling's vertices around there) - the overhead gear hangs just
    // behind the glass, under the ceiling. Guessed from the eye without the parts.
    private static void FrontCeilingLocal(Transform busTransform, Vector3 eye, float z, out float frontX, out float ceilingY)
    {
        frontX = eye.x - 0.6f;
        ceilingY = eye.y + 0.75f;
        var glass = new List<Vector3>();
        Transform shield = FindDeep(busTransform, "Bus_Glass_Windshield");
        if (shield != null)
        {
            foreach (MeshFilter filter in shield.GetComponentsInChildren<MeshFilter>(true))
                AddLocalVertices(busTransform, filter, glass);
        }
        // Only the glass ahead of the driver: the model's windscreen mesh carries the rear window
        // too, whose top edge stands higher - the first build put the overhead gear at the back.
        glass.RemoveAll(v => v.x > eye.x - 0.15f);
        if (glass.Count > 0)
        {
            float minZ = float.MaxValue, maxZ = float.MinValue;
            foreach (Vector3 v in glass)
            {
                minZ = Mathf.Min(minZ, v.z);
                maxZ = Mathf.Max(maxZ, v.z);
            }
            float midZ = (minZ + maxZ) * 0.5f;
            float top = float.MinValue;
            foreach (Vector3 v in glass)
            {
                if (Mathf.Abs(v.z - midZ) < 0.5f)
                    top = Mathf.Max(top, v.y);
            }
            float sumX = 0f;
            int n = 0;
            foreach (Vector3 v in glass)
            {
                if (Mathf.Abs(v.z - midZ) < 0.5f && v.y > top - 0.08f)
                {
                    sumX += v.x;
                    n++;
                }
            }
            float edgeX = n > 0 ? sumX / n : float.NaN;
            if (n > 0 && top > eye.y + 0.2f && top < eye.y + 1.5f && edgeX < eye.x - 0.2f && edgeX > eye.x - 1.6f)
            {
                frontX = edgeX;
                ceilingY = Mathf.Max(top, eye.y + 0.55f);
            }
        }
        var ceiling = new List<Vector3>();
        foreach (MeshFilter filter in busTransform.GetComponentsInChildren<MeshFilter>(true))
        {
            if (filter.name.StartsWith("Int_Ceiling"))
                AddLocalVertices(busTransform, filter, ceiling);
        }
        float queryX = frontX + 0.3f;
        float lowest = float.MaxValue;
        foreach (Vector3 v in ceiling)
        {
            if (Mathf.Abs(v.x - queryX) < 0.3f && Mathf.Abs(v.z - z) < 0.3f)
                lowest = Mathf.Min(lowest, v.y);
        }
        if (lowest < float.MaxValue && lowest > eye.y + 0.35f && lowest < eye.y + 1.6f)
            ceilingY = lowest;
    }

    private static void AddLocalVertices(Transform busTransform, MeshFilter filter, List<Vector3> into)
    {
        Mesh mesh = filter != null ? filter.sharedMesh : null;
        if (mesh == null)
            return;
        Transform node = filter.transform;
        foreach (Vector3 v in mesh.vertices)
            into.Add(busTransform.InverseTransformPoint(node.TransformPoint(v)));
    }

    // Facing 'at' from 'from' (+Z that way), tilted down by between the two angles (degrees).
    private static Quaternion TurnedDownAt(Vector3 from, Vector3 at, float minPitch, float maxPitch)
    {
        Vector3 to = at - from;
        Vector3 flat = new Vector3(to.x, 0f, to.z);
        float yaw = flat.sqrMagnitude > 1e-6f ? Quaternion.LookRotation(flat, Vector3.up).eulerAngles.y : 0f;
        float pitch = Mathf.Clamp(Mathf.Atan2(-to.y, flat.magnitude) * Mathf.Rad2Deg, minPitch, maxPitch);
        return Quaternion.Euler(pitch, yaw, 0f);
    }

    // On top of the dashboard piece nearest a spot 0.7 m right of the wheel (the center
    // console, clear of the wheel's rim), worked out from the dashboard's collider boxes - and
    // the level way from there to the driver's eye.
    private static Vector3 DashboardConsoleSpot(Transform busTransform, Transform steeringWheel, out Vector3 toDriver)
    {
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
        Transform eye = FindDeep(busTransform, "Point_DriverEye");
        toDriver = (eye != null ? eye.position : steeringWheel.position + busTransform.right) - spot;
        toDriver.y = 0f;
        return spot;
    }

    // The analog instruments behind the wheel (DashboardGauges): the model's needles
    // (Gauge_Needle_Speed / _Rpm / _Boost, each pivoting at its dial's center, resting straight
    // up), or a placeholder cluster set where the driver sees it over the wheel. Each needle
    // turns about its thinnest axis, the one facing the driver. Also the cockpit camera's eye.
    private static readonly (string needle, float min, float max, float[] labels, float labelScale, string unit)[] GaugeDials =
    {
        ("Gauge_Needle_Rpm", 0f, 3000f, new[] { 0f, 5f, 10f, 15f, 20f, 25f, 30f }, 100f, "x100 1/min"),
        ("Gauge_Needle_Speed", 0f, 160f, new[] { 0f, 20f, 40f, 60f, 80f, 100f, 120f, 140f, 160f }, 1f, "km/h"),
        ("Gauge_Needle_Boost", 0f, 3f, new[] { 0f, 1f, 2f, 3f }, 1f, "bar"),
    };

    private static void SetupGauges(GameObject bus, Transform steeringWheel)
    {
        Transform busTransform = bus.transform;
        Vehicle vehicle = bus.GetComponent<Vehicle>();
        Transform eye = FindDeep(busTransform, "Point_DriverEye");
        if (vehicle != null && eye != null)
            typeof(Vehicle).GetField("driverEye", PrivateInstance)?.SetValue(vehicle, eye);
        Vector3 eyePosition = eye != null ? eye.position
            : steeringWheel != null ? steeringWheel.position + busTransform.right * 0.45f + Vector3.up * 0.4f : busTransform.position;

        DashboardGauges gauges = bus.GetComponent<DashboardGauges>() ?? bus.AddComponent<DashboardGauges>();
        var needles = new Transform[GaugeDials.Length];
        bool fromModel = true;
        for (int i = 0; i < GaugeDials.Length; i++)
        {
            needles[i] = FindDeep(busTransform, GaugeDials[i].needle);
            fromModel &= needles[i] != null;
        }
        if (!fromModel && steeringWheel != null)
            needles = BuildPlaceholderCluster(busTransform, steeringWheel, eyePosition);
        if (fromModel)
            LowerGaugeCluster(busTransform, eyePosition, steeringWheel);

        string[] fields = { "rpm", "speed", "boost" };
        for (int i = 0; i < GaugeDials.Length; i++)
        {
            if (needles[i] == null)
                continue;
            var gauge = new DashboardGauges.Gauge
            {
                needle = needles[i],
                axis = NeedleAxis(needles[i], eyePosition),
                min = GaugeDials[i].min,
                max = GaugeDials[i].max,
            };
            typeof(DashboardGauges).GetField(fields[i], PrivateInstance)?.SetValue(gauges, gauge);
        }
        Debug.Log($"[Gauges] {(fromModel ? "model needles" : "placeholder cluster")}, eye {(eye != null ? "Point_DriverEye" : "estimated")}.");
    }

    // The model's cluster stands on legs with its top only ~5 cm under the driver's eye, up in
    // the windscreen over the road. Down, with everything on its face (the needles and warning
    // lamps are separate parts at the bus's root), so its top sits this far under the eye.
    private const float ClusterTopUnderEye = 0.13f;

    private static void LowerGaugeCluster(Transform busTransform, Vector3 eyePosition, Transform steeringWheel)
    {
        Transform cluster = FindDeep(busTransform, "Gauge_Cluster");
        if (cluster == null)
            return;
        Bounds face = CombinedRendererBounds(cluster.gameObject, null);
        float drop = face.max.y - (eyePosition.y - ClusterTopUnderEye);
        if (drop <= 0.005f)
            return;
        face.Expand(0.02f);
        var parts = new List<Transform> { cluster };
        foreach (Transform part in busTransform)
        {
            if (part == cluster || !(part.name.StartsWith("Gauge_") || part.name.StartsWith("Lamp_")))
                continue;
            Renderer renderer = part.GetComponentInChildren<Renderer>();
            if (renderer != null && face.Contains(renderer.bounds.center))
                parts.Add(part);
        }
        foreach (Transform part in parts)
            part.position -= busTransform.up * drop;

        // Lowered, it would meet the top of the steering wheel's rim: forward (local -X), just
        // clear of the wheel's front edge, wherever the two share a height.
        float forward = 0f;
        if (steeringWheel != null)
        {
            Bounds wheel = CombinedRendererBounds(steeringWheel.gameObject, null);
            Bounds lowered = CombinedRendererBounds(cluster.gameObject, null);
            if (lowered.min.y < wheel.max.y)
                forward = Mathf.Max(0f, lowered.max.x - (wheel.min.x - 0.02f));
            foreach (Transform part in parts)
                part.position -= busTransform.right * forward;
        }
        Debug.Log($"[Gauges] cluster lowered {drop * 100f:0} cm and moved {forward * 100f:0} cm forward ({parts.Count} parts), top {ClusterTopUnderEye * 100f:0} cm under the eye.");
    }

    // The needle's thinnest local axis (the dial's normal), pointing at the driver.
    private static Vector3 NeedleAxis(Transform needle, Vector3 eyePosition)
    {
        Bounds local = new Bounds(Vector3.zero, Vector3.zero);
        bool any = false;
        foreach (MeshFilter filter in needle.GetComponentsInChildren<MeshFilter>(true))
        {
            if (filter.sharedMesh == null)
                continue;
            Bounds mesh = filter.sharedMesh.bounds;
            for (int c = 0; c < 8; c++)
            {
                Vector3 corner = mesh.center + Vector3.Scale(mesh.extents, new Vector3((c & 1) == 0 ? -1 : 1, (c & 2) == 0 ? -1 : 1, (c & 4) == 0 ? -1 : 1));
                Vector3 point = needle.InverseTransformPoint(filter.transform.TransformPoint(corner));
                if (any)
                    local.Encapsulate(point);
                else
                    local = new Bounds(point, Vector3.zero);
                any = true;
            }
        }
        Vector3 size = Vector3.Scale(local.size, needle.lossyScale);
        Vector3 axis = size.x <= size.y && size.x <= size.z ? Vector3.right : size.y <= size.z ? Vector3.up : Vector3.forward;
        Vector3 toEye = needle.InverseTransformDirection(eyePosition - needle.position);
        return Vector3.Dot(axis, toEye) >= 0f ? axis : -axis;
    }

    // Three dials in a dark housing - tachometer, speedometer, the small boost gauge between
    // them - on the dashboard where the driver's line of sight over the wheel's hub meets it.
    // Cluster space: +Z away from the driver, +X to the driver's right, dial faces on -Z.
    private static Transform[] BuildPlaceholderCluster(Transform busTransform, Transform steeringWheel, Vector3 eyePosition)
    {
        Vector3 wheel = steeringWheel.position;
        Vector3 aim = wheel + busTransform.up * 0.25f;
        Vector3 direction = (aim - eyePosition).normalized;
        float reach = Vector3.Distance(eyePosition, aim) + 0.2f;

        // Where that line meets the dashboard (its collider boxes), a little in front of it.
        foreach (BoxCollider box in busTransform.GetComponentsInChildren<BoxCollider>(true))
        {
            if (box.name != "Int_Dashboard")
                continue;
            Vector3 localOrigin = box.transform.InverseTransformPoint(eyePosition);
            Vector3 localDirection = box.transform.InverseTransformDirection(direction).normalized;
            if (new Bounds(box.center, box.size).IntersectRay(new Ray(localOrigin, localDirection), out float hit))
            {
                float distance = Vector3.Distance(eyePosition, box.transform.TransformPoint(localOrigin + localDirection * hit));
                if (distance > Vector3.Distance(eyePosition, wheel) - 0.05f)
                    reach = Mathf.Min(reach, distance - 0.01f);
            }
        }
        Vector3 center = eyePosition + direction * reach;

        GameObject cluster = new GameObject("GaugeCluster");
        cluster.transform.SetParent(busTransform, false);
        Vector3 up = Vector3.ProjectOnPlane(busTransform.up, direction).normalized;
        cluster.transform.SetPositionAndRotation(center, Quaternion.LookRotation(direction, up));
        Vector3 lossy = busTransform.lossyScale;
        cluster.transform.localScale = new Vector3(1f / lossy.x, 1f / lossy.y, 1f / lossy.z);

        Material housing = GetOrCreateLitMaterial("Gauge_Housing", new Color(0.04f, 0.04f, 0.045f));
        Material face = GetOrCreateLitMaterial("Gauge_Face", new Color(0.02f, 0.02f, 0.025f));
        Material marks = GetOrCreateLitMaterial("Gauge_Marks", new Color(0.92f, 0.92f, 0.88f));
        Material red = GetOrCreateLitMaterial("Gauge_Red", new Color(0.85f, 0.08f, 0.05f));
        Material needleMat = GetOrCreateLitMaterial("Gauge_Needle", new Color(1f, 0.35f, 0.05f));

        GameObject back = GameObject.CreatePrimitive(PrimitiveType.Cube);
        Object.DestroyImmediate(back.GetComponent<Collider>());
        back.name = "Housing";
        back.transform.SetParent(cluster.transform, false);
        back.transform.localPosition = new Vector3(0f, 0f, 0.02f);
        back.transform.localScale = new Vector3(0.5f, 0.2f, 0.03f);
        back.GetComponent<Renderer>().sharedMaterial = housing;

        Vector3[] dialCenters = { new Vector3(-0.13f, 0f, 0f), new Vector3(0.13f, 0f, 0f), new Vector3(0f, -0.035f, 0f) };
        float[] radii = { 0.085f, 0.085f, 0.042f };
        Font font = UiTheme.Font;
        var needles = new Transform[GaugeDials.Length];
        for (int i = 0; i < GaugeDials.Length; i++)
        {
            float r = radii[i];
            Transform dial = new GameObject(GaugeDials[i].needle.Replace("Needle", "Dial")).transform;
            dial.SetParent(cluster.transform, false);
            dial.localPosition = dialCenters[i];

            GameObject disc = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            Object.DestroyImmediate(disc.GetComponent<Collider>());
            disc.name = "Face";
            disc.transform.SetParent(dial, false);
            disc.transform.SetLocalPositionAndRotation(new Vector3(0f, 0f, 0.002f), Quaternion.Euler(90f, 0f, 0f));
            disc.transform.localScale = new Vector3(r * 2f, 0.002f, r * 2f);
            disc.GetComponent<Renderer>().sharedMaterial = face;

            // Ticks every half label step, the labels on the big ones; the tach's red zone.
            float[] labels = GaugeDials[i].labels;
            float labelStep = labels[1] - labels[0];
            int tickCount = Mathf.RoundToInt((labels[labels.Length - 1] - labels[0]) / (labelStep * 0.5f));
            for (int k = 0; k <= tickCount; k++)
            {
                float v = labels[0] + k * labelStep * 0.5f;
                float value = v * GaugeDials[i].labelScale;
                bool major = k % 2 == 0;
                float angle = Mathf.Lerp(-135f, 135f, Mathf.InverseLerp(GaugeDials[i].min, GaugeDials[i].max, value));
                Quaternion turn = Quaternion.AngleAxis(angle, Vector3.back); // clockwise from straight up, seen from the driver
                Vector3 radial = turn * Vector3.up;
                float length = major ? r * 0.18f : r * 0.1f;
                bool redZone = i == 0 && value >= 2100f;
                GameObject tick = GameObject.CreatePrimitive(PrimitiveType.Cube);
                Object.DestroyImmediate(tick.GetComponent<Collider>());
                tick.name = "Tick";
                tick.transform.SetParent(dial, false);
                tick.transform.SetLocalPositionAndRotation(radial * (r * 0.9f - length * 0.5f) + new Vector3(0f, 0f, -0.001f), turn);
                tick.transform.localScale = new Vector3(major ? 0.003f : 0.0018f, length, 0.001f);
                tick.GetComponent<Renderer>().sharedMaterial = redZone ? red : marks;
                if (!major)
                    continue;
                GameObject labelObj = new GameObject("Label");
                labelObj.transform.SetParent(dial, false);
                labelObj.transform.localPosition = radial * (r * 0.58f) + new Vector3(0f, 0f, -0.002f);
                TextMesh text = labelObj.AddComponent<TextMesh>();
                text.font = font;
                text.fontSize = 48;
                text.characterSize = r * 0.016f;
                text.anchor = TextAnchor.MiddleCenter;
                text.alignment = TextAlignment.Center;
                text.color = redZone ? new Color(1f, 0.3f, 0.25f) : new Color(0.92f, 0.92f, 0.88f);
                text.text = v.ToString("0");
                labelObj.GetComponent<MeshRenderer>().sharedMaterial = font.material;
            }

            GameObject unitObj = new GameObject("Unit");
            unitObj.transform.SetParent(dial, false);
            unitObj.transform.localPosition = new Vector3(0f, -r * 0.45f, -0.002f);
            TextMesh unit = unitObj.AddComponent<TextMesh>();
            unit.font = font;
            unit.fontSize = 48;
            unit.characterSize = r * 0.009f;
            unit.anchor = TextAnchor.MiddleCenter;
            unit.color = new Color(0.7f, 0.7f, 0.66f);
            unit.text = GaugeDials[i].unit;
            unitObj.GetComponent<MeshRenderer>().sharedMaterial = font.material;

            // The needle: pivot at the center, pointing straight up at rest.
            Transform pivot = new GameObject(GaugeDials[i].needle).transform;
            pivot.SetParent(dial, false);
            pivot.localPosition = new Vector3(0f, 0f, -0.004f);
            GameObject blade = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Object.DestroyImmediate(blade.GetComponent<Collider>());
            blade.name = "Blade";
            blade.transform.SetParent(pivot, false);
            blade.transform.localPosition = new Vector3(0f, r * 0.33f, 0f);
            blade.transform.localScale = new Vector3(r * 0.06f, r * 0.95f, 0.002f);
            blade.GetComponent<Renderer>().sharedMaterial = needleMat;
            GameObject hub = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            Object.DestroyImmediate(hub.GetComponent<Collider>());
            hub.name = "Hub";
            hub.transform.SetParent(pivot, false);
            hub.transform.SetLocalPositionAndRotation(new Vector3(0f, 0f, -0.001f), Quaternion.Euler(90f, 0f, 0f));
            hub.transform.localScale = new Vector3(r * 0.16f, 0.002f, r * 0.16f);
            hub.GetComponent<Renderer>().sharedMaterial = housing;
            needles[i] = pivot;
        }
        return needles;
    }

    // The clock and the weather (WorldEnvironment): a pre-placed NetworkObject with the scene's
    // sun, a procedural sky of its own and the cloud models when there are some.
    private const string SkyMaterialPath = "Assets/Materials/Environment/Sky.mat";
    public const string CloudsModelPath = "Assets/Models/environment/Clouds.glb";
    public const string FuelStationModelPath = "Assets/Models/stops/FuelStation.glb";
    public const string ChargerModelPath = "Assets/Models/stops/EvCharger.glb";

    private static void SetupEnvironment()
    {
        DestroyIfExists("Environment");
        GameObject environment = new GameObject("Environment");
        environment.AddComponent<NetworkObject>();
        WorldEnvironment world = environment.AddComponent<WorldEnvironment>();
        environment.AddComponent<DevCommands>(); // the P menu's bus and road shortcuts
        environment.AddComponent<StreetLights>(); // the route's lamps after dark
        environment.AddComponent<AmbientSound>(); // crowds, announcements, birds

        Light sun = null;
        foreach (Light light in Object.FindObjectsByType<Light>(FindObjectsInactive.Include))
        {
            if (light.type == LightType.Directional)
            {
                sun = light;
                break;
            }
        }

        Material sky = AssetDatabase.LoadAssetAtPath<Material>(SkyMaterialPath);
        if (sky == null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SkyMaterialPath));
            sky = new Material(Shader.Find("Skybox/Procedural")) { name = "Sky" };
            sky.SetFloat("_SunDisk", 2f);
            sky.SetFloat("_SunSize", 0.04f);
            sky.SetFloat("_AtmosphereThickness", 1f);
            sky.SetFloat("_Exposure", 1.3f);
            AssetDatabase.CreateAsset(sky, SkyMaterialPath);
        }
        RenderSettings.skybox = sky;
        if (sun != null)
            RenderSettings.sun = sun;

        var clouds = new List<GameObject>();
        GameObject cloudModel = AssetDatabase.LoadAssetAtPath<GameObject>(CloudsModelPath);
        if (cloudModel != null)
        {
            foreach (Transform child in cloudModel.transform)
            {
                if (child.name.StartsWith("Cloud_"))
                    clouds.Add(child.gameObject);
            }
        }

        var type = typeof(WorldEnvironment);
        type.GetField("sun", PrivateInstance)?.SetValue(world, sun);
        type.GetField("skyTemplate", PrivateInstance)?.SetValue(world, sky);
        type.GetField("cloudModels", PrivateInstance)?.SetValue(world, clouds.ToArray());
        Debug.Log($"[Environment] sun {(sun != null ? sun.name : "missing")}, {(clouds.Count > 0 ? clouds.Count + " cloud models" : "placeholder clouds")}.");
    }

    // Headlights at the model's lamps (Lights_Head), and the wipers: the model's Wiper_L /
    // Wiper_R arms (origin at the pivot), or the one-piece "Wipers" mesh cut in two, each half
    // pivoting at its outer end. The bus is unrotated here: front -X, width along Z.
    private static string WipersAssetPath => CurrentBusModel == "Bus_Big"
        ? "Assets/Models/busses/Generated/BusWipers.asset"
        : $"Assets/Models/busses/Generated/{CurrentBusModel}_Wipers.asset";

    private static void SetupBusWeatherGear(GameObject bus)
    {
        Transform busTransform = bus.transform;
        Vector3 forward = -busTransform.right;

        BusExteriorLights lights = bus.GetComponent<BusExteriorLights>() ?? bus.AddComponent<BusExteriorLights>();
        Transform lamps = FindDeep(busTransform, "Lights_Head");
        Bounds hull = CombinedRendererBounds(bus, null);
        Bounds lampBounds = lamps != null ? CombinedRendererBounds(lamps.gameObject, null)
            : new Bounds(new Vector3(hull.min.x, hull.min.y + 0.8f, hull.center.z), new Vector3(0.1f, 0.3f, hull.size.z * 0.85f));
        var headlights = new List<Light>();
        var highBeams = new List<Light>();
        foreach (float side in new[] { -1f, 1f })
        {
            Vector3 position = new Vector3(lampBounds.min.x - 0.05f, lampBounds.center.y,
                lampBounds.center.z + side * lampBounds.extents.z * 0.8f);
            // Dipped: tilted 4 degrees down, its cookie cut at the horizon.
            headlights.Add(Headlight(busTransform, side < 0f ? "Headlight_L" : "Headlight_R", position,
                Quaternion.LookRotation(forward, Vector3.up) * Quaternion.Euler(4f, 0f, 0f), 90f, 60f, 25f));
            // Main beam: level, narrower and long.
            highBeams.Add(Headlight(busTransform, side < 0f ? "HighBeam_L" : "HighBeam_R", position,
                Quaternion.LookRotation(forward, Vector3.up) * Quaternion.Euler(0.5f, 0f, 0f), 230f, 40f, 12f));
        }
        typeof(BusExteriorLights).GetField("headlights", PrivateInstance)?.SetValue(lights, headlights.ToArray());
        typeof(BusExteriorLights).GetField("highBeams", PrivateInstance)?.SetValue(lights, highBeams.ToArray());
        var highBeamLamp = new List<Renderer>();
        AddRenderers(FindDeep(busTransform, "Lamp_HighBeam"), highBeamLamp); // the cluster's blue lamp, when the model has it
        typeof(BusExteriorLights).GetField("dashHighBeam", PrivateInstance)?.SetValue(lights, highBeamLamp.ToArray());
        SetupRearLamps(busTransform, lights);
        typeof(BusExteriorLights).GetField("lensRenderer", PrivateInstance)?.SetValue(lights,
            lamps != null ? lamps.GetComponentInChildren<Renderer>() : null);

        BusWipers wipers = bus.GetComponent<BusWipers>() ?? bus.AddComponent<BusWipers>();
        var arms = new List<Transform>();
        foreach (string name in new[] { "Wiper_L", "Wiper_R" })
        {
            Transform arm = FindDeep(busTransform, name);
            if (arm != null)
                arms.Add(arm);
        }
        string source = arms.Count == 2 ? "model arms" : "none";
        if (arms.Count < 2)
        {
            arms.Clear();
            Transform oneMesh = FindDeep(busTransform, "Wipers");
            MeshFilter filter = oneMesh != null ? oneMesh.GetComponentInChildren<MeshFilter>() : null;
            if (filter != null && filter.sharedMesh != null)
            {
                arms.AddRange(SplitWipers(filter, hull));
                source = "split one-piece mesh";
            }
        }

        var armData = new List<BusWipers.Arm>();
        foreach (Transform arm in arms)
        {
            // Turning about the windscreen's normal, the way that lifts the arm off its park.
            Bounds b = CombinedRendererBounds(arm.gameObject, null);
            Vector3 rest = b.center - arm.position;
            Vector3 axis = (Quaternion.AngleAxis(20f, forward) * rest).y > rest.y ? forward : -forward;
            armData.Add(new BusWipers.Arm { arm = arm, axis = arm.InverseTransformDirection(axis) });
        }
        typeof(BusWipers).GetField("arms", PrivateInstance)?.SetValue(wipers, armData.ToArray());
        Debug.Log($"[Weather gear] {headlights.Count} headlights ({(lamps != null ? "Lights_Head" : "estimated")}), wipers: {source} ({armData.Count} arms).");
    }

    private static List<Transform> SplitWipers(MeshFilter filter, Bounds hull)
    {
        var arms = new List<Transform>();
        Mesh mesh = filter.sharedMesh;
        Vector3[] vertices = mesh.vertices;
        int[] triangles = mesh.triangles;
        var halves = new[] { new List<int>(), new List<int>() };
        Transform node = filter.transform;
        for (int t = 0; t < triangles.Length; t += 3)
        {
            Vector3 centroid = node.TransformPoint((vertices[triangles[t]] + vertices[triangles[t + 1]] + vertices[triangles[t + 2]]) / 3f);
            halves[centroid.z < hull.center.z ? 0 : 1].AddRange(new[] { triangles[t], triangles[t + 1], triangles[t + 2] });
        }

        var meshes = new List<Mesh>();
        for (int h = 0; h < 2; h++)
        {
            if (halves[h].Count == 0)
                continue;
            // The pivot: the half's outer end, at its bottom.
            Bounds world = new Bounds(node.TransformPoint(vertices[halves[h][0]]), Vector3.zero);
            foreach (int index in halves[h])
                world.Encapsulate(node.TransformPoint(vertices[index]));
            float outer = h == 0 ? world.min.z : world.max.z;
            Vector3 pivotWorld = new Vector3(world.center.x, world.min.y, outer + (h == 0 ? 0.04f : -0.04f));
            Vector3 pivotLocal = node.InverseTransformPoint(pivotWorld);

            Mesh half = Object.Instantiate(mesh);
            half.name = h == 0 ? "Wiper_A" : "Wiper_B";
            Vector3[] shifted = new Vector3[vertices.Length];
            for (int i = 0; i < vertices.Length; i++)
                shifted[i] = vertices[i] - pivotLocal;
            half.vertices = shifted;
            half.subMeshCount = 1;
            half.SetTriangles(halves[h], 0);
            half.RecalculateBounds();
            meshes.Add(half);

            GameObject arm = new GameObject(half.name);
            arm.transform.SetParent(node, false);
            arm.transform.localPosition = pivotLocal;
            arm.AddComponent<MeshFilter>().sharedMesh = half;
            arm.AddComponent<MeshRenderer>().sharedMaterials = filter.GetComponent<MeshRenderer>().sharedMaterials;
            arms.Add(arm.transform);
        }
        filter.GetComponent<MeshRenderer>().enabled = false;

        AssetDatabase.DeleteAsset(WipersAssetPath);
        if (meshes.Count > 0)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(WipersAssetPath));
            AssetDatabase.CreateAsset(meshes[0], WipersAssetPath);
            for (int i = 1; i < meshes.Count; i++)
                AssetDatabase.AddObjectToAsset(meshes[i], WipersAssetPath);
            AssetDatabase.SaveAssets();
        }
        return arms;
    }

    // Signals, horn, road sounds, fuel, the cabin's night lights and the windscreen's rain. The
    // model's Blinker_* lenses and cluster Lamp_* (or placeholder lenses at the corners), the
    // glass's forward-facing triangles for the windscreen. The bus is unrotated here: front -X,
    // door (right) side +Z.
    private static readonly string[] LeftBlinkers = { "Blinker_FL", "Blinker_RL", "Blinker_SL" };
    private static readonly string[] RightBlinkers = { "Blinker_FR", "Blinker_RR", "Blinker_SR" };

    // The fuel filler the pump's nozzle goes into (FuelInlet): the model's Point_FuelInlet, or on
    // the door side behind the last luggage bay - the pumps stand on the curb behind the parked
    // bus. A trigger to aim at; the nozzle and hose drawn by FuelNozzleVisual (the
    // FuelNozzle.glb model when there is one). The bus is unrotated here: back +X, door side +Z.
    public const string FuelNozzleModelPath = "Assets/Models/equipments/FuelNozzle.glb";
    public const string ChargeConnectorModelPath = "Assets/Models/equipments/ChargeConnector.glb";

    private static void SetupFuelInlet(GameObject bus)
    {
        Transform busTransform = bus.transform;
        Transform old = busTransform.Find("FuelInlet");
        if (old != null)
            Object.DestroyImmediate(old.gameObject);
        Transform marker = FindDeep(busTransform, "Point_FuelInlet");
        Bounds hull = CombinedRendererBounds(bus, null);
        BoxCollider hullBox = bus.GetComponent<BoxCollider>();
        float groundY = hull.min.y;
        GameObject inlet = new GameObject("FuelInlet");
        inlet.transform.SetParent(busTransform, false);
        if (marker != null)
        {
            // Facing out of the body (+Z of the marker, or the door side).
            inlet.transform.SetPositionAndRotation(marker.position, marker.rotation);
        }
        else
        {
            Vector3 at = new Vector3(hull.max.x - 1.4f, groundY + 1.05f, hull.max.z);
            if (BodySurface(busTransform, at + Vector3.forward * 2f, Vector3.back, out RaycastHit hit))
                at = hit.point + hit.normal * 0.01f;
            inlet.transform.SetPositionAndRotation(at, Quaternion.LookRotation(Vector3.forward, Vector3.up));
        }
        BoxCollider reach = inlet.AddComponent<BoxCollider>();
        reach.isTrigger = true;
        Vector3 lossy = inlet.transform.lossyScale;
        reach.size = new Vector3(0.5f / lossy.x, 0.5f / lossy.y, 0.4f / lossy.z);
        FuelInlet fuelInlet = inlet.AddComponent<FuelInlet>();
        SetPrompt(fuelInlet, "Yakıt kapağı");
        if (marker == null)
        {
            // A stand-in filler cap on the body.
            GameObject cap = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            Object.DestroyImmediate(cap.GetComponent<Collider>());
            cap.name = "FuelCap";
            cap.transform.SetParent(inlet.transform, false);
            cap.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            cap.transform.localScale = new Vector3(0.11f / lossy.x, 0.008f / lossy.y, 0.11f / lossy.z);
            cap.GetComponent<Renderer>().sharedMaterial = GetOrCreateLitMaterial("Bus_FuelCap", new Color(0.12f, 0.12f, 0.13f));
        }

        BusFuel fuel = bus.GetComponent<BusFuel>();
        typeof(BusFuel).GetField("inlet", PrivateInstance)?.SetValue(fuel, inlet.transform);
        FuelNozzleVisual visual = bus.GetComponent<FuelNozzleVisual>() ?? bus.AddComponent<FuelNozzleVisual>();
        typeof(FuelNozzleVisual).GetField("nozzleModel", PrivateInstance)?.SetValue(visual, AssetDatabase.LoadAssetAtPath<GameObject>(FuelNozzleModelPath));
        typeof(FuelNozzleVisual).GetField("connectorModel", PrivateInstance)?.SetValue(visual, AssetDatabase.LoadAssetAtPath<GameObject>(ChargeConnectorModelPath));
        Debug.Log($"[Fuel] filler {(marker != null ? "at the model's Point_FuelInlet" : "stand-in on the door side")} at {inlet.transform.position}; nozzle {(AssetDatabase.LoadAssetAtPath<GameObject>(FuelNozzleModelPath) != null ? "model" : "placeholder")}.");
    }

    // Templates for the materials made in code at run time (RuntimeMaterials): in Resources, so a
    // build carries their shaders and the variants they're used with.
    private const string RuntimeMaterialFolder = "Assets/Resources/RuntimeMaterials";

    private static void SetupRuntimeMaterials()
    {
        if (!AssetDatabase.IsValidFolder(RuntimeMaterialFolder))
            AssetDatabase.CreateFolder("Assets/Resources", "RuntimeMaterials");
        Material Make(string name, string shader, System.Action<Material> configure = null)
        {
            string path = $"{RuntimeMaterialFolder}/{name}.mat";
            AssetDatabase.DeleteAsset(path);
            Material material = new Material(Shader.Find(shader)) { name = name };
            configure?.Invoke(material);
            AssetDatabase.CreateAsset(material, path);
            return material;
        }
        Make("Lit", "Universal Render Pipeline/Lit");
        Make("LitEmission", "Universal Render Pipeline/Lit", m =>
        {
            m.EnableKeyword("_EMISSION");
            m.SetColor("_EmissionColor", Color.black);
            m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.None;
        });
        Make("LitTransparent", "Universal Render Pipeline/Lit", MakeTransparent);
        Make("Unlit", "Universal Render Pipeline/Unlit");
        Make("UnlitTransparent", "Universal Render Pipeline/Unlit", MakeTransparent);
        Make("ParticlesUnlitTransparent", "Universal Render Pipeline/Particles/Unlit", MakeTransparent);
        AssetDatabase.SaveAssets();
    }

    private static void SetupBusDrivingGear(GameObject bus)
    {
        Transform busTransform = bus.transform;
        if (bus.GetComponent<BusFuel>() == null)
            bus.AddComponent<BusFuel>();
        SetupFuelInlet(bus);
        if (bus.GetComponent<BusRoadAudio>() == null)
            bus.AddComponent<BusRoadAudio>();

        // Turn signals: the model's, else small amber lenses at the four corners and the sides.
        BusSignals signals = bus.GetComponent<BusSignals>() ?? bus.AddComponent<BusSignals>();
        var left = new List<Renderer>();
        var right = new List<Renderer>();
        foreach (string name in LeftBlinkers)
            AddRenderers(FindDeep(busTransform, name), left);
        foreach (string name in RightBlinkers)
            AddRenderers(FindDeep(busTransform, name), right);
        string blinkerSource = "model";
        if (left.Count == 0 || right.Count == 0)
        {
            blinkerSource = "placeholder";
            left.Clear();
            right.Clear();
            Bounds hull = CombinedRendererBounds(bus, null);
            Transform heads = FindDeep(busTransform, "Lights_Head");
            Transform tails = FindDeep(busTransform, "Lights_Tail");
            Bounds front = heads != null ? CombinedRendererBounds(heads.gameObject, null) : new Bounds(new Vector3(hull.min.x, hull.min.y + 0.8f, hull.center.z), new Vector3(0.1f, 0.6f, hull.size.z * 0.9f));
            Bounds rear = tails != null ? CombinedRendererBounds(tails.gameObject, null) : new Bounds(new Vector3(hull.max.x, hull.min.y + 1.2f, hull.center.z), new Vector3(0.1f, 0.6f, hull.size.z * 0.9f));
            Material amber = GetOrCreateLitMaterial("Bus_BlinkerPlaceholder", new Color(0.9f, 0.45f, 0.05f));
            foreach (float side in new[] { -1f, 1f })
            {
                List<Renderer> set = side < 0f ? left : right;
                set.Add(PlaceholderLens(busTransform, "Blinker_Front", new Vector3(front.min.x - 0.01f, front.max.y + 0.07f, side < 0f ? front.min.z + 0.1f : front.max.z - 0.1f), new Vector3(0.03f, 0.07f, 0.18f), amber));
                set.Add(PlaceholderLens(busTransform, "Blinker_Rear", new Vector3(rear.max.x + 0.01f, rear.min.y + 0.3f, side < 0f ? rear.min.z + 0.06f : rear.max.z - 0.06f), new Vector3(0.03f, 0.16f, 0.1f), amber));
                set.Add(PlaceholderLens(busTransform, "Blinker_Side", new Vector3(hull.min.x + 1.7f, front.center.y + 0.2f, side < 0f ? hull.min.z - 0.01f : hull.max.z + 0.01f), new Vector3(0.14f, 0.05f, 0.02f), amber));
            }
        }
        var signalType = typeof(BusSignals);
        signalType.GetField("leftLamps", PrivateInstance)?.SetValue(signals, left.ToArray());
        signalType.GetField("rightLamps", PrivateInstance)?.SetValue(signals, right.ToArray());
        foreach (var (field, node) in new[] { ("dashLeft", "Lamp_Turn_L"), ("dashRight", "Lamp_Turn_R"), ("dashRetarder", "Lamp_Retarder"),
                                               ("dashHandbrake", "Lamp_Handbrake"), ("dashLowFuel", "Lamp_LowFuel") })
        {
            var lamps = new List<Renderer>();
            AddRenderers(FindDeep(busTransform, node), lamps);
            signalType.GetField(field, PrivateInstance)?.SetValue(signals, lamps.ToArray());
        }
        Transform headLamps = FindDeep(busTransform, "Lights_Head");
        if (headLamps != null)
        {
            GameObject hornPoint = new GameObject("HornPoint");
            hornPoint.transform.SetParent(busTransform, false);
            hornPoint.transform.position = CombinedRendererBounds(headLamps.gameObject, null).center;
            signalType.GetField("hornPoint", PrivateInstance)?.SetValue(signals, hornPoint.transform);
        }
        signalType.GetField("tickPoint", PrivateInstance)?.SetValue(signals, FindDeep(busTransform, "Point_DriverEye"));

        // The cabin at night: an LED strip down each side of the ceiling, front to back, where
        // the model's rows of lamps are (CeilingLedStrips), and soft real lights spaced under
        // them along the aisle.
        BusExteriorLights lights = bus.GetComponent<BusExteriorLights>();
        Transform ceiling = FindDeep(busTransform, "Int_Ceiling");
        if (lights != null && ceiling != null)
        {
            Bounds roof = CombinedRendererBounds(ceiling.gameObject, null);
            List<Renderer> strips = CeilingLedStrips(busTransform, ceiling, out float stripFront, out float stripRear, out float stripHeight);
            if (strips.Count == 0)
            {
                stripFront = roof.min.x + 1.2f;
                stripRear = roof.max.x - 1.2f;
                stripHeight = roof.min.y;
            }
            var cabin = new List<Light>();
            const int cabinLightCount = 7;
            for (int i = 0; i < cabinLightCount; i++)
            {
                GameObject lamp = new GameObject($"CabinLight_{i}");
                lamp.transform.SetParent(busTransform, false);
                // Well under the ceiling, so it lights the cabin evenly, not a hot spot overhead.
                lamp.transform.position = new Vector3(Mathf.Lerp(stripFront + 0.6f, stripRear - 0.6f, i / (cabinLightCount - 1f)), stripHeight - 0.9f, roof.center.z);
                Light light = lamp.AddComponent<Light>();
                light.type = LightType.Point;
                light.range = 4f;
                light.color = new Color(1f, 0.95f, 0.88f);
                light.shadows = LightShadows.None;
                light.enabled = false;
                cabin.Add(light);
            }
            var lightType = typeof(BusExteriorLights);
            lightType.GetField("cabinLights", PrivateInstance)?.SetValue(lights, cabin.ToArray());
            lightType.GetField("cabinIntensity", PrivateInstance)?.SetValue(lights, 0.9f); // over a rebuilt bus's old value
            lightType.GetField("ceilingRenderers", PrivateInstance)?.SetValue(lights,
                strips.Count > 0 ? strips.ToArray() : ceiling.GetComponentsInChildren<Renderer>(true));
            Transform cluster = FindDeep(busTransform, "Gauge_Cluster") ?? FindDeep(busTransform, "GaugeCluster");
            Transform eye = FindDeep(busTransform, "Point_DriverEye");
            if (cluster != null && eye != null)
            {
                Vector3 clusterCenter = CombinedRendererBounds(cluster.gameObject, null).center;
                GameObject glow = new GameObject("ClusterLight");
                glow.transform.SetParent(busTransform, false);
                glow.transform.position = clusterCenter + (eye.position - clusterCenter).normalized * 0.25f;
                Light light = glow.AddComponent<Light>();
                light.type = LightType.Point;
                light.range = 0.9f;
                light.color = new Color(1f, 0.85f, 0.6f);
                light.shadows = LightShadows.None;
                light.enabled = false;
                lightType.GetField("clusterLight", PrivateInstance)?.SetValue(lights, light);
            }
        }

        // The fuel gauge, when the cluster has one: half a tank straight up, E..F over 120 degrees.
        DashboardGauges gauges = bus.GetComponent<DashboardGauges>();
        Transform fuelNeedle = FindDeep(busTransform, "Gauge_Needle_Fuel");
        Transform eyePoint = FindDeep(busTransform, "Point_DriverEye");
        if (gauges != null && fuelNeedle != null && eyePoint != null)
        {
            var gauge = new DashboardGauges.Gauge { needle = fuelNeedle, axis = NeedleAxis(fuelNeedle, eyePoint.position), min = 0f, max = 1f, minAngle = -60f, maxAngle = 60f };
            typeof(DashboardGauges).GetField("fuel", PrivateInstance)?.SetValue(gauges, gauge);
        }

        string windscreen = SetupWindscreen(bus);
        Debug.Log($"[Driving gear] blinkers {blinkerSource} ({left.Count}+{right.Count}), fuel gauge {(fuelNeedle != null ? "model" : "HUD only")}, windscreen {windscreen}.");
    }

    private static void AddRenderers(Transform node, List<Renderer> into)
    {
        if (node != null)
            into.AddRange(node.GetComponentsInChildren<Renderer>(true));
    }

    private static Renderer PlaceholderLens(Transform bus, string name, Vector3 position, Vector3 size, Material material)
    {
        GameObject lens = GameObject.CreatePrimitive(PrimitiveType.Cube);
        Object.DestroyImmediate(lens.GetComponent<Collider>());
        lens.name = name;
        lens.transform.SetParent(bus, false);
        lens.transform.position = position;
        Vector3 lossy = bus.lossyScale;
        lens.transform.localScale = new Vector3(size.x / lossy.x, size.y / lossy.y, size.z / lossy.z);
        Renderer renderer = lens.GetComponent<Renderer>();
        renderer.sharedMaterial = material;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        return renderer;
    }

    // The windscreen as a plane in bus space: the glass's triangles facing forward, their middle,
    // their outward normal and their extent across (bus-right) and up the glass.
    private static string SetupWindscreen(GameObject bus)
    {
        Transform busTransform = bus.transform;
        // The windshield's own piece once it's been split off the windows (SplitWindshield).
        Transform glassNode = FindDeep(busTransform, "Bus_Glass_Windshield") ?? FindDeep(busTransform, "Bus_Glass_Windows");
        MeshFilter glass = glassNode != null ? glassNode.GetComponentInChildren<MeshFilter>() : null;
        if (glass == null || glass.sharedMesh == null)
            return "missing";
        Vector3 forward = -busTransform.right;
        Mesh mesh = glass.sharedMesh;
        Vector3[] vertices = mesh.vertices;
        int[] triangles = mesh.triangles;
        var points = new List<Vector3>();
        Vector3 normalSum = Vector3.zero;
        // Only the windscreen itself: the forward-facing glass within 2 m of the frontmost (a
        // raked one is ~1.4 m deep) - not some pane further in that faces forward too (the
        // Retro80's put the plane 3 m inside the bus).
        float frontmost = float.MaxValue;
        for (int pass = 0; pass < 2; pass++)
        {
            for (int t = 0; t < triangles.Length; t += 3)
            {
                Vector3 a = glass.transform.TransformPoint(vertices[triangles[t]]);
                Vector3 b = glass.transform.TransformPoint(vertices[triangles[t + 1]]);
                Vector3 c = glass.transform.TransformPoint(vertices[triangles[t + 2]]);
                Vector3 n = Vector3.Cross(b - a, c - a);
                if (n.sqrMagnitude < 1e-10f)
                    continue;
                n.Normalize();
                if (Mathf.Abs(Vector3.Dot(n, forward)) < 0.75f)
                    continue;
                float along = Mathf.Max(busTransform.InverseTransformPoint(a).x, Mathf.Max(busTransform.InverseTransformPoint(b).x, busTransform.InverseTransformPoint(c).x));
                if (pass == 0)
                {
                    frontmost = Mathf.Min(frontmost, Mathf.Min(busTransform.InverseTransformPoint(a).x, Mathf.Min(busTransform.InverseTransformPoint(b).x, busTransform.InverseTransformPoint(c).x)));
                    continue;
                }
                if (along > frontmost + 2f)
                    continue;
                Vector3 outward = Vector3.Dot(n, forward) > 0f ? n : -n;
                normalSum += outward;
                points.Add(busTransform.InverseTransformPoint(a));
                points.Add(busTransform.InverseTransformPoint(b));
                points.Add(busTransform.InverseTransformPoint(c));
            }
        }
        if (points.Count == 0)
            return "no forward glass";

        Vector3 normal = busTransform.InverseTransformDirection(normalSum.normalized);
        Vector3 right = Vector3.ProjectOnPlane(Vector3.forward, normal).normalized;
        Vector3 up = Vector3.Cross(normal, right);
        Vector3 origin = Vector3.zero;
        foreach (Vector3 p in points)
            origin += p;
        origin /= points.Count;
        float uMin = float.MaxValue, uMax = float.MinValue, vMin = float.MaxValue, vMax = float.MinValue;
        foreach (Vector3 p in points)
        {
            float u = Vector3.Dot(p - origin, right), v = Vector3.Dot(p - origin, up);
            uMin = Mathf.Min(uMin, u); uMax = Mathf.Max(uMax, u);
            vMin = Mathf.Min(vMin, v); vMax = Mathf.Max(vMax, v);
        }
        Vector3 center = origin + right * (uMin + uMax) * 0.5f + up * (vMin + vMax) * 0.5f;
        Vector2 half = new Vector2((uMax - uMin) * 0.5f, (vMax - vMin) * 0.5f) * 0.96f;

        WindscreenRain rain = bus.GetComponent<WindscreenRain>() ?? bus.AddComponent<WindscreenRain>();
        var type = typeof(WindscreenRain);
        type.GetField("center", PrivateInstance)?.SetValue(rain, center);
        type.GetField("normal", PrivateInstance)?.SetValue(rain, normal);
        type.GetField("right", PrivateInstance)?.SetValue(rain, right);
        type.GetField("up", PrivateInstance)?.SetValue(rain, up);
        type.GetField("halfSize", PrivateInstance)?.SetValue(rain, half);

        // The glass is curved: how far out along the normal its surface is over a grid on that
        // plane (the drops sit on it - on the flat plane through its middle they hung inside).
        const int gridX = 24, gridY = 16;
        float[] depth = new float[gridX * gridY];
        int found = 0;
        for (int j = 0; j < gridY; j++)
        {
            for (int i = 0; i < gridX; i++)
            {
                Vector3 p = center + right * Mathf.Lerp(-half.x, half.x, i / (gridX - 1f)) + up * Mathf.Lerp(-half.y, half.y, j / (gridY - 1f));
                Vector3 from = p + normal * 2f;
                float best = float.NaN;
                for (int t = 0; t < points.Count; t += 3)
                {
                    if (RayHitsTriangle(from, -normal, points[t], points[t + 1], points[t + 2], out float distance))
                        best = float.IsNaN(best) ? 2f - distance : Mathf.Max(best, 2f - distance);
                }
                depth[j * gridX + i] = best;
                if (!float.IsNaN(best))
                    found++;
            }
        }
        type.GetField("depth", PrivateInstance)?.SetValue(rain, depth);
        type.GetField("depthGrid", PrivateInstance)?.SetValue(rain, new Vector2Int(gridX, gridY));
        return $"{half.x * 2f:0.00} x {half.y * 2f:0.00} m, surface found at {found}/{gridX * gridY} grid points";
    }

    // Möller-Trumbore: where a ray meets a triangle (either side), as a distance along it.
    private static bool RayHitsTriangle(Vector3 origin, Vector3 direction, Vector3 a, Vector3 b, Vector3 c, out float distance)
    {
        distance = 0f;
        Vector3 e1 = b - a, e2 = c - a;
        Vector3 h = Vector3.Cross(direction, e2);
        float det = Vector3.Dot(e1, h);
        if (Mathf.Abs(det) < 1e-9f)
            return false;
        float inv = 1f / det;
        Vector3 s = origin - a;
        float u = Vector3.Dot(s, h) * inv;
        if (u < 0f || u > 1f)
            return false;
        Vector3 q = Vector3.Cross(s, e1);
        float v = Vector3.Dot(direction, q) * inv;
        if (v < 0f || u + v > 1f)
            return false;
        distance = Vector3.Dot(e2, q) * inv;
        return distance > 0f;
    }

    // The look: the scene volume's profile - bloom so lamps and headlights glow, ACES tone
    // mapping, a touch of colour grading and a soft vignette (ambient occlusion is the
    // renderer's SSAO feature).
    private static void SetupPostProcessing()
    {
        var volume = Object.FindAnyObjectByType<UnityEngine.Rendering.Volume>();
        UnityEngine.Rendering.VolumeProfile profile = volume != null ? volume.sharedProfile : null;
        if (profile == null)
        {
            Debug.LogWarning("[Post] No global volume profile.");
            return;
        }
        T Get<T>() where T : UnityEngine.Rendering.VolumeComponent
        {
            if (!profile.TryGet(out T component))
            {
                component = profile.Add<T>(true);
                AssetDatabase.AddObjectToAsset(component, profile);
            }
            component.active = true;
            return component;
        }
        var bloom = Get<UnityEngine.Rendering.Universal.Bloom>();
        bloom.threshold.Override(0.95f);
        bloom.intensity.Override(0.55f);
        bloom.scatter.Override(0.65f);
        var tone = Get<UnityEngine.Rendering.Universal.Tonemapping>();
        tone.mode.Override(UnityEngine.Rendering.Universal.TonemappingMode.ACES);
        var color = Get<UnityEngine.Rendering.Universal.ColorAdjustments>();
        color.postExposure.Override(0.2f);
        color.contrast.Override(10f);
        color.saturation.Override(8f);
        var vignette = Get<UnityEngine.Rendering.Universal.Vignette>();
        vignette.intensity.Override(0.24f);
        vignette.smoothness.Override(0.4f);
        EditorUtility.SetDirty(profile);
        AssetDatabase.SaveAssets();
        Debug.Log("[Post] bloom, ACES, colour adjustments, vignette set.");
    }

    // The ceiling's lamps (Bus_CeilingLight in Int_Ceiling) run in a row down each side: each
    // row becomes one LED strip from its first lamp to its last, a thin glowing bar just under
    // the ceiling covering the lamps. Out: where the strips start and end along the bus and
    // their height. The bus is unrotated here: front -X, width Z.
    private static List<Renderer> CeilingLedStrips(Transform bus, Transform ceiling, out float front, out float rear, out float height)
    {
        front = float.MaxValue;
        rear = float.MinValue;
        height = float.MaxValue;
        var strips = new List<Renderer>();
        foreach (Transform old in bus.GetComponentsInChildren<Transform>(true))
        {
            if (old != null && old.name.StartsWith("CeilingLED_"))
                Object.DestroyImmediate(old.gameObject);
        }

        var points = new List<Vector3>();
        foreach (MeshFilter filter in ceiling.GetComponentsInChildren<MeshFilter>(true))
        {
            Renderer renderer = filter.GetComponent<Renderer>();
            Mesh mesh = filter.sharedMesh;
            if (renderer == null || mesh == null)
                continue;
            Material[] materials = renderer.sharedMaterials;
            Vector3[] vertices = mesh.vertices;
            for (int s = 0; s < mesh.subMeshCount && s < materials.Length; s++)
            {
                if (materials[s] == null || !materials[s].name.StartsWith("Bus_CeilingLight"))
                    continue;
                foreach (int index in mesh.GetTriangles(s))
                    points.Add(filter.transform.TransformPoint(vertices[index]));
            }
        }
        if (points.Count == 0)
            return strips;

        float middle = 0f;
        foreach (Vector3 p in points)
            middle += p.z;
        middle /= points.Count;

        Material led = GetOrCreateLitMaterial("Bus_CeilingLight_LED", new Color(0.95f, 0.95f, 0.92f));
        led.EnableKeyword("_EMISSION");
        led.SetColor("_EmissionColor", new Color(1f, 0.96f, 0.9f) * 0.15f);
        led.globalIlluminationFlags = MaterialGlobalIlluminationFlags.None;
        EditorUtility.SetDirty(led);

        foreach (float side in new[] { -1f, 1f })
        {
            var row = points.FindAll(p => (p.z - middle) * side > 0f);
            if (row.Count == 0)
                continue;
            Bounds bounds = new Bounds(row[0], Vector3.zero);
            foreach (Vector3 p in row)
                bounds.Encapsulate(p);
            float width = Mathf.Clamp(bounds.size.z, 0.05f, 0.12f);
            GameObject strip = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Object.DestroyImmediate(strip.GetComponent<Collider>());
            strip.name = side < 0f ? "CeilingLED_L" : "CeilingLED_R";
            strip.transform.SetParent(bus, true);
            strip.transform.position = new Vector3(bounds.center.x, bounds.min.y - 0.01f, bounds.center.z);
            strip.transform.rotation = Quaternion.identity;
            Vector3 lossy = bus.lossyScale;
            strip.transform.localScale = new Vector3((bounds.size.x + 0.1f) / lossy.x, 0.016f / lossy.y, width / lossy.z);
            Renderer renderer = strip.GetComponent<Renderer>();
            renderer.sharedMaterial = led;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            strips.Add(renderer);
            front = Mathf.Min(front, bounds.min.x);
            rear = Mathf.Max(rear, bounds.max.x);
            height = Mathf.Min(height, bounds.min.y);
        }
        Debug.Log($"[Cabin] {strips.Count} ceiling LED strips, {rear - front:0.0} m long.");
        return strips;
    }

    // The back: the red lenses (Lights_Tail, and Lights_Brake if the model has them) glow and
    // brighten when braking, with a red light on the road behind each cluster; the white reverse
    // lenses (the model's Lights_Reverse, else a small white lens at the bottom inside corner of
    // each tail cluster) and a white light down the road behind when reversing. The bus is
    // unrotated here: back +X, width Z.
    private static void SetupRearLamps(Transform bus, BusExteriorLights lights)
    {
        foreach (Transform old in bus.GetComponentsInChildren<Transform>(true))
        {
            if (old != null && (old.name.StartsWith("ReverseLens_") || old.name.StartsWith("BrakeGlow_") || old.name.StartsWith("ReverseLight_")))
                Object.DestroyImmediate(old.gameObject);
        }
        var tail = new List<Renderer>();
        AddRenderers(FindDeep(bus, "Lights_Tail"), tail);
        var brake = new List<Renderer>();
        AddRenderers(FindDeep(bus, "Lights_Brake"), brake);
        var reverse = new List<Renderer>();
        AddRenderers(FindDeep(bus, "Lights_Reverse"), reverse);
        Transform tailNode = FindDeep(bus, "Lights_Tail");
        if (tailNode == null)
        {
            Debug.LogWarning("[Bus] no Lights_Tail - no brake or reverse lamps.");
            return;
        }
        Bounds cluster = CombinedRendererBounds(tailNode.gameObject, null);
        Vector3 back = bus.right;
        bool modelReverse = reverse.Count > 0;
        var brakeGlows = new List<Light>();
        var reverseLights = new List<Light>();
        foreach (float side in new[] { -1f, 1f })
        {
            float z = side > 0f ? cluster.max.z - 0.2f : cluster.min.z + 0.2f;
            Vector3 lampFace = new Vector3(cluster.max.x, cluster.min.y + 0.35f, z);
            if (!modelReverse)
            {
                GameObject lens = GameObject.CreatePrimitive(PrimitiveType.Cube);
                Object.DestroyImmediate(lens.GetComponent<Collider>());
                lens.name = side < 0f ? "ReverseLens_L" : "ReverseLens_R";
                lens.transform.SetParent(bus, false);
                lens.transform.position = new Vector3(cluster.max.x + 0.006f, cluster.min.y + 0.1f, z);
                Vector3 lossy = bus.lossyScale;
                lens.transform.localScale = new Vector3(0.01f / lossy.x, 0.12f / lossy.y, 0.14f / lossy.z);
                Renderer renderer = lens.GetComponent<Renderer>();
                renderer.sharedMaterial = GetOrCreateLitMaterial("Bus_ReverseLens", new Color(0.88f, 0.88f, 0.86f));
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                reverse.Add(renderer);
            }

            GameObject glow = new GameObject(side < 0f ? "BrakeGlow_L" : "BrakeGlow_R");
            glow.transform.SetParent(bus, false);
            glow.transform.SetPositionAndRotation(lampFace + back * 0.08f, Quaternion.LookRotation(back - bus.up * 0.6f, bus.up));
            Light red = glow.AddComponent<Light>();
            red.type = LightType.Spot;
            red.spotAngle = 120f;
            red.innerSpotAngle = 60f;
            red.range = 6f;
            red.color = new Color(1f, 0.1f, 0.06f);
            red.shadows = LightShadows.None;
            red.enabled = false;
            brakeGlows.Add(red);

            GameObject white = new GameObject(side < 0f ? "ReverseLight_L" : "ReverseLight_R");
            white.transform.SetParent(bus, false);
            white.transform.SetPositionAndRotation(new Vector3(cluster.max.x + 0.08f, cluster.min.y + 0.1f, z),
                Quaternion.LookRotation(back, bus.up) * Quaternion.Euler(8f, 0f, 0f)); // a little down
            Light reversing = white.AddComponent<Light>();
            reversing.type = LightType.Spot;
            reversing.spotAngle = 80f;
            reversing.innerSpotAngle = 30f;
            reversing.range = 18f;
            reversing.color = new Color(1f, 0.97f, 0.92f);
            reversing.shadows = LightShadows.None;
            reversing.enabled = false;
            reverseLights.Add(reversing);
        }
        var type = typeof(BusExteriorLights);
        type.GetField("tailLamps", PrivateInstance)?.SetValue(lights, tail.ToArray());
        type.GetField("brakeLamps", PrivateInstance)?.SetValue(lights, brake.ToArray());
        type.GetField("reverseLamps", PrivateInstance)?.SetValue(lights, reverse.ToArray());
        type.GetField("brakeGlows", PrivateInstance)?.SetValue(lights, brakeGlows.ToArray());
        type.GetField("reverseLights", PrivateInstance)?.SetValue(lights, reverseLights.ToArray());
        Debug.Log($"[Bus] rear lamps: {tail.Count} tail and {brake.Count} brake lens renderers, {reverse.Count} reverse lenses ({(modelReverse ? "model" : "stand-ins")}).");
    }

    internal static Light Headlight(Transform bus, string name, Vector3 position, Quaternion rotation, float range, float angle, float innerAngle)
    {
        GameObject lamp = new GameObject(name);
        lamp.transform.SetParent(bus, false);
        lamp.transform.SetPositionAndRotation(position, rotation);
        Light light = lamp.AddComponent<Light>();
        light.type = LightType.Spot;
        light.range = range;
        light.spotAngle = angle;
        light.innerSpotAngle = innerAngle;
        light.color = new Color(1f, 0.96f, 0.88f);
        light.shadows = LightShadows.None;
        light.enabled = false;
        return light;
    }

    // A livery sign on the body's outside facing 'outward' near 'guess': moved onto the paint or
    // glass a ray in from outside meets, 4 mm off it, square to it.
    private static TextMesh LiveryOnBody(Transform bus, Vector3 guess, Vector3 outward, float size, Vector3 unscale)
    {
        Vector3 at = guess;
        Vector3 facing = outward;
        if (BodySurface(bus, guess + outward * 3f, -outward, out RaycastHit hit))
        {
            at = hit.point + hit.normal * 0.004f;
            facing = Vector3.ProjectOnPlane(hit.normal, Vector3.up).sqrMagnitude > 0.01f ? Vector3.ProjectOnPlane(hit.normal, Vector3.up).normalized : outward;
        }
        else
        {
            Debug.LogWarning($"[Livery] no body surface found toward {outward} - the sign stays at the hull's edge.");
        }
        return LiveryText(bus, at, Quaternion.LookRotation(-facing, Vector3.up), size, unscale);
    }

    // From 'preferred' down (then up) in 4 cm steps: the first height at which rays in at the
    // back, across +-halfWidth, all meet the body's paint first (no vent, trim or lamp in front).
    private static float ClearPaintHeight(Transform bus, Bounds hull, float preferred, float halfWidth)
    {
        for (int step = 0; step < 40; step++)
        {
            float y = preferred + (step % 2 == 0 ? -1f : 1f) * (step / 2) * 0.04f;
            bool clear = true;
            for (int k = -3; k <= 3 && clear; k++)
            {
                for (float dy = -0.06f; dy <= 0.061f && clear; dy += 0.06f)
                {
                    Vector3 from = new Vector3(hull.max.x + 1f, y + dy, hull.center.z + halfWidth * k / 3f);
                    clear = NearestSkinMaterial(bus, from, Vector3.left) == "Bus_Paint";
                }
            }
            if (clear)
                return y;
        }
        Debug.LogWarning("[Livery] no clear paint across the back - the sign keeps its height.");
        return preferred;
    }

    // The material of whatever outside surface of the bus a ray meets first.
    private static string NearestSkinMaterial(Transform bus, Vector3 from, Vector3 direction)
    {
        float best = float.MaxValue;
        string material = null;
        foreach (MeshFilter filter in bus.GetComponentsInChildren<MeshFilter>(true))
        {
            Renderer renderer = filter.GetComponent<Renderer>();
            Mesh mesh = filter.sharedMesh;
            if (mesh == null || renderer == null || !renderer.enabled || filter.name.StartsWith("CompanyName"))
                continue;
            if (!renderer.bounds.IntersectRay(new Ray(from, direction)))
                continue;
            Material[] materials = renderer.sharedMaterials;
            Vector3[] vertices = mesh.vertices;
            for (int i = 0; i < vertices.Length; i++)
                vertices[i] = filter.transform.TransformPoint(vertices[i]);
            for (int sub = 0; sub < mesh.subMeshCount && sub < materials.Length; sub++)
            {
                int[] triangles = mesh.GetTriangles(sub);
                for (int t = 0; t < triangles.Length; t += 3)
                {
                    if (RayTriangle(from, direction, vertices[triangles[t]], vertices[triangles[t + 1]], vertices[triangles[t + 2]], out float d) && d < best)
                    {
                        best = d;
                        material = materials[sub] != null ? materials[sub].name : null;
                    }
                }
            }
        }
        return material;
    }

    // The nearest of the bus's outer skin (paint and window glass) along a ray, against the
    // meshes' own triangles (the paint and glass submeshes).
    private static bool BodySurface(Transform bus, Vector3 from, Vector3 direction, out RaycastHit hit)
    {
        hit = default;
        float best = float.MaxValue;
        Vector3 bestNormal = Vector3.zero;
        foreach (MeshFilter filter in bus.GetComponentsInChildren<MeshFilter>(true))
        {
            Renderer renderer = filter.GetComponent<Renderer>();
            Mesh mesh = filter.sharedMesh;
            if (mesh == null || renderer == null)
                continue;
            Material[] materials = renderer.sharedMaterials;
            Vector3[] vertices = null;
            for (int sub = 0; sub < mesh.subMeshCount && sub < materials.Length; sub++)
            {
                Material m = materials[sub];
                if (m == null || !(m.name.StartsWith("Bus_Paint") || m.name.StartsWith("Bus_Glass")))
                    continue;
                if (vertices == null)
                {
                    vertices = mesh.vertices;
                    for (int i = 0; i < vertices.Length; i++)
                        vertices[i] = filter.transform.TransformPoint(vertices[i]);
                }
                int[] triangles = mesh.GetTriangles(sub);
                for (int t = 0; t < triangles.Length; t += 3)
                {
                    Vector3 a = vertices[triangles[t]], b = vertices[triangles[t + 1]], c = vertices[triangles[t + 2]];
                    if (RayTriangle(from, direction, a, b, c, out float distance) && distance < best)
                    {
                        best = distance;
                        bestNormal = Vector3.Cross(b - a, c - a).normalized;
                    }
                }
            }
        }
        if (best == float.MaxValue)
            return false;
        if (Vector3.Dot(bestNormal, direction) > 0f)
            bestNormal = -bestNormal; // facing back along the ray, out of the body
        hit.point = from + direction * best;
        hit.normal = bestNormal;
        return true;
    }

    // Moller-Trumbore, both sides.
    private static bool RayTriangle(Vector3 origin, Vector3 direction, Vector3 a, Vector3 b, Vector3 c, out float distance)
    {
        distance = 0f;
        Vector3 ab = b - a, ac = c - a;
        Vector3 p = Vector3.Cross(direction, ac);
        float det = Vector3.Dot(ab, p);
        if (Mathf.Abs(det) < 1e-9f)
            return false;
        float inv = 1f / det;
        Vector3 s = origin - a;
        float u = Vector3.Dot(s, p) * inv;
        if (u < 0f || u > 1f)
            return false;
        Vector3 q = Vector3.Cross(s, ab);
        float v = Vector3.Dot(direction, q) * inv;
        if (v < 0f || u + v > 1f)
            return false;
        distance = Vector3.Dot(ac, q) * inv;
        return distance > 0f;
    }

    // The world's surfaces (Assets/Shaders, Assets/Textures/Ground): the route's ground in
    // textured materials projected in world space (MuavinSim/Ground - the route model has no
    // UVs), its trees in the wind (MuavinSim/Foliage), both swapped in at startup by
    // RouteSurfaces; grass clumps scattered along the road (RoadsideGrass, GrassClumps.glb); a
    // cone of light under the street lamps; plaster facades; the bus's paint under a clear coat,
    // its chrome polished, and a reflection probe riding along for them to mirror the
    // surroundings. The materials are made once in Assets/Materials/Environment - edits to them
    // are kept (delete one to have it made again).
    private const string GroundTextureFolder = "Assets/Textures/Ground";
    public const string GrassClumpsModelPath = "Assets/Models/environment/GrassClumps.glb";

    private static void SetupWorldLook()
    {
        ImportGroundTextures();

        Material asphalt = GroundMaterial("Ground_Asphalt", "Asphalt", 2.5f, Linear(2.3f, 2.3f, 2.2f), m =>
        {
            m.SetFloat("_PuddleAmount", 0.6f);
            m.SetFloat("_MacroStrength", 0.1f);
        });
        Material shoulder = GroundMaterial("Ground_Shoulder", "Asphalt", 2.5f, Linear(3.2f, 3.2f, 3.1f), m =>
        {
            m.SetFloat("_PuddleAmount", 0.4f);
            GroundLayer(m, "Gravel", 1.5f, Color.white, 0.3f, 0.1f, 2f);
        });
        Material line = GroundMaterial("Ground_RoadLine", null, 2.5f, new Color(0.9f, 0.9f, 0.88f), m =>
        {
            GroundTextures(m, "Asphalt", albedo: false);
            m.SetFloat("_NormalStrength", 0.6f);
            m.SetFloat("_SmoothnessBias", 0.1f);
            m.SetFloat("_MacroStrength", 0.05f);
            GroundLayer(m, "Asphalt", 2.5f, Linear(2.3f, 2.3f, 2.2f), 0.2f, 0.06f, 1f); // worn through
        });
        Material grass = GroundMaterial("Ground_Grass", "Grass", 3f, Linear(0.9f, 0.92f, 0.9f), m =>
        {
            m.SetColor("_VariationColor", new Color(1.15f, 1.05f, 0.75f)); // drier patches
            m.SetFloat("_VariationStrength", 0.35f);
            m.SetFloat("_MacroStrength", 0.12f);
            m.SetFloat("_WetResponse", 0.35f);
        });
        Material median = GroundMaterial("Ground_Median", "Grass", 3f, Linear(0.95f, 0.95f, 0.95f), m =>
        {
            m.SetFloat("_WetResponse", 0.35f);
            GroundLayer(m, "Gravel", 1.5f, Color.white, 0.25f, 0.1f, 2f);
        });
        Material concrete = GroundMaterial("Ground_Concrete", "Concrete", 2f, Linear(1.6f, 1.6f, 1.6f), m =>
        {
            GroundTriplanar(m);
            m.SetFloat("_WetResponse", 0.6f);
            m.SetFloat("_MacroStrength", 0.08f);
        });
        Material forecourt = GroundMaterial("Ground_Forecourt", "Concrete", 2f, Linear(0.9f, 0.9f, 0.9f), m =>
        {
            m.SetFloat("_PuddleAmount", 0.3f);
            m.SetFloat("_WetResponse", 0.8f);
        });
        Material ballast = GroundMaterial("Ground_Ballast", "Gravel", 1.2f, Linear(2f, 2.4f, 3f), m =>
        {
            GroundTriplanar(m);
            m.SetFloat("_WetResponse", 0.5f);
        });
        Material plaster = GroundMaterial("Bld_Plaster", "Plaster", 2f, Color.white, m =>
        {
            GroundTriplanar(m);
            m.SetFloat("_WetResponse", 0.3f);
            m.SetFloat("_MacroStrength", 0.06f);
        });
        // The land cover of the Ankara - Eskişehir route's ground (its models tell bare soil,
        // fields, woods and town ground apart). Tile sizes from the ones above: whole numbers of
        // their repeats fit the world's origin shifts (WorldOrigin).
        Material soil = GroundMaterial("Ground_Soil", "Gravel", 3f, Linear(1.35f, 1.0f, 0.68f), m =>
        {
            m.SetFloat("_MacroStrength", 0.14f);
            m.SetFloat("_WetResponse", 0.55f);
            GroundLayer(m, "Grass", 3f, Linear(1.1f, 1.0f, 0.6f), 0.35f, 0.15f, 4f); // dry tufts
        });
        Material field = GroundMaterial("Ground_Field", "Grass", 3f, Linear(1.35f, 1.15f, 0.55f), m =>
        {
            m.SetColor("_VariationColor", new Color(0.85f, 0.75f, 0.55f)); // ploughed strips
            m.SetFloat("_VariationStrength", 0.45f);
            m.SetFloat("_MacroStrength", 0.15f);
            m.SetFloat("_WetResponse", 0.4f);
        });
        Material forest = GroundMaterial("Ground_Forest", "Grass", 3f, Linear(0.62f, 0.78f, 0.58f), m =>
        {
            m.SetFloat("_MacroStrength", 0.12f);
            m.SetFloat("_WetResponse", 0.35f);
        });
        Material urban = GroundMaterial("Ground_Urban", "Concrete", 3f, Linear(1.15f, 1.1f, 1.02f), m =>
        {
            m.SetFloat("_MacroStrength", 0.1f);
            m.SetFloat("_WetResponse", 0.6f);
            m.SetFloat("_PuddleAmount", 0.25f);
            GroundLayer(m, "Grass", 3f, Linear(0.9f, 0.95f, 0.8f), 0.3f, 0.12f, 4f); // verges and lots
        });

        Material leaves = FoliageMaterial("Foliage_Leaves", Linear(0.06f, 0.22f, 0.03f), 0.18f, 7f);
        Material pine = FoliageMaterial("Foliage_LeavesPine", Linear(0.02f, 0.08f, 0.03f), 0.12f, 9f);
        Material poplar = FoliageMaterial("Foliage_LeavesPoplar", Linear(0.2f, 0.28f, 0.04f), 0.3f, 12f);
        // The 2026-10-13 trees' bark: swaying with their leaves (RouteSurfaces gives it its texture;
        // an untextured trunk of an older route stays as it is).
        Material bark = FoliageMaterial("Foliage_Bark", Color.white, 0.2f, 8f, m =>
        {
            m.SetFloat("_Translucency", 0f);
            m.SetFloat("_Smoothness", 0.08f);
        });
        Material clumps = FoliageMaterial("Foliage_Grass", Color.white, 0.1f, 1f, m =>
        {
            m.SetFloat("_VertexColor", 1f);
            m.EnableKeyword("_VERTEX_COLOR");
            m.SetFloat("_Cull", (float)UnityEngine.Rendering.CullMode.Off);
            m.SetFloat("_NormalUp", 0.5f);
            m.SetFloat("_Translucency", 0.6f);
            m.SetFloat("_FadeStart", 90f);
            m.SetFloat("_FadeEnd", 125f);
        });

        GameObject environment = GameObject.Find("Environment");
        if (environment == null)
        {
            Debug.LogWarning("[Look] No Environment object - run after SetupEnvironment.");
            return;
        }

        RouteSurfaces surfaces = environment.GetComponent<RouteSurfaces>() ?? environment.AddComponent<RouteSurfaces>();
        var swaps = new List<RouteSurfaces.Swap>();
        void Swap(string source, Material material)
        {
            if (material != null)
                swaps.Add(new RouteSurfaces.Swap { source = source, material = material });
        }
        Swap("Asphalt", asphalt);
        Swap("Shoulder", shoulder);
        Swap("RoadLine", line);
        Swap("Grass", grass);
        Swap("Median", median);
        Swap("Concrete", concrete);
        Swap("Fuel_Ground", forecourt);
        Swap("Ballast", ballast);
        Swap("Soil", soil);
        Swap("Field", field);
        Swap("Forest", forest);
        Swap("Urban", urban);
        Swap("Env_Leaves", leaves);
        Swap("Env_LeavesPine", pine);
        Swap("Env_LeavesPoplar", poplar);
        if (bark != null)
            swaps.Add(new RouteSurfaces.Swap { source = "Env_Bark", material = bark, texturedOnly = true });
        typeof(RouteSurfaces).GetField("swaps", PrivateInstance)?.SetValue(surfaces, swaps.ToArray());

        // Grass clumps: the model's six meshes, the plain grass tufts the most common.
        var clumpMeshes = new List<Mesh>();
        var clumpWeights = new List<float>();
        var meshesByName = new Dictionary<string, Mesh>();
        foreach (Object asset in AssetDatabase.LoadAllAssetsAtPath(GrassClumpsModelPath))
        {
            if (asset is Mesh mesh)
                meshesByName[mesh.name] = mesh;
        }
        foreach (var (name, weight) in new[] { ("Grass_ClumpA", 30f), ("Grass_ClumpB", 20f), ("Grass_DryTuft", 30f),
                     ("Weed_Thistle", 6f), ("Weed_Poppy", 5f), ("Weed_Wild", 9f) })
        {
            if (meshesByName.TryGetValue(name, out Mesh mesh))
            {
                clumpMeshes.Add(mesh);
                clumpWeights.Add(weight);
            }
        }
        RoadsideGrass roadsideGrass = environment.GetComponent<RoadsideGrass>() ?? environment.AddComponent<RoadsideGrass>();
        typeof(RoadsideGrass).GetField("meshes", PrivateInstance)?.SetValue(roadsideGrass, clumpMeshes.ToArray());
        typeof(RoadsideGrass).GetField("weights", PrivateInstance)?.SetValue(roadsideGrass, clumpWeights.ToArray());
        typeof(RoadsideGrass).GetField("material", PrivateInstance)?.SetValue(roadsideGrass, clumps);

        StreetLights streetLights = environment.GetComponent<StreetLights>();
        if (streetLights != null)
            typeof(StreetLights).GetField("coneMaterial", PrivateInstance)?.SetValue(streetLights, LightConeMaterial());

        RouteBuildings buildings = Object.FindAnyObjectByType<RouteBuildings>(FindObjectsInactive.Include);
        if (buildings != null)
        {
            typeof(RouteBuildings).GetField("facadeMaterial", PrivateInstance)?.SetValue(buildings, plaster);
            var models = (GameObject[])typeof(RouteBuildings).GetField("models", PrivateInstance)?.GetValue(buildings);
            if (models != null)
            {
                Mesh[] copies = BuildingWindowMeshes(models, out Mesh[] sources);
                typeof(RouteBuildings).GetField("windowSources", PrivateInstance)?.SetValue(buildings, sources);
                typeof(RouteBuildings).GetField("windowMeshes", PrivateInstance)?.SetValue(buildings, copies);
            }
            typeof(RouteBuildings).GetField("windowMaterial", PrivateInstance)?.SetValue(buildings, WindowMaterial());
        }

        GameObject bus = GameObject.Find("Bus");
        if (bus != null)
            SetupBusFinish(bus);

        AssetDatabase.SaveAssets();
        Debug.Log($"[Look] {swaps.Count} surface swaps, {clumpMeshes.Count} grass meshes (of 6), " +
                  $"street light cones {(streetLights != null ? "on" : "off")}, facades {(buildings != null ? "plastered" : "-")}, bus {(bus != null ? "finished" : "-")}.");
    }

    // The building models' window parts (Bld_Window, Bld_Shop - each its own mesh in the import),
    // copied with every window told apart for MuavinSim/Window: the panes grouped into windows
    // (faces sharing corners), each window a random vertex color - r which share of lit windows
    // it turns on at, g its light's tone, b 1 for a shop front. Saved under
    // Assets/Prefabs/BuildingMeshes, rebuilt every run. Out: the source meshes and their copies.
    private const string BuildingMeshFolder = "Assets/Prefabs/BuildingMeshes";

    private static Mesh[] BuildingWindowMeshes(GameObject[] models, out Mesh[] sources)
    {
        var from = new List<Mesh>();
        var to = new List<Mesh>();
        if (!AssetDatabase.IsValidFolder(BuildingMeshFolder))
            AssetDatabase.CreateFolder("Assets/Prefabs", "BuildingMeshes");
        int windows = 0;
        for (int m = 0; m < models.Length; m++)
        {
            if (models[m] == null)
                continue;
            var random = new System.Random(m * 131 + 7);
            foreach (MeshFilter filter in models[m].GetComponentsInChildren<MeshFilter>(true))
            {
                Renderer renderer = filter.GetComponent<Renderer>();
                Mesh source = filter.sharedMesh;
                Material material = renderer != null && renderer.sharedMaterials.Length > 0 ? renderer.sharedMaterials[0] : null;
                string name = material != null ? material.name : "";
                bool shop = name.StartsWith("Bld_Shop");
                if (source == null || (!shop && !name.StartsWith("Bld_Window")) || from.Contains(source))
                    continue;

                Vector3[] vertices = source.vertices;
                var colors = new Color[vertices.Length];
                // Corners welded by position (a pane may not share vertices with the next).
                var parent = new int[vertices.Length];
                for (int v = 0; v < parent.Length; v++)
                    parent[v] = v;
                int Find(int v)
                {
                    while (parent[v] != v)
                        v = parent[v] = parent[parent[v]];
                    return v;
                }
                void Union(int a, int b)
                {
                    a = Find(a);
                    b = Find(b);
                    if (a != b)
                        parent[a] = b;
                }
                var byPosition = new Dictionary<Vector3Int, int>();
                for (int v = 0; v < vertices.Length; v++)
                {
                    Vector3 p = vertices[v] * 1000f;
                    var key = new Vector3Int(Mathf.RoundToInt(p.x), Mathf.RoundToInt(p.y), Mathf.RoundToInt(p.z));
                    if (byPosition.TryGetValue(key, out int same))
                        Union(v, same);
                    else
                        byPosition[key] = v;
                }
                for (int s = 0; s < source.subMeshCount; s++)
                {
                    int[] triangles = source.GetTriangles(s);
                    for (int t = 0; t < triangles.Length; t += 3)
                    {
                        Union(triangles[t], triangles[t + 1]);
                        Union(triangles[t], triangles[t + 2]);
                    }
                }
                var islandColor = new Dictionary<int, Color>();
                for (int v = 0; v < vertices.Length; v++)
                {
                    int root = Find(v);
                    if (!islandColor.TryGetValue(root, out Color color))
                    {
                        color = new Color((float)random.NextDouble(), (float)random.NextDouble(), shop ? 1f : 0f, 1f);
                        islandColor[root] = color;
                        windows++;
                    }
                    colors[v] = color;
                }

                Mesh copy = Object.Instantiate(source);
                copy.name = $"{models[m].name}_{name}";
                copy.colors = colors;
                string path = $"{BuildingMeshFolder}/{copy.name}.asset";
                AssetDatabase.DeleteAsset(path);
                AssetDatabase.CreateAsset(copy, path);
                from.Add(source);
                to.Add(copy);
            }
        }
        Debug.Log($"[Look] building windows told apart: {windows} windows in {to.Count} window parts.");
        sources = from.ToArray();
        return to.ToArray();
    }

    // A color given in linear values, as Unity's color properties take it (gamma).
    private static Color Linear(float r, float g, float b) => new Color(r, g, b).gamma;

    // The ground textures: albedo in sRGB, normal maps as such, roughness linear; all repeat.
    private static void ImportGroundTextures()
    {
        foreach (string guid in AssetDatabase.FindAssets("t:Texture2D", new[] { GroundTextureFolder }))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (!(AssetImporter.GetAtPath(path) is TextureImporter importer))
                continue;
            bool normal = path.EndsWith("_Normal.png");
            bool linear = normal || path.EndsWith("_Roughness.png");
            TextureImporterType type = normal ? TextureImporterType.NormalMap : TextureImporterType.Default;
            if (importer.textureType == type && importer.sRGBTexture == !linear && importer.wrapMode == TextureWrapMode.Repeat
                && importer.anisoLevel == 8 && importer.maxTextureSize == 2048)
                continue;
            importer.textureType = type;
            importer.sRGBTexture = !linear;
            importer.wrapMode = TextureWrapMode.Repeat;
            importer.anisoLevel = 8;
            importer.mipmapEnabled = true;
            importer.maxTextureSize = 2048;
            importer.SaveAndReimport();
        }
    }

    private static Texture2D GroundTexture(string set, string map) =>
        AssetDatabase.LoadAssetAtPath<Texture2D>($"{GroundTextureFolder}/{set}/{set}_{map}.png");

    private static void GroundTextures(Material material, string set, bool albedo = true)
    {
        if (albedo)
            material.SetTexture("_BaseMap", GroundTexture(set, "Color"));
        material.SetTexture("_BumpMap", GroundTexture(set, "Normal"));
        material.SetTexture("_RoughnessMap", GroundTexture(set, "Roughness"));
    }

    private static Material GroundMaterial(string name, string set, float tile, Color tint, System.Action<Material> configure = null)
    {
        string path = $"{EnvironmentMaterialFolder}/{name}.mat";
        Material material = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (material != null)
            return material;
        Shader shader = Shader.Find("MuavinSim/Ground");
        if (shader == null)
        {
            Debug.LogWarning("[Look] MuavinSim/Ground shader not found.");
            return null;
        }
        material = new Material(shader) { name = name };
        if (set != null)
            GroundTextures(material, set);
        material.SetFloat("_TileSize", tile);
        material.SetColor("_BaseColor", tint);
        configure?.Invoke(material);
        material.enableInstancing = true;
        AssetDatabase.CreateAsset(material, path);
        return material;
    }

    // A second texture set showing through in noise patches ('coverage' of the surface, patches
    // 'patchTiles' base tiles across).
    private static void GroundLayer(Material material, string set, float tile, Color tint, float coverage, float softness, float patchTiles)
    {
        material.SetFloat("_Layer2", 1f);
        material.EnableKeyword("_LAYER2");
        material.SetTexture("_Layer2Map", GroundTexture(set, "Color"));
        material.SetTexture("_Layer2Bump", GroundTexture(set, "Normal"));
        material.SetTexture("_Layer2Roughness", GroundTexture(set, "Roughness"));
        material.SetColor("_Layer2Color", tint);
        material.SetFloat("_Layer2Tile", tile);
        material.SetFloat("_Layer2Coverage", coverage);
        material.SetFloat("_Layer2Softness", softness);
        material.SetFloat("_Layer2NoiseTiles", patchTiles);
    }

    private static void GroundTriplanar(Material material)
    {
        material.SetFloat("_Triplanar", 1f);
        material.EnableKeyword("_TRIPLANAR");
    }

    private static Material FoliageMaterial(string name, Color color, float sway, float height, System.Action<Material> configure = null)
    {
        string path = $"{EnvironmentMaterialFolder}/{name}.mat";
        Material material = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (material != null)
            return material;
        Shader shader = Shader.Find("MuavinSim/Foliage");
        if (shader == null)
        {
            Debug.LogWarning("[Look] MuavinSim/Foliage shader not found.");
            return null;
        }
        material = new Material(shader) { name = name };
        material.SetColor("_BaseColor", color);
        material.SetFloat("_WindStrength", sway);
        material.SetFloat("_WindHeight", height);
        material.SetFloat("_Translucency", 0.5f);
        configure?.Invoke(material);
        material.enableInstancing = true;
        AssetDatabase.CreateAsset(material, path);
        return material;
    }

    private static Material WindowMaterial()
    {
        string path = $"{EnvironmentMaterialFolder}/Window_Lit.mat";
        Material material = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (material != null)
            return material;
        Shader shader = Shader.Find("MuavinSim/Window");
        if (shader == null)
            return null;
        material = new Material(shader) { name = "Window_Lit", enableInstancing = true };
        AssetDatabase.CreateAsset(material, path);
        return material;
    }

    private static Material LightConeMaterial()
    {
        string path = $"{EnvironmentMaterialFolder}/Light_Cone.mat";
        Material material = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (material != null)
            return material;
        Shader shader = Shader.Find("MuavinSim/LightCone");
        if (shader == null)
            return null;
        material = new Material(shader) { name = "Light_Cone", enableInstancing = true };
        AssetDatabase.CreateAsset(material, path);
        return material;
    }

    // The bus's paint under a clear coat (URP Complex Lit), its chrome polished, and a realtime
    // reflection probe at its middle for them to mirror the road and the sky. The probe's near
    // clip reaches past the bus's own corners, so it sees the surroundings and not the bus.
    private static void SetupBusFinish(GameObject bus)
    {
        Material paint = AssetDatabase.LoadAssetAtPath<Material>($"{BusMaterialFolder}/Bus_Paint.mat");
        Shader complexLit = Shader.Find("Universal Render Pipeline/Complex Lit");
        if (paint != null && complexLit != null)
        {
            if (paint.shader != complexLit)
                paint.shader = complexLit;
            paint.SetFloat("_Metallic", 0.25f);
            paint.SetFloat("_Smoothness", 0.6f);
            paint.SetFloat("_ClearCoat", 1f);
            paint.EnableKeyword("_CLEARCOAT");
            paint.SetFloat("_ClearCoatMask", 1f);
            paint.SetFloat("_ClearCoatSmoothness", 0.95f);
            EditorUtility.SetDirty(paint);
        }
        foreach (string name in new[] { "Bus_Chrome", "Gauge_Chrome" })
        {
            Material chrome = AssetDatabase.LoadAssetAtPath<Material>($"{BusMaterialFolder}/{name}.mat");
            if (chrome == null)
                continue;
            chrome.SetFloat("_Metallic", 1f);
            chrome.SetFloat("_Smoothness", 0.93f);
            EditorUtility.SetDirty(chrome);
        }

        Transform old = bus.transform.Find("PaintReflections");
        if (old != null)
            Object.DestroyImmediate(old.gameObject);
        BoxCollider hull = bus.GetComponent<BoxCollider>();
        GameObject holder = new GameObject("PaintReflections");
        holder.transform.SetParent(bus.transform, false);
        holder.transform.localPosition = hull != null ? hull.center : Vector3.up * 1.8f;
        ReflectionProbe probe = holder.AddComponent<ReflectionProbe>();
        probe.mode = UnityEngine.Rendering.ReflectionProbeMode.Realtime;
        probe.refreshMode = UnityEngine.Rendering.ReflectionProbeRefreshMode.EveryFrame;
        probe.timeSlicingMode = UnityEngine.Rendering.ReflectionProbeTimeSlicingMode.IndividualFaces;
        probe.resolution = 128;
        probe.hdr = true;
        probe.size = new Vector3(30f, 16f, 30f);
        probe.nearClipPlane = 7.5f;
        probe.farClipPlane = 400f;
        probe.importance = 2;
        probe.boxProjection = false;
    }

    // The radio on the dashboard's center console right of the wheel (BusRadio, RadioUnit: E / R
    // at the wheel), and the company's name on the bus (BusLivery): along both sides on the lower
    // band of the windows, and across the back. The bus is unrotated here: front -X, door +Z.
    // Working outside mirrors (BusMirrors): a glass on each mirror head - over the model's
    // Mirror_Glass_L/R if it has them, else over the head's chrome face - 4 mm proud of it,
    // facing the driver, showing a reflection camera's picture. The bus is unrotated here:
    // front -X, so the glasses face +X.
    private static void SetupMirrors(GameObject bus)
    {
        Transform busTransform = bus.transform;
        foreach (Transform old in busTransform.GetComponentsInChildren<Transform>(true))
        {
            if (old != null && old.name.StartsWith("MirrorGlass_"))
                Object.DestroyImmediate(old.gameObject);
        }
        Transform eye = FindDeep(busTransform, "Point_DriverEye");
        Material glassMaterial = MirrorGlassMaterial();
        var glasses = new List<Renderer>();
        foreach (string side in new[] { "L", "R" })
        {
            Bounds? face = null;
            Transform modelGlass = FindDeep(busTransform, $"Mirror_Glass_{side}");
            if (modelGlass != null)
            {
                face = CombinedRendererBounds(modelGlass.gameObject, null);
                foreach (Renderer own in modelGlass.GetComponentsInChildren<Renderer>(true))
                    own.enabled = false; // the working glass goes over it
            }
            else
            {
                Transform head = FindDeep(busTransform, $"Mirror_Head_{side}");
                if (head == null)
                    continue;
                foreach (Renderer r in head.GetComponentsInChildren<Renderer>(true))
                {
                    if (!System.Array.Exists(r.sharedMaterials, m => m != null && m.name.StartsWith("Bus_Chrome")))
                        continue;
                    Bounds rb = r.bounds;
                    if (face.HasValue)
                    {
                        Bounds f = face.Value;
                        f.Encapsulate(rb);
                        face = f;
                    }
                    else
                        face = rb;
                }
            }
            if (!face.HasValue)
                continue;
            Bounds b = face.Value;
            GameObject quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            Object.DestroyImmediate(quad.GetComponent<Collider>());
            quad.name = $"MirrorGlass_{side}";
            quad.transform.SetParent(busTransform, false);
            // A Quad shows its -Z side: +Z points away from the driver (forward, -X).
            quad.transform.SetPositionAndRotation(new Vector3(b.max.x + 0.004f, b.center.y, b.center.z), Quaternion.LookRotation(-busTransform.right, busTransform.up));
            Vector3 lossy = busTransform.lossyScale;
            quad.transform.localScale = new Vector3(Mathf.Max(0.05f, b.size.z) / lossy.z, Mathf.Max(0.05f, b.size.y) / lossy.y, 1f);
            Renderer renderer = quad.GetComponent<Renderer>();
            renderer.sharedMaterial = glassMaterial;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            glasses.Add(renderer);
        }
        BusMirrors mirrors = bus.GetComponent<BusMirrors>() ?? bus.AddComponent<BusMirrors>();
        typeof(BusMirrors).GetField("glasses", PrivateInstance)?.SetValue(mirrors, glasses.ToArray());
        Debug.Log($"[Mirrors] {glasses.Count} working mirrors{(glasses.Count > 0 ? $", glass {glasses[0].transform.lossyScale.x:0.00} x {glasses[0].transform.lossyScale.y:0.00} m" : "")}.");
    }

    private static Material MirrorGlassMaterial()
    {
        string path = $"{BusMaterialFolder}/Bus_MirrorGlass.mat";
        Material material = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (material != null)
            return material;
        material = new Material(Shader.Find("Universal Render Pipeline/Unlit")) { name = "Bus_MirrorGlass" };
        material.SetColor("_BaseColor", new Color(0.92f, 0.94f, 0.96f));
        AssetDatabase.CreateAsset(material, path);
        return material;
    }

    private static void SetupBusRadioAndLivery(GameObject bus)
    {
        Transform busTransform = bus.transform;
        Vector3 lossy = busTransform.lossyScale;
        Vector3 unscale = new Vector3(1f / lossy.x, 1f / lossy.y, 1f / lossy.z);

        BusRadio radio = bus.GetComponent<BusRadio>() ?? bus.AddComponent<BusRadio>();
        Transform dashConsole = FindDeep(busTransform, "DashConsole"); // the center console's top, right of the wheel (SetupTachograph)
        if (dashConsole != null)
        {
            GameObject unit = new GameObject("RadioUnit");
            unit.transform.SetParent(busTransform, false);
            unit.transform.SetPositionAndRotation(dashConsole.position, dashConsole.rotation);
            unit.transform.localScale = unscale;
            GameObject box = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Object.DestroyImmediate(box.GetComponent<Collider>());
            box.name = "Body";
            box.transform.SetParent(unit.transform, false);
            box.transform.localPosition = new Vector3(0f, 0.03f, 0f);
            box.transform.localScale = new Vector3(0.19f, 0.06f, 0.12f);
            box.GetComponent<Renderer>().sharedMaterial = GetOrCreateLitMaterial("Radio_Body", new Color(0.05f, 0.05f, 0.06f));
            GameObject textObj = new GameObject("Display");
            textObj.transform.SetParent(unit.transform, false);
            textObj.transform.SetLocalPositionAndRotation(new Vector3(0f, 0.035f, 0.062f), Quaternion.Euler(0f, 180f, 0f));
            TextMesh text = textObj.AddComponent<TextMesh>();
            text.font = UiTheme.Font;
            text.fontSize = 60;
            text.characterSize = 0.0011f;
            text.anchor = TextAnchor.MiddleCenter;
            text.color = new Color(0.45f, 0.8f, 1f);
            textObj.GetComponent<MeshRenderer>().sharedMaterial = UiTheme.Font.material;
            BoxCollider aim = unit.AddComponent<BoxCollider>();
            aim.isTrigger = true;
            aim.center = new Vector3(0f, 0.04f, 0f);
            aim.size = new Vector3(0.26f, 0.12f, 0.2f);
            RadioUnit radioUnit = unit.AddComponent<RadioUnit>();
            SetPrompt(radioUnit, "E - Radyo: kanal değiştir");
            typeof(BusRadio).GetField("speakerPoint", PrivateInstance)?.SetValue(radio, unit.transform);
            typeof(BusRadio).GetField("display", PrivateInstance)?.SetValue(radio, text);
        }

        BusLivery livery = bus.GetComponent<BusLivery>() ?? bus.AddComponent<BusLivery>();
        // The garage's accessories (BusMods), when their model is in.
        typeof(BusLivery).GetField("modParts", PrivateInstance)?.SetValue(livery, AssetDatabase.LoadAssetAtPath<GameObject>(BusModPartsModelPath));
        Bounds hull = CombinedRendererBounds(bus, null);
        Transform glassNode = FindDeep(busTransform, "Bus_Glass_Windows");
        Transform shieldNode = FindDeep(busTransform, "Bus_Glass_Windshield");
        float windowBottom = glassNode != null ? CombinedRendererBounds(glassNode.gameObject, null).min.y : hull.min.y + 1.6f;
        if (shieldNode != null)
            windowBottom = Mathf.Min(windowBottom, CombinedRendererBounds(shieldNode.gameObject, null).min.y); // as before the split
        var letters = new List<TextMesh>();
        // Sides: just above the window line's bottom edge, the middle of the bus; across the
        // back. Each put on the body itself - found by a ray in from outside, since the hull's
        // bounds reach out to the mirrors - a hair off it, facing out along it (a TextMesh reads
        // from its -Z side).
        foreach (float side in new[] { -1f, 1f })
        {
            Vector3 at = new Vector3(hull.center.x + 0.8f, windowBottom + 0.22f, side < 0f ? hull.min.z - 0.015f : hull.max.z + 0.015f);
            letters.Add(LiveryOnBody(busTransform, at, new Vector3(0f, 0f, side), 0.024f, unscale));
        }
        // The back: the plain paint nearest under the rear window - clear of the vents and trim
        // the model has across it - checked across the sign's width.
        float backY = ClearPaintHeight(busTransform, hull, windowBottom + 0.05f, 0.75f);
        Vector3 back = new Vector3(hull.max.x + 0.015f, backY, hull.center.z);
        letters.Add(LiveryOnBody(busTransform, back, Vector3.right, 0.016f, unscale));
        typeof(BusLivery).GetField("letters", PrivateInstance)?.SetValue(livery, letters.ToArray());
        Debug.Log($"[Livery] radio {(dashConsole != null ? "on the center console" : "missing")}, {letters.Count} company signs.");
    }

    private static TextMesh LiveryText(Transform bus, Vector3 position, Quaternion rotation, float size, Vector3 unscale)
    {
        GameObject textObj = new GameObject("CompanyName");
        textObj.transform.SetParent(bus, false);
        textObj.transform.SetPositionAndRotation(position, rotation);
        textObj.transform.localScale = unscale;
        TextMesh text = textObj.AddComponent<TextMesh>();
        text.font = UiTheme.Font;
        text.fontSize = 100;
        text.fontStyle = FontStyle.Bold;
        text.characterSize = size;
        text.anchor = TextAnchor.MiddleCenter;
        text.alignment = TextAlignment.Center;
        text.color = new Color(0.95f, 0.96f, 0.98f);
        text.text = "ANADOLU TURİZM";
        textObj.GetComponent<MeshRenderer>().sharedMaterial = UiTheme.Font.material;
        return text;
    }

    internal static Transform FindDeep(Transform root, string name)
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
        var bayMarkers = new List<Transform>();
        foreach (Transform child in busTransform)
        {
            if (child.name.StartsWith(LuggageBayPrefix))
                bayMarkers.Add(child);
        }
        bayMarkers.Sort((x, y) => string.CompareOrdinal(x.name, y.name));
        if (bayMarkers.Count == 0)
            Debug.LogWarning($"[BusInterior] No '{LuggageBayPrefix}*' in the model - the bus has no luggage bays.");
        foreach (Transform marker in bayMarkers)
        {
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
        SplitWindshield(busTransform);
        if (steeringWheel != null)
        {
            WrapSteeringWheel(steeringWheel);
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
        SetupServiceCallDisplay(bus, steeringWheel);
        SetupGauges(bus, steeringWheel);
        SetupBusWeatherGear(bus);
        SetupBusDrivingGear(bus);
        SetupBusRadioAndLivery(bus);
        SetupMirrors(bus);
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

        SetupServiceTrolley(busTransform, galley, seatBlockBounds, hullBounds, seatingFront, aisleZ, floorY);

        Debug.Log($"[BusInterior] {seats.Count} seats in {seatBlocks.Count} blocks, aisle z={aisleZ:0.00} (±{aisleHalfWidth:0.00}), floor y={floorY:0.00}, " +
                  $"{doorLeaves.Count} doors, {bays.Count} luggage bays, passenger door on {(doorSide < 0f ? "-Z" : "+Z")} side at x={doorX:0.00} (stairs from y={stairsFootY:0.00}), galley {(galley != null ? "found" : "missing")}.");

        // Passengers queue outside the door; NpcFollower seats them once the bus stands still.
        return CreateBusPoint(busTransform, "PassengerBoardingPoint",
            new Vector3(doorX, groundY, hullFaceZ + doorSide * 1.5f));
    }

    public const string ServiceTrolleyModelPath = "Assets/Models/equipments/ServiceTrolley.glb";

    // The catering trolley (ServiceTrolley): parked in the aisle just behind the galley, pushed
    // along the aisle from the first row to just short of the rear bench, on the deck.
    private static void SetupServiceTrolley(Transform bus, Transform galley, List<Bounds> seatBlocks, Bounds hull, float seatingFront, float aisleZ, float floorY)
    {
        GameObject model = AssetDatabase.LoadAssetAtPath<GameObject>(ServiceTrolleyModelPath);
        if (model == null)
        {
            Debug.Log("[Trolley] no model - the bus has no catering trolley.");
            return;
        }
        float railFront = seatingFront + 0.4f;
        float railBack = float.MinValue;
        foreach (Bounds b in seatBlocks)
            railBack = Mathf.Max(railBack, b.size.z > hull.size.z * 0.6f ? b.min.x - 0.5f : b.max.x);
        if (railBack <= railFront)
            railBack = railFront + 1f;
        float parkX = galley != null ? CombinedRendererBounds(galley.gameObject, null).max.x + 0.45f : railFront + 0.5f;
        parkX = Mathf.Clamp(parkX, railFront, railBack);

        GameObject root = new GameObject("ServiceTrolley");
        root.transform.SetParent(bus, false);
        Vector3 park = bus.InverseTransformPoint(new Vector3(parkX, floorY, aisleZ));
        root.transform.localPosition = park;
        root.transform.localRotation = Quaternion.LookRotation(Vector3.left, Vector3.up); // its front (+Z) to the bus's front
        GameObject instance = (GameObject)PrefabUtility.InstantiatePrefab(model, root.transform);
        instance.transform.localPosition = Vector3.zero;
        instance.transform.localRotation = Quaternion.identity;
        foreach (Collider c in instance.GetComponentsInChildren<Collider>())
            Object.DestroyImmediate(c);
        // Aimed at, not walked into (it stands in the aisle).
        BoxCollider reach = root.AddComponent<BoxCollider>();
        reach.isTrigger = true;
        reach.center = new Vector3(0f, 0.55f, 0f);
        reach.size = new Vector3(0.5f, 1.1f, 0.9f);
        ServiceTrolley trolley = root.AddComponent<ServiceTrolley>();
        var type = typeof(ServiceTrolley);
        type.GetField("park", PrivateInstance)?.SetValue(trolley, park);
        type.GetField("railFront", PrivateInstance)?.SetValue(trolley, bus.InverseTransformPoint(new Vector3(railFront, floorY, aisleZ)).x);
        type.GetField("railBack", PrivateInstance)?.SetValue(trolley, bus.InverseTransformPoint(new Vector3(railBack, floorY, aisleZ)).x);
        type.GetField("aisleZ", PrivateInstance)?.SetValue(trolley, park.z);
        type.GetField("floorY", PrivateInstance)?.SetValue(trolley, park.y);
        Debug.Log($"[Trolley] parked at {park} (bus space), aisle {railFront:0.00}..{railBack:0.00}.");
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
        // Under the luggage bays' floors, not through them: a plate above a bay's floor hid low
        // bags (a small one is 14 cm) and blocked aiming at them to take them out.
        float plateTop = wallBottom + 0.1f;
        foreach (Bounds bay in bays)
            plateTop = Mathf.Min(plateTop, bay.min.y);
        Rect footprint = Rect.MinMaxRect(hull.min.x, hull.min.z, hull.max.x, hull.max.z);
        foreach (Rect piece in SubtractRects(footprint, stairwells))
            AddWorldBox(parent, "BottomPlate", new Vector3(piece.xMin, plateTop - 0.1f, piece.yMin), new Vector3(piece.xMax, plateTop, piece.yMax));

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

        // The windows: a thin box on each flat pane of glass (the walls above stand at the hull's
        // widest - mirrors and all - and left gaps by the panes people jumped out through). The
        // curved windscreen is left to the front wall: a box around it would fill the dash.
        foreach (Bounds pane in GlassPanes(bus, doorLeaves))
        {
            float thinnest = Mathf.Min(pane.size.x, Mathf.Min(pane.size.y, pane.size.z));
            if (thinnest > MaxPaneDepth || pane.size.y < 0.2f)
                continue;
            Vector3 pad = Vector3.Max(Vector3.zero, Vector3.one * 0.05f - pane.size) * 0.5f;
            AddWorldBox(parent, "Glass", pane.min - pad, pane.max + pad);
        }

        return driverSeatCollider;
    }

    private const float MaxPaneDepth = 0.12f; // thicker than this (a curved screen's box): no collider

    // Every separate pane drawn with a glass material (Bus_Glass*), as world bounds - whether
    // the glass is a mesh of its own or a material slot of a bigger one. Not the doors' (their
    // leaves have their own colliders and slide away: a fixed box there would shut the doorway).
    private static List<Bounds> GlassPanes(Transform bus, List<Transform> doorLeaves)
    {
        var panes = new List<Bounds>();
        foreach (MeshRenderer renderer in bus.GetComponentsInChildren<MeshRenderer>())
        {
            if (renderer.name.StartsWith("Door_") || doorLeaves.Exists(leaf => leaf != null && renderer.transform.IsChildOf(leaf)))
                continue;
            MeshFilter filter = renderer.GetComponent<MeshFilter>();
            Mesh mesh = filter != null ? filter.sharedMesh : null;
            if (mesh == null || !mesh.isReadable)
                continue;
            Material[] materials = renderer.sharedMaterials;
            Vector3[] vertices = null;
            Matrix4x4 toWorld = filter.transform.localToWorldMatrix;
            for (int sub = 0; sub < mesh.subMeshCount && sub < materials.Length; sub++)
            {
                if (materials[sub] == null || !materials[sub].name.StartsWith("Bus_Glass"))
                    continue;
                vertices ??= mesh.vertices;
                int[] triangles = mesh.GetTriangles(sub);
                var root = new int[vertices.Length];
                for (int i = 0; i < root.Length; i++)
                    root[i] = i;
                var byPosition = new Dictionary<Vector3Int, int>();
                foreach (int index in triangles)
                {
                    Vector3Int key = Vector3Int.RoundToInt(vertices[index] * 1000f);
                    if (byPosition.TryGetValue(key, out int same))
                        Union(root, index, same);
                    else
                        byPosition[key] = index;
                }
                for (int t = 0; t + 2 < triangles.Length; t += 3)
                {
                    Union(root, triangles[t], triangles[t + 1]);
                    Union(root, triangles[t], triangles[t + 2]);
                }
                var byPiece = new Dictionary<int, Bounds>();
                foreach (int index in triangles)
                {
                    Vector3 world = toWorld.MultiplyPoint3x4(vertices[index]);
                    int piece = FindRoot(root, index);
                    if (byPiece.TryGetValue(piece, out Bounds bounds))
                    {
                        bounds.Encapsulate(world);
                        byPiece[piece] = bounds;
                    }
                    else
                    {
                        byPiece[piece] = new Bounds(world, Vector3.zero);
                    }
                }
                panes.AddRange(byPiece.Values);
            }
        }
        return panes;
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
            // The coffee in its cup: a column inside the cup's walls, below the rim.
            new DrinkProps.HeldModel
            {
                drink = DrinkType.Coffee, model = LoadModel(CoffeeCupModelPath), height = 0.085f,
                liquidBottom = 0.02f, liquidTop = 0.07f, liquidDiameter = 0.055f, // inside the cup's narrower lower walls
            },
            new DrinkProps.HeldModel { drink = DrinkType.Supplies, model = LoadModel(SupplyCrateModelPath), height = 0.22f },
            new DrinkProps.HeldModel { drink = DrinkType.CounterRefill, model = LoadModel(DepotCrateModelPath), height = 0.164f },
        };
        EditorUtility.SetDirty(props);
    }

    public const string KettleModelPath = "Assets/Models/equipments/Kettle.glb";
    public const string CoffeeMachineModelPath = "Assets/Models/equipments/CoffeeMachine.glb";
    public const string CoffeeCupModelPath = "Assets/Models/equipments/CoffeeCup.glb";
    public const string CoffeePodModelPath = "Assets/Resources/DepotPicker/CoffeePod.glb";
    public const string GalleyBinModelPath = "Assets/Models/equipments/GalleyBin.glb";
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
            ("CoffeeDispenser", DrinkType.Coffee, "E - Kahve yap"),
        };
        float width = g.size.x / stands.Length;
        for (int i = 0; i < stands.Length; i++)
        {
            Bounds section = new Bounds();
            section.SetMinMax(new Vector3(g.min.x + width * i, floorY, g.min.z), new Vector3(g.min.x + width * (i + 1), top, g.max.z));
            CreateDispenser(bus, stands[i].name, stands[i].drink, section, false,
                new Vector3(section.center.x, top, propsZ), stands[i].prompt, aisleSide);
        }

        // The waste flap low in the counter's aisle side, under the first section (GalleyBin):
        // the collected empties go in here.
        float aisleFace = aisleSide > 0f ? g.max.z : g.min.z;
        GameObject bin = new GameObject("GalleyBin");
        bin.transform.SetParent(bus, false);
        bin.transform.position = new Vector3(g.min.x + width * 0.5f, floorY + 0.32f, aisleFace + aisleSide * 0.025f);
        bin.transform.rotation = Quaternion.LookRotation(new Vector3(0f, 0f, aisleSide), Vector3.up);
        Vector3 lossyBin = bus.lossyScale;
        bin.transform.localScale = new Vector3(1f / lossyBin.x, 1f / lossyBin.y, 1f / lossyBin.z);
        BoxCollider binBox = bin.AddComponent<BoxCollider>();
        binBox.size = new Vector3(Mathf.Min(width * 0.85f, 0.32f), 0.4f, 0.05f);
        GameObject binModel = LoadModel(GalleyBinModelPath);
        if (binModel != null)
        {
            GameObject flap = ModelFit.Instantiate(binModel, bin.transform, 0.4f, null, "BinFlap");
            flap.transform.localPosition = new Vector3(0f, -0.2f, 0f);
            // Its face (Point_Front) turned out to the aisle (the bin's +Z).
            Transform face = FindDeep(flap.transform, "Point_Front");
            if (face != null)
            {
                Vector3 out_ = bin.transform.InverseTransformPoint(face.position) - flap.transform.localPosition;
                out_.y = 0f;
                if (out_.sqrMagnitude > 1e-6f)
                    flap.transform.localRotation = Quaternion.FromToRotation(out_.normalized, Vector3.forward) * flap.transform.localRotation;
            }
        }
        else
        {
            GameObject plate = Primitive(PrimitiveType.Cube, bin.transform, new Vector3(binBox.size.x, 0.4f, 0.012f), new Color(0.7f, 0.72f, 0.75f));
            plate.transform.localPosition = Vector3.zero;
            GameObject slot = Primitive(PrimitiveType.Cube, bin.transform, new Vector3(binBox.size.x * 0.7f, 0.06f, 0.014f), new Color(0.08f, 0.08f, 0.09f));
            slot.transform.localPosition = new Vector3(0f, 0.12f, 0.002f);
        }
        GalleyBin binUse = bin.AddComponent<GalleyBin>();
        SetPrompt(binUse, "E - Çöp");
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
    // 'aisleSide': which way along the bus's Z the aisle is from the counter (+1 / -1).
    private static void CreateDispenser(Transform bus, string name, DrinkType drink, Bounds counterWorld, bool visibleCounter, Vector3 propsWorld, string prompt, float aisleSide = -1f)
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
                // The kettle is used on its own (TeaKettle): water on, brew, a stale pot out.
                GameObject kettleUse = new GameObject("KettleUse");
                kettleUse.transform.SetParent(top, false);
                kettleUse.transform.localPosition = new Vector3(0f, 0.14f, -0.1f);
                kettleUse.AddComponent<BoxCollider>().size = new Vector3(0.2f, 0.28f, 0.2f);
                SetPrompt(kettleUse.AddComponent<TeaKettle>(), "E - Çaydanlık");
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
            case DrinkType.Coffee:
            {
                // The capsule machine at the back, its spout and the finished cup (Point_Cup,
                // GalleyAppliances) towards the aisle, the capsules in front of it.
                float toAisle = aisleSide >= 0f ? 1f : -1f;
                GameObject machineModel = LoadModel(CoffeeMachineModelPath);
                GameObject machine;
                if (machineModel != null)
                    machine = ModelFit.Instantiate(machineModel, top, 0.3f, null, "CoffeeMachine");
                else
                {
                    // Built facing +Z, turned to the aisle below.
                    machine = new GameObject("CoffeeMachine");
                    machine.transform.SetParent(top, false);
                    Color body = new Color(0.12f, 0.12f, 0.13f), steel = new Color(0.6f, 0.62f, 0.65f);
                    Primitive(PrimitiveType.Cube, machine.transform, new Vector3(0.14f, 0.3f, 0.1f), body).transform.localPosition = new Vector3(0f, 0.15f, -0.03f);
                    Primitive(PrimitiveType.Cube, machine.transform, new Vector3(0.11f, 0.012f, 0.08f), steel).transform.localPosition = new Vector3(0f, 0.006f, 0.055f);
                    Primitive(PrimitiveType.Cube, machine.transform, new Vector3(0.14f, 0.07f, 0.09f), body).transform.localPosition = new Vector3(0f, 0.265f, 0.06f);
                    Primitive(PrimitiveType.Cylinder, machine.transform, new Vector3(0.02f, 0.012f, 0.02f), steel).transform.localPosition = new Vector3(0f, 0.218f, 0.07f);
                    Transform placeholderCup = new GameObject("Point_Cup").transform;
                    placeholderCup.SetParent(machine.transform, false);
                    placeholderCup.localPosition = new Vector3(0f, 0.012f, 0.065f);
                    machine.transform.localRotation = Quaternion.Euler(0f, toAisle > 0f ? 0f : 180f, 0f);
                }
                PlaceProp(machine, new Vector3(0f, 0f, -toAisle * 0.11f));
                Transform cup = FindDeep(machine.transform, "Point_Cup");
                if (cup != null && machineModel != null)
                {
                    // Its spout turned to the aisle, whichever way it was made.
                    Vector3 toCup = top.InverseTransformPoint(cup.position) - machine.transform.localPosition;
                    toCup.y = 0f;
                    if (toCup.sqrMagnitude > 1e-6f)
                        machine.transform.localRotation = Quaternion.FromToRotation(toCup.normalized, new Vector3(0f, 0f, toAisle)) * machine.transform.localRotation;
                }
                if (cup == null)
                {
                    cup = new GameObject("Point_Cup").transform;
                    cup.SetParent(top, false);
                    cup.localPosition = new Vector3(0f, 0.012f, -toAisle * 0.11f + toAisle * 0.075f);
                }
                if (LoadModel(CoffeePodModelPath) == null)
                {
                    // Small capsules (AddItems' stand-in is a bottle-sized cylinder).
                    foreach (Vector3 at in new[] { new Vector3(-0.03f, 0f, toAisle * 0.1f), new Vector3(0.03f, 0f, toAisle * 0.1f), new Vector3(-0.03f, 0f, toAisle * 0.16f), new Vector3(0.03f, 0f, toAisle * 0.16f) })
                        PlaceProp(Primitive(PrimitiveType.Cylinder, items, new Vector3(0.036f, 0.016f, 0.036f), DrinkTypes.DisplayColor(DrinkType.Coffee)), at + Vector3.up * 0.016f);
                }
                else
                AddItems(items, drink, CoffeePodModelPath, 0.032f, null,
                    new Vector3(-0.03f, 0f, toAisle * 0.1f), new Vector3(0.03f, 0f, toAisle * 0.1f),
                    new Vector3(-0.03f, 0f, toAisle * 0.16f), new Vector3(0.03f, 0f, toAisle * 0.16f));
                break;
            }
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
    // Each bus model's materials in their own folder (they share names - Bus_Paint, ... - but
    // not colors): the scene's Bus_Big in Assets/Materials/Bus, the others in a subfolder.
    private const string DefaultBusMaterialFolder = "Assets/Materials/Bus";
    private static string BusMaterialFolder = DefaultBusMaterialFolder;
    private static string CurrentBusModel = "Bus_Big";
    private const string StopMaterialFolder = "Assets/Materials/Stop";

    private static void ApplyBusMaterials(Transform bus) => ApplyModelMaterials(bus, BusMaterialFolder);

    // The conductor's seat to sit in (CrewSeat, E): the hips on its cushion facing the road,
    // getting up into the aisle beside it; a trigger over the seat to aim at.
    private const string MuavinSeatName = "Seat_Muavin";

    private static void SetupMuavinSeat(Transform bus, Bounds hull)
    {
        Transform seat = FindDeep(bus, MuavinSeatName);
        if (seat == null)
            return;
        Bounds b = CombinedRendererBounds(seat.gameObject, null);
        GameObject holder = new GameObject("MuavinSeat");
        holder.transform.SetParent(bus, false);
        holder.transform.SetPositionAndRotation(b.center, bus.rotation);
        BoxCollider trigger = holder.AddComponent<BoxCollider>();
        trigger.isTrigger = true;
        Vector3 lossy = holder.transform.lossyScale;
        trigger.size = new Vector3((b.size.x + 0.15f) / lossy.x, (b.size.y + 0.1f) / lossy.y, (b.size.z + 0.15f) / lossy.z);

        // The model's Point_MuavinSeat (5 cm over the cushion, +Z the way it faces), or the
        // cushion's height in the seat's bounds, facing the road.
        GameObject seatPoint = new GameObject("MuavinSeatPoint");
        seatPoint.transform.SetParent(holder.transform, false);
        Transform marker = FindDeep(bus, "Point_MuavinSeat");
        if (marker != null)
            seatPoint.transform.SetPositionAndRotation(marker.position - bus.up * 0.05f,
                Quaternion.LookRotation(Vector3.ProjectOnPlane(marker.forward, bus.up), bus.up));
        else
            seatPoint.transform.SetPositionAndRotation(new Vector3(b.center.x, b.min.y + b.size.y * 0.35f, b.center.z),
                Quaternion.LookRotation(-bus.right, bus.up)); // front -X
        GameObject standPoint = new GameObject("MuavinStandPoint");
        standPoint.transform.SetParent(holder.transform, false);
        float aisleward = Mathf.Sign(hull.center.z - b.center.z);
        standPoint.transform.position = new Vector3(b.center.x, b.min.y + 0.05f, b.center.z + aisleward * (b.extents.z + 0.35f));

        CrewSeat crewSeat = holder.AddComponent<CrewSeat>();
        typeof(CrewSeat).GetField("seatPoint", PrivateInstance)?.SetValue(crewSeat, seatPoint.transform);
        typeof(CrewSeat).GetField("standPoint", PrivateInstance)?.SetValue(crewSeat, standPoint.transform);
        SetPrompt(crewSeat, "E - Muavin koltuğuna otur");
        Debug.Log($"[Bus] conductor seat at {seatPoint.transform.position}, getting up at {standPoint.transform.position}.");
    }

    internal static void ApplyModelMaterials(Transform model, string folder)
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
                    if (copy.name.StartsWith("Bus_Glass"))
                        MakeWindowGlass(copy);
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
        // Glowing parts (the gauges' marks and needles): glTFast's emissiveFactor.
        Color emission = source.HasProperty("emissiveFactor") ? source.GetColor("emissiveFactor") : Color.black;
        if (emission.maxColorComponent > 0.001f)
        {
            material.EnableKeyword("_EMISSION");
            material.SetColor("_EmissionColor", emission);
            material.globalIlluminationFlags = MaterialGlobalIlluminationFlags.None;
        }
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

    // Real window glass: see-through with a slight grey-green tint, smooth and reflective -
    // not the frosted white the first model's material came in as.
    private static void MakeWindowGlass(Material material)
    {
        MakeTransparent(material);
        material.SetColor("_BaseColor", new Color(0.13f, 0.16f, 0.16f, 0.25f));
        material.SetFloat("_Metallic", 0f);
        material.SetFloat("_Smoothness", 0.95f);
        material.SetFloat("_SpecularHighlights", 1f);
        material.SetFloat("_EnvironmentReflections", 1f);
        material.SetFloat("_Cull", (float)UnityEngine.Rendering.CullMode.Off);
        // Metallic workflow, reflections faded with the alpha like the rest: premultiplied
        // (preserve-specular) glass reflects the sky at full strength off both faces - a white haze.
        material.SetFloat("_WorkflowMode", 1f);
        material.DisableKeyword("_SPECULAR_SETUP");
        material.SetFloat("_BlendModePreserveSpecular", 0f);
        material.DisableKeyword("_ALPHAPREMULTIPLY_ON");
        EditorUtility.SetDirty(material);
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

    // The steering wheel came as a bare ring in the dashboard's plastic, without texture
    // coordinates: a copy of its mesh gets them - around the rim (u, tiled) and around the tube
    // (v), the hub and spokes mapped flat - and it's wrapped in leather (SteeringLeather: grain,
    // a perforated grip band and a pale stitch along the inner seam, made here once).
    private const string SteeringLeatherFolder = "Assets/Textures/Bus";
    public const string BusModPartsModelPath = "Assets/Models/equipments/BusModParts.glb";

    private static void WrapSteeringWheel(Transform wheel)
    {
        MeshFilter filter = wheel.GetComponentInChildren<MeshFilter>(true);
        MeshRenderer renderer = filter != null ? filter.GetComponent<MeshRenderer>() : null;
        if (filter == null || renderer == null || filter.sharedMesh == null)
            return;
        Mesh source = filter.sharedMesh;
        // A wheel modeled with its own texture coordinates and material keeps them.
        if (source.uv != null && source.uv.Length == source.vertexCount && renderer.sharedMaterial != null && !renderer.sharedMaterial.name.StartsWith("Bus_Dash"))
            return;
        Vector3[] vertices = source.vertices;
        Bounds b = source.bounds;
        // The wheel's axis: its thinnest direction.
        int axis = b.size.x < b.size.y ? (b.size.x < b.size.z ? 0 : 2) : (b.size.y < b.size.z ? 1 : 2);
        int ua = (axis + 1) % 3, va = (axis + 2) % 3;
        float maxRadius = 0f;
        var radii = new float[vertices.Length];
        for (int i = 0; i < vertices.Length; i++)
        {
            Vector3 d = vertices[i] - b.center;
            radii[i] = new Vector2(d[ua], d[va]).magnitude;
            maxRadius = Mathf.Max(maxRadius, radii[i]);
        }
        float ringSum = 0f;
        int ringCount = 0;
        for (int i = 0; i < vertices.Length; i++)
        {
            if (radii[i] > maxRadius * 0.6f)
            {
                ringSum += radii[i];
                ringCount++;
            }
        }
        float ring = ringCount > 0 ? ringSum / ringCount : maxRadius * 0.85f;
        var uv = new Vector2[vertices.Length];
        for (int i = 0; i < vertices.Length; i++)
        {
            Vector3 d = vertices[i] - b.center;
            if (radii[i] > maxRadius * 0.6f)
            {
                float around = Mathf.Atan2(d[va], d[ua]) / (2f * Mathf.PI) + 0.5f;
                float tube = Mathf.Atan2(d[axis], radii[i] - ring) / (2f * Mathf.PI) + 0.5f;
                uv[i] = new Vector2(around * 10f, tube);
            }
            else
            {
                uv[i] = new Vector2(d[ua] * 3f, 0.12f + Mathf.Repeat(d[va] * 0.6f, 0.14f)); // hub and spokes: flat, in plain leather (between the stitch and the grip band)
            }
        }

        string model = CurrentBusModel;
        string meshPath = $"Assets/Models/busses/Generated/{model}_SteeringWheel.asset";
        Mesh mesh = Object.Instantiate(source);
        mesh.name = $"{source.name} (leather)";
        mesh.uv = uv;
        mesh.RecalculateTangents();
        AssetDatabase.DeleteAsset(meshPath);
        AssetDatabase.CreateAsset(mesh, meshPath);
        filter.sharedMesh = mesh;
        renderer.sharedMaterial = SteeringLeatherMaterial();
    }

    private static Material SteeringLeatherMaterial()
    {
        string albedoPath = $"{SteeringLeatherFolder}/SteeringLeather.png";
        string normalPath = $"{SteeringLeatherFolder}/SteeringLeather_Normal.png";
        if (AssetDatabase.LoadAssetAtPath<Texture2D>(albedoPath) == null || AssetDatabase.LoadAssetAtPath<Texture2D>(normalPath) == null)
        {
            if (!AssetDatabase.IsValidFolder("Assets/Textures"))
                AssetDatabase.CreateFolder("Assets", "Textures");
            if (!AssetDatabase.IsValidFolder(SteeringLeatherFolder))
                AssetDatabase.CreateFolder("Assets/Textures", "Bus");
            const int size = 512;
            var height = new float[size * size];
            var albedo = new Texture2D(size, size, TextureFormat.RGBA32, false);
            float Noise(float x, float y, float period)
            {
                // Tiling value noise: the texture repeats around the rim seamlessly.
                float n = 0f, amp = 0.5f, freq = 1f;
                for (int o = 0; o < 4; o++)
                {
                    n += amp * Mathf.PerlinNoise(Mathf.Repeat(x * freq, period) + o * 17.3f, Mathf.Repeat(y * freq, period) + o * 5.1f);
                    amp *= 0.5f;
                    freq *= 2f;
                }
                return n;
            }
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float u = (float)x / size, v = (float)y / size;
                    // Pebbled grain: cells of a fine noise, pressed in at their edges.
                    float grain = Noise(u * 64f, v * 64f, 64f);
                    float pebble = Mathf.Abs(Mathf.Sin(u * 2f * Mathf.PI * 48f + grain * 6f) * Mathf.Sin(v * 2f * Mathf.PI * 48f + grain * 6f));
                    float h = grain * 0.6f + pebble * 0.4f;
                    // The grip band (the palm side, v 0.3 - 0.7): little perforations.
                    bool grip = v > 0.3f && v < 0.7f;
                    if (grip)
                    {
                        float pu = Mathf.Repeat(u * 64f, 1f) - 0.5f, pv = Mathf.Repeat(v * 64f, 1f) - 0.5f;
                        if (pu * pu + pv * pv < 0.04f)
                            h -= 0.6f;
                    }
                    // The stitch along the inner seam (v ~ 0): short pale dashes.
                    bool stitch = Mathf.Abs(v - 0.02f) < 0.008f && Mathf.Repeat(u * 40f, 1f) < 0.6f;
                    height[y * size + x] = h;
                    Color leather = Color.Lerp(new Color(0.045f, 0.04f, 0.038f), new Color(0.085f, 0.075f, 0.07f), grain);
                    if (grip)
                        leather *= 0.85f;
                    if (stitch)
                        leather = new Color(0.55f, 0.52f, 0.47f);
                    albedo.SetPixel(x, y, leather);
                }
            }
            albedo.Apply();
            File.WriteAllBytes(albedoPath, albedo.EncodeToPNG());
            var normal = new Texture2D(size, size, TextureFormat.RGBA32, false);
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = height[y * size + (x + 1) % size] - height[y * size + (x + size - 1) % size];
                    float dy = height[((y + 1) % size) * size + x] - height[((y + size - 1) % size) * size + x];
                    Vector3 n = new Vector3(-dx * 2.5f, -dy * 2.5f, 1f).normalized;
                    normal.SetPixel(x, y, new Color(n.x * 0.5f + 0.5f, n.y * 0.5f + 0.5f, n.z * 0.5f + 0.5f, 1f));
                }
            }
            normal.Apply();
            File.WriteAllBytes(normalPath, normal.EncodeToPNG());
            Object.DestroyImmediate(albedo);
            Object.DestroyImmediate(normal);
            AssetDatabase.ImportAsset(albedoPath);
            AssetDatabase.ImportAsset(normalPath);
            if (AssetImporter.GetAtPath(normalPath) is TextureImporter importer)
            {
                importer.textureType = TextureImporterType.NormalMap;
                importer.SaveAndReimport();
            }
        }
        Material material = GetOrCreateLitMaterial("Bus_SteeringLeather", Color.white);
        material.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>(albedoPath));
        material.SetTexture("_BumpMap", AssetDatabase.LoadAssetAtPath<Texture2D>(normalPath));
        material.EnableKeyword("_NORMALMAP");
        material.SetFloat("_BumpScale", 0.8f);
        material.SetFloat("_Smoothness", 0.42f);
        material.SetFloat("_Metallic", 0f);
        EditorUtility.SetDirty(material);
        return material;
    }

    // The windows came as one mesh with the windshield: its faces looking forward (the front,
    // local -X) go to a piece of their own, Bus_Glass_Windshield, so a window film (BusMods)
    // darkens the passengers' windows but never the driver's view.
    private static void SplitWindshield(Transform bus)
    {
        Transform windows = FindDeep(bus, "Bus_Glass_Windows");
        MeshFilter filter = windows != null ? windows.GetComponent<MeshFilter>() : null;
        MeshRenderer renderer = filter != null ? filter.GetComponent<MeshRenderer>() : null;
        if (filter == null || renderer == null || filter.sharedMesh == null || filter.sharedMesh.subMeshCount != 1)
            return;
        Mesh source = filter.sharedMesh;
        Vector3[] vertices = source.vertices;
        int[] triangles = source.triangles;
        var front = new List<int>();
        var rest = new List<int>();
        for (int t = 0; t < triangles.Length; t += 3)
        {
            Vector3 a = windows.TransformPoint(vertices[triangles[t]]), b = windows.TransformPoint(vertices[triangles[t + 1]]), c = windows.TransformPoint(vertices[triangles[t + 2]]);
            Vector3 n = bus.InverseTransformDirection(Vector3.Cross(b - a, c - a)).normalized;
            (n.x < -0.55f ? front : rest).AddRange(new[] { triangles[t], triangles[t + 1], triangles[t + 2] });
        }
        if (front.Count == 0 || rest.Count == 0)
            return;
        string model = CurrentBusModel;
        Mesh Piece(List<int> tris, string suffix)
        {
            Mesh mesh = Object.Instantiate(source);
            mesh.name = $"{source.name} ({suffix})";
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();
            string path = $"Assets/Models/busses/Generated/{model}_Glass{suffix}.asset";
            AssetDatabase.DeleteAsset(path);
            AssetDatabase.CreateAsset(mesh, path);
            return mesh;
        }
        filter.sharedMesh = Piece(rest, "Windows");
        GameObject shield = new GameObject("Bus_Glass_Windshield");
        shield.transform.SetParent(windows.parent, false);
        shield.transform.SetLocalPositionAndRotation(windows.localPosition, windows.localRotation);
        shield.transform.localScale = windows.localScale;
        shield.AddComponent<MeshFilter>().sharedMesh = Piece(front, "Windshield");
        MeshRenderer shieldRenderer = shield.AddComponent<MeshRenderer>();
        shieldRenderer.sharedMaterials = renderer.sharedMaterials;
        shieldRenderer.shadowCastingMode = renderer.shadowCastingMode;
        Debug.Log($"[Glass] {model}: windshield {front.Count / 3} triangles split from {rest.Count / 3 + front.Count / 3}.");
    }

    private static Material GetOrCreateLitMaterial(string name, Color color, string folder = null)
    {
        folder ??= BusMaterialFolder;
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

        if (name == "RestStop")
            AddSeatMarkers(instance.transform);

        GameObject prefab = PrefabUtility.SaveAsPrefabAsset(instance, prefabPath);
        Object.DestroyImmediate(instance);
        return prefab;
    }

    // Where people can sit at the rest stop, read off the model's pieces (no colliders there):
    // the tea garden's tables (flat tops ~0.9 m square) with stools around them, and the
    // benches (long flat seats with a backrest behind). Each seat gets a Point_Seat_* on its
    // top facing the way a sitter looks (at the table; away from the backrest), each table a
    // Point_Table_* on its top - RestStopCrowd seats people there.
    private static void AddSeatMarkers(Transform stop)
    {
        var tables = new List<Bounds>();
        var stools = new List<Bounds>();
        var benchSeats = new List<Bounds>();
        var backrests = new List<Bounds>();
        foreach (string partName in new[] { "TeaGarden", "Benches" })
        {
            Transform part = stop.Find(partName);
            if (part == null)
                continue;
            foreach (Bounds b in MeshPieces(part))
            {
                Vector3 size = b.size;
                if (size.y < 0.08f && size.x > 0.6f && size.x < 1.4f && size.z > 0.6f && size.z < 1.4f && b.max.y > 0.8f && b.max.y < 1.1f)
                    tables.Add(b);
                else if (size.x < 0.5f && size.z < 0.5f && size.y > 0.25f && b.max.y > 0.5f && b.max.y < 0.75f)
                    stools.Add(b);
                else if (size.y < 0.1f && Mathf.Max(size.x, size.z) > 1.2f && b.max.y > 0.55f && b.max.y < 0.8f)
                    benchSeats.Add(b);
                else if (size.y > 0.2f && size.y < 0.5f && Mathf.Min(size.x, size.z) < 0.12f && Mathf.Max(size.x, size.z) > 1.2f)
                    backrests.Add(b);
            }
        }

        void Marker(string markerName, Vector3 at, Vector3 facing)
        {
            GameObject marker = new GameObject(markerName);
            marker.transform.SetParent(stop, false);
            facing.y = 0f;
            marker.transform.SetPositionAndRotation(at, Quaternion.LookRotation(facing.sqrMagnitude > 0.001f ? facing.normalized : Vector3.forward, Vector3.up));
        }

        int seat = 0;
        for (int t = 0; t < tables.Count; t++)
            Marker($"Point_Table_{t + 1}", new Vector3(tables[t].center.x, tables[t].max.y, tables[t].center.z), Vector3.forward);
        foreach (Bounds stool in stools)
        {
            // Facing the nearest table.
            Vector3 best = Vector3.zero;
            float bestDistance = float.MaxValue;
            foreach (Bounds table in tables)
            {
                float d = Vector3.Distance(new Vector3(stool.center.x, 0f, stool.center.z), new Vector3(table.center.x, 0f, table.center.z));
                if (d < bestDistance)
                {
                    bestDistance = d;
                    best = table.center;
                }
            }
            if (bestDistance > 1.5f)
                continue;
            Marker($"Point_Seat_{++seat}", new Vector3(stool.center.x, stool.max.y, stool.center.z), best - stool.center);
        }
        foreach (Bounds bench in benchSeats)
        {
            // Two places along it, facing away from its backrest.
            Vector3 away = Vector3.back;
            foreach (Bounds back in backrests)
            {
                Vector3 off = bench.center - back.center;
                off.y = 0f;
                if (off.magnitude < 0.6f)
                    away = off;
            }
            Vector3 along = bench.size.x > bench.size.z ? Vector3.right : Vector3.forward;
            float half = Mathf.Max(bench.size.x, bench.size.z) * 0.25f;
            foreach (float side in new[] { -1f, 1f })
                Marker($"Point_Seat_{++seat}", new Vector3(bench.center.x, bench.max.y, bench.center.z) + along * (half * side), away);
        }
        Debug.Log($"[RestStop] {tables.Count} tables, {seat} seats marked ({stools.Count} stools, {benchSeats.Count} benches).");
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

    internal static Bounds CombinedRendererBounds(GameObject primary, Transform extra)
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

    // Every bus of the catalog (BusCatalog), built from its model the same way as the scene's
    // ("Bus", Bus_Big - which stays in the scene) and saved as a network prefab: TripManager
    // swaps the bus in service for one of these (index = catalog index; null without a model).
    // Each gets the route the scene's bus carries (RoadGenerator) and its own materials.
    private const string BusPrefabFolder = "Assets/Prefabs/Buses";

    private static GameObject[] BuildBusPrefabs()
    {
        var prefabs = new GameObject[BusCatalog.All.Length];
        GameObject sceneBus = GameObject.Find("Bus");
        if (sceneBus == null)
            return prefabs;
        if (!AssetDatabase.IsValidFolder(BusPrefabFolder))
            AssetDatabase.CreateFolder("Assets/Prefabs", "Buses");
        RoadGenerator sceneRoad = sceneBus.GetComponent<RoadGenerator>();
        sceneBus.name = "Bus__scene"; // out of SetupBusModel's way (it replaces "Bus")
        try
        {
            for (int i = 0; i < BusCatalog.All.Length; i++)
            {
                string model = BusCatalog.All[i].model;
                string path = $"Assets/Models/busses/{model}.glb";
                if (AssetDatabase.LoadAssetAtPath<GameObject>(path) == null)
                {
                    Debug.Log($"[Buses] {model}: no model yet - it borrows the scene's bus body.");
                    continue;
                }
                // Generated meshes (hatch details, wipers) per model - the scene's Bus_Big keeps its own.
                CurrentBusModel = model == "Bus_Big" ? "Bus_BigPrefab" : model;
                BusMaterialFolder = model == "Bus_Big" ? DefaultBusMaterialFolder : $"{DefaultBusMaterialFolder}/{model}";
                if (!AssetDatabase.IsValidFolder(BusMaterialFolder))
                    AssetDatabase.CreateFolder(DefaultBusMaterialFolder, model);

                SetupBusModel(path);
                GameObject variant = GameObject.Find("Bus");
                if (variant == null)
                    continue;
                RoadGenerator road = variant.GetComponent<RoadGenerator>();
                if (sceneRoad != null && road != null)
                    EditorUtility.CopySerialized(sceneRoad, road); // the route (its model is found by name at run time)
                SetupBusFinish(variant);
                variant.name = model;
                KeepWhenOwnerLeaves(variant);
                BusSeatMerge.Merge(variant, CurrentBusModel); // the seats one renderer
                prefabs[i] = PrefabUtility.SaveAsPrefabAsset(variant, $"{BusPrefabFolder}/{model}.prefab");
                Object.DestroyImmediate(variant);
                Debug.Log($"[Buses] {model}: prefab built.");
            }
        }
        finally
        {
            CurrentBusModel = "Bus_Big";
            BusMaterialFolder = DefaultBusMaterialFolder;
            sceneBus.name = "Bus";
        }
        AssetDatabase.SaveAssets();
        return prefabs;
    }

    private const string BusNetworkPrefabsPath = "Assets/Prefabs/Buses/BusNetworkPrefabs.asset";

    private static void SetupNetworkManager(GameObject playerPrefab, Transform[] spawnPoints, GameObject[] busPrefabs = null)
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
        // The buses TripManager spawns.
        if (busPrefabs != null)
        {
            AssetDatabase.DeleteAsset(BusNetworkPrefabsPath);
            NetworkPrefabsList list = ScriptableObject.CreateInstance<NetworkPrefabsList>();
            foreach (GameObject prefab in busPrefabs)
            {
                if (prefab != null)
                    list.Add(new NetworkPrefab { Prefab = prefab });
            }
            AssetDatabase.CreateAsset(list, BusNetworkPrefabsPath);
            networkManager.NetworkConfig.Prefabs.NetworkPrefabsLists.Add(list);
        }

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
        // Over the title screen (MainMenu, 5) and the lobby (0), under the HUDs' notices.
        canvas.sortingOrder = 10;
        CanvasScaler settingsScaler = canvasObj.AddComponent<CanvasScaler>();
        settingsScaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        settingsScaler.referenceResolution = new Vector2(1600f, 900f);
        settingsScaler.matchWidthOrHeight = 1f;
        canvasObj.AddComponent<GraphicRaycaster>();

        // ESC: the settings.
        GameObject settingsRoot = CreateMenuBackdrop(canvasObj.transform, "SettingsBackdrop");
        Transform settings = CreateMenuCard(settingsRoot.transform, "SettingsCard", new Vector2(560f, 880f));
        CreateLabel(settings, "Ayarlar", 30, FontStyle.Bold);
        Text sensitivityLabel = CreateLabel(settings, "Fare hassasiyeti", 16, FontStyle.Normal);
        Slider sensitivitySlider = CreateSlider(settings, "SensitivitySlider", 0.5f, 10f, 3f);
        Text volumeLabel = CreateLabel(settings, "Ana ses", 16, FontStyle.Normal);
        Slider volumeSlider = CreateSlider(settings, "VolumeSlider", 0f, 1f, 1f);
        Text musicLabel = CreateLabel(settings, "Müzik ve radyo", 16, FontStyle.Normal);
        Slider musicSlider = CreateSlider(settings, "MusicSlider", 0f, 1f, 0.6f);
        Text effectsLabel = CreateLabel(settings, "Efekt sesleri", 16, FontStyle.Normal);
        Slider effectsSlider = CreateSlider(settings, "EffectsSlider", 0f, 1f, 0.8f);
        Text fovLabel = CreateLabel(settings, "Görüş açısı (FPS)", 16, FontStyle.Normal);
        Slider fovSlider = CreateSlider(settings, "FovSlider", 50f, 100f, 60f);
        Text distanceLabel = CreateLabel(settings, "Kamera uzaklığı (TPS)", 16, FontStyle.Normal);
        Slider distanceSlider = CreateSlider(settings, "DistanceSlider", 0.6f, 2f, 1f);
        Button[] viewButtons = CreateButtonRow(settings, "ViewRow", "Kafa sallanması: Açık", "Oyuncu isimleri: Açık");
        Button headBobButton = viewButtons[0];
        CreateMenuSpacer(settings, 10f);
        Button resumeButton = CreateButton(settings, "Devam");
        Button controlsButton = CreateButton(settings, "Kontroller");
        Button mainMenuButton = CreateButton(settings, "Ana menü");
        Button quitButton = CreateButton(settings, "Oyundan çık");

        // P: the developer tools.
        GameObject devRoot = CreateMenuBackdrop(canvasObj.transform, "DevBackdrop");
        Transform right = CreateMenuCard(devRoot.transform, "DevCard", new Vector2(640f, 1010f));
        CreateLabel(right, "Geliştirici araçları", 28, FontStyle.Bold);
        Text fpsText = CreateLabel(right, "FPS: --", 16, FontStyle.Normal);
        Text positionText = CreateLabel(right, "Konum: -", 16, FontStyle.Normal);
        Button resetPositionButton = CreateButton(right, "Konumu sıfırla");
        CreateLabel(right, "Dünya", 18, FontStyle.Bold);
        Text environmentText = CreateLabel(right, "Saat --:-- - Hava -", 16, FontStyle.Normal);
        Button[] weatherButtons = CreateButtonRow(right, "WeatherRow", "Güneşli", "Bulutlu", "Yağmurlu");
        Slider hourSlider = CreateSlider(right, "HourSlider", 0f, 24f, 9f);
        Button[] speedButtons = CreateButtonRow(right, "TimeSpeedRow", "Zaman x1", "x10", "x60", "Durdur");
        CreateLabel(right, "Kariyer", 18, FontStyle.Bold);
        Text careerText = CreateLabel(right, "Seviye - Kasa -", 16, FontStyle.Normal);
        Button[] moneyButtons = CreateButtonRow(right, "MoneyRow", "+1.000 TL", "+10.000 TL", "-1.000 TL");
        Button[] levelButtons = CreateButtonRow(right, "LevelRow", "Seviye +1", "Seviye -1", "Oyunu sıfırla");
        Text busText = CreateLabel(right, "Otobüs: -", 16, FontStyle.Normal);
        Button[] busButtons = CreateButtonRow(right, "BusRow", "Önceki otobüs", "Sonraki otobüs");
        CreateLabel(right, "Otobüs ve yol", 18, FontStyle.Bold);
        var commandButtons = new List<Button>(); // in DevCommands.Command order
        commandButtons.AddRange(CreateButtonRow(right, "EngineRow", "Motoru onar", "Motoru boz"));
        commandButtons.AddRange(CreateButtonRow(right, "TireRow", "Lastikleri yenile", "Lastik patlat"));
        commandButtons.AddRange(CreateButtonRow(right, "StockRow", "İkramları doldur", "Başlangıca al"));
        commandButtons.AddRange(CreateButtonRow(right, "RoadRow", "Takografı sıfırla", "Polis çevirmesi"));
        commandButtons.AddRange(CreateButtonRow(right, "FuelRow", "Depoyu doldur", "Yakıtı bitir"));
        commandButtons.AddRange(CreateButtonRow(right, "PowerRow", "-100 hp / -100 Nm", "+100 hp / +100 Nm"));
        Button devCloseButton = CreateButton(right, "Kapat (P)");

        canvasObj.SetActive(true);

        SettingsMenu menu = canvasObj.AddComponent<SettingsMenu>();
        var menuType = typeof(SettingsMenu);
        void Set(string field, object value) => menuType.GetField(field, PrivateInstance)?.SetValue(menu, value);
        Set("settingsRoot", settingsRoot);
        Set("sensitivitySlider", sensitivitySlider);
        Set("sensitivityValueText", sensitivityLabel);
        Set("volumeSlider", volumeSlider);
        Set("volumeValueText", volumeLabel);
        Set("musicSlider", musicSlider);
        Set("musicValueText", musicLabel);
        Set("effectsSlider", effectsSlider);
        Set("effectsValueText", effectsLabel);
        Set("fovSlider", fovSlider);
        Set("fovValueText", fovLabel);
        Set("distanceSlider", distanceSlider);
        Set("distanceValueText", distanceLabel);
        Set("resumeButton", resumeButton);
        Set("controlsButton", controlsButton);
        Set("headBobButton", headBobButton);
        Set("namesButton", viewButtons[1]);
        Set("mainMenuButton", mainMenuButton);
        Set("quitButton", quitButton);
        Set("devRoot", devRoot);
        Set("fpsText", fpsText);
        Set("positionText", positionText);
        Set("resetPositionButton", resetPositionButton);
        Set("devCloseButton", devCloseButton);
        Set("environmentText", environmentText);
        Set("weatherButtons", weatherButtons);
        Set("hourSlider", hourSlider);
        Set("speedButtons", speedButtons);
        Set("careerText", careerText);
        Set("moneyButtons", moneyButtons);
        Set("levelButtons", levelButtons);
        Set("busText", busText);
        Set("busButtons", busButtons);
        Set("commandButtons", commandButtons.ToArray());
    }

    // A full-screen dimmer holding a menu card.
    private static GameObject CreateMenuBackdrop(Transform canvas, string name)
    {
        GameObject backdrop = new GameObject(name, typeof(RectTransform), typeof(Image));
        backdrop.transform.SetParent(canvas, false);
        RectTransform rect = backdrop.GetComponent<RectTransform>();
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.sizeDelta = Vector2.zero;
        backdrop.GetComponent<Image>().color = new Color(0.01f, 0.02f, 0.04f, 0.62f);
        return backdrop;
    }

    // A rounded card in the middle, its rows stacked at their own heights.
    private static Transform CreateMenuCard(Transform backdrop, string name, Vector2 size)
    {
        GameObject card = new GameObject(name, typeof(RectTransform), typeof(Image));
        card.transform.SetParent(backdrop, false);
        RectTransform rect = card.GetComponent<RectTransform>();
        rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
        rect.sizeDelta = size;
        UiTheme.ApplyPanelStyle(card.GetComponent<Image>(), new Color(0.07f, 0.08f, 0.11f, 0.96f));
        VerticalLayoutGroup layout = card.AddComponent<VerticalLayoutGroup>();
        layout.padding = new RectOffset(32, 32, 26, 26);
        layout.spacing = 8f;
        layout.childAlignment = TextAnchor.UpperCenter;
        layout.childForceExpandHeight = false;
        layout.childForceExpandWidth = true;
        layout.childControlHeight = true; // each row at its LayoutElement height
        layout.childControlWidth = true;
        return card.transform;
    }

    private static void CreateMenuSpacer(Transform parent, float height)
    {
        GameObject spacer = new GameObject("Spacer", typeof(RectTransform));
        spacer.transform.SetParent(parent, false);
        spacer.AddComponent<LayoutElement>().preferredHeight = height;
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
        bodyText.font = UiTheme.Font;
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

        CreateLabel(browsePanel.transform, "Çok oyunculu", 28, FontStyle.Bold);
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

        Button createRoomButton = CreateButton(browseButtonRow.transform, "Oda kur");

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

        CreateLabel(createPanel.transform, "Oda kur", 24, FontStyle.Bold);
        CreateLabel(createPanel.transform, "Oda adı", 14, FontStyle.Normal);
        InputField roomNameInput = CreateInputField(createPanel.transform, "Muavin odası", false);
        Toggle passwordToggle = CreateToggle(createPanel.transform, "Şifreli oda");
        CreateLabel(createPanel.transform, "Şifre", 14, FontStyle.Normal);
        InputField roomPasswordInput = CreateInputField(createPanel.transform, "Şifre", true);
        roomPasswordInput.interactable = false;
        Button startHostingButton = CreateButton(createPanel.transform, "Odayı aç");
        Button backFromCreateButton = CreateButton(createPanel.transform, "Geri");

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

        CreateLabel(passwordPromptPanel.transform, "Şifreyi gir", 22, FontStyle.Bold);
        InputField joinPasswordInput = CreateInputField(passwordPromptPanel.transform, "Şifre", true);
        Button confirmJoinPasswordButton = CreateButton(passwordPromptPanel.transform, "Katıl");
        Button cancelJoinPasswordButton = CreateButton(passwordPromptPanel.transform, "Vazgeç");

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
        text.font = UiTheme.Font;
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
        placeholderText.font = UiTheme.Font;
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
        labelText.font = UiTheme.Font;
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
        text.font = UiTheme.Font;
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

    // Buttons side by side in one row of the panel.
    private static Button[] CreateButtonRow(Transform parent, string name, params string[] labels)
    {
        GameObject row = new GameObject(name, typeof(RectTransform));
        row.transform.SetParent(parent, false);
        LayoutElement rowLayout = row.AddComponent<LayoutElement>();
        rowLayout.preferredHeight = 40f;
        rowLayout.flexibleHeight = 0f; // not stretched into a card's spare room
        HorizontalLayoutGroup layout = row.AddComponent<HorizontalLayoutGroup>();
        layout.childForceExpandHeight = false;
        layout.spacing = 8f;
        layout.childForceExpandWidth = true;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        var buttons = new Button[labels.Length];
        for (int i = 0; i < labels.Length; i++)
            buttons[i] = CreateButton(row.transform, labels[i]);
        return buttons;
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
        text.font = UiTheme.Font;
        text.fontSize = 16;
        text.fontStyle = FontStyle.Bold;
        text.alignment = TextAnchor.MiddleCenter;
        text.color = Color.white;
        text.text = label;

        return button;
    }
}
