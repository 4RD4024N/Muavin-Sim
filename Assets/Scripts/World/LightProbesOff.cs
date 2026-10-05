using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

// The scene has no baked light probes (the world is built in code), so a renderer set to blend
// probes only gets the sky's ambient light back - but working that out cost every frame: the
// GPU resident drawer interpolates probes again for each renderer that moved (the bus and all
// inside it, the traffic, the people; the whole world on an origin shift) - ~4.5 ms on the main
// thread and ~12 ms across the job threads. With probes off a renderer takes the same ambient
// light straight away. Everything in the scene is switched over at the start, again after each
// origin shift and every 20 s (what was spawned since); the traffic and the crowds as they're
// made (Apply). Tiny renderers' shadows go off on the way (TinyCaster). A sweep walks the scene a slice a frame (SweepPerFrame objects): done at once,
// 41 000 renderers held a frame up ~27 ms.
public class LightProbesOff : MonoBehaviour
{
    private const float SweepEvery = 20f;
    private const int SweepPerFrame = 2000;
    private float nextSweep;
    private bool sweepSoon = true;
    private readonly List<GameObject> roots = new List<GameObject>();
    private readonly List<(Transform node, int next)> walk = new List<(Transform, int)>();
    private int nextRoot = -1; // -1: no sweep under way

    // No baked probes to blend: always so in this game, unless a scene gets them baked.
    public static bool Unused => LightmapSettings.lightProbes == null || LightmapSettings.lightProbes.count == 0;

    public static void Apply(GameObject root)
    {
        if (root == null || !Unused)
            return;
        foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>(true))
            Off(renderer);
    }

    private static void Off(Renderer renderer)
    {
        if (renderer.lightProbeUsage != LightProbeUsage.Off)
            renderer.lightProbeUsage = LightProbeUsage.Off;
        // A tiny thing's shadow (a cup, a button, a bolt) is all but invisible, yet each one is
        // drawn again into the shadow map: they cast none (people's skinned meshes keep theirs).
        // (Only one that's showing: a hidden one's bounds read as nothing.)
        if (renderer.shadowCastingMode == ShadowCastingMode.On && renderer.enabled && renderer.gameObject.activeInHierarchy
            && !(renderer is SkinnedMeshRenderer) && !(renderer is ParticleSystemRenderer)
            && renderer.bounds.size.sqrMagnitude < TinyCaster * TinyCaster)
            renderer.shadowCastingMode = ShadowCastingMode.Off;
    }

    private const float TinyCaster = 0.3f; // m, across its bounds

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Create()
    {
        GameObject root = new GameObject("LightProbesOff");
        DontDestroyOnLoad(root);
        root.AddComponent<LightProbesOff>();
    }

    private void OnEnable() => WorldOrigin.Shifted += OnShifted;
    private void OnDisable() => WorldOrigin.Shifted -= OnShifted;

    private void OnShifted(Vector3 delta) => sweepSoon = true;

    private void Update()
    {
        if (nextRoot < 0)
        {
            if (!sweepSoon && Time.unscaledTime < nextSweep)
                return;
            sweepSoon = false;
            nextSweep = Time.unscaledTime + SweepEvery;
            if (!Unused)
                return;
            SceneManager.GetActiveScene().GetRootGameObjects(roots);
            nextRoot = 0;
            walk.Clear();
        }
        int budget = SweepPerFrame;
        while (budget > 0)
        {
            if (walk.Count == 0)
            {
                // The next root object of the scene, or the sweep is done.
                while (nextRoot < roots.Count && roots[nextRoot] == null)
                    nextRoot++;
                if (nextRoot >= roots.Count)
                {
                    nextRoot = -1;
                    roots.Clear();
                    return;
                }
                Push(roots[nextRoot++].transform);
                continue;
            }
            int top = walk.Count - 1;
            (Transform node, int next) = walk[top];
            if (node == null || next >= node.childCount)
            {
                walk.RemoveAt(top);
                continue;
            }
            walk[top] = (node, next + 1);
            Transform child = node.GetChild(next);
            if (child.childCount > 0)
                Push(child);
            else if (child.TryGetComponent(out Renderer leaf))
                Off(leaf);
            budget--;
        }
    }

    // Into the walk: its own renderer now, its children one by one.
    private void Push(Transform node)
    {
        if (node.TryGetComponent(out Renderer renderer))
            Off(renderer);
        walk.Add((node, 0));
    }
}
