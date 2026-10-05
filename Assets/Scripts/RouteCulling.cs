using System.Collections.Generic;
using UnityEngine;

// The route is ~26,000 objects over tens of kilometers, and Unity would otherwise weigh every one
// of them against the camera each frame (and draw everything inside it up to the far plane). So
// the route's renderers are sorted into cells of the map once, and only the cells within sight
// of the camera are drawn - what lies ahead of and behind the bus along the road, out to where
// the fog swallows it anyway (WorldEnvironment's fog distance); the camera's far plane follows.
// Within that, a thing is drawn only out to GraphicsQuality.KeepPerMeter times its own size (at
// the highest quality 100: a 2 m sign to 200 m, a 5 m house to 500 m): further off it's under ~1% of the screen's height and would only cost
// a draw, a shadow and the mirrors' time. Each cell's renderers are sorted by size, so a cell
// just moves the line between shown and not. Uses Renderer.forceRenderingOff, which nothing
// else touches, so it never fights the scripts
// that show and hide things (RouteBuildings.ClearArea, the hidden box buildings, ...).
public class RouteCulling : MonoBehaviour
{
    private const float CellSize = 160f;
    private const float Interval = 0.2f;
    private const float MinRange = 260f;
    private static float MaxRange => GraphicsQuality.MaxViewRange; // 1600 m at the highest quality

    // The active route's model (RouteSet; by name in an older scene) and the signs along it.
    private static readonly string[] Roots = { "Route_AnkaraKirikkale", "RouteSigns" };

    private class Cell
    {
        public Bounds bounds;
        public readonly List<Renderer> renderers = new List<Renderer>(); // biggest first
        public readonly List<float> sizes = new List<float>();           // each one's bounds' diagonal
        public int shown;                                                 // the first 'shown' are drawn
    }

    private readonly List<Cell> cells = new List<Cell>();
    private float timer;
    private float scanAt;
    private int scans;

    public static float Range { get; private set; } = 1600f;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Create()
    {
        if (FindAnyObjectByType<RouteCulling>() != null)
            return;
        new GameObject("RouteCulling").AddComponent<RouteCulling>();
        UnityEngine.SceneManagement.SceneManager.sceneLoaded += (_, _) =>
        {
            if (FindAnyObjectByType<RouteCulling>() == null)
                new GameObject("RouteCulling").AddComponent<RouteCulling>();
        };
    }

    private void Start()
    {
        // Again a little later too: the buildings and the signs are put up at startup.
        scanAt = Time.unscaledTime + 0.5f;
        WorldOrigin.Shifted += OnWorldShifted;
        RouteSet.Changed += OnRouteChanged;
    }

    private void OnDestroy()
    {
        WorldOrigin.Shifted -= OnWorldShifted;
        RouteSet.Changed -= OnRouteChanged;
    }

    // The world's origin moved (WorldOrigin): the cells move with what's in them.
    private void OnWorldShifted(Vector3 delta)
    {
        foreach (Cell cell in cells)
            cell.bounds.center += delta;
        timer = 0f;
    }

    // Another route is the road: sorted again (twice - its buildings and signs go up now too).
    private void OnRouteChanged()
    {
        scans = 0;
        scanAt = Time.unscaledTime + 0.3f;
    }

    private void Scan()
    {
        foreach (Cell cell in cells)
            Show(cell, cell.renderers.Count);
        cells.Clear();
        var byKey = new Dictionary<Vector2Int, Cell>();
        var sizes = new Dictionary<Cell, List<(Renderer renderer, float size)>>();
        int count = 0;
        var roots = new List<GameObject>();
        if (RouteSet.ActiveRoot != null)
            roots.Add(RouteSet.ActiveRoot);
        foreach (string rootName in Roots)
        {
            GameObject found = GameObject.Find(rootName);
            if (found != null && !roots.Contains(found))
                roots.Add(found);
        }
        foreach (GameObject root in roots)
        {
            foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                Bounds b = renderer.bounds;
                var key = new Vector2Int(Mathf.FloorToInt(b.center.x / CellSize), Mathf.FloorToInt(b.center.z / CellSize));
                if (!byKey.TryGetValue(key, out Cell cell))
                {
                    cell = new Cell { bounds = b };
                    byKey.Add(key, cell);
                    cells.Add(cell);
                    sizes.Add(cell, new List<(Renderer, float)>());
                }
                cell.bounds.Encapsulate(b);
                sizes[cell].Add((renderer, b.size.magnitude));
                count++;
            }
        }
        foreach (Cell cell in cells)
        {
            List<(Renderer renderer, float size)> list = sizes[cell];
            list.Sort((a, b) => b.size.CompareTo(a.size));
            foreach ((Renderer renderer, float size) in list)
            {
                cell.renderers.Add(renderer);
                cell.sizes.Add(size);
            }
            cell.shown = cell.renderers.Count; // all drawn until the first update
        }
        timer = 0f;
        Debug.Log($"[Culling] {count} route renderers in {cells.Count} cells of {CellSize:0} m.");
    }

    // The cell's first 'count' renderers (its biggest) drawn, the rest not: only those whose
    // side of the line moved are touched.
    private static void Show(Cell cell, int count)
    {
        for (int i = Mathf.Min(count, cell.shown); i < Mathf.Max(count, cell.shown); i++)
        {
            Renderer renderer = cell.renderers[i];
            if (renderer != null)
                renderer.forceRenderingOff = i >= count;
        }
        cell.shown = count;
    }

    private static Camera ViewCamera()
    {
        Camera main = Camera.main;
        if (main != null && main.isActiveAndEnabled)
            return main;
        Camera best = null;
        foreach (Camera cam in Camera.allCameras)
        {
            if (cam.targetTexture == null && (best == null || cam.depth > best.depth))
                best = cam;
        }
        return best;
    }

    private void Update()
    {
        if (scans < 2 && Time.unscaledTime >= scanAt)
        {
            scans++;
            scanAt = Time.unscaledTime + 4f;
            Scan();
        }
        timer -= Time.unscaledDeltaTime;
        if (timer > 0f || cells.Count == 0)
            return;
        timer = Interval;

        Camera cam = ViewCamera();
        if (cam == null)
            return;
        // A little past where the fog has all but hidden things, so nothing pops in visibly.
        Range = Mathf.Clamp(RenderSettings.fog ? RenderSettings.fogEndDistance * 1.25f + 60f : MaxRange, MinRange, MaxRange);
        if (cam.farClipPlane > Range + 1f || cam.farClipPlane < Range - 1f)
            cam.farClipPlane = Range;

        Vector3 eye = cam.transform.position;
        float range2 = Range * Range;
        float keepPerMeter = GraphicsQuality.KeepPerMeter;
        foreach (Cell cell in cells)
        {
            float distance2 = cell.bounds.SqrDistance(eye);
            int count = 0;
            if (distance2 <= range2)
            {
                // The cell's nearest point: what's in it is at least this far. Drawn: what's at
                // least this big.
                float smallest = Mathf.Sqrt(distance2) / keepPerMeter;
                count = cell.shown;
                while (count < cell.sizes.Count && cell.sizes[count] >= smallest)
                    count++;
                while (count > 0 && cell.sizes[count - 1] < smallest)
                    count--;
            }
            if (count != cell.shown)
                Show(cell, count);
        }
    }
}
