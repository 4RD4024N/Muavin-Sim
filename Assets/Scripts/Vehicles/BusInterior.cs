using UnityEngine;

// Everything about the inside of the bus: passenger seats, where the conductor can walk,
// and how the ride feels. Lives on the bus root (next to its NetworkObject) because the
// player parents to it while inside, and Netcode needs the direct parent to be a
// NetworkObject.
//
// The hull collider is one solid box, so nobody physically walks inside. The conductor is
// parented to the bus and moved in its local space, clamped to walkZones (aisle + door
// area); passengers are snapped onto seat points. Both simply ride along as the bus drives.
public class BusInterior : MonoBehaviour
{
    [SerializeField] private Transform[] seats;
    [SerializeField] private Bounds[] walkZones; // in this transform's local space
    [SerializeField] private float floorLocalY;
    [SerializeField] private Transform entryPoint;
    [SerializeField] private Transform exitPoint;
    [SerializeField] private Transform rideCenter; // mid-floor point used to measure the ride

    // Server-only bookkeeping: which seat indices are taken.
    private bool[] occupied;

    private Vector3 lastRidePosition;
    private Vector3 lastRideVelocity;
    private bool hasRideSample;

    public int SeatCount => seats != null ? seats.Length : 0;
    public Vector3 EntryWorldPosition => entryPoint != null ? entryPoint.position : transform.position;
    public Vector3 ExitWorldPosition => exitPoint != null ? exitPoint.position : transform.position;
    public float Speed { get; private set; }
    // Horizontal acceleration passengers feel (braking, cornering, crashes), smoothed.
    public float RideAcceleration { get; private set; }

    public Transform GetSeat(int index) => seats != null && index >= 0 && index < seats.Length ? seats[index] : null;

    // Server only. Random free seat so passengers spread out; -1 when the bus is full.
    public int ClaimSeat()
    {
        if (seats == null || seats.Length == 0)
            return -1;
        if (occupied == null || occupied.Length != seats.Length)
            occupied = new bool[seats.Length];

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

    // Nearest point inside the walkable area, on the floor.
    public Vector3 ClampToWalkable(Vector3 worldPosition)
    {
        Vector3 local = transform.InverseTransformPoint(worldPosition);
        Vector3 best = local;
        float bestDistance = float.MaxValue;

        if (walkZones != null)
        {
            foreach (Bounds zone in walkZones)
            {
                Vector3 candidate = zone.ClosestPoint(local);
                float distance = (candidate - local).sqrMagnitude;
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = candidate;
                }
            }
        }

        best.y = floorLocalY;
        return transform.TransformPoint(best);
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
        Vector3 acceleration = (velocity - lastRideVelocity) / dt;
        acceleration.y = 0f;
        lastRidePosition = position;
        lastRideVelocity = velocity;

        Speed = new Vector3(velocity.x, 0f, velocity.z).magnitude;
        // Heavy smoothing: network updates arrive in steps, which would otherwise read as
        // constant jolts.
        RideAcceleration = Mathf.Lerp(RideAcceleration, acceleration.magnitude, 0.1f);
    }
}
