using System.Collections.Generic;
using UnityEngine;

// The route model's surfaces in the project's own materials (Assets/Materials/Environment/
// Ground_*, Foliage_*: textured ground in world space, leaves in the wind - see
// MuavinSim/Ground and MuavinSim/Foliage). The route is a prefab instance of ~26,000 objects
// whose materials come from the model import, so they're swapped here at startup, by material
// name, instead of overriding thousands of renderers in the scene file. Runs before the
// other startup scripts, so WorldEnvironment and StreetLights see the swapped materials.
// A model's material with a texture of its own going to the foliage shader (the trees of the
// 2026-10-13 route models: leaf cards cut by their alpha, bark, the wind's weight in the vertex
// color's red) gets a copy of the foliage material with that texture - the leaves and the bark
// swaying alike, so the twigs stay in the leaves. Swaps marked texturedOnly leave untextured
// materials as they are (the older routes' plain trunks).
[DefaultExecutionOrder(-100)]
public class RouteSurfaces : MonoBehaviour
{
    [System.Serializable]
    public struct Swap
    {
        public string source;      // the model's material name
        public Material material;
        public bool texturedOnly;
    }

    [SerializeField] private Swap[] swaps = new Swap[0];

    private readonly Dictionary<string, Swap> byName = new Dictionary<string, Swap>();
    private readonly Dictionary<(Material, Texture), Material> textured = new Dictionary<(Material, Texture), Material>();
    private static readonly string[] TextureNames = { "baseColorTexture", "_BaseMap", "_MainTex" };
    private const float TexturedFoliageSway = 0.2f; // m, leaves and bark alike
    private static RouteSurfaces instance;

    private void Awake()
    {
        instance = this;
        foreach (Swap swap in swaps)
        {
            if (!string.IsNullOrEmpty(swap.source) && swap.material != null)
                byName[swap.source] = swap;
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
                if (materials[i] == null || !byName.TryGetValue(BaseName(materials[i].name), out Swap swap))
                    continue;
                Material material = Resolve(materials[i], swap);
                if (material != null && material != materials[i])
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

    // The material to use for 'source': the swap's, or for a textured source going to the
    // foliage shader a copy of it with that texture (null: leave it).
    private Material Resolve(Material source, Swap swap)
    {
        Texture texture = null;
        foreach (string name in TextureNames)
        {
            if (source.HasProperty(name) && source.GetTexture(name) != null)
            {
                texture = source.GetTexture(name);
                break;
            }
        }
        if (texture == null)
            return swap.texturedOnly ? null : swap.material;
        if (swap.material.shader == null || swap.material.shader.name != "MuavinSim/Foliage")
            return swap.material;
        if (textured.TryGetValue((swap.material, texture), out Material copy))
            return copy;

        copy = new Material(swap.material) { name = swap.material.name + " (" + texture.name + ")" };
        copy.SetTexture("_BaseMap", texture);
        copy.SetColor("_BaseColor", new Color(0.95f, 0.95f, 0.95f));
        copy.SetFloat("_WindStrength", TexturedFoliageSway);
        copy.SetFloat("_WindRed", 1f);
        copy.EnableKeyword("_WIND_RED");
        // A leaf card (glTF alpha MASK) cut by its alpha, seen from both sides.
        bool cut = source.IsKeywordEnabled("_ALPHATEST_ON") || source.renderQueue == (int)UnityEngine.Rendering.RenderQueue.AlphaTest;
        if (cut)
        {
            copy.SetFloat("_AlphaClip", 1f);
            copy.EnableKeyword("_ALPHATEST_ON");
            copy.SetFloat("_Cutoff", source.HasProperty("alphaCutoff") ? source.GetFloat("alphaCutoff") : 0.5f);
            copy.SetFloat("_Cull", (float)UnityEngine.Rendering.CullMode.Off);
        }
        textured[(swap.material, texture)] = copy;
        return copy;
    }

    // "Asphalt (Instance)" -> "Asphalt".
    private static string BaseName(string name)
    {
        int cut = name.IndexOf(" (", System.StringComparison.Ordinal);
        return cut > 0 ? name.Substring(0, cut) : name;
    }
}
