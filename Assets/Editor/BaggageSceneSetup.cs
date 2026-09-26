using System.Collections.Generic;
using System.Reflection;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

// One-shot editor tool (Tools > Set Up Baggage Test Compartment) that creates the
// BaggageItemData/BusCompartmentData test assets from the Medium/Large bag models under
// Assets/Models/bags, drops an open-air BaggageCompartment grid next to the bus, and spawns
// one coded BaggagePickup per ticket slot for each of the 3 passengers (see
// PlayerSceneSetup.SetupNpcFollowers, which generates the tickets and calls back into
// SpawnPassengerBags here) so every physical bag in the baggage area matches a real
// passenger's ticket instead of being an arbitrary test scatter.
public static class BaggageSceneSetup
{
    private const BindingFlags PrivateInstance = BindingFlags.NonPublic | BindingFlags.Instance;
    private const string DataFolder = "Assets/Data/Baggage";
    private const string ScenePath = "Assets/Scenes/SampleScene.unity";

    // Baggage area position - shared with PlayerSceneSetup so it can lay out passenger bags
    // in the same spot without needing to find the BaggageCompartment GameObject at runtime.
    public static readonly Vector3 CompartmentPosition = new Vector3(12f, 0f, 0f);

    [MenuItem("Tools/Set Up Baggage Test Compartment")]
    public static void SetupBaggageTestCompartment()
    {
        Scene scene = EditorSceneManager.GetActiveScene();
        if (scene.path != ScenePath)
            scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);

        SetupBaggageCompartmentAndData();

        EditorSceneManager.MarkSceneDirty(scene);
        bool saved = EditorSceneManager.SaveScene(scene, ScenePath);
        AssetDatabase.SaveAssets();

        if (!saved)
            Debug.LogError("Scene save failed.");

        Debug.Log("Baggage test compartment setup complete.");
    }

    // Callable from PlayerSceneSetup so a single "Set Up Multiplayer Foundation" run builds
    // the compartment/data assets too, without requiring the two menu commands to be run in
    // a specific order by hand. Returns the 3 size tiers so SetupNpcFollowers can build
    // matching tickets from them.
    public static (BaggageItemData small, BaggageItemData cabin, BaggageItemData large) SetupBaggageCompartmentAndData()
    {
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
        compartmentObj.transform.position = CompartmentPosition;

        BaggageCompartment compartment = compartmentObj.AddComponent<BaggageCompartment>();
        typeof(BaggageCompartment).GetField("compartmentData", PrivateInstance)?.SetValue(compartment, compartmentData);

        return (smallBag, cabinBag, largeBag);
    }

    // One coded BaggagePickup per (passengerIndex, slotIndex, size, colorIndex, code) tuple,
    // laid out in a grid in front of the compartment - called by
    // PlayerSceneSetup.SetupNpcFollowers once it has generated each passenger's ticket, so
    // the code baked into each physical bag always matches a real ticket slot.
    public static void SpawnPassengerBags(IReadOnlyList<(BaggageItemData size, byte colorIndex, short code)> bags)
    {
        DestroyIfExists("BaggagePickups");
        GameObject root = new GameObject("BaggagePickups");

        const int perRow = 3;
        const float spacing = 1f;
        const float rowSpacing = 1f;

        for (int i = 0; i < bags.Count; i++)
        {
            int row = i / perRow;
            int col = i % perRow;
            float x = (col - (perRow - 1) / 2f) * spacing;
            float z = 2f + row * rowSpacing;
            Vector3 position = CompartmentPosition + new Vector3(x, 0.3f, z);
            SpawnBagPickup(root.transform, bags[i].size, bags[i].colorIndex, bags[i].code, position);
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
    private static void SpawnBagPickup(Transform parent, BaggageItemData data, byte colorIndex, short deliveryCode, Vector3 position)
    {
        if (data.colorVariants == null || colorIndex >= data.colorVariants.Length || data.colorVariants[colorIndex].prefab == null)
        {
            Debug.LogWarning($"Skipping pickup spawn for {data.itemName} - no prefab for color index {colorIndex}.");
            return;
        }

        GameObject model = data.colorVariants[colorIndex].prefab;
        GameObject modelInstance = (GameObject)PrefabUtility.InstantiatePrefab(model);
        Vector3 localCenter = CalculateLocalBoundsCenter(modelInstance);
        Vector3 localSize = CalculateLocalSize(modelInstance);

        GameObject wrapper = new GameObject($"Pickup_{data.itemName}_{deliveryCode}");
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
        typeof(Interactable).GetField("prompt", PrivateInstance)?.SetValue(pickup, $"Press E to pick up (Kod: {deliveryCode})");

        BaggagePickup baggagePickup = wrapper.AddComponent<BaggagePickup>();
        baggagePickup.SetData(data);
        baggagePickup.SetDeliveryCode(deliveryCode);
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

        var variants = new BaggageColorVariant[modelPaths.Length];
        for (int i = 0; i < modelPaths.Length; i++)
        {
            GameObject model = AssetDatabase.LoadAssetAtPath<GameObject>(modelPaths[i]);
            if (model == null)
                Debug.LogWarning($"Bag model not found at {modelPaths[i]} - leaving that variant slot empty.");

            variants[i] = new BaggageColorVariant
            {
                colorName = ColorNameFromModelPath(modelPaths[i]),
                prefab = model,
            };
        }
        data.colorVariants = variants;

        EditorUtility.SetDirty(data);
        return data;
    }

    // Model filenames follow Bag_<Size><Color>.glb (e.g. Bag_SmallBlue.glb) - checking
    // which known color name the filename ends with is more robust than assuming a fixed
    // array position always means the same color across every size's file list.
    private static readonly string[] KnownBagColors = { "Blue", "Green", "Red" };

    private static string ColorNameFromModelPath(string modelPath)
    {
        string fileName = System.IO.Path.GetFileNameWithoutExtension(modelPath);
        foreach (string color in KnownBagColors)
        {
            if (fileName.EndsWith(color, System.StringComparison.OrdinalIgnoreCase))
                return color;
        }

        Debug.LogWarning($"Could not determine bag color from '{modelPath}' - defaulting to 'Unknown'.");
        return "Unknown";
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
