using System.Collections.Generic;
using UnityEngine;

// People about the rest stop while it's there (built with its visual on every peer, gone with
// it): some at the tea garden's tables with a glass of tea in front of them and some on the
// benches (seated, with PassengerLife's phone, paper and dozing), two smoking by the building's
// corner, and a short queue at the market counter. Copies of the scene's person template
// (TripManager's officer template), dressed at random; nothing here is networked or matters
// to the game - each peer has its own.
public class RestStopCrowd : MonoBehaviour
{
    private const float HipHeight = 0.85f; // a seated figure's hips above its root (Passenger)

    private readonly List<(Transform smoker, ParticleSystem puff, float next)> smokers = new List<(Transform, ParticleSystem, float)>();
    private Material smokeMaterial;

    public static RestStopCrowd Build(Transform stop, GameObject person, GameObject teaGlass, Transform market, float modelSide, int seed)
    {
        if (person == null)
            return null;
        GameObject root = new GameObject("RestStopCrowd");
        root.transform.SetParent(stop, false);
        RestStopCrowd crowd = root.AddComponent<RestStopCrowd>();
        crowd.Populate(stop, person, teaGlass, market, modelSide, new System.Random(seed));
        return crowd;
    }

    private void Populate(Transform stop, GameObject person, GameObject teaGlass, Transform market, float modelSide, System.Random random)
    {
        var seats = new List<Transform>();
        var tables = new List<Transform>();
        foreach (Transform t in stop)
        {
            if (t.name.StartsWith("Point_Seat_"))
                seats.Add(t);
            else if (t.name.StartsWith("Point_Table_"))
                tables.Add(t);
        }

        // Seated: about half the seats (fewer at a lower graphics quality - GraphicsQuality.CrowdShare).
        float crowd = GraphicsQuality.CrowdShare;
        int person_ = 0;
        foreach (Transform seat in seats)
        {
            if (random.NextDouble() > 0.45 * crowd)
                continue;
            GameObject sitter = Spawn(person, seat.position - Vector3.up * (HipHeight - 0.03f), seat.rotation, random, person_++);
            if (sitter == null)
                continue;
            HumanAnimator animator = sitter.GetComponentInChildren<HumanAnimator>(true);
            animator?.SetSeated(true);
            PassengerLife life = sitter.AddComponent<PassengerLife>();
            life.ForceSeated = true;

            // A glass of tea on the table in front of them.
            Transform table = Nearest(tables, seat.position, 1.4f);
            if (teaGlass != null && table != null)
            {
                Vector3 toSitter = seat.position - table.position;
                toSitter.y = 0f;
                Vector3 at = table.position + Vector3.ClampMagnitude(toSitter, 0.28f) + Vector3.up * 0.002f;
                GameObject glass = Instantiate(teaGlass, at, Quaternion.Euler(0f, (float)random.NextDouble() * 360f, 0f), transform);
                foreach (Collider c in glass.GetComponentsInChildren<Collider>())
                    Destroy(c);
                Ground(glass.transform, at.y);
            }
        }

        // Smoking by the building's corner (model space; its X may come mirrored).
        Vector3[] smokeSpots = { new Vector3(13.2f, 0.18f, 16.3f), new Vector3(14.1f, 0.18f, 17.1f) };
        for (int i = 0; i < (crowd < 0.5f ? 1 : smokeSpots.Length); i++)
        {
            Vector3 local = new Vector3(smokeSpots[i].x * modelSide, smokeSpots[i].y, smokeSpots[i].z);
            Vector3 other = new Vector3(smokeSpots[1 - i].x * modelSide, 0.18f, smokeSpots[1 - i].z);
            Vector3 at = stop.TransformPoint(local);
            Vector3 facing = stop.TransformPoint(other) - at;
            facing.y = 0f;
            GameObject smoker = Spawn(person, at, Quaternion.LookRotation(facing.normalized, Vector3.up), random, person_++);
            if (smoker == null)
                continue;
            smoker.AddComponent<PassengerLife>();
            AddCigarette(smoker.transform);
        }

        // The queue at the market counter, facing it.
        if (market != null)
        {
            int queue = Mathf.RoundToInt((2 + random.Next(2)) * crowd);
            for (int i = 0; i < queue; i++)
            {
                Vector3 at = market.TransformPoint(new Vector3((float)(random.NextDouble() - 0.5) * 0.3f, 0f, -1.2f - i * 0.85f));
                GameObject waiting = Spawn(person, at, Quaternion.LookRotation(market.forward, Vector3.up), random, person_++);
                if (waiting != null)
                    waiting.AddComponent<PassengerLife>();
            }
        }
    }

    private GameObject Spawn(GameObject person, Vector3 at, Quaternion facing, System.Random random, int index)
    {
        GameObject copy = SpawnPerson(person, transform, at, facing, random.Next());
        copy.name = $"RestStopPerson_{index}";
        return copy;
    }

    // A copy of the person template standing at 'at' (dressed by 'look'), not solid - a seller,
    // a customer, someone at the fountain (TripManager) or one of the crowd.
    public static GameObject SpawnPerson(GameObject person, Transform parent, Vector3 at, Quaternion facing, int look)
    {
        GameObject copy = Instantiate(person, at, facing, parent);
        copy.SetActive(true);
        foreach (Collider c in copy.GetComponentsInChildren<Collider>())
            Destroy(c);
        HumanAppearance appearance = copy.GetComponentInChildren<HumanAppearance>(true);
        appearance?.Apply(look, conductor: false);
        LightProbesOff.Apply(copy);
        return copy;
    }

    private static Transform Nearest(List<Transform> points, Vector3 to, float within)
    {
        Transform best = null;
        float bestDistance = within;
        foreach (Transform p in points)
        {
            Vector3 d = p.position - to;
            d.y = 0f;
            if (d.magnitude < bestDistance)
            {
                bestDistance = d.magnitude;
                best = p;
            }
        }
        return best;
    }

    // Sits a prop's lowest point on 'y'.
    private static void Ground(Transform prop, float y)
    {
        Renderer[] renderers = prop.GetComponentsInChildren<Renderer>();
        if (renderers.Length == 0)
            return;
        float bottom = float.MaxValue;
        foreach (Renderer r in renderers)
            bottom = Mathf.Min(bottom, r.bounds.min.y);
        prop.position += Vector3.up * (y - bottom);
    }

    // A cigarette in the right hand (its lit end glowing) and the smoke: a thin wisp off its
    // tip, and now and then a puff breathed out.
    private void AddCigarette(Transform smoker)
    {
        Transform hand = null, head = null;
        foreach (Transform t in smoker.GetComponentsInChildren<Transform>(true))
        {
            if (t.name == "Hand.R") hand = t;
            else if (t.name == "Head") head = t;
        }
        if (hand == null || head == null)
            return;
        GameObject cigarette = RuntimeMaterials.Primitive(PrimitiveType.Cylinder);
        Destroy(cigarette.GetComponent<Collider>());
        cigarette.name = "Cigarette";
        cigarette.transform.SetParent(hand, false);
        cigarette.transform.localPosition = new Vector3(0f, 0.08f, 0.03f);
        cigarette.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
        cigarette.transform.localScale = new Vector3(0.009f, 0.04f, 0.009f) / Mathf.Max(0.0001f, hand.lossyScale.x);
        Renderer paper = cigarette.GetComponent<Renderer>();
        paper.material.SetColor("_BaseColor", new Color(0.95f, 0.93f, 0.88f));
        paper.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

        smokeMaterial ??= BusSpray.BuildMaterial();
        ParticleSystem wisp = Smoke(cigarette.transform, new Vector3(0f, 1f, 0f), 0.35f, 6f, 0.025f);
        var wispEmission = wisp.emission;
        wispEmission.rateOverTime = 6f;
        ParticleSystem puff = Smoke(head, new Vector3(0f, 0.05f, 0.12f), 1.4f, 0f, 0.06f);
        smokers.Add((smoker, puff, Time.time + Random.Range(1f, 5f)));
    }

    private ParticleSystem Smoke(Transform parent, Vector3 localPosition, float life, float rate, float size)
    {
        GameObject host = new GameObject("Smoke");
        host.transform.SetParent(parent, false);
        host.transform.localPosition = localPosition;
        ParticleSystem smoke = host.AddComponent<ParticleSystem>();
        smoke.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = smoke.main;
        main.startLifetime = new ParticleSystem.MinMaxCurve(life * 0.7f, life);
        main.startSpeed = new ParticleSystem.MinMaxCurve(0.05f, 0.25f);
        main.startSize = new ParticleSystem.MinMaxCurve(size, size * 2f);
        main.startColor = new Color(0.85f, 0.86f, 0.88f, 0.28f);
        main.gravityModifier = -0.05f;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.maxParticles = 60;
        var shape = smoke.shape;
        shape.shapeType = ParticleSystemShapeType.Sphere;
        shape.radius = 0.01f;
        var grow = smoke.sizeOverLifetime;
        grow.enabled = true;
        grow.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 0.6f, 1f, 4f));
        var fade = smoke.colorOverLifetime;
        fade.enabled = true;
        Gradient g = new Gradient();
        g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
            new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.15f), new GradientAlphaKey(0f, 1f) });
        fade.color = g;
        var emission = smoke.emission;
        emission.rateOverTime = rate;
        ParticleSystemRenderer renderer = host.GetComponent<ParticleSystemRenderer>();
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        if (smokeMaterial != null)
            renderer.sharedMaterial = smokeMaterial;
        smoke.Play();
        return smoke;
    }

    private void Update()
    {
        for (int i = 0; i < smokers.Count; i++)
        {
            var (smoker, puff, next) = smokers[i];
            if (puff == null || Time.time < next)
                continue;
            puff.Emit(14);
            smokers[i] = (smoker, puff, Time.time + Random.Range(4f, 8f));
        }
    }
}
