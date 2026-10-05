using System.Collections.Generic;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Muavin > Arabaları Kur: the three cars (Car.Profiles) as network prefabs
// (Assets/Prefabs/Cars/<id>.prefab), from their models (Assets/Models/cars/<id>.glb) - or, without
// one yet, a plain stand-in body on four wheels so the car can be driven already - and parked in
// the open scene in a row beside the spawn points (move them where they should stand).
//
// What it reads from a model (the names the modelling prompt asks for): the four wheels
// Wheel_FL / Wheel_FR / Wheel_RL / Wheel_RR, the body Car_Body, the steering wheel
// Steering_Wheel, the lamps Lights_Head / Lights_Tail / Lights_Brake / Lights_Reverse /
// Lights_Blinker_L / Lights_Blinker_R, and the markers Point_DriverSeat, Point_DriverEye,
// Point_Cluster, Point_Console, Point_Exhaust. The model's front faces glTF -Z (like the
// buses), turned so the car's front is its local -X, as Vehicle expects.
internal static class CarSetup
{
    private const string ModelFolder = "Assets/Models/cars";
    private const string PrefabFolder = "Assets/Prefabs/Cars";
    private const string MaterialFolder = "Assets/Materials/Cars";
    private const string PrefabsListPath = "Assets/Prefabs/Cars/CarNetworkPrefabs.asset";
    private static readonly Quaternion ModelToCar = Quaternion.Euler(0f, 90f, 0f);
    private static readonly (string name, bool front)[] Wheels =
    {
        ("Wheel_FL", true), ("Wheel_FR", true), ("Wheel_RL", false), ("Wheel_RR", false),
    };
    private const System.Reflection.BindingFlags PrivateInstance =
        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;

    [MenuItem("Muavin/Arabaları Kur")]
    private static void BuildAll()
    {
        if (!AssetDatabase.IsValidFolder(PrefabFolder))
            AssetDatabase.CreateFolder("Assets/Prefabs", "Cars");
        if (!AssetDatabase.IsValidFolder(MaterialFolder))
            AssetDatabase.CreateFolder("Assets/Materials", "Cars");

        var prefabs = new List<GameObject>();
        foreach (Car.Profile profile in Car.Profiles)
        {
            GameObject prefab = BuildPrefab(profile);
            if (prefab != null)
                prefabs.Add(prefab);
        }
        RegisterNetworkPrefabs(prefabs);
        PlaceInScene(prefabs);
        AssetDatabase.SaveAssets();
        Debug.Log($"[Cars] {prefabs.Count} araba kuruldu ve sahneye park edildi.");
    }

    private static GameObject BuildPrefab(Car.Profile profile)
    {
        GameObject root = new GameObject(profile.Id);
        string modelPath = $"{ModelFolder}/{profile.Id}.glb";
        GameObject asset = AssetDatabase.LoadAssetAtPath<GameObject>(modelPath);
        bool fromModel = asset != null;
        if (fromModel)
        {
            GameObject model = (GameObject)PrefabUtility.InstantiatePrefab(asset);
            PrefabUtility.UnpackPrefabInstance(model, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
            model.transform.SetPositionAndRotation(Vector3.zero, ModelToCar);
            // The model's parts straight under the car.
            Transform body = PlayerSceneSetup.FindDeep(model.transform, "Car_Body");
            if (body == null && model.TryGetComponent(out MeshFilter rootMesh))
            {
                // glTFast folds the single root node (Car_Body) into the asset's root, renamed
                // after the file: the body's mesh is on it - onto a part of its own.
                GameObject bodyShell = new GameObject("Car_Body");
                bodyShell.transform.SetParent(model.transform, false);
                bodyShell.AddComponent<MeshFilter>().sharedMesh = rootMesh.sharedMesh;
                bodyShell.AddComponent<MeshRenderer>().sharedMaterials = model.GetComponent<MeshRenderer>().sharedMaterials;
                body = bodyShell.transform;
            }
            Transform partsRoot = body != null ? body.parent : model.transform;
            while (partsRoot.childCount > 0)
                partsRoot.GetChild(0).SetParent(root.transform, true);
            Object.DestroyImmediate(model);
            string folder = $"{MaterialFolder}/{profile.Id}";
            if (!AssetDatabase.IsValidFolder(folder))
                AssetDatabase.CreateFolder(MaterialFolder, profile.Id);
            PlayerSceneSetup.ApplyModelMaterials(root.transform, folder);
        }
        else
        {
            BuildStandIn(root.transform, profile);
            Debug.LogWarning($"[Cars] {modelPath} yok - {profile.Name} geçici gövdeyle kuruldu.");
        }
        Physics.SyncTransforms();
        Transform t = root.transform;

        // The body's box: from the wheels' centres up (the springs hold it up off the ground).
        Transform bodyPart = PlayerSceneSetup.FindDeep(t, "Car_Body");
        Bounds hull = bodyPart != null ? PlayerSceneSetup.CombinedRendererBounds(bodyPart.gameObject, null) : PlayerSceneSetup.CombinedRendererBounds(root, null);
        float wheelCentre = float.MinValue;
        foreach ((string name, bool _) in Wheels)
        {
            Transform wheel = PlayerSceneSetup.FindDeep(t, name);
            if (wheel != null)
                wheelCentre = Mathf.Max(wheelCentre, PlayerSceneSetup.CombinedRendererBounds(wheel.gameObject, null).center.y);
        }
        Bounds solid = hull;
        if (wheelCentre > solid.min.y && wheelCentre < solid.max.y)
            solid.SetMinMax(new Vector3(solid.min.x, wheelCentre + 0.05f, solid.min.z), solid.max);
        BoxCollider extents = root.AddComponent<BoxCollider>();
        extents.center = solid.center;
        extents.size = solid.size;
        extents.enabled = false; // a size reference only (Vehicle's inertia)
        GameObject shell = new GameObject("BodyCollider");
        shell.transform.SetParent(t, false);
        BoxCollider shellBox = shell.AddComponent<BoxCollider>();
        shellBox.center = solid.center;
        shellBox.size = solid.size;

        Rigidbody rigidbody = root.AddComponent<Rigidbody>();
        rigidbody.mass = profile.Mass;
        rigidbody.linearDamping = 0.002f;
        rigidbody.angularDamping = 0.4f;
        rigidbody.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
        rigidbody.interpolation = RigidbodyInterpolation.Interpolate;

        var all = new List<VehicleWheel>();
        var steerable = new List<VehicleWheel>();
        foreach ((string name, bool front) in Wheels)
        {
            Transform mesh = PlayerSceneSetup.FindDeep(t, name);
            if (mesh == null)
            {
                Debug.LogWarning($"[Cars] {profile.Id}: '{name}' yok.");
                continue;
            }
            VehicleWheel wheel = VehicleWheel.Create(t, mesh, front, name, Vector3.up, 0.16f, profile.Mass / 4f);
            all.Add(wheel);
            if (front)
                steerable.Add(wheel);
        }

        NetworkObject networkObject = root.AddComponent<NetworkObject>();
        networkObject.AutoObjectParentSync = false;
        NetworkTransform networkTransform = root.AddComponent<NetworkTransform>();
        networkTransform.AuthorityMode = NetworkTransform.AuthorityModes.Owner;

        // The driver sits on the left (the front is -X, the right +Z).
        Transform seatMarker = PlayerSceneSetup.FindDeep(t, "Point_DriverSeat");
        Vector3 seatPosition = seatMarker != null ? seatMarker.position
            : new Vector3(hull.center.x + hull.extents.x * 0.05f, wheelCentre + 0.15f, hull.center.z - hull.extents.z * 0.4f);
        GameObject seat = new GameObject("DriverSeat");
        seat.transform.SetParent(t, false);
        seat.transform.SetPositionAndRotation(seatPosition, Quaternion.LookRotation(-t.right, Vector3.up));
        Transform eye = PlayerSceneSetup.FindDeep(t, "Point_DriverEye");
        if (eye == null)
        {
            eye = new GameObject("Point_DriverEye").transform;
            eye.SetParent(t, false);
            eye.position = seatPosition + Vector3.up * 0.62f + t.right * 0.05f;
        }
        GameObject exit = new GameObject("ExitPoint");
        exit.transform.SetParent(t, false);
        exit.transform.position = new Vector3(seatPosition.x, hull.min.y + 0.1f, hull.min.z - 0.9f);

        Car car = root.AddComponent<Car>();
        typeof(Car).GetField("id", PrivateInstance)?.SetValue(car, profile.Id);
        Vehicle vehicle = root.GetComponent<Vehicle>(); // added with Car (RequireComponent)
        PlayerSceneSetup.SetPrompt(vehicle, $"E - {profile.Name} arabasına bin");
        System.Type type = typeof(Vehicle);
        type.GetField("bodyModel", PrivateInstance)?.SetValue(vehicle, profile.Id);
        type.GetField("driverSeat", PrivateInstance)?.SetValue(vehicle, seat.transform);
        type.GetField("exitPoint", PrivateInstance)?.SetValue(vehicle, exit.transform);
        type.GetField("driverEye", PrivateInstance)?.SetValue(vehicle, eye);
        type.GetField("steerableWheels", PrivateInstance)?.SetValue(vehicle, steerable.ToArray());
        type.GetField("allWheels", PrivateInstance)?.SetValue(vehicle, all.ToArray());
        type.GetField("hullExtents", PrivateInstance)?.SetValue(vehicle, extents);
        type.GetField("driverSeatCollider", PrivateInstance)?.SetValue(vehicle, shellBox);
        Transform steering = PlayerSceneSetup.FindDeep(t, "Steering_Wheel");
        if (steering != null)
            type.GetField("steeringWheel", PrivateInstance)?.SetValue(vehicle, steering);

        // The engine up front, its sound with it.
        GameObject engineSound = new GameObject("EngineSound");
        engineSound.transform.SetParent(t, false);
        engineSound.transform.position = new Vector3(hull.min.x + 0.6f, wheelCentre + 0.3f, hull.center.z);
        VehicleEngineAudio engineAudio = engineSound.AddComponent<VehicleEngineAudio>();
        engineSound.GetComponent<AudioSource>().playOnAwake = false;
        typeof(VehicleEngineAudio).GetField("vehicle", PrivateInstance)?.SetValue(engineAudio, vehicle);

        SetUpLights(root, hull);

        string path = $"{PrefabFolder}/{profile.Id}.prefab";
        GameObject prefab = PrefabUtility.SaveAsPrefabAsset(root, path);
        Object.DestroyImmediate(root);
        Debug.Log($"[Cars] {profile.Name} ({profile.Id}): {(fromModel ? "model" : "geçici gövde")}, {all.Count} tekerlek, {profile.Drive} çekiş.");
        return prefab;
    }

    // Headlamps (dipped and main beam) at the model's Lights_Head, the rear lenses, the blinkers.
    private static void SetUpLights(GameObject root, Bounds hull)
    {
        Transform t = root.transform;
        BusExteriorLights lights = root.AddComponent<BusExteriorLights>();
        Transform head = PlayerSceneSetup.FindDeep(t, "Lights_Head");
        Bounds lamps = head != null ? PlayerSceneSetup.CombinedRendererBounds(head.gameObject, null)
            : new Bounds(new Vector3(hull.min.x, hull.min.y + 0.35f, hull.center.z), new Vector3(0.1f, 0.15f, hull.size.z * 0.75f));
        Vector3 forward = -t.right;
        var dipped = new List<Light>();
        var main = new List<Light>();
        foreach (float side in new[] { -1f, 1f })
        {
            Vector3 position = new Vector3(lamps.min.x - 0.05f, lamps.center.y, lamps.center.z + side * lamps.extents.z * 0.8f);
            dipped.Add(PlayerSceneSetup.Headlight(t, side < 0f ? "Headlight_L" : "Headlight_R", position,
                Quaternion.LookRotation(forward, Vector3.up) * Quaternion.Euler(3f, 0f, 0f), 80f, 60f, 25f));
            main.Add(PlayerSceneSetup.Headlight(t, side < 0f ? "HighBeam_L" : "HighBeam_R", position,
                Quaternion.LookRotation(forward, Vector3.up) * Quaternion.Euler(0.5f, 0f, 0f), 200f, 40f, 12f));
        }
        System.Type type = typeof(BusExteriorLights);
        type.GetField("headlights", PrivateInstance)?.SetValue(lights, dipped.ToArray());
        type.GetField("highBeams", PrivateInstance)?.SetValue(lights, main.ToArray());
        if (head != null)
            type.GetField("lensRenderer", PrivateInstance)?.SetValue(lights, head.GetComponentInChildren<Renderer>());
        type.GetField("tailLamps", PrivateInstance)?.SetValue(lights, Renderers(t, "Lights_Tail"));
        type.GetField("brakeLamps", PrivateInstance)?.SetValue(lights, Renderers(t, "Lights_Brake"));
        type.GetField("reverseLamps", PrivateInstance)?.SetValue(lights, Renderers(t, "Lights_Reverse"));

        BusSignals signals = root.AddComponent<BusSignals>();
        typeof(BusSignals).GetField("leftLamps", PrivateInstance)?.SetValue(signals, Renderers(t, "Lights_Blinker_L"));
        typeof(BusSignals).GetField("rightLamps", PrivateInstance)?.SetValue(signals, Renderers(t, "Lights_Blinker_R"));
    }

    private static Renderer[] Renderers(Transform root, string name)
    {
        Transform part = PlayerSceneSetup.FindDeep(root, name);
        return part != null ? part.GetComponentsInChildren<Renderer>(true) : new Renderer[0];
    }

    // No model yet: a plain painted body, a glasshouse, four wheels and the markers.
    private static void BuildStandIn(Transform root, Car.Profile profile)
    {
        Color paint = profile.Drive == Car.Drive.Front ? new Color(0.85f, 0.1f, 0.08f)
            : profile.Drive == Car.Drive.Rear ? new Color(0.95f, 0.75f, 0.1f) : new Color(0.1f, 0.35f, 0.85f);
        float length = 4.4f, width = 1.86f, wheelRadius = 0.34f;
        Part(root, PrimitiveType.Cube, "Car_Body", new Vector3(0f, 0.62f, 0f), new Vector3(length, 0.62f, width), Material($"{profile.Id}_Paint", paint));
        Part(root, PrimitiveType.Cube, "Car_Glass", new Vector3(0.25f, 1.12f, 0f), new Vector3(2.1f, 0.42f, width * 0.88f), Material("Car_Glass", new Color(0.08f, 0.1f, 0.12f)));
        Part(root, PrimitiveType.Cube, "Lights_Head", new Vector3(-length * 0.5f, 0.7f, 0f), new Vector3(0.04f, 0.1f, width * 0.8f), Material("Car_HeadLens", new Color(0.95f, 0.95f, 0.9f)));
        Part(root, PrimitiveType.Cube, "Lights_Tail", new Vector3(length * 0.5f, 0.75f, 0f), new Vector3(0.04f, 0.1f, width * 0.8f), Material("Car_TailLight", new Color(0.6f, 0.02f, 0.02f)));
        Material tyre = Material("Car_Tyre", new Color(0.05f, 0.05f, 0.05f));
        float axle = length * 0.5f - 0.75f;
        foreach ((string name, bool front) in Wheels)
        {
            float x = front ? -axle : axle;
            float z = name.EndsWith("L") ? -width * 0.5f + 0.12f : width * 0.5f - 0.12f;
            Transform wheel = Part(root, PrimitiveType.Cylinder, name, new Vector3(x, wheelRadius, z), new Vector3(wheelRadius * 2f, 0.12f, wheelRadius * 2f), tyre);
            wheel.localRotation = Quaternion.Euler(90f, 0f, 0f); // its axle across the car
        }
        Marker(root, "Point_DriverSeat", new Vector3(0.15f, 0.55f, -0.38f));
        Marker(root, "Point_DriverEye", new Vector3(0.2f, 1.17f, -0.38f));
        Marker(root, "Point_Cluster", new Vector3(-0.42f, 1.02f, -0.38f));
        Marker(root, "Point_Console", new Vector3(-0.3f, 0.78f, 0f));
        Marker(root, "Point_Exhaust", new Vector3(length * 0.5f + 0.05f, 0.3f, 0.5f));
    }

    private static Transform Part(Transform root, PrimitiveType shape, string name, Vector3 position, Vector3 scale, Material material)
    {
        GameObject part = GameObject.CreatePrimitive(shape);
        Object.DestroyImmediate(part.GetComponent<Collider>());
        part.name = name;
        part.transform.SetParent(root, false);
        part.transform.localPosition = position;
        part.transform.localScale = scale;
        part.GetComponent<Renderer>().sharedMaterial = material;
        return part.transform;
    }

    private static void Marker(Transform root, string name, Vector3 position)
    {
        Transform marker = new GameObject(name).transform;
        marker.SetParent(root, false);
        marker.localPosition = position;
    }

    private static Material Material(string name, Color color)
    {
        string path = $"{MaterialFolder}/{name}.mat";
        Material material = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (material != null)
            return material;
        material = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = name };
        material.SetColor("_BaseColor", color);
        material.SetFloat("_Smoothness", 0.7f);
        AssetDatabase.CreateAsset(material, path);
        return material;
    }

    // The cars' prefabs in their own list, on the scene's NetworkManager.
    private static void RegisterNetworkPrefabs(List<GameObject> prefabs)
    {
        NetworkPrefabsList list = AssetDatabase.LoadAssetAtPath<NetworkPrefabsList>(PrefabsListPath);
        if (list == null)
        {
            list = ScriptableObject.CreateInstance<NetworkPrefabsList>();
            AssetDatabase.CreateAsset(list, PrefabsListPath);
        }
        foreach (GameObject prefab in prefabs)
        {
            bool listed = false;
            foreach (NetworkPrefab entry in list.PrefabList)
                listed |= entry.Prefab == prefab;
            if (!listed)
                list.Add(new NetworkPrefab { Prefab = prefab });
        }
        EditorUtility.SetDirty(list);
        NetworkManager manager = Object.FindAnyObjectByType<NetworkManager>();
        if (manager != null && !manager.NetworkConfig.Prefabs.NetworkPrefabsLists.Contains(list))
        {
            manager.NetworkConfig.Prefabs.NetworkPrefabsLists.Add(list);
            EditorUtility.SetDirty(manager);
        }
    }

    // A row of three, 4 m apart, beside the spawn points, on whatever ground is there.
    private static void PlaceInScene(List<GameObject> prefabs)
    {
        GameObject parking = GameObject.Find("CarParking");
        if (parking != null)
            Object.DestroyImmediate(parking);
        parking = new GameObject("CarParking");
        Vector3 start = new Vector3(14f, 0f, -4f);
        Physics.SyncTransforms();
        for (int i = 0; i < prefabs.Count; i++)
        {
            Vector3 at = start + new Vector3(0f, 0f, i * 4f);
            if (Physics.Raycast(at + Vector3.up * 50f, Vector3.down, out RaycastHit ground, 100f, ~0, QueryTriggerInteraction.Ignore))
                at.y = ground.point.y;
            GameObject car = (GameObject)PrefabUtility.InstantiatePrefab(prefabs[i]);
            car.transform.SetPositionAndRotation(at + Vector3.up * 0.05f, Quaternion.Euler(0f, 90f, 0f));
            car.transform.SetParent(parking.transform, true);
        }
        EditorSceneManager.MarkSceneDirty(parking.scene);
        EditorSceneManager.SaveOpenScenes();
    }
}
