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

        BaggageItemData smallBag = CreateItemData(
            "BaggageItem_SmallBag",
            "Sırt Çantası",
            new Vector3Int(3, 2, 1),
            "Assets/Models/bags/Small/Bag_SmallBlue.glb",
            "Assets/Models/bags/Small/Bag_SmallGreen.glb",
            "Assets/Models/bags/Small/Bag_SmallRed.glb");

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

        // Doubled from the first pass (8x4x3) - the old grid filled up almost immediately
        // with only 4 test bags, which made it hard to see stacking/support behavior with
        // more items in play.
        BusCompartmentData compartmentData = CreateCompartmentData(
            "BusCompartment_Test",
            "Test Otobüsü",
            new Vector3Int(12, 8, 4),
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

        SetupPickableBags(smallBag, cabinBag, largeBag, compartmentObj.transform.position);

        EditorSceneManager.MarkSceneDirty(scene);
        bool saved = EditorSceneManager.SaveScene(scene, ScenePath);
        AssetDatabase.SaveAssets();

        if (!saved)
            Debug.LogError("Scene save failed.");

        Debug.Log("Baggage test compartment setup complete.");
    }

    // Laid out in rows a few meters in front of the grid (toward the spawn area) so the
    // player can walk up, look at one, press E to pick it up, then look at the grid and
    // left-click to place it - same PickupInteractable flow as the crate/ball test props.
    // Three of each size (9 total, up from 4) gives enough bags in play to actually see
    // stacking/support behavior fill up a chunk of the bigger test grid.
    private static void SetupPickableBags(BaggageItemData smallBag, BaggageItemData cabinBag, BaggageItemData largeBag, Vector3 compartmentPosition)
    {
        DestroyIfExists("BaggagePickups");
        GameObject root = new GameObject("BaggagePickups");

        BaggageItemData[] rows = { smallBag, cabinBag, largeBag };
        float[] rowZ = { 2f, 3f, 4f };
        const int perRow = 3;
        const float spacing = 1f;

        for (int row = 0; row < rows.Length; row++)
        {
            for (int i = 0; i < perRow; i++)
            {
                float x = (i - (perRow - 1) / 2f) * spacing;
                Vector3 position = compartmentPosition + new Vector3(x, 0.3f, rowZ[row]);
                SpawnBagPickup(root.transform, rows[row], position);
            }
        }
    }

    // Some of the bag glTF exports have their root node's pivot placed far from the
    // actual mesh (observed ~20 units away on the Z axis) - a Blender export quirk. If the
    // model were parented straight into holdPoint/the grid at localPosition zero, the pivot
    // would sit there but the visible mesh would render tens of meters away. Wrapping the
    // model in an empty root and offsetting the model by -boundsCenter makes the *wrapper's*
    // origin match the mesh's visual center, so everything downstream (holding, colliders,
    // grid placement) can treat the wrapper's transform as if it were a normal, well-behaved
    // pivot at the object's middle.
    private static void SpawnBagPickup(Transform parent, BaggageItemData data, Vector3 position)
    {
        if (data.prefabVariants == null || data.prefabVariants.Length == 0 || data.prefabVariants[0] == null)
        {
            Debug.LogWarning($"Skipping pickup spawn for {data.itemName} - no prefab variant available.");
            return;
        }

        GameObject model = data.prefabVariants[Random.Range(0, data.prefabVariants.Length)];
        GameObject modelInstance = (GameObject)PrefabUtility.InstantiatePrefab(model);
        Vector3 localCenter = CalculateLocalBoundsCenter(modelInstance);
        Vector3 localSize = CalculateLocalSize(modelInstance);

        GameObject wrapper = new GameObject($"Pickup_{data.itemName}");
        wrapper.transform.SetParent(parent, false);
        wrapper.transform.position = position;

        modelInstance.transform.SetParent(wrapper.transform, false);
        modelInstance.transform.localPosition = -localCenter;

        BoxCollider collider = wrapper.AddComponent<BoxCollider>();
        collider.center = Vector3.zero;
        collider.size = localSize;

        NetworkObject networkObject = wrapper.AddComponent<NetworkObject>();
        networkObject.AutoObjectParentSync = false;

        NetworkTransform networkTransform = wrapper.AddComponent<NetworkTransform>();
        networkTransform.AuthorityMode = NetworkTransform.AuthorityModes.Owner;

        Rigidbody body = wrapper.AddComponent<Rigidbody>();
        body.mass = Mathf.Max(1f, data.weight);

        PickupInteractable pickup = wrapper.AddComponent<PickupInteractable>();
        typeof(Interactable).GetField("prompt", PrivateInstance)?.SetValue(pickup, "Press E to pick up");

        BaggagePickup baggagePickup = wrapper.AddComponent<BaggagePickup>();
        baggagePickup.SetData(data);
    }

    // Imported glTF roots have no collider of their own (same situation the bus model
    // setup already works around), so a single box from the combined renderer bounds is
    // enough for pickup raycasts and holding physics.
    private static Vector3 CalculateLocalBoundsCenter(GameObject instance)
    {
        Bounds? worldBounds = CombinedWorldBounds(instance);
        return worldBounds.HasValue
            ? instance.transform.InverseTransformPoint(worldBounds.Value.center)
            : Vector3.zero;
    }

    private static Vector3 CalculateLocalSize(GameObject instance)
    {
        Bounds? worldBounds = CombinedWorldBounds(instance);
        if (!worldBounds.HasValue)
            return Vector3.one * 0.3f;

        Vector3 lossyScale = instance.transform.lossyScale;
        Vector3 size = worldBounds.Value.size;
        return new Vector3(
            size.x / Mathf.Max(0.0001f, lossyScale.x),
            size.y / Mathf.Max(0.0001f, lossyScale.y),
            size.z / Mathf.Max(0.0001f, lossyScale.z));
    }

    private static Bounds? CombinedWorldBounds(GameObject instance)
    {
        Renderer[] renderers = instance.GetComponentsInChildren<Renderer>();
        if (renderers.Length == 0)
            return null;

        Bounds worldBounds = renderers[0].bounds;
        for (int i = 1; i < renderers.Length; i++)
            worldBounds.Encapsulate(renderers[i].bounds);

        return worldBounds;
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
