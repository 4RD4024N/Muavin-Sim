using System.Collections.Generic;
using UnityEngine;

// The route model's surfaces in the project's own materials (Assets/Materials/Environment/
// Ground_*, Foliage_*: textured ground in world space, leaves in the wind - see
// MuavinSim/Ground and MuavinSim/Foliage). The route is a prefab instance of ~26,000 objects
// whose materials come from the model import, so they're swapped here at startup, by material
// name, instead of overriding thousands of renderers in the scene file. Runs before the
// other startup scripts, so WorldEnvironment and StreetLights see the swapped materials.
[DefaultExecutionOrder(-100)]
public class RouteSurfaces : MonoBehaviour
{
    [System.Serializable]
    public struct Swap
    {
        public string source;      // the model's material name
        public Material material;
    }

    [SerializeField] private Swap[] swaps = new Swap[0];

    private readonly Dictionary<string, Material> byName = new Dictionary<string, Material>();
    private static RouteSurfaces instance;

    private void Awake()
    {
        instance = this;
        foreach (Swap swap in swaps)
        {
            if (!string.IsNullOrEmpty(swap.source) && swap.material != null)
                byName[swap.source] = swap.material;
        }
        SwapIn(FindObjectsByType<Renderer>(FindObjectsInactive.Include));
    }

    private void OnDestroy()
    {
        if (instance == this)
            instance = null;
    }

    // A route loaded later (RouteSet.Load, when its line comes up): its surfaces swapped as it
    // comes in, before anything else looks at it.
    public static void Apply(GameObject root)
    {
        if (instance != null && root != null)
            instance.SwapIn(root.GetComponentsInChildren<Renderer>(true));
    }

    private void SwapIn(Renderer[] renderers)
    {
        if (byName.Count == 0)
            return;
        int swapped = 0;
        foreach (Renderer renderer in renderers)
        {
            Material[] materials = renderer.sharedMaterials;
            bool changed = false;
            for (int i = 0; i < materials.Length; i++)
            {
                if (materials[i] != null && byName.TryGetValue(BaseName(materials[i].name), out Material material))
                {
                    materials[i] = material;
                    changed = true;
                }
            }
            if (changed)
            {
                renderer.sharedMaterials = materials;
                swapped++;
            }
        }
        Debug.Log($"[Surfaces] {swapped} renderers in the project's ground and foliage materials.");
    }

    // "Asphalt (Instance)" -> "Asphalt".
    private static string BaseName(string name)
    {
        int cut = name.IndexOf(" (", System.StringComparison.Ordinal);
        return cut > 0 ? name.Substring(0, cut) : name;
    }
}
