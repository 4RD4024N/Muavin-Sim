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
public partial class Vehicle : Interactable
{
    public const ulong UnoccupiedSentinel = ulong.MaxValue;

    [Header("Engine & gearbox (drive force comes from here, through the driven wheels)")]
    [SerializeField] private VehicleDrivetrain drivetrain = new VehicleDrivetrain();

    [Header("Driving")]
    [SerializeField] private float brakeForce = 60000f;    // newtons, shared by all wheels (a bus: from its mass, Awake)
    private const float BusBrakeDeceleration = 5.5f;       // m/s², a coach's full service brake, empty
    [SerializeField] private float handbrakeForce = 40000f; // the dash's handbrake lever (DashPanel)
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
    // The lock left at the reference speed (maxSpeed): a coach keeps most of it, a fast car very little.
    [SerializeField, Range(0.05f, 1f)] private float highSpeedSteerShare = 0.7f;
    // Speed-sensitive steering: the lock a held key reaches is cut so the turn it makes stays
    // under this sideways acceleration (m/s²) - full lock manoeuvring at a walk, a few degrees
    // at motorway speed, where a full turn of the old lock threw the bus (or a car) about.
    // (Set here, not in the prefabs: 3 m/s² cut the lock too hard at speed, then 5 - now 8.)
    private float steerLateralAccel = 8f;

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
    // Gravity multiplier once most wheels have been off the ground for 0.4 s, so a bump or crash
    // can't leave the bus floating (KeepOnGround).
    [SerializeField] private float airborneGravityMultiplier = 3f;
    // Cap on the speed off the road (along the hull's up): the suspension never needs more
    // than this, so anything faster comes from a collision shove and gets cut off. Climbing a
    // grade doesn't count - that's along the road (KeepOnGround).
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
    // No limiter by default: the engine, the gearing and the air decide how fast it goes. Only a
    // flat tire or a weak engine hold it back - or the dash's speed limiter, switched on.
    public const float LimiterKmh = 100f;
    private float TopSpeed => Mathf.Min(Mathf.Min(tires != null && tires.AnyFlat ? tires.FlatSpeedCap : float.MaxValue,
                                        engine != null ? engine.TopSpeedCap : float.MaxValue),
                                        cabin.Limiter ? LimiterKmh / 3.6f : float.MaxValue);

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

    // The front (crew) and rear (passenger) doors, each on its own switch on the dash
    // (DashPanel). Open at the start: passengers board at the terminal.
    private readonly NetworkVariable<bool> frontDoorOpen = new NetworkVariable<bool>(
        true,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<bool> rearDoorOpen = new NetworkVariable<bool>(
        true,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    public bool FrontDoorOpen => frontDoorOpen.Value;
    public bool RearDoorOpen => rearDoorOpen.Value;
    // Either one open: the door interlock holds the bus.
    public bool DoorsOpen => interior != null && (frontDoorOpen.Value || rearDoorOpen.Value);
    // The door passengers get on and off by: the middle one, or the front one on a bus that
    // has no other.
    public bool PassengerDoorOpen => interior != null && !interior.HasRearDoor ? frontDoorOpen.Value : rearDoorOpen.Value;
    public float LoadMass { get; private set; } // kg added by passengers and bags
    public float TotalMass => body != null ? body.mass : 0f;

    private float emptyMass;
    private float nextLoadCheck;
    private BusInterior interior;

    // Engine state for the sound on every peer (the driver's machine simulates it).
    private readonly NetworkVariable<float> netEngineRpm = new NetworkVariable<float>(
        0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    // Turn signals (Z, X) / hazards (the dash's switch), the horn (K held), the retarder stage (mouse wheel, J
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
    // Added from the dev tools (P), 100 at a time: horsepower (the torque curve scaled so the
    // peak power rises by as much) and torque (Nm across the whole rev range).
    private readonly NetworkVariable<short> netExtraHp = new NetworkVariable<short>(
        0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<short> netExtraTorque = new NetworkVariable<short>(
        0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    public int ExtraHp => netExtraHp.Value;
    public int ExtraTorque => netExtraTorque.Value;
    // The engine's own horsepower (a bus's with its engine tune).
    public float BaseHorsepower => car != null ? car.Spec.Horsepower : Spec.horsepower * Mods.PowerFactor;
    public float Horsepower => BaseHorsepower + netExtraHp.Value;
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
        engineOn.Value = true; // carried over running, on the road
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
        engineOn.Value = false;
        NetworkObject.ChangeOwnership(NetworkManager.ServerClientId);
    }
    public BusCatalog.Spec Spec => BusCatalog.Get(netBusModel.Value);

    // --- A car (Car) rather than a bus ---
    private Car car;
    public bool IsCar => car != null;
    public Car Car => car;

    // The hull as a box in the world - its middle, its front (local -X), its right (local +Z)
    // and half its length and width - for the traffic to keep clear of; false without one.
    public bool HullBox(out Vector3 center, out Vector3 forward, out Vector3 right, out float halfLength, out float halfWidth)
    {
        Transform t = hullExtents != null ? hullExtents.transform : transform;
        forward = -t.right;
        right = t.forward;
        if (hullExtents == null)
        {
            center = transform.position;
            halfLength = IsCar ? 2.3f : 6.7f;
            halfWidth = IsCar ? 0.95f : 1.27f;
            return false;
        }
        Vector3 scale = t.lossyScale;
        center = t.TransformPoint(hullExtents.center);
        halfLength = Mathf.Abs(hullExtents.size.x * scale.x) * 0.5f;
        halfWidth = Mathf.Abs(hullExtents.size.z * scale.z) * 0.5f;
        return true;
    }

    // A bump from outside (a traffic car run into - TrafficManager, on the server): 'impulse'
    // (N·s) at 'point', given to the body on the machine that drives it.
    public void Knock(Vector3 impulse, Vector3 point)
    {
        if (SimulatesLocally)
            body.AddForceAtPosition(impulse, point, ForceMode.Impulse);
        else if (IsServer && IsSpawned)
            KnockRpc(impulse, WorldOrigin.ToRoute(point));
    }

    [Rpc(SendTo.Owner)]
    private void KnockRpc(Vector3 impulse, Vector3 inRoute)
    {
        if (SimulatesLocally)
            body.AddForceAtPosition(impulse, WorldOrigin.ToWorld(inRoute), ForceMode.Impulse);
    }
    // How it sounds and whether it's battery-driven: the car's own, or the bus's (BusCatalog).
    public BusCatalog.Voice Voice => car != null ? car.Spec.Voice : Spec.voice;
    public bool IsElectric => car == null && Spec.electric;
    // The engine's speed for its sound, which is made from a bus diesel's recording: a car's
    // revs laid over the bus engine's range (its voice pitches the whole of it up).
    private const float SoundIdle = 600f, SoundRedline = 2050f;
    public float SoundIdleRpm => car != null ? SoundIdle : IdleRpm;
    public float SoundRedlineRpm => car != null ? SoundRedline : RedlineRpm;
    public float SoundRpm => car == null ? EngineRpm
        : EngineRpm < 1f ? 0f : Mathf.LerpUnclamped(SoundIdle, SoundRedline, Mathf.InverseLerp(IdleRpm, RedlineRpm, EngineRpm));

    // The bus in service (not a car), for everything that runs the trip around it.
    public static Vehicle ServiceBus
    {
        get
        {
            Vehicle any = null;
            foreach (Vehicle vehicle in All)
            {
                if (vehicle == null || vehicle.IsCar || !vehicle.isActiveAndEnabled)
                    continue;
                if (vehicle.IsSpawned)
                    return vehicle;
                any ??= vehicle;
            }
            return any;
        }
    }

    // A part of the bus in service (its fuel, engine, tires, cabin, radio...), or null - never
    // a parked bus's (a bus swapped out of service still stands there with all of its parts).
    public static T OnServiceBus<T>() where T : Component
    {
        Vehicle bus = ServiceBus;
        if (bus == null)
            return null;
        // Looked up once per bus (HUD and prompts ask every frame), again when the bus changes.
        if (PartCache<T>.bus != bus || PartCache<T>.part == null)
        {
            PartCache<T>.bus = bus;
            PartCache<T>.part = bus.GetComponentInChildren<T>();
        }
        return PartCache<T>.part;
    }

    private static class PartCache<T> where T : Component
    {
        public static Vehicle bus;
        public static T part;
    }

    // A car's weight-bearing numbers in place of the bus's (Car.Profiles).
    private void ApplyCarTuning()
    {
        Car.Profile spec = car.Spec;
        drivetrain.ApplyCar(spec);
        brakeForce = spec.BrakeForce;
        handbrakeForce = spec.BrakeForce * 0.5f;
        doorBrakeForce = 0f;
        massPerPassenger = 0f;
        massPerBag = 0f;
        maxSpeed = 45f; // the steering's reference: at 160 km/h a fifth of the lock is left
        highSpeedSteerShare = 0.2f;
        steerLateralAccel = 14f; // a car corners harder than a bus; at speed a held key still turns it in firmly
        reverseMaxSpeed = 10f;
        dragArea = spec.DragArea;
        rollingResistance = 0.012f;
        maxSteerAngle = spec.MaxSteerAngle;
        steerSpeed = 140f;
        steerInRate = 2.6f;
        steerOutRate = 3.6f;
        steerRateRise = 8f;
        steerLag = 0.06f;
        steeringWheelRatio = 14f;
        tireFriction = spec.TireFriction;
        steeredWheelGrip = 1.15f;
        lateralGrip = 0.9f;
        differentialLock = 0f;
        suspensionFrequency = spec.SuspensionFrequency;
        suspensionDamping = 0.7f; // a sports car's firm dampers: a shift or a stab of throttle settles at once, no bob
        // The tires' forces at the ground: braking really loads the front, power the rear, a bend
        // the outside wheels - and the load-sensitive tires feel it (the weight transfer is the
        // handling). Along, the suspension's links take more than half of the pitch (a
        // performance car's anti-dive and anti-squat): the load still moves, the body barely
        // squats - with ~0.5 g of drive at 200 km/h it bobbed on every shift and throttle change.
        pitchTransfer = 0.4f;
        rollTransfer = 1f;
        // A road car's roll: about 2.5-3° a g, its bars a third to a half of the roll stiffness
        // (they were five times that, standing in for forces raised off the ground), its center
        // of mass about 0.53 m up.
        antiRollStiffness = 0.5f;
        centerOfMassAboveAxles = 0.22f;
        retarderStages = 0;
        retarderMaxForce = 0f;
        // Past its peak a car's tire slides on with less grip (a drift holds) - a bus's doesn't.
        foreach (VehicleWheel wheel in allWheels)
        {
            if (wheel != null)
                wheel.SlideGripShare = 0.72f;
        }
    }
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

    public void ServerDevAddPower(int horsepower, int torque)
    {
        if (!IsServer)
            return;
        netExtraHp.Value = (short)Mathf.Clamp(netExtraHp.Value + horsepower, 50 - Mathf.RoundToInt(BaseHorsepower), 3000);
        netExtraTorque.Value = (short)Mathf.Clamp(netExtraTorque.Value + torque, -3000, 5000);
    }

    // The cabin lights' switch on the dash: automatic (on after dark), on, off.
    public enum CabinLightMode : byte { Auto, On, Off }
    private readonly NetworkVariable<byte> netCabinLights = new NetworkVariable<byte>(
        0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    private CabinLightMode cabinLights;

    // The rest of the dash's switches and knobs (DashPanel): the wipers, the ambient strip, the
    // climate (set temperature, fan, recirculation), the two cab windows, the light switch, the
    // fog lamps, the demister, the washer and the ASR / ESP. One owner-written int, like the other
    // driver controls.
    public struct CabinSettings
    {
        public const int TempMin = 16, TempMax = 28, FanMax = 5;
        public byte Wipers;       // 0 off, 1 automatic (in rain or snow), 2 on
        public bool AmbientOff;   // the LED strip
        public bool Recirculate;  // the climate takes no outside air
        public bool WindowLeft;   // the driver's window down
        public bool WindowRight;  // the one across the cab, by the front door, down
        public int Temperature;   // set point, °C, TempMin..TempMax
        public int Fan;           // 0 (climate off)..FanMax
        public int Lights;        // the light switch: 0 off, 1 parking lamps, 2 dipped beam, 3 automatic
        public bool FogFront;     // the front fog lamps
        public bool FogRear;      // the rear fog lamp
        public bool Defrost;      // the windscreen demister (WindscreenFilm)
        public bool AsrOff;       // traction control switched off
        public bool EspOff;       // stability control switched off
        public bool Washing;      // the washer squirting (a few seconds from its button)
        public bool Limiter;      // the speed limiter (LimiterKmh)
        public bool Kneel;        // air suspension lowered while standing
        public bool ReadingLights; // the passengers' reading lamps
        public bool Visor;        // the driver's sun visor down

        public const int LightsOff = 0, LightsPark = 1, LightsDipped = 2, LightsAuto = 3;

        public static CabinSettings Default => new CabinSettings { Wipers = 1, Temperature = 22, Fan = 2, Lights = LightsAuto };

        public int Pack() => (Wipers & 3) | (AmbientOff ? 1 << 2 : 0) | (Recirculate ? 1 << 3 : 0)
            | (WindowLeft ? 1 << 4 : 0) | (WindowRight ? 1 << 5 : 0)
            | ((Mathf.Clamp(Temperature, TempMin, TempMax) - TempMin) & 15) << 6 | (Mathf.Clamp(Fan, 0, FanMax) & 7) << 10
            | (Lights & 3) << 13 | (FogFront ? 1 << 15 : 0) | (FogRear ? 1 << 16 : 0) | (Defrost ? 1 << 17 : 0)
            | (AsrOff ? 1 << 18 : 0) | (EspOff ? 1 << 19 : 0) | (Washing ? 1 << 20 : 0)
            | (Limiter ? 1 << 21 : 0) | (Kneel ? 1 << 22 : 0) | (ReadingLights ? 1 << 23 : 0) | (Visor ? 1 << 24 : 0);

        public static CabinSettings Unpack(int value) => new CabinSettings
        {
            Wipers = (byte)(value & 3),
            AmbientOff = (value & 1 << 2) != 0,
            Recirculate = (value & 1 << 3) != 0,
            WindowLeft = (value & 1 << 4) != 0,
            WindowRight = (value & 1 << 5) != 0,
            Temperature = TempMin + (value >> 6 & 15),
            Fan = value >> 10 & 7,
            Lights = value >> 13 & 3,
            FogFront = (value & 1 << 15) != 0,
            FogRear = (value & 1 << 16) != 0,
            Defrost = (value & 1 << 17) != 0,
            AsrOff = (value & 1 << 18) != 0,
            EspOff = (value & 1 << 19) != 0,
            Washing = (value & 1 << 20) != 0,
            Limiter = (value & 1 << 21) != 0,
            Kneel = (value & 1 << 22) != 0,
            ReadingLights = (value & 1 << 23) != 0,
            Visor = (value & 1 << 24) != 0,
        };
    }
    // Server-written: the start button asks (RequestEngineServerRpc); off whenever the driver
    // gets up, and when the engine dies (a fault, an empty tank) - it has to be started again.
    private readonly NetworkVariable<bool> engineOn = new NetworkVariable<bool>(
        false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<byte> netAssist = new NetworkVariable<byte>(
        0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    private float asrUntil, espUntil;
    private float washUntil;
    private bool wasDrivenHere;
    private float nextEngineHint;
    private float wheelbase = 6f;
    // The wheel-speed tire model (TireModel.Advanced): each wheel's turning inertia, and the
    // engine's, which the driven wheels carry through the gearbox while the clutch is closed.
    [Header("Wheel-speed tire model")]
    [SerializeField] private float wheelInertia = 30f;   // kg·m², a wheel with its tire and brake drum
    [SerializeField] private float engineInertia = 1.2f; // kg·m², crank and flywheel (eased: a full real one made pulling away feel sluggish next to the classic model)
    // The driven wheels' tread speed, for the wheels, the engine note and the tire noise on the
    // other peers (the ground speed while the classic model runs).
    private readonly NetworkVariable<float> netDrivenSpin = new NetworkVariable<float>(
        0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    private readonly HashSet<VehicleWheel> drivenSet = new HashSet<VehicleWheel>();
    private bool spinModelOn;
    private float remoteSpin;

    // How much the driven wheels are spinning (or locked) against the road: 0 rolling, 1 badly.
    public float DrivenWheelSlip
    {
        get
        {
            if (SimulatesLocally)
            {
                if (!spinModelOn)
                    return 0f;
                float most = 0f;
                foreach (VehicleWheel wheel in drivenSet)
                {
                    if (wheel != null && wheel.IsGrounded)
                        most = Mathf.Max(most, Mathf.Abs(wheel.Slip));
                }
                return Mathf.Clamp01(most);
            }
            float ground = netForwardSpeed.Value;
            return Mathf.Clamp01(Mathf.Abs(netDrivenSpin.Value - ground) / Mathf.Max(2f, Mathf.Abs(ground)));
        }
    }

    // What its tires are doing, for their sound (TireSoundMixer) and marks (BusSkid): the hardest
    // worked wheel's slip over its grip (1: the peak) and how fast its patch rubs the road, how
    // hard that wheel is pressed down (1: its share), and how many wheels are past their grip.
    // Worked out on the driver's machine, sent to the others packed in one value.
    public struct TireSound
    {
        public float Slip, SlipSpeed, Load;
        public int Sliding;
        public bool Placed;     // Where is known (the driver's machine)
        public Vector3 Where;   // that wheel, on the vehicle (its local space)
    }

    private readonly NetworkVariable<uint> netTireSound = new NetworkVariable<uint>(
        0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

    public TireSound Tires
    {
        get
        {
            var sound = new TireSound();
            if (!SimulatesLocally)
            {
                uint packed = netTireSound.Value;
                sound.Slip = (packed & 0xFF) / 255f * 4f;
                sound.SlipSpeed = ((packed >> 8) & 0xFF) / 8f;
                sound.Load = ((packed >> 16) & 0xFF) / 100f;
                sound.Sliding = (int)(packed >> 24);
                return sound;
            }
            if (!spinModelOn || allWheels == null)
                return sound;
            float loudest = -1f;
            foreach (VehicleWheel wheel in allWheels)
            {
                if (wheel == null)
                    continue;
                if (wheel.CombinedSlip > 1f)
                    sound.Sliding++;
                // The wheel to hear: the one rubbing hardest past its grip.
                float worked = wheel.CombinedSlip * (0.3f + wheel.SlipSpeed);
                if (worked > loudest)
                {
                    loudest = worked;
                    sound.Slip = wheel.CombinedSlip;
                    sound.SlipSpeed = wheel.SlipSpeed;
                    sound.Load = wheel.LoadShare;
                    sound.Placed = true;
                    sound.Where = transform.InverseTransformPoint(wheel.transform.position);
                }
            }
            return sound;
        }
    }

    private static uint Pack(TireSound sound) =>
        (uint)Mathf.Clamp(Mathf.RoundToInt(sound.Slip / 4f * 255f), 0, 255)
        | (uint)Mathf.Clamp(Mathf.RoundToInt(sound.SlipSpeed * 8f), 0, 255) << 8
        | (uint)Mathf.Clamp(Mathf.RoundToInt(sound.Load * 100f), 0, 255) << 16
        | (uint)Mathf.Clamp(sound.Sliding, 0, 255) << 24;

    // How hard the tires are sliding, 0-1 (the marks on the others' machines).
    public float TireSlide => Mathf.Clamp01((Tires.Slip - 1f) / 1.5f);

    // This machine works out its physics (its tires' own slides are real here).
    public bool SimulatedHere => SimulatesLocally;

    [Header("ASR / ESP")]
    [SerializeField] private float espYawGain = 3f;          // 1/s: how hard it pulls a sliding bus straight
    [SerializeField] private float espThrottleShare = 0.35f; // what's left of the engine while it steps in
    [SerializeField] private float espBrakeShare = 0.12f;    // of full braking, while it steps in
    private readonly NetworkVariable<int> netCabin = new NetworkVariable<int>(
        CabinSettings.Default.Pack(), NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    private CabinSettings cabin = CabinSettings.Default;
    private Signal signal;
    private bool hornHeld;
    private float hornUntil, flashUntil; // a blast / a flash from the dash's stalk and rocker, timed
    private float kneelAmount;           // how far the suspension has gone down (m), eased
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
    // A car's handbrake held (Space): the rear wheels locked to throw the tail out - not the
    // parking brake on the console (handbrake), which holds all four.
    private bool carHandbrakeHeld;
    private const float CarHandbrakeLateral = 0.3f; // a locked rear tire's share of its sideways grip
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
    public CabinSettings Cabin => SimulatesLocally ? cabin : CabinSettings.Unpack(netCabin.Value);
    // The driver is looking at a knob on the dash: the mouse wheel turns it, not the retarder
    // (PlayerController).
    public bool DashScrollCaptured { get; set; }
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
    // The cab's steering wheel (the stalks hang off its column - DashPanel).
    public Transform SteeringWheelTransform => steeringWheel;
    // The engine runs once started with the dash's start button (DashPanel), someone at the wheel.
    public bool EngineRunning => IsOccupied && engineOn.Value && !EngineDead;
    public bool EngineSwitchedOn => engineOn.Value;
    // The traction / stability control stepping in just now (their lamps flash).
    public bool AsrIntervening => SimulatesLocally ? Time.time < asrUntil : (netAssist.Value & 1) != 0;
    public bool EspIntervening => SimulatesLocally ? Time.time < espUntil : (netAssist.Value & 2) != 0;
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
    // A car's: what the engine asked of each driven wheel before its differential held it to the
    // tire's grip - more than the tire can take is a wheel spinning up (ASR, the tail stepping out).
    private readonly Dictionary<VehicleWheel, float> driveAsked = new Dictionary<VehicleWheel, float>();

    public bool IsOccupied => driverClientId.Value != UnoccupiedSentinel;

    // This machine's camera close enough to see the cab (its gauges, switches): what's only
    // there to be looked at in it is left alone otherwise. Worked out once a frame.
    private const float CabinViewDistance = 14f;
    private int cameraNearFrame = -1;
    private bool cameraNear;
    public bool CameraNear
    {
        get
        {
            if (cameraNearFrame != Time.frameCount)
            {
                cameraNearFrame = Time.frameCount;
                Camera view = Camera.main;
                cameraNear = view != null && (view.transform.position - transform.position).sqrMagnitude < CabinViewDistance * CabinViewDistance;
            }
            return cameraNear;
        }
    }
    public ulong DriverClientId => driverClientId.Value;
    public bool IsDrivenByLocalPlayer => IsOccupied && NetworkManager.Singleton != null && driverClientId.Value == NetworkManager.Singleton.LocalClientId;

    private void Awake()
    {
        BusExhaust.AddExtras(gameObject); // also on a bus spawned after the scene loaded
        body = GetComponent<Rigidbody>();
        interior = GetComponent<BusInterior>();
        car = GetComponent<Car>();
        if (car != null)
        {
            ApplyCarTuning();
            // Its own gauges and centre console (Cluster_<id>, Console_<id>).
            if (GetComponent<BusTelemetry>() == null)
                gameObject.AddComponent<BusTelemetry>();
            if (GetComponent<InstrumentCluster>() == null)
                gameObject.AddComponent<InstrumentCluster>();
            if (GetComponent<DashPanel>() == null)
                gameObject.AddComponent<DashPanel>();
        }
        else if (body != null)
        {
            // A coach's service brake: about 0.55 g empty (less loaded - the passengers and bags
            // add weight, not brake), against a car's ~1.3 g at the tires' grip. The prefab's
            // fixed force gave an empty bus three quarters of a car's stop.
            brakeForce = body.mass * BusBrakeDeceleration;
            handbrakeForce = brakeForce * 0.6f;
            // The front tires' extra grip propped up the old sideways model (the bus wouldn't
            // turn); with the slip-angle tires a little more up front is all a coach needs.
            steeredWheelGrip = 1.25f;
            // The tires' forces at the ground, as they are: braking loads the front, a bend the
            // outside wheels, and the body dives and leans with it (the tires stepped finely
            // enough no longer need the forces raised toward the center of mass to stay steady).
            // Along, a coach's air suspension links take a fifth of the pitch (anti-dive/squat).
            pitchTransfer = 0.8f;
            rollTransfer = 1f;
            antiRollStiffness = 2.1f;
        }
        // The dash's switch panels and the cabin's climate, on every bus (also one spawned later).
        if (interior != null && GetComponent<DashPanel>() == null)
            gameObject.AddComponent<DashPanel>();
        if (interior != null && GetComponent<BusClimate>() == null)
            gameObject.AddComponent<BusClimate>();
        if (interior != null && GetComponent<WindscreenFilm>() == null)
            gameObject.AddComponent<WindscreenFilm>();
        // Its own instrument cluster (InstrumentCluster), fed by BusTelemetry.
        if (interior != null && GetComponent<BusTelemetry>() == null)
            gameObject.AddComponent<BusTelemetry>();
        if (interior != null && GetComponent<InstrumentCluster>() == null)
            gameObject.AddComponent<InstrumentCluster>();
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
        MeasureWheelbase();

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
        frontDoorOpen.OnValueChanged += HandleDoorsChanged;
        rearDoorOpen.OnValueChanged += HandleDoorsChanged;
        HandleDoorsChanged(false, false);
        if (car == null)
        {
            netBusModel.OnValueChanged += HandleBusModelChanged;
            if (IsServer)
                netBusModel.Value = (byte)Fleet.Active; // the host's bus
            HandleBusModelChanged(netBusModel.Value, netBusModel.Value);
        }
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
        engineOn.Value = false;
        if (NetworkObject.OwnerClientId != NetworkManager.ServerClientId)
            NetworkObject.ChangeOwnership(NetworkManager.ServerClientId);
    }

    public override void OnNetworkDespawn()
    {
        if (NetworkManager != null)
            NetworkManager.OnClientDisconnectCallback -= HandleClientLeft;
        frontDoorOpen.OnValueChanged -= HandleDoorsChanged;
        rearDoorOpen.OnValueChanged -= HandleDoorsChanged;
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
        cabin = CabinSettings.Unpack(netCabin.Value);
        ResetWheelSpin(); // rolling with the road, as the last owner had it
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
        bool reachable = car != null
            ? Vector3.Distance(player != null ? player.transform.position : seat, seat) <= 3.5f
            : player != null && player.InsideBusByPosition && Vector3.Distance(player.transform.position, seat) <= 3f;
        if (player == null || !reachable)
            return;
        NetworkObject.ChangeOwnership(requesterId);
        driverClientId.Value = requesterId;
        // A car without its console model (no start button to press) starts as it's got into.
        if (car != null && ClusterModels.ConsoleFor(bodyModel) == null)
            engineOn.Value = true;
    }

    // Driver keys, same raw-keyboard style as the P/T menu toggles: Q toggles road laying,
    // Shift/Ctrl shift up/down (switching the gearbox to manual), M back to automatic,
    // C sets/cancels cruise control at the current speed. The doors, the handbrake, the
    // hazards, the lights inside and the climate are switches on the dash (DashPanel).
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
        ServerWatchEngine();

        // Sat down at the wheel with the engine off: where the start button is.
        bool drivenHere = IsDrivenByLocalPlayer;
        if (drivenHere && !wasDrivenHere && !engineOn.Value)
            TripHud.Toast(car != null ? "Motor kapalı - orta konsoldaki START tuşuna bak, sol tıkla."
                : "Motor kapalı - çalıştırmak için paneldeki MARŞ tuşuna bak, sol tıkla.");
        if (drivenHere && !wasDrivenHere && car != null)
            TripHud.Toast("Drift: Space el freni (arka tekerler). Gazla kaydırmak için konsoldan ASR ve ESP'yi kapat.");
        wasDrivenHere = drivenHere;

        Keyboard keyboard = Keyboard.current;
        if (!drivenHere || keyboard == null)
            return;
        if (!engineOn.Value && keyboard.wKey.isPressed && Time.time >= nextEngineHint && !UiFocus.GameInputBlocked)
        {
            nextEngineHint = Time.time + 6f;
            TripHud.Toast("Motor çalışmıyor - paneldeki MARŞ tuşu (eski otobüslerde kontak anahtarı).");
        }

        // A menu or a text field has the keys (and the scroll wheel): the controls are let go.
        if (UiFocus.GameInputBlocked)
        {
            hornHeld = false;
            flashHeld = false;
            carHandbrakeHeld = false;
        }
        else
            ReadDriverKeys(keyboard);
        UpdateSignalsAndSync();
    }

    private void ReadDriverKeys(Keyboard keyboard)
    {
        carHandbrakeHeld = car != null && keyboard.spaceKey.isPressed;
        if (keyboard.qKey.wasPressedThisFrame)
            RequestToggleRoadServerRpc();
        // Shift/Ctrl: a car's run through neutral and reverse as well; a bus's only up and down
        // the forward gears - its neutral and reverse are the lever's (DashPanel).
        bool up = keyboard.leftShiftKey.wasPressedThisFrame || keyboard.rightShiftKey.wasPressedThisFrame;
        bool down = keyboard.leftCtrlKey.wasPressedThisFrame || keyboard.rightCtrlKey.wasPressedThisFrame;
        if (car != null)
        {
            if (up)
                drivetrain.ShiftUp();
            if (down)
                drivetrain.ShiftDown();
        }
        else if (up || down)
        {
            if (drivetrain.Gear <= 0)
                TripHud.Toast("Boş ve geri vites için koltuğun sağındaki vites kolunu kullan (sol tık basılı tut, sürükle).");
            else
                drivetrain.ShiftWithinDrive(up ? 1 : -1);
        }
        if (keyboard.mKey.wasPressedThisFrame)
            drivetrain.SetAutomatic();
        if (keyboard.cKey.wasPressedThisFrame)
            ToggleCruise();

        if (keyboard.zKey.wasPressedThisFrame)
            SetSignal(signal == Signal.Left ? Signal.Off : Signal.Left);
        if (keyboard.xKey.wasPressedThisFrame)
            SetSignal(signal == Signal.Right ? Signal.Off : Signal.Right);
        hornHeld = keyboard.kKey.isPressed || Time.time < hornUntil;
        if (keyboard.uKey.wasPressedThisFrame)
            highBeam = !highBeam;
        flashHeld = keyboard.yKey.isPressed || Time.time < flashUntil;

        // Retarder stalk: wheel down pulls it a stage further, up eases it, J throws it off
        // (not while the wheel turns a knob on the dash, or zooms the view with the right button).
        float scroll = Mouse.current != null && !DashScrollCaptured && !PlayerController.ZoomHeld ? Mouse.current.scroll.ReadValue().y : 0f;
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
            cabin.Washing = Time.time < washUntil;
            int packed = cabin.Pack();
            if (netCabin.Value != packed)
                netCabin.Value = packed;
            byte assist = (byte)((Time.time < asrUntil ? 1 : 0) | (Time.time < espUntil ? 2 : 0));
            if (netAssist.Value != assist)
                netAssist.Value = assist;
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

    // --- The dash's switches (DashPanel, clicked by the driver - this machine drives) ---
    public void DriverToggleHandbrake()
    {
        if (IsDrivenByLocalPlayer)
            handbrake = !handbrake;
    }

    public void DriverToggleHazard()
    {
        if (IsDrivenByLocalPlayer)
            SetSignal(signal == Signal.Hazard ? Signal.Off : Signal.Hazard);
    }

    public void DriverCycleCabinLights()
    {
        if (IsDrivenByLocalPlayer)
            cabinLights = (CabinLightMode)(((int)cabinLights + 1) % 3);
    }

    public void DriverSetCabin(CabinSettings settings)
    {
        if (IsDrivenByLocalPlayer)
            cabin = settings;
    }

    // The D/N/R lever a notch: +1 back toward D, -1 forward toward R. False when it won't go
    // (already at the end, or reverse while still rolling).
    public bool DriverSelectGear(int step) => IsDrivenByLocalPlayer && drivetrain.Select(step);

    public bool StandingStill => drivetrain.Standing;

    public void DriverToggleEngine()
    {
        if (IsDrivenByLocalPlayer)
            RequestEngineServerRpc();
    }

    // The cruise stalk's end button: hold this speed / let go.
    public void DriverToggleCruise()
    {
        if (IsDrivenByLocalPlayer)
            ToggleCruise();
    }

    // The stalk's up / down: the held speed by 'deltaKmh'; with it off, it holds the speed now.
    public void DriverAdjustCruise(float deltaKmh)
    {
        if (!IsDrivenByLocalPlayer)
            return;
        if (cruiseSpeed <= 0f)
        {
            ToggleCruise();
            return;
        }
        cruiseSpeed = Mathf.Max(cruiseMinSpeed, cruiseSpeed + deltaKmh / 3.6f);
    }

    // The indicator stalk: the signal on that side, or off again when it was already on.
    public void DriverSetSignal(Signal value)
    {
        if (IsDrivenByLocalPlayer)
            SetSignal(signal == value ? Signal.Off : value);
    }

    // The stalk pulled: a flash of the high beam.
    public void DriverFlash()
    {
        if (IsDrivenByLocalPlayer)
            flashUntil = Time.time + 0.5f;
    }

    // The dash's air-horn rocker: a long blast.
    public void DriverAirHorn()
    {
        if (IsDrivenByLocalPlayer)
            hornUntil = Time.time + 1.1f;
    }

    // The washer's button: a few seconds of squirting (the wipers come on with it - BusWipers).
    public void DriverWash()
    {
        if (IsDrivenByLocalPlayer)
            washUntil = Time.time + 2.5f;
    }

    public void DriverToggleDoor(bool front)
    {
        if (IsDrivenByLocalPlayer)
            RequestToggleDoorServerRpc(front);
    }

    // Retarder force available at a speed (N, before the stage): its power limits it high up,
    // the slowing rotor low down.
    private float RetarderAvailable(float speed) =>
        Mathf.Min(retarderMaxForce, retarderMaxPowerKw * 1000f / Mathf.Max(1f, speed)) * Mathf.InverseLerp(1.5f, 6f, speed);

    private void ToggleCruise()
    {
        if (cruiseSpeed > 0f || ForwardSpeed < cruiseMinSpeed || drivetrain.Gear <= 0)
        {
            CancelCruise();
            return;
        }
        cruiseSpeed = ForwardSpeed;
        cruiseThrottle = Mathf.Clamp01(accelerator > 0.05f ? accelerator : 0.4f);
    }

    private void CancelCruise() => cruiseSpeed = 0f;

    [Rpc(SendTo.Server)]
    private void RequestToggleDoorServerRpc(bool front, RpcParams rpcParams = default)
    {
        if (driverClientId.Value != rpcParams.Receive.SenderClientId)
            return;
        NetworkVariable<bool> door = front || (interior != null && !interior.HasRearDoor) ? frontDoorOpen : rearDoorOpen;
        door.Value = !door.Value;
    }

    private void HandleDoorsChanged(bool previous, bool current)
    {
        if (interior != null)
            interior.ApplyDoors(frontDoorOpen.Value, rearDoorOpen.Value);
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
        engineOn.Value = false; // the driver switches it off getting up
        NetworkObject.ChangeOwnership(NetworkManager.ServerClientId);
    }

    // The start button: off -> on (if it can run), on -> off (standing, or nearly).
    [Rpc(SendTo.Server)]
    private void RequestEngineServerRpc(RpcParams rpcParams = default)
    {
        ulong sender = rpcParams.Receive.SenderClientId;
        if (driverClientId.Value != sender)
            return;
        if (engineOn.Value)
        {
            if (Mathf.Abs(netForwardSpeed.Value) > 3f)
            {
                EngineToastClientRpc("Seyir halindeyken motor kapatılmaz - önce dur.", RpcTarget.Single(sender, RpcTargetUse.Temp));
                return;
            }
            engineOn.Value = false;
            return;
        }
        if (fuel != null && fuel.Empty)
        {
            EngineToastClientRpc(Spec.electric ? "Batarya boş - çalışmıyor. Şarj gerekli (L: yardım)." : "Marş basıyor ama çalışmıyor: yakıt bitmiş (L: yakıt yardımı).", RpcTarget.Single(sender, RpcTargetUse.Temp));
            return;
        }
        if (engine != null && engine.Stalled)
        {
            EngineToastClientRpc("Motor arızalı - çalışmıyor. Motor kapağından tamir et.", RpcTarget.Single(sender, RpcTargetUse.Temp));
            return;
        }
        engineOn.Value = true;
    }

    [Rpc(SendTo.SpecifiedInParams)]
    private void EngineToastClientRpc(string message, RpcParams rpcParams) => TripHud.Toast(message);

    // Server: the engine died under way (a fault, the tank or battery empty) - it's off now and
    // wants the start button once it can run again.
    private void ServerWatchEngine()
    {
        if (!IsServer || !IsSpawned || !engineOn.Value || !EngineDead)
            return;
        engineOn.Value = false;
        if (IsOccupied)
            EngineToastClientRpc(fuel != null && fuel.Empty ? "Motor stop etti: yakıt bitti." : "Motor stop etti! Tamirden sonra paneldeki MARŞ ile çalıştır.",
                RpcTarget.Single(driverClientId.Value, RpcTargetUse.Temp));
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
            remoteSpin = Mathf.Lerp(remoteSpin, IsSpawned ? netDrivenSpin.Value : remoteSpeed, 1f - Mathf.Exp(-12f * dt));
            foreach (VehicleWheel wheel in allWheels)
            {
                if (wheel == null)
                    continue;
                wheel.SetRemoteState(drivenSet.Contains(wheel) ? remoteSpin : remoteSpeed, remoteSteer);
                wheel.UpdateVisual(hullForward, hullUp, dt);
            }
            return;
        }

        // Kneeling: the air suspension let down 6 cm while the bus stands (the dash's rocker),
        // back up as it moves off - eased, as the bags fill and empty.
        float kneelTarget = cabin.Kneel && Mathf.Abs(ForwardSpeed) < 1f ? 0.06f : 0f;
        kneelAmount = Mathf.MoveTowards(kneelAmount, kneelTarget, 0.04f * dt);
        foreach (VehicleWheel wheel in allWheels)
        {
            if (wheel != null)
                wheel.Kneel = kneelAmount;
        }
        lastPosition = transform.position;
        stepForce = Vector3.zero;
        stepTorque = Vector3.zero;
        UpdateLoadMass();
        bool spinModel = TireModel.Advanced;
        if (spinModel != spinModelOn)
        {
            spinModelOn = spinModel;
            ResetWheelSpin();
        }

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
        float lockAngle = maxSteerAngle * Mathf.Lerp(1f, highSpeedSteerShare, speedFactor);
        // At speed a held key turns the wheels as far as a bend at steerLateralAccel takes: the
        // path's own angle (wheelbase over radius) plus the front tires' slip angle at their peak
        // grip - a tire only pushes sideways running at an angle to where it's going, and without
        // that the wheels stopped at the bare geometric angle (2.5° at 100 km/h in a car) and the
        // tires never got near their grip.
        float speedSquared = forwardSpeed * forwardSpeed;
        if (speedSquared > 1f)
            lockAngle = Mathf.Min(lockAngle, Mathf.Atan(wheelbase * steerLateralAccel / speedSquared) * Mathf.Rad2Deg + TirePeakSlipAngle);
        float targetSteer = steerSmoothed * lockAngle;
        float steerRate = steerSpeed * Mathf.Lerp(1f, 0.45f, speedFactor);
        currentSteerAngle = Mathf.SmoothDamp(currentSteerAngle, targetSteer, ref steerVelocity, steerLag, steerRate, dt);

        // W is the gas pedal (the way the selector says: D forward, R back, N nothing), S only the
        // brake - it never picks reverse (that's the D/N/R lever's; a car's Ctrl standing too).
        // Gas against the way it's rolling (R picked while still rolling forward) brakes.
        float brake = 0f;
        accelerator = 0f;
        int gear = drivetrain.Gear;
        if (throttle < -0.05f)
        {
            brake = brakeForce * -throttle;
        }
        else if (throttle > 0.05f)
        {
            float direction = gear == -1 ? -1f : 1f;
            bool opposingMotion = gear != 0 && forwardSpeed * direction < -0.5f;
            if (opposingMotion)
            {
                brake = brakeForce * throttle;
            }
            else
            {
                float limit = gear == -1 ? reverseMaxSpeed : TopSpeed;
                accelerator = Mathf.Abs(forwardSpeed) < limit || gear == 0 ? throttle : 0f; // speed limiter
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
        if (cruiseSpeed > 0f && (!driving || throttle < -0.05f || handbrake || DoorsOpen || drivetrain.Gear <= 0))
            CancelCruise();

        if (handbrake && driving)
            brake = Mathf.Max(brake, handbrakeForce);
        if (DoorsOpen)
        {
            accelerator = 0f; // door interlock
            brake = Mathf.Max(brake, doorBrakeForce);
        }
        brakeAmount = Mathf.Clamp01(brake / Mathf.Max(1f, brakeForce));

        // The wheel-speed model: the engine turns with the driven wheels (a spinning wheel revs it).
        float engineSideSpeed = spinModelOn ? DrivenTreadSpeed(forwardSpeed) : forwardSpeed;
        // The pedal (not the hold-still brake or the doors'): the automatic box goes down early on it.
        drivetrain.BrakeInput = driving && throttle < -0.05f ? -throttle : 0f;
        float drive = drivetrain.Step(accelerator * (engine != null ? engine.PowerShare : 1f), driving && EngineRunning,
            engineSideSpeed, forwardSpeed, DriveWheelRadius, dt);
        float engineFactor = car != null ? 1f : Spec.PowerFactor * Mods.PowerFactor;
        float crank = drivetrain.Torque * engineFactor;
        if (crank > 1f && (netExtraHp.Value != 0 || netExtraTorque.Value != 0))
        {
            // The dev tools' extra horsepower and torque - the extra torque in the same share as
            // the engine's own gives now (eased throttle, boost, the dip through a shift, the
            // ramp after it): on the raw pedal it came and went in one step, a thousand Nm at
            // once at every shift and lift, and the body bobbed.
            float share = Mathf.Clamp01(drivetrain.Torque / Mathf.Max(1f, drivetrain.CurveTorque));
            float tuned = crank * Horsepower / Mathf.Max(1f, BaseHorsepower) + netExtraTorque.Value * engineFactor * share;
            drive *= engineFactor * Mathf.Max(0f, tuned) / crank;
        }
        else
            drive *= engineFactor;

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
            float drivenSpin = spinModelOn ? DrivenTreadSpeed(ForwardSpeed) : ForwardSpeed;
            if (Mathf.Abs(netDrivenSpin.Value - drivenSpin) > 0.1f)
                netDrivenSpin.Value = drivenSpin;
            // The tires' sound: sent when it's changed enough to hear (a slip past the grip moving,
            // or the rubbing speed), not every wobble of a gripping tire.
            TireSound tires = Tires;
            TireSound sent = new TireSound
            {
                Slip = (netTireSound.Value & 0xFF) / 255f * 4f,
                SlipSpeed = ((netTireSound.Value >> 8) & 0xFF) / 8f,
            };
            bool audible = tires.Slip > 0.5f || sent.Slip > 0.5f;
            if (audible && (Mathf.Abs(tires.Slip - sent.Slip) > 0.06f || Mathf.Abs(tires.SlipSpeed - sent.SlipSpeed) > 0.4f
                            || (tires.Slip <= 0.5f && sent.Slip > 0.5f)))
                netTireSound.Value = Pack(tires);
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
            // The tire's character (the wheel-speed model): a car's low, stiff tire peaks early
            // and builds its force in a short roll; a coach's tall one later and further.
            wheel.PeakSlipRatio = IsCar ? 0.1f : 0.13f;
            wheel.PeakSlipAngleDeg = TirePeakSlipAngle;
            wheel.LoadSensitivity = IsCar ? 0.13f : 0.08f;
            wheel.RelaxationLength = IsCar ? 0.35f : 0.65f;
            wheel.UpdateContact(body, hullForward, hullUp, currentSteerAngle, lateralGrip * Mathf.Lerp(0.8f, 1f, Mathf.InverseLerp(0.72f, 1f, road)), wheelFriction, massShare, dt);
            AddedForce(wheel.SuspensionForce, wheel.SuspensionAnchor);
            if (wheel.IsGrounded)
                groundedCount++;
        }

        ApplyAntiRollBars(massShare);

        // Step 2: engine force goes out through each driven axle's differential.
        driveShare.Clear();
        driveAsked.Clear();
        int drivenWheelCount = 0;
        foreach (VehicleWheel[] axle in drivenAxles)
            drivenWheelCount += axle.Length;
        float drivePerWheel = drive / Mathf.Max(1, drivenWheelCount);

        foreach (VehicleWheel[] axle in drivenAxles)
        {
            if (car != null && car.Spec.Drive == Car.Drive.All && drivenAxles.Count >= 2)
            {
                // Four-wheel drive: the front axle its share of the torque, the rest behind.
                bool front = axle[0].IsSteerable;
                float axleShare = front ? car.Spec.FrontShare : 1f - car.Spec.FrontShare;
                int axles = 0;
                foreach (VehicleWheel[] other in drivenAxles)
                {
                    if (other[0].IsSteerable == front)
                        axles++;
                }
                drivePerWheel = drive * axleShare / Mathf.Max(1, axles) / axle.Length;
            }
            if (car != null)
            {
                foreach (VehicleWheel wheel in axle)
                    driveAsked[wheel] = drivePerWheel;
            }
            if (axle.Length == 2 && spinModelOn)
            {
                // An open differential: the same torque to both sides - the one with less grip spins.
                // A car's limited-slip one sends some of it from the faster wheel to the slower
                // (a viscous lock on the speed difference, up to a 3:1 split) - the inside wheel
                // doesn't just flare up out of a bend.
                float transfer = 0f;
                if (car != null)
                {
                    float faster = axle[0].SurfaceSpeedOr(forwardSpeed) - axle[1].SurfaceSpeedOr(forwardSpeed);
                    float lock_ = BodyModel == "Car_Rally" ? 0.6f : 0.35f;
                    transfer = Mathf.Clamp(lock_ * faster * massShare / dt * 0.1f, -Mathf.Abs(drivePerWheel) * 0.5f, Mathf.Abs(drivePerWheel) * 0.5f);
                }
                driveShare[axle[0]] = drivePerWheel - transfer;
                driveShare[axle[1]] = drivePerWheel + transfer;
            }
            else if (axle.Length == 2)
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

        brake = Mathf.Max(brake, TractionAndStability(hullUp, hullForward, forwardSpeed, driving, groundedCount, wheelCount));

        // A car's handbrake: on the rear wheels only, past the anti-lock - locked, they slide.
        bool yanked = carHandbrakeHeld && driving;
        int rearCount = 0;
        foreach (VehicleWheel wheel in allWheels)
        {
            if (wheel != null && !wheel.IsSteerable)
                rearCount++;
        }
        // The dev tools' extra power: the pitch the drive puts in shrinks in proportion (as if
        // the car were built for it, all anti-squat) - two or three times the power at 200 km/h
        // is 1-2 g of drive, and every shift and lift bobbed the body or reared the nose up.
        float pitchNow = pitchTransfer * Mathf.Min(1f, BaseHorsepower / Mathf.Max(1f, Horsepower) * Mathf.Min(1f, 1f / (1f + netExtraTorque.Value / 800f)));
        foreach (VehicleWheel wheel in allWheels)
        {
            if (wheel == null)
                continue;

            driveShare.TryGetValue(wheel, out float wheelDrive);
            bool locked = yanked && !wheel.IsSteerable;
            float wheelBrake = brake / wheelCount + (locked ? handbrakeForce / Mathf.Max(1, rearCount) : 0f);
            if (spinModelOn)
            {
                bool drivenWheel = drivenSet.Contains(wheel);
                wheel.BeginTireStep(body, hullUp, wheelDrive, wheelBrake, massShare, SpinMass(wheel, drivenWheel),
                    drivenWheel && !cabin.AsrOff, !locked, pitchNow, rollTransfer);
            }
            else
            {
                if (locked && Mathf.Abs(wheel.ForwardSpeed) > 2f)
                    wheel.LateralScale *= CarHandbrakeLateral;
                wheel.ApplyTireForces(body, hullUp, wheelDrive, wheelBrake, massShare, dt, pitchNow, rollTransfer);
            }
        }
        if (spinModelOn && SolveTires(dt))
            asrUntil = Time.time + 0.4f;
        foreach (VehicleWheel wheel in allWheels)
            wheel?.UpdateVisual(hullForward, hullUp, dt);

        KeepOnGround(groundedCount, wheelCount);
    }

    // --- The tires, stepped finer than the physics ---
    //
    // A tire is far stiffer than anything else on the vehicle: a little slip and it pushes with
    // tonnes. Worked out once per physics step and held for the whole step, its force overshoots
    // - the slip it was answering is gone a fraction of the way in - and the next step swings it
    // back harder: the vehicle shakes itself apart, and the old way out was capping every force
    // to what just cancels its slip in one step (which also cut the grip short when the load
    // moved, and let a braked bus creep down a hill until the hold let go). Real simulators step
    // the tires at a kilohertz or so instead; so does this: TireSubsteps substeps a physics step,
    // the hull's speed and turn carried on between them by the tires' forces and everything else
    // pushing it this step (gravity, the springs, the anti-roll bars, the air - added up as they
    // go on, AddedForce), and the tires' total handed to the physics engine as one force and one
    // torque at the end - which then moves the hull just as the substeps did.
    private const int TireSubsteps = 10;
    private Vector3 stepForce, stepTorque; // this step's other forces on the hull (world, torque about the center of mass)

    private void AddedForce(Vector3 force, Vector3 point)
    {
        stepForce += force;
        stepTorque += Vector3.Cross(point - body.worldCenterOfMass, force);
    }

    // Returns whether the traction control cut the engine on any wheel.
    private bool SolveTires(float dt)
    {
        float h = dt / TireSubsteps;
        float mass = body.mass;
        Vector3 centerOfMass = body.worldCenterOfMass;
        Quaternion inertiaFrame = body.rotation * body.inertiaTensorRotation;
        Quaternion toInertia = Quaternion.Inverse(inertiaFrame);
        Vector3 inertia = body.inertiaTensor;
        Vector3 TurnFrom(Vector3 torque)
        {
            Vector3 local = toInertia * torque;
            return inertiaFrame * new Vector3(local.x / inertia.x, local.y / inertia.y, local.z / inertia.z);
        }

        Vector3 velocity = body.linearVelocity;
        Vector3 angular = body.angularVelocity;
        Vector3 acceleration = (body.useGravity ? Physics.gravity : Vector3.zero) + stepForce / mass;
        Vector3 turning = TurnFrom(stepTorque);
        Vector3 impulse = Vector3.zero, angularImpulse = Vector3.zero;
        for (int s = 0; s < TireSubsteps; s++)
        {
            Vector3 force = Vector3.zero, torque = Vector3.zero;
            foreach (VehicleWheel wheel in allWheels)
            {
                if (wheel == null)
                    continue;
                wheel.TireSubstep(velocity, angular, centerOfMass, h, out Vector3 wheelForce, out Vector3 wheelTorque);
                force += wheelForce;
                torque += wheelTorque;
            }
            velocity += (acceleration + force / mass) * h;
            angular += (turning + TurnFrom(torque)) * h;
            impulse += force * h;
            angularImpulse += torque * h;
        }
        body.AddForce(impulse / dt, ForceMode.Force);
        body.AddTorque(angularImpulse / dt, ForceMode.Force);

        bool cut = false;
        foreach (VehicleWheel wheel in allWheels)
        {
            if (wheel != null)
                cut |= wheel.EndTireStep();
        }
        return cut;
    }

    private float driveWheelRadius = 0.5f;
    private float DriveWheelRadius => driveWheelRadius;
    // Where the tires' sideways grip peaks: a car's low, stiff tire early, a coach's tall one later.
    private float TirePeakSlipAngle => IsCar ? 7f : 9f;

    // ASR: a driven wheel asked for more than its tire can take spins. With ASR on the engine is
    // held back to just what it can put down (and its lamp flashes); off, the spinning wheel
    // loses most of its sideways grip and pulls less - the tail steps out - except setting off
    // slowly in deep snow, where a spinning wheel digs through and pulls a little more.
    // ESP: the bus turning faster than the steering asks (the tail sliding out) or sliding
    // sideways is pulled straight with the engine held back and a touch of the brakes; when it
    // pushes on wide, the engine is held back. Off, nothing steps in. Returns the brake it wants.
    private readonly List<VehicleWheel> spinning = new List<VehicleWheel>();

    private float TractionAndStability(Vector3 hullUp, Vector3 hullForward, float forwardSpeed, bool driving, int groundedCount, int wheelCount)
    {
        if (!driving)
            return 0f;
        CabinSettings settings = cabin;
        float road = WorldEnvironment.RoadGrip;

        spinning.Clear();
        if (accelerator > 0.05f && !spinModelOn) // the wheel-speed model has the real thing (VehicleWheel)
        {
            foreach (KeyValuePair<VehicleWheel, float> share in driveShare)
            {
                VehicleWheel wheel = share.Key;
                float asked = driveAsked.TryGetValue(wheel, out float askedOf) ? askedOf : share.Value;
                if (wheel != null && wheel.IsGrounded && Mathf.Abs(asked) > wheel.LongitudinalLimit * 1.02f)
                    spinning.Add(wheel);
            }
        }
        foreach (VehicleWheel wheel in spinning)
        {
            if (!settings.AsrOff)
            {
                driveShare[wheel] = Mathf.Sign(driveShare[wheel]) * wheel.LongitudinalLimit * 0.97f;
                asrUntil = Time.time + 0.4f;
            }
            else
            {
                bool digging = road < 0.6f && Mathf.Abs(forwardSpeed) < 3f;
                wheel.TractionScale = digging ? 1.12f : 0.8f;
                wheel.LateralScale = digging ? 0.8f : 0.45f;
                if (car != null && !digging && driveAsked.TryGetValue(wheel, out float asked))
                {
                    // The harder a car's tire is asked past its grip, the more of its sideways
                    // grip goes: a touch of throttle steps the tail out, full throttle swings it.
                    float over = Mathf.Abs(asked) / Mathf.Max(1f, wheel.LongitudinalLimit);
                    wheel.LateralScale = Mathf.Lerp(0.85f, 0.3f, Mathf.InverseLerp(1f, 2f, over));
                    wheel.TractionScale = 0.85f;
                }
            }
        }

        if (settings.EspOff || carHandbrakeHeld || Mathf.Abs(forwardSpeed) < 5f || groundedCount < wheelCount / 2)
            return 0f;
        Vector3 hullRight = Vector3.Cross(hullUp, hullForward);
        float sideways = Vector3.Dot(body.linearVelocity, hullRight);
        float yaw = Vector3.Dot(body.angularVelocity, hullUp);
        // What the steering asks for, no more than the road's grip can hold.
        float wanted = forwardSpeed * Mathf.Tan(currentSteerAngle * Mathf.Deg2Rad) / Mathf.Max(2f, wheelbase);
        float most = tireFriction * road * Physics.gravity.magnitude * 0.55f / Mathf.Max(1f, Mathf.Abs(forwardSpeed));
        wanted = Mathf.Clamp(wanted, -most, most);
        float error = yaw - wanted;
        float slip = Mathf.Atan2(sideways, Mathf.Abs(forwardSpeed)) * Mathf.Rad2Deg;
        bool oversteer = Mathf.Abs(yaw) > Mathf.Abs(wanted) && Mathf.Abs(error) > 0.08f + 0.2f * Mathf.Abs(wanted);
        bool understeer = Mathf.Abs(wanted) > Mathf.Abs(yaw) + 0.1f + 0.3f * Mathf.Abs(yaw);
        bool sliding = Mathf.Abs(slip) > 6f;
        if (!oversteer && !understeer && !sliding)
            return 0f;

        espUntil = Time.time + 0.5f;
        var drives = new List<VehicleWheel>(driveShare.Keys);
        foreach (VehicleWheel wheel in drives)
            driveShare[wheel] *= espThrottleShare;
        if (oversteer || sliding)
        {
            body.AddTorque(hullUp * (-error * espYawGain), ForceMode.Acceleration);
            return brakeForce * espBrakeShare;
        }
        return 0f;
    }

    // A wheel's turning inertia as a mass at its tread: its own, plus - a driven wheel, the clutch
    // closed - its share of the engine's through the gearbox.
    private float SpinMass(VehicleWheel wheel, bool driven)
    {
        float r = Mathf.Max(0.1f, wheel.Radius);
        float mass = wheelInertia / (r * r);
        // Off the gas the engine's inertia isn't carried (its drag and the driveline's slack let
        // the wheel go): a wheel spun up by too much power comes back to the road's speed at once
        // instead of spinning on for seconds.
        if (driven && drivenSet.Count > 0 && accelerator > 0.05f)
        {
            float ratio = drivetrain.CoupledRatio;
            mass += engineInertia * ratio * ratio / (r * r) / drivenSet.Count;
        }
        return mass;
    }

    // The driven wheels' average tread speed (the ground's, while they haven't been worked out).
    private float DrivenTreadSpeed(float ground)
    {
        float total = 0f;
        int count = 0;
        foreach (VehicleWheel wheel in drivenSet)
        {
            if (wheel == null)
                continue;
            total += wheel.SurfaceSpeedOr(ground);
            count++;
        }
        return count > 0 ? total / count : ground;
    }

    private void ResetWheelSpin()
    {
        if (allWheels == null)
            return;
        foreach (VehicleWheel wheel in allWheels)
            wheel?.ResetSpin();
    }

    // Front axle to driven axle, along the bus (for what yaw the steering asks for).
    private void MeasureWheelbase()
    {
        if (steerableWheels == null || steerableWheels.Length == 0 || drivenAxles.Count == 0)
            return;
        float front = 0f, rear = 0f;
        int frontCount = 0, rearCount = 0;
        foreach (VehicleWheel wheel in steerableWheels)
        {
            if (wheel == null)
                continue;
            front += transform.InverseTransformPoint(wheel.transform.position).x;
            frontCount++;
        }
        foreach (VehicleWheel[] axle in drivenAxles)
        {
            foreach (VehicleWheel wheel in axle)
            {
                rear += transform.InverseTransformPoint(wheel.transform.position).x;
                rearCount++;
            }
        }
        if (frontCount > 0 && rearCount > 0)
            wheelbase = Mathf.Max(2f, Mathf.Abs(rear / rearCount - front / frontCount) * Mathf.Abs(transform.lossyScale.x));
    }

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
        Vector3 resistance = -velocity / speed * (aero + rolling);
        body.AddForce(resistance);
        AddedForce(resistance, body.worldCenterOfMass);
        // A car's body presses it down as it goes faster (more for the coupe's spoiler): more
        // grip at speed, as the tires carry the extra load.
        if (car != null)
        {
            float liftArea = BodyModel == "Car_Coupe" ? 0.45f : BodyModel == "Car_Rally" ? 0.35f : 0.2f;
            Vector3 down = -transform.up * (0.5f * 1.225f * liftArea * speed * speed);
            body.AddForce(down);
            AddedForce(down, body.worldCenterOfMass);
        }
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

    // Pairs the driven wheels into left/right axles by their position along the bus: a bus's
    // non-steering ones; a car's front, rear or all (Car.Drive). Falls back to all wheels if
    // none are marked non-steering.
    private void BuildDrivenAxles()
    {
        drivenAxles.Clear();
        if (allWheels == null)
            return;

        Car.Drive layout = car != null ? car.Spec.Drive : Car.Drive.Rear;
        var driven = new List<VehicleWheel>();
        foreach (VehicleWheel wheel in allWheels)
        {
            if (wheel != null && (layout == Car.Drive.All || (layout == Car.Drive.Front) == wheel.IsSteerable))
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
        drivenSet.Clear();
        foreach (VehicleWheel[] axle in drivenAxles)
        {
            foreach (VehicleWheel wheel in axle)
                drivenSet.Add(wheel);
        }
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
            {
                body.AddForceAtPosition(hullUp * barForce, a.SuspensionAnchor, ForceMode.Force);
                AddedForce(hullUp * barForce, a.SuspensionAnchor);
            }
            if (b.IsGrounded)
            {
                body.AddForceAtPosition(hullUp * -barForce, b.SuspensionAnchor, ForceMode.Force);
                AddedForce(hullUp * -barForce, b.SuspensionAnchor);
            }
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

        // Heavier only once it's really been in the air a while (a crash, off a ledge) - not the
        // moment a crest at speed unloads the wheels, which slammed it back down and set it hopping.
        airborneFor = groundedCount * 2 < wheelCount ? airborneFor + Time.fixedDeltaTime : 0f;
        if (airborneFor > 0.4f)
            body.AddForce(Physics.gravity * (airborneGravityMultiplier - 1f), ForceMode.Acceleration);

        // The cap is on moving off the road (along the hull's up, the springs' way), not on rising
        // in the world: up a 3% grade at 150 km/h a car rises at 1.25 m/s, and capping the world's
        // up held it down into the road every step - it hopped, and flat out it stuck to the road.
        Vector3 velocity = body.linearVelocity;
        Vector3 hullUp = body.rotation * Vector3.up;
        float off = Vector3.Dot(velocity, hullUp);
        if (off > maxUpwardSpeed)
            body.linearVelocity = velocity - hullUp * (off - maxUpwardSpeed);
    }

    private float airborneFor;
}
