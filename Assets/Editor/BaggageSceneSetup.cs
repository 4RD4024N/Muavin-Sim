using System.Reflection;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

// One-shot editor tool (Tools > Set Up Baggage Test Compartment) that creates the
// BaggageItemData/BusCompartmentData test assets from the Medium/Large bag models under
// Assets/Models/bags, drops an open-air BaggageCompartment grid next to the bus, and scatters
// pickable bag instances in front of it so E-to-pickup / left-click-to-place can be tested
// without real NPC boarding logic yet.
public static class BaggageSceneSetup
{
    private const BindingFlags PrivateInstance = BindingFlags.NonPublic | BindingFlags.Instance;
    private const string DataFolder = "Assets/Data/Baggage";
    private const string ScenePath = "Assets/Scenes/SampleScene.unity";

    [MenuItem("Tools/Set Up Baggage Test Compartment")]
    public static void SetupBaggageTestCompartment()
    {
        Scene scene = EditorSceneManager.GetActiveScene();
        if (scene.path != ScenePath)
            scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);

        BaggageItemData cabinBag = CreateItemData(
            "BaggageItem_CabinBag",
            "Kabin Valizi",
            new Vector3Int(4, 3, 2),
            "Assets/Models/bags/Medium/Bag_CabinBlue.glb",
            "Assets/Models/bags/Medium/Bag_CabinGreen.glb",
            "Assets/Models/bags/Medium/Bag_CabinRed.glb");

        BaggageItemData largeBag = CreateItemData(
            "BaggageItem_LargeBag",
            "Büyük Valiz",
            new Vector3Int(5, 4, 2),
            "Assets/Models/bags/Large/Bag_LargeBlue.glb",
            "Assets/Models/bags/Large/Bag_LargeGreen.glb",
            "Assets/Models/bags/Large/Bag_LargeRed.glb");

        BusCompartmentData compartmentData = CreateCompartmentData(
            "BusCompartment_Test",
            "Test Otobüsü",
            new Vector3Int(8, 4, 3),
            0.14f);

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        GameObject existing = GameObject.Find("BaggageCompartment");
        if (existing != null)
            Object.DestroyImmediate(existing);

        GameObject compartmentObj = new GameObject("BaggageCompartment");
        // Off to the side of the bus (bus at z=-14, ~12m long/3m wide) and clear of spawn
        // points (+-6, 1, 0) / (0, 1, +-6) and the interactable props near the origin, so
        // it's an open-air test rig rather than sitting inside the bus model.
        compartmentObj.transform.position = new Vector3(12f, 0f, 0f);

        BaggageCompartment compartment = compartmentObj.AddComponent<BaggageCompartment>();
        typeof(BaggageCompartment).GetField("compartmentData", PrivateInstance)?.SetValue(compartment, compartmentData);

        SetupPickableBags(cabinBag, largeBag, compartmentObj.transform.position);

        EditorSceneManager.MarkSceneDirty(scene);
        bool saved = EditorSceneManager.SaveScene(scene, ScenePath);
        AssetDatabase.SaveAssets();

        if (!saved)
            Debug.LogError("Scene save failed.");

        Debug.Log("Baggage test compartment setup complete.");
    }

    // Scattered a few meters in front of the grid (toward the spawn area) so the player can
    // walk up, look at one, press E to pick it up, then look at the grid and left-click to
    // place it - same PickupInteractable flow as the crate/ball test props.
    private static void SetupPickableBags(BaggageItemData cabinBag, BaggageItemData largeBag, Vector3 compartmentPosition)
    {
        DestroyIfExists("BaggagePickups");
        GameObject root = new GameObject("BaggagePickups");

        SpawnBagPickup(root.transform, cabinBag, compartmentPosition + new Vector3(-2f, 0.3f, 3f));
        SpawnBagPickup(root.transform, cabinBag, compartmentPosition + new Vector3(-1f, 0.3f, 3f));
        SpawnBagPickup(root.transform, largeBag, compartmentPosition + new Vector3(0f, 0.3f, 3f));
        SpawnBagPickup(root.transform, largeBag, compartmentPosition + new Vector3(1.2f, 0.3f, 3f));
    }

    private static void SpawnBagPickup(Transform parent, BaggageItemData data, Vector3 position)
    {
        if (data.prefabVariants == null || data.prefabVariants.Length == 0 || data.prefabVariants[0] == null)
        {
            Debug.LogWarning($"Skipping pickup spawn for {data.itemName} - no prefab variant available.");
            return;
        }

        GameObject model = data.prefabVariants[Random.Range(0, data.prefabVariants.Length)];
        GameObject instance = (GameObject)PrefabUtility.InstantiatePrefab(model, parent);
        instance.name = $"Pickup_{data.itemName}";
        instance.transform.position = position;

        Bounds bounds = CalculateLocalBounds(instance);
        BoxCollider collider = instance.AddComponent<BoxCollider>();
        collider.center = bounds.center;
        collider.size = bounds.size;

        NetworkObject networkObject = instance.AddComponent<NetworkObject>();
        networkObject.AutoObjectParentSync = false;

        NetworkTransform networkTransform = instance.AddComponent<NetworkTransform>();
        networkTransform.AuthorityMode = NetworkTransform.AuthorityModes.Owner;

        Rigidbody body = instance.AddComponent<Rigidbody>();
        body.mass = Mathf.Max(1f, data.weight);

        PickupInteractable pickup = instance.AddComponent<PickupInteractable>();
        typeof(Interactable).GetField("prompt", PrivateInstance)?.SetValue(pickup, "Press E to pick up");

        BaggagePickup baggagePickup = instance.AddComponent<BaggagePickup>();
        baggagePickup.SetData(data);
    }

    // Imported glTF roots have no collider of their own (same situation the bus model
    // setup already works around), so a single box from the combined renderer bounds in
    // local space is enough for pickup raycasts and holding physics.
    private static Bounds CalculateLocalBounds(GameObject instance)
    {
        Renderer[] renderers = instance.GetComponentsInChildren<Renderer>();
        if (renderers.Length == 0)
            return new Bounds(Vector3.zero, Vector3.one * 0.3f);

        Bounds worldBounds = renderers[0].bounds;
        for (int i = 1; i < renderers.Length; i++)
            worldBounds.Encapsulate(renderers[i].bounds);

        Vector3 localCenter = instance.transform.InverseTransformPoint(worldBounds.center);
        Vector3 localSize = new Vector3(
            worldBounds.size.x / Mathf.Max(0.0001f, instance.transform.lossyScale.x),
            worldBounds.size.y / Mathf.Max(0.0001f, instance.transform.lossyScale.y),
            worldBounds.size.z / Mathf.Max(0.0001f, instance.transform.lossyScale.z));

        return new Bounds(localCenter, localSize);
    }

    private static void DestroyIfExists(string name)
    {
        GameObject existing = GameObject.Find(name);
        if (existing != null)
            Object.DestroyImmediate(existing);
    }

    private static BaggageItemData CreateItemData(string assetName, string displayName, Vector3Int gridSize, params string[] modelPaths)
    {
        string assetPath = $"{DataFolder}/{assetName}.asset";
        BaggageItemData data = AssetDatabase.LoadAssetAtPath<BaggageItemData>(assetPath);
        if (data == null)
        {
            data = ScriptableObject.CreateInstance<BaggageItemData>();
            AssetDatabase.CreateAsset(data, assetPath);
        }

        data.itemName = displayName;
        data.gridSize = gridSize;
        data.overflowMargin = 0.05f;
        data.weight = 0f;

        var variants = new GameObject[modelPaths.Length];
        for (int i = 0; i < modelPaths.Length; i++)
        {
            GameObject model = AssetDatabase.LoadAssetAtPath<GameObject>(modelPaths[i]);
            if (model == null)
                Debug.LogWarning($"Bag model not found at {modelPaths[i]} - leaving that variant slot empty.");
            variants[i] = model;
        }
        data.prefabVariants = variants;

        EditorUtility.SetDirty(data);
        return data;
    }

    private static BusCompartmentData CreateCompartmentData(string assetName, string busModelName, Vector3Int gridSize, float cellWorldSize)
    {
        string assetPath = $"{DataFolder}/{assetName}.asset";
        BusCompartmentData data = AssetDatabase.LoadAssetAtPath<BusCompartmentData>(assetPath);
        if (data == null)
        {
            data = ScriptableObject.CreateInstance<BusCompartmentData>();
            AssetDatabase.CreateAsset(data, assetPath);
        }

        data.busModelName = busModelName;
        data.gridSize = gridSize;
        data.cellWorldSize = cellWorldSize;

        EditorUtility.SetDirty(data);
        return data;
    }
}
