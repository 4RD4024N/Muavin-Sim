using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Muavin > Rotaları Ayrı Yüklenir Yap (and the scene builder after SetupRoutes): each route root
// in the scene's RouteSet saved as a prefab under Assets/Resources/Routes and taken out of the
// scene, the RouteSet left knowing it by its resource path - so only the active route is ever in
// memory (RouteSet.Load / Unload), not every route switched off.
internal static class RouteResources
{
    private const string Folder = "Assets/Resources/Routes";
    private const System.Reflection.BindingFlags PrivateInstance =
        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;

    [MenuItem("Muavin/Rotaları Ayrı Yüklenir Yap")]
    private static void FromMenu()
    {
        RouteSet set = Object.FindAnyObjectByType<RouteSet>(FindObjectsInactive.Include);
        if (set == null)
        {
            Debug.LogError("[Routes] Sahnede RouteSet yok.");
            return;
        }
        Convert(set);
        EditorSceneManager.MarkSceneDirty(set.gameObject.scene);
        EditorSceneManager.SaveOpenScenes();
    }

    public static void Convert(RouteSet set)
    {
        if (!AssetDatabase.IsValidFolder("Assets/Resources"))
            AssetDatabase.CreateFolder("Assets", "Resources");
        if (!AssetDatabase.IsValidFolder(Folder))
            AssetDatabase.CreateFolder("Assets/Resources", "Routes");
        var field = typeof(RouteSet).GetField("routes", PrivateInstance);
        var entries = (RouteSet.Entry[])field.GetValue(set);
        for (int i = 0; i < entries.Length; i++)
        {
            GameObject root = entries[i].root;
            if (root == null)
                continue;
            root.SetActive(true); // saved as it should come in: switched on
            root.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            string path = $"{Folder}/{root.name}.prefab";
            GameObject prefab = PrefabUtility.SaveAsPrefabAsset(root, path, out bool saved);
            if (!saved || prefab == null)
            {
                Debug.LogError($"[Routes] {root.name} prefab olarak kaydedilemedi - sahnede bırakıldı.");
                root.SetActive(i == 0);
                continue;
            }
            entries[i].resource = $"Routes/{root.name}";
            entries[i].root = null;
            Object.DestroyImmediate(root);
            Debug.Log($"[Routes] {prefab.name} -> Resources/{entries[i].resource}");
        }
        field.SetValue(set, entries);
        EditorUtility.SetDirty(set);
        AssetDatabase.SaveAssets();
    }
}
