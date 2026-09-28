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

        GameObject ground = GameObject.Find("Ground");
        if (ground == null)
        {
            ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
            ground.name = "Ground";
            ground.transform.position = Vector3.zero;
        }
        // 5x the original scale (5 -> 25, i.e. a 250x250m plane) so the drivable bus has
        // room to actually go somewhere instead of driving off the edge in a few seconds.
        ground.transform.localScale = new Vector3(25f, 1f, 25f);

        // These used to be static scene objects for single-player testing.
        // Players are now spawned at runtime from the network prefab instead.
        DestroyIfExists("Player");
        DestroyIfExists("Main Camera");

        SetupInteractables();
        Transform busBoardingPoint = SetupBusModel();
        var (smallBag, cabinBag, largeBag) = BaggageSceneSetup.SetupBaggageCompartmentAndData();
        SetupNpcFollowers(busBoardingPoint, smallBag, cabinBag, largeBag);

        // The trip (departure time, stops, rest break, report) - a pre-placed NetworkObject
        // like everything else here.
        DestroyIfExists("TripManager");
        GameObject trip = new GameObject("TripManager");
        trip.AddComponent<NetworkObject>();
        trip.AddComponent<TripManager>();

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

    // Three static, pre-placed NetworkObjects (same pattern as SetupInteractables/
    // SetupBusModel - not spawned from a prefab at runtime) so every client sees them in
    // the same starting spots. Each one reuses BuildHumanoidVisual/HumanoidLimbAnimator for
    // the same low-poly walk-cycle look as the player, and NpcFollower drives them toward
    // whichever connected player is nearest, server-authoritative - until all their ticket's
    // bags are delivered, at which point it walks to busBoardingPoint and despawns instead
    // (real boarding isn't implemented yet).
    //
    // Ticket generation lives here (not BaggageSceneSetup) because it needs to assign each
    // slot to a specific passenger; the resulting (size, color, code) list per passenger is
    // then handed to BaggageSceneSetup.SpawnPassengerBags so the physical bags in the
    // baggage area carry the exact same codes.
    private static void SetupNpcFollowers(Transform busBoardingPoint, BaggageItemData smallBag, BaggageItemData cabinBag, BaggageItemData largeBag)
    {
        DestroyIfExists("NpcFollowers");

        GameObject root = new GameObject("NpcFollowers");
        // Lined up just beside the passenger bag grid (see BaggageSceneSetup.SpawnPassengerBags),
        // where they wait for their bags.
        Vector3 baggageArea = BaggageSceneSetup.CompartmentPosition;
        Vector3[] positions =
        {
            baggageArea + new Vector3(3.5f, 1f, 2.5f),
            baggageArea + new Vector3(3.5f, 1f, 4f),
            baggageArea + new Vector3(3.5f, 1f, 5.5f),
        };
        string[] passengerNames = { "Yolcu 1", "Yolcu 2", "Yolcu 3" };
        BaggageItemData[] sizeTiers = { smallBag, cabinBag, largeBag };

        var allBags = new List<(BaggageItemData size, byte colorIndex, short code)>();
        var usedCodes = new HashSet<short>();

        // Each ticket gets its own seat on the bus (distinct, random).
        BusInterior bus = busBoardingPoint != null ? busBoardingPoint.GetComponentInParent<BusInterior>() : null;
        int seatCount = bus != null ? Mathf.Max(1, bus.SeatCount) : positions.Length;
        var freeSeats = new List<int>();
        for (int s = 0; s < seatCount; s++)
            freeSeats.Add(s);

        for (int i = 0; i < positions.Length; i++)
        {
            PassengerTicket ticket = GenerateTicket(sizeTiers, usedCodes);
            int pick = Random.Range(0, freeSeats.Count);
            ticket.seatIndex = (byte)freeSeats[pick];
            freeSeats.RemoveAt(pick);
            SetupNpcFollower(root.transform, $"NpcFollower_{i}", positions[i], passengerNames[i], ticket, busBoardingPoint);

            for (int slot = 0; slot < ticket.bagCount; slot++)
                allBags.Add((sizeTiers[(int)ticket.GetSize(slot)], ticket.GetColorIndex(slot), ticket.GetCode(slot)));
        }

        BaggageSceneSetup.SpawnPassengerBags(allBags);
    }

    // 3-digit codes (100-999) unique across all 3 passengers' bags combined, so a delivered
    // bag's code can never accidentally match a different passenger's still-open slot.
    private static PassengerTicket GenerateTicket(BaggageItemData[] sizeTiers, HashSet<short> usedCodes)
    {
        var ticket = new PassengerTicket
        {
            bagCount = (byte)Random.Range(1, 5), // 1-4 bags inclusive
        };

        for (int slot = 0; slot < ticket.bagCount; slot++)
        {
            var size = (BaggageSizeCategory)Random.Range(0, sizeTiers.Length);
            var color = (byte)Random.Range(0, 3);

            short code;
            do
            {
                code = (short)Random.Range(100, 1000);
            } while (!usedCodes.Add(code));

            switch (slot)
            {
                case 0: ticket.size0 = size; ticket.color0 = color; ticket.code0 = code; break;
                case 1: ticket.size1 = size; ticket.color1 = color; ticket.code1 = code; break;
                case 2: ticket.size2 = size; ticket.color2 = color; ticket.code2 = code; break;
                default: ticket.size3 = size; ticket.color3 = color; ticket.code3 = code; break;
            }
        }

        return ticket;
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

        GameObject humanoidRoot = BuildHumanoidVisual(npc.transform,
            out Transform leftShoulder, out Transform rightShoulder,
            out Transform leftHip, out Transform rightHip,
            NpcWidthScale);

        HumanoidLimbAnimator limbAnimator = humanoidRoot.AddComponent<HumanoidLimbAnimator>();
        var animatorType = typeof(HumanoidLimbAnimator);
        animatorType.GetField("movementRoot", PrivateInstance)?.SetValue(limbAnimator, npc.transform);
        animatorType.GetField("leftShoulder", PrivateInstance)?.SetValue(limbAnimator, leftShoulder);
        animatorType.GetField("rightShoulder", PrivateInstance)?.SetValue(limbAnimator, rightShoulder);
        animatorType.GetField("leftHip", PrivateInstance)?.SetValue(limbAnimator, leftHip);
        animatorType.GetField("rightHip", PrivateInstance)?.SetValue(limbAnimator, rightHip);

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
    // Wheel names as authored in Bus_Big.glb - "Whell" typos and inconsistent
    // dot/underscore separators are preserved from the source asset, not mistakes here.
    private static readonly string[] FrontWheelNames = { "Wheel_Front_Left", "Wheel_Front.Right" };
    private static readonly string[] AllWheelNames =
    {
        "Wheel_Front_Left", "Wheel_Front.Right",
        "Wheel_Middle_Left", "Wheel_Middle.Right",
        "Whell_Rear_Left", "Whell_Rear.Right",
    };

    // Returns the passenger boarding point (near Stairs) so SetupNpcFollowers can send
    // fully-delivered passengers there to board - null if the bus model wasn't found.
    private static Transform SetupBusModel()
    {
        DestroyIfExists("Bus");

        GameObject busAsset = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Models/busses/Bus_Big.glb");
        if (busAsset == null)
        {
            Debug.LogWarning("Bus model not found at Assets/Models/busses/Bus_Big.glb - skipping placement.");
            return null;
        }

        GameObject bus = (GameObject)PrefabUtility.InstantiatePrefab(busAsset);
        bus.name = "Bus";
        bus.transform.position = new Vector3(0f, 0f, -14f);
        bus.transform.rotation = Quaternion.identity;

        // Wheel wrapping below needs to reparent child transforms out of the wheel nodes'
        // place in the hierarchy, which Unity refuses on a live prefab instance connection
        // ("Setting the parent of a transform which resides in a Prefab instance is not
        // possible"). Unpacking fully disconnects it from the source asset - fine here
        // since this is a one-shot scene-build tool, not something meant to stay linked
        // and get prefab updates.
        PrefabUtility.UnpackPrefabInstance(bus, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);

        // Bus_Big.glb measures ~24.6m x 7.4m x 5.2m as authored (wheel radius ~1.04m) -
        // roughly double a real bus's proportions (~12m x 3.4m x 2.6m, ~0.5m wheels).
        // Scaling the whole hierarchy down here keeps it correctly sized next to the
        // ~1.8m player character and the ground plane without needing to touch the
        // source asset. Set after unpacking - UnpackPrefabInstance recreates the
        // hierarchy to fully disconnect it from the prefab, which was silently resetting
        // a scale applied beforehand back to the prefab's authored (1,1,1).
        const float busScaleCorrection = 0.5f;
        bus.transform.localScale = Vector3.one * busScaleCorrection;

        ApplyBusMaterials(bus.transform);

        // Renderer.bounds can read stale (pre-scale) values immediately after a transform
        // change until the physics/render transform caches catch up - force a sync so the
        // bounds computed just below actually reflect the scale set above.
        Physics.SyncTransforms();

        // A single box collider from the combined body/floor renderer bounds is enough to
        // block players and give the vehicle Rigidbody something to rest on, without
        // building compound mesh colliders for every sub-mesh (same approach as the bag
        // pickups in BaggageSceneSetup - computed from actual renderer bounds rather than
        // hand-measuring the rotated glTF node data, which is unreliable for the wheels).
        Transform bodyTransform = bus.transform.Find("Body");
        Transform floorTransform = bus.transform.Find("Floor");
        Bounds hullBounds = CombinedRendererBounds(bodyTransform != null ? bodyTransform.gameObject : bus, floorTransform);

        // BoxCollider.size is interpreted in local space and gets multiplied by the
        // transform's lossy scale at collision time, but hullBounds.size is already in
        // world space (post-scale) - dividing back out here avoids the collider ending up
        // scaled twice (once here, once by Unity) and coming out half the correct size.
        // The hull box starts at wheel-center height, not at the floor mesh's bottom: the
        // wheel suspension holds the bus up, and a hull collider resting in the ground at ride
        // height makes the physics engine shove it out of the ground every step (launch).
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

        var steerableWheels = new System.Collections.Generic.List<VehicleWheel>();
        var allWheels = new System.Collections.Generic.List<VehicleWheel>();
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

        // Driver seat: the model's own "Driver Seat" node when it has one, otherwise the
        // front-left passenger seat position (older model versions); exit point is just
        // outside the same side so leaving the bus doesn't drop the player back inside the
        // hull or under a wheel.
        GameObject driverSeatObj = new GameObject("DriverSeat");
        driverSeatObj.transform.SetParent(bus.transform, false);
        Transform modelDriverSeat = bus.transform.Find("Driver Seat");
        Transform frontSeat = bus.transform.Find("Seat") ?? bus.transform.Find("Seat.002");
        if (modelDriverSeat != null)
        {
            Bounds seatBounds = CombinedRendererBounds(modelDriverSeat.gameObject, null);
            driverSeatObj.transform.position = new Vector3(
                seatBounds.center.x, seatBounds.min.y + seatBounds.size.y * 0.35f, seatBounds.center.z);
        }
        else if (frontSeat != null)
        {
            driverSeatObj.transform.localPosition = frontSeat.localPosition + new Vector3(0f, 0.5f, 0f);
        }
        else
        {
            Vector3 fallbackWorld = hullBounds.center + new Vector3(hullBounds.extents.x * 0.5f, hullBounds.extents.y, 0f);
            driverSeatObj.transform.position = fallbackWorld;
        }

        GameObject exitPointObj = new GameObject("ExitPoint");
        exitPointObj.transform.SetParent(bus.transform, false);
        exitPointObj.transform.localPosition = driverSeatObj.transform.localPosition + new Vector3(0f, 0f, 2.5f);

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

        // Purely local/visual, no networking needed (see RoadGenerator's own comment) -
        // every client independently lays road segments under the bus's replicated path.
        bus.AddComponent<RoadGenerator>();

        return SetupBusInterior(bus, hullBounds, driverSeatObj.transform, wheelCenterHeight);
    }

    // Seats, model-shaped colliders and the tea/water stands, all measured from the model's
    // renderer bounds. The bus is unrotated here, so world axes are its axes: length along X
    // (front at -X), width along Z. Returns the passenger boarding point just outside the door.
    private static Transform SetupBusInterior(GameObject bus, Bounds hullBounds, Transform driverSeat, float wheelCenterHeight)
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

        Transform floor = busTransform.Find("Floor");
        float floorY = floor != null
            ? CombinedRendererBounds(floor.gameObject, null).max.y
            : hullBounds.min.y + 0.6f;

        // Seat rows: one run of double seats along the bus length, on one side of the aisle.
        float centerZ = hullBounds.center.z;
        var rowBounds = new List<Bounds>();
        var blockNames = new List<string>();
        foreach (Transform seatBlock in FindSeatBlocks(busTransform, hullBounds, floorY))
        {
            blockNames.Add(seatBlock.name);
            rowBounds.AddRange(SplitSeatBlockAtAisle(seatBlock, hullBounds));
        }
        Debug.Log($"[BusInterior] Seat blocks: {(blockNames.Count > 0 ? string.Join(", ", blockNames) : "none found")} -> {rowBounds.Count} seat rows.");

        float leftInner = float.MinValue;  // aisle edge of the -Z side rows
        float rightInner = float.MaxValue; // aisle edge of the +Z side rows
        float seatingFront = float.MaxValue;
        foreach (Bounds row in rowBounds)
        {
            if (row.center.z < centerZ)
                leftInner = Mathf.Max(leftInner, row.max.z);
            else
                rightInner = Mathf.Min(rightInner, row.min.z);
            seatingFront = Mathf.Min(seatingFront, row.min.x);
        }
        if (leftInner == float.MinValue || rightInner == float.MaxValue || rightInner - leftInner < 0.2f)
        {
            leftInner = centerZ - 0.25f;
            rightInner = centerZ + 0.25f;
        }
        if (seatingFront == float.MaxValue)
        {
            seatingFront = hullBounds.min.x + 2f;
        }
        float aisleZ = (leftInner + rightInner) * 0.5f;
        float aisleHalfWidth = Mathf.Max(0.05f, (rightInner - leftInner) * 0.5f - 0.1f);

        GameObject seatsRoot = new GameObject("PassengerSeats");
        seatsRoot.transform.SetParent(busTransform, false);
        var seats = new List<Transform>();
        Quaternion facingFront = Quaternion.LookRotation(Vector3.left, Vector3.up);
        foreach (Bounds row in rowBounds)
        {
            int count = Mathf.Max(1, Mathf.FloorToInt(row.size.x / 0.8f));
            float pitch = row.size.x / count;
            float hipY = row.min.y + row.size.y * 0.5f;
            for (int i = 0; i < count; i++)
            {
                for (int side = 0; side < 2; side++)
                {
                    Vector3 position = new Vector3(
                        row.min.x + pitch * (i + 0.5f),
                        hipY,
                        row.min.z + row.size.z * (side == 0 ? 0.25f : 0.75f));

                    Vector3 toDriver = position - driverSeat.position;
                    toDriver.y = 0f;
                    if (toDriver.magnitude < 0.8f)
                        continue;

                    GameObject seat = new GameObject($"Seat_{seats.Count}");
                    seat.transform.SetParent(seatsRoot.transform, false);
                    seat.transform.SetPositionAndRotation(position, facingFront);
                    seats.Add(seat.transform);
                }
            }
        }

        // Door side and position from the Stairs node (fallback: -Z side, middle of the bus).
        Transform stairs = busTransform.Find("Stairs");
        Bounds stairsBounds = stairs != null
            ? CombinedRendererBounds(stairs.gameObject, null)
            : new Bounds(new Vector3(hullBounds.center.x, floorY, hullBounds.min.z + 0.5f), new Vector3(1f, 0.5f, 1f));
        float doorSide = stairsBounds.center.z < centerZ ? -1f : 1f;
        float hullFaceZ = doorSide < 0f ? hullBounds.min.z : hullBounds.max.z;
        float doorX = stairsBounds.center.x;

        var doorPanels = new List<GameObject>();
        Collider driverSeatCollider = BuildBusColliders(busTransform, hullBounds, floorY, groundY, wheelCenterHeight, rowBounds, driverSeat, doorPanels);
        typeof(Vehicle).GetField("driverSeatCollider", PrivateInstance)?.SetValue(bus.GetComponent<Vehicle>(), driverSeatCollider);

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

        // Boarding walk through the passenger door: outside -> foot of the stairs (where the
        // ramp starts) -> top of the stairs -> aisle. Same heights as the stair ramp collider.
        float stairsFootY = Mathf.Max(stairsBounds.min.y, groundY + 0.4f);
        float stairsInnerZ = doorSide < 0f ? stairsBounds.max.z : stairsBounds.min.z;
        Vector3 doorOutside = new Vector3(doorX, groundY, hullFaceZ + doorSide * 1.2f);
        Vector3[] doorToAisle =
        {
            busTransform.InverseTransformPoint(new Vector3(doorX, stairsFootY, hullFaceZ)),
            busTransform.InverseTransformPoint(new Vector3(doorX, floorY, stairsInnerZ - doorSide * 0.25f)),
            busTransform.InverseTransformPoint(new Vector3(doorX, floorY, aisleZ)),
        };
        Vector3 footprintMin = busTransform.InverseTransformPoint(hullBounds.min);
        Vector3 footprintMax = busTransform.InverseTransformPoint(hullBounds.max);
        interiorType.GetField("doorOutside", PrivateInstance)?.SetValue(interior, busTransform.InverseTransformPoint(doorOutside));
        interiorType.GetField("doorToAisle", PrivateInstance)?.SetValue(interior, doorToAisle);
        interiorType.GetField("aisleZ", PrivateInstance)?.SetValue(interior, busTransform.InverseTransformPoint(new Vector3(0f, 0f, aisleZ)).z);
        interiorType.GetField("footprint", PrivateInstance)?.SetValue(interior, Rect.MinMaxRect(
            Mathf.Min(footprintMin.x, footprintMax.x), Mathf.Min(footprintMin.z, footprintMax.z),
            Mathf.Max(footprintMin.x, footprintMax.x), Mathf.Max(footprintMin.z, footprintMax.z)));

        // Tea urn and water cooler at the front end of the aisle, one on each side.
        float standX = seatingFront - 0.3f;
        CreateDispenser(busTransform, "TeaDispenser", PrimitiveType.Cylinder, DrinkType.Tea,
            new Vector3(standX, floorY, aisleZ - aisleHalfWidth - 0.3f), "E - Çay al");
        CreateDispenser(busTransform, "WaterDispenser", PrimitiveType.Cube, DrinkType.Water,
            new Vector3(standX, floorY, aisleZ + aisleHalfWidth + 0.3f), "E - Su al");
        // Cologne at the back, past the last row, at the end of the aisle.
        float seatingBack = hullBounds.max.x - 1f;
        if (rowBounds.Count > 0)
        {
            seatingBack = float.MinValue;
            foreach (Bounds row in rowBounds)
                seatingBack = Mathf.Max(seatingBack, row.max.x);
        }
        CreateDispenser(busTransform, "CologneDispenser", PrimitiveType.Cylinder, DrinkType.Cologne,
            new Vector3(Mathf.Min(seatingBack + 0.45f, hullBounds.max.x - 0.4f), floorY, aisleZ), "E - Kolonya al");
        interiorType.GetField("doorPanels", PrivateInstance)?.SetValue(interior, doorPanels.ToArray());

        Debug.Log($"[BusInterior] {seats.Count} seats, aisle z={aisleZ:0.00} (±{aisleHalfWidth:0.00}), floor y={floorY:0.00}, passenger door on {(doorSide < 0f ? "-Z" : "+Z")} side at x={doorX:0.00}.");

        // Passengers queue outside the door; NpcFollower seats them once the bus stands still.
        return CreateBusPoint(busTransform, "PassengerBoardingPoint",
            new Vector3(doorX, groundY, hullFaceZ + doorSide * 1.5f));
    }

    // Seat meshes: model parts named "Seat..." (older model: four "Seat*" rows, one per side;
    // current: "Seats_Front"/"Seats_Rear", each holding both sides of the aisle). If none
    // are named that way, falls back to any part standing on the floor inside the hull,
    // other than the known structural parts - so a rename in Blender doesn't break seating.
    private static List<Transform> FindSeatBlocks(Transform bus, Bounds hullBounds, float floorY)
    {
        var blocks = new List<Transform>();
        foreach (Transform child in bus)
        {
            if (child.name.StartsWith("Seat", System.StringComparison.OrdinalIgnoreCase) &&
                child.GetComponentInChildren<MeshRenderer>() != null)
                blocks.Add(child);
        }
        if (blocks.Count > 0)
            return blocks;

        foreach (Transform child in bus)
        {
            string name = child.name;
            if (name == "Body" || name == "Floor" || name.StartsWith("Driver") || name.StartsWith("Stairs") ||
                name.Contains("Mirror") || System.Array.IndexOf(AllWheelNames, name) >= 0)
                continue;
            if (child.GetComponentInChildren<MeshRenderer>() == null)
                continue;

            Bounds bounds = CombinedRendererBounds(child.gameObject, null);
            bool onFloor = Mathf.Abs(bounds.min.y - floorY) < 0.15f;
            bool insideHull = bounds.min.x >= hullBounds.min.x && bounds.max.x <= hullBounds.max.x &&
                              bounds.min.z >= hullBounds.min.z - 0.05f && bounds.max.z <= hullBounds.max.z + 0.05f;
            if (onFloor && insideHull && bounds.size.x > 0.4f)
                blocks.Add(child);
        }
        return blocks;
    }

    // A block spanning both sides of the bus is cut at the aisle - the widest strip across
    // the width that no seat triangle covers. A block on one side only stays whole.
    private static List<Bounds> SplitSeatBlockAtAisle(Transform block, Bounds hullBounds)
    {
        Bounds bounds = CombinedRendererBounds(block.gameObject, null);
        var result = new List<Bounds>();
        if (bounds.size.z < hullBounds.size.z * 0.6f)
        {
            result.Add(bounds);
            return result;
        }

        const float bin = 0.01f;
        int binCount = Mathf.CeilToInt(bounds.size.z / bin) + 1;
        bool[] covered = new bool[binCount];
        bool readAny = false;
        foreach (MeshFilter filter in block.GetComponentsInChildren<MeshFilter>())
        {
            Mesh mesh = filter.sharedMesh;
            if (mesh == null)
                continue;
            Vector3[] vertices = mesh.vertices;
            int[] triangles = mesh.triangles;
            if (vertices.Length == 0 || triangles.Length == 0)
                continue;
            readAny = true;

            Matrix4x4 toWorld = filter.transform.localToWorldMatrix;
            for (int t = 0; t + 2 < triangles.Length; t += 3)
            {
                float z0 = toWorld.MultiplyPoint3x4(vertices[triangles[t]]).z;
                float z1 = toWorld.MultiplyPoint3x4(vertices[triangles[t + 1]]).z;
                float z2 = toWorld.MultiplyPoint3x4(vertices[triangles[t + 2]]).z;
                float min = Mathf.Min(z0, Mathf.Min(z1, z2));
                float max = Mathf.Max(z0, Mathf.Max(z1, z2));
                if (max - min > bounds.size.z * 0.7f)
                    continue; // a base plate running under both sides would hide the aisle
                int from = Mathf.Clamp(Mathf.FloorToInt((min - bounds.min.z) / bin), 0, binCount - 1);
                int to = Mathf.Clamp(Mathf.FloorToInt((max - bounds.min.z) / bin), 0, binCount - 1);
                for (int b = from; b <= to; b++)
                    covered[b] = true;
            }
        }

        float gapStart, gapEnd;
        int bestRun = 0, bestEnd = -1, run = 0;
        for (int b = 0; b < binCount; b++)
        {
            run = covered[b] ? 0 : run + 1;
            if (run > bestRun)
            {
                bestRun = run;
                bestEnd = b;
            }
        }

        if (readAny && bestRun * bin >= 0.2f)
        {
            gapStart = bounds.min.z + (bestEnd - bestRun + 1) * bin;
            gapEnd = bounds.min.z + (bestEnd + 1) * bin;
        }
        else
        {
            // Mesh data not readable: assume a 0.5m aisle down the middle of the bus.
            Debug.LogWarning($"[BusInterior] Couldn't find the aisle in '{block.name}' - assuming the bus center.");
            gapStart = hullBounds.center.z - 0.25f;
            gapEnd = hullBounds.center.z + 0.25f;
        }

        Bounds left = new Bounds();
        left.SetMinMax(bounds.min, new Vector3(bounds.max.x, bounds.max.y, gapStart));
        Bounds right = new Bounds();
        right.SetMinMax(new Vector3(bounds.min.x, bounds.min.y, gapEnd), bounds.max);
        result.Add(left);
        result.Add(right);
        return result;
    }

    // Colliders shaped after the model, so the bus can be walked into: a shell of walls (with
    // openings where stairs meet the side), roof, the floor with its stairwells cut out, a
    // bottom plate so nobody falls through to the road, a ramp over each staircase (the
    // modelled steps are ~32cm high and 15cm deep - too steep for a CharacterController to
    // step up), and boxes for the seats and everything else inside. All children of the bus
    // Rigidbody, so they collide with the world as one body. Returns the driver seat's collider.
    private const float WallThickness = 0.1f;

    private static Collider BuildBusColliders(Transform bus, Bounds hull, float floorY, float groundY,
        float wallBottom, List<Bounds> seatRows, Transform driverSeat, List<GameObject> doorPanels)
    {
        GameObject root = new GameObject("Colliders");
        root.transform.SetParent(bus, false);
        Transform parent = root.transform;
        float top = hull.max.y;

        // Staircases, and the door openings they sit in.
        var stairs = new List<Bounds>();
        foreach (Transform part in bus)
        {
            if (!part.name.StartsWith("Stairs") || part.GetComponentInChildren<MeshRenderer>() == null)
                continue;
            Bounds b = CombinedRendererBounds(part.gameObject, null);
            bool duplicate = stairs.Exists(s => (s.center - b.center).sqrMagnitude < 0.0001f && (s.size - b.size).sqrMagnitude < 0.0001f);
            if (!duplicate)
                stairs.Add(b);
        }

        const float sideTolerance = 0.25f;
        var leftOpenings = new List<Vector2>();
        var rightOpenings = new List<Vector2>();
        foreach (Bounds s in stairs)
        {
            var opening = new Vector2(s.min.x - 0.05f, s.max.x + 0.05f);
            if (s.min.z - hull.min.z < sideTolerance)
                leftOpenings.Add(opening);
            else if (hull.max.z - s.max.z < sideTolerance)
                rightOpenings.Add(opening);
        }

        // Shell.
        AddWorldBox(parent, "Roof", new Vector3(hull.min.x, top - 0.15f, hull.min.z), hull.max);
        AddWorldBox(parent, "FrontWall", new Vector3(hull.min.x, wallBottom, hull.min.z), new Vector3(hull.min.x + WallThickness, top, hull.max.z));
        AddWorldBox(parent, "RearWall", new Vector3(hull.max.x - WallThickness, wallBottom, hull.min.z), new Vector3(hull.max.x, top, hull.max.z));
        foreach (Vector2 span in SubtractSpans(new Vector2(hull.min.x, hull.max.x), leftOpenings))
            AddWorldBox(parent, "LeftWall", new Vector3(span.x, wallBottom, hull.min.z), new Vector3(span.y, top, hull.min.z + WallThickness));
        foreach (Vector2 span in SubtractSpans(new Vector2(hull.min.x, hull.max.x), rightOpenings))
            AddWorldBox(parent, "RightWall", new Vector3(span.x, wallBottom, hull.max.z - WallThickness), new Vector3(span.y, top, hull.max.z));

        // Placeholder doors filling each opening (a solid, visible leaf, shown while closed).
        Material doorMaterial = GetOrCreateLitMaterial("BusDoor", new Color(0.25f, 0.32f, 0.4f));
        foreach (Vector2 opening in leftOpenings)
            doorPanels.Add(AddDoorPanel(bus, doorMaterial, new Vector3(opening.x, groundY + 0.35f, hull.min.z), new Vector3(opening.y, top - 0.15f, hull.min.z + 0.06f)));
        foreach (Vector2 opening in rightOpenings)
            doorPanels.Add(AddDoorPanel(bus, doorMaterial, new Vector3(opening.x, groundY + 0.35f, hull.max.z - 0.06f), new Vector3(opening.y, top - 0.15f, hull.max.z)));

        // Stairwells (floor plan rectangles, x/z), reaching out to the side they open onto.
        var stairwells = new List<Rect>();
        foreach (Bounds s in stairs)
        {
            float minZ = s.min.z - hull.min.z < sideTolerance ? hull.min.z : s.min.z;
            float maxZ = hull.max.z - s.max.z < sideTolerance ? hull.max.z : s.max.z;
            stairwells.Add(Rect.MinMaxRect(s.min.x, minZ, s.max.x, maxZ));
        }

        Transform floorPart = bus.Find("Floor");
        if (floorPart != null)
        {
            Bounds floorBounds = CombinedRendererBounds(floorPart.gameObject, null);
            Rect floorRect = Rect.MinMaxRect(floorBounds.min.x, floorBounds.min.z, floorBounds.max.x, floorBounds.max.z);
            foreach (Rect piece in SubtractRects(floorRect, stairwells))
                AddWorldBox(parent, "Floor", new Vector3(piece.xMin, floorBounds.min.y, piece.yMin), new Vector3(piece.xMax, floorBounds.max.y, piece.yMax));
        }

        // Bottom plate at the old hull-box bottom (same ground clearance as before), open
        // under the stairs so they can be reached from the ground.
        Rect footprint = Rect.MinMaxRect(hull.min.x, hull.min.z, hull.max.x, hull.max.z);
        foreach (Rect piece in SubtractRects(footprint, stairwells))
            AddWorldBox(parent, "BottomPlate", new Vector3(piece.xMin, wallBottom, piece.yMin), new Vector3(piece.xMax, wallBottom + 0.1f, piece.yMax));

        // Stair ramps: from the outer/lower edge to the inner/upper edge. Side-door stairs rise
        // inward from the side; others rise toward the floor along the bus.
        float lowestRampStart = groundY + 0.4f; // keep clear of the road; one step up from the ground
        Bounds floorArea = floorPart != null ? CombinedRendererBounds(floorPart.gameObject, null) : hull;
        int rampIndex = 0;
        foreach (Bounds s in stairs)
        {
            Vector3 low, high, across;
            float width;
            float bottom = Mathf.Max(s.min.y, lowestRampStart);
            if (s.min.z - hull.min.z < sideTolerance || hull.max.z - s.max.z < sideTolerance)
            {
                bool leftSide = s.min.z - hull.min.z < sideTolerance;
                float outerZ = leftSide ? hull.min.z : hull.max.z;
                float innerZ = leftSide ? s.max.z : s.min.z;
                low = new Vector3(s.center.x, bottom, outerZ);
                high = new Vector3(s.center.x, s.max.y, innerZ);
                across = Vector3.right;
                width = s.size.x;
            }
            else
            {
                bool risesTowardRear = s.center.x < floorArea.min.x || s.center.x < floorArea.center.x;
                low = new Vector3(risesTowardRear ? s.min.x : s.max.x, bottom, s.center.z);
                high = new Vector3(risesTowardRear ? s.max.x : s.min.x, s.max.y, s.center.z);
                across = Vector3.forward;
                width = s.size.z;
            }
            AddRamp(parent, $"StairRamp_{rampIndex++}", low, high, across, width);
        }

        // Seats (one box per side row) and every other part inside (driver seat, platforms).
        foreach (Bounds row in seatRows)
            AddWorldBox(parent, "Seats", row.min, row.max);

        Collider driverSeatCollider = null;
        foreach (Transform part in bus)
        {
            string name = part.name;
            if (name == "Body" || name == "Floor" || name.StartsWith("Stairs") || name.Contains("Mirror") ||
                name == "DoorPanel" || // our own door leaves: they carry their own (switchable) collider
                name.StartsWith("Seat", System.StringComparison.OrdinalIgnoreCase) ||
                System.Array.IndexOf(AllWheelNames, name) >= 0 ||
                part.GetComponentInChildren<MeshRenderer>() == null)
                continue;

            Bounds b = CombinedRendererBounds(part.gameObject, null);
            if (!hull.Contains(b.center))
                continue;
            BoxCollider box = AddWorldBox(parent, name, b.min, b.max);
            if (name.StartsWith("Driver"))
                driverSeatCollider = box;
        }

        // Older models have no separate driver seat part: a seat-sized box at the driver seat.
        if (driverSeatCollider == null && driverSeat != null)
        {
            Vector3 p = driverSeat.position;
            driverSeatCollider = AddWorldBox(parent, "DriverSeat", p + new Vector3(-0.3f, -0.5f, -0.3f), p + new Vector3(0.3f, 0.3f, 0.3f));
        }

        return driverSeatCollider;
    }

    // A door leaf: a visible cube whose collider blocks the opening while the doors are shut.
    private static GameObject AddDoorPanel(Transform bus, Material material, Vector3 worldMin, Vector3 worldMax)
    {
        GameObject panel = GameObject.CreatePrimitive(PrimitiveType.Cube);
        panel.name = "DoorPanel";
        panel.transform.SetParent(bus, false);
        panel.transform.position = (worldMin + worldMax) * 0.5f;
        Vector3 lossy = bus.lossyScale;
        Vector3 size = worldMax - worldMin;
        panel.transform.localScale = new Vector3(Mathf.Abs(size.x) / lossy.x, Mathf.Abs(size.y) / lossy.y, Mathf.Abs(size.z) / lossy.z);
        panel.GetComponent<Renderer>().sharedMaterial = material;
        return panel;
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

    // A thin sloped slab whose top surface runs from low to high.
    private static void AddRamp(Transform parent, string name, Vector3 low, Vector3 high, Vector3 across, float width)
    {
        const float thickness = 0.1f;
        Vector3 slope = high - low;
        Vector3 normal = Vector3.Cross(slope, across).normalized;
        if (normal.y < 0f)
            normal = -normal;

        GameObject obj = new GameObject(name);
        obj.transform.SetParent(parent, false);
        obj.transform.SetPositionAndRotation((low + high) * 0.5f - normal * thickness * 0.5f, Quaternion.LookRotation(slope, normal));
        BoxCollider box = obj.AddComponent<BoxCollider>();
        Vector3 lossy = obj.transform.lossyScale; // uniform bus scale
        box.size = new Vector3(width / lossy.x, thickness / lossy.y, slope.magnitude / lossy.z);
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

    private static void CreateDispenser(Transform bus, string name, PrimitiveType shape, DrinkType drink, Vector3 floorPosition, string prompt)
    {
        GameObject dispenser = GameObject.CreatePrimitive(shape);
        dispenser.name = name;
        dispenser.transform.SetParent(bus, false);
        Vector3 worldSize = new Vector3(0.35f, 1f, 0.35f);
        Vector3 lossy = bus.lossyScale;
        // Unity's cylinder primitive is 2 units tall, the cube 1.
        float heightUnits = shape == PrimitiveType.Cylinder ? 2f : 1f;
        dispenser.transform.localScale = new Vector3(worldSize.x / lossy.x, worldSize.y / heightUnits / lossy.y, worldSize.z / lossy.z);
        dispenser.transform.position = floorPosition + Vector3.up * worldSize.y * 0.5f;

        Renderer renderer = dispenser.GetComponent<Renderer>();
        renderer.sharedMaterial = new Material(renderer.sharedMaterial) { color = DrinkTypes.DisplayColor(drink) };

        RefreshmentDispenser refreshment = dispenser.AddComponent<RefreshmentDispenser>();
        typeof(RefreshmentDispenser).GetField("drinkType", PrivateInstance)?.SetValue(refreshment, drink);
        SetPrompt(refreshment, prompt);
    }

    // Bus_Big.glb has no materials of its own, so glTFast gives every part a generated default
    // material living inside the .glb import - re-exporting the model can regenerate or
    // break it (pink bus). Project-owned URP Lit materials don't depend on the import.
    private const string BusMaterialFolder = "Assets/Materials/Bus";

    private static void ApplyBusMaterials(Transform bus)
    {
        Material bodyMaterial = GetOrCreateLitMaterial("BusBody", new Color(0.86f, 0.86f, 0.82f));
        Material wheelMaterial = GetOrCreateLitMaterial("BusWheel", new Color(0.12f, 0.12f, 0.12f));
        Material seatMaterial = GetOrCreateLitMaterial("BusSeat", new Color(0.2f, 0.3f, 0.55f));
        Material floorMaterial = GetOrCreateLitMaterial("BusFloor", new Color(0.35f, 0.33f, 0.3f));

        // The body mesh is a single-sided shell facing outward: from inside the bus its walls
        // would be culled (see-through). Render both faces.
        bodyMaterial.SetFloat("_Cull", (float)UnityEngine.Rendering.CullMode.Off);
        EditorUtility.SetDirty(bodyMaterial);

        foreach (Transform part in bus)
        {
            string name = part.name;
            Material material =
                System.Array.IndexOf(AllWheelNames, name) >= 0 ? wheelMaterial :
                name.Contains("Seat") ? seatMaterial :
                name == "Floor" || name.StartsWith("Stairs") ? floorMaterial :
                bodyMaterial;

            foreach (Renderer renderer in part.GetComponentsInChildren<Renderer>(true))
            {
                var materials = new Material[Mathf.Max(1, renderer.sharedMaterials.Length)];
                for (int i = 0; i < materials.Length; i++)
                    materials[i] = material;
                renderer.sharedMaterials = materials;
            }
        }
    }

    private static Material GetOrCreateLitMaterial(string name, Color color)
    {
        string path = $"{BusMaterialFolder}/{name}.mat";
        Material material = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (material != null)
            return material;

        if (!AssetDatabase.IsValidFolder("Assets/Materials"))
            AssetDatabase.CreateFolder("Assets", "Materials");
        if (!AssetDatabase.IsValidFolder(BusMaterialFolder))
            AssetDatabase.CreateFolder("Assets/Materials", "Bus");

        Shader shader = Shader.Find("Universal Render Pipeline/Lit");
        material = shader != null
            ? new Material(shader)
            : new Material(UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline.defaultMaterial);
        material.name = name;
        material.color = color; // URP Lit's [MainColor] is _BaseColor
        AssetDatabase.CreateAsset(material, path);
        return material;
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

        Text title = CreateLabel(panel.transform, "Skill Tree", 28, FontStyle.Bold);
        RectTransform titleRect = title.GetComponent<RectTransform>();
        titleRect.anchorMin = new Vector2(0.5f, 1f);
        titleRect.anchorMax = new Vector2(0.5f, 1f);
        titleRect.anchoredPosition = new Vector2(0f, -30f);
        titleRect.sizeDelta = new Vector2(400f, 40f);

        Text pointsText = CreateLabel(panel.transform, "Skill Points: 0", 18, FontStyle.Normal);
        RectTransform pointsRect = pointsText.GetComponent<RectTransform>();
        pointsRect.anchorMin = new Vector2(0.5f, 1f);
        pointsRect.anchorMax = new Vector2(0.5f, 1f);
        pointsRect.anchoredPosition = new Vector2(0f, -75f);
        pointsRect.sizeDelta = new Vector2(400f, 30f);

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

        Button addPointButton = CreateButton(buttonRow.transform, "Add Skill Point");
        Button resetButton = CreateButton(buttonRow.transform, "Reset");
        Button closeButton = CreateButton(buttonRow.transform, "Close (T)");

        canvasObj.SetActive(true);

        SkillTreeData treeData = CreateDefaultSkillTreeData();

        SkillTreeMenu menu = canvasObj.AddComponent<SkillTreeMenu>();
        var menuType = typeof(SkillTreeMenu);
        menuType.GetField("panelRoot", PrivateInstance)?.SetValue(menu, backdrop);
        menuType.GetField("treeArea", PrivateInstance)?.SetValue(menu, treeAreaRect);
        menuType.GetField("treeData", PrivateInstance)?.SetValue(menu, treeData);
        menuType.GetField("pointsText", PrivateInstance)?.SetValue(menu, pointsText);
        menuType.GetField("addPointButton", PrivateInstance)?.SetValue(menu, addPointButton);
        menuType.GetField("resetButton", PrivateInstance)?.SetValue(menu, resetButton);
        menuType.GetField("closeButton", PrivateInstance)?.SetValue(menu, closeButton);
    }

    // Creates the default skill tree content - an "Orientation" root feeding three example
    // branches (movement, baggage handling, item handling) with a converging
    // multi-prerequisite node (Baggage Expert) to demonstrate that a node can require more
    // than one prior unlock at once. Root is free (cost 0); everything past it costs
    // points, spent via node clicks and earned only through the "Add Skill Point" button
    // since there's no XP/leveling system yet.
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
            new SkillNodeDefinition { id = "root", displayName = "Orientation", description = "Completed onboarding as a bus attendant.", position = new Vector2(-20f, 230f), prerequisiteIds = new string[0], cost = 0 },

            new SkillNodeDefinition { id = "move1", displayName = "Sprint Training", description = "Basics of moving quickly around the bus.", position = new Vector2(-320f, 90f), prerequisiteIds = new[] { "root" }, cost = 1 },
            new SkillNodeDefinition { id = "move2", displayName = "Sprinter", description = "Sustain a faster sprint for longer.", position = new Vector2(-320f, -50f), prerequisiteIds = new[] { "move1" }, cost = 1 },
            new SkillNodeDefinition { id = "move3", displayName = "Marathoner", description = "Sprint indefinitely without tiring.", position = new Vector2(-320f, -190f), prerequisiteIds = new[] { "move2" }, cost = 2 },

            new SkillNodeDefinition { id = "bag1", displayName = "Quick Hands", description = "Pick up baggage faster.", position = new Vector2(0f, 90f), prerequisiteIds = new[] { "root" }, cost = 1 },
            new SkillNodeDefinition { id = "bag2", displayName = "Heavy Lifter", description = "Carry oversized baggage with ease.", position = new Vector2(0f, -50f), prerequisiteIds = new[] { "bag1" }, cost = 1 },
            new SkillNodeDefinition { id = "bag3", displayName = "Baggage Expert", description = "Master efficient loading of the luggage hold.", position = new Vector2(0f, -190f), prerequisiteIds = new[] { "bag2", "move2" }, cost = 2 },

            new SkillNodeDefinition { id = "hand1", displayName = "Steady Grip", description = "Hold and carry items more securely.", position = new Vector2(320f, 90f), prerequisiteIds = new[] { "root" }, cost = 1 },
            new SkillNodeDefinition { id = "hand2", displayName = "Quick Throw", description = "Charge a throw faster.", position = new Vector2(320f, -50f), prerequisiteIds = new[] { "hand1" }, cost = 1 },
            new SkillNodeDefinition { id = "hand3", displayName = "Power Throw", description = "Throw items with greater force.", position = new Vector2(320f, -190f), prerequisiteIds = new[] { "hand2" }, cost = 2 },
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
