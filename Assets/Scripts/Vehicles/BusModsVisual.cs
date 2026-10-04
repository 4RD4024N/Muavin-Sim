using System.Collections.Generic;
using UnityEngine;

// What a bus's modifications (BusMods) look and sound like, on every peer: the rims' finish,
// the passenger windows' film (the windshield stays clear), the headlamps' tint and the cabin's
// ambient strip (BusExteriorLights), the horn (BusSignals), and the accessories - copies of the
// BusModParts model's pieces (Mod_*), fitted to this bus's body from its size: the sun visor
// over the windshield, the bull bar before the bumper, trumpet horns on the roof, mud flaps
// behind the rear wheels, a charm hanging by the driver's eye. The engine, suspension and
// comfort are Vehicle's and Passenger's (Vehicle.Mods).
public static class BusModsVisual
{
    private static readonly int BaseColor = Shader.PropertyToID("_BaseColor");
    private static readonly int Metallic = Shader.PropertyToID("_Metallic");
    private static readonly int Smoothness = Shader.PropertyToID("_Smoothness");
    private const string AccessoryRootName = "ModAccessories";

    public static void Apply(Vehicle bus, BusMods.Set set, GameObject partsKit)
    {
        if (bus == null)
            return;
        var block = new MaterialPropertyBlock();
        Color? rim = set.RimColor;
        float tint = set.WindowTint;
        Transform accessories = bus.transform.Find(AccessoryRootName);
        foreach (Renderer renderer in bus.GetComponentsInChildren<Renderer>(true))
        {
            if (accessories != null && renderer.transform.IsChildOf(accessories))
                continue;
            Material[] materials = renderer.sharedMaterials;
            for (int m = 0; m < materials.Length; m++)
            {
                Material material = materials[m];
                if (material == null)
                    continue;
                if (material.name.StartsWith("Bus_Rim"))
                {
                    renderer.GetPropertyBlock(block, m);
                    if (rim.HasValue)
                    {
                        block.SetColor(BaseColor, rim.Value);
                        block.SetFloat(Metallic, set.RimMetal);
                        block.SetFloat(Smoothness, set.RimSmooth);
                    }
                    else
                        block.Clear();
                    renderer.SetPropertyBlock(block, m);
                }
                else if (material.name.StartsWith("Bus_Glass") && !renderer.name.Contains("Windshield") && !renderer.name.StartsWith("Door_Front"))
                {
                    renderer.GetPropertyBlock(block, m);
                    if (tint < 0.99f && material.HasProperty(BaseColor))
                    {
                        Color own = material.GetColor(BaseColor);
                        block.SetColor(BaseColor, new Color(own.r * tint, own.g * tint, own.b * tint, Mathf.Lerp(own.a, 0.9f, 1f - tint)));
                    }
                    else
                        block.Clear();
                    renderer.SetPropertyBlock(block, m);
                }
            }
        }

        if (bus.TryGetComponent(out BusExteriorLights lights))
            lights.SetMods(set.HeadlightColor, set.HeadlightBoost, set.AmbientColor);
        if (bus.TryGetComponent(out BusSignals signals))
            signals.SetHorn(set[BusMods.Category.Horn]);
        FitAccessories(bus, set, partsKit);
    }

    // --- Accessories ---

    private static void FitAccessories(Vehicle bus, BusMods.Set set, GameObject kit)
    {
        Transform busTransform = bus.transform;
        Transform old = busTransform.Find(AccessoryRootName);
        if (old != null)
            Object.Destroy(old.gameObject);
        if (kit == null)
            return;
        var parts = new Dictionary<string, GameObject>();
        foreach (Transform child in kit.transform)
            parts[child.name] = child.gameObject;

        GameObject root = new GameObject(AccessoryRootName);
        root.transform.SetParent(busTransform, false);
        Vector3 lossy = busTransform.lossyScale;
        root.transform.localScale = new Vector3(1f / lossy.x, 1f / lossy.y, 1f / lossy.z);

        // The body in bus space (front -X, door side +Z, up +Y).
        Bounds body = BodyBounds(bus);
        float width = body.size.z * busTransform.lossyScale.z; // meters
        float front = body.min.x;

        if (set[BusMods.Category.Visor] > 0)
            Place(root, parts, "Mod_SunVisor", busTransform, new Vector3(front + 0.02f, body.max.y - 0.12f, body.center.z), width / 2.5f);
        if (set[BusMods.Category.BullBar] > 0)
            Place(root, parts, "Mod_BullBar", busTransform, new Vector3(front - 0.04f, body.min.y + 0.32f, body.center.z), width / 2.5f);
        if (set[BusMods.Category.RoofHorns] > 0)
            Place(root, parts, "Mod_RoofHorns", busTransform, new Vector3(front + 1.4f, body.max.y, body.center.z), 1f);
        if (set[BusMods.Category.MudFlaps] > 0)
        {
            // Behind the rearmost wheels, each side.
            float rearmost = float.MinValue;
            foreach (VehicleWheel wheel in bus.AllWheels)
            {
                if (wheel != null)
                    rearmost = Mathf.Max(rearmost, busTransform.InverseTransformPoint(wheel.transform.position).x);
            }
            if (rearmost > float.MinValue)
            {
                foreach (float side in new[] { body.min.z + 0.12f, body.max.z - 0.12f })
                    Place(root, parts, "Mod_MudFlap", busTransform, new Vector3(rearmost + 0.65f, body.min.y + 0.55f, side), 1f);
            }
        }
        int charm = set[BusMods.Category.Charm];
        if (charm > 0)
        {
            Transform eye = FindDeep(busTransform, "Point_DriverEye");
            if (eye != null)
            {
                Vector3 local = busTransform.InverseTransformPoint(eye.position) + new Vector3(-0.75f, 0.32f, 0.35f);
                GameObject hung = Place(root, parts, charm == 1 ? "Mod_Nazar" : "Mod_Tespih", busTransform, local, 1f);
                if (hung != null)
                    hung.AddComponent<BusCharmSway>();
            }
        }
    }

    private static GameObject Place(GameObject root, Dictionary<string, GameObject> parts, string name, Transform bus, Vector3 local, float widthScale)
    {
        if (!parts.TryGetValue(name, out GameObject template))
            return null;
        GameObject copy = Object.Instantiate(template, root.transform);
        copy.name = name;
        copy.transform.position = bus.TransformPoint(local);
        // The kit's pieces face +Z = forward (glTF): turned to the bus's front (local -X).
        copy.transform.rotation = bus.rotation * Quaternion.LookRotation(Vector3.left, Vector3.up);
        copy.transform.localScale = new Vector3(widthScale, 1f, 1f);
        foreach (Collider collider in copy.GetComponentsInChildren<Collider>())
            Object.Destroy(collider);
        return copy;
    }

    private static Bounds BodyBounds(Vehicle bus)
    {
        Transform busTransform = bus.transform;
        Transform body = FindDeep(busTransform, "Bus_Body");
        // From each mesh's own bounds, not the renderers' world boxes: those grow with the bus's
        // heading, and a bus parked at a slant got a visor as long as itself.
        MeshFilter[] filters = body != null ? body.GetComponentsInChildren<MeshFilter>(true) : bus.GetComponentsInChildren<MeshFilter>(true);
        bool any = false;
        Bounds result = default;
        foreach (MeshFilter filter in filters)
        {
            if (filter.sharedMesh == null)
                continue;
            Bounds b = filter.sharedMesh.bounds;
            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = new Vector3((i & 1) == 0 ? b.min.x : b.max.x, (i & 2) == 0 ? b.min.y : b.max.y, (i & 4) == 0 ? b.min.z : b.max.z);
                Vector3 local = busTransform.InverseTransformPoint(filter.transform.TransformPoint(corner));
                if (!any)
                    result = new Bounds(local, Vector3.zero);
                result.Encapsulate(local);
                any = true;
            }
        }
        return result; // in the bus's own space (TransformPoint takes it back)
    }

    private static Transform FindDeep(Transform root, string name)
    {
        foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
        {
            if (t.name == name)
                return t;
        }
        return null;
    }
}

// A charm hanging from the windshield's top: swings with the bus's turns and braking.
public class BusCharmSway : MonoBehaviour
{
    private Vehicle bus;
    private Vector2 angle, speed;
    private float lastForward;
    private float lastYaw;
    private Quaternion rest;

    private void Start()
    {
        bus = GetComponentInParent<Vehicle>();
        rest = transform.localRotation;
        lastYaw = transform.parent != null ? transform.parent.eulerAngles.y : 0f;
    }

    private void LateUpdate()
    {
        float dt = Time.deltaTime;
        if (bus == null || dt <= 0f)
            return;
        float forward = bus.ForwardSpeed;
        float along = Mathf.Clamp((forward - lastForward) / dt, -15f, 15f);
        float yaw = bus.transform.eulerAngles.y;
        float turn = Mathf.DeltaAngle(lastYaw, yaw) * Mathf.Deg2Rad / dt;
        lastForward = forward;
        lastYaw = yaw;
        Vector2 push = new Vector2(along, -forward * turn) * 2.2f; // degrees of swing per m/s²
        // A damped pendulum toward where the push holds it.
        speed += (push - angle) * (18f * dt) - speed * (2.5f * dt);
        angle += speed * dt * 6f;
        angle = Vector2.ClampMagnitude(angle, 35f);
        transform.localRotation = rest * Quaternion.Euler(angle.x, 0f, angle.y);
    }
}
