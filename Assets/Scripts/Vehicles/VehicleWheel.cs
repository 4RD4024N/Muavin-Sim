using UnityEngine;

// Wraps one wheel mesh so it can be steered/spun around its own visual center regardless of
// where the imported model's pivot actually sits. The bus wheel meshes (Wheel_FL/ML/RL) have
// their pivot far from the visible geometry - rotating the raw node directly would swing the
// whole wheel through a wide arc instead of spinning or turning in place, the same pivot-offset
// problem the baggage models had (see BaggageSceneSetup.SpawnBagPickup). Working entirely in
// world space here sidesteps needing to reason about the mesh's own weird local coordinates.
public class VehicleWheel : MonoBehaviour
{
    [SerializeField] private Transform steerPivot;
    [SerializeField] private Transform spinPivot;
    [SerializeField] private bool isSteerable;
    [SerializeField] private float radius = 0.5f;

    public bool IsSteerable => isSteerable;
    public float Radius => radius;

    public static VehicleWheel Create(Transform parent, Transform wheelMesh, bool steerable, string wheelName)
    {
        Bounds worldBounds = CalculateWorldBounds(wheelMesh);

        GameObject steerObj = new GameObject($"{wheelName}_Steer");
        steerObj.transform.SetParent(parent, true);
        steerObj.transform.position = worldBounds.center;
        steerObj.transform.rotation = parent.rotation;

        GameObject spinObj = new GameObject($"{wheelName}_Spin");
        spinObj.transform.SetParent(steerObj.transform, true);
        spinObj.transform.position = worldBounds.center;
        spinObj.transform.rotation = parent.rotation;

        // worldPositionStays keeps the mesh exactly where it visually is - only its
        // reported localPosition changes, becoming the (small, correct) offset from the
        // new pivot at the mesh's own visual center instead of the model's far-off pivot.
        wheelMesh.SetParent(spinObj.transform, true);

        VehicleWheel wheel = steerObj.AddComponent<VehicleWheel>();
        wheel.steerPivot = steerObj.transform;
        wheel.spinPivot = spinObj.transform;
        wheel.isSteerable = steerable;
        wheel.radius = worldBounds.extents.y;

        return wheel;
    }

    public void SetSteerAngle(float degrees)
    {
        if (steerPivot != null)
            steerPivot.localRotation = Quaternion.Euler(0f, degrees, 0f);
    }

    // The axle runs sideways across the vehicle - perpendicular to the direction of travel
    // and to world-up - which in this bus's local space (front faces -X, see Vehicle.cs) is
    // the local Z axis, not X.
    public void Spin(float distanceDelta)
    {
        if (spinPivot == null || radius <= 0.0001f)
            return;

        float degrees = (distanceDelta / (radius * Mathf.PI * 2f)) * 360f;
        spinPivot.Rotate(Vector3.forward, degrees, Space.Self);
    }

    private static Bounds CalculateWorldBounds(Transform wheelMesh)
    {
        Renderer[] renderers = wheelMesh.GetComponentsInChildren<Renderer>();
        if (renderers.Length == 0)
            return new Bounds(wheelMesh.position, Vector3.one * 0.5f);

        Bounds worldBounds = renderers[0].bounds;
        for (int i = 1; i < renderers.Length; i++)
            worldBounds.Encapsulate(renderers[i].bounds);

        return worldBounds;
    }
}
