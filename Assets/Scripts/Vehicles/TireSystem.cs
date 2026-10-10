using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

// The bus's tires. Each wears with the distance driven - faster when driven fast and loaded -
// and the more worn, the likelier it bursts (speed makes it likelier still): a new set
// rarely does, a set run down most likely will. A burst tire (VehicleWheel.IsFlat) sags,
// grips poorly, drags the bus toward it and caps the speed at a crawl, so it has to be fixed:
//   - on the road: call the roadside tire service (L). The van comes after a while, parks
//     behind the bus, and the mechanic changes the tire while the bus stands still;
//   - at a terminal: its tire shop (TireShop) changes every worn tire, for less.
// Costs go on the trip report (TripManager). The server keeps the wear and the flats; the
// peer simulating the bus reads them through Vehicle.
[RequireComponent(typeof(Vehicle))]
public class TireSystem : NetworkBehaviour
{
    public enum Service : byte { None, Coming, Working }

    [SerializeField] private float wearOutKm = 40f;          // a tire run this far is worn out
    [SerializeField] private float freshBurstPerKm = 0.0008f; // per tire, new, at ~80 km/h
    [SerializeField] private float wornBurstPerKm = 0.3f;     // per tire, worn out, at ~80 km/h
    [SerializeField] private float flatSpeedCapKmh = 25f;
    [SerializeField] private float serviceArrivalSeconds = 60f;
    [SerializeField] private float repairSeconds = 25f;
    [SerializeField] private int calloutFee = 400;
    [SerializeField] private int roadsideTirePrice = 200;
    [SerializeField] private int shopTirePrice = 120;
    [SerializeField, Range(0f, 1f)] private float shopReplacesFrom = 0.25f; // wear worth changing
    [SerializeField] private GameObject serviceVanModel; // Assets/Models/vehicles/ServiceVan.glb
    [SerializeField] private GameObject mechanicModel;   // Assets/Models/people/TireMechanic.glb

    private NetworkList<byte> wear; // percent, per Vehicle.AllWheels
    private readonly NetworkVariable<byte> flats = new NetworkVariable<byte>(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<byte> service = new NetworkVariable<byte>(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<double> serviceUntil = new NetworkVariable<double>(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<Vector3> vanPosition = new NetworkVariable<Vector3>(Vector3.zero, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<Vector3> vanForward = new NetworkVariable<Vector3>(Vector3.forward, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    private Vehicle vehicle;
    private float[] wearExact; // server
    private bool waitingToldToStop;

    // Every peer: the van and mechanic while they work, and the sounds.
    private GameObject serviceVisual;
    private AudioSource bangSource, flapSource;
    private AudioClip bangClip;

    public bool AnyFlat => flats.Value != 0;
    public float FlatSpeedCap => flatSpeedCapKmh / 3.6f;
    public Service CurrentService => (Service)service.Value;
    public float ServiceSecondsLeft => Mathf.Max(0f, (float)(serviceUntil.Value - Now));
    public bool IsFlat(int wheel) => wheel >= 0 && wheel < 8 && (flats.Value & (1 << wheel)) != 0;

    public float WorstWear
    {
        get
        {
            float worst = 0f;
            for (int i = 0; wear != null && i < wear.Count; i++)
                worst = Mathf.Max(worst, wear[i] / 100f);
            return worst;
        }
    }

    private static double Now => NetworkManager.Singleton != null ? NetworkManager.Singleton.ServerTime.Time : Time.timeAsDouble;

    private void Awake()
    {
        wear = new NetworkList<byte>();
        vehicle = GetComponent<Vehicle>();
    }

    public override void OnNetworkSpawn()
    {
        WorldOrigin.Shifted += OnWorldShifted;
        int wheels = vehicle.AllWheels != null ? vehicle.AllWheels.Length : 0;
        if (IsServer)
        {
            wearExact = new float[wheels];
            if (wear.Count == 0)
            {
                for (int i = 0; i < wheels; i++)
                    wear.Add(0);
            }
        }
        flats.OnValueChanged += (_, _) => RebuildServiceVisual();
        service.OnValueChanged += (_, _) => RebuildServiceVisual();
        // A client hears 'service' before the van's place in the same update (declaration
        // order), so it builds again once the place comes through.
        vanPosition.OnValueChanged += (_, _) => RebuildServiceVisual();
        vanForward.OnValueChanged += (_, _) => RebuildServiceVisual();

        bangClip = BuildBang();
        bangSource = ProceduralAudio.AddLoopSource(new GameObject("TireBangSound"), null, 8f, 200f);
        bangSource.transform.SetParent(transform, false);
        bangSource.loop = false;
        bangSource.volume = 1f;
        flapSource = ProceduralAudio.AddLoopSource(new GameObject("FlatTireSound"), BuildFlap(), 3f, 60f);
        flapSource.transform.SetParent(transform, false);
        RebuildServiceVisual(); // joined while the van was already at work
    }

    // The van's spot: in route space over the network (WorldOrigin), here in this world.
    private Vector3 VanAt => WorldOrigin.ToWorld(vanPosition.Value);

    // The world's origin moved: the van and the mechanic at work move with it.
    private void OnWorldShifted(Vector3 delta)
    {
        if (serviceVisual != null)
            serviceVisual.transform.position += delta;
    }

    public override void OnDestroy()
    {
        WorldOrigin.Shifted -= OnWorldShifted;
        if (serviceVisual != null)
            Destroy(serviceVisual);
        base.OnDestroy();
    }

    // --- Server ---

    private void FixedUpdate()
    {
        if (!IsServer || !IsSpawned || vehicle.AllWheels == null || wearExact == null)
            return;
        float dt = Time.fixedDeltaTime;
        float speed = Mathf.Abs(vehicle.ForwardSpeed);
        float km = speed * dt / 1000f;

        if (km > 0f)
        {
            float pace = 0.6f + 0.6f * Mathf.Clamp01(speed / 28f);                 // faster wears more
            float load = Mathf.Clamp(vehicle.TotalMass / 12000f, 0.8f, 1.4f);     // heavier too
            float burstPace = speed > 4f ? Mathf.Clamp((speed / 22f) * (speed / 22f), 0.3f, 3f) : 0f;
            for (int i = 0; i < wearExact.Length && i < 8; i++)
            {
                if (IsFlat(i))
                    continue;
                wearExact[i] = Mathf.Min(1f, wearExact[i] + km / wearOutKm * pace * load);
                byte percent = (byte)Mathf.RoundToInt(wearExact[i] * 100f);
                if (wear[i] != percent)
                    wear[i] = percent;

                float w = wearExact[i];
                float perKm = Mathf.Lerp(freshBurstPerKm, wornBurstPerKm, w * w * w) * burstPace;
                if (Random.value < perKm * km)
                    Burst(i);
            }
        }
        UpdateService(speed);
    }

    // Dev tools (P): every tire new (and any service called off), or one burst at random.
    public void ServerDevNewTires()
    {
        for (int i = 0; wearExact != null && i < wearExact.Length && i < 8; i++)
        {
            wearExact[i] = 0f;
            wear[i] = 0;
        }
        flats.Value = 0;
        service.Value = (byte)Service.None;
        serviceUntil.Value = 0;
    }

    public void ServerDevBurst()
    {
        int wheels = wearExact != null ? Mathf.Min(8, wearExact.Length) : 0;
        for (int tries = 0; tries < 16 && wheels > 0; tries++)
        {
            int wheel = Random.Range(0, wheels);
            if (!IsFlat(wheel))
            {
                Burst(wheel);
                return;
            }
        }
    }

    private void Burst(int wheel)
    {
        flats.Value = (byte)(flats.Value | (1 << wheel));
        BurstClientRpc(wheel);
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void BurstClientRpc(int wheel)
    {
        VehicleWheel tire = vehicle.AllWheels != null && wheel < vehicle.AllWheels.Length ? vehicle.AllWheels[wheel] : null;
        if (tire != null && bangSource != null)
        {
            bangSource.transform.position = tire.transform.position;
            bangSource.PlayOneShot(bangClip, 1f);
        }
        TripHud.Toast($"PATLADI! {WheelName(wheel)} lastik patladı - sağa çek, lastikçi çağır (L).");
    }

    private void UpdateService(float speed)
    {
        Service state = CurrentService;
        if (state == Service.Coming && Now >= serviceUntil.Value)
        {
            if (speed > 0.5f)
            {
                if (!waitingToldToStop)
                {
                    waitingToldToStop = true;
                    ToastClientRpc("Lastikçi geldi - otobüsü sağa çekip durdur.");
                }
                return;
            }
            // Behind the bus, a little to its right (on the shoulder when it's pulled over).
            Vector3 forward = -vehicle.transform.right;
            forward.y = 0f;
            forward.Normalize();
            Vector3 right = Vector3.Cross(Vector3.up, forward);
            BoxCollider hull = GetComponent<BoxCollider>();
            float halfLength = hull != null ? hull.size.x * 0.5f * transform.lossyScale.x : 6.7f;
            Vector3 center = hull != null ? transform.TransformPoint(hull.center) : transform.position;
            vanPosition.Value = WorldOrigin.ToRoute(Ground(center - forward * (halfLength + 5f) + right * 0.4f));
            vanForward.Value = forward;
            service.Value = (byte)Service.Working;
            serviceUntil.Value = Now + repairSeconds;
            waitingToldToStop = false;
            ToastClientRpc($"Lastikçi geldi, lastik değiştiriliyor ({repairSeconds:0} sn) - otobüsü hareket ettirme.");
            return;
        }

        if (state == Service.Working)
        {
            if (speed > 0.5f)
                serviceUntil.Value += Time.fixedDeltaTime; // no work while the bus rolls
            if (Now < serviceUntil.Value)
                return;

            int fixedTires = 0;
            for (int i = 0; i < wearExact.Length && i < 8; i++)
            {
                if (!IsFlat(i))
                    continue;
                fixedTires++;
                wearExact[i] = 0f;
                wear[i] = 0;
            }
            flats.Value = 0;
            service.Value = (byte)Service.None;
            int cost = calloutFee + roadsideTirePrice * fixedTires;
            TripManager.Instance?.ServerAddTireCost(cost);
            ToastClientRpc($"Lastik değişti: {cost} TL (yol yardımı {calloutFee} + {fixedTires} lastik). İyi yolculuklar.");
        }
    }

    private Vector3 Ground(Vector3 point)
    {
        foreach (RaycastHit hit in Physics.RaycastAll(point + Vector3.up * 5f, Vector3.down, 15f, ~0, QueryTriggerInteraction.Ignore))
        {
            if (!hit.collider.transform.IsChildOf(transform))
                return hit.point;
        }
        return point;
    }

    // Anyone on board may make the call (L).
    [Rpc(SendTo.Server)]
    private void CallServiceServerRpc()
    {
        if (!AnyFlat || CurrentService != Service.None)
            return;
        service.Value = (byte)Service.Coming;
        serviceUntil.Value = Now + serviceArrivalSeconds;
        ToastClientRpc($"Lastikçi aradı: \"{serviceArrivalSeconds / 60f:0} dakikaya oradayız.\" Yol yardımı {calloutFee} TL + lastik {roadsideTirePrice} TL.");
    }

    // A terminal's tire shop: every worn (or burst) tire changed, cheaper than on the road.
    // Where the shop is, the server sees for itself (a client's word for it isn't taken): the
    // one asking stands at a shop (its counter is a few meters across), and the bus is by it.
    private const float ShopCounterReach = 8f;

    [Rpc(SendTo.Server)]
    public void ShopServiceServerRpc(RpcParams rpcParams = default)
    {
        if (wearExact == null)
            return;
        PlayerController asker = PlayerController.OfClient(rpcParams.Receive.SenderClientId);
        if (asker == null)
            return;
        TireShop at = null;
        foreach (TireShop shop in FindObjectsByType<TireShop>())
        {
            if (Vector3.Distance(shop.transform.position, asker.transform.position) <= ShopCounterReach)
            {
                at = shop;
                break;
            }
        }
        if (at == null)
            return;
        if (Vector3.Distance(at.transform.position, transform.position) > 45f)
        {
            ToastClientRpc("Lastikçi: \"Otobüsü dükkânın önüne getir.\"");
            return;
        }
        int changed = 0;
        for (int i = 0; i < wearExact.Length && i < 8; i++)
        {
            if (!IsFlat(i) && wearExact[i] < shopReplacesFrom)
                continue;
            changed++;
            wearExact[i] = 0f;
            wear[i] = 0;
        }
        if (changed == 0)
        {
            ToastClientRpc($"Lastikçi: \"Lastiklerin iyi durumda (en yıpranmış %{WorstWear * 100f:0}).\"");
            return;
        }
        flats.Value = 0;
        if (CurrentService != Service.None)
            service.Value = (byte)Service.None; // the roadside call isn't needed any more
        int cost = shopTirePrice * changed;
        TripManager.Instance?.ServerAddTireCost(cost);
        ToastClientRpc($"Lastikçi: {changed} lastik değişti, {cost} TL.");
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void ToastClientRpc(string message) => TripHud.Toast(message);

    // --- Every peer ---

    private void Update()
    {
        if (!IsSpawned)
            return;

        // L: call the roadside tire service.
        Keyboard keyboard = Keyboard.current;
        if (keyboard != null && keyboard.lKey.wasPressedThisFrame && !UiFocus.GameInputBlocked && LocalPlayerAboard())
        {
            BusFuel fuel = GetComponent<BusFuel>();
            if (!AnyFlat && fuel != null && fuel.Empty)
            {
                // L is the fuel van's then (BusFuel).
            }
            else if (!AnyFlat)
                TripHud.Toast($"Lastikler sağlam (en yıpranmış %{WorstWear * 100f:0}). Otogardaki lastikçide değiştirilebilir.");
            else if (CurrentService != Service.None)
                TripHud.Toast(CurrentService == Service.Coming ? $"Lastikçi yolda: {ServiceSecondsLeft:0} sn." : "Lastikçi çalışıyor.");
            else
                CallServiceServerRpc();
        }

        // The flat flapping, once a turn of the wheel.
        int flat = FirstFlat();
        float speed = Mathf.Abs(vehicle.ForwardSpeed);
        if (flat >= 0 && speed > 0.5f && flapSource != null)
        {
            VehicleWheel tire = vehicle.AllWheels[flat];
            flapSource.transform.position = tire.transform.position;
            flapSource.pitch = Mathf.Clamp(speed / (2f * Mathf.PI * Mathf.Max(0.2f, tire.Radius)), 0.2f, 6f);
            flapSource.volume = Mathf.Clamp01(0.4f + speed / 10f);
            if (!flapSource.isPlaying)
                flapSource.Play();
        }
        else if (flapSource != null && flapSource.isPlaying)
        {
            flapSource.Stop();
        }
    }

    private bool LocalPlayerAboard()
    {
        NetworkManager manager = NetworkManager.Singleton;
        if (manager == null || manager.LocalClient == null || manager.LocalClient.PlayerObject == null)
            return false;
        return Vector3.Distance(manager.LocalClient.PlayerObject.transform.position, transform.position) < 25f;
    }

    private int FirstFlat()
    {
        for (int i = 0; vehicle.AllWheels != null && i < vehicle.AllWheels.Length && i < 8; i++)
        {
            if (IsFlat(i))
                return i;
        }
        return -1;
    }

    // "sağ ön", "sol arka" ... from the wheel's name (Wheel_Front_L, Wheel_Drive_R, Wheel_Tag_L).
    public string WheelName(int wheel)
    {
        string name = vehicle.AllWheels != null && wheel < vehicle.AllWheels.Length && vehicle.AllWheels[wheel] != null
            ? vehicle.AllWheels[wheel].name : "";
        string side = name.EndsWith("_R") || name.Contains("_R_") ? "Sağ" : "Sol";
        string axle = name.Contains("Front") ? "ön" : name.Contains("Tag") ? "en arka" : "arka";
        return $"{side} {axle}";
    }

    // The van behind the bus and the mechanic at the burst tire, while they work.
    private void RebuildServiceVisual()
    {
        if (serviceVisual != null)
            Destroy(serviceVisual);
        serviceVisual = null;
        if (CurrentService != Service.Working)
            return;

        serviceVisual = new GameObject("TireService");
        Quaternion facing = Quaternion.LookRotation(vanForward.Value, Vector3.up);
        GameObject van = serviceVanModel != null
            ? Instantiate(serviceVanModel, VanAt, facing, serviceVisual.transform)
            : PlaceholderVan(VanAt, facing);
        foreach (Collider collider in van.GetComponentsInChildren<Collider>())
            Destroy(collider);

        int flat = FirstFlat();
        if (flat < 0)
            return;
        Transform tire = vehicle.AllWheels[flat].transform;
        Vector3 outward = tire.position - transform.position;
        outward = Vector3.Project(outward, transform.forward).normalized; // the bus's sideways axis
        Vector3 spot = Ground(tire.position + outward * 0.9f);
        Quaternion toTire = Quaternion.LookRotation(-outward, Vector3.up);
        GameObject mechanic = mechanicModel != null
            ? Instantiate(mechanicModel, spot, toTire, serviceVisual.transform)
            : PlaceholderMechanic(spot, toTire);
        foreach (Collider collider in mechanic.GetComponentsInChildren<Collider>())
            Destroy(collider);
    }

    private GameObject PlaceholderVan(Vector3 position, Quaternion rotation)
    {
        GameObject van = new GameObject("ServiceVan");
        van.transform.SetParent(serviceVisual.transform, false);
        van.transform.SetPositionAndRotation(position, rotation);
        Part(van.transform, PrimitiveType.Cube, new Vector3(0f, 1.1f, 0f), new Vector3(1.9f, 1.9f, 5f), Color.white);
        Part(van.transform, PrimitiveType.Cube, new Vector3(0f, 1.0f, 0f), new Vector3(1.92f, 0.25f, 5.02f), new Color(1f, 0.55f, 0.05f));
        Part(van.transform, PrimitiveType.Cube, new Vector3(0f, 2.15f, 1.6f), new Vector3(1.2f, 0.15f, 0.3f), new Color(1f, 0.6f, 0f));
        return van;
    }

    private GameObject PlaceholderMechanic(Vector3 position, Quaternion rotation)
    {
        GameObject mechanic = new GameObject("Mechanic");
        mechanic.transform.SetParent(serviceVisual.transform, false);
        mechanic.transform.SetPositionAndRotation(position, rotation);
        Part(mechanic.transform, PrimitiveType.Capsule, new Vector3(0f, 0.55f, 0f), new Vector3(0.45f, 0.55f, 0.45f), new Color(0.15f, 0.25f, 0.5f));
        Part(mechanic.transform, PrimitiveType.Cube, new Vector3(0f, 0.12f, 0.45f), new Vector3(0.25f, 0.24f, 0.5f), new Color(0.8f, 0.1f, 0.1f)); // jack
        return mechanic;
    }

    private static void Part(Transform parent, PrimitiveType shape, Vector3 position, Vector3 scale, Color color)
    {
        GameObject part = RuntimeMaterials.Primitive(shape);
        Destroy(part.GetComponent<Collider>());
        part.transform.SetParent(parent, false);
        part.transform.localPosition = position;
        part.transform.localScale = scale;
        part.GetComponent<Renderer>().material.color = color;
    }

    // A loud bang: a burst of noise and a low thump.
    private static AudioClip BuildBang()
    {
        int length = Mathf.RoundToInt(0.7f * ProceduralAudio.SampleRate);
        float[] samples = ProceduralAudio.WhiteNoise(length, new System.Random(777));
        for (int i = 0; i < length; i++)
        {
            float t = (float)i / ProceduralAudio.SampleRate;
            samples[i] = samples[i] * Mathf.Exp(-t / 0.05f) + 1.4f * Mathf.Sin(2f * Mathf.PI * 55f * t) * Mathf.Exp(-t / 0.12f);
        }
        return ProceduralAudio.ToClip("TireBang", samples, 0.95f);
    }

    // One flap of the collapsed tire per second (played at the wheel's turns per second).
    private static AudioClip BuildFlap()
    {
        int length = ProceduralAudio.SampleRate;
        float[] noise = ProceduralAudio.WhiteNoise(length, new System.Random(4242));
        ProceduralAudio.CircularLowPass(noise, 900f);
        float[] samples = new float[length];
        for (int i = 0; i < length; i++)
        {
            float t = (float)i / ProceduralAudio.SampleRate;
            float envelope = Mathf.Exp(-t / 0.035f);
            samples[i] = envelope * (noise[i] * 3f + Mathf.Sin(2f * Mathf.PI * 70f * t));
        }
        return ProceduralAudio.ToClip("FlatTireFlap", samples, 0.8f);
    }
}
