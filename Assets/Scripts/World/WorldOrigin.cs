using UnityEngine;

// The world's floating origin. A route can run for hundreds of kilometers, and Unity's floats
// lose their fine steps far from zero (at 200 km a position only moves in 1.5 cm hops - the
// cabin would shake against the camera, the physics would jitter). So the world is laid out in
// "route space" (the route model's own coordinates, Ankara's terminal near zero) and every peer
// draws it moved by Offset: the route point at Offset is at the world's zero. Driving on into
// another section of a long route moves the origin to that section (RoadGenerator), and
// everything in the world - the route, the stops, the cars, the people, cached positions - is
// moved by the same amount at once (Shifted), so nothing seems to move at all.
//
// Positions sent between peers (network variables, RPCs) are in route space (ToRoute before
// sending, ToWorld after receiving): two peers may be in different frames for a moment while a
// shift reaches them.
public static class WorldOrigin
{
    // The route-space point that is at the world's zero on this peer.
    public static Vector3 Offset { get; private set; }

    // Which of the route's sections the origin is at now (RouteSet).
    public static int Section { get; private set; }

    // A shift: 'delta' was added to every world position (the world moved by it).
    public static event System.Action<Vector3> Shifted;

    public static Vector3 ToRoute(Vector3 world) => world + Offset;
    public static Vector3 ToWorld(Vector3 route) => route - Offset;

    // The ground's textures, noise and the like repeat across this many meters (a whole number
    // of each one's period - MuavinCommon.hlsl's MUAVIN_PATTERN_PERIOD): the shaders get the
    // offset modulo it (_MuavinRouteShift) and draw in route space, so nothing jumps.
    private const float PatternPeriod = 15360f;
    private static readonly int RouteShiftId = Shader.PropertyToID("_MuavinRouteShift");

    private static void SetShaderShift()
    {
        float Wrap(float v) => v - PatternPeriod * Mathf.Floor(v / PatternPeriod);
        Shader.SetGlobalVector(RouteShiftId, new Vector4(Wrap(Offset.x), 0f, Wrap(Offset.z), 0f));
    }

    // Moves this peer's world so the route point 'offset' is at zero. Whatever's in the world
    // is moved by its listeners (except the bus: RoadGenerator moves it, or it arrives moved).
    public static void MoveTo(Vector3 offset, int section)
    {
        Section = section;
        Vector3 delta = Offset - offset;
        if (delta == Vector3.zero)
            return;
        Offset = offset;
        SetShaderShift();
        Physics.SyncTransforms();
        if (Shifted != null)
        {
            foreach (System.Delegate listener in Shifted.GetInvocationList())
            {
                try
                {
                    ((System.Action<Vector3>)listener)(delta);
                }
                catch (System.Exception e)
                {
                    Debug.LogException(e);
                }
            }
        }
        Physics.SyncTransforms();
        Debug.Log($"[Origin] section {section}, origin at {offset} (world moved {delta}).");
    }

    // A fresh scene starts in route space as it was saved: zero.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        Offset = Vector3.zero;
        Section = 0;
        Shifted = null;
        UnityEngine.SceneManagement.SceneManager.sceneUnloaded += _ =>
        {
            Offset = Vector3.zero;
            Section = 0;
            SetShaderShift();
        };
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void ResetShader() => SetShaderShift();
}
