using System.Collections.Generic;
using UnityEngine;

// The route's street lamps after dark (WorldEnvironment.Darkness): every lamp's glass glows
// (the Env_LampLight material, a runtime copy), and a small pool of real lights is moved to the
// lamps nearest the camera (the route has about a thousand - one light each would be far too
// many), each pointing down from the model's Point_Light marker.
public class StreetLights : MonoBehaviour
{
    [SerializeField] private int poolSize = 18;
    [SerializeField] private float reach = 220f;
    [SerializeField] private float intensity = 6f;
    [SerializeField] private Color color = new Color(1f, 0.82f, 0.55f);
    [SerializeField] private float onDarkness = 0.45f;

    private readonly List<Vector3> heads = new List<Vector3>();
    private readonly List<Material> glass = new List<Material>();
    private readonly List<Light> pool = new List<Light>();
    private Color glassGlow;
    private float level = -1f;
    private float nextPick;

    private void Start()
    {
        foreach (Transform marker in FindObjectsByType<Transform>(FindObjectsInactive.Exclude))
        {
            if (marker.name == "Point_Light")
                heads.Add(marker.position);
        }

        var copies = new Dictionary<Material, Material>();
        foreach (Renderer renderer in FindObjectsByType<Renderer>(FindObjectsInactive.Exclude))
        {
            Material[] materials = renderer.sharedMaterials;
            bool changed = false;
            for (int i = 0; i < materials.Length; i++)
            {
                if (materials[i] == null || !materials[i].name.StartsWith("Env_LampLight"))
                    continue;
                if (!copies.TryGetValue(materials[i], out Material copy))
                {
                    copy = new Material(materials[i]) { name = materials[i].name + " (lit)" };
                    copy.EnableKeyword("_EMISSION");
                    copies[materials[i]] = copy;
                    glass.Add(copy);
                }
                materials[i] = copy;
                changed = true;
            }
            if (changed)
                renderer.sharedMaterials = materials;
        }
        glassGlow = new Color(1f, 0.85f, 0.6f);

        for (int i = 0; i < poolSize; i++)
        {
            GameObject lamp = new GameObject("StreetLamp");
            lamp.transform.SetParent(transform, false);
            lamp.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
            Light light = lamp.AddComponent<Light>();
            light.type = LightType.Spot;
            light.spotAngle = 125f;
            light.innerSpotAngle = 60f;
            light.range = 16f;
            light.color = color;
            light.shadows = LightShadows.None;
            light.enabled = false;
            pool.Add(light);
        }
        Debug.Log($"[StreetLights] {heads.Count} lamp heads, {glass.Count} lamp materials.");
    }

    private void Update()
    {
        WorldEnvironment world = WorldEnvironment.Instance;
        float target = world != null ? Mathf.InverseLerp(onDarkness - 0.15f, onDarkness + 0.15f, world.Darkness) : 0f;
        if (!Mathf.Approximately(target, level))
        {
            level = Mathf.MoveTowards(Mathf.Max(0f, level), target, Time.deltaTime * 0.5f);
            foreach (Material material in glass)
                material.SetColor("_EmissionColor", glassGlow * (0.05f + 5f * level));
            foreach (Light light in pool)
                light.intensity = intensity * level;
        }

        if (Time.time < nextPick)
            return;
        nextPick = Time.time + 0.5f;
        Camera camera = Camera.main;
        if (level <= 0.01f || camera == null)
        {
            foreach (Light light in pool)
                light.enabled = false;
            return;
        }

        // The nearest heads to the camera (a partial selection: the pool is small).
        Vector3 eye = camera.transform.position;
        var nearest = new List<(float d, Vector3 p)>();
        float limit = reach * reach;
        foreach (Vector3 head in heads)
        {
            float d = (head - eye).sqrMagnitude;
            if (d > limit)
                continue;
            nearest.Add((d, head));
        }
        nearest.Sort((a, b) => a.d.CompareTo(b.d));
        for (int i = 0; i < pool.Count; i++)
        {
            bool used = i < nearest.Count;
            pool[i].enabled = used;
            if (used)
                pool[i].transform.position = nearest[i].p;
        }
    }
}
