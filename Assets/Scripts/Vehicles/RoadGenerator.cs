using System.Collections.Generic;
using UnityEngine;

// Purely visual and local - every peer runs it off the bus's own (replicated) transform.
// Keeps a chain of short road segments that always reaches aheadDistance in front of the bus
// and removes segments once they fall behindDistance behind it. New segments bend gradually
// toward the point ahead of the bus, so the road follows the bus's heading through turns.
[RequireComponent(typeof(Vehicle))]
public class RoadGenerator : MonoBehaviour
{
    [SerializeField] private float aheadDistance = 10f;
    [SerializeField] private float behindDistance = 10f;
    [SerializeField] private float segmentLength = 2f;
    [SerializeField] private float roadWidth = 12f;
    [SerializeField] private float roadHeight = 0.02f; // just above the ground plane to avoid z-fighting
    [SerializeField] private float colliderThickness = 0.2f;
    [SerializeField] private float maxTurnPerSegment = 10f;
    [SerializeField] private Material roadMaterial;

    private readonly List<Transform> activeSegments = new List<Transform>();
    private readonly Stack<Transform> pooledSegments = new Stack<Transform>();
    private Vector3 chainEnd;
    private Vector3 chainDirection;
    private bool hasChain;
    private Mesh segmentMesh;
    private BoxCollider hullCollider;
    private Vehicle vehicle;

    private void Awake()
    {
        hullCollider = GetComponent<BoxCollider>();
        vehicle = GetComponent<Vehicle>();

        // Slightly longer than the spacing so consecutive segments overlap through bends.
        segmentMesh = BuildSegmentMesh(segmentLength * 1.15f, roadWidth);

        if (roadMaterial == null)
        {
            roadMaterial = new Material(Shader.Find("Universal Render Pipeline/Lit"));
            roadMaterial.color = new Color(0.12f, 0.12f, 0.13f);
        }
    }

    private void LateUpdate()
    {
        // Toggled off (Q, see Vehicle): clear the road; the chain is rebuilt from scratch
        // around the bus's current position once it's switched back on.
        if (vehicle != null && !vehicle.RoadEnabled)
        {
            if (hasChain)
            {
                for (int i = activeSegments.Count - 1; i >= 0; i--)
                    ReleaseSegment(i);
                hasChain = false;
            }
            return;
        }

        // The bus Transform's origin is the model's import pivot, meters off to the side of
        // the visible hull - measure from the hull collider's center instead.
        Vector3 busPosition = hullCollider != null ? transform.TransformPoint(hullCollider.center) : transform.position;
        busPosition.y = roadHeight;

        Vector3 forward = -transform.right; // matches Vehicle.cs's forward
        forward.y = 0f;
        if (forward.sqrMagnitude < 0.0001f)
            return;
        forward.Normalize();

        // Distances are counted from the bumpers, not the middle of a 12 m bus.
        float halfLength = hullCollider != null ? hullCollider.size.x * Mathf.Abs(transform.lossyScale.x) * 0.5f : 0f;
        float ahead = halfLength + aheadDistance;
        float behind = halfLength + behindDistance;

        // Start over when the chain no longer makes sense for where the bus is (first frame,
        // reversed well past it, or the bus jumped).
        Vector3 toChainEnd = chainEnd - busPosition;
        toChainEnd.y = 0f;
        bool chainTooFarAhead = Vector3.Dot(toChainEnd, forward) > ahead + segmentLength * 2f;
        bool chainTooFarAway = toChainEnd.magnitude > ahead + behind + segmentLength * 4f;
        if (!hasChain || chainTooFarAhead || chainTooFarAway)
            ResetChain(busPosition, forward, behind);

        Vector3 target = busPosition + forward * ahead;
        float maxTurnRadians = maxTurnPerSegment * Mathf.Deg2Rad;

        // Bounded so a bad state can never spin this loop forever.
        for (int i = 0; i < 64; i++)
        {
            Vector3 toTarget = target - chainEnd;
            toTarget.y = 0f;
            if (Vector3.Dot(toTarget, forward) < segmentLength)
                break;

            Vector3 direction = Vector3.RotateTowards(chainDirection, toTarget.normalized, maxTurnRadians, 0f);
            direction.y = 0f;
            direction.Normalize();

            PlaceSegment(chainEnd, direction);
            chainEnd += direction * segmentLength;
            chainDirection = direction;
        }

        for (int i = activeSegments.Count - 1; i >= 0; i--)
        {
            Vector3 offset = activeSegments[i].position - busPosition;
            offset.y = 0f;
            if (Vector3.Dot(offset, forward) < -behind)
                ReleaseSegment(i);
        }
    }

    private void ResetChain(Vector3 busPosition, Vector3 forward, float behind)
    {
        for (int i = activeSegments.Count - 1; i >= 0; i--)
            ReleaseSegment(i);

        chainEnd = busPosition - forward * behind;
        chainDirection = forward;
        hasChain = true;
    }

    private void PlaceSegment(Vector3 start, Vector3 direction)
    {
        Transform segment = pooledSegments.Count > 0 ? pooledSegments.Pop() : CreateSegment();
        Vector3 center = start + direction * (segmentLength * 0.5f);
        center.y = roadHeight;
        segment.SetPositionAndRotation(center, Quaternion.LookRotation(direction, Vector3.up));
        segment.gameObject.SetActive(true);
        activeSegments.Add(segment);
    }

    private void ReleaseSegment(int index)
    {
        Transform segment = activeSegments[index];
        activeSegments.RemoveAt(index);
        segment.gameObject.SetActive(false);
        pooledSegments.Push(segment);
    }

    private Transform CreateSegment()
    {
        GameObject segmentObj = new GameObject("RoadSegment");
        segmentObj.transform.SetParent(transform.parent, false);
        segmentObj.AddComponent<MeshFilter>().sharedMesh = segmentMesh;

        MeshRenderer meshRenderer = segmentObj.AddComponent<MeshRenderer>();
        meshRenderer.sharedMaterial = roadMaterial;
        meshRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

        // Solid road the wheels' ground rays land on. Its top face is flush with the ground
        // (the mesh is only lifted roadHeight to avoid z-fighting): a 2 cm step at the road
        // edge jolted the wheels every time they crossed it.
        BoxCollider roadCollider = segmentObj.AddComponent<BoxCollider>();
        roadCollider.size = new Vector3(roadWidth, colliderThickness, segmentLength * 1.15f);
        roadCollider.center = new Vector3(0f, -roadHeight - colliderThickness * 0.5f, 0f);
        return segmentObj.transform;
    }

    private void OnDestroy()
    {
        foreach (Transform segment in activeSegments)
        {
            if (segment != null)
                Destroy(segment.gameObject);
        }
        foreach (Transform segment in pooledSegments)
        {
            if (segment != null)
                Destroy(segment.gameObject);
        }
    }

    private static Mesh BuildSegmentMesh(float length, float width)
    {
        float halfWidth = width * 0.5f;
        float halfLength = length * 0.5f;

        Mesh mesh = new Mesh { name = "RoadSegment" };
        mesh.vertices = new[]
        {
            new Vector3(-halfWidth, 0f, -halfLength),
            new Vector3(halfWidth, 0f, -halfLength),
            new Vector3(halfWidth, 0f, halfLength),
            new Vector3(-halfWidth, 0f, halfLength),
        };
        mesh.uv = new[]
        {
            new Vector2(0f, 0f),
            new Vector2(1f, 0f),
            new Vector2(1f, 1f),
            new Vector2(0f, 1f),
        };
        mesh.triangles = new[] { 0, 2, 1, 0, 3, 2 };
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        return mesh;
    }
}
