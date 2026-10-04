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
    [SerializeField] private float maxSpeed = 41.7f;       // reference speed (steering at speed, cruise) - not a limiter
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
    private BusFuel fuel;
    public VehicleWheel[] AllWheels => allWheels;
    private bool EngineDead => (engine != null && engine.Stalled) || (fuel != null && fuel.Empty);
    // No limiter: the engine, the gearing and the air decide how fast it goes. Only a flat tire
    // or a weak engine hold it back.
    private float TopSpeed => Mathf.Min(tires != null && tires.AnyFlat ? tires.FlatSpeedCap : float.MaxValue,
                                        engine != null ? engine.TopSpeedCap : float.MaxValue);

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
    // Turn signals / hazards (Z, X, B), the horn (K held), the retarder stage (mouse wheel, J
    // off) and the handbrake - for the lamps, sounds and stop rules on every peer.
    public enum Signal : byte { Off, Left, Right, Hazard }
    private readonly NetworkVariable<byte> netSignal = new NetworkVariable<byte>(
        0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    private readonly NetworkVariable<bool> netHorn = new NetworkVariable<bool>(
        false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    private readonly NetworkVariable<byte> netRetarder = new NetworkVariable<byte>(
        0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    private readonly NetworkVariable<bool> netRetarderActive = new NetworkVariable<bool>(
        false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    private bool retarderActive;
    private readonly NetworkVariable<bool> netHandbrake = new NetworkVariable<bool>(
        false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    // The headlights' main beam (U toggles) and the flasher (Y held, "selektör") - for the
    // lamps on every peer (BusExteriorLights).
    private readonly NetworkVariable<bool> netHighBeam = new NetworkVariable<bool>(
        false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    private readonly NetworkVariable<bool> netFlash = new NetworkVariable<bool>(
        false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    private bool highBeam;
    private bool flashHeld;
    // The engine's pull, scaled from the dev tools (P): 25% .. 300% of the bus's own.
    private readonly NetworkVariable<float> netPowerScale = new NetworkVariable<float>(
        1f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    public float PowerScale => netPowerScale.Value;
    // What's fitted to this bus (BusMods, from BusLivery on every peer): engine tune, suspension.
    public BusMods.Set Mods { get; set; }

    // The bus in service (a BusCatalog index): the host's pick (Fleet.Active), on every peer -
    // its power, top speed, seats, tank, comfort, reliability and luggage room are the game's.
    private readonly NetworkVariable<byte> netBusModel = new NetworkVariable<byte>(
        0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    public int BusModel => netBusModel.Value;
    // The model this bus body is built from (Assets/Models/busses/<bodyModel>.glb): a catalog
    // bus with another model borrows this body in its own paint (BusLook) until TripManager
    // swaps in its own (the bus prefabs).
    [SerializeField] private string bodyModel = "Bus_Big";
    public string BodyModel => bodyModel;

    // Server: 'client' at the wheel, no questions asked (the driver carried over to a bus swapped
    // in on the road - TripManager).
    public void ServerTakeDriver(ulong client)
    {
        if (!IsServer || IsOccupied)
            return;
        NetworkObject.ChangeOwnership(client);
        driverClientId.Value = client;
    }

    // While this machine has the bus: moving at 'speed' along it (m/s), and saying so - the next
    // owner carries on from netForwardSpeed (OnOwnershipChanged).
    public void ServerCarrySpeed(float speed)
    {
        if (!IsOwner)
            return;
        netForwardSpeed.Value = speed;
        if (body != null && !body.isKinematic)
            body.linearVelocity = (FrontRotation * Vector3.forward) * speed;
    }

    // Server: nobody at the wheel any more (before the bus is swapped for another).
    public void ServerForceExit()
    {
        if (!IsServer || driverClientId.Value == UnoccupiedSentinel)
            return;
        driverClientId.Value = UnoccupiedSentinel;
        NetworkObject.ChangeOwnership(NetworkManager.ServerClientId);
    }
    public BusCatalog.Spec Spec => BusCatalog.Get(netBusModel.Value);
    public static event System.Action<Vehicle> SpecChanged;

    public void ServerSetBusModel(int index)
    {
        if (IsServer)
            netBusModel.Value = (byte)Mathf.Clamp(index, 0, BusCatalog.All.Length - 1);
    }

    private void HandleBusModelChanged(byte previous, byte current)
    {
        BusLook.Apply(this, BusCatalog.Get(current));
        SpecChanged?.Invoke(this);
    }

    public void ServerDevScalePower(float factor)
    {
        if (IsServer)
            netPowerScale.Value = Mathf.Clamp(Mathf.Round(netPowerScale.Value * factor * 100f) / 100f, 0.25f, 3f);
    }

    // The cabin lights' switch (I at the wheel): automatic (on after dark), on, off.
    public enum CabinLightMode : byte { Auto, On, Off }
    private readonly NetworkVariable<byte> netCabinLights = new NetworkVariable<byte>(
        0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    private CabinLightMode cabinLights;
    private Signal signal;
    private bool hornHeld;
    private int retarderStage;
    private float retarderForce;
    private float signalPeakSteer; // how far the wheel went the signalled way (self-cancel)

    [Header("Retarder")]
    // A hydrodynamic retarder on the driveline, 5 stages: braking force without wearing the
    // brakes, strong at speed (up to its power), fading out below ~20 km/h. Scaled to the bus.
    [SerializeField] private int retarderStages = 5;
    [SerializeField] private float retarderMaxForce = 11000f; // N at the wheels
    [SerializeField] private float retarderMaxPowerKw = 220f;

    private readonly NetworkVariable<float> netBoost = new NetworkVariable<float>(
        0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    private readonly NetworkVariable<float> netAccelerator = new NetworkVariable<float>(
        0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    private readonly NetworkVariable<float> netBrake = new NetworkVariable<float>(
        0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    // The speed along the bus, from the machine that drives it. Worked out on the others from
    // how far the replicated body moved between physics steps, it read 0 whenever two steps
    // fell in one frame (the body only moves in Update there) - the speed and wheels stuttered.
    private readonly NetworkVariable<float> netForwardSpeed = new NetworkVariable<float>(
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
    // Turbo boost (bar): it sets how much of the torque curve the engine can make right now.
    public float TurboBoostBar => SimulatesLocally ? drivetrain.BoostBar : netBoost.Value;
    public float MaxBoostBar => drivetrain.MaxBoostBar;
    public float Accelerator => SimulatesLocally ? accelerator : netAccelerator.Value;
    // 0-1 share of full braking (service brake, handbrake or the parked-bus brake).
    public float BrakeAmount => SimulatesLocally ? brakeAmount : netBrake.Value;
    // Front wheel angle in degrees, positive to the right.
    public float SteerAngle => SimulatesLocally ? currentSteerAngle : netSteer.Value;
    // Current gear (-1 reverse); every change fires the shift hiss on all peers.
    public int Gear => SimulatesLocally ? drivetrain.Gear : netGear.Value;
    public bool Handbrake => SimulatesLocally ? handbrake : netHandbrake.Value;
    public Signal CurrentSignal => SimulatesLocally ? signal : (Signal)netSignal.Value;
    public bool Horn => SimulatesLocally ? hornHeld : netHorn.Value;
    public bool HighBeam => SimulatesLocally ? highBeam : netHighBeam.Value;
    public bool Flashing => SimulatesLocally ? flashHeld : netFlash.Value;
    public CabinLightMode CabinLights => SimulatesLocally ? cabinLights : (CabinLightMode)netCabinLights.Value;
    public int RetarderStage => SimulatesLocally ? retarderStage : netRetarder.Value;
    public int RetarderStages => retarderStages;
    // The retarder only holds the bus back off the throttle: set to a stage, it waits while the
    // driver is on the gas.
    public bool RetarderEngaged => SimulatesLocally ? retarderActive : netRetarderActive.Value;
    // How hard it's working (0-1), for its sound: from the stage and speed on every peer.
    public float RetarderLoad => !RetarderEngaged ? 0f
        : RetarderAvailable(Mathf.Abs(ForwardSpeed)) * RetarderStage / Mathf.Max(1, retarderStages) / Mathf.Max(1f, retarderMaxForce);
    // The engine's output right now (the driver's machine): for the fuel it burns.
    public float EnginePowerKw => drivetrain.PowerKw;
    public float EngineLoad => drivetrain.Torque / 1350f;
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
    private float remoteSteer; // the steering shown on a peer that doesn't drive
    // The keys are on/off: the wheel is turned in gradually (and back) - easing into the turn
    // rather than at full rate the moment a key goes down - then the front wheels follow it with
    // a little lag, slower the faster the bus goes.
    private float steerSmoothed;
    private float steerTurnRate;   // how fast the wheel is being turned now (lock per second)
    private float steerVelocity;
    [SerializeField] private float steerInRate = 1.5f;     // full lock from the keys in ~0.9 s
    [SerializeField] private float steerOutRate = 2.6f;    // back to straight a bit quicker
    [SerializeField] private float steerRateRise = 3.5f;   // how quickly the turning gets going (per s²)
    [SerializeField] private float steerLag = 0.12f;       // the wheels' smoothing (s)
    // Nobody at the wheel: a moving bus slows gently to a stop (not the parking brake slammed
    // on), then the parking brake comes on.
    [SerializeField, Range(0f, 1f)] private float unattendedBrakeShare = 0.18f;
    private float parkingBrake = 1f;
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
        BusExhaust.AddExtras(gameObject); // also on a bus spawned after the scene loaded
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
        fuel = GetComponent<BusFuel>();
        // People standing in it never push it (CharacterContacts drops those contacts).
        foreach (Collider part in GetComponentsInChildren<Collider>(true))
        {
            if (!part.isTrigger)
                CharacterContacts.RegisterVehicle(part);
        }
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
        netBusModel.OnValueChanged += HandleBusModelChanged;
        if (IsServer)
            netBusModel.Value = (byte)Fleet.Active; // the host's bus
        HandleBusModelChanged(netBusModel.Value, netBusModel.Value);
        driverClientId.OnValueChanged += HandleDriverChanged;
        ApplyDriverState(driverClientId.Value);
        if (IsServer)
            NetworkManager.OnClientDisconnectCallback += HandleClientLeft;
    }

    // Server: the driver left the game (or was removed) - the wheel is free, the bus the host's.
    private void HandleClientLeft(ulong clientId)
    {
        if (!IsSpawned || driverClientId.Value != clientId)
            return;
        driverClientId.Value = UnoccupiedSentinel;
        if (NetworkObject.OwnerClientId != NetworkManager.ServerClientId)
            NetworkObject.ChangeOwnership(NetworkManager.ServerClientId);
    }

    public override void OnNetworkDespawn()
    {
        if (NetworkManager != null)
            NetworkManager.OnClientDisconnectCallback -= HandleClientLeft;
        doorsOpen.OnValueChanged -= HandleDoorsChanged;
        driverClientId.OnValueChanged -= HandleDriverChanged;
        netBusModel.OnValueChanged -= HandleBusModelChanged;
        DisableLocalDrivingInput();

        // The scene's own bus taken out of service (TripManager.SwapBus) is only switched off on
        // the server: Netcode despawns it on clients (and on late joiners) but leaves it standing,
        // a ghost bus whose bays, hatches and tires the client's lookups would find instead of the
        // bus in service. Not when the whole game is ending (the scene reloads anyway).
        NetworkManager network = NetworkManager;
        if (NetworkObject.IsSceneObject == true && network != null && network.IsListening && !network.ShutdownInProgress)
        {
            gameObject.name = "Bus (parked)";
            gameObject.SetActive(false);
        }
    }

    // A client that joined after the scene's bus was taken out of service (swapped for another
    // one before it came in) never gets it spawned, nor despawned - it would stand there, a
    // ghost bus whose bays took the bags this player stowed (and drew them where nobody else
    // saw them). Once the client is in (its player spawned), an in-scene bus that isn't
    // spawned is switched off like the despawned one.
    private bool ParkIfGhost()
    {
        if (IsSpawned || NetworkObject == null || NetworkObject.IsSceneObject == false)
            return false;
        NetworkManager network = NetworkManager.Singleton;
        if (network == null || !network.IsListening || network.IsServer || !network.IsConnectedClient
            || network.LocalClient == null || network.LocalClient.PlayerObject == null)
            return false;
        gameObject.name = "Bus (parked)";
        gameObject.SetActive(false);
        return true;
    }

    protected override void OnOwnershipChanged(ulong previous, ulong current)
    {
        base.OnOwnershipChanged(previous, current);
        bool wasKinematic = body != null && body.isKinematic;
        ApplyPhysicsAuthority();
        if (IsOwner)
        {
            TakeOverDriverState();
            // The body was kinematic here (moved by the network), so it has no speed of its own:
            // carry on at the speed the last driver had it doing, not stop dead in the road
            // (a driver getting out or dropping out while it rolls, or one taking a rolling bus).
            if (wasKinematic && body != null && !body.isKinematic)
            {
                body.linearVelocity = (FrontRotation * Vector3.forward) * netForwardSpeed.Value;
                body.angularVelocity = Vector3.zero;
            }
        }
    }

    // The new owner (the server when a driver gets out, or a new driver's machine) carries on
    // from what everyone has been seeing: the signals (hazards left on stay on) and the
    // handbrake as they were; the horn released and the retarder off with nobody at the
    // controls. Written straight back so every peer agrees.
    private void TakeOverDriverState()
    {
        signal = (Signal)netSignal.Value;
        signalPeakSteer = 0f;
        handbrake = netHandbrake.Value;
        highBeam = netHighBeam.Value;
        cabinLights = (CabinLightMode)netCabinLights.Value;
        hornHeld = false;
        flashHeld = false;
        retarderStage = 0;
        retarderActive = false;
        if (!IsSpawned)
            return;
        if (netRetarderActive.Value)
            netRetarderActive.Value = false;
        if (netHorn.Value)
            netHorn.Value = false;
        if (netFlash.Value)
            netFlash.Value = false;
        if (netRetarder.Value != 0)
            netRetarder.Value = 0;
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
        // From the cab, beside the seat - not through the windscreen from outside.
        PlayerController player = PlayerController.OfClient(requesterId);
        Vector3 seat = driverSeatCollider != null ? driverSeatCollider.bounds.center : transform.position;
        if (player == null || !player.InsideBusByPosition || Vector3.Distance(player.transform.position, seat) > 3f)
            return;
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

    // --- Who and what rides in it ---
    // Other players, the passengers (on a client) and bags (where this machine doesn't simulate
    // them) are put in place here by the network, not moved by physics: to the bus's rigid body
    // on the machine driving it they'd be posts standing in its cabin, run into whenever an
    // update set one down a little into a seat or the floor - the bus jerked to a stop every so
    // often with another player aboard, standing or sitting. While one is inside the cabin the
    // bus doesn't feel it; outside it still does. The local player is never among them (they
    // walk on the bus's floor with their own controller).
    private Collider[] hullColliders;
    private readonly Dictionary<Collider, bool> riderIgnored = new Dictionary<Collider, bool>();
    private float nextRiderCheck;

    private void UpdateRiderCollisions()
    {
        if (interior == null || Time.time < nextRiderCheck)
            return;
        nextRiderCheck = Time.time + 0.2f;
        if (hullColliders == null)
        {
            var solid = new List<Collider>();
            foreach (Collider collider in GetComponentsInChildren<Collider>(true))
            {
                if (!collider.isTrigger)
                    solid.Add(collider);
            }
            hullColliders = solid.ToArray();
        }

        foreach (PlayerNetInfo player in PlayerNetInfo.All)
        {
            if (player != null && !player.IsOwner && player.TryGetComponent(out CharacterController body))
                SetRiderIgnored(body);
        }
        NetworkManager network = NetworkManager.Singleton;
        if (network != null && !network.IsServer) // the server walks them itself (and not in the cabin)
        {
            foreach (Passenger passenger in Passenger.All)
            {
                if (passenger != null && passenger.TryGetComponent(out CharacterController body))
                    SetRiderIgnored(body);
            }
        }
        foreach (BaggagePickup bag in BaggagePickup.All)
        {
            if (bag != null && bag.TryGetComponent(out Rigidbody bagBody) && bagBody.isKinematic && bag.TryGetComponent(out Collider bagCollider))
                SetRiderIgnored(bagCollider);
        }
    }

    private void SetRiderIgnored(Collider rider)
    {
        bool inside = rider.enabled && interior.Contains(rider.bounds.center);
        riderIgnored.TryGetValue(rider, out bool was);
        if (inside == was)
            return;
        foreach (Collider hull in hullColliders)
        {
            if (hull != null)
                Physics.IgnoreCollision(hull, rider, inside);
        }
        riderIgnored[rider] = inside;
    }

    private void Update()
    {
        if (ParkIfGhost())
            return;
        UpdateRiderCollisions();

        Keyboard keyboard = Keyboard.current;
        if (!IsDrivenByLocalPlayer || keyboard == null)
            return;

        // A menu or a text field has the keys (and the scroll wheel): the controls are let go.
        if (UiFocus.GameInputBlocked)
        {
            hornHeld = false;
            flashHeld = false;
        }
        else
            ReadDriverKeys(keyboard);
        UpdateSignalsAndSync();
    }

    private void ReadDriverKeys(Keyboard keyboard)
    {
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

        if (keyboard.zKey.wasPressedThisFrame)
            SetSignal(signal == Signal.Left ? Signal.Off : Signal.Left);
        if (keyboard.xKey.wasPressedThisFrame)
            SetSignal(signal == Signal.Right ? Signal.Off : Signal.Right);
        if (keyboard.bKey.wasPressedThisFrame)
            SetSignal(signal == Signal.Hazard ? Signal.Off : Signal.Hazard);
        hornHeld = keyboard.kKey.isPressed;
        if (keyboard.uKey.wasPressedThisFrame)
            highBeam = !highBeam;
        flashHeld = keyboard.yKey.isPressed;
        if (keyboard.iKey.wasPressedThisFrame)
        {
            cabinLights = (CabinLightMode)(((int)cabinLights + 1) % 3);
            TripHud.Toast(cabinLights == CabinLightMode.Auto ? "Kabin ışıkları: otomatik (karanlıkta yanar)"
                : cabinLights == CabinLightMode.On ? "Kabin ışıkları: açık" : "Kabin ışıkları: kapalı");
        }

        // Retarder stalk: wheel down pulls it a stage further, up eases it, J throws it off.
        float scroll = Mouse.current != null ? Mouse.current.scroll.ReadValue().y : 0f;
        if (scroll < -0.1f)
            retarderStage = Mathf.Min(retarderStages, retarderStage + 1);
        else if (scroll > 0.1f)
            retarderStage = Mathf.Max(0, retarderStage - 1);
        if (keyboard.jKey.wasPressedThisFrame)
            retarderStage = 0;
    }

    private void UpdateSignalsAndSync()
    {
        // A turn signal cancels itself once the wheel has turned that way and come back.
        if (signal == Signal.Left || signal == Signal.Right)
        {
            float toward = signal == Signal.Right ? currentSteerAngle : -currentSteerAngle;
            signalPeakSteer = Mathf.Max(signalPeakSteer, toward);
            if (signalPeakSteer > 12f && toward < 3f)
                SetSignal(Signal.Off);
        }

        if (IsSpawned && IsOwner)
        {
            if (netSignal.Value != (byte)signal)
                netSignal.Value = (byte)signal;
            if (netHorn.Value != hornHeld)
                netHorn.Value = hornHeld;
            if (netHighBeam.Value != highBeam)
                netHighBeam.Value = highBeam;
            if (netFlash.Value != flashHeld)
                netFlash.Value = flashHeld;
            if (netCabinLights.Value != (byte)cabinLights)
                netCabinLights.Value = (byte)cabinLights;
            if (netRetarder.Value != retarderStage)
                netRetarder.Value = (byte)retarderStage;
            if (netHandbrake.Value != handbrake)
                netHandbrake.Value = handbrake;
        }
    }

    private void SetSignal(Signal value)
    {
        signal = value;
        signalPeakSteer = 0f;
    }

    // Retarder force available at a speed (N, before the stage): its power limits it high up,
    // the slowing rotor low down.
    private float RetarderAvailable(float speed) =>
        Mathf.Min(retarderMaxForce, retarderMaxPowerKw * 1000f / Mathf.Max(1f, speed)) * Mathf.InverseLerp(1.5f, 6f, speed);

    private void ToggleCruise()
    {
        if (cruiseSpeed > 0f || ForwardSpeed < cruiseMinSpeed || drivetrain.Gear == -1)
        {
            CancelCruise();
            return;
        }
        cruiseSpeed = ForwardSpeed;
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
                    // The capsule's bottom just clear of the floor: sunk into the bus's
                    // colliders, the player's capsule would shove the moving bus (a jolt
                    // like a slammed brake).
                    float bottom = character != null ? character.center.y - character.height * 0.5f : 0f;
                    float skin = character != null ? character.skinWidth : 0.08f;
                    point = floor + up * (Mathf.Max(0f, -bottom) + skin + 0.05f);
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
        // The Move composite normalizes: A with W held came in as (-0.71, 0.71) - the throttle
        // cut the steering lock by 29% at any speed. Stretched back to the square.
        Vector2 value = context.ReadValue<Vector2>();
        float longest = Mathf.Max(Mathf.Abs(value.x), Mathf.Abs(value.y));
        driveInput = longest > 0.001f ? value / longest * Mathf.Min(1f, value.magnitude) : Vector2.zero;
    }

    private void OnExitPressed(InputAction.CallbackContext context)
    {
        if (UiFocus.GameInputBlocked)
            return;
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
            float remoteSpeed = IsSpawned ? netForwardSpeed.Value : Vector3.Dot(transform.position - lastPosition, hullForward) / dt;
            lastPosition = transform.position;
            ForwardSpeed = Mathf.Lerp(ForwardSpeed, remoteSpeed, 0.3f);
            // The front wheels turned as the driver turns them (the synced angle, eased between
            // network updates) - they used to stay straight on every other machine.
            remoteSteer = Mathf.Lerp(remoteSteer, netSteer.Value, 1f - Mathf.Exp(-12f * dt));
            foreach (VehicleWheel wheel in allWheels)
            {
                if (wheel == null)
                    continue;
                wheel.SetRemoteState(remoteSpeed, remoteSteer);
                wheel.UpdateVisual(hullForward, hullUp, dt);
            }
            return;
        }
        lastPosition = transform.position;
        UpdateLoadMass();

        bool driving = IsSpawned && IsOwner && IsOccupied;
        // Hands off the wheel and pedals while a menu is up (W held as it opened would keep going).
        bool handsOn = driving && !UiFocus.GameInputBlocked;
        float throttle = handsOn ? driveInput.y : 0f;
        float steerInput = handsOn ? driveInput.x : 0f;
        float forwardSpeed = Vector3.Dot(body.linearVelocity, hullForward);
        ForwardSpeed = forwardSpeed;

        // Slightly less steering lock at top speed so it doesn't snap around, but most of it
        // stays - cutting it hard made the bus stop turning as soon as you accelerated.
        float speedFactor = Mathf.Clamp01(Mathf.Abs(forwardSpeed) / maxSpeed);
        bool turningIn = Mathf.Abs(steerInput) > Mathf.Abs(steerSmoothed) && steerInput * steerSmoothed >= 0f;
        float maxRate = turningIn ? steerInRate : steerOutRate;
        // The rate wanted eases off near the target; the rate itself builds up gently (and
        // settles quicker), so the wheel starts turning softly instead of jumping.
        float wantedRate = Mathf.Clamp((steerInput - steerSmoothed) * 6f, -maxRate, maxRate);
        bool settling = Mathf.Abs(wantedRate) < Mathf.Abs(steerTurnRate) || wantedRate * steerTurnRate < 0f;
        steerTurnRate = Mathf.MoveTowards(steerTurnRate, wantedRate, steerRateRise * (settling ? 3f : 1f) * dt);
        steerSmoothed = Mathf.Clamp(steerSmoothed + steerTurnRate * dt, -1f, 1f);
        float targetSteer = steerSmoothed * maxSteerAngle * Mathf.Lerp(1f, 0.7f, speedFactor);
        float steerRate = steerSpeed * Mathf.Lerp(1f, 0.45f, speedFactor);
        currentSteerAngle = Mathf.SmoothDamp(currentSteerAngle, targetSteer, ref steerVelocity, steerLag, steerRate, dt);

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
        else if (driving && Mathf.Abs(forwardSpeed) < 0.3f)
        {
            brake = brakeForce; // standing with no pedal: held still
        }

        // Nobody driving: a gentle stop if it's still rolling, then the parking brake, both
        // brought on gradually.
        if (!driving)
        {
            if (parkingBrake <= 0f && Mathf.Abs(forwardSpeed) < 0.3f)
                parkingBrake = 1f; // got up with the bus already standing: it stays held
            float target = Mathf.Abs(forwardSpeed) < 1f ? 1f : unattendedBrakeShare;
            parkingBrake = Mathf.MoveTowards(parkingBrake, target, dt * (target > parkingBrake ? 0.9f : 2f));
            brake = Mathf.Max(brake, brakeForce * parkingBrake);
        }
        else
        {
            parkingBrake = 0f;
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
        drive *= netPowerScale.Value * Spec.PowerFactor * Mods.PowerFactor;

        // Retarder: holds the bus back through the driveline while off the throttle.
        // Off as soon as the gas pedal is touched (even when the limiter gives no throttle).
        retarderForce = 0f;
        retarderActive = driving && retarderStage > 0 && throttle <= 0.05f && accelerator < 0.05f;
        if (IsSpawned && IsOwner && netRetarderActive.Value != retarderActive)
            netRetarderActive.Value = retarderActive;
        if (retarderActive)
        {
            retarderForce = RetarderAvailable(Mathf.Abs(forwardSpeed)) * retarderStage / Mathf.Max(1, retarderStages);
            drive -= Mathf.Sign(forwardSpeed) * retarderForce;
            if (cruiseSpeed > 0f)
                CancelCruise();
        }
        if (IsSpawned && IsOwner)
        {
            if (Mathf.Abs(netEngineRpm.Value - drivetrain.Rpm) > 10f)
                netEngineRpm.Value = drivetrain.Rpm;
            if (Mathf.Abs(netBoost.Value - drivetrain.BoostBar) > 0.03f)
                netBoost.Value = drivetrain.BoostBar;
            if (Mathf.Abs(netAccelerator.Value - accelerator) > 0.05f)
                netAccelerator.Value = accelerator;
            if (Mathf.Abs(netBrake.Value - brakeAmount) > 0.05f)
                netBrake.Value = brakeAmount;
            if (netGear.Value != drivetrain.Gear)
                netGear.Value = drivetrain.Gear;
            if (Mathf.Abs(netForwardSpeed.Value - ForwardSpeed) > 0.05f)
                netForwardSpeed.Value = ForwardSpeed;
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

            // The road's grip (WorldEnvironment): wet a little less, packed snow and ice far less.
            float road = WorldEnvironment.RoadGrip;
            float wheelFriction = (wheel.IsSteerable ? tireFriction * steeredWheelGrip : tireFriction) * road;
            wheel.UpdateContact(body, hullForward, hullUp, currentSteerAngle, lateralGrip * Mathf.Lerp(0.8f, 1f, Mathf.InverseLerp(0.72f, 1f, road)), wheelFriction, massShare, dt);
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
        float barStiffness = massShare * omega * omega * antiRollStiffness * Mods.RollStiffness;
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
