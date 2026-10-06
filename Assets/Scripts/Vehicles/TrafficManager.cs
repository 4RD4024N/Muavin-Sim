using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

// Cars on the fixed route around the bus, both ways. The server drives them: each keeps to a
// lane (two each way: ours 3 m right and left of our carriageway's center line, the
// oncoming ones 17 and 23 m left), holds its own speed, keeps its distance from whatever is
// ahead in its lane - the bus included, so a bus stopped at a stop gets overtaken - and pulls
// out to pass slower traffic, back in when the way is clear. The bus is also checked where it
// really is (the route crosses itself in town, so a bus parked at the start sits on the road
// again 800 m on): a car whose way ahead runs into it stops behind it. Slower in town (the first
// km of the route). Only the stretch around the bus has cars: one gone far behind (or too
// far ahead) comes back somewhere ahead or behind.
//
// Drivers differ: each keeps its own following gap and lets its speed wander a little, slows
// for curves, signals a second or two before changing lanes and then eases across. Brake lamps
// light when they slow (day or night), the indicator on the side they're moving to blinks, and
// the body dips under braking, squats pulling away and leans in curves.
//
// Every peer gets the cars as a short list of states (model, color, direction, distance along
// the route, sideways offset, speed, lamps) a few times a second and moves them in between.
// Each car is a kinematic body with a box collider, so the bus hits them. The models are
// Assets/Models/vehicles/traffic/Traffic_*.glb (front +Z, origin at the bottom center,
// Wheel_* parts spin, "Car_Paint" takes the car's color); boxes without them.
//
// Not all of it is cars: a tractor pulling a hay trailer crawls along the slow lane (and gets
// passed), and an ambulance or a police car now and then comes through with its sirens on -
// fast in the fast lane, the beacons flashing red and blue, the siren wailing, and everyone
// ahead moving over for it. One that comes up behind the bus warns the driver; held up there,
// the passengers mind (TripManager).
public class TrafficManager : NetworkBehaviour
{
    // Order matters: the index is synced (Car.model). New ones go at the end.
    public enum Model : byte { Hatchback, Sedan, Wagon, SUV, Taxi, Van, Pickup, Minibus, BoxTruck, Semi, Tractor, Ambulance, PoliceCar }

    public static bool IsTruck(int model) => model == (int)Model.BoxTruck || model == (int)Model.Semi;
    // Rides soft and sounds like a diesel lorry.
    private static bool IsHeavy(int model) => model == (int)Model.Minibus || IsTruck(model) || model == (int)Model.Tractor;
    public static bool IsEmergency(int model) => model == (int)Model.Ambulance || model == (int)Model.PoliceCar;

    public struct Car : INetworkSerializable, System.IEquatable<Car>
    {
        public byte model;    // 255: no car in this slot
        public byte color;
        public sbyte direction; // +1 our way, -1 oncoming
        public float distance;  // along the route (its center line distances)
        public float lateral;   // + right of our carriageway's center line
        public float speed;     // m/s
        public byte flags;      // FlagBrake / FlagSignalLeft / FlagSignalRight
        public sbyte across;    // sideways speed in 2 cm/s steps (+ right), for peers to carry a lane change on between updates

        public bool Active => model != 255;
        public float LateralSpeed => across * 0.02f;

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref model);
            serializer.SerializeValue(ref color);
            serializer.SerializeValue(ref direction);
            serializer.SerializeValue(ref distance);
            serializer.SerializeValue(ref lateral);
            serializer.SerializeValue(ref speed);
            serializer.SerializeValue(ref flags);
            serializer.SerializeValue(ref across);
        }

        public bool Equals(Car other) => model == other.model && distance == other.distance && lateral == other.lateral && speed == other.speed && flags == other.flags && across == other.across;
    }

    // Length, width, height (m) of each model, for spacing and the placeholder boxes.
    private static readonly Vector3[] Sizes =
    {
        new Vector3(4.0f, 1.75f, 1.5f), new Vector3(4.6f, 1.8f, 1.48f), new Vector3(4.6f, 1.8f, 1.5f), new Vector3(4.5f, 1.85f, 1.68f),
        new Vector3(4.6f, 1.8f, 1.48f), new Vector3(4.4f, 1.85f, 1.85f), new Vector3(5.3f, 1.85f, 1.8f), new Vector3(6.0f, 2.0f, 2.5f),
        new Vector3(7.6f, 2.4f, 3.3f), new Vector3(16.5f, 2.5f, 4.0f),
        new Vector3(7.3f, 2.25f, 2.65f), new Vector3(6.0f, 2.1f, 2.7f), new Vector3(4.65f, 1.85f, 1.5f),
    };
    private static readonly float[] SpawnWeights = { 14f, 18f, 8f, 12f, 8f, 10f, 8f, 6f, 8f, 8f, 3f, 0.4f, 0.5f }; // ambulance, police: rare
    private static readonly Color[] Paints =
    {
        new Color(0.92f, 0.92f, 0.92f), new Color(0.7f, 0.71f, 0.73f), new Color(0.38f, 0.39f, 0.41f), new Color(0.08f, 0.08f, 0.09f),
        new Color(0.12f, 0.2f, 0.42f), new Color(0.55f, 0.08f, 0.07f), new Color(0.78f, 0.72f, 0.6f), new Color(0.18f, 0.32f, 0.22f),
    };

    public const byte FlagBrake = 1, FlagSignalLeft = 2, FlagSignalRight = 4, FlagSiren = 8;
    public const byte FlagFlash = 16, FlagHorn = 32; // a flash of the headlights, a toot of the horn
    private const byte LitFlash = 64;                // the headlights up bright (the flash's pattern)
    private const byte LitSirenRed = 16, LitBeacon = 32; // what the lamps show only, not synced
    // Red-red then blue-blue, a quick double flash each.
    public static bool SirenRedPhase(float time) => Mathf.Repeat(time, 0.8f) < 0.4f;
    [SerializeField, Range(0f, 1f)] private float sirenShare = 0.6f; // of the ambulances and police cars

    // Lanes, sideways from our carriageway's center line (+ right).
    private const float OurSlowLane = 3f, OurFastLane = -3f, OncomingFastLane = -17f, OncomingSlowLane = -23f;
    private const float BusHalfLength = 6.7f;

    [SerializeField] private GameObject[] models = new GameObject[10];
    [SerializeField] private int carCount = 24;
    [SerializeField] private float aheadDistance = 1500f;
    [SerializeField] private float behindDistance = 700f;
    [SerializeField] private float spawnClear = 400f; // never closer to the bus than this
    [SerializeField] private float townUntil = 16000f; // route meters of Ankara streets
    [SerializeField] private float syncInterval = 0.2f;

    private NetworkList<Car> cars;

    // Server: the cars as it drives them (copied to 'cars' every syncInterval), and what each
    // steers toward.
    private Car[] sim;
    private float[] desiredSpeed;
    private float[] targetLateral;
    private float[] stoppedFor; // seconds at a standstill: one stuck too long goes elsewhere
    // Each driver: their following gap (seconds), a slow drift in speed, the lane they're
    // signalling for and how long until they go, and how fast they're moving across.
    private float[] headway;
    private float[] drift;
    private float[] pendingLane;
    private float[] signalFor;
    private float[] lateralSpeed;
    private bool[] siren;          // an emergency vehicle on a call
    // Manners (server): seconds left of moving over to the right for a player who asked (horn or
    // flash from behind), of staying right after it, of a slow truck's "clear, go round" right
    // blinker, of a flash of the lights and of a toot; the wait before tooting again; how long
    // it's stood behind a player's vehicle; and whether it's flashed at someone's high beams.
    private float[] yieldFor, keepRightFor, courtesyFor, flashFor, hornFor, hornCooldown, blockedFor;
    private bool[] flashedAtBeam;
    private float[] heldUpByBus;   // seconds such a one has been stuck behind the bus
    private bool[] warnedBus;
    private const float GiveUpAfter = 40f;
    private float nextSync;

    // Every peer: the cars as built, and where it has them between updates.
    private class Shown
    {
        public GameObject root;
        // The model's lamps (renderer, material slot, which): head and tail lit at night and in
        // rain, the tail brighter braking, the indicators (split left/right) blinking.
        public List<(Renderer renderer, int slot, Lamp kind)> lamps = new List<(Renderer, int, Lamp)>();
        public Transform tilt;     // the model under the root, pitched and rolled with the ride
        public float pitch, roll;  // degrees, eased
        public float owed;         // time not yet moved through (a far car is moved every few steps)
        public float lastSpeed;
        public Vector3 lastHeading;
        public float lastLateral;
        public float netLateral, netLateralRaw; // the server's sideways place, carried on between updates
        public float lateralRate;               // sideways speed shown (eased)
        public byte litFlags = 255; // what the lamps last showed (brake, signals, blink phase)
        public float flashStart = -10f; // when its last flash of the headlights began (shown here)
        public bool honking;            // its horn flag as last seen
        public Rigidbody body;
        public Transform[] wheels;
        public float wheelRadius = 0.33f;
        public byte model, color;
        public float distance, lateral;
    }
    private enum Lamp { Head, Tail, IndicatorLeft, IndicatorRight, Beacon, SirenRed, SirenBlue }
    private readonly List<Shown> shown = new List<Shown>();
    // Model meshes with their lamp faces pulled out a few mm (they sat flush on the trim and
    // flickered) and the indicators split into left and right: made once per source mesh.
    private static readonly Dictionary<Mesh, (Mesh mesh, int leftSlot, int rightSlot)> lampMeshes = new Dictionary<Mesh, (Mesh, int, int)>();
    private Vehicle bus;
    private static readonly int GltfBaseColor = Shader.PropertyToID("baseColorFactor");
    private static readonly int UrpBaseColor = Shader.PropertyToID("_BaseColor");
    private static readonly int GltfEmissive = Shader.PropertyToID("emissiveFactor");

    public static TrafficManager Instance { get; private set; }

    // Lights on (dark or raining): the lamps glow, and the nearest few cars get real beams.
    [SerializeField] private int beamCount = 6;
    [SerializeField] private float beamRange = 150f;
    private bool lightsOn;
    private readonly List<Light> beams = new List<Light>();
    private float nextBeamPick;
    private bool closing; // the scene is going: nothing new gets made

    // Their sound: an engine and tire hum on the cars nearest the listener (trucks deeper),
    // pitched by speed - passing cars swish by with the Doppler shift.
    [SerializeField] private int voiceCount = 6;
    [SerializeField] private float voiceVolume = 0.55f;
    private readonly List<AudioSource> voices = new List<AudioSource>();
    private AudioClip carHum, truckHum;

    // Server, each step: the bus's hull in the world (its front is local -X).
    private Vector3 busCenter, busForward, busRight;
    private float busHalfLength, busHalfWidth;

    // Server, each step: every vehicle the players have in the world (the bus, the cars, a bus
    // parked at the terminal) as a box, for the traffic to keep clear of wherever it stands.
    private struct Obstacle
    {
        public Vehicle vehicle;
        public Vector3 center, forward, right, velocity;
        public float halfLength, halfWidth, reach;
    }

    // Where a player's driven vehicle is along the route (looked up a few times a second, each
    // with its own search hint): its distance, sideways place, and which way it's heading (+1
    // our way, -1 the oncoming way, 0 across or off the road).
    private class RouteSpot
    {
        public int hint;
        public float progress, lateral, nextLookup, nextWide;
        public int way;
        public byte signals; // horn 1, flash 2, as last seen
    }
    private readonly Dictionary<Vehicle, RouteSpot> spots = new Dictionary<Vehicle, RouteSpot>();
    private readonly List<Obstacle> obstacles = new List<Obstacle>();
    private readonly List<int> nearObstacles = new List<int>();

    private RoadGenerator Road => RoadGenerator.Instance != null && RoadGenerator.Instance.IsFixedRoute ? RoadGenerator.Instance : null;

    private void Awake()
    {
        cars = new NetworkList<Car>();
        Instance = this;
    }

    // The world's origin moved (WorldOrigin): every car shown here jumps with it - put there,
    // not driven there (a kinematic body "driven" kilometers would shove whatever it touched).
    private void OnWorldShifted(Vector3 delta)
    {
        foreach (Shown view in shown)
        {
            if (view.root == null)
                continue;
            view.root.transform.position += delta;
            if (view.body != null)
                view.body.position = view.root.transform.position;
        }
    }

    // Another route is the road: the cars on the old one are gone, new ones come on this one.
    private void OnRouteChanged()
    {
        if (!IsServer || sim == null)
            return;
        for (int i = 0; i < sim.Length; i++)
            sim[i] = new Car { model = 255 };
        nextSync = 0f;
    }

    public override void OnNetworkSpawn()
    {
        WorldOrigin.Shifted += OnWorldShifted;
        RouteSet.Changed += OnRouteChanged;
        if (IsServer)
        {
            desiredSpeed = new float[carCount];
            targetLateral = new float[carCount];
            stoppedFor = new float[carCount];
            headway = new float[carCount];
            drift = new float[carCount];
            pendingLane = new float[carCount];
            signalFor = new float[carCount];
            lateralSpeed = new float[carCount];
            siren = new bool[carCount];
            heldUpByBus = new float[carCount];
            warnedBus = new bool[carCount];
            yieldFor = new float[carCount];
            keepRightFor = new float[carCount];
            courtesyFor = new float[carCount];
            flashFor = new float[carCount];
            hornFor = new float[carCount];
            hornCooldown = new float[carCount];
            blockedFor = new float[carCount];
            flashedAtBeam = new bool[carCount];
            sim = new Car[carCount];
            for (int i = 0; i < carCount; i++)
                sim[i] = new Car { model = 255 };
            if (cars.Count == 0)
            {
                for (int i = 0; i < carCount; i++)
                    cars.Add(sim[i]);
            }
        }
    }

    public override void OnNetworkDespawn()
    {
        WorldOrigin.Shifted -= OnWorldShifted;
        RouteSet.Changed -= OnRouteChanged;
    }

    public override void OnDestroy()
    {
        WorldOrigin.Shifted -= OnWorldShifted;
        RouteSet.Changed -= OnRouteChanged;
        closing = true;
        foreach (Shown car in shown)
        {
            if (car.root != null)
                Destroy(car.root);
        }
        base.OnDestroy();
    }

    // --- Server: driving ---

    private void FixedUpdate()
    {
        if (IsServer && IsSpawned)
            Simulate(Time.fixedDeltaTime);
        if (IsSpawned)
            Show(Time.fixedDeltaTime);
    }

    private bool BusOnRoute(RoadGenerator road, out float progress, out float lateral, out float forwardSpeed)
    {
        progress = lateral = forwardSpeed = 0f;
        if (bus == null || !bus.isActiveAndEnabled) // gone, or the parked scene bus after a swap
            bus = Vehicle.ServiceBus;
        if (bus == null)
            return false;
        progress = road.ProgressAlong(bus.transform.position, out _);
        if (!road.SampleRoute(progress, out Vector3 center, out Vector3 direction))
            return false;
        Vector3 right = Vector3.Cross(Vector3.up, direction);
        lateral = Vector3.Dot(bus.transform.position - center, right);
        // Vehicle works its speed out on every peer (the server's body is kinematic while a
        // client drives); the bus's front is its local -X.
        forwardSpeed = bus.ForwardSpeed * Mathf.Sign(Vector3.Dot(-bus.transform.right, direction));

        BoxCollider hull = bus.GetComponent<BoxCollider>();
        busCenter = hull != null ? bus.transform.TransformPoint(hull.center) : bus.transform.position;
        busForward = -bus.transform.right;
        busRight = bus.transform.forward;
        busHalfLength = hull != null ? hull.size.x * 0.5f * bus.transform.lossyScale.x : BusHalfLength;
        busHalfWidth = hull != null ? hull.size.z * 0.5f * bus.transform.lossyScale.z : 1.3f;
        return true;
    }

    private void Simulate(float dt)
    {
        RoadGenerator road = Road;
        if (road == null || !BusOnRoute(road, out float busProgress, out float busLateral, out float busSpeed))
            return;

        GatherObstacles();
        ReactToPlayers(road);
        float length = road.RouteLength;
        for (int i = 0; i < sim.Length; i++)
        {
            Car car = sim[i];
            if (!car.Active)
            {
                if (TrySpawn(i, busProgress, length, out car))
                    sim[i] = car;
                continue;
            }

            // Gone out of the stretch around the bus (or off the route's ends): another one.
            // Along the route from the bus (+ ahead of it): ours may fall behind a while; the
            // oncoming ones go once they've passed it.
            float fromBus = car.distance - busProgress;
            float behindLimit = car.direction > 0 ? behindDistance + 100f : 300f;
            stoppedFor[i] = car.speed < 0.3f ? stoppedFor[i] + dt : 0f;
            if (fromBus < -behindLimit || fromBus > aheadDistance + 200f || car.distance < 20f || car.distance > length - 20f
                || stoppedFor[i] > GiveUpAfter)
            {
                car.model = 255;
                stoppedFor[i] = 0f;
                sim[i] = car;
                continue;
            }

            float halfLength = Sizes[car.model].x * 0.5f;
            bool isTruck = IsTruck(car.model);
            bool tractor = car.model == (byte)Model.Tractor;
            // Their own pace, wandering a few km/h over a minute or so, and no faster than the
            // curve ahead allows (about 2.5 m/s² sideways; trucks 2).
            float wanted = desiredSpeed[i] * (1f + 0.035f * Mathf.Sin(Time.time * 0.09f + drift[i]));
            wanted = Mathf.Min(wanted, CurveSpeed(road, car, isTruck ? 2f : 2.6f));
            // Slower on a slippery road (down to about two thirds on snow and ice).
            wanted *= Mathf.Lerp(0.65f, 1f, Mathf.InverseLerp(0.72f, 1f, WorldEnvironment.RoadGrip));
            // Through the toll our way slowly (TripManager), easing down over the 300 m before.
            TripManager trip = TripManager.Instance;
            if (trip != null && car.direction > 0 && trip.TollRouteDistance > 0f)
            {
                float toToll = trip.TollRouteDistance - car.distance;
                if (toToll > -15f && toToll < 300f)
                    wanted = Mathf.Min(wanted, Mathf.Lerp(trip.TollPassSpeed * 0.85f, wanted, Mathf.Clamp01(toToll / 300f)));
            }

            // Waving a player past: easing off a little.
            if (courtesyFor[i] > 0f)
                wanted = Mathf.Min(wanted, Mathf.Max(desiredSpeed[i] * 0.8f, desiredSpeed[i] - 2.5f));

            // What's ahead in this lane: other cars, and the bus.
            float gap = float.MaxValue, leaderSpeed = wanted;
            bool byPlayer = false; // what's closest is one of the players' vehicles
            for (int j = 0; j < sim.Length; j++)
            {
                Car other = sim[j];
                if (j == i || !other.Active || other.direction != car.direction || Mathf.Abs(other.lateral - car.lateral) > 2.6f)
                    continue;
                float g = (other.distance - car.distance) * car.direction - halfLength - Sizes[other.model].x * 0.5f;
                if (g > -1f && g < gap)
                {
                    gap = g;
                    leaderSpeed = other.speed;
                }
            }
            if (Mathf.Abs(busLateral - car.lateral) < 2.8f)
            {
                float g = (busProgress - car.distance) * car.direction - halfLength - busHalfLength;
                if (g > -1f && g < gap)
                {
                    gap = g;
                    leaderSpeed = Mathf.Max(0f, busSpeed * car.direction);
                    byPlayer = true;
                }
            }
            float incident = IncidentAhead(car, car.lateral, halfLength);
            if (incident < gap)
            {
                gap = incident;
                leaderSpeed = 0f;
                byPlayer = false;
            }
            // Any of the players' vehicles where it really stands (pulled in at the terminal or a
            // stop, across the lane pulling out, a car parked on the road): looking as far ahead
            // as this car needs to stop from its speed.
            float lookAhead = Mathf.Clamp(car.speed * car.speed / 8f + 20f, 30f, 130f);
            float blocked = ObstacleAhead(road, car, halfLength, Sizes[car.model].y * 0.5f, lookAhead, out float blockerSpeed);
            if (blocked < gap)
            {
                gap = blocked;
                leaderSpeed = blockerSpeed;
                byPlayer = true;
            }

            // Keep their gap (their own seconds behind, at least 6 m), easing in behind.
            float safeGap = 6f + car.speed * headway[i];
            float target = wanted;
            if (gap < safeGap * 2.5f)
                target = Mathf.Min(wanted, Mathf.Lerp(0f, leaderSpeed, Mathf.InverseLerp(4f, safeGap, gap)) + Mathf.Max(0f, gap - safeGap) * 0.3f);
            if (gap < 4f)
                target = 0f;
            // Pulling away gently (less as they get going; trucks slower), braking as hard as
            // the gap needs: a gentle 2 m/s² letting off, up to 7 closing on something.
            float accel;
            if (target > car.speed)
                accel = (isTruck || tractor ? 0.8f : 1.8f) * Mathf.Lerp(1f, 0.45f, car.speed / 33f);
            else
                accel = gap < safeGap ? Mathf.Lerp(7f, 3f, Mathf.InverseLerp(4f, safeGap, gap)) : 2f;
            // Closing on something slower (or standing) faster than that gentle letting off can
            // shed: brake as hard as stopping short of it really takes (up to 9 m/s²) - without
            // this a car at 100 km/h only started braking hard once inside its following gap and
            // ran into a bus standing at the terminal or across the lane.
            float closing = car.speed - leaderSpeed;
            if (closing > 0f && gap < float.MaxValue)
            {
                float room = Mathf.Max(0.5f, gap - 3f);
                float needed = (car.speed * car.speed - leaderSpeed * leaderSpeed) / (2f * room);
                if (needed > 1.5f)
                {
                    target = Mathf.Min(target, leaderSpeed);
                    accel = Mathf.Max(accel, Mathf.Min(needed * 1.2f, 9f));
                }
            }
            if (!siren[i])
                Complain(i, car, gap, leaderSpeed, byPlayer, dt);
            float before = car.speed;
            car.speed = Mathf.MoveTowards(car.speed, target, accel * dt);
            bool braking = car.speed < 0.3f || before - car.speed > 1.2f * dt;

            // Pass slower traffic, then move back over.
            bool forward = car.direction > 0;
            float slowLane = forward ? OurSlowLane : OncomingSlowLane, fastLane = forward ? OurFastLane : OncomingFastLane;
            bool settled = Mathf.Abs(car.lateral - targetLateral[i]) < 0.05f;
            yieldFor[i] = Mathf.Max(0f, yieldFor[i] - dt);
            keepRightFor[i] = Mathf.Max(0f, keepRightFor[i] - dt);
            courtesyFor[i] = Mathf.Max(0f, courtesyFor[i] - dt);
            flashFor[i] = Mathf.Max(0f, flashFor[i] - dt);
            hornFor[i] = Mathf.Max(0f, hornFor[i] - dt);
            if (yieldFor[i] > 0f && settled && signalFor[i] <= 0f && Mathf.Approximately(targetLateral[i], fastLane))
            {
                // Asked to make way (a horn or a flash from behind): over to the right as soon
                // as the right lane is clear - signalling first - and staying there a while.
                if (LaneFree(road, i, slowLane, car, 25f, 12f, busProgress, busLateral))
                {
                    StartLaneChange(i, slowLane);
                    keepRightFor[i] = 25f;
                }
            }
            else if (signalFor[i] < 0f)
            {
                // Just moved over, or gave up on it: a few seconds before thinking of it again.
                signalFor[i] = Mathf.Min(0f, signalFor[i] + dt);
            }
            else if (settled && signalFor[i] == 0f)
            {
                // Decide to move over: signal first. A siren coming up behind in the fast lane:
                // over to the slow one, out of its way. One on a call keeps to the fast lane.
                bool sirenBehind = !siren[i] && Mathf.Approximately(targetLateral[i], fastLane) && SirenBehind(i, car, 150f);
                if (sirenBehind && LaneFree(road, i, slowLane, car, 25f, 12f, busProgress, busLateral))
                    StartLaneChange(i, slowLane);
                else if (keepRightFor[i] <= 0f && courtesyFor[i] <= 0f && Mathf.Approximately(targetLateral[i], slowLane) && gap < 70f && leaderSpeed < wanted - 2.5f
                    && LaneFree(road, i, fastLane, car, 35f, 25f, busProgress, busLateral))
                    StartLaneChange(i, fastLane);
                else if (!siren[i] && Mathf.Approximately(targetLateral[i], fastLane) && (isTruck || tractor || Random.value < 0.004f || (gap < 40f && leaderSpeed < 1f))
                         && LaneFree(road, i, slowLane, car, 60f, 20f, busProgress, busLateral))
                    StartLaneChange(i, slowLane);
            }
            else if (signalFor[i] > 0f)
            {
                // Signalling: go when the time's up if it's still clear, else think again.
                signalFor[i] -= dt;
                if (signalFor[i] <= 0f)
                {
                    bool back = Mathf.Approximately(pendingLane[i], slowLane);
                    // Making way for a player: the same short look as when it decided to.
                    bool yielding = back && yieldFor[i] > 0f;
                    if (LaneFree(road, i, pendingLane[i], car, yielding ? 25f : back ? 45f : 30f, yielding ? 12f : 18f, busProgress, busLateral))
                        targetLateral[i] = pendingLane[i];
                    signalFor[i] = -Random.Range(4f, 8f);
                }
            }
            // Across with an S: speeding up to 1.4 m/s sideways, slowing to arrive.
            float across = targetLateral[i] - car.lateral;
            float wantedAcross = Mathf.Sign(across) * Mathf.Min(1.4f, Mathf.Sqrt(2f * 1.1f * Mathf.Abs(across)));
            lateralSpeed[i] = Mathf.MoveTowards(lateralSpeed[i], wantedAcross, 1.1f * dt);
            car.lateral += lateralSpeed[i] * dt;
            if (Mathf.Abs(targetLateral[i] - car.lateral) < 0.06f && Mathf.Abs(lateralSpeed[i]) < 0.35f)
            {
                car.lateral = targetLateral[i];
                lateralSpeed[i] = 0f;
            }
            car.across = (sbyte)Mathf.Clamp(Mathf.RoundToInt(lateralSpeed[i] / 0.02f), -127, 127);

            // The lamps: brake, and the indicator while signalling or crossing (+ lateral is
            // right of our carriageway - for oncoming cars their right is our left).
            float signalSide = signalFor[i] > 0f ? pendingLane[i] - car.lateral : Mathf.Abs(across) > 0.3f ? across : 0f;
            signalSide *= car.direction;
            if (courtesyFor[i] > 0f && Mathf.Abs(signalSide) <= 0.1f)
                signalSide = 1f; // the right blinker: "clear, go round"
            car.flags = (byte)((braking ? FlagBrake : 0) | (signalSide < -0.1f ? FlagSignalLeft : 0) | (signalSide > 0.1f ? FlagSignalRight : 0)
                               | (siren[i] ? FlagSiren : 0) | (flashFor[i] > 0f ? FlagFlash : 0) | (hornFor[i] > 0f ? FlagHorn : 0));
            if (siren[i])
                WatchBusAhead(i, car, busProgress, busLateral, dt);
            car.distance += car.speed * car.direction * dt;
            sim[i] = car;
        }

        // To every peer a few times a second (each one moves them on in between).
        if (Time.time >= nextSync)
        {
            nextSync = Time.time + syncInterval;
            for (int i = 0; i < sim.Length && i < cars.Count; i++)
            {
                if (!cars[i].Equals(sim[i]) || cars[i].model != sim[i].model || cars[i].color != sim[i].color)
                    cars[i] = sim[i];
            }
        }
    }

    // A car on a call coming up this lane within 'within' meters behind this one.
    private bool SirenBehind(int self, Car car, float within)
    {
        for (int j = 0; j < sim.Length; j++)
        {
            Car other = sim[j];
            if (j == self || !other.Active || !siren[j] || other.direction != car.direction || Mathf.Abs(other.lateral - car.lateral) > 2.6f)
                continue;
            float behind = (car.distance - other.distance) * car.direction;
            if (behind > 0f && behind < within)
                return true;
        }
        return false;
    }

    // One on a call with the bus ahead in its lane: the driver is told once it's close; kept
    // stuck behind (slowed right down by the bus) for long, the passengers mind.
    private void WatchBusAhead(int i, Car car, float busProgress, float busLateral, float dt)
    {
        float behindBus = (busProgress - car.distance) * car.direction;
        bool sameLane = car.direction > 0 && Mathf.Abs(busLateral - car.lateral) < 2.8f;
        if (!sameLane || behindBus < 0f || behindBus > 140f)
        {
            heldUpByBus[i] = Mathf.Max(Mathf.Min(heldUpByBus[i], 0f), heldUpByBus[i] - dt);
            return;
        }
        TripManager trip = TripManager.Instance;
        if (!warnedBus[i])
        {
            warnedBus[i] = true;
            heldUpByBus[i] = 0f;
            trip?.ServerEmergencyBehind((Model)car.model, false);
        }
        if (behindBus < 60f && car.speed < desiredSpeed[i] * 0.7f)
        {
            heldUpByBus[i] += dt;
            if (heldUpByBus[i] > 12f)
            {
                heldUpByBus[i] = -1000f; // once per vehicle
                trip?.ServerEmergencyBehind((Model)car.model, true);
            }
        }
    }

    // Any car (as this peer sees them) in the lane at 'lateral' within 'before' meters short of
    // the route distance or 'after' past it, going our way - for the toll's barriers.
    public bool CarNear(float distance, float lateral, float before, float after)
    {
        if (cars == null)
            return false;
        for (int i = 0; i < cars.Count; i++)
        {
            Car car = cars[i];
            if (!car.Active || car.direction < 0 || Mathf.Abs(car.lateral - lateral) > 2f)
                continue;
            float ahead = distance - car.distance;
            if (ahead < before && ahead > -after)
                return true;
        }
        return false;
    }

    private void StartLaneChange(int i, float lane)
    {
        pendingLane[i] = lane;
        signalFor[i] = Random.Range(1.2f, 2.4f);
    }

    // The highest speed for the bend 25-60 m ahead (its heading change over the distance),
    // keeping the sideways pull under 'grip' m/s².
    private static float CurveSpeed(RoadGenerator road, Car car, float grip)
    {
        float tightest = 0f;
        if (!road.SampleRoute(car.distance, out _, out Vector3 here))
            return float.MaxValue;
        for (int step = 1; step <= 3; step++)
        {
            float along = 20f * step;
            if (!road.SampleRoute(car.distance + along * car.direction, out _, out Vector3 there))
                break;
            float curvature = Vector3.Angle(here, there) * Mathf.Deg2Rad / along;
            tightest = Mathf.Max(tightest, curvature);
        }
        return tightest < 1e-4f ? float.MaxValue : Mathf.Max(6f, Mathf.Sqrt(grip / tightest));
    }

    // Server: what the players' drivers do at the traffic. A horn or a flash of the lights at
    // the one ahead in their lane: in the fast lane it moves over to the right once the right
    // lane is clear; a slow truck or tractor in the right lane blinks its right indicator
    // ("clear, go round") when the left lane ahead is free; a car there just picks up a little.
    // High beams at night: the oncoming drivers flash theirs back, once each.
    private void ReactToPlayers(RoadGenerator road)
    {
        WorldEnvironment world = WorldEnvironment.Instance;
        bool dark = world != null && world.Darkness > 0.35f;
        foreach (Obstacle o in obstacles)
        {
            Vehicle vehicle = o.vehicle;
            if (vehicle == null || !vehicle.IsOccupied)
                continue;
            if (!spots.TryGetValue(vehicle, out RouteSpot spot))
                spots[vehicle] = spot = new RouteSpot();
            if (Time.time >= spot.nextLookup)
            {
                spot.nextLookup = Time.time + 0.3f;
                // Searching the whole route (tens of thousands of nodes) only every few seconds
                // for one off the road - in the terminal's yard - not on every lookup.
                bool widen = Time.time >= spot.nextWide;
                spot.progress = road.ProgressAlong(o.center, ref spot.hint, out float sideways, widen);
                if (widen && sideways > 25f)
                    spot.nextWide = Time.time + 3f;
                spot.way = 0;
                if (sideways < 25f && road.SampleRoute(spot.progress, out Vector3 center, out Vector3 direction))
                {
                    spot.lateral = Vector3.Dot(o.center - center, Vector3.Cross(Vector3.up, direction));
                    float heading = Vector3.Dot(o.forward, direction);
                    spot.way = heading > 0.7f ? 1 : heading < -0.7f ? -1 : 0;
                }
            }
            byte signals = (byte)((vehicle.Horn ? 1 : 0) | (vehicle.Flashing ? 2 : 0));
            bool honked = (signals & 1) != 0 && (spot.signals & 1) == 0;
            bool flashed = (signals & 2) != 0 && (spot.signals & 2) == 0;
            spot.signals = signals;
            if (spot.way == 0)
                continue;
            if (honked || flashed)
            {
                int ahead = CarAhead(spot, o.halfLength, flashed ? 160f : 90f);
                if (ahead >= 0)
                    MakeWay(road, ahead);
            }
            if (dark && vehicle.HighBeam)
                FlashBackAtBeams(spot);
        }
        if (spots.Count > 8)
        {
            var gone = new List<Vehicle>();
            foreach (Vehicle vehicle in spots.Keys)
            {
                if (vehicle == null || !vehicle.IsOccupied)
                    gone.Add(vehicle);
            }
            foreach (Vehicle vehicle in gone)
                spots.Remove(vehicle);
        }
    }

    // The nearest car going the same way in the vehicle's lane, up to 'range' meters ahead of
    // its front; -1 for none.
    private int CarAhead(RouteSpot spot, float halfLength, float range)
    {
        int best = -1;
        float nearest = range;
        for (int i = 0; i < sim.Length; i++)
        {
            Car car = sim[i];
            if (!car.Active || car.direction != spot.way || Mathf.Abs(car.lateral - spot.lateral) > 2.3f)
                continue;
            float ahead = (car.distance - spot.progress) * spot.way - halfLength - Sizes[car.model].x * 0.5f;
            if (ahead < -0.5f || ahead > nearest)
                continue;
            nearest = ahead;
            best = i;
        }
        return best;
    }

    private void MakeWay(RoadGenerator road, int i)
    {
        if (siren[i])
            return; // one on a call keeps its lane
        Car car = sim[i];
        bool forward = car.direction > 0;
        float slowLane = forward ? OurSlowLane : OncomingSlowLane, fastLane = forward ? OurFastLane : OncomingFastLane;
        if (Mathf.Approximately(targetLateral[i], fastLane))
        {
            yieldFor[i] = 15f;
            desiredSpeed[i] = Mathf.Min(desiredSpeed[i] + 1.5f, 34f);
        }
        else if (IsTruck(car.model) || car.model == (byte)Model.Tractor || car.speed < 20f)
        {
            if (courtesyFor[i] <= 0f && signalFor[i] <= 0f && LaneFree(road, i, fastLane, car, 150f, 0f, 0f, float.MaxValue))
                courtesyFor[i] = 4f;
        }
        else
        {
            desiredSpeed[i] = Mathf.Min(desiredSpeed[i] + 2f, 34f);
        }
    }

    // Oncoming drivers dazzled by the player's high beams flash theirs: once each, from 220 m
    // down to 40.
    private void FlashBackAtBeams(RouteSpot spot)
    {
        for (int i = 0; i < sim.Length; i++)
        {
            Car car = sim[i];
            if (!car.Active || flashedAtBeam[i] || car.direction != -spot.way || siren[i])
                continue;
            float ahead = (car.distance - spot.progress) * spot.way;
            if (ahead < 40f || ahead > 220f)
                continue;
            flashedAtBeam[i] = true;
            if (Random.value < 0.75f)
                flashFor[i] = 1.2f;
        }
    }

    // A player's vehicle in this car's way: a toot after it's stood behind it a few seconds
    // (and again now and then), and a long blast with a flash of the lights when the player
    // cuts in so close it has to brake hard.
    private void Complain(int i, Car car, float gap, float leaderSpeed, bool byPlayer, float dt)
    {
        hornCooldown[i] -= dt;
        bool standing = byPlayer && car.speed < 1f && gap < 15f;
        blockedFor[i] = standing ? blockedFor[i] + dt : 0f;
        if (hornCooldown[i] > 0f)
            return;
        if (standing && blockedFor[i] > 4f)
        {
            hornFor[i] = 0.45f;
            hornCooldown[i] = Random.Range(8f, 14f);
            return;
        }
        if (byPlayer && car.speed > 8f && car.speed - leaderSpeed > 3f)
        {
            float needed = (car.speed * car.speed - leaderSpeed * leaderSpeed) / (2f * Mathf.Max(0.5f, gap - 3f));
            if (needed > 5f)
            {
                hornFor[i] = 0.9f;
                flashFor[i] = 1.2f;
                hornCooldown[i] = 8f;
            }
        }
    }

    private void GatherObstacles()
    {
        obstacles.Clear();
        foreach (Vehicle vehicle in Vehicle.All)
        {
            if (vehicle == null || !vehicle.isActiveAndEnabled)
                continue;
            vehicle.HullBox(out Vector3 center, out Vector3 forward, out Vector3 right, out float halfLength, out float halfWidth);
            obstacles.Add(new Obstacle
            {
                vehicle = vehicle,
                center = center,
                forward = forward,
                right = right,
                velocity = forward * vehicle.ForwardSpeed,
                halfLength = halfLength,
                halfWidth = halfWidth,
                reach = Mathf.Sqrt(halfLength * halfLength + halfWidth * halfWidth),
            });
        }
    }

    // How far this car can go along its lane before its front runs into one of the players'
    // vehicles where it really stands (any stretch of route, any direction, any angle), looking
    // 'lookAhead' meters on in 1.5 m steps - too coarse a step and a bus standing across the
    // lane slips between two; MaxValue when nothing's there. 'speed' is how fast that one is
    // moving the car's way (0 standing or crossing).
    private float ObstacleAhead(RoadGenerator road, Car car, float halfLength, float halfWidth, float lookAhead, out float speed)
    {
        speed = 0f;
        if (obstacles.Count == 0 || !road.SampleRoute(car.distance, out Vector3 here, out Vector3 hereDirection))
            return float.MaxValue;
        Vector3 at = here + Vector3.Cross(Vector3.up, hereDirection) * car.lateral;
        nearObstacles.Clear();
        for (int k = 0; k < obstacles.Count; k++)
        {
            Vector3 offset = obstacles[k].center - at;
            offset.y = 0f;
            float within = lookAhead + halfLength + obstacles[k].reach + 5f;
            if (offset.sqrMagnitude < within * within)
                nearObstacles.Add(k);
        }
        if (nearObstacles.Count == 0)
            return float.MaxValue;

        const float step = 1.5f;
        for (float along = 0f; along <= lookAhead; along += step)
        {
            if (!road.SampleRoute(car.distance + (halfLength + along) * car.direction, out Vector3 center, out Vector3 direction))
                break;
            Vector3 side = Vector3.Cross(Vector3.up, direction);
            Vector3 front = center + side * car.lateral;
            foreach (int k in nearObstacles)
            {
                Obstacle o = obstacles[k];
                Vector3 d = front - o.center;
                if (Mathf.Abs(d.y) > 4f)
                    continue;
                // The car's front edge (its width across the lane) against the box, with a
                // little room to spare.
                float spareAlong = halfWidth * Mathf.Abs(Vector3.Dot(side, o.forward)) + 0.6f;
                float spareAcross = halfWidth * Mathf.Abs(Vector3.Dot(side, o.right)) + 0.6f;
                if (Mathf.Abs(Vector3.Dot(d, o.forward)) < o.halfLength + spareAlong
                    && Mathf.Abs(Vector3.Dot(d, o.right)) < o.halfWidth + spareAcross)
                {
                    speed = Mathf.Max(0f, Vector3.Dot(o.velocity, direction * car.direction));
                    return Mathf.Max(0f, along - step);
                }
            }
        }
        return float.MaxValue;
    }

    // No car (or the bus) in 'lane' from 'behind' meters back to 'ahead' meters on - the bus
    // both where it is along the route and where it really stands.
    // How far this car can go in 'lane' before a wreck standing in it (TripManager's incident,
    // on our side of the road); MaxValue when there's none ahead.
    private static float IncidentAhead(Car car, float lane, float halfLength)
    {
        TripManager trip = TripManager.Instance;
        if (trip == null || !trip.IncidentBlocksLane || car.direction < 0 || Mathf.Abs(lane - trip.IncidentLateral) > 2.6f)
            return float.MaxValue;
        float gap = trip.IncidentRouteDistance - car.distance - halfLength - 6f;
        return gap > -3f ? gap : float.MaxValue;
    }

    // --- Cars standing on the road (TripManager's incidents) ---

    // A car of 'model' standing at 'position' (its bottom middle), painted, solid - a wreck or a
    // breakdown, not part of the traffic. Its hazard lamps: small amber lights at its corners,
    // for the caller to blink.
    public GameObject BuildStandingCar(Model model, int color, Vector3 position, Quaternion rotation, Transform parent, List<Renderer> hazards)
    {
        Vector3 size = Sizes[(int)model];
        GameObject root = new GameObject($"Standing_{model}");
        root.transform.SetParent(parent, false);
        root.transform.SetPositionAndRotation(position, rotation);
        GameObject source = (int)model < models.Length ? models[(int)model] : null;
        if (source != null)
        {
            GameObject instance = Instantiate(source, root.transform, false);
            foreach (Collider collider in instance.GetComponentsInChildren<Collider>(true))
                Destroy(collider);
            LightProbesOff.Apply(instance);
        }
        else
        {
            Part(PrimitiveType.Cube, root.transform, new Vector3(0f, size.z * 0.33f, 0f), new Vector3(size.y, size.z * 0.45f, size.x), Color.white, "Body");
            Part(PrimitiveType.Cube, root.transform, new Vector3(0f, size.z * 0.78f, -size.x * 0.05f), new Vector3(size.y * 0.92f, size.z * 0.42f, size.x * 0.55f), new Color(0.15f, 0.18f, 0.22f), "Cabin");
        }

        var block = new MaterialPropertyBlock();
        Color paint = Paints[color % Paints.Length];
        foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>(true))
        {
            Material[] materials = renderer.sharedMaterials;
            for (int m = 0; m < materials.Length; m++)
            {
                bool body = source == null ? renderer.name == "Body" : materials[m] != null && materials[m].name.StartsWith("Car_Paint");
                if (!body)
                    continue;
                renderer.GetPropertyBlock(block, m);
                block.SetColor(materials[m] != null && materials[m].HasProperty(GltfBaseColor) ? GltfBaseColor : UrpBaseColor, paint);
                renderer.SetPropertyBlock(block, m);
            }
        }

        BoxCollider box = root.AddComponent<BoxCollider>();
        box.center = new Vector3(0f, size.z * 0.5f, 0f);
        box.size = new Vector3(size.y, size.z, size.x);

        // Front +Z: amber lamps at the four corners, a little above the bumpers (none for one
        // whose own beacons the caller flashes).
        for (int corner = 0; corner < 4 && hazards != null; corner++)
        {
            float x = (corner % 2 == 0 ? -1f : 1f) * size.y * 0.45f;
            float z = (corner < 2 ? 1f : -1f) * size.x * 0.5f;
            GameObject lamp = Part(PrimitiveType.Sphere, root.transform, new Vector3(x, size.z * 0.35f, z), Vector3.one * 0.12f, new Color(1f, 0.55f, 0.05f), "Hazard");
            hazards?.Add(lamp.GetComponent<Renderer>());
        }
        return root;
    }

    private bool LaneFree(RoadGenerator road, int self, float lane, Car car, float ahead, float behind, float busProgress, float busLateral)
    {
        Car there = car;
        there.lateral = lane;
        if (ObstacleAhead(road, there, Sizes[car.model].x * 0.5f, Sizes[car.model].y * 0.5f, ahead, out _) < ahead)
            return false;
        if (IncidentAhead(car, lane, Sizes[car.model].x * 0.5f) < ahead)
            return false;
        for (int j = 0; j < sim.Length; j++)
        {
            Car other = sim[j];
            if (j == self || !other.Active || other.direction != car.direction || Mathf.Abs(other.lateral - lane) > 2.6f)
                continue;
            float d = (other.distance - car.distance) * car.direction;
            if (d > -behind && d < ahead)
                return false;
        }
        float bus = (busProgress - car.distance) * car.direction;
        return !(Mathf.Abs(busLateral - lane) < 2.8f && bus > -behind - BusHalfLength && bus < ahead + BusHalfLength);
    }

    private bool TrySpawn(int index, float busProgress, float length, out Car car)
    {
        car = new Car { model = 255 };
        Model model = PickModel();
        bool forward = Random.value < 0.5f;
        bool isTruck = IsTruck((int)model);
        bool tractor = model == Model.Tractor;
        bool onCall = IsEmergency((int)model) && Random.value < sirenShare;
        float distance;
        float lane;
        if (forward)
        {
            // Ahead in the slow lane, or catching up from behind in the fast one (one on a call
            // mostly from behind, to come past the bus; a tractor only ever ahead, crawling).
            bool behind = !isTruck && !tractor && Random.value < (onCall ? 0.7f : 0.35f);
            distance = busProgress + (behind ? -Random.Range(spawnClear, behindDistance) : Random.Range(spawnClear + 100f, aheadDistance));
            lane = onCall || behind || (!isTruck && !tractor && Random.value < 0.25f) ? OurFastLane : OurSlowLane;
        }
        else
        {
            distance = busProgress + Random.Range(spawnClear + 100f, aheadDistance);
            lane = onCall || (!isTruck && !tractor && Random.value < 0.4f) ? OncomingFastLane : OncomingSlowLane;
        }
        if (distance < 50f || distance > length - 50f)
            return false;
        // Not where the route loops back near the bus either.
        if (Road.SampleRoute(distance, out Vector3 spot, out _) && (spot - busCenter).sqrMagnitude < 150f * 150f)
            return false;
        sbyte direction = (sbyte)(forward ? 1 : -1);
        for (int j = 0; j < sim.Length; j++)
        {
            Car other = sim[j];
            if (other.Active && other.direction == direction && Mathf.Abs(other.lateral - lane) < 2.6f && Mathf.Abs(other.distance - distance) < 60f)
                return false;
        }

        RoadGenerator route = Road;
        bool town = distance < (route != null && route.FixedPath != null ? route.FixedPath.townUntil : townUntil);
        float kmh = tractor ? Random.Range(24f, 34f)
            : onCall ? (town ? Random.Range(60f, 75f) : Random.Range(118f, 138f))
            : town ? Random.Range(40f, 60f)
            : isTruck ? Random.Range(70f, 85f)
            : model == Model.Minibus ? Random.Range(85f, 100f)
            : Mathf.Approximately(lane, OurFastLane) || Mathf.Approximately(lane, OncomingFastLane) ? Random.Range(100f, 122f)
            : Random.Range(80f, 97f);
        desiredSpeed[index] = kmh / 3.6f;
        targetLateral[index] = lane;
        headway[index] = isTruck || tractor ? Random.Range(1.8f, 2.4f) : onCall ? 0.8f : Random.Range(1.1f, 2.1f);
        siren[index] = onCall;
        heldUpByBus[index] = 0f;
        warnedBus[index] = false;
        yieldFor[index] = keepRightFor[index] = courtesyFor[index] = flashFor[index] = hornFor[index] = blockedFor[index] = 0f;
        hornCooldown[index] = 0f;
        flashedAtBeam[index] = false;
        drift[index] = Random.Range(0f, 100f);
        signalFor[index] = 0f;
        pendingLane[index] = lane;
        lateralSpeed[index] = 0f;
        car = new Car
        {
            model = (byte)model,
            color = (byte)Random.Range(0, Paints.Length),
            direction = direction,
            distance = distance,
            lateral = lane,
            speed = desiredSpeed[index],
        };
        return true;
    }

    // Every peer: lamps on when it's dark or raining (WorldEnvironment), and the beams moved to
    // the cars nearest the camera with their lights on.
    private void UpdateLights()
    {
        WorldEnvironment world = WorldEnvironment.Instance;
        bool on = world != null && (world.Darkness > 0.35f || world.Rain > 0.3f || world.Snow > 0.3f);
        if (on != lightsOn)
        {
            lightsOn = on;
            foreach (Shown view in shown)
                view.litFlags = 255; // redo
        }
        bool blink = Mathf.Repeat(Time.time, 0.7f) < 0.38f;
        bool sirenRed = SirenRedPhase(Time.time);
        bool beaconOn = Mathf.Repeat(Time.time, 0.75f) < 0.22f; // a rotating beacon's sweep past
        for (int i = 0; i < shown.Count && i < cars.Count; i++)
        {
            Shown view = shown[i];
            if (view.root == null || !view.root.activeSelf)
                continue;
            byte flags = cars[i].flags;
            // A flash of the headlights: twice, quickly, from when the flag first shows here
            // (the flag stays up longer than the pattern, so a late update can't cut it short).
            bool flashing = (flags & FlagFlash) != 0;
            if (flashing && Time.time - view.flashStart > 1.6f)
                view.flashStart = Time.time;
            float sinceFlash = Time.time - view.flashStart;
            bool flashLit = sinceFlash < 0.28f || (sinceFlash > 0.5f && sinceFlash < 0.78f);
            bool honking = (flags & FlagHorn) != 0;
            if (honking && !view.honking)
                Honk(view);
            view.honking = honking;
            byte wantLit = (byte)((flags & FlagBrake) | (blink ? flags & (FlagSignalLeft | FlagSignalRight) : 0)
                                  | (flags & FlagSiren) | (sirenRed ? LitSirenRed : 0) | (beaconOn ? LitBeacon : 0)
                                  | (flashLit ? LitFlash : 0));
            if (wantLit != view.litFlags)
            {
                view.litFlags = wantLit;
                SetLamps(view, on, wantLit);
            }
        }

        if (closing)
            return;
        beams.RemoveAll(beam => beam == null); // went with a car that was rebuilt
        while (on && beams.Count < beamCount) // made when first needed
        {
            GameObject beamObject = new GameObject("TrafficBeam");
            beamObject.transform.SetParent(transform, false);
            Light beam = beamObject.AddComponent<Light>();
            beam.type = LightType.Spot;
            beam.range = 45f;
            beam.spotAngle = 65f;
            beam.innerSpotAngle = 30f;
            beam.intensity = 4f;
            beam.color = new Color(1f, 0.95f, 0.85f);
            beam.shadows = LightShadows.None;
            beam.enabled = false;
            beams.Add(beam);
        }
        if (Time.time < nextBeamPick)
            return;
        nextBeamPick = Time.time + 0.25f;
        Camera camera = Camera.main;
        var nearest = new List<(float distance, Shown view)>();
        if (on && camera != null)
        {
            Vector3 eye = camera.transform.position;
            foreach (Shown view in shown)
            {
                if (view.root == null || !view.root.activeSelf || view.lamps.Count == 0)
                    continue;
                float distance = Vector3.Distance(eye, view.root.transform.position);
                if (distance < beamRange)
                    nearest.Add((distance, view));
            }
            nearest.Sort((a, b) => a.distance.CompareTo(b.distance));
        }
        for (int b = 0; b < beams.Count; b++)
        {
            Light beam = beams[b];
            beam.enabled = b < nearest.Count;
            if (!beam.enabled)
                continue;
            Shown view = nearest[b].view;
            Transform car = view.root.transform;
            float halfLength = Sizes[view.model].x * 0.5f;
            beam.transform.SetParent(car, false);
            beam.transform.localPosition = new Vector3(0f, 0.75f, halfLength + 0.1f);
            beam.transform.localRotation = Quaternion.Euler(6f, 0f, 0f);
        }
    }

    // The nearest vehicle on a call wails: one siren, moved to it.
    private AudioSource sirenVoice;
    private AudioClip sirenClip;

    private void UpdateSiren()
    {
        if (sirenVoice == null)
        {
            if (sirenClip == null)
                sirenClip = BuildSiren();
            GameObject sirenObject = new GameObject("TrafficSiren");
            sirenObject.transform.SetParent(transform, false);
            sirenVoice = ProceduralAudio.AddLoopSource(sirenObject, sirenClip, 25f, 600f);
            sirenVoice.dopplerLevel = 1f;
            sirenVoice.volume = 0f;
        }
        Camera camera = Camera.main;
        Shown loudest = null;
        float best = 500f;
        for (int i = 0; camera != null && i < shown.Count && i < cars.Count; i++)
        {
            Shown view = shown[i];
            if (view.root == null || !view.root.activeSelf || (cars[i].flags & FlagSiren) == 0)
                continue;
            float distance = Vector3.Distance(camera.transform.position, view.root.transform.position);
            if (distance < best)
            {
                best = distance;
                loudest = view;
            }
        }
        if (loudest == null)
        {
            sirenVoice.volume = 0f;
            if (sirenVoice.isPlaying)
                sirenVoice.Stop();
            return;
        }
        if (sirenVoice.transform.parent != loudest.root.transform)
        {
            sirenVoice.transform.SetParent(loudest.root.transform, false);
            sirenVoice.transform.localPosition = new Vector3(0f, 1.6f, 1f);
        }
        if (!sirenVoice.isPlaying)
            sirenVoice.Play();
        // A police car's is quicker than an ambulance's.
        sirenVoice.pitch = loudest.model == (byte)Model.PoliceCar ? 1.35f : 1f;
        sirenVoice.volume = 0.55f;
    }

    // A wail: the tone sweeping up and back down over 2 s (whole cycles, so it loops), with a
    // couple of harmonics for the horn's bite.
    private static AudioClip BuildSiren()
    {
        int rate = ProceduralAudio.SampleRate;
        int length = rate * 2;
        float[] samples = new float[length];
        double phase = 0.0;
        for (int i = 0; i < length; i++)
        {
            float t = (float)i / length;
            float sweep = 0.5f - 0.5f * Mathf.Cos(2f * Mathf.PI * t);
            float hz = Mathf.Lerp(620f, 1350f, sweep);
            phase += 2.0 * System.Math.PI * hz / rate;
            float p = (float)phase;
            samples[i] = Mathf.Sin(p) + 0.35f * Mathf.Sin(2f * p) + 0.15f * Mathf.Sin(3f * p);
        }
        return ProceduralAudio.ToClip("TrafficSiren", samples, 0.7f);
    }

    // A toot of a traffic car's horn where it is: a car's two bright tones, a truck's low pair.
    private static AudioClip carHorn, truckHorn;

    private void Honk(Shown view)
    {
        if (closing || view.root == null || !view.root.activeInHierarchy)
            return;
        Camera camera = Camera.main;
        if (camera != null && (camera.transform.position - view.root.transform.position).sqrMagnitude > 250f * 250f)
            return;
        bool truck = IsHeavy(view.model);
        AudioClip clip = truck ? (truckHorn ??= BuildCarHorn("TrafficTruckHorn", new[] { 233f, 294f })) : (carHorn ??= BuildCarHorn("TrafficCarHorn", new[] { 415f, 523f }));
        GameObject hornObject = new GameObject("TrafficHorn");
        hornObject.transform.SetParent(view.root.transform, false);
        hornObject.transform.localPosition = new Vector3(0f, 0.7f, 0f);
        AudioSource source = hornObject.AddComponent<AudioSource>();
        source.clip = clip;
        source.playOnAwake = false;
        source.spatialBlend = 1f;
        source.dopplerLevel = 0f;
        source.rolloffMode = AudioRolloffMode.Logarithmic;
        source.minDistance = 7f;
        source.maxDistance = 250f;
        source.volume = 0.9f;
        source.Play();
        Destroy(hornObject, clip.length + 0.1f);
    }

    // Half a second of the horn: its tones with their overtones (a little rough, like a car's
    // disc horn), a quick start and a short fade.
    private static AudioClip BuildCarHorn(string name, float[] tones)
    {
        int rate = ProceduralAudio.SampleRate;
        int length = Mathf.RoundToInt(rate * 0.55f);
        float[] samples = new float[length];
        for (int i = 0; i < length; i++)
        {
            float t = (float)i / rate;
            float value = 0f;
            foreach (float tone in tones)
            {
                for (int h = 1; h <= 6; h++)
                    value += Mathf.Sin(2f * Mathf.PI * tone * h * t) / (h * Mathf.Sqrt(h));
            }
            float envelope = Mathf.Clamp01(t / 0.015f) * Mathf.Clamp01((0.55f - t) / 0.06f);
            samples[i] = Mathf.Clamp(value * 0.8f, -1.2f, 1.2f) * envelope;
        }
        return ProceduralAudio.ToClip(name, samples, 0.8f);
    }

    private void UpdateVoices()
    {
        if (closing)
            return;
        UpdateSiren();
        voices.RemoveAll(voice => voice == null);
        if (carHum == null)
        {
            carHum = BuildHum("TrafficCarHum", 95f, 1);
            truckHum = BuildHum("TrafficTruckHum", 55f, 2);
        }
        while (voices.Count < voiceCount)
        {
            GameObject voiceObject = new GameObject("TrafficVoice");
            voiceObject.transform.SetParent(transform, false);
            AudioSource source = ProceduralAudio.AddLoopSource(voiceObject, carHum, 5f, 120f);
            source.dopplerLevel = 1.2f;
            source.volume = 0f;
            voices.Add(source);
        }
        Camera camera = Camera.main;
        var nearest = new List<(float distance, Shown view)>();
        if (camera != null)
        {
            Vector3 ear = camera.transform.position;
            foreach (Shown view in shown)
            {
                if (view.root == null || !view.root.activeSelf)
                    continue;
                float distance = Vector3.Distance(ear, view.root.transform.position);
                if (distance < 120f)
                    nearest.Add((distance, view));
            }
            nearest.Sort((a, b) => a.distance.CompareTo(b.distance));
        }
        for (int v = 0; v < voices.Count; v++)
        {
            AudioSource voice = voices[v];
            if (v >= nearest.Count)
            {
                voice.volume = 0f;
                if (voice.isPlaying)
                    voice.Stop();
                continue;
            }
            Shown view = nearest[v].view;
            bool truck = IsHeavy(view.model);
            AudioClip clip = truck ? truckHum : carHum;
            if (voice.transform.parent != view.root.transform)
            {
                voice.transform.SetParent(view.root.transform, false);
                voice.transform.localPosition = new Vector3(0f, 0.6f, 0f);
            }
            if (voice.clip != clip)
                voice.clip = clip;
            if (!voice.isPlaying)
            {
                voice.timeSamples = Random.Range(0, clip.samples);
                voice.Play();
            }
            int index = shown.IndexOf(view);
            float speed = index >= 0 && cars != null && index < cars.Count ? cars[index].speed : 20f;
            voice.pitch = (truck ? 0.7f : 0.8f) + speed / 40f;
            voice.volume = voiceVolume * Mathf.Clamp01(0.25f + speed / 25f);
        }
    }

    // A passing vehicle: a low engine drone (harmonics of a firing tone) under tire roar.
    private static AudioClip BuildHum(string name, float firingHz, int seed)
    {
        int rate = ProceduralAudio.SampleRate;
        int length = rate * 2;
        var random = new System.Random(seed);
        float[] samples = ProceduralAudio.BandNoise(length, 120f, 1400f, random);
        for (int i = 0; i < length; i++)
        {
            float t = (float)i / rate;
            float engine = 0f;
            for (int h = 1; h <= 4; h++)
                engine += Mathf.Sin(2f * Mathf.PI * firingHz * h * t) / h;
            samples[i] = samples[i] * 0.8f + engine * 0.35f;
        }
        return ProceduralAudio.ToClip(name, samples, 0.7f);
    }

    private static void SetLamps(Shown view, bool on, byte lit)
    {
        var block = new MaterialPropertyBlock();
        bool brake = (lit & FlagBrake) != 0;
        foreach (var lamp in view.lamps)
        {
            if (lamp.renderer == null)
                continue;
            lamp.renderer.GetPropertyBlock(block, lamp.slot);
            Color glow = lamp.kind switch
            {
                Lamp.Head => new Color(1f, 0.97f, 0.88f) * ((lit & LitFlash) != 0 ? 16f : on ? 4f : 0.4f),
                Lamp.Tail => new Color(1f, 0.05f, 0.03f) * (brake ? 6f : on ? 2.5f : 0.5f),
                Lamp.IndicatorLeft => new Color(1f, 0.5f, 0.05f) * ((lit & FlagSignalLeft) != 0 ? 6f : 0.3f),
                Lamp.IndicatorRight => new Color(1f, 0.5f, 0.05f) * ((lit & FlagSignalRight) != 0 ? 6f : 0.3f),
                Lamp.Beacon => new Color(1f, 0.5f, 0.05f) * ((lit & LitBeacon) != 0 ? 8f : 0.4f),
                Lamp.SirenRed => SirenGlow(false, (lit & FlagSiren) != 0, (lit & LitSirenRed) != 0),
                _ => SirenGlow(true, (lit & FlagSiren) != 0, (lit & LitSirenRed) != 0),
            };
            block.SetColor(GltfEmissive, glow);
            block.SetColor("_EmissionColor", glow);
            lamp.renderer.SetPropertyBlock(block, lamp.slot);
        }
    }

    // A beacon's glow: flashing in its half of the cycle while on a call, dim otherwise.
    public static Color SirenGlow(bool blue, bool on, bool redPhase)
    {
        Color color = blue ? new Color(0.1f, 0.25f, 1f) : new Color(1f, 0.05f, 0.04f);
        bool lit = on && (blue ? !redPhase : redPhase);
        return color * (lit ? 10f : 0.25f);
    }

    // The beacons of a model built standing (an incident's ambulance or police car): the
    // renderers and slots with the Siren_Red / Siren_Blue materials, for the caller to flash
    // with SetLampGlow.
    public static List<(Renderer renderer, int slot, bool blue)> SirenLamps(GameObject root)
    {
        var lamps = new List<(Renderer, int, bool)>();
        foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>(true))
        {
            Material[] slots = renderer.sharedMaterials;
            for (int m = 0; m < slots.Length; m++)
            {
                string name = slots[m] != null ? slots[m].name : "";
                if (name.StartsWith("Siren_Red") || name.StartsWith("Siren_Blue"))
                    lamps.Add((renderer, m, name.StartsWith("Siren_Blue")));
            }
        }
        return lamps;
    }

    public static void SetLampGlow(Renderer renderer, int slot, Color glow)
    {
        var block = new MaterialPropertyBlock();
        renderer.GetPropertyBlock(block, slot);
        block.SetColor(GltfEmissiveId, glow);
        block.SetColor("_EmissionColor", glow);
        renderer.SetPropertyBlock(block, slot);
    }
    private static readonly int GltfEmissiveId = Shader.PropertyToID("emissiveFactor");

    private static bool IsHeadLamp(string material) => material.StartsWith("Car_Headlight") || material.StartsWith("Traffic_HeadLens");
    private static bool IsTailLamp(string material) => material.StartsWith("Car_Taillight") || material.StartsWith("Traffic_TailLight");
    private static bool IsIndicator(string material) => material.StartsWith("Car_Indicator") || material.StartsWith("Traffic_Amber");
    // A tractor's roof beacon is amber too, but not an indicator.
    private static bool IsBeacon(Renderer renderer) =>
        renderer.name.StartsWith("Lights_Beacon") || (renderer.transform.parent != null && renderer.transform.parent.name.StartsWith("Lights_Beacon"));

    private static Model PickModel()
    {
        float total = 0f;
        foreach (float w in SpawnWeights)
            total += w;
        float roll = Random.value * total;
        for (int i = 0; i < SpawnWeights.Length; i++)
        {
            roll -= SpawnWeights[i];
            if (roll <= 0f)
                return (Model)i;
        }
        return Model.Sedan;
    }

    // --- Every peer: showing them ---

    // A car far from this machine's camera is moved every ShowFarEvery-th physics step (the time
    // it missed made up), and only one near enough to see it rides (tilts) and turns its wheels.
    private const float ShowFarDistance = 250f, RideDistance = 120f;
    private const int ShowFarEvery = 3;
    private int showStep;

    private void Show(float dt)
    {
        UpdateLights();
        UpdateVoices();
        RoadGenerator road = Road;
        if (road == null)
            return;
        while (shown.Count < cars.Count)
            shown.Add(new Shown { model = 255 });
        showStep++;
        Camera viewCamera = Camera.main;
        Vector3 eye = viewCamera != null ? viewCamera.transform.position : Vector3.zero;
        float stepDt = dt;

        for (int i = 0; i < cars.Count; i++)
        {
            Car car = cars[i];
            Shown view = shown[i];
            if (!car.Active)
            {
                if (view.root != null)
                    view.root.SetActive(false);
                view.model = 255;
                continue;
            }
            dt = stepDt + view.owed;
            float seen2 = view.root != null && viewCamera != null ? (view.root.transform.position - eye).sqrMagnitude : 0f;
            if (view.root != null && view.model == car.model && view.color == car.color && view.root.activeSelf
                && seen2 > ShowFarDistance * ShowFarDistance && (showStep + i) % ShowFarEvery != 0)
            {
                view.owed = dt;
                continue;
            }
            view.owed = 0f;
            bool near = seen2 < RideDistance * RideDistance;

            // A new car (or one far off where the server has it) is put there, not driven
            // there: a kinematic body swept across the map would shove the bus out of the way.
            bool teleport = false;
            if (view.root == null || view.model != car.model || view.color != car.color)
            {
                if (view.root != null)
                    Destroy(view.root);
                Build(view, car);
                view.distance = car.distance;
                view.lateral = car.lateral;
                teleport = true;
            }
            view.root.SetActive(true);

            // Move on at its speed; drift onto the server's numbers as they come.
            view.distance += car.speed * car.direction * dt;
            float error = car.distance - view.distance;
            if (Mathf.Abs(error) > 8f)
            {
                view.distance = car.distance;
                teleport = true;
            }
            else
            {
                view.distance += error * Mathf.Min(1f, 3f * dt);
            }
            // Sideways the same way: the server's place comes 5 times a second, so it's carried
            // on at the car's sideways speed in between (else it would step across - move,
            // stop, move - with the nose twitching in time) and followed smoothly.
            if (teleport || car.lateral != view.netLateralRaw)
            {
                view.netLateralRaw = car.lateral;
                view.netLateral = car.lateral;
            }
            else
            {
                view.netLateral += car.LateralSpeed * dt;
            }
            if (teleport)
            {
                view.lateral = view.netLateral;
                view.lateralRate = car.LateralSpeed;
            }
            else
                view.lateral = Mathf.Lerp(view.lateral, view.netLateral, 1f - Mathf.Exp(-8f * dt));
            // The nose follows the sideways speed (changing smoothly, not in 5 Hz steps).
            view.lateralRate = Mathf.MoveTowards(view.lateralRate, car.LateralSpeed, 2f * dt);
            float lateralRate = view.lateralRate;
            view.lastLateral = view.lateral;

            if (!road.SampleRoute(view.distance, out Vector3 center, out Vector3 direction))
                continue;
            Vector3 right = Vector3.Cross(Vector3.up, direction);
            Vector3 heading = direction * car.direction;
            if (road.SampleRoute(view.distance + 3f * car.direction, out Vector3 ahead, out _))
                heading = (ahead + right * view.lateral) - (center + right * view.lateral); // follows the climb
            Vector3 position = center + right * view.lateral + Vector3.up * 0.02f;
            // Nose turned a little into a lane change (the sideways rate over the speed).
            if (car.speed > 1f && heading.sqrMagnitude > 0.01f)
                heading = heading.normalized + right * (lateralRate / car.speed);
            Quaternion rotation = Quaternion.LookRotation(heading.sqrMagnitude > 0.01f ? heading : direction * car.direction, Vector3.up);

            // The ride: dips braking, squats pulling away, leans out of curves.
            if (view.tilt != null && dt > 0f && near)
            {
                float accel = (car.speed - view.lastSpeed) / dt;
                Vector3 flat = new Vector3(heading.x, 0f, heading.z).normalized;
                float turn = view.lastHeading.sqrMagnitude > 0.5f ? Vector3.SignedAngle(view.lastHeading, flat, Vector3.up) * Mathf.Deg2Rad / dt : 0f;
                view.lastSpeed = car.speed;
                view.lastHeading = flat;
                float soft = IsHeavy(car.model) || car.model == (byte)Model.Ambulance ? 1.5f : 1f;
                float pitchTarget = Mathf.Clamp(-accel * 0.55f * soft, -1.5f, 2.5f);
                float rollTarget = Mathf.Clamp(-car.speed * turn * 0.45f * soft, -3f, 3f);
                float k = 1f - Mathf.Exp(-5f * dt);
                view.pitch = Mathf.Lerp(view.pitch, pitchTarget, k);
                view.roll = Mathf.Lerp(view.roll, rollTarget, k);
                view.tilt.localRotation = Quaternion.Euler(view.pitch, 0f, view.roll);
            }
            if (teleport)
            {
                view.body.position = position;
                view.body.rotation = rotation;
                view.root.transform.SetPositionAndRotation(position, rotation);
            }
            else
            {
                view.body.MovePosition(position);
                view.body.MoveRotation(rotation);
            }

            if (near)
            {
                float spin = car.speed / view.wheelRadius * Mathf.Rad2Deg * dt;
                foreach (Transform wheel in view.wheels)
                    wheel.Rotate(spin, 0f, 0f, Space.Self);
            }
            else
            {
                // Too far to see the ride or the wheels: kept current, so it doesn't lurch coming near.
                view.lastSpeed = car.speed;
                view.lastHeading = Vector3.zero;
            }
        }
    }

    private void Build(Shown view, Car car)
    {
        Vector3 size = Sizes[car.model];
        view.model = car.model;
        view.color = car.color;
        view.root = new GameObject($"Traffic_{(Model)car.model}");
        view.root.transform.SetParent(transform, false);
        view.root.transform.position = new Vector3(0f, -1000f, 0f); // out of the way until Show puts it in place

        GameObject model = car.model < models.Length ? models[car.model] : null;
        // The body tilts on a pivot at its middle (wheels and all - a degree or two).
        GameObject pivot = new GameObject("Tilt");
        pivot.transform.SetParent(view.root.transform, false);
        pivot.transform.localPosition = new Vector3(0f, size.z * 0.4f, 0f);
        view.tilt = pivot.transform;
        view.pitch = view.roll = 0f;
        view.lastHeading = Vector3.zero;
        view.lastSpeed = car.speed;
        view.lastLateral = car.lateral;
        view.litFlags = 255;
        if (model != null)
        {
            GameObject instance = Instantiate(model, pivot.transform, false);
            instance.transform.localPosition = new Vector3(0f, -size.z * 0.4f, 0f);
            LightProbesOff.Apply(instance);
        }
        else
        {
            // Placeholder: a body, a cabin and four wheels.
            Part(PrimitiveType.Cube, view.root.transform, new Vector3(0f, size.z * 0.33f, 0f), new Vector3(size.y, size.z * 0.45f, size.x), Color.white, "Body");
            Part(PrimitiveType.Cube, view.root.transform, new Vector3(0f, size.z * 0.78f, -size.x * 0.05f), new Vector3(size.y * 0.92f, size.z * 0.42f, size.x * 0.55f), new Color(0.15f, 0.18f, 0.22f), "Cabin");
            for (int w = 0; w < 4; w++)
            {
                GameObject wheel = Part(PrimitiveType.Cylinder, view.root.transform,
                    new Vector3((w % 2 == 0 ? -1 : 1) * size.y * 0.45f, 0.33f, (w < 2 ? 1 : -1) * size.x * 0.32f),
                    new Vector3(0.66f, 0.12f, 0.66f), new Color(0.08f, 0.08f, 0.08f), $"Wheel_{w}");
                wheel.transform.localRotation = Quaternion.Euler(0f, 0f, 90f);
            }
        }

        var wheels = new List<Transform>();
        foreach (Transform t in view.root.GetComponentsInChildren<Transform>(true))
        {
            // The wheel nodes only, not their parts (the import splits tire and rim into
            // children with the same name) - those turn with them.
            if (t.name.StartsWith("Wheel_") && model != null && (t.parent == null || !t.parent.name.StartsWith("Wheel_")))
                wheels.Add(t);
        }
        view.wheels = wheels.ToArray();
        // Spun at the speed the road goes by under them: their radius from the model.
        if (view.wheels.Length > 0)
        {
            float radius = 0f;
            foreach (MeshFilter part in view.wheels[0].GetComponentsInChildren<MeshFilter>())
            {
                if (part.sharedMesh != null)
                    radius = Mathf.Max(radius, part.sharedMesh.bounds.extents.y * part.transform.lossyScale.y);
            }
            view.wheelRadius = Mathf.Max(0.1f, radius > 0f ? radius : view.wheelRadius);
        }

        // The lamps, by their materials (on the meshes with the lamp faces pulled out).
        view.lamps.Clear();
        if (model != null)
        {
            foreach (MeshRenderer renderer in view.root.GetComponentsInChildren<MeshRenderer>(true))
            {
                MeshFilter filter = renderer.GetComponent<MeshFilter>();
                int leftSlot = -1, rightSlot = -1;
                if (filter != null && filter.sharedMesh != null)
                    leftSlot = LampMesh(filter, renderer, view.root.transform, out rightSlot);
                Material[] slots = renderer.sharedMaterials;
                for (int m = 0; m < slots.Length; m++)
                {
                    string name = slots[m] != null ? slots[m].name : "";
                    if (IsHeadLamp(name))
                        view.lamps.Add((renderer, m, Lamp.Head));
                    else if (IsTailLamp(name))
                        view.lamps.Add((renderer, m, Lamp.Tail));
                    else if (name.StartsWith("Siren_Red"))
                        view.lamps.Add((renderer, m, Lamp.SirenRed));
                    else if (name.StartsWith("Siren_Blue"))
                        view.lamps.Add((renderer, m, Lamp.SirenBlue));
                    else if (IsIndicator(name) && IsBeacon(renderer))
                        view.lamps.Add((renderer, m, Lamp.Beacon));
                    else if (m == leftSlot)
                        view.lamps.Add((renderer, m, Lamp.IndicatorLeft));
                    else if (m == rightSlot)
                        view.lamps.Add((renderer, m, Lamp.IndicatorRight));
                }
            }
        }
        SetLamps(view, lightsOn, 0);

        // The paint: the model's "Car_Paint" material, or the placeholder's body.
        var block = new MaterialPropertyBlock();
        Color paint = (Model)car.model == Model.Taxi ? new Color(0.98f, 0.78f, 0.05f) : Paints[car.color % Paints.Length];
        foreach (Renderer renderer in view.root.GetComponentsInChildren<Renderer>(true))
        {
            Material[] materials = renderer.sharedMaterials;
            for (int m = 0; m < materials.Length; m++)
            {
                bool body = model == null ? renderer.name == "Body" : materials[m] != null && materials[m].name.StartsWith("Car_Paint");
                if (!body)
                    continue;
                renderer.GetPropertyBlock(block, m);
                block.SetColor(materials[m] != null && materials[m].HasProperty(GltfBaseColor) ? GltfBaseColor : UrpBaseColor, paint);
                renderer.SetPropertyBlock(block, m);
            }
        }

        BoxCollider collider = view.root.AddComponent<BoxCollider>();
        collider.center = new Vector3(0f, size.z * 0.5f, 0f);
        collider.size = new Vector3(size.y, size.z, size.x);
        view.body = view.root.AddComponent<Rigidbody>();
        view.body.isKinematic = true;
        view.body.interpolation = RigidbodyInterpolation.Interpolate;
    }

    // Swaps the renderer's mesh for a copy with its lamp faces (Car_Headlight, Car_Taillight,
    // Car_Indicator) pulled 8 mm out along their normals - they lay flush on the trim and
    // paint and flickered with it - and its indicator triangles split by side into two slots
    // (the left keeps the indicator's slot, the right gets a new one at the end). Returns the
    // left indicator's slot (-1: none) and the right's.
    private static int LampMesh(MeshFilter filter, MeshRenderer renderer, Transform car, out int rightSlot)
    {
        rightSlot = -1;
        Mesh source = filter.sharedMesh;
        Material[] materials = renderer.sharedMaterials;
        int indicator = -1;
        bool anyLamp = false;
        for (int m = 0; m < materials.Length && m < source.subMeshCount; m++)
        {
            string name = materials[m] != null ? materials[m].name : "";
            if (IsIndicator(name) && !IsBeacon(renderer))
                indicator = m;
            anyLamp |= IsHeadLamp(name) || IsTailLamp(name) || IsIndicator(name);
        }
        if (!anyLamp)
            return -1;

        if (!lampMeshes.TryGetValue(source, out var made))
        {
            Mesh mesh = Instantiate(source);
            mesh.name = source.name + " (lamps)";
            Vector3[] vertices = mesh.vertices;
            Vector3[] normals = mesh.normals;
            // Vertices used by anything that isn't a lamp stay put.
            var lampVerts = new HashSet<int>();
            var otherVerts = new HashSet<int>();
            for (int m = 0; m < mesh.subMeshCount && m < materials.Length; m++)
            {
                string name = materials[m] != null ? materials[m].name : "";
                bool lamp = IsHeadLamp(name) || IsTailLamp(name) || IsIndicator(name);
                foreach (int v in mesh.GetTriangles(m))
                    (lamp ? lampVerts : otherVerts).Add(v);
            }
            float scale = Mathf.Max(0.0001f, filter.transform.lossyScale.x);
            if (normals.Length == vertices.Length)
            {
                foreach (int v in lampVerts)
                {
                    if (!otherVerts.Contains(v))
                        vertices[v] += normals[v] * (0.008f / scale);
                }
                mesh.vertices = vertices;
            }

            int left = -1, right = -1;
            if (indicator >= 0)
            {
                // By side in the car's space (front +Z, right +X), from each triangle's middle.
                int[] tris = mesh.GetTriangles(indicator);
                var leftTris = new List<int>();
                var rightTris = new List<int>();
                for (int t = 0; t + 2 < tris.Length; t += 3)
                {
                    Vector3 middle = (vertices[tris[t]] + vertices[tris[t + 1]] + vertices[tris[t + 2]]) / 3f;
                    float x = car.InverseTransformPoint(filter.transform.TransformPoint(middle)).x;
                    List<int> into = x < 0f ? leftTris : rightTris;
                    into.Add(tris[t]);
                    into.Add(tris[t + 1]);
                    into.Add(tris[t + 2]);
                }
                if (leftTris.Count > 0 && rightTris.Count > 0)
                {
                    mesh.subMeshCount += 1;
                    mesh.SetTriangles(leftTris, indicator);
                    mesh.SetTriangles(rightTris, mesh.subMeshCount - 1);
                    left = indicator;
                    right = mesh.subMeshCount - 1;
                }
                // A part that's one side's indicators only (the newer models' Blinker_L/_R).
                else if (leftTris.Count > 0)
                    left = indicator;
                else if (rightTris.Count > 0)
                    right = indicator;
            }
            mesh.RecalculateBounds();
            made = (mesh, left, right);
            lampMeshes[source] = made;
        }
        filter.sharedMesh = made.mesh;
        if (made.rightSlot >= 0 && made.leftSlot >= 0 && materials.Length == made.rightSlot)
        {
            var more = new Material[materials.Length + 1];
            materials.CopyTo(more, 0);
            more[made.rightSlot] = materials[made.leftSlot];
            renderer.sharedMaterials = more;
        }
        rightSlot = made.rightSlot;
        return made.leftSlot;
    }

    private static GameObject Part(PrimitiveType shape, Transform parent, Vector3 position, Vector3 scale, Color color, string name)
    {
        GameObject part = RuntimeMaterials.Primitive(shape);
        part.name = name;
        Destroy(part.GetComponent<Collider>());
        part.transform.SetParent(parent, false);
        part.transform.localPosition = position;
        part.transform.localScale = scale;
        part.GetComponent<Renderer>().material.color = color;
        return part;
    }
}
