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
// Every peer gets the cars as a short list of states (model, color, direction, distance along
// the route, sideways offset, speed) a few times a second and moves them in between itself.
// Each car is a kinematic body with a box collider, so the bus hits them. The models are
// Assets/Models/vehicles/traffic/Traffic_*.glb (front +Z, origin at the bottom center,
// Wheel_* parts spin, "Car_Paint" takes the car's color); boxes without them.
public class TrafficManager : NetworkBehaviour
{
    public enum Model : byte { Hatchback, Sedan, Wagon, SUV, Taxi, Van, Pickup, Minibus, BoxTruck, Semi }

    public struct Car : INetworkSerializable, System.IEquatable<Car>
    {
        public byte model;    // 255: no car in this slot
        public byte color;
        public sbyte direction; // +1 our way, -1 oncoming
        public float distance;  // along the route (its center line distances)
        public float lateral;   // + right of our carriageway's center line
        public float speed;     // m/s

        public bool Active => model != 255;

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref model);
            serializer.SerializeValue(ref color);
            serializer.SerializeValue(ref direction);
            serializer.SerializeValue(ref distance);
            serializer.SerializeValue(ref lateral);
            serializer.SerializeValue(ref speed);
        }

        public bool Equals(Car other) => model == other.model && distance == other.distance && lateral == other.lateral && speed == other.speed;
    }

    // Length, width, height (m) of each model, for spacing and the placeholder boxes.
    private static readonly Vector3[] Sizes =
    {
        new Vector3(4.0f, 1.75f, 1.5f), new Vector3(4.6f, 1.8f, 1.48f), new Vector3(4.6f, 1.8f, 1.5f), new Vector3(4.5f, 1.85f, 1.68f),
        new Vector3(4.6f, 1.8f, 1.48f), new Vector3(4.4f, 1.85f, 1.85f), new Vector3(5.3f, 1.85f, 1.8f), new Vector3(6.0f, 2.0f, 2.5f),
        new Vector3(7.6f, 2.4f, 3.3f), new Vector3(16.5f, 2.5f, 4.0f),
    };
    private static readonly float[] SpawnWeights = { 14f, 18f, 8f, 12f, 8f, 10f, 8f, 6f, 8f, 8f };
    private static readonly Color[] Paints =
    {
        new Color(0.92f, 0.92f, 0.92f), new Color(0.7f, 0.71f, 0.73f), new Color(0.38f, 0.39f, 0.41f), new Color(0.08f, 0.08f, 0.09f),
        new Color(0.12f, 0.2f, 0.42f), new Color(0.55f, 0.08f, 0.07f), new Color(0.78f, 0.72f, 0.6f), new Color(0.18f, 0.32f, 0.22f),
    };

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
    private const float GiveUpAfter = 40f;
    private float nextSync;

    // Every peer: the cars as built, and where it has them between updates.
    private class Shown
    {
        public GameObject root;
        public Rigidbody body;
        public Transform[] wheels;
        public float wheelRadius = 0.33f;
        public byte model, color;
        public float distance, lateral;
    }
    private readonly List<Shown> shown = new List<Shown>();
    private Vehicle bus;
    private static readonly int GltfBaseColor = Shader.PropertyToID("baseColorFactor");
    private static readonly int UrpBaseColor = Shader.PropertyToID("_BaseColor");

    // Server, each step: the bus's hull in the world (its front is local -X).
    private Vector3 busCenter, busForward, busRight;
    private float busHalfLength, busHalfWidth;

    private RoadGenerator Road => RoadGenerator.Instance != null && RoadGenerator.Instance.IsFixedRoute ? RoadGenerator.Instance : null;

    private void Awake() => cars = new NetworkList<Car>();

    public override void OnNetworkSpawn()
    {
        if (IsServer)
        {
            desiredSpeed = new float[carCount];
            targetLateral = new float[carCount];
            stoppedFor = new float[carCount];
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

    public override void OnDestroy()
    {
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
        if (bus == null)
            bus = FindAnyObjectByType<Vehicle>();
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
            float wanted = desiredSpeed[i];

            // What's ahead in this lane: other cars, and the bus.
            float gap = float.MaxValue, leaderSpeed = wanted;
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
                float g = (busProgress - car.distance) * car.direction - halfLength - BusHalfLength;
                if (g > -1f && g < gap)
                {
                    gap = g;
                    leaderSpeed = Mathf.Max(0f, busSpeed * car.direction);
                }
            }
            float busInTheWay = BusInTheWay(road, car, halfLength);
            if (busInTheWay < gap)
            {
                gap = busInTheWay;
                leaderSpeed = 0f;
            }

            // Keep a safe gap (a couple of seconds, at least 6 m), easing in behind.
            float safeGap = 6f + car.speed * 1.6f;
            float target = wanted;
            if (gap < safeGap * 2.5f)
                target = Mathf.Min(wanted, Mathf.Lerp(0f, leaderSpeed, Mathf.InverseLerp(4f, safeGap, gap)) + Mathf.Max(0f, gap - safeGap) * 0.3f);
            if (gap < 4f)
                target = 0f;
            float accel = target > car.speed ? 2f : 7f;
            car.speed = Mathf.MoveTowards(car.speed, target, accel * dt);

            // Pass slower traffic, then move back over.
            bool forward = car.direction > 0;
            float slowLane = forward ? OurSlowLane : OncomingSlowLane, fastLane = forward ? OurFastLane : OncomingFastLane;
            bool settled = Mathf.Abs(car.lateral - targetLateral[i]) < 0.05f;
            bool isTruck = car.model >= (byte)Model.BoxTruck;
            if (settled)
            {
                if (Mathf.Approximately(targetLateral[i], slowLane) && gap < 70f && leaderSpeed < wanted - 2.5f
                    && LaneFree(road, i, fastLane, car, 35f, 25f, busProgress, busLateral))
                    targetLateral[i] = fastLane;
                else if (Mathf.Approximately(targetLateral[i], fastLane) && (isTruck || Random.value < 0.01f || (gap < 40f && leaderSpeed < 1f))
                         && LaneFree(road, i, slowLane, car, 60f, 20f, busProgress, busLateral))
                    targetLateral[i] = slowLane;
            }
            car.lateral = Mathf.MoveTowards(car.lateral, targetLateral[i], 1.1f * dt);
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

    // How far this car can go before its lane runs into the bus where it really stands (any
    // stretch of route, any direction), looking 30 m ahead; MaxValue when it doesn't.
    private float BusInTheWay(RoadGenerator road, Car car, float halfLength)
    {
        for (int step = 0; step <= 6; step++)
        {
            float along = step * 5f;
            if (!road.SampleRoute(car.distance + (halfLength + along) * car.direction, out Vector3 center, out Vector3 direction))
                break;
            Vector3 point = center + Vector3.Cross(Vector3.up, direction) * car.lateral - busCenter;
            if (Mathf.Abs(Vector3.Dot(point, busForward)) < busHalfLength + 1f
                && Mathf.Abs(Vector3.Dot(point, busRight)) < busHalfWidth + 1.2f
                && Mathf.Abs(point.y) < 4f)
                return Mathf.Max(0f, along - 2f);
        }
        return float.MaxValue;
    }

    // No car (or the bus) in 'lane' from 'behind' meters back to 'ahead' meters on - the bus
    // both where it is along the route and where it really stands.
    private bool LaneFree(RoadGenerator road, int self, float lane, Car car, float ahead, float behind, float busProgress, float busLateral)
    {
        Car there = car;
        there.lateral = lane;
        if (BusInTheWay(road, there, Sizes[car.model].x * 0.5f) < ahead)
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
        bool isTruck = model >= Model.BoxTruck;
        float distance;
        float lane;
        if (forward)
        {
            // Ahead in the slow lane, or catching up from behind in the fast one.
            bool behind = !isTruck && Random.value < 0.35f;
            distance = busProgress + (behind ? -Random.Range(spawnClear, behindDistance) : Random.Range(spawnClear + 100f, aheadDistance));
            lane = behind || (!isTruck && Random.value < 0.25f) ? OurFastLane : OurSlowLane;
        }
        else
        {
            distance = busProgress + Random.Range(spawnClear + 100f, aheadDistance);
            lane = !isTruck && Random.value < 0.4f ? OncomingFastLane : OncomingSlowLane;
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

        bool town = distance < townUntil;
        float kmh = town ? Random.Range(40f, 60f)
            : isTruck ? Random.Range(70f, 85f)
            : model == Model.Minibus ? Random.Range(85f, 100f)
            : Mathf.Approximately(lane, OurFastLane) || Mathf.Approximately(lane, OncomingFastLane) ? Random.Range(100f, 122f)
            : Random.Range(80f, 97f);
        desiredSpeed[index] = kmh / 3.6f;
        targetLateral[index] = lane;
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

    private void Show(float dt)
    {
        RoadGenerator road = Road;
        if (road == null)
            return;
        while (shown.Count < cars.Count)
            shown.Add(new Shown { model = 255 });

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
            view.lateral = Mathf.MoveTowards(view.lateral, car.lateral, 2f * dt);

            if (!road.SampleRoute(view.distance, out Vector3 center, out Vector3 direction))
                continue;
            Vector3 right = Vector3.Cross(Vector3.up, direction);
            Vector3 heading = direction * car.direction;
            if (road.SampleRoute(view.distance + 3f * car.direction, out Vector3 ahead, out _))
                heading = (ahead + right * view.lateral) - (center + right * view.lateral); // follows the climb
            Vector3 position = center + right * view.lateral + Vector3.up * 0.02f;
            Quaternion rotation = Quaternion.LookRotation(heading.sqrMagnitude > 0.01f ? heading : direction * car.direction, Vector3.up);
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

            float spin = car.speed / view.wheelRadius * Mathf.Rad2Deg * dt;
            foreach (Transform wheel in view.wheels)
                wheel.Rotate(spin, 0f, 0f, Space.Self);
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
        if (model != null)
        {
            Instantiate(model, view.root.transform, false);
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

    private static GameObject Part(PrimitiveType shape, Transform parent, Vector3 position, Vector3 scale, Color color, string name)
    {
        GameObject part = GameObject.CreatePrimitive(shape);
        part.name = name;
        Destroy(part.GetComponent<Collider>());
        part.transform.SetParent(parent, false);
        part.transform.localPosition = position;
        part.transform.localScale = scale;
        part.GetComponent<Renderer>().material.color = color;
        return part;
    }
}
