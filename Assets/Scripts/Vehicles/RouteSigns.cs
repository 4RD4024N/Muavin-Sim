using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

// Road signs along the active fixed route (Assets/Models/environment/RoadSigns.glb), set up on
// every peer alike from the route's center line and the trip's lines on it - again when
// another route becomes the road (RouteSet.Changed); they move with the world (WorldOrigin):
//   - a kilometer stone every km on the right, counted from the terminal
//   - the speed limit leaving the terminal and every 10 km
//   - a blue distance sign every 6 km: the next three towns the lines go to, and how far
//   - a green exit sign 600 m before each of them
// They stand past the right edge of the carriageway, facing the traffic; the ones where a
// stop is are hidden while it's there (ClearArea, like RouteBuildings).
public class RouteSigns : MonoBehaviour
{
    [SerializeField] private GameObject signsModel;
    [SerializeField] private float sideGap = 1.4f;          // past the carriageway's right edge
    [SerializeField] private float distanceSignEvery = 6000f;
    [SerializeField] private float speedSignEvery = 10000f;
    [SerializeField] private float exitSignBefore = 600f;

    public static RouteSigns Instance { get; private set; }

    private static readonly CultureInfo Turkish = new CultureInfo("tr-TR");
    private readonly Dictionary<string, GameObject> kinds = new Dictionary<string, GameObject>();
    private readonly List<(GameObject sign, Bounds bounds)> placed = new List<(GameObject, Bounds)>();

    public void ClearArea(Bounds? area)
    {
        foreach ((GameObject sign, Bounds bounds) in placed)
        {
            if (sign == null)
                continue;
            bool show = !area.HasValue || !area.Value.Intersects(bounds);
            if (sign.activeSelf != show)
                sign.SetActive(show);
        }
    }

    private GameObject kit;

    private void Awake()
    {
        Instance = this;
        WorldOrigin.Shifted += OnWorldShifted;
        RouteSet.Changed += Build;
    }

    private void OnDestroy()
    {
        WorldOrigin.Shifted -= OnWorldShifted;
        RouteSet.Changed -= Build;
        if (Instance == this)
            Instance = null;
    }

    // The signs stand in the world: they move with it.
    private void OnWorldShifted(Vector3 delta)
    {
        transform.position += delta;
        for (int i = 0; i < placed.Count; i++)
        {
            (GameObject sign, Bounds bounds) = placed[i];
            bounds.center += delta;
            placed[i] = (sign, bounds);
        }
    }

    private void Start() => Build();

    // The signs of the active route (the last route's taken down first).
    private void Build()
    {
        foreach ((GameObject sign, Bounds _) in placed)
        {
            if (sign != null)
                Destroy(sign);
        }
        placed.Clear();
        RoadGenerator road = RoadGenerator.Instance;
        TripManager trip = TripManager.Instance;
        if (signsModel == null || road == null || !road.IsFixedRoute)
            return;
        if (kit == null)
        {
            kit = Instantiate(signsModel, new Vector3(0f, -500f, 0f), Quaternion.identity, transform);
            kit.name = "RoadSignKit";
            foreach (Transform child in kit.transform)
                kinds[child.name] = child.gameObject;
            kit.SetActive(false);
        }

        float start = road.StartDistance;
        float end = road.RouteLength - 50f;

        // Where the lines on this route end: the towns, by how far they are from the terminal.
        var towns = new List<(string name, float at)>();
        if (trip != null)
        {
            foreach (TripManager.Line line in trip.Lines)
            {
                if (line.route == RouteSet.ActiveIndex)
                    towns.Add((line.destination.ToUpper(Turkish), line.length));
            }
        }
        towns.Sort((a, b) => a.at.CompareTo(b.at));

        for (float d = start + 1000f; d < end; d += 1000f)
        {
            GameObject stone = Place(road, "Sign_Kilometer", d, 0.4f);
            Write(stone, "Point_Text1", $"{Mathf.RoundToInt((d - start) / 1000f)}", 0.006f, Color.black, TextAnchor.MiddleCenter);
        }

        for (float d = start + 300f; d < end; d += speedSignEvery)
        {
            GameObject sign = Place(road, "Sign_SpeedLimit", d + 40f, 0f);
            Write(sign, "Point_SpeedText", $"{TripManager.SpeedLimitKmh:0}", 0.028f, Color.black, TextAnchor.MiddleCenter);
        }

        for (float d = start + 1500f; d < end; d += distanceSignEvery)
        {
            float fromTerminal = d - start;
            int row = 1;
            foreach ((string name, float at) in towns)
            {
                if (at <= fromTerminal + 200f || row > 3)
                    continue;
                if (row == 1)
                    current = Place(road, "Sign_Distance", d, 0.6f);
                // Long names smaller, so they stop short of the km column.
                Write(current, $"Point_Text{row}", name, 0.042f * Mathf.Min(1f, 7.5f / Mathf.Max(1, name.Length)), Color.white, TextAnchor.MiddleLeft);
                Write(current, $"Point_Km{row}", $"{Mathf.Max(1, Mathf.RoundToInt((at - fromTerminal) / 1000f))}", 0.042f, Color.white, TextAnchor.MiddleRight);
                row++;
            }
        }

        foreach ((string name, float at) in towns)
        {
            float d = start + at - exitSignBefore;
            if (d > start + 200f && d < end)
                Write(Place(road, "Sign_Exit", d, 0.3f), "Point_Text1", name, 0.05f * Mathf.Min(1f, 6f / Mathf.Max(1, name.Length)), Color.white, TextAnchor.MiddleLeft);
        }
        Debug.Log($"[RouteSigns] {placed.Count} signs along {(end - start) / 1000f:0.0} km.");
    }

    private GameObject current;

    // A copy of a sign at 'distance' along the route, past its right edge, facing the traffic
    // coming up to it (the model's signs face their -Z), on the ground there.
    private GameObject Place(RoadGenerator road, string kind, float distance, float extraGap)
    {
        if (!kinds.TryGetValue(kind, out GameObject template) || !road.SampleRoute(distance, out Vector3 center, out Vector3 direction))
            return null;
        Vector3 right = Vector3.Cross(Vector3.up, direction).normalized;
        Vector3 at = center + right * (road.RightEdgeAt(distance) + sideGap + extraGap);
        at.y = GroundY(at, center.y);
        GameObject sign = Instantiate(template, at, Quaternion.LookRotation(direction, Vector3.up), transform);
        sign.name = kind;
        sign.SetActive(true);
        foreach (Collider c in sign.GetComponentsInChildren<Collider>())
            Destroy(c);
        Bounds bounds = new Bounds(at, Vector3.one);
        foreach (Renderer r in sign.GetComponentsInChildren<Renderer>())
            bounds.Encapsulate(r.bounds);
        placed.Add((sign, bounds));
        return sign;
    }

    private static float GroundY(Vector3 at, float fallback)
    {
        float best = float.MaxValue;
        float y = fallback;
        foreach (RaycastHit hit in Physics.RaycastAll(at + Vector3.up * 30f, Vector3.down, 80f, ~0, QueryTriggerInteraction.Ignore))
        {
            if (hit.collider.GetComponentInParent<Unity.Netcode.NetworkObject>() != null)
                continue; // the bus, bags, people
            if (hit.distance < best)
            {
                best = hit.distance;
                y = hit.point.y;
            }
        }
        return y;
    }

    // Text on a sign's Point_* marker (which faces out of the sign), readable from the front.
    public static void Write(GameObject sign, string marker, string text, float characterSize, Color color, TextAnchor anchor)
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
        GameObject textObject = new GameObject("Text");
        textObject.transform.SetParent(point, false);
        textObject.transform.rotation = Quaternion.LookRotation(-point.forward, point.up);
        textObject.transform.position = point.position + point.forward * 0.004f;
        // Under a mirrored model (scale -1 on X) the text would read backwards: undo it.
        Vector3 lossy = point.lossyScale;
        if (lossy.x * lossy.y * lossy.z < 0f)
            textObject.transform.localScale = new Vector3(-1f, 1f, 1f);
        TextMesh mesh = textObject.AddComponent<TextMesh>();
        mesh.font = UiTheme.Font;
        mesh.text = text;
        mesh.fontSize = 64;
        mesh.characterSize = characterSize;
        mesh.anchor = anchor;
        mesh.alignment = anchor == TextAnchor.MiddleRight ? TextAlignment.Right : anchor == TextAnchor.MiddleLeft ? TextAlignment.Left : TextAlignment.Center;
        mesh.color = color;
        mesh.fontStyle = FontStyle.Bold;
        textObject.GetComponent<MeshRenderer>().sharedMaterial = UiTheme.Text3DMaterial;
    }
}
