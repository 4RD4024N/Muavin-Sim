using UnityEngine;

// Any of the players' vehicles (buses and cars) working its tires past their grip - locked or
// spinning, or sliding sideways in a bend: their noise (TireSoundMixer: scrub at the edge, the
// squeal past it, a skid sliding outright, pitched by how fast the tread rubs the road; a bus's
// deeper), and the sliding wheels leave dark marks on the road that fade out after a while. From
// the tire model itself (VehicleWheel) on the driver's machine, its synced summary
// (Vehicle.Tires) on the others.
public class BusSkid : MonoBehaviour
{
    private const int MaxSegments = 900;
    private const float MarkWidth = 0.3f;
    private const float MarkSeconds = 90f; // how long a mark lasts before it's gone

    private Vehicle vehicle;
    private VehicleWheel[] wheels;
    private TireSoundMixer sound;
    private Vector3 wheelsMiddle;
    private float intensity;

    // The marks: one mesh, a ring of quads (four vertices each).
    private static Mesh marks;
    private static Vector3[] vertices;
    private static Color32[] colors;
    private static float[] bornAt;
    private static int next;
    private static GameObject marksObject;
    private Vector3[] lastPoint;
    private bool[] marking;
    private float fadeTimer;

    private void OnEnable() => WorldOrigin.Shifted += OnWorldShifted;
    private void OnDisable() => WorldOrigin.Shifted -= OnWorldShifted;

    // The world's origin moved (WorldOrigin): the marks on the road and where each wheel's
    // mark got to move with it (the marks once, whichever bus hears it first: they remember
    // the origin they were laid down at).
    private static Vector3 marksOrigin;

    private void OnWorldShifted(Vector3 delta)
    {
        if (lastPoint != null)
        {
            for (int i = 0; i < lastPoint.Length; i++)
                lastPoint[i] += delta;
        }
        if (vertices == null || marks == null || marksOrigin == WorldOrigin.Offset)
            return;
        Vector3 move = marksOrigin - WorldOrigin.Offset;
        marksOrigin = WorldOrigin.Offset;
        for (int i = 0; i < vertices.Length; i++)
            vertices[i] += move;
        marks.vertices = vertices;
        marks.RecalculateBounds();
    }

    private void Start()
    {
        vehicle = GetComponent<Vehicle>();
        wheels = GetComponentsInChildren<VehicleWheel>(true);
        lastPoint = new Vector3[wheels.Length];
        marking = new bool[wheels.Length];

        sound = new TireSoundMixer(transform, "Tire");
        // Where it's heard from on the others' machines (no wheel known there): the wheels' middle.
        foreach (VehicleWheel wheel in wheels)
            wheelsMiddle += transform.InverseTransformPoint(wheel.transform.position) / Mathf.Max(1, wheels.Length);
        BuildMarks();
    }

    private static void BuildMarks()
    {
        if (marksObject != null)
            return;
        marksObject = new GameObject("SkidMarks");
        marksOrigin = WorldOrigin.Offset;
        marks = new Mesh { name = "SkidMarks" };
        marks.MarkDynamic();
        vertices = new Vector3[MaxSegments * 4];
        colors = new Color32[MaxSegments * 4];
        bornAt = new float[MaxSegments];
        var uv = new Vector2[MaxSegments * 4];
        var triangles = new int[MaxSegments * 6];
        for (int s = 0; s < MaxSegments; s++)
        {
            int v = s * 4;
            uv[v] = new Vector2(0, 0); uv[v + 1] = new Vector2(1, 0); uv[v + 2] = new Vector2(0, 1); uv[v + 3] = new Vector2(1, 1);
            int t = s * 6;
            triangles[t] = v; triangles[t + 1] = v + 2; triangles[t + 2] = v + 1;
            triangles[t + 3] = v + 1; triangles[t + 4] = v + 2; triangles[t + 5] = v + 3;
            bornAt[s] = -999f;
        }
        marks.vertices = vertices;
        marks.uv = uv;
        marks.colors32 = colors;
        marks.triangles = triangles;
        marks.bounds = new Bounds(Vector3.zero, Vector3.one * 100000f);
        marksObject.AddComponent<MeshFilter>().sharedMesh = marks;
        MeshRenderer renderer = marksObject.AddComponent<MeshRenderer>();
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        // Rubber on asphalt: dark, fading with its vertex alpha (the particle shader takes the
        // vertex color; plain Unlit doesn't).
        Material material = new Material(RuntimeMaterials.ParticlesTransparent);
        material.SetColor("_BaseColor", Color.white);
        renderer.sharedMaterial = material;
    }

    private void Update()
    {
        if (vehicle == null)
            return;
        Vehicle.TireSound tires = vehicle.Tires;
        sound.Place(tires.Placed ? tires.Where : wheelsMiddle, Time.deltaTime);
        sound.Update(tires.Slip, tires.SlipSpeed, tires.Load, tires.Sliding, !vehicle.IsCar, GameAudio.EffectsVolume, Time.deltaTime);
        float target = Mathf.Clamp01((tires.Slip - 1f) / 1.5f);
        intensity = Mathf.MoveTowards(intensity, target, Time.deltaTime * (target > intensity ? 6f : 3f));

        // Marks behind the wheels that are sliding (each its own here; all alike on the others).
        bool own = vehicle.SimulatedHere;
        for (int i = 0; i < wheels.Length; i++)
        {
            float wheelSlide = own ? wheels[i].Slide : intensity;
            if (wheelSlide < 0.25f || !Ground(wheels[i], out Vector3 point, out Vector3 normal))
            {
                marking[i] = false;
                continue;
            }
            if (!marking[i])
            {
                marking[i] = true;
                lastPoint[i] = point;
                continue;
            }
            if ((point - lastPoint[i]).sqrMagnitude < 0.25f)
                continue; // a segment every half meter
            AddSegment(lastPoint[i], point, normal, (byte)(140 * Mathf.Clamp01(wheelSlide)));
            lastPoint[i] = point;
        }

        // Old marks fade (a few times a second is plenty).
        fadeTimer -= Time.deltaTime;
        if (fadeTimer <= 0f && marks != null)
        {
            fadeTimer = 0.5f;
            bool changed = false;
            for (int s = 0; s < MaxSegments; s++)
            {
                float age = Time.time - bornAt[s];
                if (age < MarkSeconds * 0.6f || age > MarkSeconds + 1f)
                    continue;
                float keep = 1f - Mathf.InverseLerp(MarkSeconds * 0.6f, MarkSeconds, age);
                for (int k = 0; k < 4; k++)
                {
                    Color32 c = colors[s * 4 + k];
                    byte a = (byte)(Mathf.Min(c.a, 140) * keep);
                    if (c.a != a)
                    {
                        c.a = a;
                        colors[s * 4 + k] = c;
                        changed = true;
                    }
                }
            }
            if (changed)
                marks.colors32 = colors;
        }
    }

    // Where the wheel meets the road (past the bus's own colliders).
    private bool Ground(VehicleWheel wheel, out Vector3 point, out Vector3 normal)
    {
        point = normal = Vector3.zero;
        float best = float.MaxValue;
        foreach (RaycastHit hit in Physics.RaycastAll(wheel.transform.position + Vector3.up * 0.3f, Vector3.down, wheel.Radius + 1.6f, ~0, QueryTriggerInteraction.Ignore))
        {
            if (hit.distance < best && hit.collider.GetComponentInParent<Vehicle>() == null)
            {
                best = hit.distance;
                point = hit.point;
                normal = hit.normal;
            }
        }
        return best < float.MaxValue;
    }

    private static void AddSegment(Vector3 from, Vector3 to, Vector3 normal, byte alpha)
    {
        Vector3 along = (to - from).normalized;
        Vector3 side = Vector3.Cross(normal, along).normalized * (MarkWidth * 0.5f);
        Vector3 lift = normal * 0.015f;
        int v = next * 4;
        vertices[v] = from - side + lift;
        vertices[v + 1] = from + side + lift;
        vertices[v + 2] = to - side + lift;
        vertices[v + 3] = to + side + lift;
        Color32 c = new Color32(18, 18, 20, alpha);
        colors[v] = colors[v + 1] = colors[v + 2] = colors[v + 3] = c;
        bornAt[next] = Time.time;
        next = (next + 1) % MaxSegments;
        marks.vertices = vertices;
        marks.colors32 = colors;
    }
}
