using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

// The road the bus drives on: a path of nodes every nodeSpacing meters that the server lays out
// ahead of the bus with gentle random curves, and drops behind it. The nodes are replicated, so
// every peer builds the same road from them - the asphalt with its markings and a collider the
// wheels drive on, a wide grass strip on each side (the world past the ground plane), and the
// roadside props (RoadsideProps.prefab, from Assets/Models/environment/RoadsideProps.glb):
// trees, bushes, rocks, guardrails, delineators, street lights, a kilometer stone every km and
// now and then a direction sign to the destination. Props go where a hash of the node's index
// says, so they match on every peer too.
//
// Traffic keeps right: the bus's lane is the right half, and stops and radars (TripManager)
// stand just past the right edge. Q (Vehicle.RoadEnabled) hides the whole road.
//
// Generating is on hold (generateRoad off): the road is a fixed route - the active one of the
// scene's RouteSet (Ankara - Kırıkkale, Ankara - Eskişehir; fixedRoute only in an older scene) -
// nothing is laid out or built, and the same queries answer from the route's carriageway center
// line - the model itself is the road. The center line is kept in route space; the queries take
// and give world positions (WorldOrigin). On a long route the peer driving the bus moves the
// world's origin along from section to section (KeepFrame), and says which in netFrame so the
// others follow in step.
[RequireComponent(typeof(Vehicle))]
public class RoadGenerator : NetworkBehaviour
{
    public struct RoadNode : INetworkSerializable, System.IEquatable<RoadNode>
    {
        public Vector3 position;  // center line, on the ground
        public float heading;     // degrees, around up (0 = world +Z)
        public float distance;    // meters along the road from where it was laid out
        public int index;         // counts up along the road; seeds the props

        public Vector3 Direction => Quaternion.Euler(0f, heading, 0f) * Vector3.forward;

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref position);
            serializer.SerializeValue(ref heading);
            serializer.SerializeValue(ref distance);
            serializer.SerializeValue(ref index);
        }

        public bool Equals(RoadNode other) => index == other.index && position == other.position;
    }

    public static RoadGenerator Instance { get; private set; }

    [SerializeField] private float roadWidth = 12f;
    [SerializeField] private float nodeSpacing = 8f;     // two guardrail modules
    [SerializeField] private float aheadDistance = 600f;
    [SerializeField] private float behindDistance = 150f;
    [SerializeField] private float grassWidth = 120f;    // on each side
    [SerializeField] private float maxCurvePerNode = 1.5f; // degrees; ~300 m tightest radius
    [SerializeField] private float curveChangePerNode = 0.25f;
    [SerializeField] private float rebuildIfOffRoad = 60f; // meters from the road
    [SerializeField] private float roadHeight = 0.02f;   // just above the ground plane to avoid z-fighting
    [SerializeField] private float colliderThickness = 0.2f;
    [SerializeField] private GameObject propsKit;        // RoadsideProps prefab: one Prop_* child per prop
    // RoadModules prefab (Assets/Models/environment/RoadModules.glb): one Road_* child per 8 m
    // piece of road - asphalt, markings, shoulders, verge - bent along each stretch's curve.
    // Plain asphalt and lines drawn in code without it.
    [SerializeField] private GameObject roadModules;
    [SerializeField] private Material roadMaterial;

    // The generated road (below) is on hold; the fixed route is the road.
    [SerializeField] private bool generateRoad = false;

    [Header("Fixed route")]
    // The carriageway's center line in world space, one point per cross-section, driving
    // direction first to last. Empty: the road is generated.
    [SerializeField] private Vector3[] fixedRoute = new Vector3[0];
    [SerializeField] private GameObject fixedRouteRoot; // the route model, hidden with Q
    [SerializeField] private float fixedRouteStart = 40f;      // meters in, where the first trip starts
    [SerializeField] private float fixedRouteReserve = 4000f;  // less left than this: next trip starts over
    // Fallen this far below the road (not the fixed ground height - the route climbs and dips).
    [SerializeField] private float fallenBelowRoute = 8f;

    // A road module's mesh in its own space: along the road is local -X (0 .. -length), the
    // right side +Z, up +Y.
    private class RoadModule
    {
        public Vector3[] vertices;
        public int[][] submeshes;
        public Material[] materials;
        public float length;
    }

    private readonly Dictionary<string, RoadModule> modules = new Dictionary<string, RoadModule>();

    private NetworkList<RoadNode> nodes;

    // The fixed route as nodes in route space (every peer builds the same from the route's
    // points), rebuilt when another route becomes the road (RouteSet.Version).
    private RoadNode[] route;
    private RoutePath routePath;
    private int routeVersion = int.MinValue;
    private int routeHint; // nearest node last time, where the next search starts

    // Which route and section the world's origin is at on the peer driving the bus (route << 8 |
    // section): the other peers move theirs to match. Written by the bus's owner.
    private readonly NetworkVariable<ushort> netFrame = new NetworkVariable<ushort>(
        0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    // This far into the next section (or back into the last) before the origin moves - and only
    // with the bus rolling (everyone's aboard then).
    private const float SectionHysteresis = 300f;
    private const float ShiftMinSpeed = 3f;

    // Server: how the road bends next.
    private float curve;
    private int nextIndex;

    // Local (every peer): what's built for each node (the stretch from it to the next).
    private readonly Dictionary<int, GameObject> built = new Dictionary<int, GameObject>();
    private readonly Dictionary<string, GameObject> props = new Dictionary<string, GameObject>();
    private Material lineMaterial;
    private Material grassMaterial;
    private Vehicle vehicle;
    private bool shown = true;

    public float RoadWidth => FixedPath != null ? FixedPath.width : roadWidth;
    // The fixed route's model (hidden with Q).
    public GameObject RouteRoot => RouteSet.ActiveRoot != null ? RouteSet.ActiveRoot : fixedRouteRoot;
    public bool IsFixedRoute => Route != null && Route.Length >= 2;
    public float RouteLength => IsFixedRoute ? Route[Route.Length - 1].distance : 0f;
    public float StartDistance => FixedPath != null ? FixedPath.startDistance : fixedRouteStart; // where the terminal is
    public bool HasRoad => NodeCount >= 2 && shown;
    public RoutePath FixedPath
    {
        get
        {
            RefreshRoute();
            return routePath;
        }
    }

    private int NodeCount => IsFixedRoute ? Route.Length : nodes != null ? nodes.Count : 0;
    private RoadNode Node(int i) => IsFixedRoute ? Route[i] : nodes[i];

    private RoadNode[] Route
    {
        get
        {
            RefreshRoute();
            return route;
        }
    }

    // The active route's nodes, built again when it changed (or the scene did).
    private void RefreshRoute()
    {
        if (routeVersion == RouteSet.Version)
            return;
        routeVersion = RouteSet.Version;
        routePath = RouteSet.ActivePath;
        route = BuildRoute(routePath != null ? routePath.points : fixedRoute);
        routeHint = 0;
    }

    private void Awake()
    {
        nodes = new NetworkList<RoadNode>();
        vehicle = GetComponent<Vehicle>();
        Instance = this;
        // A bus spawned from a prefab can't point at the scene's route model: found by name
        // (an older scene without a RouteSet).
        if (fixedRouteRoot == null && fixedRoute != null && fixedRoute.Length > 1)
            fixedRouteRoot = GameObject.Find("Route_AnkaraKirikkale");

        if (roadMaterial == null)
            roadMaterial = NewMaterial(new Color(0.12f, 0.12f, 0.13f));
        lineMaterial = NewMaterial(new Color(0.9f, 0.9f, 0.88f));
        grassMaterial = NewMaterial(new Color(0.32f, 0.45f, 0.22f));

        if (propsKit != null)
        {
            foreach (Transform child in propsKit.transform)
            {
                if (child.name.StartsWith("Prop_"))
                    props[child.name] = child.gameObject;
            }
        }

        if (roadModules != null)
        {
            foreach (Transform child in roadModules.transform)
            {
                RoadModule module = child.name.StartsWith("Road_") ? ReadModule(child) : null;
                if (module != null)
                    modules[child.name] = module;
            }
        }
    }

    // All of a module's meshes merged into one, in the module root's space: the import splits a
    // piece of road into one object per material (asphalt, shoulder, lines, ...) and may sit
    // them offset under the root. Each keeps its material as a submesh of its own.
    private static RoadModule ReadModule(Transform root)
    {
        var vertices = new List<Vector3>();
        var submeshes = new List<int[]>();
        var materials = new List<Material>();
        foreach (MeshFilter filter in root.GetComponentsInChildren<MeshFilter>(true))
        {
            MeshRenderer renderer = filter.GetComponent<MeshRenderer>();
            Mesh mesh = filter.sharedMesh;
            if (mesh == null || renderer == null)
                continue;

            Matrix4x4 toRoot = root.worldToLocalMatrix * filter.transform.localToWorldMatrix;
            int first = vertices.Count;
            foreach (Vector3 v in mesh.vertices)
                vertices.Add(toRoot.MultiplyPoint3x4(v));
            Material[] rendererMaterials = renderer.sharedMaterials;
            for (int s = 0; s < mesh.subMeshCount; s++)
            {
                int[] triangles = mesh.GetTriangles(s);
                for (int i = 0; i < triangles.Length; i++)
                    triangles[i] += first;
                submeshes.Add(triangles);
                materials.Add(rendererMaterials[Mathf.Min(s, rendererMaterials.Length - 1)]);
            }
        }
        if (vertices.Count == 0)
            return null;

        float length = 0.01f;
        foreach (Vector3 v in vertices)
            length = Mathf.Max(length, -v.x);
        return new RoadModule { vertices = vertices.ToArray(), submeshes = submeshes.ToArray(), materials = materials.ToArray(), length = length };
    }

    private static RoadNode[] BuildRoute(Vector3[] points)
    {
        if (points == null || points.Length < 2)
            return null;
        var result = new RoadNode[points.Length];
        float distance = 0f;
        for (int i = 0; i < points.Length; i++)
        {
            if (i > 0)
                distance += Flat(points[i] - points[i - 1]).magnitude;
            Vector3 along = Flat(points[Mathf.Min(i + 1, points.Length - 1)] - points[Mathf.Max(i - 1, 0)]);
            float heading = along.sqrMagnitude > 0.0001f ? Quaternion.LookRotation(along).eulerAngles.y : 0f;
            result[i] = new RoadNode { position = points[i], heading = heading, distance = distance, index = i };
        }
        return result;
    }

    private static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);

    private static Material NewMaterial(Color color)
    {
        Material material = new Material(RuntimeMaterials.Lit);
        material.color = color;
        material.SetFloat("_Smoothness", 0.1f);
        return material;
    }

    public override void OnNetworkSpawn()
    {
        nodes.OnListChanged += HandleNodesChanged;
        if (!IsFixedRoute && generateRoad)
            RebuildAll();
        netFrame.OnValueChanged += OnFrameChanged;
        RouteSet.Changed += OnRouteChanged;
        if (IsOwner)
            WriteFrame();
        else
            FollowFrame();
    }

    public override void OnNetworkDespawn()
    {
        nodes.OnListChanged -= HandleNodesChanged;
        netFrame.OnValueChanged -= OnFrameChanged;
        RouteSet.Changed -= OnRouteChanged;
        ClearBuilt();
    }

    public override void OnGainedOwnership()
    {
        base.OnGainedOwnership();
        WriteFrame();
    }

    public override void OnDestroy()
    {
        if (Instance == this)
            Instance = null;
        RouteSet.Changed -= OnRouteChanged;
        ClearBuilt();
        base.OnDestroy();
    }

    // --- The world's origin along a long route ---

    private static ushort Frame(int route, int section) => (ushort)((route << 8) | (section & 0xFF));

    // The owner: tells the others which frame it's in.
    private void WriteFrame()
    {
        if (!IsSpawned || !IsOwner)
            return;
        ushort frame = Frame(RouteSet.ActiveIndex, WorldOrigin.Section);
        if (netFrame.Value != frame)
            netFrame.Value = frame;
    }

    private void OnFrameChanged(ushort previous, ushort current)
    {
        if (!IsOwner)
            FollowFrame();
    }

    // Another route became the road (its origin back at the start): the owner says so; the
    // others take up the owner's frame if it's on this route already (one who joined mid-trip).
    private void OnRouteChanged()
    {
        if (!IsSpawned)
            return;
        if (IsOwner)
            WriteFrame();
        else
            FollowFrame();
    }

    // Not the bus's owner: into the frame the owner is in - its bus arrives in that frame's
    // positions (in the same network update, as a teleport), and the world here moves with it.
    private void FollowFrame()
    {
        if (!isActiveAndEnabled || !IsSpawned)
            return;
        int frameRoute = netFrame.Value >> 8, section = netFrame.Value & 0xFF;
        RoutePath path = FixedPath;
        if (frameRoute != RouteSet.ActiveIndex || path == null)
            return;
        Vector3 origin = path.OriginOf(section);
        if (section != WorldOrigin.Section || origin != WorldOrigin.Offset)
            WorldOrigin.MoveTo(origin, section);
    }

    // The peer driving the bus: past the next section's start (or back before this one's), the
    // world's origin moves there, the bus with it.
    private void KeepFrame()
    {
        RoutePath path = FixedPath;
        if (path == null || path.SectionCount < 2 || vehicle == null)
            return;
        if (IsSpawned && !IsOwner)
            return;
        Rigidbody body = vehicle.GetComponent<Rigidbody>();
        if (body == null || body.isKinematic || Mathf.Abs(vehicle.ForwardSpeed) < ShiftMinSpeed)
            return;
        float along = ProgressAlong(BusPoint, out float off);
        if (off > rebuildIfOffRoad)
            return;
        int current = WorldOrigin.Section;
        int wanted = path.SectionAt(along);
        if (wanted == current)
            return;
        if (wanted > current && along < path.sectionStarts[wanted] + SectionHysteresis)
            return;
        if (wanted < current && current < path.SectionCount && along > path.sectionStarts[current] - SectionHysteresis)
            return;
        ShiftFrame(wanted);
    }

    // The bus's peer: the world's origin to 'section', and the bus moved with the world (so for
    // everyone aboard nothing seems to move). The others see the bus jump in the same update
    // that tells them the frame (netFrame) and move their world alike.
    private void ShiftFrame(int section)
    {
        RoutePath path = FixedPath;
        Rigidbody body = vehicle != null ? vehicle.GetComponent<Rigidbody>() : null;
        if (path == null || body == null)
            return;
        Vector3 origin = path.OriginOf(section);
        Vector3 delta = WorldOrigin.Offset - origin;
        if (delta != Vector3.zero)
        {
            Vector3 position = body.position + delta;
            body.position = position;
            transform.position = position;
            Physics.SyncTransforms();
            TeleportNetworked();
        }
        WorldOrigin.MoveTo(origin, section);
        WriteFrame();
    }

    // The owner moved the bus at once: the others jump it there too, not slide it over.
    private void TeleportNetworked()
    {
        if (!IsSpawned || !IsOwner)
            return;
        Unity.Netcode.Components.NetworkTransform networkTransform = GetComponent<Unity.Netcode.Components.NetworkTransform>();
        if (networkTransform != null)
            networkTransform.Teleport(transform.position, transform.rotation, transform.localScale);
    }

    // --- Server: laying the road out ---

    private Vector3 BusCenter
    {
        get
        {
            BoxCollider hull = GetComponent<BoxCollider>();
            Vector3 center = hull != null ? transform.TransformPoint(hull.center) : transform.position;
            center.y = 0f;
            return center;
        }
    }

    private Vector3 BusForward
    {
        get
        {
            Vector3 forward = -transform.right; // matches Vehicle.cs's forward
            forward.y = 0f;
            return forward.sqrMagnitude > 0.0001f ? forward.normalized : Vector3.forward;
        }
    }

    // The bus's hull center where it really is (BusCenter is flattened for the generated road).
    private Vector3 BusPoint
    {
        get
        {
            BoxCollider hull = GetComponent<BoxCollider>();
            return hull != null ? transform.TransformPoint(hull.center) : transform.position;
        }
    }

    // Server: a fresh road under the bus as it stands, the bus in the right lane - with its
    // right side 'rightEdgeFromCenter' meters from the bus's center line to the road's edge.
    // On a fixed route the bus is put on the road instead: squared up in its lane where it is,
    // or back at the start when it's off the route or too near the end for another trip.
    // 'toStart': back to the route's start (each trip begins at its terminal).
    public void ServerResetUnderBus(float busCenterFromRoadCenter, bool toStart = false)
    {
        if (!IsServer)
            return;
        if (IsFixedRoute)
        {
            float along = ProgressAlong(BusPoint, out float off);
            if (toStart || off > rebuildIfOffRoad || along > RouteLength - fixedRouteReserve)
                along = fixedRouteStart;
            if (SampleAt(along, out Vector3 center, out Vector3 direction))
                PutBusOnRoad(center + Vector3.Cross(Vector3.up, direction) * busCenterFromRoadCenter, direction);
            return;
        }
        if (!generateRoad)
            return;
        Vector3 forward = BusForward;
        Vector3 right = Vector3.Cross(Vector3.up, forward);
        Vector3 roadCenter = BusCenter - right * busCenterFromRoadCenter;
        nodes.Clear();
        curve = 0f;
        float heading = Quaternion.LookRotation(forward).eulerAngles.y;
        Vector3 start = roadCenter - forward * behindDistance;
        for (float d = 0f; d <= behindDistance + 60f; d += nodeSpacing)
            nodes.Add(new RoadNode { position = start + forward * d, heading = heading, distance = d, index = nextIndex++ });
    }

    // How far right of the center line the road's right edge is 'distance' meters along: half
    // the carriageway, plus an added lane where one runs along the shoulder (RoutePath).
    public float RightEdgeAt(float distance) => RoadWidth * 0.5f + (FixedPath != null ? FixedPath.ExtraRightAt(distance) : 0f);

    // ... the same 'ahead' meters on from a world point.
    public float RightEdgeAhead(Vector3 from, float ahead) => IsFixedRoute ? RightEdgeAt(ProgressAlong(from, out _) + ahead) : RoadWidth * 0.5f;

    // Server (dev tools): the bus 'along' meters along the fixed route, in its lane, stopped -
    // on a long route the world's origin goes with it (PlaceBusInRoute).
    public void ServerPutBusAt(float along, float busCenterFromRoadCenter)
    {
        if (!IsServer || !IsFixedRoute)
            return;
        along = Mathf.Clamp(along, StartDistance, RouteLength - 50f);
        if (SampleAt(along, out Vector3 center, out Vector3 direction))
            PutBusOnRoad(center + Vector3.Cross(Vector3.up, direction) * busCenterFromRoadCenter, direction);
    }

    private void FixedUpdate()
    {
        if (IsFixedRoute)
        {
            KeepFrame();
            return;
        }
        if (!IsServer || !IsSpawned || !generateRoad)
            return;

        if (nodes.Count < 2)
        {
            ServerResetUnderBus(roadWidth * 0.25f);
            return;
        }

        float progress = ProgressAlong(BusCenter, out float offRoad);
        if (offRoad > rebuildIfOffRoad)
        {
            ServerResetUnderBus(roadWidth * 0.25f);
            return;
        }

        // Ahead: gentle curves that drift, now straight, now bending a little either way.
        for (int guard = 0; guard < 16 && nodes[nodes.Count - 1].distance < progress + aheadDistance; guard++)
        {
            RoadNode last = nodes[nodes.Count - 1];
            curve = Mathf.Clamp(curve + Random.Range(-curveChangePerNode, curveChangePerNode), -maxCurvePerNode, maxCurvePerNode);
            if (Random.value < 0.02f)
                curve = 0f; // a straight stretch
            float heading = last.heading + curve;
            Vector3 direction = Quaternion.Euler(0f, heading, 0f) * Vector3.forward;
            nodes.Add(new RoadNode
            {
                position = last.position + direction * nodeSpacing,
                heading = heading,
                distance = last.distance + nodeSpacing,
                index = nextIndex++,
            });
        }

        // Behind: dropped once well past.
        while (nodes.Count > 2 && nodes[1].distance < progress - behindDistance)
            nodes.RemoveAt(0);
    }

    // --- Queries (any peer) ---

    // How far along the road the point is (projected onto its nearest stretch), and how far
    // off to the side.
    public float ProgressAlong(Vector3 point, out float sideways) => ProgressAlong(point, ref routeHint, out sideways);

    // The same with the caller's own 'hint' (the nearest node its last answer found), for
    // following something other than the bus without throwing the bus's search off.
    public float ProgressAlong(Vector3 point, ref int hint, out float sideways, bool widen = true)
    {
        if (!IsFixedRoute)
            return Nearest(point, 0, NodeCount - 1, false, out sideways, out _);

        // The long fixed route (in route space): near where the last answer was, and the whole
        // of it only when that misses (the first time, or after a jump).
        Vector3 inRoute = WorldOrigin.ToRoute(point);
        const int window = 150;
        float progress = Nearest(inRoute, hint - window, hint + window, true, out sideways, out int index);
        if (widen && sideways > rebuildIfOffRoad * 0.5f) // the whole route only when allowed (it's long)
            progress = Nearest(inRoute, 0, NodeCount - 1, true, out sideways, out index);
        hint = index;
        return progress;
    }

    // Over the stretches from node 'first' to 'last' (the fixed route's in route space). With
    // 'useHeight' a stretch far above or below the point counts as further away, so a road on a
    // bridge overhead isn't taken for the one underneath.
    private float Nearest(Vector3 point, int first, int last, bool useHeight, out float sideways, out int index)
    {
        sideways = float.MaxValue;
        index = 0;
        float best = 0f, bestScore = float.MaxValue;
        first = Mathf.Max(first, 0);
        last = Mathf.Min(last, NodeCount - 1);
        RoadNode[] fixedNodes = IsFixedRoute ? Route : null;
        for (int i = first; i < last; i++)
        {
            RoadNode a = fixedNodes != null ? fixedNodes[i] : nodes[i], b = fixedNodes != null ? fixedNodes[i + 1] : nodes[i + 1];
            Vector3 ab = Flat(b.position - a.position);
            Vector3 ap = Flat(point - a.position);
            float t = Mathf.Clamp01(Vector3.Dot(ap, ab) / Mathf.Max(0.0001f, ab.sqrMagnitude));
            float off = (ap - ab * t).magnitude;
            float score = useHeight ? off + 2f * Mathf.Abs(point.y - Mathf.Lerp(a.position.y, b.position.y, t)) : off;
            if (score < bestScore)
            {
                bestScore = score;
                sideways = off;
                index = i;
                best = Mathf.Lerp(a.distance, b.distance, t);
            }
        }
        return best;
    }

    // The road's center line and direction 'meters' further along than 'from'. False when the
    // road doesn't reach that far (or there is none).
    public bool SampleAhead(Vector3 from, float meters, out Vector3 center, out Vector3 direction)
    {
        center = default;
        direction = Vector3.forward;
        if (!HasRoad)
            return false;
        return SampleAt(ProgressAlong(from, out _) + meters, out center, out direction);
    }

    // Any peer: the center line and direction 'distance' meters along the road (traffic).
    public bool SampleRoute(float distance, out Vector3 center, out Vector3 direction) => SampleAt(distance, out center, out direction);

    // The center line and direction 'distance' meters along the road (node distances).
    private bool SampleAt(float distance, out Vector3 center, out Vector3 direction)
    {
        center = default;
        direction = Vector3.forward;
        int count = NodeCount;
        if (count < 2 || distance < Node(0).distance || distance > Node(count - 1).distance)
            return false;

        // The stretch ending at the first node at or past 'distance'.
        int low = 1, high = count - 1;
        while (low < high)
        {
            int mid = (low + high) / 2;
            if (Node(mid).distance < distance)
                low = mid + 1;
            else
                high = mid;
        }
        RoadNode a = Node(low - 1), b = Node(low);
        float t = Mathf.InverseLerp(a.distance, b.distance, distance);
        // Into the world before blending (small numbers: smooth steps along the way).
        center = Vector3.Lerp(NodeWorld(a), NodeWorld(b), t);
        direction = Vector3.Slerp(a.Direction, b.Direction, t).normalized;
        return true;
    }

    private Vector3 NodeWorld(RoadNode node) => IsFixedRoute ? WorldOrigin.ToWorld(node.position) : node.position;

    // --- Building it (every peer) ---

    private void Update()
    {
        RecoverIfFallen();

        // A stop was placed (or went): redo the stretches around it so the roadside there is
        // left clear for it.
        TripManager trip = TripManager.Instance;
        Vector3 stopKey = trip != null && trip.CurrentStop != TripManager.StopKind.None ? trip.StopPosition : Vector3.zero;
        if (stopKey != lastStopKey)
        {
            RedressAround(lastStopKey);
            RedressAround(stopKey);
            lastStopKey = stopKey;
        }

        bool show = vehicle == null || vehicle.RoadEnabled;
        if (show != shown)
        {
            shown = show;
            if (RouteRoot != null)
                RouteRoot.SetActive(show);
            foreach (GameObject stretch in built.Values)
            {
                if (stretch != null)
                    stretch.SetActive(show);
            }
        }
    }

    // Safety net, on the peer simulating the bus: fallen through the world (off the edge of
    // everything, or a gap), it's put back in the right lane where it left the road, facing
    // along it, stopped.
    private const float FallenBelow = -3f;

    private void RecoverIfFallen()
    {
        Rigidbody body = vehicle != null ? vehicle.GetComponent<Rigidbody>() : null;
        if (body == null || body.isKinematic || !HasRoad)
            return;
        if (!IsFixedRoute && transform.position.y > FallenBelow)
            return;
        Vector3 from = IsFixedRoute ? BusPoint : BusCenter;
        if (!SampleAhead(from, 0f, out Vector3 center, out Vector3 direction))
            return;
        if (IsFixedRoute && transform.position.y > center.y - fallenBelowRoute)
            return;

        if (PutBusOnRoad(center + Vector3.Cross(Vector3.up, direction) * roadWidth * 0.25f, direction))
            TripHud.Toast("Otobüs yola geri alındı.");
    }

    // Stopped, its hull centered on 'ground' (a point on the road), facing 'direction' - here
    // on the peer simulating the bus, or (from the server) on the one that does. True when it
    // was moved here.
    private bool PutBusOnRoad(Vector3 ground, Vector3 direction)
    {
        Rigidbody body = vehicle != null ? vehicle.GetComponent<Rigidbody>() : null;
        if (body == null)
            return false;

        Vector3 right = Vector3.Cross(Vector3.up, direction);
        Vector3 offset = transform.position - BusCenter; // root vs. hull center, flat
        offset.y = 0f;
        Quaternion rotation = Quaternion.LookRotation(right, Vector3.up); // local -X (the front) along the road
        Vector3 position = ground + Vector3.up * 0.5f + rotation * Quaternion.Inverse(transform.rotation) * offset;
        // Sent and placed in route space: the owner may be in another frame of the world.
        Vector3 inRoute = IsFixedRoute ? WorldOrigin.ToRoute(position) : position;
        if (body.isKinematic)
        {
            if (IsServer && IsSpawned && !IsOwner)
                PlaceBusOwnerRpc((byte)RouteSet.ActiveIndex, inRoute, rotation);
            return false;
        }
        PlaceBusInRoute(body, inRoute, rotation);
        return true;
    }

    [Rpc(SendTo.Owner)]
    private void PlaceBusOwnerRpc(byte routeIndex, Vector3 inRoute, Quaternion rotation)
    {
        Rigidbody body = vehicle != null ? vehicle.GetComponent<Rigidbody>() : null;
        if (body == null || body.isKinematic)
            return;
        // The server's route (its line's network variable may not be here yet).
        RouteSet.Instance?.Activate(routeIndex);
        PlaceBusInRoute(body, inRoute, rotation);
    }

    // At a route-space spot: on a long route the world's origin goes to the spot's section
    // first (the bus with it), then the bus is put there.
    private void PlaceBusInRoute(Rigidbody body, Vector3 inRoute, Quaternion rotation)
    {
        RoutePath path = IsFixedRoute ? FixedPath : null;
        if (path != null && path.SectionCount > 1)
        {
            float along = Nearest(inRoute, 0, NodeCount - 1, true, out _, out int index);
            routeHint = index;
            int section = path.SectionAt(along);
            if (section != WorldOrigin.Section || path.OriginOf(section) != WorldOrigin.Offset)
                ShiftFrame(section);
        }
        PlaceBus(body, IsFixedRoute ? WorldOrigin.ToWorld(inRoute) : inRoute, rotation);
    }

    private void PlaceBus(Rigidbody body, Vector3 position, Quaternion rotation)
    {
        body.linearVelocity = Vector3.zero;
        body.angularVelocity = Vector3.zero;
        body.position = position;
        body.rotation = rotation;
        transform.SetPositionAndRotation(position, rotation);
        Physics.SyncTransforms();
        TeleportNetworked();
    }

    // Editor (scene builder): where the bus stands at the start of a fixed route - its hull
    // center 'sideOffset' meters right of the center line, 'distance' meters in.
    public static bool RoutePose(Vector3[] points, float distance, float sideOffset, out Vector3 point, out Vector3 direction)
    {
        point = default;
        direction = Vector3.forward;
        RoadNode[] routeNodes = BuildRoute(points);
        if (routeNodes == null)
            return false;
        for (int i = 1; i < routeNodes.Length; i++)
        {
            if (routeNodes[i].distance < distance)
                continue;
            float t = Mathf.InverseLerp(routeNodes[i - 1].distance, routeNodes[i].distance, distance);
            direction = Flat(routeNodes[i].position - routeNodes[i - 1].position).normalized;
            point = Vector3.Lerp(routeNodes[i - 1].position, routeNodes[i].position, t) + Vector3.Cross(Vector3.up, direction) * sideOffset;
            return true;
        }
        return false;
    }

    private Vector3 lastStopKey;

    private void RedressAround(Vector3 point)
    {
        if (point == Vector3.zero || IsFixedRoute)
            return;
        for (int i = 0; i + 1 < nodes.Count; i++)
        {
            Vector3 off = nodes[i].position - point;
            off.y = 0f;
            if (off.magnitude < 60f)
                BuildStretch(nodes[i], nodes[i + 1]);
        }
    }

    // A roadside prop by name (Prop_SpeedSign, ...), for anything else that stands by the road.
    public GameObject CreateProp(string prop, Vector3 position, Quaternion rotation, Transform parent)
    {
        if (!props.TryGetValue(prop, out GameObject template))
            return null;
        GameObject instance = Instantiate(template, position, rotation, parent);
        instance.name = prop;
        return instance;
    }

    private void HandleNodesChanged(NetworkListEvent<RoadNode> change)
    {
        switch (change.Type)
        {
            case NetworkListEvent<RoadNode>.EventType.Add:
                // A new node finishes the stretch from the one before it.
                if (nodes.Count >= 2)
                    BuildStretch(nodes[nodes.Count - 2], nodes[nodes.Count - 1]);
                break;
            case NetworkListEvent<RoadNode>.EventType.RemoveAt:
            case NetworkListEvent<RoadNode>.EventType.Remove:
                RemoveStretch(change.Value.index);
                break;
            default:
                RebuildAll();
                break;
        }
    }

    private void RebuildAll()
    {
        ClearBuilt();
        for (int i = 0; i + 1 < nodes.Count; i++)
            BuildStretch(nodes[i], nodes[i + 1]);
    }

    private void ClearBuilt()
    {
        foreach (GameObject stretch in built.Values)
            DestroyStretch(stretch);
        built.Clear();
    }

    private void RemoveStretch(int index)
    {
        if (built.TryGetValue(index, out GameObject stretch))
        {
            DestroyStretch(stretch);
            built.Remove(index);
        }
    }

    // Meshes made here for a stretch (not the props' shared ones) go with it.
    private const string RuntimeMeshPrefix = "Road:";

    private static void DestroyStretch(GameObject stretch)
    {
        if (stretch == null)
            return;
        foreach (MeshFilter filter in stretch.GetComponentsInChildren<MeshFilter>(true))
        {
            if (filter.sharedMesh != null && filter.sharedMesh.name.StartsWith(RuntimeMeshPrefix))
                Destroy(filter.sharedMesh);
        }
        Destroy(stretch);
    }

    // The stretch from node a to node b: asphalt, lines, grass, props.
    private void BuildStretch(RoadNode a, RoadNode b)
    {
        RemoveStretch(a.index);
        GameObject stretch = new GameObject($"Road_{a.index}");
        stretch.SetActive(shown);
        built[a.index] = stretch;

        Vector3 rightA = Vector3.Cross(Vector3.up, a.Direction);
        Vector3 rightB = Vector3.Cross(Vector3.up, b.Direction);
        Vector3 up = Vector3.up * roadHeight;
        float half = roadWidth * 0.5f;

        RoadModule module = ModuleFor(a, b);
        if (module != null)
        {
            AddModule(stretch, module, a, b, rightA, rightB);
        }
        else
        {
            // Asphalt, and the edge lines and a dash down the middle just above it.
            AddStrip(stretch, "Asphalt", roadMaterial, a.position, b.position, rightA, rightB, -half, half, roadHeight);
            AddStrip(stretch, "EdgeLine", lineMaterial, a.position, b.position, rightA, rightB, half - 0.45f, half - 0.3f, roadHeight + 0.005f);
            AddStrip(stretch, "EdgeLine", lineMaterial, a.position, b.position, rightA, rightB, -half + 0.3f, -half + 0.45f, roadHeight + 0.005f);
            Vector3 dashEnd = Vector3.Lerp(a.position, b.position, 0.5f);
            AddStrip(stretch, "CenterDash", lineMaterial, a.position, dashEnd, rightA, Vector3.Lerp(rightA, rightB, 0.5f), -0.08f, 0.08f, roadHeight + 0.005f);
        }

        // Grass beyond the edges (under the ground plane where that exists).
        AddStrip(stretch, "Grass", grassMaterial, a.position, b.position, rightA, rightB, half, half + grassWidth, -0.01f);
        AddStrip(stretch, "Grass", grassMaterial, a.position, b.position, rightA, rightB, -half - grassWidth, -half, -0.01f);

        // Solid ground: the road flush with the ground (the mesh is only lifted roadHeight to
        // avoid z-fighting: a step at the edge jolted the wheels), the grass either side. On a
        // curve neighboring boxes fan apart toward their far ends - up to ~3.3 m apart 126 m
        // out at the sharpest bend - so each reaches 5 m into its neighbors to leave no gap
        // to fall through (they're flush, so the overlap is harmless).
        Vector3 mid = (a.position + b.position) * 0.5f;
        Quaternion along = Quaternion.LookRotation(b.position - a.position, Vector3.up);
        float length = Vector3.Distance(a.position, b.position) + 10f;
        GameObject solid = new GameObject("Collider");
        solid.transform.SetParent(stretch.transform, false);
        solid.transform.SetPositionAndRotation(mid, along);
        BoxCollider box = solid.AddComponent<BoxCollider>();
        box.size = new Vector3(roadWidth + grassWidth * 2f, colliderThickness, length);
        box.center = new Vector3(0f, -colliderThickness * 0.5f, 0f);

        if (props.Count > 0)
            PlaceProps(stretch, a, b, rightA);
    }

    // Which piece of road goes here: the bus-stop piece (no verge on the right, the curb for the
    // stop) along the front of a stop; otherwise 200 m blocks of no-passing now and then, a
    // patched stretch here and there, plain road the rest.
    private RoadModule ModuleFor(RoadNode a, RoadNode b)
    {
        if (modules.Count == 0)
            return null;
        if (AlongStopFrontage((a.position + b.position) * 0.5f, a.Direction) && modules.TryGetValue("Road_BusStop", out RoadModule stop))
            return stop;
        string name = Hash(a.index / 25, 40) < 0.25f ? "Road_NoPassing" : Hash(a.index, 41) < 0.12f ? "Road_Patched" : "Road_Straight";
        if (modules.TryGetValue(name, out RoadModule module) || modules.TryGetValue("Road_Straight", out module))
            return module;
        return null;
    }

    // Is this point of the road in front of the stop's platform (along the road, either way)?
    private static bool AlongStopFrontage(Vector3 point, Vector3 direction)
    {
        TripManager trip = TripManager.Instance;
        if (trip == null || trip.CurrentStop == TripManager.StopKind.None)
            return false;
        float halfFrontage = trip.CurrentStop == TripManager.StopKind.RestStop ? 17f : 9f;
        Vector3 off = point - trip.StopPosition;
        off.y = 0f;
        return Mathf.Abs(Vector3.Dot(off, direction)) < halfFrontage && off.magnitude < 20f;
    }

    // The module bent onto the stretch from a to b: each vertex slides along the curve by how
    // far along the module it is, and out along the road's local right by its sideways offset.
    private void AddModule(GameObject stretch, RoadModule module, RoadNode a, RoadNode b, Vector3 rightA, Vector3 rightB)
    {
        var vertices = new Vector3[module.vertices.Length];
        for (int i = 0; i < vertices.Length; i++)
        {
            Vector3 p = module.vertices[i];
            float t = Mathf.Clamp01(-p.x / module.length);
            Vector3 right = Vector3.Lerp(rightA, rightB, t).normalized;
            vertices[i] = Vector3.Lerp(a.position, b.position, t) + right * p.z + Vector3.up * (p.y + roadHeight);
        }

        var mesh = new Mesh { name = RuntimeMeshPrefix + "Module" };
        mesh.vertices = vertices;
        mesh.subMeshCount = module.submeshes.Length;
        for (int s = 0; s < module.submeshes.Length; s++)
            mesh.SetTriangles(module.submeshes[s], s);
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();

        GameObject obj = new GameObject("Road");
        obj.transform.SetParent(stretch.transform, false);
        obj.AddComponent<MeshFilter>().sharedMesh = mesh;
        MeshRenderer renderer = obj.AddComponent<MeshRenderer>();
        renderer.sharedMaterials = module.materials;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
    }

    // A flat quad between two cross-sections of the road, from 'inner' to 'outer' meters right
    // of the center line (negative = left).
    private static void AddStrip(GameObject parent, string name, Material material, Vector3 a, Vector3 b,
        Vector3 rightA, Vector3 rightB, float inner, float outer, float height)
    {
        Vector3 lift = Vector3.up * height;
        var mesh = new Mesh { name = RuntimeMeshPrefix + name };
        mesh.vertices = new[]
        {
            a + rightA * inner + lift, a + rightA * outer + lift,
            b + rightB * outer + lift, b + rightB * inner + lift,
        };
        mesh.triangles = new[] { 0, 2, 1, 0, 3, 2 };
        mesh.normals = new[] { Vector3.up, Vector3.up, Vector3.up, Vector3.up };
        mesh.RecalculateBounds();

        GameObject obj = new GameObject(name);
        obj.transform.SetParent(parent.transform, false);
        obj.AddComponent<MeshFilter>().sharedMesh = mesh;
        MeshRenderer renderer = obj.AddComponent<MeshRenderer>();
        renderer.sharedMaterial = material;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
    }

    // --- Props ---

    // Stretches of 25 nodes (200 m) share a character: guardrail or delineators, lit or not.
    private static float Hash(int index, int salt)
    {
        unchecked
        {
            uint h = (uint)index * 374761393u + (uint)salt * 668265263u;
            h = (h ^ (h >> 13)) * 1274126177u;
            h ^= h >> 16;
            return (h & 0xFFFFFF) / (float)0x1000000;
        }
    }

    private void PlaceProps(GameObject stretch, RoadNode a, RoadNode b, Vector3 right)
    {
        Vector3 direction = a.Direction;
        float half = roadWidth * 0.5f;
        int block = a.index / 25;
        bool nearStop = NearStop(a.position);

        for (int sideSign = -1; sideSign <= 1; sideSign += 2)
        {
            Vector3 side = right * sideSign;
            // Facing: a prop's front (local +X) toward oncoming traffic, its road side (local -Z)
            // toward the road.
            Quaternion facing = Quaternion.LookRotation(side, Vector3.up);
            bool keepClear = nearStop && sideSign > 0; // a stop stands here

            if (!keepClear)
            {
                if (Hash(block, sideSign + 10) < 0.35f)
                {
                    // Guardrail: two 4 m modules per 8 m node. A module runs 4 m along its local
                    // -X from its origin: forward along the road on the right, back on the left.
                    for (int m = 0; m < 2; m++)
                    {
                        float from = sideSign > 0 ? m * 4f : m * 4f + 4f;
                        Spawn(stretch, "Prop_Guardrail", a.position + direction * from + side * (half + 0.8f), facing);
                    }
                }
                else if (a.index % 5 == 0)
                {
                    Spawn(stretch, "Prop_Delineator", a.position + side * (half + 0.7f), facing);
                }

                if (Hash(block, sideSign + 20) < 0.2f && a.index % 6 == 0)
                    Spawn(stretch, "Prop_StreetLight", a.position + side * (half + 1.5f), facing);
            }

            // Trees, bushes and rocks, off in the fields.
            int count = Mathf.FloorToInt(Hash(a.index, sideSign + 30) * 3f);
            for (int n = 0; n < count; n++)
            {
                float r1 = Hash(a.index, sideSign * 100 + n * 7 + 1);
                float r2 = Hash(a.index, sideSign * 100 + n * 7 + 2);
                float r3 = Hash(a.index, sideSign * 100 + n * 7 + 3);
                float away = half + (keepClear ? StopClearance(a.position) : 8f) + r1 * 35f;
                Vector3 at = a.position + direction * (r2 * nodeSpacing) + side * away;
                string kind = r3 < 0.25f ? "Prop_TreePine" : r3 < 0.45f ? "Prop_TreePoplar" : r3 < 0.7f ? "Prop_TreeRound" : r3 < 0.88f ? "Prop_Bush" : "Prop_Rock";
                GameObject prop = Spawn(stretch, kind, at, Quaternion.Euler(0f, r1 * 360f, 0f));
                if (prop != null)
                    prop.transform.localScale = Vector3.one * (0.8f + r2 * 0.45f);
            }
        }

        // A kilometer stone every km, on the right.
        int kmHere = Mathf.FloorToInt(a.distance / 1000f);
        if (Mathf.FloorToInt(b.distance / 1000f) > kmHere && !nearStop)
        {
            GameObject stone = Spawn(stretch, "Prop_KmStone", b.position + right * (half + 1.2f), Quaternion.LookRotation(right, Vector3.up));
            AddSignText(stone, "Point_SignText", $"{kmHere + 1}", 0.012f, Color.black);
        }

        // Now and then a direction sign: where the bus is headed and how far.
        if (a.index % 150 == 75 && !nearStop)
            AddDirectionSign(stretch, a, right, half);
    }

    private void AddDirectionSign(GameObject stretch, RoadNode node, Vector3 right, float half)
    {
        TripManager trip = TripManager.Instance;
        if (trip == null)
            return;
        float remaining = trip.RoadDistanceToDestination;
        if (remaining <= 0f)
            return;
        // The sign stands this much further than where the bus is now.
        float ahead = node.distance - ProgressAlong(BusCenter, out _);
        float km = Mathf.Max(0f, (remaining - ahead) / 1000f);
        GameObject sign = Spawn(stretch, "Prop_DirectionSign", node.position + right * (half + 3f), Quaternion.LookRotation(right, Vector3.up));
        AddSignText(sign, "Point_SignText", trip.DestinationCity.ToUpper(new System.Globalization.CultureInfo("tr-TR")), 0.045f, Color.white);
        AddSignText(sign, "Point_SignText2", km >= 1f ? $"{km:0} km" : $"{km * 1000f:0} m", 0.045f, Color.white);
    }

    // How deep a clear strip the stop here needs on the right (0 = no stop here): the rest
    // stop reaches ~32 m back from the road and 40 m along it, a bus stop ~5 m by 14 m.
    private static float StopClearance(Vector3 point)
    {
        TripManager trip = TripManager.Instance;
        if (trip == null || trip.CurrentStop == TripManager.StopKind.None)
            return 0f;
        bool restStop = trip.CurrentStop == TripManager.StopKind.RestStop;
        Vector3 off = point - trip.StopPosition;
        off.y = 0f;
        return off.magnitude < (restStop ? 35f : 25f) ? (restStop ? 38f : 18f) : 0f;
    }

    private static bool NearStop(Vector3 point) => StopClearance(point) > 0f;

    private GameObject Spawn(GameObject stretch, string prop, Vector3 position, Quaternion rotation)
    {
        if (!props.TryGetValue(prop, out GameObject template))
            return null;
        GameObject instance = Instantiate(template, position, rotation, stretch.transform);
        instance.name = prop;
        return instance;
    }

    // Text on a sign's Point_* marker, readable from its front (local +X).
    public static void AddSignText(GameObject sign, string marker, string text, float characterSize, Color color)
    {
        if (sign == null)
            return;
        Transform point = null;
        foreach (Transform t in sign.GetComponentsInChildren<Transform>(true))
        {
            if (t.name == marker)
            {
                point = t;
                break;
            }
        }
        if (point == null)
            return;
        GameObject textObj = new GameObject("Text");
        textObj.transform.SetParent(point, false);
        textObj.transform.localRotation = Quaternion.LookRotation(Vector3.left, Vector3.up);
        Font font = UiTheme.Font;
        TextMesh mesh = textObj.AddComponent<TextMesh>();
        mesh.font = font;
        mesh.text = text;
        mesh.fontSize = 60;
        mesh.characterSize = characterSize;
        mesh.anchor = TextAnchor.MiddleCenter;
        mesh.color = color;
        textObj.GetComponent<MeshRenderer>().sharedMaterial = UiTheme.Text3DMaterial;
    }
}
