using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;

// A car anyone can drive about in (not a bus: no passengers, no trip - Vehicle in car mode): a
// front-wheel-drive hot hatch, a rear-wheel-drive coupe and a four-wheel-drive super saloon, each
// fast and strong. Its profile (Profiles, by the car's id) sets the engine and gearbox, which
// wheels drive, the weight-bearing numbers (brakes, grip, steering, suspension, air drag) and its
// sound; Vehicle applies it in Awake. The model is Assets/Models/cars/<id>.glb (built into a
// prefab by the editor's car builder, CarSetup), its cluster and centre console its own
// (ClusterModels: Cluster_<id>, Console_<id>).
//
// It lives in the world with the bus: when the world's origin moves (WorldOrigin, the bus's
// section along the route), the machine that moves the car moves it with the world.
[RequireComponent(typeof(Vehicle))]
public class Car : NetworkBehaviour
{
    public enum Drive : byte { Front, Rear, All }

    public class Profile
    {
        public string Id;
        public string Name;
        public Drive Drive;
        public float FrontShare;        // four-wheel drive: share of the torque to the front axle
        public float Horsepower;
        public float TopKmh;            // for the dealer card / display
        public float PeakTorque;        // Nm
        public Vector2 TorqueBand;      // rpm the peak holds over
        public float IdleRpm, RedlineRpm;
        public float[] Ratios;
        public float FinalDrive;
        public float MaxBoostBar;
        public float Mass;              // kg (the editor sets the body's mass)
        public float BrakeForce;        // N, all four wheels together
        public float DragArea;          // Cd x frontal area, m²
        public float MaxSteerAngle;
        public float TireFriction;
        public float SuspensionFrequency;
        public BusCatalog.Voice Voice;
    }

    public static readonly Profile[] Profiles =
    {
        new Profile { Id = "Car_Hatch", Name = "Şimşek GTi", Drive = Drive.Front, Horsepower = 300f, TopKmh = 255f,
            PeakTorque = 400f, TorqueBand = new Vector2(2000f, 5200f), IdleRpm = 850f, RedlineRpm = 7000f,
            Ratios = new[] { 3.46f, 2.12f, 1.48f, 1.13f, 0.90f, 0.75f }, FinalDrive = 3.90f, MaxBoostBar = 1.6f,
            Mass = 1400f, BrakeForce = 19000f, DragArea = 0.68f, MaxSteerAngle = 36f, TireFriction = 1.35f, SuspensionFrequency = 1.7f,
            Voice = new BusCatalog.Voice { pitch = 2.3f, clatter = 0.15f, growl = 0.55f, exhaust = 1.1f, turbo = 1.4f, loudness = 0.85f, brightness = 1.5f, horn = 1.6f } },
        new Profile { Id = "Car_Coupe", Name = "Kartal GT", Drive = Drive.Rear, Horsepower = 540f, TopKmh = 310f,
            PeakTorque = 640f, TorqueBand = new Vector2(3000f, 6200f), IdleRpm = 800f, RedlineRpm = 7800f,
            Ratios = new[] { 4.71f, 3.14f, 2.11f, 1.67f, 1.29f, 1.00f, 0.84f, 0.67f }, FinalDrive = 3.15f, MaxBoostBar = 1.2f,
            Mass = 1580f, BrakeForce = 23000f, DragArea = 0.62f, MaxSteerAngle = 34f, TireFriction = 1.45f, SuspensionFrequency = 1.9f,
            Voice = new BusCatalog.Voice { pitch = 1.9f, clatter = 0.05f, growl = 1.6f, exhaust = 1.8f, turbo = 0.5f, loudness = 1.1f, brightness = 1.25f, horn = 1.4f } },
        new Profile { Id = "Car_Rally", Name = "Boran RS", Drive = Drive.All, FrontShare = 0.4f, Horsepower = 620f, TopKmh = 300f,
            PeakTorque = 780f, TorqueBand = new Vector2(2400f, 5600f), IdleRpm = 850f, RedlineRpm = 7200f,
            Ratios = new[] { 3.90f, 2.60f, 1.82f, 1.38f, 1.08f, 0.85f, 0.66f }, FinalDrive = 3.40f, MaxBoostBar = 2.0f,
            Mass = 1700f, BrakeForce = 25000f, DragArea = 0.72f, MaxSteerAngle = 35f, TireFriction = 1.3f, SuspensionFrequency = 1.8f,
            Voice = new BusCatalog.Voice { pitch = 2.0f, clatter = 0.1f, growl = 1.3f, exhaust = 1.5f, turbo = 1.6f, loudness = 1.05f, brightness = 1.3f, horn = 1.5f } },
    };

    [SerializeField] private string id = "Car_Hatch";

    public string Id => id;
    public Profile Spec => System.Array.Find(Profiles, p => p.Id == id) ?? Profiles[0];

    public static Profile Find(string carId) => System.Array.Find(Profiles, p => p.Id == carId);

    // Held still until the terminal it parks at is built (TripManager.ParkCars): the scene's
    // ground isn't there before the route is, and a car left free would fall through.
    private bool parked;

    private void OnEnable() => WorldOrigin.Shifted += OnWorldShifted;
    private void OnDisable() => WorldOrigin.Shifted -= OnWorldShifted;

    // Off the route's ground (there's no floor under the far scenery) it falls through the
    // world: once it's dropped for a while with nothing at all beneath it, the machine that
    // moves it puts it back on the road - the nearest stretch of the route, our right lane.
    private const float FallRecoverAfter = 1.5f;
    private float fallingFor;

    private void Update()
    {
        if (IsSpawned && !IsOwner)
            return;
        CheckFallen(Time.deltaTime);
    }

    private void CheckFallen(float dt)
    {
        if (!TryGetComponent(out Rigidbody body) || body.isKinematic || body.linearVelocity.y > -6f)
        {
            fallingFor = 0f;
            return;
        }
        fallingFor += dt;
        if (fallingFor < FallRecoverAfter)
            return;
        // Anything under it (the ray starts below its own body): only falling, it lands.
        if (Physics.Raycast(transform.position + Vector3.down * 3f, Vector3.down, 400f, ~0, QueryTriggerInteraction.Ignore))
        {
            fallingFor = 0f;
            return;
        }
        fallingFor = 0f;
        RoadGenerator road = RoadGenerator.Instance;
        if (road == null || !road.IsFixedRoute)
            return;
        float progress = road.ProgressAlong(transform.position, out _);
        if (!road.SampleRoute(progress, out Vector3 center, out Vector3 direction))
            return;
        Vector3 spot = center + Vector3.Cross(Vector3.up, direction) * 3f;
        float best = float.MaxValue;
        Vector3 ground = spot;
        foreach (RaycastHit hit in Physics.RaycastAll(spot + Vector3.up * 20f, Vector3.down, 60f, ~0, QueryTriggerInteraction.Ignore))
        {
            if (hit.distance >= best || hit.collider.GetComponentInParent<Vehicle>() != null || hit.collider.GetComponentInParent<PlayerController>() != null)
                continue;
            best = hit.distance;
            ground = hit.point;
        }
        Vector3 position = ground + Vector3.up * 0.4f;
        Quaternion rotation = Quaternion.LookRotation(direction, Vector3.up) * Quaternion.Euler(0f, 90f, 0f); // its front (-X) along the road
        Place(body, position, rotation);
        if (TryGetComponent(out Vehicle vehicle) && vehicle.IsOccupied)
            TripHud.Toast("Araba yoldan çıkıp düştü - yola geri alındı.", WorldIcons.Kind.Info);
    }

    private void Place(Rigidbody body, Vector3 position, Quaternion rotation)
    {
        body.linearVelocity = Vector3.zero;
        body.angularVelocity = Vector3.zero;
        body.position = position;
        body.rotation = rotation;
        transform.SetPositionAndRotation(position, rotation);
        Physics.SyncTransforms();
        if (IsSpawned && TryGetComponent(out NetworkTransform networkTransform))
            networkTransform.Teleport(position, rotation, transform.localScale);
    }

    private void FixedUpdate()
    {
        if (parked || (IsSpawned && !IsServer) || !TryGetComponent(out Rigidbody body))
            return;
        if (TryGetComponent(out Vehicle vehicle) && vehicle.IsOccupied)
        {
            parked = true; // someone drives it already
            return;
        }
        body.isKinematic = true;
    }

    // Into a parking bay (the server, which holds a car nobody drives): stopped dead, the
    // physics let go.
    public void ServerPark(Vector3 position, Quaternion rotation)
    {
        if (IsSpawned && !IsOwner)
            return;
        Rigidbody body = GetComponent<Rigidbody>();
        body.isKinematic = false;
        Place(body, position, rotation);
        parked = true;
    }

    // The world moved by 'delta': the machine that moves this car (its owner; the server for one
    // nobody drives, or before the game is networked) moves it along; the others get it moved.
    private void OnWorldShifted(Vector3 delta)
    {
        if (IsSpawned && !IsOwner)
            return;
        Rigidbody body = GetComponent<Rigidbody>();
        Vector3 position = transform.position + delta;
        if (body != null)
            body.position = position;
        transform.position = position;
        Physics.SyncTransforms();
        if (IsSpawned && TryGetComponent(out NetworkTransform networkTransform))
            networkTransform.Teleport(position, transform.rotation, transform.localScale);
    }
}
