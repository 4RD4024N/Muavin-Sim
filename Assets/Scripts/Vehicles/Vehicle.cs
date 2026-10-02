using System.Collections.Generic;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;
using UnityEngine.InputSystem;

// Driven entirely through the wheels (see VehicleWheel): this class only decides throttle,
// brake and steering, and each wheel turns those into suspension, drive and grip forces at
// its own ground contact. Steering is the front wheels' grip pushing sideways at an angle,
// not a rotation written onto the hull.
// Enter/exit and driver authority mirror PickupInteractable's held/ownership pattern: a
// NetworkVariable<ulong> tracks the driver, ownership transfers to them so their input
// authoritatively drives the Rigidbody locally and NetworkTransform replicates the result
// to everyone else.
[RequireComponent(typeof(Rigidbody))]
[RequireComponent(typeof(NetworkTransform))]
public class Vehicle : Interactable
{
    public const ulong UnoccupiedSentinel = ulong.MaxValue;

    [Header("Engine & gearbox (drive force comes from here, through the driven wheels)")]
    [SerializeField] private VehicleDrivetrain drivetrain = new VehicleDrivetrain();

    [Header("Driving")]
    [SerializeField] private float brakeForce = 60000f;    // newtons, shared by all wheels
    [SerializeField] private float handbrakeForce = 40000f; // Space toggles it while driving
    // Door interlock: with the doors open the throttle is cut and this brake holds the bus,
    // like the door brake on real buses. F opens/closes the doors (driver).
    [SerializeField] private float doorBrakeForce = 45000f;

    [Header("Load")]
    // Every passenger on board (and their bags) adds to the mass, so a full bus pulls away
    // and stops more slowly. Suspension is re-sized for the new mass.
    [SerializeField] private float massPerPassenger = 75f;
    [SerializeField] private float massPerBag = 15f;
    [SerializeField] private float maxSpeed = 41.7f;       // speed limiter, 150 km/h
    [SerializeField] private float reverseMaxSpeed = 6f;
    // Resistance a real bus fights: air (drag coefficient x frontal area, m²) and tire rolling.
    // 3.1 is a streamlined modern coach (Cd ~0.33 over ~9.4 m²); a boxier 4.8 held the engine
    // to ~130 km/h.
    [SerializeField] private float dragArea = 3.1f;
    [SerializeField] private float rollingResistance = 0.008f;
    // Small leftover damping; the real drag above does the rest (0.05 used to cap top speed).
    [SerializeField] private float bodyLinearDamping = 0.002f;
    [SerializeField] private float maxSteerAngle = 30f;
    [SerializeField] private float steerSpeed = 60f;

    [Header("Cruise control (C)")]
    [SerializeField] private float cruiseMinSpeed = 5f; // m/s, ~18 km/h
    [SerializeField] private float cruiseGain = 0.5f;          // throttle per m/s below the set speed
    [SerializeField] private float cruiseIntegralGain = 0.08f; // how fast the held throttle adapts
    // Share of each wheel's sideways slip removed per physics step. Higher = the bus follows
    // the front wheels more tightly; close to 1 starts making the yaw oscillate.
    [SerializeField, Range(0.05f, 1f)] private float lateralGrip = 0.85f;
    // Max tire force as a multiple of the load on that tire - caps grip (and engine power
    // actually reaching the road) per wheel.
    [SerializeField] private float tireFriction = 1.4f;
    // Extra grip on the steered front tires only. At speed, holding a steering angle needs
    // more sideways force than the front tires could give, so they slid and the bus turned
    // wider the harder you accelerated.
    [SerializeField] private float steeredWheelGrip = 2f;
    // Left/right differential on each driven axle: 0 = fully open, 1 = fully locked.
    // Mostly open, like a real bus - enough lock to keep a wheel on a slippery patch
    // from wasting all the power, not enough to scrub the tires in turns.
    [SerializeField, Range(0f, 1f)] private float differentialLock = 0.1f;

    [Header("Suspension")]
    // Ride frequency: lower = softer and floatier. ~0.7-1 Hz is typical for a bus.
    [SerializeField] private float suspensionFrequency = 0.75f;
    // 0 = bounces forever, 1 = no bounce at all. Low values let the body settle with a wobble.
    [SerializeField, Range(0.05f, 1f)] private float suspensionDamping = 0.35f;
    // How much the nose dives under braking / squats under throttle (0 = none, 1 = full).
    [SerializeField, Range(0f, 1f)] private float pitchTransfer = 0.6f;
    // How much the body leans in corners (0 = none, 1 = full; full would tip a tall bus over).
    [SerializeField, Range(0f, 1f)] private float rollTransfer = 0.3f;
    // Anti-roll bar stiffness, as a multiple of one wheel's spring rate.
    [SerializeField] private float antiRollStiffness = 1.5f;
    // Beyond this tilt, a corrective torque pushes the bus back upright so it can't flip.
    [SerializeField] private float maxSafeTilt = 20f;

    [Header("Staying on the ground")]
    // Gravity multiplier while most wheels are off the ground, so a bump or crash can't
    // leave the bus floating.
    [SerializeField] private float airborneGravityMultiplier = 3f;
    // Upward speed cap: the suspension never needs more than this, so anything faster
    // comes from a collision shove and gets cut off.
    [SerializeField] private float maxUpwardSpeed = 1.5f;
    // How fast the physics engine may push the hull out of something it overlaps. The
    // default is effectively unlimited, which turns a deep crash overlap into a launch.
    [SerializeField] private float maxDepenetrationSpeed = 1f;
    // Height of the center of mass above the wheel axles, in meters. Lower = harder to tip.
    [SerializeField] private float centerOfMassAboveAxles = 0.4f;

    [Header("Seating")]
    [SerializeField] private Transform driverSeat;
    [SerializeField] private Transform exitPoint;
    [SerializeField] private Transform driverEye; // the cockpit camera, looking out over the gauges
    // From inside the bus, only aiming at these colliders offers driving (walls/seats don't).
    [SerializeField] private Collider driverSeatCollider;
    [SerializeField] private Collider steeringWheelCollider;

    [Header("Steering wheel")]
    // The cab's steering wheel (the model's Steering_Wheel, a flat ring around its local Y -
    // the column), turned by the front wheels' angle times steeringWheelRatio: ~1.25 turns
    // each way at full lock, like a real coach.
    [SerializeField] private Transform steeringWheel;
    [SerializeField] private float steeringWheelRatio = 15f;

    // Disabled box spanning the whole hull: not a collider any more (the model-shaped ones
    // are children), just the solid-body size for the inertia below and RoadGenerator.
    [SerializeField] private BoxCollider hullExtents;

    [Header("Wheels (steerable front wheel(s) turn; all wheels drive)")]
    [SerializeField] private VehicleWheel[] steerableWheels;
    [SerializeField] private VehicleWheel[] allWheels;
    // Tire wear and blowouts (on the bus): a flat tire caps the speed.
    private TireSystem tires;
    // Breakdowns (on the bus): a stalled engine gives nothing, a weak one less and slower.
    private BusEngine engine;
    public VehicleWheel[] AllWheels => allWheels;
    private bool EngineDead => engine != null && engine.Stalled;
    private float TopSpeed => Mathf.Min(tires != null && tires.AnyFlat ? tires.FlatSpeedCap : maxSpeed,
                                        engine != null ? engine.TopSpeedCap : maxSpeed);

    private readonly NetworkVariable<ulong> driverClientId = new NetworkVariable<ulong>(
        UnoccupiedSentinel,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    // Replicated (not per-peer) because road segments have colliders the bus drives on - the
    // driver simulating the physics and everyone watching must agree on whether it exists.
    private readonly NetworkVariable<bool> roadEnabled = new NetworkVariable<bool>(
        true,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    public bool RoadEnabled => roadEnabled.Value;

    // Open at the start: passengers board at the terminal.
    private readonly NetworkVariable<bool> doorsOpen = new NetworkVariable<bool>(
        true,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    public bool DoorsOpen => doorsOpen.Value;
    public float LoadMass { get; private set; } // kg added by passengers and bags
    public float TotalMass => body != null ? body.mass : 0f;

    private float emptyMass;
    private float nextLoadCheck;
    private BusInterior interior;

    // Engine state for the sound on every peer (the driver's machine simulates it).
    private readonly NetworkVariable<float> netEngineRpm = new NetworkVariable<float>(
        0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    private readonly NetworkVariable<float> netAccelerator = new NetworkVariable<float>(
        0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    private readonly NetworkVariable<float> netBrake = new NetworkVariable<float>(
        0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    private readonly NetworkVariable<int> netGear = new NetworkVariable<int>(
        0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    // Front wheel angle, for the steering wheel on every peer.
    private readonly NetworkVariable<float> netSteer = new NetworkVariable<float>(
        0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    private Quaternion steeringWheelRest;
    private float shownSteer;

    public static readonly List<Vehicle> All = new List<Vehicle>();

    private float accelerator;
    private float brakeAmount;
    private bool handbrake;
    // Cruise control (driver's machine only): the held speed in m/s, 0 when off.
    private float cruiseSpeed;
    private float cruiseThrottle;

    // Dashboard/sound readouts.
    public float ForwardSpeed { get; private set; } // m/s along the bus, negative in reverse
    public float EngineRpm => SimulatesLocally ? drivetrain.Rpm : netEngineRpm.Value;
    public float Accelerator => SimulatesLocally ? accelerator : netAccelerator.Value;
    // 0-1 share of full braking (service brake, handbrake or the parked-bus brake).
    public float BrakeAmount => SimulatesLocally ? brakeAmount : netBrake.Value;
    // Front wheel angle in degrees, positive to the right.
    public float SteerAngle => SimulatesLocally ? currentSteerAngle : netSteer.Value;
    // Current gear (-1 reverse); every change fires the shift hiss on all peers.
    public int Gear => SimulatesLocally ? drivetrain.Gear : netGear.Value;
    public bool Handbrake => handbrake;
    public float CruiseSpeed => cruiseSpeed;
    public bool EngineRunning => IsOccupied && !EngineDead;
    public string GearLabel => drivetrain.GearLabel;
    public string GearModeLabel => drivetrain.ModeLabel;
    public float RedlineRpm => drivetrain.RedlineRpm;
    public float IdleRpm => drivetrain.IdleRpm;

    private bool SimulatesLocally => body != null && !body.isKinematic;

    private Rigidbody body;
    private InputSystem_Actions inputActions;
    private PlayerController currentDriverController;
    private Vector2 driveInput;
    private float currentSteerAngle;
    private Vector3 lastPosition;
    private readonly List<VehicleWheel[]> drivenAxles = new List<VehicleWheel[]>();
    private readonly List<VehicleWheel[]> allAxles = new List<VehicleWheel[]>();
    private float appliedFrequency;
    private float appliedDamping;
    private readonly Dictionary<VehicleWheel, float> driveShare = new Dictionary<VehicleWheel, float>();

    public bool IsOccupied => driverClientId.Value != UnoccupiedSentinel;
    public ulong DriverClientId => driverClientId.Value;
    public bool IsDrivenByLocalPlayer => IsOccupied && NetworkManager.Singleton != null && driverClientId.Value == NetworkManager.Singleton.LocalClientId;

    private void Awake()
    {
        body = GetComponent<Rigidbody>();
        interior = GetComponent<BusInterior>();
        emptyMass = body.mass;
        body.linearDamping = bodyLinearDamping;
        PlaceCenterOfMass();
        SetSolidHullInertia();
        body.maxDepenetrationVelocity = maxDepenetrationSpeed;
        lastPosition = transform.position;
        MakeBodyCollidersFrictionless();
        BuildDrivenAxles();
        BuildAllAxles();
        tires = GetComponent<TireSystem>();
        engine = GetComponent<BusEngine>();
        if (steeringWheel != null)
            steeringWheelRest = steeringWheel.localRotation;
        MeasureDriveWheelRadius();

        // Pitch and roll are free: the springs and anti-roll bars hold the body level and
        // let it dive/lean. Locking them (and snapping the hull back level every step to
        // cover what the locks let through) was what made the rear judder in turns.
        body.constraints = RigidbodyConstraints.None;
        ApplySuspensionSettings();

        inputActions = new InputSystem_Actions();
    }

    private void OnEnable() => All.Add(this);
    private void OnDisable() => All.Remove(this);

    public override void OnNetworkSpawn()
    {
        doorsOpen.OnValueChanged += HandleDoorsChanged;
        HandleDoorsChanged(doorsOpen.Value, doorsOpen.Value);
        driverClientId.OnValueChanged += HandleDriverChanged;
        ApplyDriverState(driverClientId.Value);
    }

    public override void OnNetworkDespawn()
    {
        doorsOpen.OnValueChanged -= HandleDoorsChanged;
        driverClientId.OnValueChanged -= HandleDriverChanged;
        DisableLocalDrivingInput();
    }

    protected override void OnOwnershipChanged(ulong previous, ulong current)
    {
        base.OnOwnershipChanged(previous, current);
        ApplyPhysicsAuthority();
    }

    // Same key both drives and exits - E while unoccupied enters, E while already the
    // driver of this vehicle exits, matching the request that one button does both.
    public override void Interact(GameObject interactor)
    {
        PlayerController player = interactor.GetComponent<PlayerController>();
        if (player == null)
            return;

        if (!IsOccupied)
        {
            RequestEnterServerRpc();
            return;
        }

        NetworkManager networkManager = NetworkManager.Singleton;
        if (networkManager != null && driverClientId.Value == networkManager.LocalClientId)
            RequestExitServerRpc();
    }

    [Rpc(SendTo.Server)]
    private void RequestEnterServerRpc(RpcParams rpcParams = default)
    {
        if (IsOccupied)
            return;

        ulong requesterId = rpcParams.Receive.SenderClientId;
        NetworkObject.ChangeOwnership(requesterId);
        driverClientId.Value = requesterId;
    }

    // Driver keys, same raw-keyboard style as the P/T menu toggles: Q toggles road laying,
    // Shift/Ctrl shift up/down (switching the gearbox to manual), M back to automatic,
    // Space pulls/releases the handbrake, C sets/cancels cruise control at the current speed.
    // The gearbox lives on the driver's machine, which is the one simulating the bus.
    // The steering wheel follows the front wheels (smoothed: remote peers get the angle in
    // network steps). Positive about the ring's axis, which points up at the driver, turns it
    // clockwise as the driver sees it - to the right.
    private void LateUpdate()
    {
        if (steeringWheel == null)
            return;
        shownSteer = Mathf.Lerp(shownSteer, SteerAngle, 1f - Mathf.Exp(-15f * Time.deltaTime));
        steeringWheel.localRotation = steeringWheelRest * Quaternion.AngleAxis(shownSteer * steeringWheelRatio, Vector3.up);
    }

    private void Update()
    {
        Keyboard keyboard = Keyboard.current;
        if (!IsDrivenByLocalPlayer || keyboard == null)
            return;

        if (keyboard.qKey.wasPressedThisFrame)
            RequestToggleRoadServerRpc();
        if (keyboard.leftShiftKey.wasPressedThisFrame || keyboard.rightShiftKey.wasPressedThisFrame)
            drivetrain.ShiftUp();
        if (keyboard.leftCtrlKey.wasPressedThisFrame || keyboard.rightCtrlKey.wasPressedThisFrame)
            drivetrain.ShiftDown();
        if (keyboard.mKey.wasPressedThisFrame)
            drivetrain.SetAutomatic();
        if (keyboard.spaceKey.wasPressedThisFrame)
            handbrake = !handbrake;
        if (keyboard.fKey.wasPressedThisFrame)
            RequestToggleDoorsServerRpc();
        if (keyboard.cKey.wasPressedThisFrame)
            ToggleCruise();
    }

    private void ToggleCruise()
    {
        if (cruiseSpeed > 0f || ForwardSpeed < cruiseMinSpeed || drivetrain.Gear == -1)
        {
            CancelCruise();
            return;
        }
        cruiseSpeed = Mathf.Min(ForwardSpeed, maxSpeed);
        cruiseThrottle = Mathf.Clamp01(accelerator > 0.05f ? accelerator : 0.4f);
    }

    private void CancelCruise() => cruiseSpeed = 0f;

    [Rpc(SendTo.Server)]
    private void RequestToggleDoorsServerRpc(RpcParams rpcParams = default)
    {
        if (driverClientId.Value != rpcParams.Receive.SenderClientId)
            return;
        doorsOpen.Value = !doorsOpen.Value;
    }

    private void HandleDoorsChanged(bool previous, bool current)
    {
        if (interior != null)
            interior.ApplyDoors(current);
    }

    // Sum of what's on board: seated passengers plus the bags on their tickets.
    private void UpdateLoadMass()
    {
        if (Time.time < nextLoadCheck)
            return;
        nextLoadCheck = Time.time + 0.5f;

        float load = 0f;
        foreach (Passenger passenger in Passenger.All)
        {
            if (passenger == null || !passenger.IsSeated)
                continue;
            load += massPerPassenger + massPerBag * passenger.BagCount;
        }
        LoadMass = load;

        float target = emptyMass + load;
        if (Mathf.Abs(body.mass - target) > 1f)
        {
            body.mass = target;
            SetSolidHullInertia();
            ApplySuspensionSettings();
        }
    }

    [Rpc(SendTo.Server)]
    private void RequestToggleRoadServerRpc(RpcParams rpcParams = default)
    {
        if (driverClientId.Value != rpcParams.Receive.SenderClientId)
            return;

        roadEnabled.Value = !roadEnabled.Value;
    }

    [Rpc(SendTo.Server)]
    private void RequestExitServerRpc(RpcParams rpcParams = default)
    {
        if (driverClientId.Value != rpcParams.Receive.SenderClientId)
            return;

        driverClientId.Value = UnoccupiedSentinel;
        NetworkObject.ChangeOwnership(NetworkManager.ServerClientId);
    }

    private void HandleDriverChanged(ulong previous, ulong current)
    {
        ApplyDriverState(current);
    }

    private void ApplyDriverState(ulong driver)
    {
        ApplyPhysicsAuthority();

        NetworkManager networkManager = NetworkManager.Singleton;
        if (networkManager == null || networkManager.LocalClient == null || networkManager.LocalClient.PlayerObject == null)
            return;

        PlayerController localPlayer = networkManager.LocalClient.PlayerObject.GetComponent<PlayerController>();
        if (localPlayer == null)
            return;

        bool localIsDriver = driver == networkManager.LocalClientId;

        if (localIsDriver)
        {
            currentDriverController = localPlayer;
            localPlayer.EnterVehicle(this, driverSeat);
            EnableLocalDrivingInput();
        }
        else if (currentDriverController == localPlayer)
        {
            // This client just lost driver status (exited or was reassigned) - hand the
            // player back their normal movement at the exit point.
            currentDriverController = null;
            DisableLocalDrivingInput();
            if (TryCabinStandPoint(localPlayer, out Vector3 standPoint))
                localPlayer.ExitVehicle(standPoint, Quaternion.LookRotation(-transform.right, transform.up));
            else
                localPlayer.ExitVehicle(exitPoint != null ? exitPoint.position : transform.position);
        }
    }

    // Getting up from the wheel leaves the driver standing in the cab right beside the seat
    // (not outside the bus): the first clear spot on the floor around it, inside the cabin.
    // The bus's front is local -X, the door side +Z.
    private bool TryCabinStandPoint(PlayerController player, out Vector3 point)
    {
        point = default;
        BusInterior interior = GetComponentInChildren<BusInterior>();
        if (interior == null || driverSeat == null)
            return false;

        CharacterController character = player.GetComponent<CharacterController>();
        float radius = character != null ? character.radius : 0.3f;
        float height = character != null ? character.height : 1.8f;
        Vector3 back = transform.right;
        Vector3 side = transform.forward;
        Vector3 up = transform.up;
        Vector3[] offsets =
        {
            side * 0.75f, side * 0.75f + back * 0.4f, side * 1.0f, back * 0.8f + side * 0.3f,
            back * 0.8f, side * 0.6f - back * 0.4f, side * 1.3f, back * 1.1f, -side * 0.75f,
        };
        foreach (Vector3 offset in offsets)
        {
            RaycastHit[] hits = Physics.RaycastAll(driverSeat.position + offset + up * 1.2f, -up, 3f, ~0, QueryTriggerInteraction.Ignore);
            System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
            foreach (RaycastHit hit in hits)
            {
                if (hit.collider.transform.IsChildOf(player.transform))
                    continue;
                Vector3 floor = hit.point;
                if (interior.Contains(floor + up * 0.1f) && Clear(floor, up, radius, height, player.transform))
                {
                    point = floor + up * 0.03f;
                    return true;
                }
                break; // the first floor below this spot isn't usable
            }
        }
        return false;
    }

    private static bool Clear(Vector3 floor, Vector3 up, float radius, float height, Transform player)
    {
        Collider[] overlaps = Physics.OverlapCapsule(floor + up * (radius + 0.08f), floor + up * (height - radius),
                                                     radius * 0.9f, ~0, QueryTriggerInteraction.Ignore);
        foreach (Collider overlap in overlaps)
        {
            if (!overlap.transform.IsChildOf(player))
                return false;
        }
        return true;
    }

    private void EnableLocalDrivingInput()
    {
        inputActions.Player.Enable();
        inputActions.Player.Move.performed += OnDriveInput;
        inputActions.Player.Move.canceled += OnDriveInput;
        inputActions.Player.Interact.performed += OnExitPressed;
    }

    private void DisableLocalDrivingInput()
    {
        inputActions.Player.Move.performed -= OnDriveInput;
        inputActions.Player.Move.canceled -= OnDriveInput;
        inputActions.Player.Interact.performed -= OnExitPressed;
        inputActions.Player.Disable();
        driveInput = Vector2.zero;
        CancelCruise();
    }

    private void OnDriveInput(InputAction.CallbackContext context)
    {
        driveInput = context.ReadValue<Vector2>();
    }

    private void OnExitPressed(InputAction.CallbackContext context)
    {
        RequestExitServerRpc();
    }

    private void ApplyPhysicsAuthority()
    {
        if (body == null)
            return;

        // Only the driver's own client simulates the vehicle's Rigidbody - everyone else
        // (including the server, if the driver isn't the host) gets it kinematic and just
        // reads the NetworkTransform-replicated result, same split PickupInteractable uses.
        body.isKinematic = !IsOwner;
    }

    private void FixedUpdate()
    {
        if (body == null || allWheels == null || allWheels.Length == 0)
            return;

        float dt = Time.fixedDeltaTime;
        if (!Mathf.Approximately(appliedFrequency, suspensionFrequency) || !Mathf.Approximately(appliedDamping, suspensionDamping))
            ApplySuspensionSettings(); // live tuning from the Inspector

        Vector3 hullUp = body.rotation * Vector3.up;
        Vector3 hullForward = body.rotation * Vector3.left; // bus model's visual front faces local -X

        // Only the peer holding physics authority simulates (the owner once spawned, or the
        // local scene before networking starts); everyone else just animates the wheels
        // from the replicated movement.
        if (body.isKinematic)
        {
            float remoteSpeed = Vector3.Dot(transform.position - lastPosition, hullForward) / dt;
            lastPosition = transform.position;
            ForwardSpeed = Mathf.Lerp(ForwardSpeed, remoteSpeed, 0.2f); // network steps are uneven
            foreach (VehicleWheel wheel in allWheels)
            {
                if (wheel == null)
                    continue;
                wheel.SetRemoteState(remoteSpeed);
                wheel.UpdateVisual(hullForward, hullUp, dt);
            }
            return;
        }
        lastPosition = transform.position;
        UpdateLoadMass();

        bool driving = IsSpawned && IsOwner && IsOccupied;
        float throttle = driving ? driveInput.y : 0f;
        float steerInput = driving ? driveInput.x : 0f;
        float forwardSpeed = Vector3.Dot(body.linearVelocity, hullForward);
        ForwardSpeed = forwardSpeed;

        // Slightly less steering lock at top speed so it doesn't snap around, but most of it
        // stays - cutting it hard made the bus stop turning as soon as you accelerated.
        float speedFactor = Mathf.Clamp01(Mathf.Abs(forwardSpeed) / maxSpeed);
        float targetSteer = steerInput * maxSteerAngle * Mathf.Lerp(1f, 0.7f, speedFactor);
        currentSteerAngle = Mathf.MoveTowards(currentSteerAngle, targetSteer, steerSpeed * dt);

        // W/S: pedal toward the direction of travel accelerates; against it brakes, and once
        // stopped the gearbox goes into reverse (or back to drive).
        float brake = 0f;
        accelerator = 0f;
        bool wantReverse = drivetrain.Gear == -1;
        if (Mathf.Abs(throttle) > 0.05f)
        {
            bool opposingMotion = forwardSpeed * throttle < 0f && Mathf.Abs(forwardSpeed) > 0.5f;
            if (opposingMotion)
            {
                brake = brakeForce * Mathf.Abs(throttle);
            }
            else
            {
                wantReverse = throttle < 0f;
                float limit = throttle > 0f ? TopSpeed : reverseMaxSpeed;
                accelerator = Mathf.Abs(forwardSpeed) < limit ? Mathf.Abs(throttle) : 0f; // speed limiter
            }
        }
        else if (driving && cruiseSpeed > 0f)
        {
            // Cruise control: throttle from how far below the set speed the bus is, on top of
            // a held throttle that slowly adapts to what the road needs (hills, load). It
            // doesn't brake - rolling faster downhill just closes the throttle.
            float error = cruiseSpeed - forwardSpeed;
            cruiseThrottle = Mathf.Clamp01(cruiseThrottle + error * cruiseIntegralGain * dt);
            accelerator = forwardSpeed < TopSpeed ? Mathf.Clamp01(cruiseThrottle + error * cruiseGain) : 0f;
            wantReverse = false;
        }
        else if (!driving || Mathf.Abs(forwardSpeed) < 0.3f)
        {
            brake = brakeForce; // parking brake: holds the bus still when nobody is driving
        }

        // Braking (S), the handbrake or opening the doors switch cruise control off; W on top
        // of it just accelerates, and letting go returns to the set speed.
        if (cruiseSpeed > 0f && (!driving || throttle < -0.05f || handbrake || doorsOpen.Value || drivetrain.Gear == -1))
            CancelCruise();

        if (handbrake && driving)
            brake = Mathf.Max(brake, handbrakeForce);
        if (doorsOpen.Value)
        {
            accelerator = 0f; // door interlock
            brake = Mathf.Max(brake, doorBrakeForce);
        }
        brakeAmount = Mathf.Clamp01(brake / Mathf.Max(1f, brakeForce));

        float drive = drivetrain.Step(accelerator * (engine != null ? engine.PowerShare : 1f), wantReverse, driving && !EngineDead,
            forwardSpeed, DriveWheelRadius, dt);
        if (IsSpawned && IsOwner)
        {
            if (Mathf.Abs(netEngineRpm.Value - drivetrain.Rpm) > 10f)
                netEngineRpm.Value = drivetrain.Rpm;
            if (Mathf.Abs(netAccelerator.Value - accelerator) > 0.05f)
                netAccelerator.Value = accelerator;
            if (Mathf.Abs(netBrake.Value - brakeAmount) > 0.05f)
                netBrake.Value = brakeAmount;
            if (netGear.Value != drivetrain.Gear)
                netGear.Value = drivetrain.Gear;
            if (Mathf.Abs(netSteer.Value - currentSteerAngle) > 0.5f)
                netSteer.Value = currentSteerAngle;
        }

        ApplyDriveResistance();

        int wheelCount = 0;
        foreach (VehicleWheel wheel in allWheels)
        {
            if (wheel != null)
                wheelCount++;
        }
        float massShare = body.mass / Mathf.Max(1, wheelCount);

        // Step 1: every wheel finds the ground, pushes the suspension and works out its grip.
        int groundedCount = 0;
        for (int w = 0; w < allWheels.Length; w++)
        {
            VehicleWheel wheel = allWheels[w];
            if (wheel == null)
                continue;
            wheel.SetFlat(tires != null && tires.IsFlat(w));

            float wheelFriction = wheel.IsSteerable ? tireFriction * steeredWheelGrip : tireFriction;
            wheel.UpdateContact(body, hullForward, hullUp, currentSteerAngle, lateralGrip, wheelFriction, massShare, dt);
            if (wheel.IsGrounded)
                groundedCount++;
        }

        ApplyAntiRollBars(massShare);

        // Step 2: engine force goes out through each driven axle's differential.
        driveShare.Clear();
        int drivenWheelCount = 0;
        foreach (VehicleWheel[] axle in drivenAxles)
            drivenWheelCount += axle.Length;
        float drivePerWheel = drive / Mathf.Max(1, drivenWheelCount);

        foreach (VehicleWheel[] axle in drivenAxles)
        {
            if (axle.Length == 2)
            {
                SplitThroughDifferential(axle[0], axle[1], drivePerWheel * 2f, massShare, dt, out float first, out float second);
                driveShare[axle[0]] = first;
                driveShare[axle[1]] = second;
            }
            else
            {
                driveShare[axle[0]] = drivePerWheel;
            }
        }

        foreach (VehicleWheel wheel in allWheels)
        {
            if (wheel == null)
                continue;

            driveShare.TryGetValue(wheel, out float wheelDrive);
            wheel.ApplyTireForces(body, hullUp, wheelDrive, brake / wheelCount, massShare, dt, pitchTransfer, rollTransfer);
            wheel.UpdateVisual(hullForward, hullUp, dt);
        }

        KeepOnGround(groundedCount, wheelCount);
    }

    private float driveWheelRadius = 0.5f;
    private float DriveWheelRadius => driveWheelRadius;

    // Air drag grows with speed squared, rolling resistance is constant - together they set
    // the top speed and how the bus coasts, like a real one (instead of heavy linear damping).
    private void ApplyDriveResistance()
    {
        Vector3 velocity = body.linearVelocity;
        float speed = velocity.magnitude;
        if (speed < 0.01f)
            return;

        float aero = 0.5f * 1.225f * dragArea * speed * speed;
        float rolling = rollingResistance * body.mass * Physics.gravity.magnitude * Mathf.Clamp01(speed / 0.5f);
        body.AddForce(-velocity / speed * (aero + rolling));
    }

    private void MeasureDriveWheelRadius()
    {
        float total = 0f;
        int count = 0;
        foreach (VehicleWheel[] axle in drivenAxles)
        {
            foreach (VehicleWheel wheel in axle)
            {
                total += wheel.Radius;
                count++;
            }
        }
        if (count > 0 && total > 0f)
            driveWheelRadius = total / count;
    }

    // 0 (open): both wheels always get the same force, capped by whichever wheel has less
    // traction - so uneven grip between the sides can't push harder on one side and pull the
    // bus. 1 (locked): each wheel pushes as hard as its own grip allows, and the two are
    // forced toward the same ground speed, which in a turn makes the inner wheel scrub and
    // the bus resist turning.
    private void SplitThroughDifferential(VehicleWheel a, VehicleWheel b, float axleDrive, float massShare, float dt,
        out float forceA, out float forceB)
    {
        float half = axleDrive * 0.5f;
        float openLimit = Mathf.Min(a.LongitudinalLimit, b.LongitudinalLimit);
        float open = Mathf.Clamp(half, -openLimit, openLimit);

        forceA = open + differentialLock * (Mathf.Clamp(half, -a.LongitudinalLimit, a.LongitudinalLimit) - open);
        forceB = open + differentialLock * (Mathf.Clamp(half, -b.LongitudinalLimit, b.LongitudinalLimit) - open);

        // Same partial-per-step correction as the tires' sideways grip, for stability.
        const float speedMatching = 0.5f;
        float lockForce = differentialLock * (a.ForwardSpeed - b.ForwardSpeed) * 0.5f * massShare / dt * speedMatching;
        forceA -= lockForce;
        forceB += lockForce;
    }

    // Pairs the driven (non-steering) wheels into left/right axles by their position along
    // the bus. Falls back to all wheels if none are marked non-steering.
    private void BuildDrivenAxles()
    {
        drivenAxles.Clear();
        if (allWheels == null)
            return;

        var driven = new List<VehicleWheel>();
        foreach (VehicleWheel wheel in allWheels)
        {
            if (wheel != null && !wheel.IsSteerable)
                driven.Add(wheel);
        }
        if (driven.Count == 0)
        {
            foreach (VehicleWheel wheel in allWheels)
            {
                if (wheel != null)
                    driven.Add(wheel);
            }
        }

        PairIntoAxles(driven, drivenAxles);
    }

    private void BuildAllAxles()
    {
        allAxles.Clear();
        if (allWheels == null)
            return;

        var wheels = new List<VehicleWheel>();
        foreach (VehicleWheel wheel in allWheels)
        {
            if (wheel != null)
                wheels.Add(wheel);
        }
        PairIntoAxles(wheels, allAxles);
    }

    // Pairs each wheel with the closest wheel on the opposite side along the bus.
    private void PairIntoAxles(List<VehicleWheel> wheels, List<VehicleWheel[]> axles)
    {
        Vector3 center = Vector3.zero;
        foreach (VehicleWheel wheel in wheels)
            center += transform.InverseTransformPoint(wheel.transform.position);
        center /= Mathf.Max(1, wheels.Count);

        // Forward is local -X, so local X is the position along the bus and local Z the side.
        var used = new HashSet<VehicleWheel>();
        foreach (VehicleWheel wheel in wheels)
        {
            if (used.Contains(wheel))
                continue;
            used.Add(wheel);

            Vector3 local = transform.InverseTransformPoint(wheel.transform.position);
            bool isRight = local.z > center.z;
            VehicleWheel partner = null;
            float closestGap = float.MaxValue;
            foreach (VehicleWheel other in wheels)
            {
                if (used.Contains(other))
                    continue;
                Vector3 otherLocal = transform.InverseTransformPoint(other.transform.position);
                if ((otherLocal.z > center.z) == isRight)
                    continue;
                float gap = Mathf.Abs(otherLocal.x - local.x);
                if (gap < closestGap)
                {
                    closestGap = gap;
                    partner = other;
                }
            }

            if (partner != null)
            {
                used.Add(partner);
                axles.Add(new[] { wheel, partner });
            }
            else
            {
                axles.Add(new[] { wheel });
            }
        }
    }

    // All grip comes from VehicleWheel's tire forces. The hull box and the wheel bump-stop
    // capsules are only there to stop the bus going through things; if one of them brushes
    // the ground or a wall, default friction would drag the bus back or pull it to that side.
    private void MakeBodyCollidersFrictionless()
    {
        PhysicsMaterial frictionless = new PhysicsMaterial("VehicleBodyFrictionless")
        {
            staticFriction = 0f,
            dynamicFriction = 0f,
            bounciness = 0f,
            frictionCombine = PhysicsMaterialCombine.Minimum,
            bounceCombine = PhysicsMaterialCombine.Minimum,
        };

        foreach (Collider bodyCollider in GetComponentsInChildren<Collider>(true))
        {
            if (bodyCollider is CharacterController)
                continue;
            bodyCollider.sharedMaterial = frictionless;
        }
    }

    // Center of mass exactly between the wheels (so the springs hold it level and equal
    // left/right pushes don't make it pull), centerOfMassAboveAxles above them.
    // Worked out in world space and checked against where the physics engine actually put
    // it: the bus is scaled 0.5 and Rigidbody.centerOfMass doesn't take that scale the way
    // Transform local space does - a local-space value landed twice as far from the model's
    // off-center pivot, out past the left wheels, and the bus sat tipped onto them.
    public Vector3 DriverEyePosition => driverEye != null ? driverEye.position
        : driverSeat != null ? driverSeat.position + transform.up * 0.75f : transform.position;
    // The way the bus faces (its model's front is local -X).
    public Quaternion FrontRotation => Quaternion.LookRotation(-transform.right, transform.up);

    public bool IsDriverSeatCollider(Collider candidate) =>
        candidate != null && (candidate == driverSeatCollider || candidate == steeringWheelCollider);

    // The hull is now thin walls, floor, roof and seats; Unity's automatic inertia from those
    // would treat the bus as a hollow shell and change how it rolls and turns. Use a solid box
    // of the hull's size instead, as when the hull was one box collider.
    private void SetSolidHullInertia()
    {
        if (hullExtents == null)
            return;

        Vector3 size = Vector3.Scale(hullExtents.size, transform.lossyScale);
        size = new Vector3(Mathf.Abs(size.x), Mathf.Abs(size.y), Mathf.Abs(size.z));
        float m = body.mass / 12f;
        body.inertiaTensor = new Vector3(
            m * (size.y * size.y + size.z * size.z),
            m * (size.x * size.x + size.z * size.z),
            m * (size.x * size.x + size.y * size.y));
        body.inertiaTensorRotation = Quaternion.identity;
    }

    private void PlaceCenterOfMass()
    {
        if (allWheels == null)
            return;

        Vector3 wheelCentroid = Vector3.zero;
        int wheelCount = 0;
        foreach (VehicleWheel wheel in allWheels)
        {
            if (wheel == null)
                continue;
            wheelCentroid += wheel.transform.position;
            wheelCount++;
        }
        if (wheelCount == 0)
            return;

        wheelCentroid /= wheelCount;
        Vector3 target = wheelCentroid + transform.up * centerOfMassAboveAxles;

        body.centerOfMass = Quaternion.Inverse(transform.rotation) * (target - transform.position);
        Vector3 miss = target - body.worldCenterOfMass;
        if (miss.sqrMagnitude > 0.0001f)
        {
            // This Unity version reads centerOfMass in scaled local space after all.
            body.centerOfMass = transform.InverseTransformPoint(target);
            miss = target - body.worldCenterOfMass;
            if (miss.sqrMagnitude > 0.0001f)
                Debug.LogWarning($"[Vehicle] Center of mass landed {miss.magnitude:F2} m from the wheels' midpoint - the bus may lean.");
        }
    }

    private void ApplySuspensionSettings()
    {
        appliedFrequency = suspensionFrequency;
        appliedDamping = suspensionDamping;
        if (allWheels == null)
            return;

        int wheelCount = 0;
        foreach (VehicleWheel wheel in allWheels)
        {
            if (wheel != null)
                wheelCount++;
        }

        float massShare = body.mass / Mathf.Max(1, wheelCount);
        foreach (VehicleWheel wheel in allWheels)
        {
            if (wheel != null)
                wheel.ConfigureSuspension(massShare, suspensionFrequency, suspensionDamping);
        }
    }

    // Anti-roll bar per axle: when one side's spring is squeezed more than the other's, push
    // that side up and the other down, which resists body lean without stiffening the ride
    // over bumps that hit both wheels together.
    private void ApplyAntiRollBars(float massShare)
    {
        float omega = 2f * Mathf.PI * Mathf.Max(0.1f, suspensionFrequency);
        float barStiffness = massShare * omega * omega * antiRollStiffness;
        Vector3 hullUp = body.rotation * Vector3.up;

        foreach (VehicleWheel[] axle in allAxles)
        {
            if (axle.Length != 2)
                continue;

            VehicleWheel a = axle[0];
            VehicleWheel b = axle[1];
            float barForce = (a.Compression - b.Compression) * barStiffness;
            if (a.IsGrounded)
                body.AddForceAtPosition(hullUp * barForce, a.SuspensionAnchor, ForceMode.Force);
            if (b.IsGrounded)
                body.AddForceAtPosition(hullUp * -barForce, b.SuspensionAnchor, ForceMode.Force);
        }
    }

    // Safety net only - the springs keep the bus level in normal driving. Past maxSafeTilt
    // (a crash, a curb at speed) a torque pulls it back upright so it can't roll over.
    private void PreventRollover()
    {
        Vector3 hullUp = body.rotation * Vector3.up;
        float tilt = Vector3.Angle(hullUp, Vector3.up);
        if (tilt <= maxSafeTilt)
            return;

        Vector3 axis = Vector3.Cross(hullUp, Vector3.up);
        if (axis.sqrMagnitude < 0.0001f)
            return;

        float correction = (tilt - maxSafeTilt) * Mathf.Deg2Rad * 20f;
        body.AddTorque(axis.normalized * correction, ForceMode.Acceleration);
    }

    private void KeepOnGround(int groundedCount, int wheelCount)
    {
        PreventRollover();

        if (groundedCount * 2 < wheelCount)
            body.AddForce(Physics.gravity * (airborneGravityMultiplier - 1f), ForceMode.Acceleration);

        Vector3 velocity = body.linearVelocity;
        if (velocity.y > maxUpwardSpeed)
        {
            velocity.y = maxUpwardSpeed;
            body.linearVelocity = velocity;
        }
    }
}
