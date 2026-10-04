using UnityEngine;

// The fixed routes in the scene (Ankara - Kırıkkale, Ankara - Eskişehir), one active at a time:
// each is its model(s) under a root and its road (RoutePath). The trip's line says which
// (TripManager, on every peer); the others' roots are switched off - they overlap around
// Ankara. The active root sits where the world's origin puts it (WorldOrigin).
[DefaultExecutionOrder(-200)]
public class RouteSet : MonoBehaviour
{
    [System.Serializable]
    public struct Entry
    {
        public RoutePath path;
        public GameObject root;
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
        Active = index;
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
        Debug.Log($"[Routes] {(ActivePath != null ? ActivePath.title : "?")} is the road now.");
        Changed?.Invoke();
    }
}
