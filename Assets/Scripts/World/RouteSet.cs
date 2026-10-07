using UnityEngine;

// The fixed routes (Ankara - Kırıkkale, Ankara - Eskişehir), one active at a time: each is its
// model(s) under a root and its road (RoutePath). The trip's line says which (TripManager, on
// every peer). Only the active one is in memory: each root is a prefab under Resources/Routes
// (resource), made into the scene when its route becomes the road and destroyed - its meshes,
// colliders and textures let go - when another does (a route is hundreds of MB). An older scene
// still holding its roots (root) just switches the others off. The active root sits where the
// world's origin puts it (WorldOrigin).
[DefaultExecutionOrder(-200)]
public class RouteSet : MonoBehaviour
{
    [System.Serializable]
    public struct Entry
    {
        public RoutePath path;
        public GameObject root;   // in the scene (an older scene); else the loaded copy at run time
        public string resource;   // the root's prefab under Resources (Routes/Route_...)
    }

    [SerializeField] private Entry[] routes = new Entry[0];

    public static RouteSet Instance { get; private set; }

    // Counts up every time the active route changes (and with every new scene): what's built
    // from a route checks it.
    public static int Version { get; private set; }

    // A different route is active now.
    public static event System.Action Changed;

    public int Active { get; private set; }
    public int Count => routes.Length;
    public static RoutePath ActivePath => Instance != null && Instance.Active < Instance.routes.Length ? Instance.routes[Instance.Active].path : null;
    public static GameObject ActiveRoot => Instance != null && Instance.Active < Instance.routes.Length ? Instance.routes[Instance.Active].root : null;
    public static int ActiveIndex => Instance != null ? Instance.Active : 0;

    public RoutePath PathOf(int index) => index >= 0 && index < routes.Length ? routes[index].path : null;

    // Making route 'index' the road means loading it (it's kept as a prefab and isn't in).
    public bool NeedsLoad(int index) => index != Active && index >= 0 && index < routes.Length
                                        && routes[index].root == null && !string.IsNullOrEmpty(routes[index].resource);

    // Activate behind the loading screen: up first, the route loaded the next frame (the load
    // holds the game up a moment). Without a load to do, at once.
    public void ActivateWithScreen(int index)
    {
        if (!NeedsLoad(index))
        {
            Activate(index);
            return;
        }
        LoadingScreen.Show(LoadingText(index));
        StartCoroutine(ActivateNextFrame(index));
    }

    public string LoadingText(int index)
    {
        RoutePath path = PathOf(index);
        return $"{(path != null ? path.title : "Güzergâh")} güzergâhı yükleniyor...";
    }

    private System.Collections.IEnumerator ActivateNextFrame(int index)
    {
        yield return null;
        Activate(index);
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        Instance = null;
        Changed = null;
        Version++;
    }

    private void Awake()
    {
        Instance = this;
        Version++;
        Active = 0;
        for (int i = 0; i < routes.Length; i++)
        {
            if (routes[i].root != null)
                routes[i].root.SetActive(i == Active);
        }
        Load(Active);
        WorldOrigin.Shifted += OnShifted;
    }

    private void OnDestroy()
    {
        WorldOrigin.Shifted -= OnShifted;
        if (Instance == this)
            Instance = null;
    }

    private void OnShifted(Vector3 delta)
    {
        GameObject root = ActiveRoot;
        if (root != null)
            root.transform.position = -WorldOrigin.Offset;
    }

    // Every peer: route 'index' becomes the road. The world's origin goes back to its start
    // (the trip begins at its terminal), the other routes are switched off.
    public void Activate(int index)
    {
        index = Mathf.Clamp(index, 0, Mathf.Max(0, routes.Length - 1));
        if (index == Active || routes.Length == 0)
            return;
        WorldOrigin.MoveTo(Vector3.zero, 0);
        int previous = Active;
        Active = index;
        Unload(previous);
        Load(Active);
        for (int i = 0; i < routes.Length; i++)
        {
            if (routes[i].root == null)
                continue;
            if (i == Active)
                routes[i].root.transform.position = Vector3.zero;
            routes[i].root.SetActive(i == Active);
        }
        Version++;
        Physics.SyncTransforms();
        Debug.Log($"[Routes] {(ActivePath != null ? ActivePath.title : "?")} is the road now (frame {Time.frameCount}).");
        Changed?.Invoke();
        LoadingScreen.HideAfter(0.6f); // over the next frames' work too (the new route's first draws)
    }

    // Route 'index' made from its prefab (when it's kept as one and not in yet), where the
    // world's origin puts it, under the name the rest of the game knows it by.
    private void Load(int index)
    {
        if (index < 0 || index >= routes.Length || routes[index].root != null || string.IsNullOrEmpty(routes[index].resource))
            return;
        GameObject prefab = Resources.Load<GameObject>(routes[index].resource);
        if (prefab == null)
        {
            Debug.LogError($"[Routes] Resources/{routes[index].resource} yok - rota yüklenemedi.");
            return;
        }
        var watch = System.Diagnostics.Stopwatch.StartNew();
        // In under a switched-off holder: its big mesh colliders are cut into cells
        // (RouteColliderCells) before any of them is enabled - so they're never cooked - and only
        // then does it come on.
        var holder = new GameObject("RouteLoading");
        holder.SetActive(false);
        GameObject root = Instantiate(prefab, -WorldOrigin.Offset, Quaternion.identity, holder.transform);
        root.name = prefab.name;
        RouteColliderCells.Build(root);
        root.transform.SetParent(null, true); // active now: its scripts wake, the cells' shapes made from the baked data
        Destroy(holder);
        routes[index].root = root;
        Debug.Log($"[Routes] {prefab.name} loaded in {watch.Elapsed.TotalMilliseconds:0} ms (collider cells {(RouteColliderCells.Enabled ? "on" : "off")}).");
        RouteSurfaces.Apply(root); // the project's ground and foliage materials (at startup it does its own scan)
    }

    // A route loaded from its prefab, gone: the copy destroyed, the assets only it used let go.
    private void Unload(int index)
    {
        if (index < 0 || index >= routes.Length || string.IsNullOrEmpty(routes[index].resource) || routes[index].root == null)
            return;
        Destroy(routes[index].root);
        routes[index].root = null;
        StartCoroutine(LetGo());
    }

    // A frame on, once the destroyed copy is really gone - before that its assets are in use.
    private static System.Collections.IEnumerator LetGo()
    {
        yield return null;
        Resources.UnloadUnusedAssets();
    }
}
