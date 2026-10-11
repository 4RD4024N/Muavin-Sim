using UnityEngine;

// Exhaust out of the model's Point_Exhaust (its forward is the way the smoke leaves): a faint
// haze at idle, darker and thicker on the throttle (more with a sick engine), and a sooty puff
// when the engine catches. On every peer, from the bus's synced engine state. An electric bus
// (BusCatalog) has none: no smoke, and its model's Exhaust_Pipe hidden.
public class BusExhaust : MonoBehaviour
{
    private Vehicle vehicle;
    private BusEngine engine;
    private Transform outlet;
    private ParticleSystem smoke;
    private bool wasRunning;
    private float load;
    private GameObject pipe;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void AddToBuses()
    {
        foreach (Vehicle bus in FindObjectsByType<Vehicle>())
            AddExtras(bus.gameObject);
    }

    // The runtime-built extras (smoke, LED signs, skids, spray) - for the scene's bus at load
    // and for any bus spawned later (Vehicle.Awake).
    public static void AddExtras(GameObject bus)
    {
        if (!bus.TryGetComponent(out BusExhaust _))
            bus.AddComponent<BusExhaust>();
        if (!bus.TryGetComponent(out BusDestinationSign _) && !bus.TryGetComponent(out Car _)) // a car has no route sign
            bus.AddComponent<BusDestinationSign>();
        if (!bus.TryGetComponent(out BusSkid _))
            bus.AddComponent<BusSkid>();
        if (!bus.TryGetComponent(out BusSpray _))
            bus.AddComponent<BusSpray>();
        // A car's exhaust pops and burbles off the throttle (not a bus's).
        if (bus.TryGetComponent(out Car _) && !bus.TryGetComponent(out CarExhaustPops _))
            bus.AddComponent<CarExhaustPops>();
    }

    private void Start()
    {
        vehicle = GetComponent<Vehicle>();
        engine = GetComponent<BusEngine>();
        foreach (Transform t in GetComponentsInChildren<Transform>(true))
        {
            if (t.name == "Point_Exhaust")
                outlet = t;
            else if (t.name == "Exhaust_Pipe")
                pipe = t.gameObject;
        }
        if (outlet == null)
        {
            enabled = false;
            return;
        }

        GameObject host = new GameObject("ExhaustSmoke");
        host.transform.SetParent(outlet, false);
        smoke = host.AddComponent<ParticleSystem>();
        smoke.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = smoke.main;
        main.loop = true;
        main.startLifetime = new ParticleSystem.MinMaxCurve(1.2f, 2.2f);
        main.startSpeed = new ParticleSystem.MinMaxCurve(0.6f, 1.4f);
        main.startSize = new ParticleSystem.MinMaxCurve(0.18f, 0.35f);
        main.startRotation = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
        main.startColor = new Color(0.55f, 0.56f, 0.58f, 0.18f);
        main.gravityModifier = -0.04f; // warm: drifts up a little
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.maxParticles = 300;
        var shape = smoke.shape;
        shape.shapeType = ParticleSystemShapeType.Cone;
        shape.angle = 12f;
        shape.radius = 0.04f;
        var size = smoke.sizeOverLifetime;
        size.enabled = true;
        size.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 0.6f, 1f, 3.2f));
        var color = smoke.colorOverLifetime;
        color.enabled = true;
        Gradient fade = new Gradient();
        fade.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
            new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.1f), new GradientAlphaKey(0f, 1f) });
        color.color = fade;
        var emission = smoke.emission;
        emission.rateOverTime = 0f;
        ParticleSystemRenderer renderer = host.GetComponent<ParticleSystemRenderer>();
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        Material material = BusSpray.BuildMaterial();
        if (material != null)
            renderer.sharedMaterial = material;
        smoke.Play();
    }

    private void Update()
    {
        if (smoke == null)
            return;
        bool electric = vehicle.IsElectric;
        if (pipe != null && pipe.activeSelf == electric)
            pipe.SetActive(!electric);
        bool running = vehicle.EngineRunning && !electric;
        var main = smoke.main;
        var emission = smoke.emission;
        if (running && !wasRunning)
        {
            // Catching: a dark puff.
            main.startColor = new Color(0.22f, 0.22f, 0.23f, 0.5f);
            smoke.Emit(26);
        }
        wasRunning = running;
        if (!running)
        {
            emission.rateOverTime = 0f;
            return;
        }
        load = Mathf.Lerp(load, vehicle.Accelerator, 1f - Mathf.Exp(-4f * Time.deltaTime));
        float sick = engine != null ? Mathf.Clamp01((engine.CurrentFault != 0 ? 0.6f : 0f) + (1f - engine.Health) * 0.6f) : 0f;
        emission.rateOverTime = Mathf.Lerp(5f, 40f, load) + sick * 20f;
        float grey = Mathf.Lerp(0.6f, 0.28f, Mathf.Max(load, sick * 0.7f));
        main.startColor = new Color(grey, grey, grey + 0.02f, Mathf.Lerp(0.12f, 0.35f, Mathf.Max(load, sick)));
        main.startSpeed = new ParticleSystem.MinMaxCurve(0.6f + load * 1.5f, 1.4f + load * 2.5f);
    }
}
