using System.Collections.Generic;
using UnityEngine;

// Everything about the inside of the bus: passenger seats, the cabin volume and how the
// ride feels. Lives on the bus root (next to its NetworkObject and Rigidbody).
//
// The bus colliders follow the model (walls with door openings, floor, roof, seats, stair
// ramps), so the conductor walks in through a door with their normal CharacterController.
// While their feet are inside cabinVolume the player parents to the bus so it carries them
// along (PlayerController). Passengers are snapped onto seat points.
public class BusInterior : MonoBehaviour
{
    public static readonly List<BusInterior> All = new List<BusInterior>();

    [SerializeField] private Transform[] seats;
    [SerializeField] private Bounds cabinVolume; // in this transform's local space
    [SerializeField] private Transform rideCenter; // mid-floor point used to measure the ride

    [Header("Boarding path (local space)")]
    // Where passengers line up outside the door (on the ground), then the walk in: bottom
    // of the stairs, top of the stairs, into the aisle. Seats are reached along the aisle.
    [SerializeField] private Vector3 doorOutside;
    // The front door on the body's side at ground level - lined up with a stop's Point_BusDoor
    // when pulling in (TripManager).
    [SerializeField] private Vector3 frontDoorOutside = new Vector3(-5.7f, 0f, 1.3f);
    [SerializeField] private Vector3[] doorToAisle;
    [SerializeField] private float aisleZ;
    // The hull's floor plan, for walking around the bus to the door instead of into it.
    [SerializeField] private Rect footprint;

    [Header("Doors")]
    // Door leaves (the model's own where it has one, placeholders otherwise), each carrying
    // its collider. Opening swings them out a little and slides them along the body, with a
    // hiss of air; Vehicle drives this from its replicated door state.
    [SerializeField] private GameObject[] doorPanels;
    [SerializeField] private float doorSeconds = 0.9f;
    // How far each door leaf slides back, in leaf widths: the front door clears its opening
    // fully (wider for the driver and the first passengers), the middle one most of it.
    [SerializeField] private float frontDoorSlide = 1.0f;
    [SerializeField] private float doorSlide = 0.95f;
    // Luggage bay doors: hinged at the top, they swing out and up with the passenger doors so
    // bags can go in and out.
    [SerializeField] private GameObject[] bayDoors;
    [SerializeField] private float bayDoorOpenAngle = 75f;

    private Vector3[] doorClosedLocal;
    private Vector3[] doorOutLocal;   // step out from the body
    private Vector3[] doorSlideLocal; // then along it
    private AudioSource[] doorSounds;
    // The door drive's rumble while a leaf moves (louder the faster it slides), and the warning
    // beeps as the doors close.
    private AudioSource[] doorMechanisms;
    private AudioClip closingBeeps;
    private Vector3[] bayClosedPosition;
    private Quaternion[] bayClosedRotation;
    private Vector3[] bayHinge;   // top outer edge, in bus space
    private float[] baySwingSign; // which way is out and up
    // Per leaf: 0 closed .. 1 open, where it's going, and its motion last frame (for the drive's
    // sound). The front and the rear door each have their own switch (Vehicle).
    private float[] leafAmount;
    private bool[] leafTarget;
    private float[] leafPose;
    private bool doorsKnown; // the first state arrived (posed at once, no sound)
    private float bayAmount;
    private bool bayTarget;
    private const string FrontDoorName = "Door_Front";

    // Server-only bookkeeping: which seat indices are taken.
    private bool[] occupied;
    private Rigidbody body;
    private TextMesh[] seatLabels;

    private Vector3 lastRidePosition;
    private bool hasRideSample;

    public int SeatCount => seats != null ? seats.Length : 0;
    public float AisleZ => aisleZ; // the aisle's middle, across the bus (local z)
    public float FloorY => rideCenter != null ? transform.InverseTransformPoint(rideCenter.position).y : 0f; // the deck (local y)
    public float Speed { get; private set; }
    // Horizontal acceleration passengers feel (braking, cornering, crashes), smoothed - and its
    // parts: along the bus (+ speeding up) and across it (+ pushed to the right, i.e. turning left).
    public float RideAcceleration { get; private set; }
    public float RideLongitudinal { get; private set; }
    public float RideLateral { get; private set; }
    private Vehicle rideVehicle;
    private float lastRideSpeed;
    private float lastRideYaw;
    private bool hasRideHeading;

    public Transform GetSeat(int index) => seats != null && index >= 0 && index < seats.Length ? seats[index] : null;

    private void Awake()
    {
        body = GetComponent<Rigidbody>();
        CreateSeatLabels();
    }

    private void OnEnable()
    {
        All.Add(this);
        WorldOrigin.Shifted += OnWorldShifted;
    }

    private void OnDisable()
    {
        All.Remove(this);
        WorldOrigin.Shifted -= OnWorldShifted;
    }

    // The world's origin moved (WorldOrigin) - the bus with it: not a step it drove.
    private void OnWorldShifted(Vector3 delta) => lastRidePosition += delta;

    // Whether the model has a door besides the front one (the middle one, the passengers').
    public bool HasRearDoor
    {
        get
        {
            if (doorPanels == null)
                return false;
            foreach (GameObject panel in doorPanels)
            {
                if (panel != null && panel.name != FrontDoorName)
                    return true;
            }
            return false;
        }
    }

    private bool IsFrontLeaf(int i) => doorPanels[i] != null && (doorPanels[i].name == FrontDoorName || !HasRearDoor);

    public void ApplyDoors(bool frontOpen, bool rearOpen)
    {
        if ((doorPanels == null || doorPanels.Length == 0) && (bayDoors == null || bayDoors.Length == 0))
            return;
        PrepareDoors();

        bool first = !doorsKnown;
        doorsKnown = true;
        bayTarget = frontOpen || rearOpen;
        if (first)
            bayAmount = bayTarget ? 1f : 0f;
        for (int i = 0; i < doorPanels.Length; i++)
        {
            bool open = IsFrontLeaf(i) ? frontOpen : rearOpen;
            bool changed = leafTarget[i] != open;
            leafTarget[i] = open;
            if (first)
            {
                leafAmount[i] = open ? 1f : 0f; // the state we joined in: no animation, no sound
                leafPose[i] = leafAmount[i];
                continue;
            }
            AudioSource sound = doorSounds[i];
            if (!changed || sound == null)
                continue;
            sound.pitch = open ? 1f : 0.9f;
            sound.Play();
            if (!open)
                sound.PlayOneShot(closingBeeps, 0.55f);
        }
        if (first)
            PoseDoors();
    }

    private void PrepareDoors()
    {
        if (doorClosedLocal != null)
            return;

        PrepareBayDoors();
        doorPanels ??= new GameObject[0];
        int count = doorPanels.Length;
        doorClosedLocal = new Vector3[count];
        doorOutLocal = new Vector3[count];
        doorSlideLocal = new Vector3[count];
        doorSounds = new AudioSource[count];
        doorMechanisms = new AudioSource[count];
        leafAmount = new float[count];
        leafTarget = new bool[count];
        leafPose = new float[count];
        AudioClip hiss = ProceduralAudio.AirHiss("DoorHiss", 0.9f, 0.25f, 600f, 6000f, 1357);
        AudioClip drive = BuildDoorDrive();
        closingBeeps = BuildClosingBeeps();
        float scale = Mathf.Max(0.0001f, Mathf.Abs(transform.lossyScale.x));

        for (int i = 0; i < count; i++)
        {
            GameObject panel = doorPanels[i];
            if (panel == null)
                continue;
            Transform leaf = panel.transform;
            doorClosedLocal[i] = leaf.localPosition;

            // Width along the bus, measured in this (bus) space from every part of the leaf - a
            // world-space box would be skewed whenever the bus isn't lined up with the world axes.
            Bounds world = new Bounds(leaf.position, Vector3.zero);
            Bounds local = new Bounds(transform.InverseTransformPoint(leaf.position), Vector3.zero);
            bool any = false;
            foreach (Renderer part in panel.GetComponentsInChildren<Renderer>())
            {
                if (part.GetComponent<TextMesh>() != null)
                    continue; // the company name riding on the leaf (BusLivery) isn't the door
                Bounds own = part.localBounds;
                for (int c = 0; c < 8; c++)
                {
                    Vector3 corner = part.transform.TransformPoint(own.center + Vector3.Scale(own.extents,
                        new Vector3((c & 1) == 0 ? -1 : 1, (c & 2) == 0 ? -1 : 1, (c & 4) == 0 ? -1 : 1)));
                    if (!any)
                    {
                        world = new Bounds(corner, Vector3.zero);
                        local = new Bounds(transform.InverseTransformPoint(corner), Vector3.zero);
                        any = true;
                    }
                    world.Encapsulate(corner);
                    local.Encapsulate(transform.InverseTransformPoint(corner));
                }
            }
            float width = local.size.x;

            float outward = Mathf.Sign(transform.InverseTransformPoint(world.center).z - cabinVolume.center.z);
            doorOutLocal[i] = new Vector3(0f, 0f, outward * 0.12f / scale);
            doorSlideLocal[i] = new Vector3(width * (panel.name == "Door_Front" ? frontDoorSlide : doorSlide), 0f, 0f);

            AudioSource sound = ProceduralAudio.AddLoopSource(panel, hiss, 2f, 40f);
            sound.loop = false;
            sound.volume = 0.5f;
            doorSounds[i] = sound;

            GameObject mechanism = new GameObject("DoorDrive");
            mechanism.transform.SetParent(panel.transform, false);
            doorMechanisms[i] = ProceduralAudio.AddLoopSource(mechanism, drive, 1.5f, 30f);
            doorMechanisms[i].volume = 0f;
        }
    }

    // The drive: a low motor hum with the rollers' rattle in the rails. One seamless second.
    private static AudioClip BuildDoorDrive()
    {
        int rate = ProceduralAudio.SampleRate;
        float[] samples = ProceduralAudio.BandNoise(rate, 150f, 1400f, new System.Random(9182));
        float[] rattle = ProceduralAudio.BandNoise(rate, 1800f, 5000f, new System.Random(9183));
        for (int i = 0; i < rate; i++)
        {
            float t = (float)i / rate;
            float hum = Mathf.Sin(2f * Mathf.PI * 100f * t) * 0.5f + Mathf.Sin(2f * Mathf.PI * 200f * t) * 0.25f;
            float tick = Mathf.Pow(Mathf.Max(0f, Mathf.Sin(2f * Mathf.PI * 23f * t)), 12f); // roller over rail joints
            samples[i] = samples[i] * 0.6f + hum * 0.35f + rattle[i] * tick * 0.8f;
        }
        return ProceduralAudio.ToClip("DoorDrive", samples, 0.7f);
    }

    // "Kapı kapanıyor": three short high beeps.
    private static AudioClip BuildClosingBeeps()
    {
        int rate = ProceduralAudio.SampleRate;
        int length = Mathf.RoundToInt(0.9f * rate);
        float[] samples = new float[length];
        for (int b = 0; b < 3; b++)
        {
            int start = Mathf.RoundToInt(b * 0.3f * rate);
            int count = Mathf.RoundToInt(0.16f * rate);
            for (int i = 0; i < count && start + i < length; i++)
            {
                float t = (float)i / rate;
                float edge = Mathf.Clamp01(t / 0.004f) * Mathf.Clamp01((0.16f - t) / 0.01f);
                samples[start + i] = (Mathf.Sin(2f * Mathf.PI * 2350f * t) * 0.8f + Mathf.Sin(2f * Mathf.PI * 4700f * t) * 0.15f) * edge;
            }
        }
        return ProceduralAudio.ToClip("DoorBeeps", samples, 0.6f);
    }

    private void Update()
    {
        UpdateRideAcceleration(Time.deltaTime);
        if (!doorsKnown || doorClosedLocal == null)
            return;
        float step = Time.deltaTime / Mathf.Max(0.05f, doorSeconds);
        bool moved = false;
        for (int i = 0; i < leafAmount.Length; i++)
        {
            float target = leafTarget[i] ? 1f : 0f;
            if (Mathf.Approximately(leafAmount[i], target))
            {
                DriveSound(i, 0f);
                continue;
            }
            leafAmount[i] = Mathf.MoveTowards(leafAmount[i], target, step);
            moved = true;
            // How fast the leaf moves now (the plug-out then slide curve), 1 at full speed.
            float pose = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(leafAmount[i] / 0.3f)) * 0.3f + Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((leafAmount[i] - 0.3f) / 0.7f)) * 0.7f;
            float rate = Mathf.Abs(pose - leafPose[i]) / Mathf.Max(0.0001f, Time.deltaTime) * doorSeconds;
            leafPose[i] = pose;
            DriveSound(i, Mathf.Clamp01(rate / 1.5f));
        }
        float bayGoal = bayTarget ? 1f : 0f;
        if (!Mathf.Approximately(bayAmount, bayGoal))
        {
            bayAmount = Mathf.MoveTowards(bayAmount, bayGoal, step);
            moved = true;
        }
        if (moved)
            PoseDoors();
    }

    private void DriveSound(int leaf, float level)
    {
        AudioSource drive = doorMechanisms != null && leaf < doorMechanisms.Length ? doorMechanisms[leaf] : null;
        if (drive == null)
            return;
        drive.volume = Mathf.MoveTowards(drive.volume, level * 0.4f, Time.deltaTime * 6f);
        drive.pitch = 0.85f + level * 0.3f;
        if (drive.volume > 0.001f && !drive.isPlaying)
            drive.Play();
        else if (drive.volume <= 0.001f && drive.isPlaying)
            drive.Stop();
    }

    private void PrepareBayDoors()
    {
        int count = bayDoors != null ? bayDoors.Length : 0;
        bayClosedPosition = new Vector3[count];
        bayClosedRotation = new Quaternion[count];
        bayHinge = new Vector3[count];
        baySwingSign = new float[count];
        for (int i = 0; i < count; i++)
        {
            GameObject door = bayDoors[i];
            if (door == null)
                continue;
            bayClosedPosition[i] = door.transform.localPosition;
            bayClosedRotation[i] = door.transform.localRotation;
            Renderer renderer = door.GetComponentInChildren<Renderer>();
            Bounds world = renderer != null ? renderer.bounds : new Bounds(door.transform.position, Vector3.one);
            Vector3 center = transform.InverseTransformPoint(world.center);
            Vector3 size = transform.InverseTransformVector(world.size);
            float side = Mathf.Sign(center.z - cabinVolume.center.z);
            bayHinge[i] = new Vector3(center.x, center.y + Mathf.Abs(size.y) * 0.5f, center.z);
            // Rotating about +X swings the bottom edge toward -Z, so the +Z side turns the other way.
            baySwingSign[i] = -side;
        }
    }

    // Plug-door motion: out from the body first, then sliding along it.
    private void PoseDoors()
    {
        if (doorClosedLocal == null || doorClosedLocal.Length != doorPanels.Length)
            return; // not prepared for these leaves (PrepareDoors runs before the first pose)
        for (int i = 0; i < doorPanels.Length; i++)
        {
            if (doorPanels[i] == null)
                continue;
            float outAmount = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(leafAmount[i] / 0.3f));
            float slideAmount = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((leafAmount[i] - 0.3f) / 0.7f));
            doorPanels[i].transform.localPosition = doorClosedLocal[i] + doorOutLocal[i] * outAmount + doorSlideLocal[i] * slideAmount;
        }

        float swing = Mathf.SmoothStep(0f, 1f, bayAmount) * bayDoorOpenAngle;
        for (int i = 0; i < (bayDoors != null ? bayDoors.Length : 0); i++)
        {
            if (bayDoors[i] == null)
                continue;
            Quaternion turn = Quaternion.AngleAxis(swing * baySwingSign[i], Vector3.right);
            bayDoors[i].transform.localPosition = bayHinge[i] + turn * (bayClosedPosition[i] - bayHinge[i]);
            bayDoors[i].transform.localRotation = turn * bayClosedRotation[i];
        }
    }

    // Seat numbers above each backrest (what the ticket's seat refers to), turned to face
    // whoever is looking.
    private void CreateSeatLabels()
    {
        if (seats == null)
            return;
        Font font = UiTheme.Font;
        seatLabels = new TextMesh[seats.Length];
        for (int i = 0; i < seats.Length; i++)
        {
            if (seats[i] == null)
                continue;
            GameObject labelObj = new GameObject($"SeatNumber_{i + 1}");
            labelObj.transform.SetParent(seats[i], false);
            labelObj.transform.position = seats[i].position + Vector3.up * 0.75f;
            TextMesh text = labelObj.AddComponent<TextMesh>();
            text.font = font;
            text.text = (i + 1).ToString();
            text.fontSize = 40;
            text.characterSize = 0.02f / Mathf.Max(0.0001f, labelObj.transform.lossyScale.x);
            text.anchor = TextAnchor.MiddleCenter;
            text.color = new Color(1f, 0.9f, 0.4f);
            labelObj.GetComponent<MeshRenderer>().sharedMaterial = UiTheme.Text3DMaterial;
            seatLabels[i] = text;
        }
    }

    private void LateUpdate()
    {
        if (seatLabels == null)
            return;
        Camera viewer = Camera.main;
        if (viewer == null)
            return;
        Vector3 eye = viewer.transform.position;
        foreach (TextMesh label in seatLabels)
        {
            if (label == null)
                continue;
            Vector3 away = label.transform.position - eye;
            // Only nearby ones are worth turning (and readable).
            bool near = away.sqrMagnitude < 64f;
            label.gameObject.SetActive(near);
            if (near && away.sqrMagnitude > 0.0001f)
                label.transform.rotation = Quaternion.LookRotation(away);
        }
    }

    public bool Contains(Vector3 worldPosition) => cabinVolume.Contains(transform.InverseTransformPoint(worldPosition));

    public static BusInterior FindContaining(Vector3 worldPosition)
    {
        foreach (BusInterior interior in All)
        {
            if (interior.Contains(worldPosition))
                return interior;
        }
        return null;
    }

    // Server only. The ticket's seat if it's free, otherwise a random free one; -1 when the
    // bus is full. The claim is kept through a rest stop, so they come back to the same seat.
    public int ClaimSeat(int preferred = -1)
    {
        if (seats == null || seats.Length == 0)
            return -1;
        if (occupied == null || occupied.Length != seats.Length)
            occupied = new bool[seats.Length];

        if (preferred >= 0 && preferred < seats.Length && !occupied[preferred])
        {
            occupied[preferred] = true;
            return preferred;
        }

        int start = Random.Range(0, seats.Length);
        for (int i = 0; i < seats.Length; i++)
        {
            int index = (start + i) % seats.Length;
            if (!occupied[index])
            {
                occupied[index] = true;
                return index;
            }
        }
        return -1;
    }

    // Server: every seat free again for a new trip.
    public void ResetSeats() => occupied = null;

    public Vector3 DoorOutsideWorld => transform.TransformPoint(doorOutside);
    public Vector3 FrontDoorWorld => transform.TransformPoint(frontDoorOutside);
    // The passenger doors' leaves (each slides on its own when the doors open).
    public System.Collections.Generic.IReadOnlyList<GameObject> DoorPanels => doorPanels ?? new GameObject[0];

    // Walk from the door to a seat, in local space (the bus may move while they walk):
    // up the stairs, along the aisle, then sideways into the seat.
    public List<Vector3> BoardingPathLocal(int seat)
    {
        var path = new List<Vector3>();
        if (doorToAisle != null)
            path.AddRange(doorToAisle);

        Transform seatTransform = GetSeat(seat);
        if (seatTransform != null && path.Count > 0)
        {
            float floorY = path[path.Count - 1].y;
            Vector3 seatLocal = transform.InverseTransformPoint(seatTransform.position);
            path.Add(new Vector3(seatLocal.x, floorY, aisleZ));
            path.Add(new Vector3(seatLocal.x, floorY, seatLocal.z));
        }
        return path;
    }

    // The same walk backwards, from the seat out to the ground outside the door.
    public List<Vector3> AlightingPathLocal(int seat)
    {
        List<Vector3> path = BoardingPathLocal(seat);
        path.Reverse();
        path.Add(doorOutside);
        return path;
    }

    // Unit vector from the bus toward its door side, flat - where stops go.
    public Vector3 DoorSideWorld
    {
        get
        {
            Vector3 side = DoorOutsideWorld - transform.TransformPoint(new Vector3(doorOutside.x, doorOutside.y, aisleZ));
            side.y = 0f;
            return side.sqrMagnitude > 0.0001f ? side.normalized : transform.right;
        }
    }

    // Route (world waypoints, ending at 'to') from 'from' around the bus: straight if the
    // bus isn't in the way, otherwise via the corners of the floor plan widened by
    // marginWorld - the shortest way round (visibility graph over the four corners).
    public List<Vector3> RouteAround(Vector3 from, Vector3 to, float marginWorld)
    {
        float scale = Mathf.Max(0.0001f, Mathf.Abs(transform.lossyScale.x));
        float margin = marginWorld / scale;
        Rect obstacle = Expand(footprint, 0.35f / scale); // hull plus a body width
        Rect around = Expand(footprint, margin);

        Vector3 fromLocal = transform.InverseTransformPoint(from);
        Vector3 toLocal = transform.InverseTransformPoint(to);
        var nodes = new List<Vector2>
        {
            new Vector2(fromLocal.x, fromLocal.z),
            new Vector2(toLocal.x, toLocal.z),
            new Vector2(around.xMin, around.yMin), new Vector2(around.xMax, around.yMin),
            new Vector2(around.xMax, around.yMax), new Vector2(around.xMin, around.yMax),
        };

        var route = new List<Vector3>();
        if (!SegmentCrosses(nodes[0], nodes[1], obstacle) || obstacle.Contains(nodes[0]))
        {
            route.Add(to);
            return route;
        }

        // Dijkstra over 6 nodes.
        int count = nodes.Count;
        float[] distance = new float[count];
        int[] previous = new int[count];
        bool[] done = new bool[count];
        for (int i = 0; i < count; i++)
        {
            distance[i] = float.MaxValue;
            previous[i] = -1;
        }
        distance[0] = 0f;
        for (int step = 0; step < count; step++)
        {
            int current = -1;
            for (int i = 0; i < count; i++)
            {
                if (!done[i] && (current < 0 || distance[i] < distance[current]))
                    current = i;
            }
            if (current < 0 || distance[current] == float.MaxValue)
                break;
            done[current] = true;
            for (int next = 0; next < count; next++)
            {
                if (done[next] || SegmentCrosses(nodes[current], nodes[next], obstacle))
                    continue;
                float candidate = distance[current] + Vector2.Distance(nodes[current], nodes[next]);
                if (candidate < distance[next])
                {
                    distance[next] = candidate;
                    previous[next] = current;
                }
            }
        }

        if (previous[1] < 0)
        {
            route.Add(to);
            return route;
        }
        for (int node = 1; node != 0; node = previous[node])
        {
            Vector3 local = new Vector3(nodes[node].x, toLocal.y, nodes[node].y);
            route.Insert(0, node == 1 ? to : transform.TransformPoint(local));
        }
        return route;
    }

    private static Rect Expand(Rect rect, float amount) =>
        Rect.MinMaxRect(rect.xMin - amount, rect.yMin - amount, rect.xMax + amount, rect.yMax + amount);

    // Liang-Barsky: does segment a-b pass through the rectangle's interior?
    private static bool SegmentCrosses(Vector2 a, Vector2 b, Rect rect)
    {
        const float inset = 0.01f; // corners of the widened rect lie outside; edges don't count
        Rect inner = Rect.MinMaxRect(rect.xMin + inset, rect.yMin + inset, rect.xMax - inset, rect.yMax - inset);
        Vector2 d = b - a;
        float t0 = 0f, t1 = 1f;
        float[] p = { -d.x, d.x, -d.y, d.y };
        float[] q = { a.x - inner.xMin, inner.xMax - a.x, a.y - inner.yMin, inner.yMax - a.y };
        for (int i = 0; i < 4; i++)
        {
            if (Mathf.Approximately(p[i], 0f))
            {
                if (q[i] < 0f)
                    return false;
                continue;
            }
            float r = q[i] / p[i];
            if (p[i] < 0f)
                t0 = Mathf.Max(t0, r);
            else
                t1 = Mathf.Min(t1, r);
            if (t0 > t1)
                return false;
        }
        return true;
    }

    // Measured from positions rather than the Rigidbody, so it works on every peer - the bus
    // is kinematic (network-driven) everywhere except the driver's machine.
    private void FixedUpdate()
    {
        Transform reference = rideCenter != null ? rideCenter : transform;
        Vector3 position = reference.position;
        float dt = Time.fixedDeltaTime;

        if (!hasRideSample)
        {
            lastRidePosition = position;
            hasRideSample = true;
            return;
        }

        Vector3 velocity = (position - lastRidePosition) / dt;
        lastRidePosition = position;

        Speed = new Vector3(velocity.x, 0f, velocity.z).magnitude;
    }

    // From the bus's speed (synced and smoothed on every peer) and how fast it turns, not from
    // positions: on a peer where the bus is moved over the network, the fixed steps see it move
    // in uneven hops (two frames' worth, then one, then none), and differentiating that twice
    // read a gentle 1-2 m/s² as hundreds - a drink in hand emptied the moment the bus moved.
    private void UpdateRideAcceleration(float dt)
    {
        if (rideVehicle == null)
            rideVehicle = GetComponentInParent<Vehicle>();
        if (rideVehicle == null || dt <= 0f)
            return;
        float speed = rideVehicle.ForwardSpeed;
        float yaw = transform.eulerAngles.y;
        if (!hasRideHeading)
        {
            hasRideHeading = true;
            lastRideSpeed = speed;
            lastRideYaw = yaw;
            return;
        }
        float along = Mathf.Clamp((speed - lastRideSpeed) / dt, -40f, 40f);
        float turn = Mathf.DeltaAngle(lastRideYaw, yaw) * Mathf.Deg2Rad / dt;
        float across = Mathf.Clamp(-speed * turn, -40f, 40f); // turning right throws you left
        lastRideSpeed = speed;
        lastRideYaw = yaw;
        float k = 1f - Mathf.Exp(-dt / 0.2f);
        RideLongitudinal = Mathf.Lerp(RideLongitudinal, along, k);
        RideLateral = Mathf.Lerp(RideLateral, across, k);
        RideAcceleration = new Vector2(RideLongitudinal, RideLateral).magnitude;
    }
}
