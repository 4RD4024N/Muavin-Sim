using System.Collections.Generic;
using UnityEngine;

// LineRenderer only draws one continuous polyline, which would connect unrelated grid
// edges together with stray diagonals. A Mesh with MeshTopology.Lines draws each pair of
// vertices as an independent segment, which is what a disjoint wireframe grid needs.
public class WireMeshRenderer : MonoBehaviour
{
    private Mesh mesh;
    private MeshFilter meshFilter;
    private MeshRenderer meshRenderer;

    public static WireMeshRenderer Create(Transform parent, string name, Color color)
    {
        GameObject obj = new GameObject(name);
        obj.transform.SetParent(parent, false);

        WireMeshRenderer wire = obj.AddComponent<WireMeshRenderer>();
        wire.Init(color);
        return wire;
    }

    // This project renders with URP, where the built-in "Sprites/Default" shader (used by
    // LineRenderer-style effects in the default pipeline) doesn't render correctly - it
    // needs "Universal Render Pipeline/Unlit" and its _BaseColor property instead.
    private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");

    private void Init(Color color)
    {
        mesh = new Mesh { name = "WireMesh" };
        meshFilter = gameObject.AddComponent<MeshFilter>();
        meshFilter.sharedMesh = mesh;

        meshRenderer = gameObject.AddComponent<MeshRenderer>();
        meshRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        meshRenderer.receiveShadows = false;

        Shader shader = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color") ?? Shader.Find("Sprites/Default");
        Material material = new Material(shader);
        if (material.HasProperty(BaseColorId))
            material.SetColor(BaseColorId, color);
        else
            material.color = color;

        meshRenderer.sharedMaterial = material;
    }

    public void SetSegments(List<Vector3> points)
    {
        mesh.Clear();
        mesh.SetVertices(points);

        var indices = new int[points.Count];
        for (int i = 0; i < indices.Length; i++)
            indices[i] = i;

        mesh.SetIndices(indices, MeshTopology.Lines, 0);
        mesh.RecalculateBounds();
    }

    public void SetColor(Color color)
    {
        Material material = meshRenderer.sharedMaterial;
        if (material.HasProperty(BaseColorId))
            material.SetColor(BaseColorId, color);
        else
            material.color = color;
    }

    public void SetVisible(bool visible)
    {
        meshRenderer.enabled = visible;
    }
}
