using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

// Keeps the run-time model lists pointing at their models: Resources/DashModels at the dash panel
// models (DashPanel), Resources/ClusterModels at each bus body's instrument cluster
// (InstrumentCluster). Made the first time the editor loads the scripts; a model dropped into
// Assets/Models/busses/dashboard or .../clusters later is picked up on the next script reload.
[InitializeOnLoad]
internal static class DashModelsSetup
{
    private const string AssetPath = "Assets/Resources/DashModels.asset";
    private const string Folder = "Assets/Models/busses/dashboard/";
    private const string ClusterAssetPath = "Assets/Resources/ClusterModels.asset";
    private static readonly string[] ClusterFolders = { "Assets/Models/busses/clusters", "Assets/Models/cars/clusters" };

    static DashModelsSetup()
    {
        EditorApplication.delayCall += Ensure;
    }

    [MenuItem("Muavin/Dash Panel ve Gösterge Modellerini Bağla")]
    private static void Ensure()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
            return;
        EnsurePanels();
        EnsureClusters();
    }

    private static void EnsurePanels()
    {
        DashModels models = AssetDatabase.LoadAssetAtPath<DashModels>(AssetPath);
        bool changed = false;
        if (models == null)
        {
            models = ScriptableObject.CreateInstance<DashModels>();
            AssetDatabase.CreateAsset(models, AssetPath);
            changed = true;
        }
        changed |= Assign(ref models.rightPanel, "DashPanel_Right.glb");
        changed |= Assign(ref models.leftPanel, "DashPanel_Left.glb");
        changed |= Assign(ref models.centerPanel, "DashPanel_Center.glb");
        changed |= Assign(ref models.drivePanel, "DashPanel_Drive.glb");
        changed |= Assign(ref models.drivePanelOld, "DashPanel_Drive_Old.glb");
        changed |= Assign(ref models.extraPanel, "DashPanel_Extra.glb");
        changed |= Assign(ref models.cruiseStalk, "CruiseStalk.glb");
        changed |= Assign(ref models.indicatorStalk, "IndicatorStalk.glb");
        changed |= Assign(ref models.paHandset, "PaHandset.glb");
        changed |= Assign(ref models.sunVisor, "SunVisor.glb");
        changed |= Assign(ref models.gearSelector, "GearSelector.glb");
        if (!changed)
            return;
        EditorUtility.SetDirty(models);
        AssetDatabase.SaveAssets();
        Debug.Log("[DashModels] Panel modelleri bağlandı: " +
                  $"sağ {(models.rightPanel != null ? "var" : "yok")}, klima+radyo {(models.centerPanel != null ? "var" : "yok")}, sol {(models.leftPanel != null ? "var" : "yok")}, sürüş {(models.drivePanel != null ? "var" : "yok")}.");
    }

    // Every Cluster_<body>.glb and Console_<body>.glb in the clusters folders, by its body's name.
    private static void EnsureClusters()
    {
        var folders = System.Array.FindAll(ClusterFolders, AssetDatabase.IsValidFolder);
        if (folders.Length == 0)
            return;
        var byBody = new SortedDictionary<string, ClusterModels.Entry>(System.StringComparer.Ordinal);
        foreach (string guid in AssetDatabase.FindAssets("t:GameObject", folders))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            string file = Path.GetFileNameWithoutExtension(path);
            bool cluster = file.StartsWith("Cluster_"), console = file.StartsWith("Console_");
            if (!(cluster || console) || !path.EndsWith(".glb"))
                continue;
            string body = file.Substring(file.IndexOf('_') + 1);
            byBody.TryGetValue(body, out ClusterModels.Entry entry);
            entry.body = body;
            if (cluster)
                entry.cluster = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            else
                entry.console = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            byBody[body] = entry;
        }
        var entries = new List<ClusterModels.Entry>(byBody.Values);

        ClusterModels models = AssetDatabase.LoadAssetAtPath<ClusterModels>(ClusterAssetPath);
        bool created = models == null;
        if (created)
        {
            models = ScriptableObject.CreateInstance<ClusterModels>();
            AssetDatabase.CreateAsset(models, ClusterAssetPath);
        }
        bool same = !created && models.entries.Length == entries.Count;
        for (int i = 0; same && i < entries.Count; i++)
            same = models.entries[i].body == entries[i].body && models.entries[i].cluster == entries[i].cluster && models.entries[i].console == entries[i].console;
        if (same)
            return;
        models.entries = entries.ToArray();
        EditorUtility.SetDirty(models);
        AssetDatabase.SaveAssets();
        Debug.Log($"[ClusterModels] {entries.Count} gösterge modeli bağlandı: {string.Join(", ", entries.ConvertAll(e => e.body))}.");
    }

    private static bool Assign(ref GameObject field, string file)
    {
        if (field != null)
            return false;
        GameObject model = AssetDatabase.LoadAssetAtPath<GameObject>(Folder + file);
        if (model == null)
            return false;
        field = model;
        return true;
    }
}
