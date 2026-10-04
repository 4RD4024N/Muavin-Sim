using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// A coloured outline around a thing - the dash switch under the driver's aim (DashPanel), the
// spot on the galley counter a drink goes back to (CounterShelf): each of its meshes drawn once
// more, grown by 'width' on every side and inside out, in one flat colour, so only a rim shows
// around the thing itself. Built off; the caller switches the returned hulls on and off.
public static class OutlineHighlight
{
    public static readonly Color AimColor = new Color(0.15f, 1f, 0.95f);   // what the driver is about to press
    public static readonly Color PlaceColor = new Color(1f, 0.82f, 0.2f);  // where the thing in hand goes

    private static readonly Dictionary<Color, Material> materials = new Dictionary<Color, Material>();

    public static Material MaterialFor(Color color)
    {
        if (materials.TryGetValue(color, out Material material) && material != null)
            return material;
        material = new Material(RuntimeMaterials.Unlit != null ? RuntimeMaterials.Unlit : new Material(Shader.Find("Universal Render Pipeline/Unlit")))
        {
            name = "Outline",
        };
        material.SetColor("_BaseColor", color);
        material.color = color;
        material.SetFloat("_Cull", (float)CullMode.Front); // the far side of the grown copy: the rim
        // After everything see-through: a see-through thing that writes depth (CounterShelf's
        // ghost) still hides the rim's far side behind itself.
        material.renderQueue = 3100;
        materials[color] = material;
        return material;
    }

    // One hull per mesh under 'target' (text and earlier hulls left out), each a child of its
    // mesh, inactive.
    public static List<GameObject> Build(GameObject target, Color color, float width)
    {
        var hulls = new List<GameObject>();
        Material material = MaterialFor(color);
        foreach (MeshRenderer renderer in target.GetComponentsInChildren<MeshRenderer>(true))
        {
            if (renderer.name == "Outline" || renderer.GetComponent<TextMesh>() != null)
                continue;
            MeshFilter filter = renderer.GetComponent<MeshFilter>();
            if (filter == null || filter.sharedMesh == null)
                continue;

            // Grown about the mesh's middle by 'width' (world) on each side, whatever its scale.
            Bounds bounds = filter.sharedMesh.bounds;
            Vector3 lossy = renderer.transform.lossyScale;
            Vector3 size = new Vector3(bounds.size.x * Mathf.Abs(lossy.x), bounds.size.y * Mathf.Abs(lossy.y), bounds.size.z * Mathf.Abs(lossy.z));
            Vector3 grow = new Vector3(Grow(size.x, width), Grow(size.y, width), Grow(size.z, width));

            GameObject hull = new GameObject("Outline");
            hull.transform.SetParent(renderer.transform, false);
            hull.transform.localScale = grow;
            hull.transform.localPosition = bounds.center - Vector3.Scale(grow, bounds.center);
            hull.AddComponent<MeshFilter>().sharedMesh = filter.sharedMesh;
            MeshRenderer drawn = hull.AddComponent<MeshRenderer>();
            drawn.sharedMaterial = material;
            drawn.shadowCastingMode = ShadowCastingMode.Off;
            drawn.receiveShadows = false;
            hull.SetActive(false);
            hulls.Add(hull);
        }
        return hulls;
    }

    public static void Show(List<GameObject> hulls, bool shown)
    {
        if (hulls == null)
            return;
        foreach (GameObject hull in hulls)
        {
            if (hull != null && hull.activeSelf != shown)
                hull.SetActive(shown);
        }
    }

    private static float Grow(float size, float width) => size > 0.0001f ? 1f + 2f * width / size : 1f;
}
