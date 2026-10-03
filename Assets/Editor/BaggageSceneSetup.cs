using System.Collections.Generic;
using System.Reflection;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

// Baggage for the scene build (PlayerSceneSetup): the BaggageItemData assets for the three bag
// sizes, the BusCompartmentData of each luggage bay, and the pool of bags - five of every
// size and color, parked out of the way. TripManager hands pool bags to passengers at run
// time (with their delivery codes), so nothing here is tied to a particular trip.
public static class BaggageSceneSetup
{
    private const BindingFlags PrivateInstance = BindingFlags.NonPublic | BindingFlags.Instance;
    private const string DataFolder = "Assets/Data/Baggage";
    private const string ScenePath = "Assets/Scenes/SampleScene.unity";

    // Where the pool waits before the first trip hands bags out (on the ground, far from play;
    // BaggagePickup parks them out of sight once the network starts).
    private static readonly Vector3 PoolPosition = new Vector3(-100f, 0.3f, -100f);
    private const int BagsPerSizeAndColor = 7; // 63 bags: enough for a full coach (~1.35 each)

    // The three size tiers, created or refreshed from the bag models.
    public static (BaggageItemData small, BaggageItemData cabin, BaggageItemData large) SetupBaggageData()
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

        AssetDatabase.SaveAssets();

        // The old open-air test compartment, if a scene built before still has it.
        DestroyIfExists("BaggageCompartment");

        return (smallBag, cabinBag, largeBag);
    }

    // The bag pool: every size in every color, BagsPerSizeAndColor of each.
    public static void SpawnBagPool(BaggageItemData small, BaggageItemData cabin, BaggageItemData large)
    {
        DestroyIfExists("BaggagePickups");
        DestroyIfExists("BaggagePool");
        GameObject root = new GameObject("BaggagePool");

        var tiers = new (BaggageItemData data, BaggageSizeCategory size)[]
        {
            (small, BaggageSizeCategory.Small), (cabin, BaggageSizeCategory.Medium), (large, BaggageSizeCategory.Large),
        };
        int index = 0;
        foreach (var tier in tiers)
        {
            int colors = tier.data.colorVariants != null ? tier.data.colorVariants.Length : 0;
            for (byte color = 0; color < colors; color++)
            {
                for (int n = 0; n < BagsPerSizeAndColor; n++)
                {
                    Vector3 position = PoolPosition + new Vector3(index % 10, 0f, index / 10) * 1.2f;
                    SpawnBagPickup(root.transform, tier.data, tier.size, color, index, position);
                    index++;
                }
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
    private static void SpawnBagPickup(Transform parent, BaggageItemData data, BaggageSizeCategory size, byte colorIndex, int poolIndex, Vector3 position)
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

        GameObject wrapper = new GameObject($"Bag_{poolIndex}_{data.itemName}_{data.colorVariants[colorIndex].colorName}");
        wrapper.transform.SetParent(parent, false);
        wrapper.transform.position = position;

        modelInstance.transform.SetParent(wrapper.transform, false);
        modelInstance.transform.localPosition = -localCenter;
        ApplyBagMaterials(modelInstance);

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
        typeof(Interactable).GetField("prompt", PrivateInstance)?.SetValue(pickup, "E - Bagajı al");

        BaggagePickup baggagePickup = wrapper.AddComponent<BaggagePickup>();
        baggagePickup.SetData(data, size, colorIndex, poolIndex);
    }

    // The bag models' materials as project-owned URP Lit copies (Assets/Materials/Bags, made
    // once - later edits kept), like the bus's. Their handles came without any material (the
    // glTF primitive has none; glTFast's default stood in and drew pink); they get Bag_Handle,
    // a dark rubbery grey.
    private const string BagMaterialFolder = "Assets/Materials/Bags";

    private static void ApplyBagMaterials(GameObject model)
    {
        foreach (Renderer renderer in model.GetComponentsInChildren<Renderer>(true))
        {
            Material[] materials = renderer.sharedMaterials;
            if (materials.Length == 0)
                materials = new Material[1];
            for (int i = 0; i < materials.Length; i++)
                materials[i] = BagMaterial(materials[i]);
            renderer.sharedMaterials = materials;
        }
    }

    private static Material BagMaterial(Material source)
    {
        // No material in the model: glTFast's stand-in default (pink in URP) - the handle.
        if (source != null && source.name.StartsWith("glTF-Default"))
            source = null;
        string name = source != null ? source.name : "Bag_Handle";
        foreach (char bad in System.IO.Path.GetInvalidFileNameChars())
            name = name.Replace(bad, '_');
        string path = $"{BagMaterialFolder}/{name}.mat";
        Material existing = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (existing != null)
            return existing;
        if (!AssetDatabase.IsValidFolder(BagMaterialFolder))
            AssetDatabase.CreateFolder("Assets/Materials", "Bags");

        Color color = new Color(0.1f, 0.1f, 0.11f); // the handle
        float metallic = 0f, smoothness = 0.35f;
        if (source != null)
        {
            if (source.HasProperty("baseColorFactor"))
                color = source.GetColor("baseColorFactor");
            else if (source.HasProperty("_BaseColor"))
                color = source.GetColor("_BaseColor");
            if (source.HasProperty("metallicFactor"))
                metallic = source.GetFloat("metallicFactor");
            if (source.HasProperty("roughnessFactor"))
                smoothness = 1f - source.GetFloat("roughnessFactor");
        }
        Material material = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = name };
        material.SetColor("_BaseColor", color);
        material.SetFloat("_Metallic", metallic);
        material.SetFloat("_Smoothness", smoothness);
        material.SetFloat("_Cull", (float)UnityEngine.Rendering.CullMode.Off); // the models are double-sided
        AssetDatabase.CreateAsset(material, path);
        return material;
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

    public static BusCompartmentData CreateCompartmentData(string assetName, string busModelName, Vector3Int gridSize, float cellWorldSize)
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
