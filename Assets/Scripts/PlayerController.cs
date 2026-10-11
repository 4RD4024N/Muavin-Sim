using System.Collections.Generic;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

[RequireComponent(typeof(CharacterController))]
public class PlayerController : NetworkBehaviour
{
    private enum CameraMode
    {
        Fps,
        Tps,
        LockedTps,
    }

    // A person's pace, not a sprinter's: walking, hurrying, crouched.
    [SerializeField] private float moveSpeed = 4.2f;
    [SerializeField] private float sprintSpeed = 6.6f;
    [SerializeField] private float crouchSpeed = 2.1f;
    [SerializeField] private float rotationSpeed = 7f;
    [SerializeField] private float gravity = -9.81f;
    [SerializeField] private float jumpHeight = 0.9f;
    // A body has weight: it takes a moment to get going and to stop, and turning bleeds speed
    // (m/s per second on the ground; much less control in the air).
    [SerializeField] private float groundAcceleration = 9f;
    [SerializeField] private float groundDeceleration = 13f;
    [SerializeField] private float airControl = 0.25f;
    [SerializeField] private float crouchHeight = 1f;
    [SerializeField] private float interactRange = 3f;
    [SerializeField] private Transform cameraTransform;
    [SerializeField] private Transform visualBody;
    [SerializeField] private GameObject cameraRigRoot;
    [SerializeField] private GameObject interactionPromptRoot;
    [SerializeField] private Text interactionPromptText;

    [Header("Pickup / Throw (E to pick up, hold G to charge a throw, tap G to drop)")]
    [SerializeField] private Transform holdPoint;
    [SerializeField] private float minThrowForce = 4f;
    [SerializeField] private float maxThrowForce = 18f;
    [SerializeField] private float maxChargeTime = 3f;
    [SerializeField] private float chargeFillDuration = 1.5f;
    [SerializeField] private float maxThrowCooldown = 3f;
    [SerializeField] private float tapDropThreshold = 0.15f;
    [SerializeField] private float maxChargeBarShake = 8f;
    [SerializeField] private GameObject throwChargeBarRoot;
    [SerializeField] private Image throwChargeBarFill;
    [SerializeField] private RectTransform throwChargeBarRect;

    [Header("Camera Views (V to cycle: FPS -> TPS -> Locked TPS)")]
    [SerializeField] private CameraMode cameraMode = CameraMode.LockedTps;
    [SerializeField] private float mouseSensitivity = 3f;
    [SerializeField] private float minPitch = -60f;
    [SerializeField] private float maxPitch = 75f;
    [SerializeField] private Vector3 fpsCameraLocalPosition = new Vector3(0f, 0f, 0.15f);
    [SerializeField] private Vector3 tpsCameraLocalPosition = new Vector3(0f, 0.4f, -6f);
    [SerializeField] private Vector3 lockedTpsCameraLocalPosition = new Vector3(0f, 2f, -6f);
    [SerializeField] private Vector3 lockedTpsCameraLocalEuler = new Vector3(15f, 0f, 0f);

    // The walking-player TPS offsets above are far too close for a vehicle the size of the
    // bus - applied at the driver seat they'd sit the camera almost inside the hull. Driving
    // gets its own locked TPS-style offset (pulled back and up) so the whole vehicle is
    // actually visible, restoring the player's own camera mode on exit.
    [Header("Vehicle Driving Camera (locked TPS view, scaled for vehicle size)")]
    [SerializeField] private Vector3 vehicleCameraLocalPosition = new Vector3(0f, 4f, -12f);
    [SerializeField] private Vector3 vehicleCameraLocalEuler = new Vector3(18f, 0f, 0f);

    // View settings (ESC menu, saved on this machine): the camera's field of view, and how far
    // the third-person and chase cameras sit back (a factor on their offsets).
    public static float FieldOfView
    {
        get => PlayerPrefs.GetFloat("Settings.FieldOfView", 60f);
        set { PlayerPrefs.SetFloat("Settings.FieldOfView", Mathf.Clamp(value, 50f, 100f)); SaveVault.Commit(soon: true); }
    }

    public static float CameraDistance
    {
        get => PlayerPrefs.GetFloat("Settings.CameraDistance", 1f);
        set { PlayerPrefs.SetFloat("Settings.CameraDistance", Mathf.Clamp(value, 0.6f, 2f)); SaveVault.Commit(soon: true); }
    }

    // Re-applies the camera for the current mode (after a view setting changed).
    public void ApplyViewSettings()
    {
        if (drivingVehicle != null)
            ApplyDriveCamera();
        else
            ApplyCameraMode();
    }

    private void ApplyFieldOfView()
    {
        if (cameraTransform != null && cameraTransform.TryGetComponent(out Camera view))
            view.fieldOfView = FieldOfView;
    }
    // V while driving: the chase view above, or the cockpit - from the driver's eyes, over the
    // wheel at the gauges (entered with it when walking in first person).
    [SerializeField] private float cockpitMaxYaw = 160f;
    [SerializeField] private Vector2 cockpitPitchRange = new Vector2(-50f, 65f);
    private bool cockpitView;
    private float cockpitYaw;
    private float cockpitPitch;
    // Looking out to the left mirror the head leans forward and in, the way a driver looks
    // round the A-pillar (from the seat it hides most of the glass; measured on every model:
    // 22 cm forward and 22 cm toward the middle shows all of it). Eased in from 10 to 25
    // degrees left (the glass is ~27 degrees left of straight ahead).
    [SerializeField] private Vector3 mirrorLean = new Vector3(0.22f, 0f, 0.22f); // right, up, forward
    private float mirrorLeanAmount;
    private Vector3 cameraRigRestLocal;

    // Riding a bus (standing in it, at the wheel, in the conductor's seat): where, in the bus's
    // own space - written by the owner, and on every other peer the figure is put there in the
    // bus as that peer sees it. NetworkTransform alone sends world positions, which on the
    // other machines are where the bus was on the rider's a network round trip ago: at speed
    // the rider slid metres back, sank into the floor and jumped about.
    private readonly NetworkVariable<NetworkBehaviourReference> netRideBus = new NetworkVariable<NetworkBehaviourReference>(
        default, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    private readonly NetworkVariable<bool> netRiding = new NetworkVariable<bool>(
        false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    // Where the player looks against their body (yaw + right, pitch + down, degrees): their
    // figure's head turns to it on every peer (PlayerHeadLook).
    private readonly NetworkVariable<Vector2> netHeadLook = new NetworkVariable<Vector2>(
        Vector2.zero, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    public Vector2 HeadLook => netHeadLook.Value;

    private readonly NetworkVariable<Vector3> netRideLocal = new NetworkVariable<Vector3>(
        Vector3.zero, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    private readonly NetworkVariable<float> netRideYaw = new NetworkVariable<float>(
        0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    private Vector3 shownRideLocal;
    private float shownRideYaw;
    private bool shownRiding;

    // Sitting in the conductor's seat (CrewSeat) - for the seated pose on every peer.
    private readonly NetworkVariable<bool> netSeated = new NetworkVariable<bool>(
        false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    private CrewSeat seatedOn;
    private float seatedSince;
    private const float SeatedEyeHeight = 0.78f; // over the seat point (the hips)
    public bool IsSeated => seatedOn != null;

    private readonly NetworkVariable<bool> netIsCrouching = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Owner);

    private CharacterController controller;
    private NetworkTransform networkTransform;
    private InputSystem_Actions inputActions;
    private Renderer[] visualBodyRenderers;
    // Aiming into a luggage bay whose door is shut (for the prompt).
    private bool bayClosedHint;

    // The rigged figure's clips (crouch, carry, sit) - without it the figure is squashed to crouch.
    private HumanAnimator humanAnimator;
    private HumanoidLimbAnimator limbAnimator; // the older segmented figure
    // At the wheel the figure sits: its hips (this far above its feet) on the seat point the
    // player is placed at - like a seated passenger (Passenger.HipHeight).
    private const float SeatedHipHeight = 0.85f;
    private Vector3 verticalVelocity;
    private Vector3 planarVelocity; // the walk's own, eased toward what the keys ask for
    private Vector2 moveInput;
    private Vector2 lookInput;
    private bool sprintHeld;
    private bool jumpQueued;

    // Bunny hopping: a jump taken right as the feet touch down (the key held, or pressed a
    // moment before landing) keeps the speed and adds a little each time, up to a cap; in the
    // air the keys and the mouse turn the momentum without slowing it. Stay on the ground a
    // moment and it's walking pace again.
    private const float JumpBuffer = 0.15f;   // s: a press this early still jumps on landing
    private const float HopWindow = 0.12f;    // s on the ground that still counts as a hop
    private const float HopBoost = 1.08f;     // speed kept and added per hop
    private const float HopCap = 1.6f;        // times the sprint speed at most
    private const float AirTurnRate = 4f;     // rad/s the momentum turns toward the keys in the air
    private float jumpPressedAt = -10f;
    private float landedAt = -10f;
    private bool wasGrounded;
    private bool isCrouching;
    private float standingHeight;
    private Vector3 standingCenter;
    private float standingCameraRigLocalY;
    private Interactable currentInteractable;
    private float yaw;
    private float pitch = 15f;

    [Header("Baggage Placement (left click to place while holding a bag)")]
    [SerializeField] private float placementRange = 4f;

    private PickupInteractable heldPickup;
    // Knocked down (a thrown bag, hard): the figure goes limp (Ragdoll) for a few seconds on
    // every peer; its owner can't move meanwhile, watches from behind, and gets up where the
    // body came to rest.
    [SerializeField] private float knockedDownSeconds = 3.5f;
    private Ragdoll ragdoll;
    private float knockedDownUntil;
    public bool KnockedDown => ragdoll != null && ragdoll.Active;

    // Walking in first person: the camera bobs a little with each step (Settings: off).
    public static bool HeadBob
    {
        get => PlayerPrefs.GetInt("Settings.HeadBob", 1) == 1;
        set { PlayerPrefs.SetInt("Settings.HeadBob", value ? 1 : 0); SaveVault.Commit(soon: true); }
    }
    private Footsteps footsteps;
    private float bobPhase;
    private float bobWeight;
    private BaggagePickup heldBaggage;
    private int baggageRotationSteps;
    private BaggageCompartment aimedCompartment;
    private Vector3Int aimedOrigin;
    private bool aimedPlacementValid;
    private StowedBag aimedStowedBag; // a bag in a luggage bay, for R
    private bool dropButtonHeld;
    private bool throwCommitted;
    private float chargeTime;
    private float committedCooldownRemaining;
    private Vector2 chargeBarRestPosition;

    private Vehicle drivingVehicle;
    private bool uiFocusLocked;

    // Inside the bus: walked into through a door (the bus colliders follow the model). While
    // the feet are inside the cabin the player is parented to the bus so it carries them;
    // first-person only, and yaw is kept relative to the bus so the view turns with it.
    private BusInterior currentInterior;

    // Tea/water cup in hand. Server-written so every peer sees the cup and the server can
    // check it when the drink is handed to a passenger.
    private readonly NetworkVariable<byte> heldDrink = new NetworkVariable<byte>(
        0,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    private GameObject cupVisual;
    private Transform cupLiquid;

    // The serving tray's load while the hands hold the tray (heldDrink == Tray), in the order
    // the items went on - filled at the depot (DepotPicker), emptied onto the galley counter.
    // Server-written, so everyone sees what's on it.
    public const int TrayCapacity = TrayVisual.Columns * TrayVisual.Rows;
    private NetworkList<byte> trayItems;
    private GameObject heldTray;
    private bool handVisualHidden;
    private readonly List<DrinkType> trayScratch = new List<DrinkType>();
    public event System.Action TrayChanged;
    public int TrayCount => trayItems != null ? trayItems.Count : 0;
    public DrinkType TrayItem(int index) => (DrinkType)trayItems[index];

    public int TrayCountOf(DrinkType drink)
    {
        int count = 0;
        for (int i = 0; i < TrayCount; i++)
        {
            if (trayItems[i] == (byte)drink)
                count++;
        }
        return count;
    }

    public bool IsDriving => drivingVehicle != null;

    // Server: how good what's in hand is (1; stale tea less) - set just before the hand takes
    // it (nextQuality), carried to the passenger it's served to.
    private float heldQuality = 1f, nextQuality = 1f;

    // The wash kit's brush in hand (heldDrink == Brush): how much soapy water is left in it
    // (0-100) and whether it was soaped (shampoo in the bucket) - server-written.
    private readonly NetworkVariable<byte> brushSoap = new NetworkVariable<byte>(
        0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<bool> brushFoamy = new NetworkVariable<bool>(
        false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private const float ScrubReach = 4.2f;   // meters from the eye to the glass (a long handle)
    private const float ScrubRadius = 0.32f; // meters, the brush's swipe on the glass
    private float nextScrub, nextSwish, dryToastAt;
    private bool scrubbing;
    private Vector3 brushRest;
    private ParticleSystem scrubFoam;
    private AudioSource scrubAudio;
    private static AudioClip swishClip;
    public int BrushSoap => brushSoap.Value;

    // The wash kit's hose in hand (heldDrink == Hose): spraying while the left button is held -
    // owner-written, so every peer draws the water; the hose itself runs from its reel to the
    // nozzle in the hand (a line, every peer).
    private readonly NetworkVariable<bool> netSpraying = new NetworkVariable<bool>(
        false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    private const float HoseReach = 7f;      // meters from the eye to the glass the spray still reaches
    private float nextRinse;
    private ParticleSystem hoseSpray;
    private AudioSource hoseAudio;
    private LineRenderer hoseLine;

    // The bin bag in hand (heldDrink == TrashBag): how much rubbish is in it - server-written.
    public const int BagCapacity = 12;
    private readonly NetworkVariable<byte> bagCount = new NetworkVariable<byte>(
        0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private Transform heldBag;
    public int BagCount => bagCount.Value;
    public Camera ViewCamera => cameraTransform != null ? cameraTransform.GetComponent<Camera>() : null;

    // How full the cup still is (owner only; sent along when serving). The bus lurching,
    // sudden starts/stops, sprinting and jumping slosh it out.
    [Header("Carrying drinks")]
    [SerializeField] private float rideSpillThreshold = 1.8f;   // m/s² the bus can do without a spill
    [SerializeField] private float rideSpillRate = 0.1f;        // fill lost per second per m/s² above it
    [SerializeField] private float stepSpillThreshold = 3.5f;   // instant speed change (m/s) without a spill
    [SerializeField] private float stepSpillRate = 0.05f;       // fill lost per m/s above it
    [SerializeField] private float sprintSpillRate = 0.04f;     // per second while sprinting
    [SerializeField] private float jumpSpill = 0.25f;

    private float drinkFill = 1f;
    private float pendingFill = -1f; // a cup's fill told by the server before the cup itself arrived
    private Vector3 lastWalkVelocity;

    public float DrinkFill => drinkFill;

    public DrinkType HeldDrink => (DrinkType)heldDrink.Value;
    public bool IsHoldingPickup => heldPickup != null;
    // Pushing the bus's catering trolley (ServiceTrolley): serving from it, hands empty.
    private ServiceTrolley PushedTrolley => IsSpawned ? ServiceTrolley.PushedBy(OwnerClientId) : null;

    public float MouseSensitivity
    {
        get => mouseSensitivity;
        set => mouseSensitivity = Mathf.Clamp(value, 0.1f, 20f);
    }

    private void Awake()
    {
        trayItems = new NetworkList<byte>();
        controller = GetComponent<CharacterController>();
        CharacterContacts.Register(controller); // never shoves the bus it stands in
        networkTransform = GetComponent<NetworkTransform>();
        // Riding in a bus (parented to it), the place goes out relative to the bus: in world
        // space it reached the others late, so a bus dropping or jumping left this player
        // drawn where the bus had been - up on its roof.
        if (networkTransform != null && !networkTransform.UseUnreliableDeltas)
            networkTransform.SwitchTransformSpaceWhenParented = true;
        inputActions = new InputSystem_Actions();

        standingHeight = controller.height;
        standingCenter = controller.center;
        if (cameraRigRoot != null)
        {
            standingCameraRigLocalY = cameraRigRoot.transform.localPosition.y;
            cameraRigRestLocal = cameraRigRoot.transform.localPosition;
        }
        if (visualBody != null)
        {
            visualBodyRenderers = visualBody.GetComponentsInChildren<Renderer>(true);
            humanAnimator = visualBody.GetComponentInChildren<HumanAnimator>(true);
            limbAnimator = visualBody.GetComponentInChildren<HumanoidLimbAnimator>(true);
            if (humanAnimator != null && !humanAnimator.TryGetComponent(out PlayerHeadLook _))
                humanAnimator.gameObject.AddComponent<PlayerHeadLook>().Init(this, humanAnimator);
            if (humanAnimator != null)
                if (!humanAnimator.TryGetComponent(out ragdoll))
                    ragdoll = humanAnimator.gameObject.AddComponent<Ragdoll>();
        }

        if (throwChargeBarRect != null)
            chargeBarRestPosition = throwChargeBarRect.anchoredPosition;
        if (!TryGetComponent(out footsteps))
            footsteps = gameObject.AddComponent<Footsteps>();

        yaw = transform.eulerAngles.y;
    }

    // Server: how far from a player a request of theirs is taken (a ticket checked, a bag picked
    // up or handed over) - the interaction's reach, and some for lag; not from anywhere a client says.
    public const float ServerReach = 5f;

    // Every spawned player on this peer (theirs and the others'): looked up here rather than
    // searched for in the scene every frame.
    public static readonly List<PlayerController> All = new List<PlayerController>();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetAll() => All.Clear();

    public override void OnNetworkSpawn()
    {
        if (!All.Contains(this))
            All.Add(this);
        WorldOrigin.Shifted += OnWorldShifted;
        // Conductors wear the uniform; face and hair follow the player, the same on every peer.
        HumanAppearance appearance = GetComponentInChildren<HumanAppearance>(true);
        if (appearance != null)
            appearance.Apply(unchecked((int)OwnerClientId * 7919 + 101), conductor: true);

        netIsCrouching.OnValueChanged += HandleCrouchChanged;
        HandleCrouchChanged(netIsCrouching.Value, netIsCrouching.Value);
        heldDrink.OnValueChanged += HandleHeldDrinkChanged;
        trayItems.OnListChanged += HandleTrayChanged;
        bagCount.OnValueChanged += HandleBagChanged;
        HandleHeldDrinkChanged(heldDrink.Value, heldDrink.Value);

        if (!IsOwner)
        {
            if (cameraRigRoot != null)
                cameraRigRoot.SetActive(false);
            if (interactionPromptRoot != null)
                interactionPromptRoot.SetActive(false);
            if (throwChargeBarRoot != null)
                throwChargeBarRoot.SetActive(false);
            return;
        }

        if (cameraRigRoot != null)
            cameraRigRoot.SetActive(true);

        ApplyCameraMode();
        if (!TryGetComponent(out AimHud aimHud))
            aimHud = gameObject.AddComponent<AimHud>();
        aimHud.Init(this, interactionPromptRoot, interactionPromptText);

        inputActions.Player.Enable();
        inputActions.Player.Move.performed += OnMove;
        inputActions.Player.Move.canceled += OnMove;
        inputActions.Player.Look.performed += OnLook;
        inputActions.Player.Look.canceled += OnLook;
        inputActions.Player.Sprint.performed += ctx => sprintHeld = true;
        inputActions.Player.Sprint.canceled += ctx => sprintHeld = false;
        inputActions.Player.Jump.performed += ctx =>
        {
            jumpQueued = !UiFocus.GameInputBlocked;
            if (jumpQueued)
                jumpPressedAt = Time.time;
        };
        inputActions.Player.Crouch.performed += OnCrouch;
        inputActions.Player.Interact.performed += OnInteract;
        inputActions.Player.ChangeCameraView.performed += OnChangeCameraView;
        inputActions.Player.Drop.started += OnDropStarted;
        inputActions.Player.Drop.canceled += OnDropCanceled;
        inputActions.Player.Attack.performed += OnPlaceBaggage;
        inputActions.Player.Retrieve.performed += OnRetrieveBaggage;
        inputActions.Player.RotateBaggageCW.performed += OnRotateBaggageCW;
        inputActions.Player.RotateBaggageCCW.performed += OnRotateBaggageCCW;

        if (throwChargeBarRoot != null)
            throwChargeBarRoot.SetActive(false);
    }

    public override void OnNetworkDespawn()
    {
        All.Remove(this);
        WorldOrigin.Shifted -= OnWorldShifted;
        if (seatedOn != null)
        {
            seatedOn.Release();
            seatedOn = null;
        }
        netIsCrouching.OnValueChanged -= HandleCrouchChanged;
        heldDrink.OnValueChanged -= HandleHeldDrinkChanged;
        trayItems.OnListChanged -= HandleTrayChanged;
        bagCount.OnValueChanged -= HandleBagChanged;
        if (IsServer && trayItems.Count > 0)
            ServerDumpTray(clear: false); // a player gone with a loaded tray: back into the depot
        if (IsOwner && DepotPicker.Visible)
            DepotPicker.Close();
        if (IsOwner && ColognePour.Visible)
            ColognePour.Close();

        if (!IsOwner)
            return;

        inputActions.Player.Move.performed -= OnMove;
        inputActions.Player.Move.canceled -= OnMove;
        inputActions.Player.Look.performed -= OnLook;
        inputActions.Player.Look.canceled -= OnLook;
        inputActions.Player.Crouch.performed -= OnCrouch;
        inputActions.Player.Interact.performed -= OnInteract;
        inputActions.Player.ChangeCameraView.performed -= OnChangeCameraView;
        inputActions.Player.Drop.started -= OnDropStarted;
        inputActions.Player.Drop.canceled -= OnDropCanceled;
        inputActions.Player.Attack.performed -= OnPlaceBaggage;
        inputActions.Player.Retrieve.performed -= OnRetrieveBaggage;
        inputActions.Player.RotateBaggageCW.performed -= OnRotateBaggageCW;
        inputActions.Player.RotateBaggageCCW.performed -= OnRotateBaggageCCW;
        inputActions.Player.Disable();
    }

    private void OnCrouch(InputAction.CallbackContext context)
    {
        if (UiFocus.GameInputBlocked)
            return; // a menu or a text field has the keys and mouse
        if (drivingVehicle != null)
            return; // C is cruise control while driving
        netIsCrouching.Value = !netIsCrouching.Value;
    }

    // From the server: to 'position' (a new trip back at the start terminal). Whoever rides in
    // the bus (parented to it) or drives it goes along with the bus instead.
    // From the server: off the bus (it's about to be swapped for another), up from the
    // conductor's seat if sitting, and onto the curb at 'position'. The wheel is let go of by
    // the server first (Vehicle.ServerForceExit).
    [Rpc(SendTo.Owner)]
    public void LeaveBusOwnerRpc(Vector3 inRoute)
    {
        Vector3 position = WorldOrigin.ToWorld(inRoute);
        if (seatedOn != null)
            StandUp();
        if (drivingVehicle != null)
            return; // the exit is on its way; asked again in a moment
        LeaveBusInterior();
        transform.SetParent(null, true);
        controller.enabled = false;
        transform.position = position;
        verticalVelocity = Vector3.zero;
        controller.enabled = true;
    }

    // From the server: the bus around this player was swapped for another on the road - to the
    // same spot in the new one, facing the same way (the conductor's seat went with the old bus).
    [Rpc(SendTo.Owner)]
    public void MoveIntoBusOwnerRpc(Vector3 inRoute, float yaw)
    {
        Vector3 position = WorldOrigin.ToWorld(inRoute);
        if (drivingVehicle != null)
            return;
        if (seatedOn) // still there: get up properly
            StandUp();
        else
            seatedOn = null;
        netSeated.Value = false;
        LeaveBusInterior();
        transform.SetParent(null, true);
        controller.enabled = false;
        transform.SetPositionAndRotation(position, Quaternion.Euler(0f, yaw, 0f));
        this.yaw = yaw;
        verticalVelocity = Vector3.zero;
        controller.enabled = true;
        // UpdateBusInterior takes this player into the new bus's cabin on the next frame.
    }

    [Rpc(SendTo.Owner)]
    public void TeleportOwnerRpc(Vector3 inRoute)
    {
        if (drivingVehicle != null || transform.parent != null)
            return;
        Vector3 position = WorldOrigin.ToWorld(inRoute);
        bool wasEnabled = controller.enabled;
        controller.enabled = false;
        transform.position = position;
        verticalVelocity = Vector3.zero;
        controller.enabled = wasEnabled;
    }

    // The world's origin moved (WorldOrigin): on foot out in the world, this player moves with
    // it (riding or driving, the bus carries them). Here on the owner's machine - the others
    // get the jump through the NetworkTransform.
    private void OnWorldShifted(Vector3 delta)
    {
        if (!IsOwner || transform.parent != null || drivingVehicle != null)
            return;
        bool wasEnabled = controller != null && controller.enabled;
        if (controller != null)
            controller.enabled = false;
        transform.position += delta;
        if (controller != null)
            controller.enabled = wasEnabled;
        if (networkTransform != null && IsSpawned)
            networkTransform.Teleport(transform.position, transform.rotation, transform.localScale);
    }

    private void HandleCrouchChanged(bool previous, bool current)
    {
        isCrouching = current;
        if (footsteps != null)
            footsteps.Quiet = current;

        float targetHeight = isCrouching ? crouchHeight : standingHeight;
        controller.height = targetHeight;
        controller.center = new Vector3(standingCenter.x, targetHeight * 0.5f, standingCenter.z);

        if (humanAnimator != null)
        {
            humanAnimator.SetCrouching(isCrouching);
        }
        else if (visualBody != null)
        {
            // visualBody's pivot sits at ground level (feet), so scaling it vertically
            // shortens the whole rig toward the ground without distorting proportions
            // or needing per-limb bending.
            float heightRatio = targetHeight / standingHeight;
            visualBody.localScale = new Vector3(1f, heightRatio, 1f);
        }

        if (cameraRigRoot != null)
        {
            // Drop the camera by the same amount the collider shrinks, so crouching
            // actually lowers the view instead of leaving it floating at standing height.
            Vector3 rigLocalPosition = cameraRigRoot.transform.localPosition;
            rigLocalPosition.y = standingCameraRigLocalY - (standingHeight - targetHeight);
            cameraRigRoot.transform.localPosition = rigLocalPosition;
        }
    }

    private void OnInteract(InputAction.CallbackContext context)
    {
        if (UiFocus.GameInputBlocked)
            return; // a menu or a text field has the keys and mouse
        // A passenger lost at the rest stop: found - back to the bus with them.
        if (currentInteractable is PassengerTicketHolder found && found.GetComponent<Passenger>() is Passenger wanderer && wanderer.IsLost)
        {
            wanderer.RequestCallBack();
            return;
        }

        // A passenger in some trouble (faint, smoking, on the phone, a crying baby): seen to,
        // with whatever's in hand (water or cologne for the faint, a bottle for the baby).
        if (currentInteractable is PassengerTicketHolder troubled && heldPickup == null
            && troubled.GetComponent<Passenger>() is Passenger inTrouble && inTrouble.IsSeated && inTrouble.NeedsAttention)
        {
            AttendServerRpc(new NetworkObjectReference(troubled.NetworkObject));
            return;
        }

        // Carrying a dropped phone or wallet: asked whether it's theirs (handed over if so).
        if (currentInteractable is PassengerTicketHolder asked && HoldsDroppedItem)
        {
            ReturnDroppedItemServerRpc(new NetworkObjectReference(asked.NetworkObject));
            return;
        }

        // A passenger's empty glass / bottle / wrapper: collected onto the tray.
        if (currentInteractable is PassengerTicketHolder withEmpty && CollectsEmptyFrom(withEmpty.GetComponent<Passenger>()))
        {
            CollectEmptyServerRpc(new NetworkObjectReference(withEmpty.NetworkObject));
            return;
        }

        // Pushing the trolley, empty-handed, at a seated passenger who asked for something: it
        // comes off the trolley's tray - or, nothing asked and their ticket seen to, the first
        // thing on the tray is offered.
        if (currentInteractable is PassengerTicketHolder trolleyTarget && HeldDrink == DrinkType.None && PushedTrolley is ServiceTrolley pushed)
        {
            Passenger passenger = trolleyTarget.GetComponent<Passenger>();
            if (passenger != null && passenger.IsSeated
                && (passenger.WantedDrink != DrinkType.None || (pushed.TrayCount > 0 && passenger.TicketChecked)))
            {
                ServeFromTrolleyServerRpc(new NetworkObjectReference(trolleyTarget.NetworkObject));
                return;
            }
        }

        // Holding a drink and looking at a seated passenger who asked for one hands it over
        // (the server decides whether it was the right drink).
        if (currentInteractable is PassengerTicketHolder drinkTarget && DrinkTypes.IsServable(HeldDrink))
        {
            Passenger passenger = drinkTarget.GetComponent<Passenger>();
            // Cologne is poured into their cupped hands (this player's own view, the ride
            // shaking it) - for one who wants it, or is offered it.
            if (passenger != null && passenger.IsSeated && HeldDrink == DrinkType.Cologne
                && (passenger.WantedDrink == DrinkType.Cologne || passenger.WantedDrink == DrinkType.None))
            {
                ColognePour.Open(this, passenger);
                return;
            }
            if (passenger != null && passenger.IsSeated)
            {
                // Asked for, or offered unasked (Passenger.TryServe decides).
                ServeDrinkServerRpc(new NetworkObjectReference(drinkTarget.NetworkObject), drinkFill);
                return;
            }
        }

        // Holding a coded bag and looking at the passenger it belongs to delivers it
        // instead of opening their ticket - checked here (not inside
        // PassengerTicketHolder.Interact) because it depends on what's in the player's
        // hands, which only PlayerController knows.
        // Only at the destination: at the terminal bags go into the luggage bay instead.
        bool unloading = TripManager.Instance != null && TripManager.Instance.CurrentPhase == TripManager.Phase.Arrived;
        if (unloading && currentInteractable is PassengerTicketHolder ticketHolder &&
            heldPickup != null && heldBaggage != null && heldBaggage.DeliveryCode != 0 &&
            ticketHolder.Ticket.FindUndeliveredSlot(heldBaggage.DeliveryCode) >= 0)
        {
            heldPickup.RequestDeliver(new NetworkObjectReference(ticketHolder.NetworkObject), heldBaggage.DeliveryCode);
            return;
        }

        if (currentInteractable != null)
            currentInteractable.Interact(gameObject);
        else if (heldPickup != null)
            heldPickup.Use(gameObject);
    }

    public Transform HoldPoint => holdPoint;

    // Only requests the pickup here - PickupInteractable owns the actual attach/
    // detach and physics state once the server confirms who's holding it, so every
    // client (including this one) reacts through the same networked state change.
    public void BeginPickUp(PickupInteractable pickup)
    {
        // Hands are full with a cup - G throws the drink away first.
        if (pickup == null || heldPickup != null || HeldDrink != DrinkType.None)
            return;

        pickup.RequestPickUp();
    }

    // Called by RefreshmentDispenser. With the same item in hand it goes back on the counter
    // (where it stood - shown outlined while looking at the galley); with another one, that has
    // to go back to its own place first. With a crate from the depot in hand, the counter is
    // topped up instead.
    public void RequestTakeDrink(DrinkType drink)
    {
        if (!IsOwner || heldPickup != null || drink == DrinkType.None)
            return;
        if (HoldsDroppedItem)
        {
            TripHud.Toast($"Elinde bir {TripManager.Instance.DroppedItemName} var - önce sahibine ver.");
            return;
        }

        if (HeldDrink == DrinkType.Tray)
        {
            string refusal = TrayPlaceRefusal(drink);
            if (refusal != null)
                TripHud.Toast(refusal);
            else
                TrayPlaceServerRpc((byte)drink);
        }
        else if (HeldDrink == DrinkType.CounterRefill)
            RefillCounterServerRpc();
        else if (HeldDrink == DrinkType.Supplies)
            TripHud.Toast("Market kolisi orta kapıdaki ikram deposuna boşaltılır.");
        else if (DrinkTypes.IsServable(HeldDrink))
        {
            string reason = PutBackRefusal(drink);
            if (reason != null)
                TripHud.Toast(reason);
            else
                PutBackDrinkServerRpc();
        }
        else if (drink == DrinkType.Coffee)
            UseCoffeeServerRpc();
        else
            TakeDrinkServerRpc((byte)drink);
    }

    // The coffee machine with empty hands: a cup made from a capsule, or the one ready taken.
    [Rpc(SendTo.Server)]
    private void UseCoffeeServerRpc(RpcParams rpcParams = default)
    {
        if (rpcParams.Receive.SenderClientId != OwnerClientId || heldDrink.Value != 0)
            return;
        RefreshmentStock stock = RefreshmentStock.Instance;
        if (stock == null)
            return;
        string message = stock.ServerUseCoffee(out bool took);
        if (took)
        {
            nextQuality = 1f;
            heldDrink.Value = (byte)DrinkType.Coffee;
        }
        else if (message != null)
            ToastOwnerRpc(message);
    }

    // Called by ColognePour once the pouring's done: the cologne handed over, as good as 'quality'.
    public void RequestPourCologne(Passenger passenger, float quality)
    {
        if (IsOwner && passenger != null)
            PourCologneServerRpc(new NetworkObjectReference(passenger.NetworkObject), Mathf.Clamp01(quality));
    }

    [Rpc(SendTo.Server)]
    private void PourCologneServerRpc(NetworkObjectReference passengerReference, float quality, RpcParams rpcParams = default)
    {
        if (rpcParams.Receive.SenderClientId != OwnerClientId || heldDrink.Value != (byte)DrinkType.Cologne)
            return;
        if (!passengerReference.TryGet(out NetworkObject passengerObject) || !passengerObject.TryGetComponent(out Passenger passenger)
            || Vector3.Distance(passengerObject.transform.position, transform.position) > interactRange + 2f)
            return;
        if (passenger.TryServe(DrinkType.Cologne, 1f, Mathf.Clamp01(quality)))
            heldDrink.Value = 0;
    }

    // Called by WashKitPart: the bucket filled / the brush wetted in it, the shampoo poured, the
    // brush taken or put back.
    public void RequestUseWash(WashKit.Part part)
    {
        if (IsOwner)
            UseWashServerRpc((byte)part);
    }

    [Rpc(SendTo.Server)]
    private void UseWashServerRpc(byte part, RpcParams rpcParams = default)
    {
        if (rpcParams.Receive.SenderClientId != OwnerClientId)
            return;
        string message = TripManager.Instance?.ServerUseWash((WashKit.Part)part, this);
        if (message != null)
            ToastOwnerRpc(message);
    }

    // Server (TripManager's wash kit): the brush into the hands, dried out / wetted in the
    // bucket / put back.
    public void ServerTakeBrush()
    {
        if (!IsServer || heldDrink.Value != 0)
            return;
        brushSoap.Value = 0;
        brushFoamy.Value = false;
        heldDrink.Value = (byte)DrinkType.Brush;
    }

    public void ServerWetBrush(bool soapy)
    {
        if (!IsServer || heldDrink.Value != (byte)DrinkType.Brush)
            return;
        brushSoap.Value = 100;
        brushFoamy.Value = soapy;
    }

    public void ServerDropBrush()
    {
        if (IsServer && heldDrink.Value == (byte)DrinkType.Brush)
            heldDrink.Value = 0;
    }

    // Server (the wash kit): its bucket, shampoo or hose into the hands / out of them ('gear'
    // None: whichever of them is held).
    public void ServerTakeWashGear(DrinkType gear)
    {
        if (IsServer && heldDrink.Value == 0 && DrinkTypes.IsWashGear(gear))
            heldDrink.Value = (byte)gear;
    }

    public void ServerDropWashGear(DrinkType gear)
    {
        if (!IsServer || !DrinkTypes.IsWashGear((DrinkType)heldDrink.Value))
            return;
        if (gear == DrinkType.None || heldDrink.Value == (byte)gear)
            heldDrink.Value = 0;
    }

    // Server -> owner: the shampoo's pour (its cap, then into the bucket at 'bucketInRoute').
    [Rpc(SendTo.Owner)]
    public void OpenShampooPourOwnerRpc(Vector3 bucketInRoute) => ColognePour.OpenShampoo(this, WorldOrigin.ToWorld(bucketInRoute));

    // Owner (ColognePour's shampoo mode): poured, this well.
    public void RequestShampooPoured(float quality)
    {
        if (IsOwner)
            ShampooPouredServerRpc(Mathf.Clamp01(quality));
    }

    [Rpc(SendTo.Server)]
    private void ShampooPouredServerRpc(float quality, RpcParams rpcParams = default)
    {
        if (rpcParams.Receive.SenderClientId != OwnerClientId)
            return;
        string message = TripManager.Instance?.ServerShampooPoured(this, quality);
        if (message != null)
            ToastOwnerRpc(message);
    }

    // Owner, each frame: the hose held, the left button sprays; on a bus's windscreen in reach,
    // the server rinses it a little. Walked further from the reel than the hose reaches, it
    // goes back on its reel.
    private void UpdateHose()
    {
        bool hose = HeldDrink == DrinkType.Hose;
        bool spraying = hose && !UiFocus.GameInputBlocked && Mouse.current != null && Mouse.current.leftButton.isPressed && drivingVehicle == null;
        if (netSpraying.Value != spraying)
            netSpraying.Value = spraying;
        if (!hose)
            return;
        TripManager trip = TripManager.Instance;
        if (trip == null || !trip.HasWashKit || (transform.position - trip.WashHoseReel).sqrMagnitude > TripManager.HoseLength * TripManager.HoseLength)
        {
            DiscardDrinkServerRpc();
            TripHud.Toast("Hortum o kadar uzanmıyor - makarasına geri sarıldı.");
            return;
        }
        if (!spraying || Time.time < nextRinse || !AimedGlass(out Vehicle bus, out Vector2 at, out _, HoseReach))
            return;
        nextRinse = Time.time + 0.15f;
        HoseServerRpc(new NetworkObjectReference(bus.NetworkObject), at);
    }

    [Rpc(SendTo.Server)]
    private void HoseServerRpc(NetworkObjectReference busReference, Vector2 at, RpcParams rpcParams = default)
    {
        if (rpcParams.Receive.SenderClientId != OwnerClientId || heldDrink.Value != (byte)DrinkType.Hose)
            return;
        if (busReference.TryGet(out NetworkObject busObject) && busObject.TryGetComponent(out Vehicle bus))
            TripManager.Instance?.ServerHoseRinse(this, bus, at);
    }

    // Every peer: the spray from the held nozzle while its holder sprays, and the hose from the
    // kit's reel to it.
    private bool shownBucketWater, shownBucketFoam;

    private void ShowHose()
    {
        // The carried bucket drawn again when its water or foam changes (filled at the fountain).
        if (HeldDrink == DrinkType.Bucket && cupVisual != null && TripManager.Instance != null)
        {
            bool watered = TripManager.Instance.WashWater > 0, foamy = TripManager.Instance.WashFoam > 0;
            if (watered != shownBucketWater || foamy != shownBucketFoam)
                HandleHeldDrinkChanged(heldDrink.Value, heldDrink.Value);
        }

        bool hose = HeldDrink == DrinkType.Hose && cupVisual != null;
        Transform nozzle = hose ? WashKit.FindDeep(cupVisual.transform, "Point_Nozzle") : null;
        TripManager trip = TripManager.Instance;
        if (hose && nozzle != null && trip != null && trip.HasWashKit)
        {
            if (hoseLine == null)
            {
                GameObject lineObject = new GameObject("HoseLine");
                hoseLine = lineObject.AddComponent<LineRenderer>();
                hoseLine.positionCount = 12;
                hoseLine.widthMultiplier = 0.03f;
                hoseLine.numCapVertices = 2;
                hoseLine.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                Material green = RuntimeMaterials.Lit != null ? new Material(RuntimeMaterials.Lit) : new Material(Shader.Find("Universal Render Pipeline/Lit"));
                green.SetColor("_BaseColor", new Color(0.2f, 0.55f, 0.25f));
                hoseLine.sharedMaterial = green;
            }
            hoseLine.enabled = true;
            Vector3 from = trip.WashHoseReel, to = nozzle.position - nozzle.forward * 0.1f;
            float sag = Mathf.Min(1.2f, Vector3.Distance(from, to) * 0.12f);
            for (int i = 0; i < hoseLine.positionCount; i++)
            {
                float t = i / (hoseLine.positionCount - 1f);
                Vector3 point = Vector3.Lerp(from, to, t);
                point.y -= Mathf.Sin(t * Mathf.PI) * sag;
                // Lying on the ground between: not below it.
                point.y = Mathf.Max(point.y, Mathf.Min(from.y, to.y) - 0.3f);
                hoseLine.SetPosition(i, point);
            }
        }
        else if (hoseLine != null && hoseLine.enabled)
            hoseLine.enabled = false;

        bool spraying = hose && nozzle != null && netSpraying.Value;
        if (spraying && hoseSpray == null)
            BuildHoseSpray();
        if (hoseSpray != null)
        {
            if (spraying)
            {
                hoseSpray.transform.SetPositionAndRotation(nozzle.position, nozzle.rotation);
                if (!hoseSpray.isEmitting)
                    hoseSpray.Play();
                if (!hoseAudio.isPlaying)
                    hoseAudio.Play();
            }
            else
            {
                if (hoseSpray.isEmitting)
                    hoseSpray.Stop(true, ParticleSystemStopBehavior.StopEmitting);
                if (hoseAudio.isPlaying)
                    hoseAudio.Stop();
            }
        }
    }

    // A jet of water out along the nozzle, falling in an arc and splashing where it lands.
    private void BuildHoseSpray()
    {
        GameObject host = new GameObject("HoseSpray");
        hoseSpray = host.AddComponent<ParticleSystem>();
        hoseSpray.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = hoseSpray.main;
        main.playOnAwake = false;
        main.startLifetime = new ParticleSystem.MinMaxCurve(0.5f, 0.9f);
        main.startSpeed = new ParticleSystem.MinMaxCurve(9f, 11f);
        main.startSize = new ParticleSystem.MinMaxCurve(0.02f, 0.05f);
        main.startColor = new Color(0.8f, 0.9f, 1f, 0.7f);
        main.gravityModifier = 1f;
        main.maxParticles = 600;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        var emission = hoseSpray.emission;
        emission.rateOverTime = 420f;
        var shape = hoseSpray.shape;
        shape.shapeType = ParticleSystemShapeType.Cone;
        shape.angle = 3f;
        shape.radius = 0.005f;
        var collision = hoseSpray.collision;
        collision.enabled = true;
        collision.type = ParticleSystemCollisionType.World;
        collision.mode = ParticleSystemCollisionMode.Collision3D;
        collision.quality = ParticleSystemCollisionQuality.Medium;
        collision.dampen = 0.6f;
        collision.bounce = 0.15f;
        collision.lifetimeLoss = 0.6f;
        ParticleSystemRenderer drawn = host.GetComponent<ParticleSystemRenderer>();
        drawn.renderMode = ParticleSystemRenderMode.Stretch;
        drawn.velocityScale = 0.03f;
        drawn.lengthScale = 1f;
        drawn.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        Material puff = BusSpray.BuildMaterial();
        if (puff != null)
            drawn.sharedMaterial = puff;
        hoseAudio = host.AddComponent<AudioSource>();
        hoseAudio.clip = ProceduralAudio.HoseLoop("HoseSpray", 6f, 2244); // a seamless loop, not a burst played over and over
        hoseAudio.loop = true;
        hoseAudio.spatialBlend = 1f;
        hoseAudio.minDistance = 2f;
        hoseAudio.maxDistance = 25f;
        hoseAudio.volume = 0.5f;
    }

    // Owner, each frame: with the brush, the left button held while the view is on a bus's
    // windscreen from outside, close enough - the glass is scrubbed there (the server takes the
    // grime off; a puff of foam and a swish here).
    private void UpdateScrubbing()
    {
        bool held = HeldDrink == DrinkType.Brush && !UiFocus.GameInputBlocked && Mouse.current != null && Mouse.current.leftButton.isPressed;
        Vehicle bus = null;
        Vector2 at = default;
        Vector3 world = default;
        scrubbing = held && AimedGlass(out bus, out at, out world);
        // The brush works to and fro while it scrubs.
        if (cupVisual != null && HeldDrink == DrinkType.Brush)
            cupVisual.transform.localPosition = brushRest + (scrubbing ? new Vector3(Mathf.Sin(Time.time * 13f) * 0.05f, Mathf.Sin(Time.time * 26f) * 0.015f, 0f) : Vector3.zero);
        if (!scrubbing || Time.time < nextScrub)
            return;
        nextScrub = Time.time + 0.12f;
        ScrubServerRpc(new NetworkObjectReference(bus.NetworkObject), at);
        if (brushSoap.Value > 0)
            ScrubEffects(world, bus);
    }

    // The bus windscreen the view is on, from outside and within reach: where on its plane
    // (along right, along up) and in the world.
    private bool AimedGlass(out Vehicle bus, out Vector2 at, out Vector3 world) => AimedGlass(out bus, out at, out world, ScrubReach);

    private bool AimedGlass(out Vehicle bus, out Vector2 at, out Vector3 world, float reach)
    {
        bus = null;
        at = default;
        world = default;
        if (cameraTransform == null || currentInterior != null || drivingVehicle != null)
            return false;
        Vector3 eye = cameraTransform.position, look = cameraTransform.forward;
        foreach (Vehicle vehicle in Vehicle.All)
        {
            if (vehicle == null || vehicle.IsCar || !vehicle.isActiveAndEnabled || !vehicle.TryGetComponent(out WindscreenRain glass))
                continue;
            Transform t = vehicle.transform;
            Vector3 center = t.TransformPoint(glass.GlassCenter);
            if ((center - eye).sqrMagnitude > (reach + 4f) * (reach + 4f))
                continue;
            Vector3 origin = t.InverseTransformPoint(eye), direction = t.InverseTransformDirection(look);
            float facing = Vector3.Dot(direction, glass.GlassNormal);
            if (facing > -0.15f)
                continue; // not looking at its outer face
            float distance = Vector3.Dot(glass.GlassCenter - origin, glass.GlassNormal) / facing;
            if (distance <= 0f || distance > reach)
                continue;
            Vector3 hit = origin + direction * distance - glass.GlassCenter;
            Vector2 onGlass = new Vector2(Vector3.Dot(hit, glass.GlassRight), Vector3.Dot(hit, glass.GlassUp));
            Vector2 half = glass.GlassHalfSize;
            if (Mathf.Abs(onGlass.x) > half.x || Mathf.Abs(onGlass.y) > half.y)
                continue;
            float depth = glass.GlassDepth(onGlass);
            if (float.IsNaN(depth))
                continue;
            bus = vehicle;
            at = onGlass;
            world = t.TransformPoint(glass.GlassCenter + glass.GlassRight * onGlass.x + glass.GlassUp * onGlass.y + glass.GlassNormal * (depth + 0.01f));
            return true;
        }
        return false;
    }

    [Rpc(SendTo.Server)]
    private void ScrubServerRpc(NetworkObjectReference busReference, Vector2 at, RpcParams rpcParams = default)
    {
        if (rpcParams.Receive.SenderClientId != OwnerClientId || heldDrink.Value != (byte)DrinkType.Brush)
            return;
        if (!busReference.TryGet(out NetworkObject busObject) || !busObject.TryGetComponent(out Vehicle bus) || !busObject.TryGetComponent(out WindscreenRain glass))
            return;
        if ((busObject.transform.TransformPoint(glass.GlassCenter) - transform.position).sqrMagnitude > 7f * 7f)
            return;
        if (brushSoap.Value == 0)
        {
            if (Time.time >= dryToastAt)
            {
                dryToastAt = Time.time + 4f;
                ToastOwnerRpc("Fırça kuru - kovaya daldır (E kova).");
            }
            return;
        }
        float before = bus.GlassDirtAverage;
        bus.ServerScrubGlass(at, glass.GlassHalfSize, ScrubRadius, brushFoamy.Value ? 0.2f : 0.07f);
        if (brushFoamy.Value)
            bus.ServerFoamGlass(at, glass.GlassHalfSize, ScrubRadius, 0.3f); // the shampoo stays on as foam till it's rinsed
        // The others see the brush's foam and hear it too (the scrubber's machine makes its own).
        float depth = glass.GlassDepth(at);
        Vector3 local = glass.GlassCenter + glass.GlassRight * at.x + glass.GlassUp * at.y + glass.GlassNormal * ((float.IsNaN(depth) ? 0f : depth) + 0.01f);
        ScrubFxRpc(busReference, WorldOrigin.ToRoute(busObject.transform.TransformPoint(local)));
        brushSoap.Value = (byte)Mathf.Max(0, brushSoap.Value - 3); // a dip lasts about four seconds of scrubbing
        if (brushSoap.Value == 0)
            ToastOwnerRpc("Fırça kurudu - kovaya daldır (E kova).");
        if (before > 0.05f && bus.GlassDirtAverage <= 0.05f)
            ToastOwnerRpc("Ön cam pırıl pırıl!");
    }

    [Rpc(SendTo.NotOwner)]
    private void ScrubFxRpc(NetworkObjectReference busReference, Vector3 inRoute)
    {
        if (busReference.TryGet(out NetworkObject busObject) && busObject.TryGetComponent(out Vehicle bus))
            ScrubEffects(WorldOrigin.ToWorld(inRoute), bus);
    }

    // A puff of foam where the brush is, and its swish - here on the scrubber's machine as it
    // scrubs, on the others' from the server (ScrubFxRpc).
    private void ScrubEffects(Vector3 world, Vehicle bus)
    {
        if (scrubFoam == null)
        {
            GameObject host = new GameObject("ScrubFoam");
            scrubFoam = host.AddComponent<ParticleSystem>();
            scrubFoam.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = scrubFoam.main;
            main.playOnAwake = false;
            main.loop = false;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.6f, 1.2f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0.05f, 0.25f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.03f, 0.07f);
            main.startColor = new Color(1f, 1f, 1f, 0.85f);
            main.gravityModifier = 0.35f;
            main.maxParticles = 120;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            var emission = scrubFoam.emission;
            emission.rateOverTime = 0f;
            var shape = scrubFoam.shape;
            shape.shapeType = ParticleSystemShapeType.Sphere;
            shape.radius = 0.12f;
            ParticleSystemRenderer drawn = host.GetComponent<ParticleSystemRenderer>();
            Material puff = BusSpray.BuildMaterial();
            if (puff != null)
                drawn.sharedMaterial = puff;
            drawn.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            scrubAudio = host.AddComponent<AudioSource>();
            scrubAudio.playOnAwake = false;
            scrubAudio.spatialBlend = 1f;
            scrubAudio.minDistance = 1.5f;
            scrubAudio.maxDistance = 15f;
            swishClip ??= ProceduralAudio.AirHiss("BrushSwish", 0.3f, 0.12f, 1800f, 7000f, 4321);
        }
        scrubFoam.transform.position = world;
        scrubFoam.Emit(brushFoamy.Value ? 5 : 2);
        if (Time.time >= nextSwish && scrubAudio != null && swishClip != null)
        {
            nextSwish = Time.time + 0.28f;
            scrubAudio.pitch = Random.Range(0.85f, 1.15f);
            scrubAudio.PlayOneShot(swishClip, 0.5f);
        }
    }

    // Called by TeaKettle: water on, the tea brewed, a stale pot thrown out.
    public void RequestUseKettle()
    {
        if (IsOwner)
            UseKettleServerRpc();
    }

    [Rpc(SendTo.Server)]
    private void UseKettleServerRpc(RpcParams rpcParams = default)
    {
        if (rpcParams.Receive.SenderClientId != OwnerClientId)
            return;
        string message = RefreshmentStock.Instance?.ServerUseKettle();
        if (message != null)
            ToastOwnerRpc(message);
    }

    // Called by GalleyBin: the empties collected on the tray dropped in.
    public void RequestUseBin()
    {
        if (!IsOwner)
            return;
        bool bag = HeldDrink == DrinkType.TrashBag;
        if (!bag && (HeldDrink != DrinkType.Tray || EmptiesOnTray == 0))
        {
            TripHud.Toast(DrinkTypes.IsServable(HeldDrink) ? "Elindekini G ile dökebilirsin - çöp, toplanan çöpler için."
                : "Çöp kapağı - yolculardan çöp poşetine topladıklarını buraya boşalt.");
            return;
        }
        BinServerRpc();
    }

    public int EmptiesOnTray
    {
        get
        {
            int count = 0;
            for (int i = 0; i < TrayCount; i++)
            {
                if (DrinkTypes.IsEmpty(trayItems[i]))
                    count++;
            }
            return count;
        }
    }

    [Rpc(SendTo.Server)]
    private void BinServerRpc(RpcParams rpcParams = default)
    {
        if (rpcParams.Receive.SenderClientId != OwnerClientId)
            return;
        if (heldDrink.Value == (byte)DrinkType.TrashBag)
        {
            int count = bagCount.Value;
            heldDrink.Value = 0;
            ToastOwnerRpc(count > 0 ? $"Poşet çöpe atıldı ({count} çöp)." : "Boş poşet kaldırıldı.");
            return;
        }
        if (heldDrink.Value != (byte)DrinkType.Tray)
            return;
        int dropped = 0;
        for (int i = trayItems.Count - 1; i >= 0; i--)
        {
            if (DrinkTypes.IsEmpty(trayItems[i]))
            {
                trayItems.RemoveAt(i);
                dropped++;
            }
        }
        if (dropped == 0)
            return;
        if (trayItems.Count == 0)
            heldDrink.Value = 0;
        ToastOwnerRpc($"{dropped} boş çöpe atıldı.");
    }

    // A passenger's rubbish into the bin bag - their empty, else what's at their feet (empty
    // hands take a bag out of the pocket).
    [Rpc(SendTo.Server)]
    private void CollectEmptyServerRpc(NetworkObjectReference passengerReference, RpcParams rpcParams = default)
    {
        if (rpcParams.Receive.SenderClientId != OwnerClientId)
            return;
        if (heldDrink.Value != 0 && heldDrink.Value != (byte)DrinkType.TrashBag)
            return;
        if (!passengerReference.TryGet(out NetworkObject passengerObject) || !passengerObject.TryGetComponent(out Passenger passenger)
            || Vector3.Distance(passengerObject.transform.position, transform.position) > interactRange + 2f)
            return;
        if (heldDrink.Value == (byte)DrinkType.TrashBag && bagCount.Value >= BagCapacity)
        {
            ToastOwnerRpc("Poşet dolu - tezgâhtaki çöp kapağına boşalt.");
            return;
        }
        bool got = passenger.HasEmpty ? passenger.ServerTakeEmpty() != 0 : passenger.ServerTakeFloorTrash() != 0;
        if (!got)
            return;
        if (heldDrink.Value != (byte)DrinkType.TrashBag)
        {
            bagCount.Value = 0;
            heldDrink.Value = (byte)DrinkType.TrashBag;
        }
        bagCount.Value = (byte)Mathf.Min(BagCapacity, bagCount.Value + 1);
    }

    // Whether E at 'passenger' collects their rubbish now: an empty or litter at their feet,
    // the hands free (or holding the bag, with room in it), and nothing else they'd want first.
    private bool CollectsEmptyFrom(Passenger passenger)
    {
        if (passenger == null || !(passenger.HasEmpty || passenger.HasFloorTrash) || heldPickup != null || HoldsDroppedItem)
            return false;
        if (HeldDrink == DrinkType.TrashBag)
            return bagCount.Value < BagCapacity;
        return HeldDrink == DrinkType.None
               && !(PushedTrolley != null && passenger.WantedDrink != DrinkType.None);
    }

    // Why the item in hand can't go back at the stand for 'at' now (null: it can).
    private string PutBackRefusal(DrinkType at)
    {
        DrinkType held = HeldDrink;
        string name = DrinkTypes.DisplayName(held).ToLowerInvariant();
        RefreshmentStock stock = RefreshmentStock.Instance;
        if (held == DrinkType.Coffee)
            return "Kahve geri konmaz - yolcuya ver ya da G ile dök.";
        if (at != held)
            return $"Elinde {name} var - önce yerine geri koy (sarı çizgili yer) ya da G ile bırak.";
        if (stock == null || !stock.Tracks(held))
            return $"Bu {name} tezgâha geri konmaz - G ile bırak.";
        if (DrinkTypes.CanSpill(held) && drinkFill < 0.9f)
            return "Çay dökülmüş - geri konmaz, G ile dök.";
        if (!stock.CounterHasRoom(held))
            return $"Tezgâhta {name} yeri dolu - G ile bırak.";
        return null;
    }

    [Rpc(SendTo.Server)]
    private void PutBackDrinkServerRpc(RpcParams rpcParams = default)
    {
        if (rpcParams.Receive.SenderClientId != OwnerClientId || !DrinkTypes.IsServable((DrinkType)heldDrink.Value))
            return;
        RefreshmentStock stock = RefreshmentStock.Instance;
        if (stock == null || !stock.ServerPutBack((DrinkType)heldDrink.Value))
        {
            ToastOwnerRpc("Tezgâhta yeri dolu - geri konmadı.");
            return;
        }
        heldDrink.Value = 0;
    }

    [Rpc(SendTo.Server)]
    private void TakeDrinkServerRpc(byte drink, RpcParams rpcParams = default)
    {
        if (rpcParams.Receive.SenderClientId != OwnerClientId || drink == 0 || !DrinkTypes.IsServable((DrinkType)drink)
            || heldDrink.Value == (byte)DrinkType.Supplies || heldDrink.Value == (byte)DrinkType.CounterRefill)
            return;

        RefreshmentStock stock = RefreshmentStock.Instance;
        float quality = 1f;
        // Tea is poured from the kettle into one of the glasses on the counter.
        if (stock != null && drink == (byte)DrinkType.Tea && stock.CounterCount(DrinkType.Tea) > 0
            && !stock.ServerPourTea(out quality, out string noTea))
        {
            ToastOwnerRpc(noTea);
            return;
        }
        if (stock != null && !stock.ServerTake((DrinkType)drink))
        {
            ToastOwnerRpc($"Tezgâhta {DrinkTypes.DisplayName((DrinkType)drink).ToLowerInvariant()} kalmadı - orta kapıdaki ikram deposundan tepsiyle getir.");
            return;
        }
        if (quality < 0.9f)
            ToastOwnerRpc("Çay bayat - yolcular memnun kalmaz. Çaydanlıkta E: dök, yeniden demle.");
        nextQuality = quality;
        heldDrink.Value = drink;
    }

    // The depot crate unpacked at the galley: every item back up to what fits on the counter.
    [Rpc(SendTo.Server)]
    private void RefillCounterServerRpc(RpcParams rpcParams = default)
    {
        if (rpcParams.Receive.SenderClientId != OwnerClientId || heldDrink.Value != (byte)DrinkType.CounterRefill)
            return;
        RefreshmentStock stock = RefreshmentStock.Instance;
        if (stock == null)
            return;
        int units = stock.ServerRefillCounter();
        heldDrink.Value = 0;
        ToastOwnerRpc(units > 0 ? $"Tezgâha {units} ikram dizildi." : "Tezgâh zaten dolu.");
    }

    // Called by RefreshmentDepot (the compartment by the middle door): empty-handed, a crate
    // for the galley counter; with the market's supply box, the depot is restocked.
    public void RequestUseDepot()
    {
        if (!IsOwner)
            return;
        if (HeldDrink == DrinkType.Supplies)
        {
            RestockServerRpc();
            return;
        }
        if (heldPickup != null || HoldsDroppedItem || (HeldDrink != DrinkType.None && HeldDrink != DrinkType.Tray))
        {
            TripHud.Toast("Elin dolu - önce elindekini bırak (G).");
            return;
        }
        // The depot's boxes on this player's screen: items picked onto the tray one by one.
        DepotPicker.Open(this, currentInteractable != null ? currentInteractable.transform : transform);
    }

    // Called by VendorStall (a seller at a stop): a glass of tea to carry, a simit, a drink at
    // the fountain.
    public void RequestFromVendor(VendorStall.Goods goods)
    {
        if (!IsOwner)
            return;
        if (goods == VendorStall.Goods.Tea && (heldPickup != null || HeldDrink != DrinkType.None))
        {
            TripHud.Toast("Elin dolu - önce elindekini bırak (G).");
            return;
        }
        FromVendorServerRpc((byte)goods);
    }

    private const int TeaPrice = 10, SimitPrice = 15;

    [Rpc(SendTo.Server)]
    private void FromVendorServerRpc(byte goods, RpcParams rpcParams = default)
    {
        if (rpcParams.Receive.SenderClientId != OwnerClientId)
            return;
        switch ((VendorStall.Goods)goods)
        {
            case VendorStall.Goods.Tea:
                if (heldDrink.Value != 0)
                    return;
                heldDrink.Value = (byte)DrinkType.Tea;
                TripManager.Instance?.ServerAddSupplyCost(TeaPrice);
                ToastOwnerRpc($"Çay alındı ({TeaPrice} TL) - isteyen bir yolcuya götür.");
                break;
            case VendorStall.Goods.Simit:
                TripManager.Instance?.ServerAddSupplyCost(SimitPrice);
                ToastOwnerRpc($"Sıcak simit aldın, afiyet olsun! ({SimitPrice} TL)");
                break;
            default:
                if (heldDrink.Value == (byte)DrinkType.Bucket)
                {
                    string filled = TripManager.Instance?.ServerFillBucket(this);
                    if (filled != null)
                        ToastOwnerRpc(filled);
                    break;
                }
                ToastOwnerRpc("Çeşmeden buz gibi su içtin.");
                break;
        }
    }

    // Called by MarketStand (the rest stop's market): a supply box for the galley.
    public void RequestBuySupplies()
    {
        if (!IsOwner)
            return;
        if (heldPickup != null || HeldDrink != DrinkType.None)
        {
            TripHud.Toast("Elin dolu - önce elindekini bırak (G).");
            return;
        }
        BuySuppliesServerRpc();
    }

    [Rpc(SendTo.Server)]
    private void BuySuppliesServerRpc(RpcParams rpcParams = default)
    {
        if (rpcParams.Receive.SenderClientId != OwnerClientId || heldDrink.Value != 0)
            return;
        RefreshmentStock stock = RefreshmentStock.Instance;
        if (stock == null)
            return;
        if (stock.MissingUnits == 0)
        {
            ToastOwnerRpc("Otobüsteki ikram deposu zaten dolu.");
            return;
        }
        heldDrink.Value = (byte)DrinkType.Supplies;
        ToastOwnerRpc("İkram kolisi alındı - otobüsün orta kapısındaki ikram deposuna götür (E).");
    }

    // The market's supply box emptied into the depot: everything there back to full, paid for
    // the units added.
    [Rpc(SendTo.Server)]
    private void RestockServerRpc(RpcParams rpcParams = default)
    {
        if (rpcParams.Receive.SenderClientId != OwnerClientId || heldDrink.Value != (byte)DrinkType.Supplies)
            return;
        RefreshmentStock stock = RefreshmentStock.Instance;
        if (stock == null)
            return;
        int units = stock.ServerRestock(out int cost);
        TripManager.Instance?.ServerAddSupplyCost(cost);
        heldDrink.Value = 0;
        ToastOwnerRpc($"Depoya yerleştirildi: {units} ürün, {cost} TL (sefer raporundan düşülür).");
    }

    [Rpc(SendTo.Owner)]
    private void ToastOwnerRpc(string message) => TripHud.Toast(message);

    [Rpc(SendTo.Server)]
    private void ServeDrinkServerRpc(NetworkObjectReference passengerReference, float cupFill, RpcParams rpcParams = default)
    {
        if (rpcParams.Receive.SenderClientId != OwnerClientId || heldDrink.Value == 0)
            return;
        if (!passengerReference.TryGet(out NetworkObject passengerObject))
            return;

        Passenger passenger = passengerObject.GetComponent<Passenger>();
        if (passenger == null || Vector3.Distance(passengerObject.transform.position, transform.position) > interactRange + 2f)
            return;

        if (passenger.TryServe((DrinkType)heldDrink.Value, Mathf.Clamp01(cupFill), heldQuality))
            heldDrink.Value = 0;
    }

    // Carrying a passenger's dropped phone or wallet (TripManager).
    public bool HoldsDroppedItem => TripManager.Instance != null && IsSpawned && TripManager.Instance.DroppedItemHolder == OwnerClientId;

    // Called by DroppedItem: picked up off the floor, hands empty.
    public void RequestTakeDroppedItem()
    {
        if (!IsOwner)
            return;
        if (heldPickup != null || HeldDrink != DrinkType.None)
        {
            TripHud.Toast("Elin dolu - önce elindekini bırak (G).");
            return;
        }
        TakeDroppedItemServerRpc();
    }

    [Rpc(SendTo.Server)]
    private void TakeDroppedItemServerRpc(RpcParams rpcParams = default)
    {
        if (rpcParams.Receive.SenderClientId != OwnerClientId || heldDrink.Value != 0)
            return;
        TripManager trip = TripManager.Instance;
        if (trip == null)
            return;
        trip.ServerTakeDroppedItem(OwnerClientId);
        ToastOwnerRpc($"Yerden bir {trip.DroppedItemName} aldın - üstünde \"{trip.DroppedItemClue}\" yazıyor. Sahibini bul (biletlerde isimler var) ve ver (E).");
    }

    [Rpc(SendTo.Server)]
    private void ReturnDroppedItemServerRpc(NetworkObjectReference passengerReference, RpcParams rpcParams = default)
    {
        if (rpcParams.Receive.SenderClientId != OwnerClientId || !passengerReference.TryGet(out NetworkObject passengerObject))
            return;
        if (Vector3.Distance(passengerObject.transform.position, transform.position) > interactRange + 2f)
            return;
        TripManager.Instance?.ServerReturnDroppedItem(passengerObject.GetComponent<Passenger>(), OwnerClientId);
    }

    [Rpc(SendTo.Server)]
    private void AttendServerRpc(NetworkObjectReference passengerReference, RpcParams rpcParams = default)
    {
        if (rpcParams.Receive.SenderClientId != OwnerClientId || !passengerReference.TryGet(out NetworkObject passengerObject))
            return;
        Passenger passenger = passengerObject.GetComponent<Passenger>();
        if (passenger == null || Vector3.Distance(passengerObject.transform.position, transform.position) > interactRange + 2f)
            return;
        if (passenger.ServerAttend((DrinkType)heldDrink.Value))
            heldDrink.Value = 0;
    }

    [Rpc(SendTo.Server)]
    private void ServeFromTrolleyServerRpc(NetworkObjectReference passengerReference, RpcParams rpcParams = default)
    {
        if (rpcParams.Receive.SenderClientId != OwnerClientId || heldDrink.Value != 0)
            return;
        if (!passengerReference.TryGet(out NetworkObject passengerObject))
            return;
        ServiceTrolley trolley = ServiceTrolley.PushedBy(OwnerClientId);
        trolley?.ServerServe(passengerObject.GetComponent<Passenger>(), OwnerClientId);
    }

    // Server (ServiceTrolley): the servable item in hand goes onto the trolley's tray - what it was.
    public DrinkType ServerTakeFromHand()
    {
        DrinkType held = (DrinkType)heldDrink.Value;
        if (!IsServer || !DrinkTypes.IsServable(held))
            return DrinkType.None;
        heldDrink.Value = 0;
        return held;
    }

    // Server (ServiceTrolley): 'drink' off the tray into the empty hand, its cup as full as it was.
    public bool ServerGiveDrink(DrinkType drink, float fill)
    {
        if (!IsServer || heldDrink.Value != 0 || !DrinkTypes.IsServable(drink))
            return false;
        heldDrink.Value = (byte)drink;
        SetDrinkFillOwnerRpc(fill);
        return true;
    }

    // The fill may land before or after the hand's state does (that comes with the next tick).
    [Rpc(SendTo.Owner)]
    private void SetDrinkFillOwnerRpc(float fill)
    {
        if (HeldDrink != DrinkType.None && cupVisual != null)
        {
            drinkFill = Mathf.Clamp01(fill);
            UpdateCupVisual();
        }
        else
            pendingFill = Mathf.Clamp01(fill);
    }

    [Rpc(SendTo.Server)]
    private void DiscardDrinkServerRpc(RpcParams rpcParams = default)
    {
        if (rpcParams.Receive.SenderClientId == OwnerClientId)
            heldDrink.Value = 0;
    }

    // Cup in hand: at the hold point in front of the owner's camera (the camera rig is off on
    // other peers, so they see it at the player's side instead).
    private void HandleHeldDrinkChanged(byte previous, byte current)
    {
        // The tray put down some other way (knocked over, reset) with things still on it: they
        // go back into the depot, not into thin air.
        if (IsServer && previous == (byte)DrinkType.Tray && current != (byte)DrinkType.Tray && trayItems.Count > 0)
            ServerDumpTray(clear: true);
        if (IsServer && previous != current)
        {
            heldQuality = nextQuality;
            nextQuality = 1f;
        }
        if (IsServer && previous == (byte)DrinkType.TrashBag && current != (byte)DrinkType.TrashBag)
            bagCount.Value = 0;
        if (IsServer && previous == (byte)DrinkType.Brush && current != (byte)DrinkType.Brush)
        {
            brushSoap.Value = 0;
            TripManager.Instance?.ServerBrushReturned(OwnerClientId);
        }
        if (IsServer && previous != current && DrinkTypes.IsWashGear((DrinkType)previous))
            TripManager.Instance?.ServerWashGearReturned((DrinkType)previous, OwnerClientId);

        if (cupVisual != null)
            Destroy(cupVisual);
        cupVisual = null;
        cupLiquid = null;
        heldTray = null;
        heldBag = null;

        DrinkType drink = (DrinkType)current;
        if (drink == DrinkType.None)
            return;

        if (drink == DrinkType.TrashBag)
        {
            // The bin bag hanging from the hand at the side, fuller as it fills.
            bool own = IsOwner && holdPoint != null;
            GameObject bagAnchor = new GameObject("HeldBag");
            bagAnchor.transform.SetParent(own ? holdPoint : transform, false);
            bagAnchor.transform.localPosition = own ? new Vector3(0.34f, -0.42f, -0.55f) : new Vector3(0.34f, 0.85f, 0.12f);
            heldBag = TrashVisual.BuildBag(bagAnchor.transform).transform;
            SizeBag();
            cupVisual = bagAnchor;
            if (handVisualHidden && IsOwner)
                cupVisual.SetActive(false);
            return;
        }

        if (drink == DrinkType.Brush)
        {
            // The long brush held out ahead and up (the handle from the hand, the head high).
            bool own = IsOwner && holdPoint != null;
            GameObject brushAnchor = new GameObject("HeldBrush");
            brushAnchor.transform.SetParent(own ? holdPoint : transform, false);
            brushAnchor.transform.localPosition = own ? new Vector3(0.22f, -0.42f, -0.62f) : new Vector3(0.3f, 0.95f, 0.25f);
            brushAnchor.transform.localRotation = Quaternion.Euler(own ? 58f : 40f, 0f, 0f);
            brushRest = brushAnchor.transform.localPosition;
            WashKit.BrushVisual(brushAnchor.transform);
            cupVisual = brushAnchor;
            if (handVisualHidden && IsOwner)
                cupVisual.SetActive(false);
            return;
        }

        if (DrinkTypes.IsWashGear(drink))
        {
            // The bucket hanging at the side by its handle, the shampoo jug in hand, the hose's
            // gun pointed ahead.
            bool own = IsOwner && holdPoint != null;
            GameObject gearAnchor = new GameObject("HeldWashGear");
            gearAnchor.transform.SetParent(own ? holdPoint : transform, false);
            if (drink == DrinkType.Bucket)
            {
                gearAnchor.transform.localPosition = own ? new Vector3(0.32f, -0.3f, -0.6f) : new Vector3(0.3f, 0.75f, 0.12f);
                TripManager trip = TripManager.Instance;
                shownBucketWater = trip != null && trip.WashWater > 0;
                shownBucketFoam = trip != null && trip.WashFoam > 0;
                WashKit.BucketVisual(gearAnchor.transform, shownBucketWater, shownBucketFoam);
            }
            else if (drink == DrinkType.Shampoo)
            {
                gearAnchor.transform.localPosition = own ? new Vector3(0.24f, -0.3f, -0.45f) : new Vector3(0.3f, 0.95f, 0.3f);
                WashKit.ShampooVisual(gearAnchor.transform);
            }
            else
            {
                gearAnchor.transform.localPosition = own ? new Vector3(0.22f, -0.2f, -0.4f) : new Vector3(0.28f, 1.1f, 0.35f);
                WashKit.HoseNozzleVisual(gearAnchor.transform);
            }
            cupVisual = gearAnchor;
            if (handVisualHidden && IsOwner)
                cupVisual.SetActive(false);
            return;
        }

        if (drink == DrinkType.Tray)
        {
            // Held level in both hands, low in front of the owner's view; at waist height in
            // front of the figure for everyone else.
            bool ownView = IsOwner && holdPoint != null;
            GameObject trayAnchor = new GameObject("HeldTray");
            trayAnchor.transform.SetParent(ownView ? holdPoint : transform, false);
            trayAnchor.transform.localPosition = ownView ? new Vector3(0f, -0.19f, -0.52f) : new Vector3(0f, 1.02f, 0.38f); // 48 cm ahead, 34 cm down
            heldTray = TrayVisual.Build(trayAnchor.transform);
            TrayVisual.Fill(heldTray, TrayList());
            cupVisual = trayAnchor;
            if (handVisualHidden && IsOwner)
                cupVisual.SetActive(false);
            return;
        }

        if (previous != current)
        {
            drinkFill = pendingFill >= 0f ? pendingFill : 1f; // a fresh cup, or one off the trolley's tray
            pendingFill = -1f;
        }

        bool inFrontOfCamera = IsOwner && holdPoint != null;
        GameObject anchor = new GameObject("HeldDrink");
        anchor.transform.SetParent(inFrontOfCamera ? holdPoint : transform, false);
        anchor.transform.localPosition = inFrontOfCamera ? new Vector3(0.22f, -0.16f, -0.35f) : new Vector3(0.3f, 1.0f, 0.35f);
        DrinkVisual.Create(drink, anchor.transform, out cupLiquid);
        cupVisual = anchor;
        if (handVisualHidden && IsOwner)
            cupVisual.SetActive(false);
        UpdateCupVisual();
    }

    private void HandleBagChanged(byte previous, byte current) => SizeBag();

    // Fuller and heavier-looking with what's in it.
    private void SizeBag()
    {
        if (heldBag != null)
            heldBag.localScale = Vector3.one * Mathf.Lerp(0.65f, 1.15f, bagCount.Value / (float)BagCapacity);
    }

    private List<DrinkType> TrayList()
    {
        trayScratch.Clear();
        for (int i = 0; i < TrayCount; i++)
            trayScratch.Add((DrinkType)trayItems[i]);
        return trayScratch;
    }

    private void HandleTrayChanged(NetworkListEvent<byte> change)
    {
        if (heldTray != null)
            TrayVisual.Fill(heldTray, TrayList());
        TrayChanged?.Invoke();
    }

    // The depot's view is up over the world (DepotPicker): what's in hand isn't drawn in front
    // of the camera meanwhile (the view shows the tray itself).
    public void SetHandVisualHidden(bool hidden)
    {
        handVisualHidden = hidden;
        if (cupVisual != null && IsOwner)
            cupVisual.SetActive(!hidden);
    }

    public void RequestTrayPick(DrinkType drink)
    {
        if (IsOwner)
            TrayPickServerRpc((byte)drink);
    }

    public void RequestTrayReturn(DrinkType drink)
    {
        if (IsOwner)
            TrayReturnServerRpc((byte)drink);
    }

    // One out of its box in the depot onto the tray (the hands take the tray up if empty).
    [Rpc(SendTo.Server)]
    private void TrayPickServerRpc(byte drink, RpcParams rpcParams = default)
    {
        if (rpcParams.Receive.SenderClientId != OwnerClientId || !DrinkTypes.IsServable((DrinkType)drink))
            return;
        if (heldDrink.Value != 0 && heldDrink.Value != (byte)DrinkType.Tray)
            return;
        if (trayItems.Count >= TrayCapacity)
        {
            ToastOwnerRpc("Tepsi dolu - önce tezgâha götür.");
            return;
        }
        RefreshmentStock stock = RefreshmentStock.Instance;
        if (stock == null || !stock.ServerTakeFromDepot((DrinkType)drink))
        {
            ToastOwnerRpc($"Depoda {DrinkTypes.DisplayName((DrinkType)drink).ToLowerInvariant()} kalmadı - mola tesisi marketinden ikram kolisi al.");
            return;
        }
        trayItems.Add(drink);
        if (heldDrink.Value != (byte)DrinkType.Tray)
            heldDrink.Value = (byte)DrinkType.Tray;
    }

    // One off the tray back into its box in the depot (the tray put away once it's empty).
    [Rpc(SendTo.Server)]
    private void TrayReturnServerRpc(byte drink, RpcParams rpcParams = default)
    {
        if (rpcParams.Receive.SenderClientId != OwnerClientId || heldDrink.Value != (byte)DrinkType.Tray)
            return;
        int index = LastOnTray(drink);
        RefreshmentStock stock = RefreshmentStock.Instance;
        if (index < 0 || stock == null)
            return;
        if (!stock.ServerReturnToDepot((DrinkType)drink))
        {
            ToastOwnerRpc($"{DrinkTypes.DisplayName((DrinkType)drink)} kutusu dolu.");
            return;
        }
        trayItems.RemoveAt(index);
        if (trayItems.Count == 0)
            heldDrink.Value = 0;
    }

    // One off the tray onto its place on the galley counter.
    [Rpc(SendTo.Server)]
    private void TrayPlaceServerRpc(byte drink, RpcParams rpcParams = default)
    {
        if (rpcParams.Receive.SenderClientId != OwnerClientId || heldDrink.Value != (byte)DrinkType.Tray)
            return;
        int index = LastOnTray(drink);
        RefreshmentStock stock = RefreshmentStock.Instance;
        if (index < 0 || stock == null)
            return;
        if (!stock.ServerPutBack((DrinkType)drink))
        {
            ToastOwnerRpc($"Tezgâhta {DrinkTypes.DisplayName((DrinkType)drink).ToLowerInvariant()} yeri dolu.");
            return;
        }
        trayItems.RemoveAt(index);
        if (trayItems.Count == 0)
        {
            heldDrink.Value = 0;
            ToastOwnerRpc("Tepsi boşaldı - hepsi tezgâhta.");
        }
    }

    private int LastOnTray(byte drink)
    {
        for (int i = trayItems.Count - 1; i >= 0; i--)
        {
            if (trayItems[i] == drink)
                return i;
        }
        return -1;
    }

    // Server: everything on the tray back into its box in the depot.
    private void ServerDumpTray(bool clear)
    {
        RefreshmentStock stock = RefreshmentStock.Instance;
        for (int i = 0; i < trayItems.Count; i++)
        {
            if (!DrinkTypes.IsEmpty(trayItems[i])) // the empties are just gone
                stock?.ServerReturnToDepot((DrinkType)trayItems[i]);
        }
        if (clear)
            trayItems.Clear();
    }

    // Why the tray's 'drink' can't go onto the galley counter's stand for it now (null: it can).
    private string TrayPlaceRefusal(DrinkType at)
    {
        RefreshmentStock stock = RefreshmentStock.Instance;
        string name = DrinkTypes.DisplayName(at).ToLowerInvariant();
        if (stock == null || !stock.Tracks(at))
            return "Buraya tepsiden bir şey konmaz.";
        if (TrayCountOf(at) == 0)
            return $"Tepside {name} yok.";
        if (!stock.CounterHasRoom(at))
            return $"Tezgâhta {name} yeri dolu ({stock.CounterCount(at)}/{stock.CounterCapacity(at)}).";
        return null;
    }

    // Owner only: slosh the drink based on how the bus and the player move.
    private void UpdateDrinkSpill(float deltaTime, bool jumped)
    {
        Vector3 velocity = controller.enabled ? controller.velocity : Vector3.zero;
        velocity.y = 0f;
        Vector3 change = velocity - lastWalkVelocity;
        lastWalkVelocity = velocity;

        DrinkType drink = HeldDrink;
        if (drink == DrinkType.None || !DrinkTypes.CanSpill(drink) || drinkFill <= 0f || deltaTime <= 0f)
            return;

        float lost = 0f;
        float ride = currentInterior != null ? currentInterior.RideAcceleration : 0f;
        lost += Mathf.Max(0f, ride - rideSpillThreshold) * rideSpillRate * deltaTime;
        lost += Mathf.Max(0f, change.magnitude - stepSpillThreshold) * stepSpillRate;
        if (sprintHeld && velocity.sqrMagnitude > 0.5f)
            lost += sprintSpillRate * deltaTime;
        if (jumped)
            lost += jumpSpill;
        if (Skills.Has(Skills.SteadyTray))
            lost *= 0.6f;

        if (lost <= 0f)
            return;
        float before = drinkFill;
        drinkFill = Mathf.Clamp01(drinkFill - lost);
        if (before >= 0.35f && drinkFill < 0.35f)
            TripHud.Toast("Bardak neredeyse boşaldı - G ile dök, yenisini al.");
        UpdateCupVisual();
    }

    private void LateUpdate()
    {
        CharacterContacts.Keep(controller);
        SyncRide();
        if (KnockedDown)
        {
            if (Time.time >= knockedDownUntil)
                GetUp();
            else
            {
                FollowFallenBody();
                return;
            }
        }
        UpdateFigurePose();
        if (IsOwner)
            UpdateZoom();
        if (IsOwner && drivingVehicle != null)
            UpdateDriveCameraFeel();
        if (IsOwner)
            KeepCameraClear();
        if (IsOwner)
            UpdateScrubbing();
        if (IsOwner)
            UpdateHose();
        ShowHose();
    }

    // The third-person cameras (walking, and the chase view at the wheel) never go into the
    // ground or through a wall: a sphere cast from the rig's pivot out to where the camera
    // wants to be stops it short of the first thing in the way (not this player, not the bus
    // being driven), and it never sits below the ground under it. Pulled in at once, eased
    // back out.
    private const float CameraRadius = 0.25f;
    private float cameraReach = -1f;
    private readonly RaycastHit[] cameraHits = new RaycastHit[16];

    // The chase view's distance is set for a coach: a car is followed much closer.
    private float ChaseScale => drivingVehicle != null && drivingVehicle.IsCar ? 0.5f : 1f;

    private void KeepCameraClear()
    {
        if (cameraTransform == null || cameraRigRoot == null || KnockedDown)
            return;
        Vector3 desired;
        if (drivingVehicle != null)
        {
            if (cockpitView)
                return;
            desired = vehicleCameraLocalPosition * CameraDistance * ChaseScale;
        }
        else if (seatedOn != null || currentInterior != null || cameraMode == CameraMode.Fps)
        {
            cameraReach = -1f;
            return;
        }
        else
            desired = (cameraMode == CameraMode.Tps ? tpsCameraLocalPosition : lockedTpsCameraLocalPosition) * CameraDistance;

        Transform rig = cameraRigRoot.transform;
        Transform parent = cameraTransform.parent;
        Vector3 pivot = rig.position;
        Vector3 wanted = parent.TransformPoint(desired);
        Vector3 toCamera = wanted - pivot;
        float full = toCamera.magnitude;
        if (full < 0.01f)
            return;
        Vector3 direction = toCamera / full;

        BoxCollider busBox = drivingVehicle != null ? drivingVehicle.GetComponent<BoxCollider>() : null;
        float reach = full;
        int count = Physics.SphereCastNonAlloc(pivot, CameraRadius, direction, cameraHits, full, ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < count; i++)
        {
            Collider hit = cameraHits[i].collider;
            if (hit == null || hit.transform.IsChildOf(transform)
                || (drivingVehicle != null && hit.transform.IsChildOf(drivingVehicle.transform)))
                continue;
            // Started inside it (distance 0): ignored - the pivot is the player's own head.
            if (cameraHits[i].distance <= 0f)
                continue;
            // At the wheel: whatever's in the bus (passengers, bags) isn't in the view's way.
            if (drivingVehicle != null && busBox != null && busBox.bounds.Contains(cameraHits[i].point))
                continue;
            reach = Mathf.Min(reach, Mathf.Max(0.3f, cameraHits[i].distance - 0.05f));
        }

        // In at once, out gently.
        cameraReach = cameraReach < 0f || reach < cameraReach ? reach : Mathf.MoveTowards(cameraReach, reach, Time.deltaTime * 6f);
        Vector3 position = pivot + direction * cameraReach;

        // Never under the ground beneath it (a gap in the colliders, a steep slope).
        Vector3 above = new Vector3(position.x, Mathf.Max(position.y, pivot.y) + 1f, position.z);
        int downs = Physics.RaycastNonAlloc(above, Vector3.down, cameraHits, 50f, ~0, QueryTriggerInteraction.Ignore);
        float ground = float.MinValue;
        for (int i = 0; i < downs; i++)
        {
            Collider hit = cameraHits[i].collider;
            if (hit == null || hit.transform.IsChildOf(transform)
                || (drivingVehicle != null && hit.transform.IsChildOf(drivingVehicle.transform)))
                continue;
            ground = Mathf.Max(ground, cameraHits[i].point.y);
        }
        if (ground > float.MinValue && ground <= pivot.y && position.y < ground + 0.3f)
            position.y = ground + 0.3f;

        cameraTransform.localPosition = parent.InverseTransformPoint(position);
    }

    // Right mouse held: a light zoom - the view narrows to 75% - eased in and out; the wheel
    // zooms further in (up) or back out (down) while it's held, and each press starts at 75%
    // again. Walking it sets the view here; at the wheel UpdateDriveCameraFeel applies it on
    // top of its own.
    private const float ZoomedView = 0.75f;
    private const float ZoomStep = 0.85f;                    // per wheel notch
    private const float ZoomMin = 0.2f, ZoomMax = 0.95f;     // 5x in .. barely
    private float zoomBlend;
    private float zoomedView = ZoomedView;
    private float zoomShown = ZoomedView;
    private float driveViewAngle = -1f;
    private float ZoomFactor => Mathf.Lerp(1f, zoomShown, Mathf.SmoothStep(0f, 1f, zoomBlend));

    // The wheel is the zoom's while the right button is held (not the bag's, the retarder's or
    // a dash knob's).
    public static bool ZoomHeld => Mouse.current != null && Mouse.current.rightButton.isPressed && !UiFocus.GameInputBlocked;

    private void UpdateZoom()
    {
        bool held = ZoomHeld;
        if (held && Mouse.current.rightButton.wasPressedThisFrame)
            zoomedView = zoomShown = ZoomedView;
        if (held)
        {
            float scroll = Mouse.current.scroll.ReadValue().y;
            if (Mathf.Abs(scroll) > 0.1f)
                zoomedView = Mathf.Clamp(zoomedView * (scroll > 0f ? ZoomStep : 1f / ZoomStep), ZoomMin, ZoomMax);
        }
        zoomShown = Mathf.Lerp(zoomShown, zoomedView, 1f - Mathf.Exp(-14f * Time.deltaTime));
        zoomBlend = Mathf.MoveTowards(zoomBlend, held ? 1f : 0f, Time.deltaTime / 0.2f);
        if (drivingVehicle == null && cameraTransform != null && cameraTransform.TryGetComponent(out Camera view))
            view.fieldOfView = FieldOfView * ZoomFactor;
    }

    // At the wheel: the view widens a little with speed (more in the chase view), and in the
    // cockpit the road comes up through the seat - a faint shake growing with speed.
    private void UpdateDriveCameraFeel()
    {
        float kmh = Mathf.Abs(drivingVehicle.ForwardSpeed) * 3.6f;
        if (cameraTransform != null && cameraTransform.TryGetComponent(out Camera view))
        {
            float target = FieldOfView + Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(40f, 110f, kmh)) * (cockpitView ? 4f : 7f);
            if (driveViewAngle < 0f)
                driveViewAngle = view.fieldOfView;
            driveViewAngle = Mathf.Lerp(driveViewAngle, target, 1f - Mathf.Exp(-3f * Time.deltaTime));
            view.fieldOfView = driveViewAngle * ZoomFactor;
        }
        if (!cockpitView || cameraRigRoot == null)
            return;
        float rumble = Mathf.InverseLerp(5f, 100f, kmh);
        // Kept faint and slowish: stronger, it read as the cabin jittering against the eye.
        float t = Time.time * 7f;
        Vector3 shake = new Vector3(Mathf.PerlinNoise(t, 0.3f) - 0.5f, Mathf.PerlinNoise(0.7f, t) - 0.5f, 0f) * (0.0025f * rumble);
        float roll = (Mathf.PerlinNoise(t * 0.5f, 5.1f) - 0.5f) * 0.08f * rumble;
        Quaternion look = drivingVehicle.FrontRotation * Quaternion.Euler(cockpitPitch, cockpitYaw, roll);
        // Leaning over to the left mirror: only looking up and to the left (the mirror stands
        // high), not every glance left - pitch is + down, the resting view is 8° down.
        float leanTarget = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-10f, -25f, cockpitYaw))
                           * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(2f, -6f, cockpitPitch));
        mirrorLeanAmount = Mathf.MoveTowards(mirrorLeanAmount, leanTarget, 3f * Time.deltaTime);
        Vector3 lean = drivingVehicle.FrontRotation * (mirrorLean * mirrorLeanAmount);
        cameraRigRoot.transform.SetPositionAndRotation(drivingVehicle.DriverEyePosition + lean + look * shake, look);
    }

    // The driving camera: the cockpit (at the driver's eyes, own body hidden) or the chase
    // view - the player's own FPS/TPS offsets are tuned for walking and would sit the camera
    // almost inside the hull, so it gets its own locked, pulled-back offset (restored on exit).
    private void ApplyDriveCamera()
    {
        if (drivingVehicle == null)
            return;
        ApplyFieldOfView();
        if (cockpitView)
        {
            cockpitYaw = 0f;
            cockpitPitch = 8f;
            if (cameraTransform != null)
                cameraTransform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
        }
        else
        {
            yaw = drivingVehicle.FrontRotation.eulerAngles.y;
            pitch = 15f;
            if (cameraRigRoot != null)
            {
                cameraRigRoot.transform.localPosition = cameraRigRestLocal;
                cameraRigRoot.transform.rotation = Quaternion.Euler(pitch, yaw, 0f);
            }
            if (cameraTransform != null)
                cameraTransform.SetLocalPositionAndRotation(vehicleCameraLocalPosition * CameraDistance * ChaseScale, Quaternion.Euler(vehicleCameraLocalEuler));
        }
        if (visualBodyRenderers != null)
        {
            foreach (Renderer renderer in visualBodyRenderers)
            {
                if (renderer != null)
                    renderer.enabled = !cockpitView;
            }
        }
    }

    // The figure's pose on every peer: sitting at the wheel (not standing on the seat, legs
    // swinging as the bus moves - the player's own transform stays on the seat point for the
    // camera, so only the figure goes down), and carrying (a drink, the supply box or a bag).
    private void UpdateFigurePose()
    {
        Vehicle driven = null;
        foreach (Vehicle vehicle in Vehicle.All)
        {
            if (vehicle != null && vehicle.IsSpawned && vehicle.IsOccupied && vehicle.DriverClientId == OwnerClientId)
                driven = vehicle;
        }
        bool driving = driven != null;
        bool seated = driving || netSeated.Value;

        if (visualBody != null)
        {
            // Down into a car's bucket seat a little more: sat up on its cushion the head was
            // through the roof.
            float sink = driving && driven.IsCar ? 0.15f : 0f;
            visualBody.localPosition = seated ? Vector3.down * (SeatedHipHeight + sink) : Vector3.zero;
            // Facing the windscreen: the seat point faces the bus's side, its front is local -X.
            visualBody.localRotation = driving
                ? Quaternion.Inverse(transform.rotation) * Quaternion.LookRotation(-driven.transform.right, driven.transform.up)
                : Quaternion.identity;
        }
        if (limbAnimator != null)
            limbAnimator.SetSeated(seated);
        if (humanAnimator != null)
        {
            humanAnimator.SetSeated(seated);
            humanAnimator.SetCarrying(HeldDrink != DrinkType.None || heldPickup != null);
        }
    }

    private void UpdateCupVisual()
    {
        if (cupLiquid == null || !IsOwner)
            return;
        DrinkVisual.SetFill(cupLiquid, drinkFill);
    }

    public void NotifyHoldingPickup(PickupInteractable pickup)
    {
        heldPickup = pickup;
        heldBaggage = pickup != null ? pickup.GetComponent<BaggagePickup>() : null;
        baggageRotationSteps = 0;
        BaggageCompartment.SetGuidesVisible(heldBaggage != null);
    }

    public void NotifyReleasedPickup(PickupInteractable pickup)
    {
        if (heldPickup != pickup)
            return;

        heldPickup = null;
        heldBaggage = null;
        ClearAimedCompartment();
        BaggageCompartment.SetGuidesVisible(false);
    }

    // The mouse wheel (or PageUp/PageDown) spins the held bag 90 degrees at a time around the
    // vertical axis while it's in hand, so a long item can be turned to fit a narrower gap
    // before placing. (At the wheel the mouse wheel is the retarder - Vehicle.)
    private void OnRotateBaggageCW(InputAction.CallbackContext context) => RotateHeldBaggage(1);

    private void UpdateBaggageScroll()
    {
        Mouse mouse = Mouse.current;
        if (mouse == null || heldBaggage == null || ZoomHeld)
            return;
        float scroll = mouse.scroll.ReadValue().y;
        if (Mathf.Abs(scroll) > 0.1f)
            RotateHeldBaggage(scroll > 0f ? 1 : -1);
    }

    private void OnRotateBaggageCCW(InputAction.CallbackContext context) => RotateHeldBaggage(-1);

    private void RotateHeldBaggage(int steps)
    {
        if (UiFocus.GameInputBlocked)
            return;
        if (heldPickup == null || heldBaggage == null)
            return;

        baggageRotationSteps = ((baggageRotationSteps + steps) % 4 + 4) % 4;
        heldPickup.transform.localRotation = HeldBaggageRotation;
    }

    private Quaternion HeldBaggageRotation => Quaternion.Euler(0f, baggageRotationSteps * 90f, 0f);

    // The footprint used for grid fit checks and placement - swapped on odd rotation steps
    // since a 90-degree turn exchanges the item's x/y grid extents.
    private Vector3Int HeldBaggageFootprint
    {
        get
        {
            Vector3Int size = heldBaggage.Data.gridSize;
            return baggageRotationSteps % 2 == 0 ? size : new Vector3Int(size.y, size.x, size.z);
        }
    }

    private void OnDropStarted(InputAction.CallbackContext context)
    {
        if (UiFocus.GameInputBlocked)
            return; // a menu or a text field has the keys and mouse
        if (heldPickup == null && HeldDrink == DrinkType.TrashBag && bagCount.Value > 0)
        {
            TripHud.Toast("Çöp poşeti yere bırakılmaz - tezgâhtaki çöp kapağına boşalt.");
            return;
        }
        if (heldPickup == null && HeldDrink == DrinkType.Tray)
        {
            TripHud.Toast("Tepsi bırakılmaz - ürünleri tezgâha diz ya da depoyu açıp kutularına geri koy.");
            return;
        }
        if (heldPickup == null && HeldDrink != DrinkType.None)
        {
            DiscardDrinkServerRpc();
            return;
        }

        if (heldPickup == null || throwCommitted)
            return;

        dropButtonHeld = true;
        chargeTime = 0f;
    }

    private void OnDropCanceled(InputAction.CallbackContext context)
    {
        dropButtonHeld = false;

        if (heldPickup == null)
            return;

        if (throwCommitted)
        {
            // Releasing during the post-max "last chance" cooldown ends it early
            // and throws right away, instead of waiting out the full window.
            throwCommitted = false;
            committedCooldownRemaining = 0f;
            ExecuteThrow(maxThrowForce);
            return;
        }

        ResolveChargeRelease();
    }

    private void ResolveChargeRelease()
    {
        float releasedChargeTime = chargeTime;
        chargeTime = 0f;
        HideChargeBar();

        if (releasedChargeTime < tapDropThreshold)
        {
            DropHeldObject();
            return;
        }

        float powerFraction = Mathf.Clamp01(releasedChargeTime / maxChargeTime);
        ExecuteThrow(Mathf.Lerp(minThrowForce, maxThrowForce, powerFraction));
    }

    private void UpdateThrowCharge(float deltaTime)
    {
        if (heldPickup == null)
        {
            dropButtonHeld = false;
            throwCommitted = false;
            chargeTime = 0f;
            HideChargeBar();
            return;
        }

        if (throwCommitted)
        {
            committedCooldownRemaining -= deltaTime;
            UpdateChargeBarVisual(1f, 1f);
            if (committedCooldownRemaining <= 0f)
            {
                throwCommitted = false;
                ExecuteThrow(maxThrowForce);
            }
            return;
        }

        if (!dropButtonHeld)
        {
            HideChargeBar();
            return;
        }

        chargeTime += deltaTime;
        if (chargeTime >= maxChargeTime)
        {
            chargeTime = maxChargeTime;
            dropButtonHeld = false;
            throwCommitted = true;
            committedCooldownRemaining = maxThrowCooldown;
            UpdateChargeBarVisual(1f, 1f);
            return;
        }

        float fillFraction = Mathf.Clamp01(chargeTime / chargeFillDuration);
        float redPhase = chargeFillDuration >= maxChargeTime
            ? 0f
            : Mathf.Clamp01((chargeTime - chargeFillDuration) / (maxChargeTime - chargeFillDuration));
        UpdateChargeBarVisual(fillFraction, redPhase);
    }

    private void UpdateChargeBarVisual(float fillAmount, float redPhase)
    {
        if (throwChargeBarRoot != null && !throwChargeBarRoot.activeSelf)
            throwChargeBarRoot.SetActive(true);

        if (throwChargeBarFill != null)
        {
            throwChargeBarFill.fillAmount = fillAmount;
            throwChargeBarFill.color = Color.Lerp(Color.green, Color.red, redPhase);
        }

        if (throwChargeBarRect != null)
        {
            Vector2 shakeOffset = redPhase > 0f
                ? Random.insideUnitCircle * maxChargeBarShake * redPhase
                : Vector2.zero;
            throwChargeBarRect.anchoredPosition = chargeBarRestPosition + shakeOffset;
        }
    }

    private void HideChargeBar()
    {
        if (throwChargeBarRoot != null)
            throwChargeBarRoot.SetActive(false);
        if (throwChargeBarRect != null)
            throwChargeBarRect.anchoredPosition = chargeBarRestPosition;
    }

    // Only asks PickupInteractable to release - it runs the actual physics server-side
    // (via a ServerRpc) so every client sees the identical drop/throw trajectory
    // instead of each one simulating its own local guess.
    private void DropHeldObject()
    {
        if (heldPickup == null)
            return;

        Vector3 dropDirection = cameraTransform != null ? cameraTransform.forward : transform.forward;
        heldPickup.RequestRelease(dropDirection * 1.5f);
    }

    // The bus this player rides, if any: the one they stand in, drive, or sit in.
    private Vehicle RideVehicle()
    {
        if (drivingVehicle != null)
            return drivingVehicle;
        if (seatedOn != null)
            return seatedOn.GetComponentInParent<Vehicle>();
        return currentInterior != null ? currentInterior.GetComponent<Vehicle>() : null;
    }

    // Owner: the look against the body - at the wheel the cockpit view's; on foot the camera's
    // (the locked third-person view looks where the body faces).
    private void SyncHeadLook()
    {
        Vector2 look = Vector2.zero;
        if (drivingVehicle != null)
            look = new Vector2(cockpitYaw, cockpitPitch);
        else if (cameraMode != CameraMode.LockedTps || currentInterior != null)
            look = new Vector2(Mathf.DeltaAngle(transform.eulerAngles.y, yaw + BusYaw), pitch);
        look = new Vector2(Mathf.Clamp(look.x, -75f, 75f), Mathf.Clamp(look.y, -50f, 50f));
        if ((netHeadLook.Value - look).sqrMagnitude > 4f)
            netHeadLook.Value = look;
    }

    private void SyncRide()
    {
        if (!IsSpawned)
            return;
        if (IsOwner)
        {
            SyncHeadLook();
            Vehicle bus = RideVehicle();
            bool riding = bus != null && bus.IsSpawned;
            if (netRiding.Value != riding)
                netRiding.Value = riding;
            if (!riding)
                return;
            if (!netRideBus.Value.TryGet(out Vehicle current) || current != bus)
                netRideBus.Value = new NetworkBehaviourReference(bus);
            Vector3 local = bus.transform.InverseTransformPoint(transform.position);
            if ((netRideLocal.Value - local).sqrMagnitude > 0.0001f)
                netRideLocal.Value = local;
            float yawInBus = Mathf.DeltaAngle(bus.transform.eulerAngles.y, transform.eulerAngles.y);
            if (Mathf.Abs(Mathf.DeltaAngle(netRideYaw.Value, yawInBus)) > 0.5f)
                netRideYaw.Value = yawInBus;
            return;
        }

        // Another player: placed in the bus as this peer shows it, eased toward the latest
        // place in the bus's own space (so the easing never lags behind the moving bus).
        if (!netRiding.Value || !netRideBus.Value.TryGet(out Vehicle ride) || ride == null)
        {
            shownRiding = false;
            return;
        }
        float ease = 1f - Mathf.Exp(-15f * Time.deltaTime);
        if (!shownRiding)
        {
            shownRiding = true;
            shownRideLocal = netRideLocal.Value;
            shownRideYaw = netRideYaw.Value;
        }
        else
        {
            shownRideLocal = Vector3.Lerp(shownRideLocal, netRideLocal.Value, ease);
            shownRideYaw = Mathf.LerpAngle(shownRideYaw, netRideYaw.Value, ease);
        }
        Transform rideRoot = ride.transform;
        transform.SetPositionAndRotation(rideRoot.TransformPoint(shownRideLocal), Quaternion.Euler(0f, rideRoot.eulerAngles.y + shownRideYaw, 0f));
    }

    // Server: a hard hit sends this person down on every peer - 'push' the hit's velocity
    // change, at 'point'. Not while driving.
    public void ServerKnockDown(Vector3 push, Vector3 point)
    {
        if (!IsServer || drivingVehicle != null || KnockedDown || netSeated.Value)
            return;
        KnockDownRpc(push, WorldOrigin.ToRoute(point));
    }

    [Rpc(SendTo.Everyone)]
    private void KnockDownRpc(Vector3 push, Vector3 inRoute)
    {
        Vector3 point = WorldOrigin.ToWorld(inRoute);
        if (ragdoll == null || drivingVehicle != null)
            return;
        Vector3 moving = IsOwner ? controller.velocity : Vector3.zero;
        // In a moving bus the body goes down at the bus's speed (the controller's velocity is
        // only the walking, and other peers have none) - else it flew to the back of the bus.
        Vehicle ride = IsOwner ? RideVehicle() : null;
        if (ride == null && netRiding.Value)
            netRideBus.Value.TryGet(out ride);
        if (ride != null)
            moving += (ride.FrontRotation * Vector3.forward) * ride.ForwardSpeed;
        knockedDownUntil = Time.time + knockedDownSeconds;
        if (visualBodyRenderers != null)
        {
            foreach (Renderer renderer in visualBodyRenderers)
            {
                if (renderer != null)
                    renderer.enabled = true; // the owner watches their own fall
            }
        }
        ragdoll.Fall(moving, push, point, controller);
        if (IsOwner && heldPickup != null)
            heldPickup.RequestRelease(push * 0.3f); // whatever was in the hands goes flying
    }

    // The owner's camera while down: up and behind the body, looking at it.
    private void FollowFallenBody()
    {
        if (!IsOwner || cameraRigRoot == null || ragdoll.Hips == null)
            return;
        Vector3 hips = ragdoll.Hips.position;
        Vector3 back = Quaternion.Euler(0f, yaw, 0f) * Vector3.back;
        Vector3 eye = hips + back * 2.6f + Vector3.up * 1.8f;
        cameraRigRoot.transform.SetPositionAndRotation(eye, Quaternion.LookRotation(hips - eye));
        if (cameraTransform != null)
            cameraTransform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
    }

    // Up again where the body lies (the owner moves the capsule there; the others follow it).
    private void GetUp()
    {
        Vector3 lying = ragdoll.Hips != null ? ragdoll.Hips.position : transform.position;
        ragdoll.Recover();
        if (!IsOwner)
            return;
        Vector3 standAt = new Vector3(lying.x, transform.position.y, lying.z);
        if (Physics.Raycast(lying + Vector3.up * 0.5f, Vector3.down, out RaycastHit ground, 3f, ~0, QueryTriggerInteraction.Ignore)
            && ground.collider != controller)
            standAt.y = ground.point.y;
        bool wasEnabled = controller.enabled;
        controller.enabled = false;
        transform.position = standAt;
        verticalVelocity = Vector3.zero;
        controller.enabled = wasEnabled;
        if (cameraRigRoot != null)
            cameraRigRoot.transform.localPosition = cameraRigRestLocal;
        ApplyCameraMode();
    }

    private void ExecuteThrow(float force)
    {
        if (heldPickup == null)
            return;

        Vector3 throwDirection = cameraTransform != null ? cameraTransform.forward : transform.forward;
        heldPickup.RequestRelease(throwDirection * force);
    }

    // Fallen off the world (the stop it stood at was taken down as the bus left, a gap in the
    // ground): far below the bus, or falling for seconds - put back beside the bus.
    private float fallingFor;
    private void CatchFall()
    {
        if (transform.parent != null || controller == null || !controller.enabled || controller.isGrounded)
        {
            fallingFor = 0f;
            return;
        }
        fallingFor += Time.deltaTime;
        Vehicle bus = Vehicle.ServiceBus;
        bool farBelow = bus != null && transform.position.y < bus.transform.position.y - 25f;
        if (!farBelow && fallingFor < 6f)
            return;
        fallingFor = 0f;
        ResetPosition();
        TripHud.Toast("Düştün - otobüsün yanına geri alındın.", WorldIcons.Kind.Info);
    }

    public void ResetPosition()
    {
        if (!IsOwner)
            return;

        // Beside the bus's front door (on the road it stands on), or the world's origin without one.
        Vector3 resetPosition = new Vector3(0f, 2f, 0f);
        BusInterior interior = Vehicle.OnServiceBus<BusInterior>();
        if (interior != null)
            resetPosition = interior.FrontDoorWorld + interior.DoorSideWorld * 1.5f + Vector3.up * 0.6f;

        LeaveBusInterior();

        controller.enabled = false;
        if (networkTransform != null)
            networkTransform.Teleport(resetPosition, transform.rotation, transform.localScale);
        else
            transform.position = resetPosition;
        verticalVelocity = Vector3.zero;
        controller.enabled = true;
    }

    // Parks the player in the driver seat and hands driving input to the Vehicle, which
    // binds its own copy of Move/Interact - Interact is disabled here so E doesn't fire
    // both this component's OnInteract and the Vehicle's own exit handler on the same
    // press. Look stays enabled (and Update() keeps applying free-look every frame while
    // driving) so the driver can still look around with the mouse.
    //
    // Parents to the vehicle's own root transform, not the seat child directly - Netcode's
    // NetworkObject.OnTransformParentChanged requires the *immediate* parent to carry a
    // NetworkObject component (it does not search up the hierarchy for one), and the seat
    // is a plain child Transform without its own NetworkObject.
    // The conductor's seat (CrewSeat, once the server has given it to this player): sat in,
    // riding with the bus, facing the road, the camera at a seated eye's height.
    public void SitDown(CrewSeat seat)
    {
        if (!IsOwner || seat == null || seatedOn != null || drivingVehicle != null || KnockedDown)
        {
            seat?.Release();
            return;
        }
        if (heldPickup != null)
            heldPickup.RequestRelease(Vector3.zero);
        seatedOn = seat;
        seatedSince = Time.time;
        verticalVelocity = Vector3.zero;
        moveInput = Vector2.zero;
        controller.enabled = false;
        Transform point = seat.SeatPoint;
        Vehicle bus = seat.GetComponentInParent<Vehicle>();
        currentInterior = null;
        transform.SetParent(bus != null ? bus.transform : point.parent, true);
        transform.SetPositionAndRotation(point.position, Quaternion.LookRotation(Vector3.ProjectOnPlane(point.forward, point.up), point.up));
        yaw = transform.eulerAngles.y;
        pitch = 5f;
        if (cameraRigRoot != null)
            cameraRigRoot.transform.localPosition = new Vector3(cameraRigRestLocal.x, SeatedEyeHeight, cameraRigRestLocal.z);
        if (cameraTransform != null)
            cameraTransform.SetLocalPositionAndRotation(fpsCameraLocalPosition, Quaternion.identity);
        inputActions.Player.Interact.Disable();
        if (interactionPromptRoot != null)
            interactionPromptRoot.SetActive(false);
        netSeated.Value = true;
        TripHud.Toast("Muavin koltuğu - kalkmak için E");
    }

    public void StandUp()
    {
        if (!IsOwner || seatedOn == null)
            return;
        CrewSeat seat = seatedOn;
        seatedOn = null;
        seat.Release();
        netSeated.Value = false;
        // On whatever floor is under the stand point (the aisle, or the steps by the door).
        Vector3 stand = seat.StandPoint.position;
        if (Physics.Raycast(stand + Vector3.up * 1.5f, Vector3.down, out RaycastHit floor, 3f, ~0, QueryTriggerInteraction.Ignore))
            stand.y = floor.point.y + 0.02f;
        transform.SetPositionAndRotation(stand, Quaternion.Euler(0f, transform.eulerAngles.y, 0f));
        if (cameraRigRoot != null)
            cameraRigRoot.transform.localPosition = cameraRigRestLocal;
        controller.enabled = false;
        Invoke(nameof(EnableControllerAfterExit), 0.3f);
        inputActions.Player.Interact.Enable();
        yaw = transform.eulerAngles.y;
        UpdateBusInterior();
        ApplyCameraMode();
    }

    public void EnterVehicle(Vehicle vehicle, Transform seat)
    {
        if (!IsOwner || drivingVehicle != null || vehicle == null)
            return;

        drivingVehicle = vehicle;
        currentInterior = null; // the driver seat takes over parenting and the camera
        verticalVelocity = Vector3.zero;
        moveInput = Vector2.zero;

        controller.enabled = false;
        transform.SetParent(vehicle.transform, true);
        if (seat != null)
            transform.SetPositionAndRotation(seat.position, seat.rotation);

        inputActions.Player.Interact.Disable();

        cockpitView = cameraMode == CameraMode.Fps;
        ApplyDriveCamera();

        if (interactionPromptRoot != null)
            interactionPromptRoot.SetActive(false);
    }

    public void ExitVehicle(Vector3 exitWorldPosition, Quaternion? facing = null)
    {
        if (!IsOwner || drivingVehicle == null)
            return;

        drivingVehicle = null;
        if (cameraRigRoot != null)
            cameraRigRoot.transform.localPosition = cameraRigRestLocal;

        transform.SetParent(null, true);
        transform.position = exitWorldPosition;
        if (facing.HasValue)
            transform.rotation = Quaternion.Euler(0f, facing.Value.eulerAngles.y, 0f);
        // The capsule comes on a moment later, once the player rides with the bus: switched on
        // the same instant, it caught on the moving bus and jolted it like a slammed brake.
        controller.enabled = false;
        Invoke(nameof(EnableControllerAfterExit), 0.3f);

        inputActions.Player.Enable();

        // Resync free-look yaw/pitch to the player's actual facing (same reasoning as
        // OnChangeCameraView's LockedTps->free-look transition) before restoring whichever
        // camera mode was active before driving, so there's no snap on the first frame out.
        yaw = transform.eulerAngles.y;
        pitch = 15f;
        // Standing in the cab: riding with the bus from this very frame, not a frame later.
        UpdateBusInterior();
        ApplyCameraMode();

        if (interactionPromptRoot != null)
            interactionPromptRoot.SetActive(false);
    }

    private void EnableControllerAfterExit()
    {
        if (drivingVehicle == null && controller != null)
        {
            verticalVelocity = Vector3.zero; // no fall built up while it was off
            controller.enabled = true;
        }
    }

    // Walking in/out through a door: parent to the bus while the feet are inside its cabin,
    // so a moving bus carries the player instead of driving out from under them. The parent
    // is local only (the player's NetworkObject doesn't sync parenting; NetworkTransform
    // sends world positions), so this needs no server round trip.
    private void UpdateBusInterior()
    {
        BusInterior containing = BusInterior.FindContaining(transform.position + Vector3.up * 0.1f);
        if (containing == currentInterior)
            return;

        LeaveBusInterior();
        if (containing == null)
            return;

        currentInterior = containing;
        transform.SetParent(containing.transform, true);
        yaw -= BusYaw; // relative to the bus from here on
        ApplyCameraMode();
    }

    private void LeaveBusInterior()
    {
        if (currentInterior == null)
            return;

        yaw += BusYaw;
        currentInterior = null;
        transform.SetParent(null, true);
        transform.rotation = Quaternion.Euler(0f, transform.eulerAngles.y, 0f);
        ApplyCameraMode();
    }

    private float BusYaw => currentInterior != null ? currentInterior.transform.eulerAngles.y : 0f;

    // Used by full-screen UI (TicketMenu) that wants the mouse to only drive the on-screen
    // panel instead of also spinning the player's camera underneath it - lighter than
    // EnterVehicle/ExitVehicle's full state swap since nothing about the player's position
    // or camera mode needs to change, just movement/look input needs to stop for a moment.
    public void SetUiFocusLocked(bool locked)
    {
        if (!IsOwner || uiFocusLocked == locked)
            return;

        uiFocusLocked = locked;
        moveInput = Vector2.zero;

        if (locked)
            inputActions.Player.Disable();
        else
            inputActions.Player.Enable();
    }

    private void OnMove(InputAction.CallbackContext context)
    {
        moveInput = context.ReadValue<Vector2>();
    }

    private void OnLook(InputAction.CallbackContext context)
    {
        lookInput = context.ReadValue<Vector2>();
    }

    private void OnChangeCameraView(InputAction.CallbackContext context)
    {
        if (UiFocus.GameInputBlocked)
            return; // a menu or a text field has the keys and mouse
        if (drivingVehicle != null)
        {
            cockpitView = !cockpitView;
            ApplyDriveCamera();
            return;
        }

        CameraMode previousMode = cameraMode;
        cameraMode = cameraMode switch
        {
            CameraMode.Fps => CameraMode.Tps,
            CameraMode.Tps => CameraMode.LockedTps,
            _ => CameraMode.Fps,
        };

        if (previousMode == CameraMode.LockedTps && currentInterior == null)
        {
            // The rig's rotation just followed the player automatically while locked,
            // so the free-look yaw/pitch are stale - resync them to avoid a camera snap.
            yaw = transform.eulerAngles.y;
            pitch = 15f;
        }

        ApplyCameraMode();
    }

    // Where the hands hold things: in front of the eyes in first person; in third person at the
    // body's chest - else a bag in hand hung in front of the camera, metres behind the man, on
    // every peer (the held bag's place comes from its holder).
    private static readonly Vector3 BodyHoldLocal = new Vector3(0f, 1.05f, 0.5f);
    private Transform holdPointCameraParent;
    private Vector3 holdPointCameraLocal;
    private Quaternion holdPointCameraRotation;

    private void PlaceHoldPoint(bool firstPerson)
    {
        if (holdPoint == null)
            return;
        if (holdPointCameraParent == null)
        {
            holdPointCameraParent = holdPoint.parent;
            holdPointCameraLocal = holdPoint.localPosition;
            holdPointCameraRotation = holdPoint.localRotation;
        }
        if (firstPerson)
        {
            if (holdPoint.parent != holdPointCameraParent)
                holdPoint.SetParent(holdPointCameraParent, false);
            holdPoint.SetLocalPositionAndRotation(holdPointCameraLocal, holdPointCameraRotation);
        }
        else
        {
            if (holdPoint.parent != transform)
                holdPoint.SetParent(transform, false);
            holdPoint.SetLocalPositionAndRotation(BodyHoldLocal, Quaternion.identity);
        }
    }

    private void ApplyCameraMode()
    {
        ApplyFieldOfView();
        // Always first person inside the bus: a third-person camera would sit outside the
        // hull, and its aim ray would hit the hull (the "drive" prompt) instead of passengers.
        CameraMode effectiveMode = currentInterior != null ? CameraMode.Fps : cameraMode;
        if (IsOwner)
            PlaceHoldPoint(effectiveMode == CameraMode.Fps || drivingVehicle != null);

        if (cameraTransform != null)
        {
            switch (effectiveMode)
            {
                case CameraMode.Fps:
                    cameraTransform.localPosition = fpsCameraLocalPosition;
                    cameraTransform.localRotation = Quaternion.identity;
                    break;
                case CameraMode.Tps:
                    cameraTransform.localPosition = tpsCameraLocalPosition * CameraDistance;
                    cameraTransform.localRotation = Quaternion.identity;
                    break;
                case CameraMode.LockedTps:
                    cameraTransform.localPosition = lockedTpsCameraLocalPosition * CameraDistance;
                    cameraTransform.localRotation = Quaternion.Euler(lockedTpsCameraLocalEuler);
                    break;
            }
        }

        if (effectiveMode == CameraMode.LockedTps && cameraRigRoot != null)
            cameraRigRoot.transform.localRotation = Quaternion.identity;

        if (visualBodyRenderers != null)
        {
            bool visible = effectiveMode != CameraMode.Fps;
            foreach (Renderer renderer in visualBodyRenderers)
            {
                if (renderer != null)
                    renderer.enabled = visible;
            }
        }
    }

    private void Update()
    {
        if (!IsOwner)
            return;
        CatchFall();

        // A full-screen UI (TicketMenu) wants exclusive use of the mouse - freeze
        // completely rather than falling through to the movement/look code below, which
        // would otherwise keep reading whatever moveInput/lookInput was captured right
        // before the input map got disabled.
        // The settings / developer panels and the main menu hold the mouse too.
        if (uiFocusLocked || UiFocus.GameInputBlocked || KnockedDown)
        {
            moveInput = Vector2.zero;
            lookInput = Vector2.zero;
            jumpQueued = false;
            return;
        }

        if (seatedOn != null)
        {
            // Seated: looking around, no walking; E (a moment after sitting) gets up.
            yaw += lookInput.x * mouseSensitivity;
            pitch = Mathf.Clamp(pitch - lookInput.y * mouseSensitivity, minPitch, maxPitch);
            if (cameraRigRoot != null)
                cameraRigRoot.transform.rotation = Quaternion.Euler(pitch, yaw, 0f);
            Keyboard keyboard = Keyboard.current;
            if (keyboard != null && keyboard.eKey.wasPressedThisFrame && Time.time - seatedSince > 0.3f)
                StandUp();
            return;
        }

        // Movement/CharacterController is disabled while driving (the controller itself is
        // disabled while parked in the driver seat - calling Move on it would throw), but
        // the driver can still look around freely, same free-look math as Fps/Tps just
        // applied on top of the vehicle's fixed base camera position instead of walking.
        if (drivingVehicle != null)
        {
            jumpQueued = false; // no jump on getting out
            if (cockpitView)
            {
                // Placed with the bus in LateUpdate.
                // (Not while the mouse is moving the gear lever.)
                if (dashDragged == null)
                {
                    cockpitYaw = Mathf.Clamp(cockpitYaw + lookInput.x * mouseSensitivity, -cockpitMaxYaw, cockpitMaxYaw);
                    cockpitPitch = Mathf.Clamp(cockpitPitch - lookInput.y * mouseSensitivity, cockpitPitchRange.x, cockpitPitchRange.y);
                }
                UpdateDashSwitches();
                return;
            }
            ClearDashAim();
            yaw += lookInput.x * mouseSensitivity;
            pitch = Mathf.Clamp(pitch - lookInput.y * mouseSensitivity, minPitch, maxPitch);

            if (cameraRigRoot != null)
                cameraRigRoot.transform.rotation = Quaternion.Euler(pitch, yaw, 0f);
            return;
        }

        ClearDashAim();
        UpdateBusInterior();

        // Always first person inside the bus (see ApplyCameraMode).
        bool firstPerson = cameraMode == CameraMode.Fps || currentInterior != null;
        bool freeLook = firstPerson || cameraMode == CameraMode.Tps;
        if (freeLook)
        {
            yaw += lookInput.x * mouseSensitivity;
            pitch = Mathf.Clamp(pitch - lookInput.y * mouseSensitivity, minPitch, maxPitch);

            if (cameraRigRoot != null)
                cameraRigRoot.transform.rotation = Quaternion.Euler(pitch, yaw + BusYaw, 0f);
        }

        bool isGrounded = controller.isGrounded;
        if (isGrounded && verticalVelocity.y < 0f)
            verticalVelocity.y = -2f;

        Vector3 inputDirection = new Vector3(moveInput.x, 0f, moveInput.y);
        inputDirection = Vector3.ClampMagnitude(inputDirection, 1f);

        Vector3 moveDirection = Vector3.zero;
        if (inputDirection.sqrMagnitude > 0.0001f)
        {
            Vector3 forward = cameraTransform != null ? cameraTransform.forward : Vector3.forward;
            Vector3 right = cameraTransform != null ? cameraTransform.right : Vector3.right;
            forward.y = 0f;
            right.y = 0f;
            forward.Normalize();
            right.Normalize();

            moveDirection = forward * inputDirection.z + right * inputDirection.x;
        }

        if (firstPerson)
        {
            transform.rotation = Quaternion.Euler(0f, yaw + BusYaw, 0f);
        }
        else if (moveDirection.sqrMagnitude > 0.0001f)
        {
            Quaternion targetRotation = Quaternion.LookRotation(moveDirection);
            transform.rotation = Quaternion.Slerp(transform.rotation, targetRotation, rotationSpeed * Time.deltaTime);
        }

        // In a bus, push its colliders (and this capsule, carried along as its child) to where
        // they're drawn this frame: moved by NetworkTransform (driven from another machine) or
        // by its own interpolated physics (driven here, or rolling with nobody at the wheel).
        // Otherwise the capsule moves from where it was a frame ago and the bus drives out from
        // under the player.
        if (currentInterior != null)
            Physics.SyncTransforms();

        float currentSpeed = isCrouching ? crouchSpeed : (sprintHeld ? sprintSpeed : moveSpeed);
        if (Skills.Has(Skills.QuickFeet))
            currentSpeed *= 1.15f;
        float now = Time.time;
        if (isGrounded && !wasGrounded)
            landedAt = now;
        wasGrounded = isGrounded;
        bool hopping = !isGrounded || now - landedAt < HopWindow;
        float planarSpeed = planarVelocity.magnitude;
        Vector3 wanted = moveDirection * currentSpeed;
        if (hopping && planarSpeed > currentSpeed)
        {
            // Faster than running from hopping: in the air (and the instant of landing) the keys
            // turn the momentum, they don't brake it.
            if (!isGrounded && moveDirection.sqrMagnitude > 0.0001f)
                planarVelocity = Vector3.RotateTowards(planarVelocity, moveDirection * planarSpeed, AirTurnRate * Time.deltaTime, 0f);
        }
        else
        {
            float rate = wanted.sqrMagnitude >= planarVelocity.sqrMagnitude && Vector3.Dot(wanted, planarVelocity) >= 0f
                ? groundAcceleration : groundDeceleration;
            if (!isGrounded)
                rate *= airControl;
            planarVelocity = Vector3.MoveTowards(planarVelocity, wanted, rate * Time.deltaTime);
        }
        if (!controller.enabled)
            planarVelocity = Vector3.zero;
        if (controller.enabled) // off for a moment after leaving the seat
            controller.Move(planarVelocity * Time.deltaTime);

        bool jumped = false;
        bool jumpHeld = !UiFocus.GameInputBlocked && inputActions != null && inputActions.Player.Jump.IsPressed();
        bool wantsJump = jumpQueued || now - jumpPressedAt < JumpBuffer || (jumpHeld && now - landedAt < HopWindow);
        if (wantsJump && isGrounded && !isCrouching)
        {
            // A hop: off again right as it landed - the speed kept, and a little more.
            if (now - landedAt < HopWindow && planarVelocity.sqrMagnitude > 1f)
            {
                float hopSpeed = Mathf.Min(planarVelocity.magnitude * HopBoost, sprintSpeed * HopCap);
                planarVelocity = planarVelocity.normalized * Mathf.Max(planarVelocity.magnitude, hopSpeed);
            }
            verticalVelocity.y = Mathf.Sqrt(jumpHeight * -2f * gravity);
            jumped = true;
            jumpPressedAt = -10f;
        }
        jumpQueued = false;

        verticalVelocity.y += gravity * Time.deltaTime;
        if (controller.enabled)
        {
            Vector3 beforeFall = transform.position;
            controller.Move(verticalVelocity * Time.deltaTime);
            // Standing still on a step's edge (the front stairs), the push down to the ground slid
            // the round bottom of the capsule off the edge a little every frame - a forward judder.
            // Not walking, that sideways slip is taken back; a real fall off a ledge isn't (big).
            if (isGrounded && !jumped && moveDirection.sqrMagnitude < 0.0001f && planarVelocity.sqrMagnitude < 0.01f)
            {
                Vector3 slip = transform.position - beforeFall;
                slip.y = 0f;
                if (slip.sqrMagnitude > 0f && slip.sqrMagnitude < 0.0025f)
                    controller.Move(-slip);
            }
        }
        UpdateDrinkSpill(Time.deltaTime, jumped);
        UpdateHeadBob(firstPerson, isGrounded && controller.enabled && planarVelocity.sqrMagnitude > 0.25f, planarVelocity.magnitude);

        UpdateInteractionTarget();
        UpdateThrowCharge(Time.deltaTime);
        UpdateBaggageScroll();
        UpdateBaggagePlacementPreview();
    }

    // The switch on the dash under the view (DashPanel): outlined, named in the prompt; a left
    // click works it, the mouse wheel turns a knob (and not the retarder meanwhile).
    private DashPanel dashPanel;
    private DashPanel.Switch dashAimed;
    private Vehicle dashVehicle;
    // The gear lever held with the left button: the view holds still and the mouse moves it, a
    // notch per DashNotchPixels forward (toward R) or back (toward D). The drag so far (+
    // forward), and the way it was last refused (not tried again until it eases off).
    private DashPanel.Switch dashDragged;
    private float dashDrag;
    private int dashRefused;
    private const float DashNotchPixels = 70f;

    private void UpdateDashSwitches()
    {
        DashPanel panel = dashVehicle == drivingVehicle && dashPanel != null ? dashPanel : drivingVehicle.GetComponent<DashPanel>();
        if (dashPanel != null && dashPanel != panel)
            dashPanel.Highlight(null);
        dashPanel = panel;
        dashVehicle = drivingVehicle;
        Mouse mouse = Mouse.current;
        if (dashDragged != null && (panel == null || mouse == null || !mouse.leftButton.isPressed))
            EndDashDrag();
        if (dashDragged != null)
        {
            DragGearLever(panel, mouse);
            return;
        }
        dashAimed = panel != null && cameraTransform != null ? panel.Aim(cameraTransform.position, cameraTransform.forward) : null;
        panel?.Highlight(dashAimed);
        drivingVehicle.DashScrollCaptured = dashAimed != null && dashAimed.Kind == DashPanel.Kind.Knob;

        if (dashAimed != null && mouse != null)
        {
            if (mouse.leftButton.wasPressedThisFrame && dashAimed.Kind == DashPanel.Kind.Shifter)
            {
                dashDragged = dashAimed;
                dashDrag = 0f;
                dashRefused = 0;
            }
            else if (mouse.leftButton.wasPressedThisFrame)
                panel.Press(dashAimed, 1, true);
            float scroll = mouse.scroll.ReadValue().y;
            if (dashAimed.Kind == DashPanel.Kind.Knob && Mathf.Abs(scroll) > 0.1f && !ZoomHeld)
                panel.Press(dashAimed, scroll > 0f ? 1 : -1, false);
        }

        bool show = dashAimed != null;
        if (interactionPromptRoot != null && interactionPromptRoot.activeSelf != show)
            interactionPromptRoot.SetActive(show);
        if (show && interactionPromptText != null)
            interactionPromptText.text = AimHud.Style(panel.PromptFor(dashAimed));
    }

    private void DragGearLever(DashPanel panel, Mouse mouse)
    {
        dashAimed = dashDragged;
        panel.Highlight(dashAimed);
        dashDrag += mouse.delta.ReadValue().y;
        int step = dashDrag >= DashNotchPixels ? -1 : dashDrag <= -DashNotchPixels ? 1 : 0;
        if (step != 0)
        {
            if (step != dashRefused && panel.Shift(dashDragged, step))
            {
                dashDrag += step * DashNotchPixels;
                dashRefused = 0;
            }
            else
            {
                dashRefused = step;
                dashDrag = Mathf.Clamp(dashDrag, -DashNotchPixels, DashNotchPixels);
            }
        }
        if (Mathf.Abs(dashDrag) < DashNotchPixels * 0.5f)
            dashRefused = 0;
        panel.Lean(dashDragged, -dashDrag / DashNotchPixels);
        if (interactionPromptRoot != null && !interactionPromptRoot.activeSelf)
            interactionPromptRoot.SetActive(true);
        if (interactionPromptText != null)
            interactionPromptText.text = AimHud.Style(panel.PromptFor(dashAimed));
    }

    private void EndDashDrag()
    {
        dashPanel?.Lean(dashDragged, 0f);
        dashDragged = null;
        dashDrag = 0f;
    }

    private void ClearDashAim()
    {
        if (dashDragged != null)
            EndDashDrag();
        if (dashPanel == null && dashAimed == null)
            return;
        dashPanel?.Highlight(null);
        if (dashVehicle != null)
            dashVehicle.DashScrollCaptured = false;
        if (dashAimed != null && interactionPromptRoot != null)
            interactionPromptRoot.SetActive(false);
        dashPanel = null;
        dashAimed = null;
        dashVehicle = null;
    }

    // In the cockpit, looking down or aside - where the dash's panels are - the crosshair helps aim.
    private bool LookingAtDash => drivingVehicle != null && cockpitView && (cockpitPitch > 20f || Mathf.Abs(cockpitYaw) > 30f);

    // A dip at each step (the footsteps' stride) and a slight sway from foot to foot, eased in
    // and out as walking starts and stops; gentler crouched or holding a drink.
    private void UpdateHeadBob(bool firstPerson, bool walking, float speed)
    {
        if (!firstPerson || cameraTransform == null)
            return;
        bool on = walking && HeadBob;
        bobWeight = Mathf.MoveTowards(bobWeight, on ? 1f : 0f, Time.deltaTime * (on ? 3f : 5f));
        if (on)
            bobPhase += Time.deltaTime * speed * Mathf.PI / 0.75f;
        else if (bobWeight <= 0f)
            bobPhase = 0f;
        float scale = bobWeight * (isCrouching ? 0.5f : 1f) * (HeldDrink != DrinkType.None ? 0.6f : 1f) * Mathf.Clamp(speed / 4f, 0.6f, 1.3f);
        Vector3 offset = new Vector3(Mathf.Sin(bobPhase) * 0.018f, (Mathf.Cos(2f * bobPhase) - 1f) * 0.5f * 0.035f, 0f) * scale;
        cameraTransform.localPosition = fpsCameraLocalPosition + offset;
    }

    // While holding a piece of baggage, aim resolves against BaggageCompartment colliders
    // (not the Interactable raycast above, which only cares about pickup/toggle prompts)
    // so the player can see the whole grid and exactly which cells the bag would occupy
    // before committing with Attack (left click).
    private void UpdateBaggagePlacementPreview()
    {
        if (heldBaggage == null || heldBaggage.Data == null)
        {
            ClearAimedCompartment();
            return;
        }

        BaggageCompartment hitCompartment = null;
        Vector3 hitPoint = default;
        bayClosedHint = false;

        // From outside only, like taking bags out.
        if (cameraTransform != null && !InsideBus &&
            Physics.Raycast(cameraTransform.position, cameraTransform.forward, out RaycastHit hitInfo, placementRange, ~0, QueryTriggerInteraction.Collide))
        {
            hitCompartment = hitInfo.collider.GetComponentInParent<BaggageCompartment>();
            // Only through an open bay door (opened from beside it, E).
            if (hitCompartment != null && BusHatches.Instance != null && !BusHatches.Instance.IsBayOpen(hitCompartment.Index))
            {
                hitCompartment = null;
                bayClosedHint = true;
            }
            // Looking into the bay picks the spot on its floor, so bags can go to the far side.
            if (hitCompartment != null)
                hitPoint = hitCompartment.AimPoint(new Ray(cameraTransform.position, cameraTransform.forward), hitInfo.point);
        }

        if (hitCompartment == null)
        {
            ClearAimedCompartment();
            return;
        }

        Vector3Int itemSize = HeldBaggageFootprint;
        Vector3Int column = hitCompartment.WorldToColumnOrigin(hitPoint, itemSize);
        bool valid = hitCompartment.TryGetPlacement(column, itemSize, out Vector3Int origin);

        if (!valid)
            origin = hitCompartment.ClampColumnAsOrigin(column, itemSize);

        if (aimedCompartment != null && aimedCompartment != hitCompartment)
            aimedCompartment.HidePreview();

        aimedCompartment = hitCompartment;
        aimedOrigin = origin;
        aimedPlacementValid = valid;
        aimedCompartment.ShowPreview(origin, itemSize, valid);
    }

    private void ClearAimedCompartment()
    {
        if (aimedCompartment != null)
            aimedCompartment.HidePreview();

        aimedCompartment = null;
        aimedPlacementValid = false;
    }

    private void OnPlaceBaggage(InputAction.CallbackContext context)
    {
        if (UiFocus.GameInputBlocked)
            return; // a menu or a text field has the keys and mouse
        if (heldPickup == null || heldBaggage == null || heldBaggage.Data == null)
            return;

        if (aimedCompartment == null || !aimedPlacementValid)
            return;

        // The server checks the spot is still free, takes the bag out of our hands and every
        // peer shows it in the bay (see BaggagePickup). On the host that happens inside the
        // call and clears the aim - the bay is held on to first.
        BaggageCompartment bay = aimedCompartment;
        heldBaggage.RequestStow(bay.Index, aimedOrigin, baggageRotationSteps);
        if (bay != null)
            bay.HidePreview();
    }

    // R takes a bag back out of a luggage bay into hand - separate from E (Interact), which
    // picks up bags lying around, so the two never fight over the same key.
    private void OnRetrieveBaggage(InputAction.CallbackContext context)
    {
        if (UiFocus.GameInputBlocked)
            return; // a menu or a text field has the keys and mouse
        if (heldPickup != null || HeldDrink != DrinkType.None || aimedStowedBag == null || aimedStowedBag.Bag == null)
            return;

        aimedStowedBag.Bag.RequestTakeOut();
    }

    // The stowed bag copy under the crosshair, if nothing else is nearer.
    private StowedBag FindAimedStowedBag(Vector3 origin, Vector3 direction)
    {
        if (InsideBus)
            return null; // the bays are reached from outside, through an open door
        RaycastHit[] hits = Physics.RaycastAll(origin, direction, placementRange, ~0, QueryTriggerInteraction.Collide);
        System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
        foreach (RaycastHit hit in hits)
        {
            if (hit.collider.transform.IsChildOf(transform))
                continue;
            StowedBag stowed = hit.collider.GetComponent<StowedBag>();
            if (stowed != null)
            {
                BaggageCompartment bay = stowed.GetComponentInParent<BaggageCompartment>();
                if (bay != null && BusHatches.Instance != null && !BusHatches.Instance.IsBayOpen(bay.Index))
                    return null; // behind a closed bay door
                return stowed;
            }
            if (!hit.collider.isTrigger)
                return null; // something solid in front of it
        }
        return null;
    }

    private void UpdateInteractionTarget()
    {
        // Looking into a luggage bay wins over the bus's own colliders behind it (which would
        // otherwise offer driving): a stowed bag to take out with empty hands, or the spot to
        // stow the one in hand.
        Vector3 eye = cameraTransform != null ? cameraTransform.position : transform.position;
        Vector3 look = cameraTransform != null ? cameraTransform.forward : transform.forward;
        Interactable previous = currentInteractable;
        aimedStowedBag = heldPickup == null && cameraTransform != null
            ? FindAimedStowedBag(eye, look)
            : null;
        bool stowing = heldBaggage != null && aimedCompartment != null;

        currentInteractable = aimedStowedBag == null && !stowing && cameraTransform != null
            ? FindAimedInteractable(eye, look)
            : null;
        // The aim sticks to what it was on while the view still passes close by it - in a moving
        // bus the head bob and the ride's sway flicked it between the galley's dispensers.
        if (previous != null && currentInteractable != previous && aimedStowedBag == null && !stowing && StillAimedAt(previous, eye, look))
            currentInteractable = previous;
        // Looking at the galley with something from it in hand: where it goes back is drawn.
        if (currentInteractable is RefreshmentDispenser && DrinkTypes.IsServable(HeldDrink))
            CounterShelf.Nearest(HeldDrink, transform.position)?.ShowReturnSlot();
        // With the tray: where each kind on it goes on the counter.
        if (currentInteractable is RefreshmentDispenser && HeldDrink == DrinkType.Tray)
        {
            foreach (DrinkType kind in DrinkTypes.Requestable)
            {
                if (TrayCountOf(kind) > 0)
                    CounterShelf.Nearest(kind, transform.position)?.ShowReturnSlot();
            }
        }
        bool showPrompt = !DepotPicker.Visible && !ColognePour.Visible // their own views say what to do
            && (currentInteractable != null || aimedStowedBag != null || stowing || (bayClosedHint && heldBaggage != null)
                || ((HeldDrink == DrinkType.Brush || DrinkTypes.IsWashGear(HeldDrink)) && drivingVehicle == null));
        if (interactionPromptRoot != null && interactionPromptRoot.activeSelf != showPrompt)
            interactionPromptRoot.SetActive(showPrompt);

        // Rewritten every frame: some prompts depend on changing state (a passenger's drink
        // request, what's in hand, inside/outside the bus).
        if (interactionPromptText == null)
            return;
        string prompt = null;
        if (currentInteractable != null)
            prompt = PromptFor(currentInteractable);
        else if (aimedStowedBag != null && aimedStowedBag.Bag != null)
            prompt = $"R - Bagajı çıkar ({BagLabel(aimedStowedBag.Bag)})";
        else if (bayClosedHint && heldBaggage != null && !stowing)
            prompt = "Bagaj kapağı kapalı - yanına gidip E ile aç";
        else if (HeldDrink == DrinkType.Brush)
            prompt = AimedGlass(out _, out _, out _)
                ? brushSoap.Value > 0 ? $"Sol tık basılı - ön camı sil (fırça %{brushSoap.Value}{(brushFoamy.Value ? "" : ", şampuansız")})" : "Fırça kuru - kovaya daldır (E kova)"
                : "Fırça elinde - ön camın önüne geç, sol tıkla sil   G: bırak";
        else if (HeldDrink == DrinkType.Bucket)
            prompt = TripManager.Instance != null && TripManager.Instance.WashWater >= 95
                ? "Kova dolu - kitteki yerine koy (E)   G: bırak"
                : "Kova elinde - çeşmeye götür, E ile doldur   G: bırak";
        else if (HeldDrink == DrinkType.Shampoo)
            prompt = "Şampuan elinde - yerindeki dolu kovaya E: kapağı aç, dök   G: bırak";
        else if (HeldDrink == DrinkType.Hose)
            prompt = AimedGlass(out _, out _, out _, HoseReach)
                ? "Sol tık basılı - ön camı hortumla durula   G: makaraya sar"
                : $"Hortum elinde (en fazla {TripManager.HoseLength:0} m) - sol tık basılı: su sık   G: makaraya sar";
        else if (stowing)
            prompt = aimedPlacementValid
                ? "Sol tık - Bölmeye yerleştir   Tekerlek - döndür"
                : aimedCompartment != null && !aimedCompartment.InService
                    ? "Bu otobüste bu bagaj bölmesi kullanılmıyor - öndeki bölmelere koy"
                    : "Buraya sığmıyor - başka yere bak ya da döndür (tekerlek)";
        if (prompt != null)
            interactionPromptText.text = AimHud.Style(prompt);
    }

    // For the crosshair (AimHud): something under it to use, and whether it's wanted at all
    // - walking about with a free camera, no menu up.
    public bool AimingAtSomething => drivingVehicle != null ? dashAimed != null
        : currentInteractable != null || aimedStowedBag != null || (heldBaggage != null && aimedCompartment != null);
    public bool CrosshairWanted => IsOwner && seatedOn == null && !KnockedDown && !uiFocusLocked
        && !SettingsMenu.AnyOpen && !MainMenu.Visible
        && (drivingVehicle != null ? dashAimed != null || LookingAtDash : cameraMode != CameraMode.LockedTps || currentInterior != null);

    // "Kod 123 - Ayşe Yılmaz": which passenger a bag belongs to.
    private static string BagLabel(BaggagePickup bag)
    {
        PassengerTicketHolder owner = PassengerTicketHolder.FindByBagCode(bag.DeliveryCode);
        return owner != null ? $"Kod {bag.DeliveryCode} - {owner.PassengerName}" : $"Kod {bag.DeliveryCode}";
    }

    // Nearest solid hit wins. Triggers are skipped - BaggageCompartment's AimCollider is a
    // trigger spanning the whole grid (it would hide placed bags behind it) - except triggers
    // that are themselves interactables, like seated passengers (whose CharacterController is
    // off while seated, leaving only a trigger capsule).
    private const float StickyAimRadius = 0.08f;

    // Whether a slightly fatter view ray still meets 'target' (and it's still offered from here).
    private bool StillAimedAt(Interactable target, Vector3 origin, Vector3 direction)
    {
        if (target == null || !target.isActiveAndEnabled)
            return false;
        foreach (RaycastHit hit in Physics.SphereCastAll(origin, StickyAimRadius, direction, interactRange, ~0, QueryTriggerInteraction.Collide))
        {
            if (hit.collider.transform.IsChildOf(transform))
                continue;
            Interactable found = hit.collider.isTrigger ? hit.collider.GetComponent<Interactable>() : hit.collider.GetComponentInParent<Interactable>();
            if (found == target && hit.distance > 0f)
                return OnMySideOfTheShell(target, hit.collider);
        }
        return false;
    }

    private Interactable FindAimedInteractable(Vector3 origin, Vector3 direction)
    {
        RaycastHit[] hits = Physics.RaycastAll(origin, direction, interactRange, ~0, QueryTriggerInteraction.Collide);
        System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));

        // Seated passengers side by side: the ray from the aisle passes the aisle seat's one
        // before reaching the window seat's - of those it passes through, the one whose body is
        // nearest the line of sight is meant, not just the first.
        PassengerTicketHolder bestPassenger = null;
        float bestOff = float.MaxValue;
        Interactable found = null;
        foreach (RaycastHit hit in hits)
        {
            Collider collider = hit.collider;
            if (collider.transform.IsChildOf(transform))
                continue; // own body, or whatever is in hand

            if (collider.isTrigger)
            {
                Interactable triggerInteractable = collider.GetComponent<Interactable>();
                if (triggerInteractable == null || !OnMySideOfTheShell(triggerInteractable, collider))
                    continue; // (one on the far side of the bus's shell, seen through a window, isn't)
                if (triggerInteractable is PassengerTicketHolder seated)
                {
                    Vector3 body = collider.bounds.center + Vector3.up * 0.15f;
                    float off = Vector3.Cross(direction, body - origin).magnitude;
                    if (off < bestOff)
                    {
                        bestOff = off;
                        bestPassenger = seated;
                    }
                    continue;
                }
                found = triggerInteractable;
                break;
            }

            // The seat rows' boxes (the bus's "Seats" colliders) are walked against but not aimed
            // at: they cover the aisle seat right up to the window seat, so a passenger by the
            // window could only be picked from the row ahead.
            if (collider.name == "Seats" && collider.GetComponentInParent<Vehicle>() != null)
                continue;

            Interactable interactable = collider.GetComponentInParent<Interactable>();
            if (interactable != null && !OnMySideOfTheShell(interactable, collider))
                break;

            // Every bus collider (walls, seats, floor) belongs to the Vehicle, but only the
            // driver seat and the steering wheel offer driving - so it's taken from the cab,
            // never from outside.
            // (A car is got into from beside it: its whole body offers the driver's door.)
            if (interactable is Vehicle vehicle && !vehicle.IsCar && !vehicle.IsDriverSeatCollider(collider))
                break;

            found = interactable;
            break;
        }

        return bestPassenger != null ? bestPassenger : found;
    }

    // Never through the bus's shell (its windows and gaps have no colliders, and some trigger
    // boxes stand proud of the walls): from the cabin only what's in it, from outside only
    // what's outside - the conductor's seat isn't taken through a window, a seated passenger's
    // ticket isn't checked from the curb. Things on the bus's outside skin (hatches, the fuel
    // filler) stand within the hull's box but are outside.
    private bool OnMySideOfTheShell(Interactable target, Collider collider)
    {
        bool targetInside = !target.OnBusOutside && BusInterior.FindContaining(collider.bounds.center) != null;
        return targetInside == InsideBus;
    }

    // In a bus's cabin: standing in it, at the wheel or in the conductor's seat.
    public bool InsideBus => currentInterior != null || drivingVehicle != null || seatedOn != null;

    // Server: whether this player (any client's) stands in a bus's cabin, by where they are -
    // the same test the owner makes for parenting.
    public bool InsideBusByPosition => BusInterior.FindContaining(transform.position + Vector3.up * 0.1f) != null;

    // Any peer: a client's player (the one spawned for them), or null.
    public static PlayerController OfClient(ulong clientId)
    {
        foreach (PlayerController player in All)
        {
            if (player != null && player.OwnerClientId == clientId)
                return player;
        }
        return null;
    }

    private string PromptFor(Interactable target)
    {
        switch (target)
        {
            case PickupInteractable pickup when pickup.GetComponent<BaggagePickup>() is BaggagePickup bag && bag.InUse:
                return $"E - Bagajı al ({BagLabel(bag)})";
            case PassengerTicketHolder holder:
                Passenger passenger = holder.GetComponent<Passenger>();
                if (passenger != null && passenger.IsLost)
                    return $"E - Otobüse çağır ({holder.PassengerName})";
                if (passenger != null && passenger.IsSeated && passenger.NeedsAttention && heldPickup == null)
                    return $"E - İlgilen: {passenger.TroubleHint}" + (HeldDrink != DrinkType.None ? $" (elinde {DrinkTypes.DisplayName(HeldDrink).ToLowerInvariant()})" : "");
                if (passenger != null && passenger.CurrentTrouble == Passenger.Trouble.AwaitingAmbulance)
                    return $"{holder.PassengerName}: ambulans bekliyor - emniyet şeridinde dur, dörtlüleri yak";
                if (HoldsDroppedItem)
                    return $"E - {TripManager.Instance.DroppedItemAccusative} sor ({holder.PassengerName}) - üstünde \"{TripManager.Instance.DroppedItemClue}\" yazıyor";
                if (CollectsEmptyFrom(passenger))
                    return passenger.HasEmpty ? $"E - {DrinkTypes.EmptyName(passenger.EmptyOf)} topla (çöp poşetine)"
                        : $"E - Yerdeki {passenger.FloorTrashName} topla (çöp poşetine)";
                if (passenger != null && (passenger.HasEmpty || passenger.HasFloorTrash) && HeldDrink == DrinkType.TrashBag)
                    return "Poşet dolu - tezgâhtaki çöp kapağına boşalt";
                if (passenger != null && passenger.IsSeated && HeldDrink == DrinkType.None && PushedTrolley is ServiceTrolley pushedTrolley)
                {
                    if (passenger.WantedDrink != DrinkType.None)
                    {
                        string want = DrinkTypes.DisplayName(passenger.WantedDrink).ToLowerInvariant();
                        return pushedTrolley.TrayHas(passenger.WantedDrink) ? $"E - Arabadan {want} ver" : $"{want} istiyor - arabada yok, tezgâhtan alıp arabaya koy";
                    }
                    if (pushedTrolley.TrayCount > 0 && passenger.TicketChecked)
                        return $"E - Arabadan {DrinkTypes.DisplayName(pushedTrolley.FirstItem).ToLowerInvariant()} ikram et";
                }
                if (passenger != null && passenger.IsSeated && passenger.WantedDrink != DrinkType.None && DrinkTypes.IsServable(HeldDrink))
                {
                    string wanted = DrinkTypes.DisplayName(passenger.WantedDrink);
                    return $"E - {DrinkTypes.DisplayName(HeldDrink)} ver ({wanted} istiyor)";
                }
                if (passenger != null && passenger.IsSeated && DrinkTypes.IsServable(HeldDrink))
                    return $"E - {DrinkTypes.DisplayName(HeldDrink)} ikram et";
                if (passenger != null && passenger.IsSeated && !passenger.TicketChecked)
                    return passenger.IsTicketless ? "E - Bilet kes (ara duraktan bindi, bileti yok)" : "E - Bileti kontrol et";
                if (passenger != null && passenger.IsSeated && passenger.WantedDrink != DrinkType.None)
                    return $"{DrinkTypes.DisplayName(passenger.WantedDrink)} istiyor - E: bilet";
                if (heldBaggage != null && holder.Ticket.HasCode(heldBaggage.DeliveryCode)
                    && TripManager.Instance != null && TripManager.Instance.CurrentPhase == TripManager.Phase.Arrived)
                    return $"E - Bagajı teslim et ({holder.PassengerName})";
                return $"E - Bileti gör ({holder.PassengerName})";
            case RefreshmentDispenser dispenser:
            {
                if (HeldDrink == DrinkType.Tray)
                {
                    RefreshmentStock trayStock = RefreshmentStock.Instance;
                    string kind = DrinkTypes.DisplayName(dispenser.Drink);
                    return TrayPlaceRefusal(dispenser.Drink)
                        ?? $"E - Tepsiden {kind.ToLowerInvariant()} koy (tepside {TrayCountOf(dispenser.Drink)}, tezgâhta {trayStock.CounterCount(dispenser.Drink)}/{trayStock.CounterCapacity(dispenser.Drink)})";
                }
                if (HeldDrink == DrinkType.CounterRefill)
                    return "E - Kasadaki ikramları tezgâha diz";
                if (HeldDrink == DrinkType.Supplies)
                    return "Market kolisi - orta kapıdaki ikram deposuna götür";
                if (DrinkTypes.IsServable(HeldDrink) && heldPickup == null)
                    return PutBackRefusal(dispenser.Drink) ?? $"E - {DrinkTypes.DisplayName(HeldDrink)} geri koy";
                RefreshmentStock stock = RefreshmentStock.Instance;
                if (stock == null || !stock.Tracks(dispenser.Drink))
                    return target.Prompt;
                if (dispenser.Drink == DrinkType.Coffee && heldPickup == null)
                {
                    if (DrinkTypes.IsServable(HeldDrink))
                        return HeldDrink == DrinkType.Coffee ? "Kahve elinde - yolcuya ver" : "Elin dolu";
                    int capsules = stock.CounterCount(DrinkType.Coffee);
                    return stock.Coffee switch
                    {
                        RefreshmentStock.CoffeePhase.Ready => "E - Kahveyi al",
                        RefreshmentStock.CoffeePhase.Brewing => $"Kahve hazırlanıyor - {stock.CoffeeSecondsLeft:0} sn",
                        _ => capsules > 0 ? $"E - Kahve yap (makinede {capsules} kapsül)" : "Kapsül yok - depodan tepsiyle kahve kapsülü getir",
                    };
                }
                if (dispenser.Drink == DrinkType.Tea && HeldDrink == DrinkType.None && heldPickup == null && stock.CounterCount(DrinkType.Tea) > 0
                    && (stock.Kettle != RefreshmentStock.KettlePhase.Ready || stock.TeaGlassesLeft == 0))
                    return "Çay yok - yandaki çaydanlıkta su kaynat, demle";
                string name = DrinkTypes.DisplayName(dispenser.Drink);
                int onCounter = stock.CounterCount(dispenser.Drink);
                int inDepot = stock.DepotCount(dispenser.Drink);
                return onCounter > 0
                    ? $"E - {name} al (tezgâhta {onCounter}, depoda {inDepot})"
                    : inDepot > 0 ? $"Tezgâhta {name.ToLowerInvariant()} yok - orta kapıdaki depodan tepsiyle getir"
                    : $"{name} tükendi - mola tesisi marketinden al";
            }
            case WashKitPart washPart:
            {
                TripManager trip = TripManager.Instance;
                if (trip == null)
                    return target.Prompt;
                DrinkType inHand = HeldDrink;
                bool brushInHand = inHand == DrinkType.Brush;
                return washPart.Part switch
                {
                    WashKit.Part.Bucket => inHand == DrinkType.Bucket ? "E - Kovayı yerine koy"
                        : !trip.WashBucketAtKit ? "Kova başkasında"
                        : brushInHand ? trip.WashWater > 0 ? (trip.WashFoam > 0 ? "E - Fırçayı köpüklü suya daldır" : "E - Fırçayı suya daldır (şampuansız)") : "Kova boş - kovayı çeşmeye götürüp doldur"
                        : inHand == DrinkType.Shampoo ? trip.WashWater == 0 ? "Kova boş - önce çeşmeden doldur" : trip.WashFoam >= 90 ? "Kova zaten köpüklü" : "E - Şampuanı kovaya dök (kapağı aç)"
                        : trip.WashWater == 0 ? "E - Kovayı al (çeşmeden doldur)" : trip.WashFoam > 0 ? "E - Kovayı al (köpüklü)" : "E - Kovayı al (dolu - şampuan kat)",
                    WashKit.Part.Shampoo => inHand == DrinkType.Shampoo ? "E - Şampuanı yerine koy" : "E - Şampuanı al",
                    WashKit.Part.Hose => inHand == DrinkType.Hose ? "E - Hortumu makarasına sar" : "E - Hortumu al",
                    _ => brushInHand ? "E - Fırçayı yerine koy" : "E - Fırçayı al",
                };
            }
            case TeaKettle:
            {
                RefreshmentStock kettleStock = RefreshmentStock.Instance;
                if (kettleStock == null)
                    return target.Prompt;
                return kettleStock.Kettle switch
                {
                    RefreshmentStock.KettlePhase.Empty => "E - Çaydanlığa su koy, kaynat",
                    RefreshmentStock.KettlePhase.Boiling => $"Su kaynıyor - {kettleStock.KettleSecondsLeft:0} sn",
                    RefreshmentStock.KettlePhase.HotWater => "E - Çayı demle",
                    RefreshmentStock.KettlePhase.Brewing => $"Çay demleniyor - {kettleStock.KettleSecondsLeft:0} sn",
                    _ => kettleStock.TeaFresh
                        ? $"Çay taze - {kettleStock.TeaGlassesLeft} bardaklık, {kettleStock.TeaFreshSecondsLeft / 60f:0} dk daha taze"
                        : "E - Bayat çayı dök, taze su koy",
                };
            }
            case GalleyBin:
            {
                if (HeldDrink == DrinkType.TrashBag)
                    return $"E - Poşeti boşalt ({bagCount.Value} çöp)";
                int empties = HeldDrink == DrinkType.Tray ? EmptiesOnTray : 0;
                return empties > 0 ? $"E - {empties} boşu çöpe at" : "Çöp kapağı - poşetteki çöpler buraya";
            }
            case RefreshmentDepot:
            {
                RefreshmentStock stock = RefreshmentStock.Instance;
                if (HeldDrink == DrinkType.Supplies)
                    return "E - Market kolisini depoya boşalt";
                if (heldPickup != null || HoldsDroppedItem || (HeldDrink != DrinkType.None && HeldDrink != DrinkType.Tray))
                    return "İkram deposu - elin dolu";
                if (stock == null)
                    return "İkram deposu";
                string level = $"depo %{stock.FillShare * 100f:0}";
                return HeldDrink == DrinkType.Tray ? $"E - İkram deposunu aç (tepside {TrayCount}, {level})"
                    : $"E - İkram deposunu aç, tepsiye ürün al ({level})";
            }
            case BusHatch hatch:
            {
                BusHatches hatches = BusHatches.Instance;
                bool open = hatches != null && hatches.IsOpen(hatch.Index);
                return $"E - {hatches?.Label(hatch.Index) ?? "Kapak"} kapağını {(open ? "kapat" : "aç")}";
            }
            case RadioUnit:
            {
                BusRadio radio = Vehicle.OnServiceBus<BusRadio>();
                return radio != null ? $"E - Radyo ({radio.ChannelName}): kanal değiştir" : target.Prompt;
            }
            case FuelPump pump:
            {
                BusFuel fuel = Vehicle.OnServiceBus<BusFuel>();
                if (fuel == null)
                    return target.Prompt;
                string station = pump.IsCharger ? "Şarj ünitesi" : "Pompa";
                if (fuel.Electric != pump.IsCharger)
                    return fuel.Electric ? "Pompa - otobüs elektrikli, şarj ünitesini kullan" : "Şarj ünitesi - otobüs dizel, pompayı kullan";
                if (fuel.Nozzle == BusFuel.NozzleState.InHand)
                    return fuel.HeldByLocalPlayer ? $"E - {fuel.HandleName} yerine as" : $"{station} - {fuel.HandleName.ToLower()} başkasında";
                if (fuel.Nozzle == BusFuel.NozzleState.InTank)
                    return fuel.Electric ? "Şarj ünitesi - fiş sokette" : "Pompa - tabanca depoda";
                if (fuel.DeliveryComing)
                    return fuel.Electric ? "Şarj ünitesi - mobil şarj yolda" : "Pompa - yakıt yardımı yolda";
                if (!fuel.InReach(pump.AnchorPosition))
                    return $"{station} - otobüsü yanına getir";
                if (fuel.LitersToFill < 1f)
                    return fuel.Electric ? "Şarj ünitesi - batarya dolu" : "Pompa - depo dolu";
                return fuel.Electric
                    ? $"E - Şarj fişini al ({fuel.LitersToFill:0} kWh, {fuel.LitersToFill * fuel.PricePerUnit:0} TL, ~{fuel.SecondsToFill:0} sn)"
                    : $"E - Tabancayı al ({fuel.LitersToFill:0} L, {fuel.LitersToFill * fuel.PricePerUnit:0} TL)";
            }
            case FuelInlet:
            {
                BusFuel fuel = Vehicle.OnServiceBus<BusFuel>();
                if (fuel == null)
                    return target.Prompt;
                if (fuel.Electric)
                {
                    if (fuel.Nozzle == BusFuel.NozzleState.InTank)
                        return fuel.Filling
                            ? $"Şarj oluyor... %{fuel.Share * 100f:0} ({fuel.Liters:0}/{fuel.Capacity:0} kWh, ~{fuel.SecondsToFill:0} sn) - E: fişi çıkar"
                            : $"Batarya dolu ({fuel.Capacity:0} kWh) - E: fişi çıkar";
                    if (fuel.HeldByLocalPlayer)
                        return fuel.LitersToFill < 1f ? "Şarj soketi - batarya dolu" : $"E - Fişi sokete tak ({fuel.LitersToFill:0} kWh)";
                    return $"Şarj soketi (%{fuel.Share * 100f:0}, {fuel.Liters:0}/{fuel.Capacity:0} kWh) - fişi şarj ünitesinden al";
                }
                if (fuel.Nozzle == BusFuel.NozzleState.InTank)
                    return fuel.Filling
                        ? $"Dolduruluyor... {fuel.Liters:0}/{fuel.Capacity:0} L - E: tabancayı çıkar"
                        : $"Depo dolu ({fuel.Capacity:0} L) - E: tabancayı çıkar";
                if (fuel.HeldByLocalPlayer)
                    return fuel.LitersToFill < 1f ? "Yakıt kapağı - depo dolu" : $"E - Tabancayı depoya tak ({fuel.LitersToFill:0} L)";
                return $"Yakıt kapağı ({fuel.Liters:0}/{fuel.Capacity:0} L) - tabancayı pompadan al";
            }
            case EngineAccess:
            {
                BusEngine engine = Vehicle.OnServiceBus<BusEngine>();
                if (engine == null)
                    return target.Prompt;
                if (engine.Working)
                    return $"Motor üzerinde çalışılıyor... {engine.WorkSecondsLeft:0} sn";
                return engine.CurrentFault switch
                {
                    BusEngine.Fault.Stalled => "E - Motoru tamir et (kopan kayış)",
                    BusEngine.Fault.LowPower => "E - Motoru tamir et (tıkalı yakıt filtresi)",
                    _ => $"E - Motor bakımı yap (motor %{engine.Health * 100f:0})",
                };
            }
            case MarketStand:
            {
                string place = target.Prompt.Contains("Büfe") ? "Büfe" : "Market"; // the terminal's kiosk sells the same box
                if (heldPickup != null || HeldDrink != DrinkType.None)
                    return $"{place} - elin dolu";
                RefreshmentStock stock = RefreshmentStock.Instance;
                int missing = stock != null ? stock.MissingUnits : 0;
                return missing > 0 ? $"E - {place}: ikram kolisi al (depoda {missing} ürün eksik)" : $"{place} - otobüsteki ikram deposu dolu";
            }
            case DroppedItem:
                if (heldPickup != null || HeldDrink != DrinkType.None)
                    return "Yerde bir eşya - elin dolu";
                return target.Prompt;
            case ServiceTrolley:
                return target.Prompt; // its own, by what's in hand and what's aimed at on its tray
            case VendorStall stall:
                if (stall.Sells == VendorStall.Goods.Tea && (heldPickup != null || HeldDrink != DrinkType.None))
                    return "Çay ocağı - elin dolu";
                if (stall.Sells == VendorStall.Goods.Fountain && HeldDrink == DrinkType.Bucket)
                    return TripManager.Instance != null && TripManager.Instance.WashWater >= 95 ? "Kova dolu - kitteki yerine götür" : "E - Kovayı çeşmeden doldur";
                return target.Prompt;
            default:
                return target.Prompt;
        }
    }
}
