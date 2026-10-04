using UnityEngine;

// Braking hard (or the handbrake at speed): the tires squeal, louder the harder, and leave dark
// marks on the road behind the wheels that fade out after a while. On every peer, from the
// bus's synced speed, brake and handbrake (and the ride's deceleration, BusInterior).
public class BusSkid : MonoBehaviour
{
    private const int MaxSegments = 900;
    private const float MarkWidth = 0.3f;
    private const float MarkSeconds = 90f; // how long a mark lasts before it's gone

    private Vehicle vehicle;
    private BusInterior interior;
    private VehicleWheel[] wheels;
    private AudioSource squeal;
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
        interior = GetComponentInChildren<BusInterior>();
        wheels = GetComponentsInChildren<VehicleWheel>(true);
        lastPoint = new Vector3[wheels.Length];
        marking = new bool[wheels.Length];

        GameObject sound = new GameObject("TireSqueal");
        sound.transform.SetParent(transform, false);
        squeal = ProceduralAudio.AddLoopSource(sound, BuildSqueal(), 6f, 120f);
        squeal.volume = 0f;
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
        float speed = Mathf.Abs(vehicle.ForwardSpeed);
        float decel = interior != null ? -interior.RideLongitudinal : 0f;
        // Squealing: a hard stop (over ~4.5 m/s² at speed), or the handbrake while still moving.
        float hard = Mathf.InverseLerp(4.5f, 8f, decel) * Mathf.InverseLerp(3f, 8f, speed) * Mathf.Clamp01(vehicle.BrakeAmount * 1.5f);
        float handbrake = vehicle.Handbrake ? Mathf.InverseLerp(2f, 6f, speed) : 0f;
        // Wheels spinning up or locked against the road (the wheel-speed tire model).
        float spinning = Mathf.InverseLerp(0.2f, 0.6f, vehicle.DrivenWheelSlip) * Mathf.InverseLerp(0.5f, 3f, Mathf.Max(speed, 1f));
        float target = Mathf.Max(Mathf.Max(hard, handbrake), spinning);
        intensity = Mathf.MoveTowards(intensity, target, Time.deltaTime * (target > intensity ? 6f : 3f));

        squeal.volume = intensity * 0.32f * GameAudio.EffectsVolume;
        squeal.pitch = 0.95f + intensity * 0.08f;
        if (squeal.volume > 0.01f && !squeal.isPlaying)
        {
            squeal.timeSamples = Random.Range(0, squeal.clip.samples);
            squeal.Play();
        }
        else if (squeal.volume <= 0.01f && squeal.isPlaying)
            squeal.Stop();

        // Marks behind the wheels that are sliding (the rear ones with the handbrake).
        for (int i = 0; i < wheels.Length; i++)
        {
            bool rear = Vector3.Dot(wheels[i].transform.position - transform.position, vehicle.FrontRotation * Vector3.forward) < 0f;
            float wheelSlide = vehicle.Handbrake && !rear ? hard : intensity;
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

    // Rubber squealing on asphalt: a wavering high tone over bright noise. Loops seamlessly.
    private static AudioClip BuildSqueal()
    {
        int rate = ProceduralAudio.SampleRate;
        int length = rate * 2;
        float loop = 2f;
        float[] samples = ProceduralAudio.BandNoise(length, 1400f, 5000f, new System.Random(808));
        double phase = 0;
        for (int i = 0; i < length; i++)
        {
            float t = (float)i / rate;
            // A whole number of wobbles over the loop so it joins up.
            float hz = 1150f + 12f * Mathf.Sin(2f * Mathf.PI * (1f / loop) * t); // steady (no siren-like wobble)
            phase += 2.0 * System.Math.PI * hz / rate;
            float tone = Mathf.Sin((float)phase) * 0.55f + Mathf.Sin((float)phase * 2f) * 0.2f;
            samples[i] = samples[i] * 0.55f + tone * 0.6f;
        }
        // The tone's phase doesn't land where it began: crossfade the last 50 ms into the start.
        int fade = rate / 20;
        for (int i = 0; i < fade; i++)
        {
            float k = (float)i / fade;
            samples[length - fade + i] = Mathf.Lerp(samples[length - fade + i], samples[i], k);
        }
        return ProceduralAudio.ToClip("TireSqueal", samples, 0.7f);
    }
}
