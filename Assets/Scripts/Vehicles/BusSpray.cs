using UnityEngine;
using UnityEngine.Rendering;

// Spray off a wet road: a misty fan of water thrown up and back behind each wheel, heavier
// the faster the bus goes and the wetter the road (WorldEnvironment.Wetness); the rear wheels
// throw the most. On every peer, from the bus's synced speed. Added to the bus at startup.
public class BusSpray : MonoBehaviour
{
    [SerializeField] private float maxRatePerWheel = 90f;
    [SerializeField] private float fullSpeed = 22f; // m/s for the full spray

    private Vehicle vehicle;
    private VehicleWheel[] wheels;
    private ParticleSystem[] sprays;
    private float[] rearShare;
    private Vector3[] contacts; // where each wheel meets the road, in the bus's space
    private float probeTimer;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void AddToBuses()
    {
        foreach (Vehicle bus in FindObjectsByType<Vehicle>())
        {
            if (!bus.TryGetComponent(out BusSpray _))
                bus.gameObject.AddComponent<BusSpray>();
        }
    }

    private void Start()
    {
        vehicle = GetComponent<Vehicle>();
        wheels = GetComponentsInChildren<VehicleWheel>(true);
        sprays = new ParticleSystem[wheels.Length];
        rearShare = new float[wheels.Length];
        contacts = new Vector3[wheels.Length];
        Material material = BuildMaterial();
        Vector3 front = vehicle.FrontRotation * Vector3.forward;
        float frontMost = float.MinValue, rearMost = float.MaxValue;
        foreach (VehicleWheel wheel in wheels)
        {
            float along = Vector3.Dot(wheel.transform.position - transform.position, front);
            frontMost = Mathf.Max(frontMost, along);
            rearMost = Mathf.Min(rearMost, along);
        }
        for (int i = 0; i < wheels.Length; i++)
        {
            float along = Vector3.Dot(wheels[i].transform.position - transform.position, front);
            contacts[i] = transform.InverseTransformPoint(wheels[i].transform.position - Vector3.up * wheels[i].Radius);
            rearShare[i] = Mathf.Approximately(frontMost, rearMost) ? 1f : Mathf.Lerp(0.45f, 1f, Mathf.InverseLerp(frontMost, rearMost, along));
            sprays[i] = BuildSpray(wheels[i], material);
        }
    }

    private ParticleSystem BuildSpray(VehicleWheel wheel, Material material)
    {
        GameObject host = new GameObject("WheelSpray");
        host.transform.SetParent(transform, false);
        ParticleSystem spray = host.AddComponent<ParticleSystem>();
        spray.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = spray.main;
        main.loop = true;
        main.startLifetime = new ParticleSystem.MinMaxCurve(0.45f, 0.9f);
        main.startSpeed = new ParticleSystem.MinMaxCurve(1.5f, 4f);
        main.startSize = new ParticleSystem.MinMaxCurve(0.35f, 0.8f);
        main.startRotation = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
        main.startColor = new Color(0.82f, 0.85f, 0.88f, 0.22f);
        main.gravityModifier = 0.25f;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.maxParticles = 400;
        var shape = spray.shape;
        shape.shapeType = ParticleSystemShapeType.Cone;
        shape.angle = 28f;
        shape.radius = 0.15f;
        var size = spray.sizeOverLifetime;
        size.enabled = true;
        size.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 0.5f, 1f, 1.8f));
        var color = spray.colorOverLifetime;
        color.enabled = true;
        Gradient fade = new Gradient();
        fade.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
            new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.15f), new GradientAlphaKey(0f, 1f) });
        color.color = fade;
        var emission = spray.emission;
        emission.rateOverTime = 0f;
        ParticleSystemRenderer renderer = host.GetComponent<ParticleSystemRenderer>();
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        if (material != null)
            renderer.sharedMaterial = material;
        spray.Play();
        return spray;
    }

    // A soft round puff for the mist.
    public static Material BuildMaterial()
    {
        if (RuntimeMaterials.ParticlesTransparent == null)
            return null;
        const int size = 64;
        Texture2D puff = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
        Color32[] pixels = new Color32[size * size];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(size * 0.5f, size * 0.5f)) / (size * 0.5f);
                float a = Mathf.Clamp01(1f - d);
                pixels[y * size + x] = new Color32(255, 255, 255, (byte)(a * a * 255f));
            }
        }
        puff.SetPixels32(pixels);
        puff.Apply(false, true);
        Material material = new Material(RuntimeMaterials.ParticlesTransparent);
        material.SetTexture("_BaseMap", puff);
        material.SetColor("_BaseColor", Color.white);
        return material;
    }

    private void LateUpdate()
    {
        if (vehicle == null || sprays == null)
            return;
        WorldEnvironment world = WorldEnvironment.Instance;
        float wet = world != null ? Mathf.Clamp01(world.Wetness * 1.3f - 0.15f) : 0f;
        float speed = Mathf.Abs(vehicle.ForwardSpeed);
        float amount = wet * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(3f, fullSpeed, speed));

        // Where the wheels meet the road: found now and then straight down from each (past the
        // bus's own colliders), kept in the bus's space.
        probeTimer -= Time.deltaTime;
        if (amount > 0f && probeTimer <= 0f)
        {
            probeTimer = 0.5f;
            for (int i = 0; i < wheels.Length; i++)
            {
                if (wheels[i] == null)
                    continue;
                Vector3 from = wheels[i].transform.position + Vector3.up * 0.5f;
                float best = float.MaxValue;
                foreach (RaycastHit hit in Physics.RaycastAll(from, Vector3.down, 4f, ~0, QueryTriggerInteraction.Ignore))
                {
                    if (hit.distance < best && hit.collider.GetComponentInParent<Vehicle>() != vehicle)
                    {
                        best = hit.distance;
                        contacts[i] = transform.InverseTransformPoint(hit.point);
                    }
                }
            }
        }

        // Behind each wheel, thrown back (against the travel) and up.
        Vector3 travel = vehicle.FrontRotation * Vector3.forward * (vehicle.ForwardSpeed < 0f ? -1f : 1f);
        Vector3 up = transform.up;
        Quaternion aim = Quaternion.LookRotation(Vector3.Normalize(-travel + up * 0.35f), up);
        for (int i = 0; i < sprays.Length; i++)
        {
            VehicleWheel wheel = wheels[i];
            if (wheel == null || sprays[i] == null)
                continue;
            Vector3 contact = transform.TransformPoint(contacts[i]) + up * 0.08f - travel * wheel.Radius * 0.8f;
            sprays[i].transform.SetPositionAndRotation(contact, aim);
            var emission = sprays[i].emission;
            emission.rateOverTime = amount * maxRatePerWheel * rearShare[i];
            var main = sprays[i].main;
            main.startSpeed = new ParticleSystem.MinMaxCurve(1f + speed * 0.08f, 2.5f + speed * 0.18f);
        }
    }
}
