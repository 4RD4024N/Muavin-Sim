using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

// The passenger seats' meshes (bodies, head covers, armrests, nets - ~140 renderers a bus) put
// together into one renderer, a submesh per material ("SeatsMerged", saved under Generated):
// the bus moves every frame, and every one of its renderers had its bounds and its place in the
// GPU resident drawer worked out again each time. The seats' own objects stay (their places, the
// passengers' seat points, colliders) without their renderers. The driver's and the conductor's
// seats aren't touched. Done by the scene builder to each bus prefab and the scene's bus, or by
// Muavin > Otobüs Koltuklarını Birleştir to what's there now. BusLook / BusModsVisual colour by
// material on whatever renderer carries it, the merged one too.
internal static class BusSeatMerge
{
    private static readonly string[] Prefixes = { "SeatMesh_Single", "SeatMesh_Double", "SeatMesh_RearBench", "SeatCover_", "Seat_Armrest", "Seat_Net" };
    private const string MergedName = "SeatsMerged";
    private const string Folder = "Assets/Models/busses/Generated";

    [MenuItem("Muavin/Otobüs Koltuklarını Birleştir")]
    private static void FromMenu()
    {
        foreach (string guid in AssetDatabase.FindAssets("t:Prefab", new[] { "Assets/Prefabs/Buses" }))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            GameObject contents = PrefabUtility.LoadPrefabContents(path);
            if (contents.GetComponent<BusInterior>() != null)
            {
                Merge(contents, System.IO.Path.GetFileNameWithoutExtension(path) == "Bus_Big" ? "Bus_BigPrefab" : System.IO.Path.GetFileNameWithoutExtension(path));
                PrefabUtility.SaveAsPrefabAsset(contents, path);
            }
            PrefabUtility.UnloadPrefabContents(contents);
        }
        GameObject sceneBus = GameObject.Find("Bus");
        if (sceneBus != null && sceneBus.GetComponent<BusInterior>() != null)
        {
            Merge(sceneBus, "Bus_Big");
            EditorSceneManager.MarkSceneDirty(sceneBus.scene);
            EditorSceneManager.SaveOpenScenes();
        }
        AssetDatabase.SaveAssets();
    }

    private static bool IsSeat(string name)
    {
        foreach (string prefix in Prefixes)
        {
            if (name.StartsWith(prefix))
                return true;
        }
        return false;
    }

    public static void Merge(GameObject bus, string id)
    {
        Transform root = bus.transform;
        Transform old = root.Find(MergedName);
        if (old != null)
            return; // already merged (its seats have no renderers left)

        var byMaterial = new Dictionary<Material, List<CombineInstance>>();
        var order = new List<Material>();
        var merged = new List<MeshRenderer>();
        ShadowCastingMode shadows = ShadowCastingMode.On;
        Matrix4x4 toBus = root.worldToLocalMatrix;
        foreach (MeshRenderer renderer in bus.GetComponentsInChildren<MeshRenderer>(true))
        {
            if (!IsSeat(renderer.gameObject.name) || !renderer.enabled || !renderer.gameObject.activeInHierarchy)
                continue;
            MeshFilter filter = renderer.GetComponent<MeshFilter>();
            if (filter == null || filter.sharedMesh == null)
                continue;
            Mesh mesh = filter.sharedMesh;
            Material[] materials = renderer.sharedMaterials;
            for (int sub = 0; sub < mesh.subMeshCount; sub++)
            {
                Material material = sub < materials.Length ? materials[sub] : null;
                if (material == null)
                    continue;
                if (!byMaterial.TryGetValue(material, out List<CombineInstance> list))
                {
                    list = new List<CombineInstance>();
                    byMaterial.Add(material, list);
                    order.Add(material);
                }
                list.Add(new CombineInstance { mesh = mesh, subMeshIndex = sub, transform = toBus * renderer.localToWorldMatrix });
            }
            shadows = renderer.shadowCastingMode;
            merged.Add(renderer);
        }
        if (merged.Count < 2)
            return;

        // One submesh per material: each material's pieces into one mesh, those side by side.
        var parts = new CombineInstance[order.Count];
        var temporary = new List<Mesh>();
        for (int i = 0; i < order.Count; i++)
        {
            var part = new Mesh { indexFormat = IndexFormat.UInt32 };
            part.CombineMeshes(byMaterial[order[i]].ToArray(), true, true);
            temporary.Add(part);
            parts[i] = new CombineInstance { mesh = part, transform = Matrix4x4.identity };
        }
        var combined = new Mesh { name = $"{id}_{MergedName}", indexFormat = IndexFormat.UInt32 };
        combined.CombineMeshes(parts, false, false);
        combined.RecalculateBounds();
        foreach (Mesh part in temporary)
            Object.DestroyImmediate(part);

        string path = $"{Folder}/{id}_{MergedName}.asset";
        Mesh existing = AssetDatabase.LoadAssetAtPath<Mesh>(path);
        if (existing != null)
        {
            EditorUtility.CopySerialized(combined, existing);
            Object.DestroyImmediate(combined);
            combined = existing;
        }
        else
            AssetDatabase.CreateAsset(combined, path);

        GameObject holder = new GameObject(MergedName);
        holder.transform.SetParent(root, false);
        holder.layer = merged[0].gameObject.layer;
        holder.AddComponent<MeshFilter>().sharedMesh = combined;
        MeshRenderer mergedRenderer = holder.AddComponent<MeshRenderer>();
        mergedRenderer.sharedMaterials = order.ToArray();
        mergedRenderer.shadowCastingMode = shadows;
        mergedRenderer.lightProbeUsage = LightProbeUsage.Off;

        foreach (MeshRenderer renderer in merged)
        {
            MeshFilter filter = renderer.GetComponent<MeshFilter>();
            Object.DestroyImmediate(renderer);
            if (filter != null)
                Object.DestroyImmediate(filter);
        }
        Debug.Log($"[Seats] {id}: {merged.Count} koltuk renderer'ı -> 1 ({order.Count} malzeme, {combined.vertexCount} köşe).");
    }
}
