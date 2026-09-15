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

    private void Init(Color color)
    {
        mesh = new Mesh { name = "WireMesh" };
        meshFilter = gameObject.AddComponent<MeshFilter>();
        meshFilter.sharedMesh = mesh;

        meshRenderer = gameObject.AddComponent<MeshRenderer>();
        meshRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        meshRenderer.receiveShadows = false;

        Material material = new Material(Shader.Find("Sprites/Default"));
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
        meshRenderer.sharedMaterial.color = color;
    }

    public void SetVisible(bool visible)
    {
        meshRenderer.enabled = visible;
    }
}
