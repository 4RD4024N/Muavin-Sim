using Unity.Netcode;
using UnityEngine;

// The bus's diesel tank. The engine burns fuel for the power it makes - a diesel's specific
// consumption is best low in the rev range under a good load (195 g/kWh around 1100-1400 rpm),
// worse revved high or loafing at a light load - plus a trickle at idle. So driving on the
// torque, short-shifting and coasting with the retarder save fuel. Run it dry and the engine
// dies (Vehicle). The machine simulating the bus (its owner) burns it and writes the level;
// filling up is the server's: at a terminal's or rest stop's pump (FuelPump, E), with the bus
// standing by it, a few seconds, paid on the trip report. Run dry on the road and L calls a
// fuel delivery: a van brings enough to reach the next pump, for a callout fee.
[RequireComponent(typeof(Vehicle))]
public class BusFuel : NetworkBehaviour
{
    [SerializeField] private float capacityLiters = 220f;
    [SerializeField, Range(0f, 1f)] private float startShare = 0.55f;
    [SerializeField] private float idleLitersPerHour = 1.6f;
    [SerializeField] private float bestGramsPerKwh = 195f;
    // Game scale on top (the 8 t bus would sip): ~28 L/100 km at a steady 90, like a real coach.
    [SerializeField] private float consumptionScale = 1.5f;
    [SerializeField] private float pricePerLiter = 12f;
    [SerializeField] private float fillSeconds = 8f;
    [SerializeField] private float pumpReach = 18f; // bus center to the pump
    [SerializeField] private float deliverySeconds = 45f;
    [SerializeField] private float deliveryLiters = 40f;
    [SerializeField] private int deliveryFee = 250;
    [SerializeField] private float deliveryPriceFactor = 1.5f; // the van charges more per litre

    private readonly NetworkVariable<float> liters = new NetworkVariable<float>(-1f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    private readonly NetworkVariable<double> fillingUntil = new NetworkVariable<double>(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<bool> deliveryFlag = new NetworkVariable<bool>(false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    private Vehicle vehicle;
    private float exact = -1f;     // owner
    private float smoothedPer100;  // owner, for the HUD
    private bool warnedLow;
    private Vector3 pumpPosition;  // server, while filling
    private bool delivery;         // server: this fill is the roadside van, not a pump
    private TireSystem tires;

    public float Capacity => capacityLiters;
    public float Liters => Mathf.Max(0f, liters.Value);
    public float Share => liters.Value < 0f ? startShare : Liters / capacityLiters;
    public bool Empty => liters.Value >= 0f && liters.Value <= 0.01f;
    public bool Filling => fillingUntil.Value > Now;
    public float FillSecondsLeft => Mathf.Max(0f, (float)(fillingUntil.Value - Now));
    public float PricePerLiter => pricePerLiter;
    public float LitersToFill => capacityLiters - Liters;
    public bool DeliveryComing => Filling && deliveryFlag.Value;
    // Live consumption, L/100 km (the driver's machine only; -1 elsewhere or standing).
    public float LitersPer100 => IsOwner && Mathf.Abs(vehicle.ForwardSpeed) > 2f ? smoothedPer100 : -1f;
    public bool InReach(Vector3 pump) => (Flat(transform.position - pump)).magnitude <= pumpReach;

    private static double Now => NetworkManager.Singleton != null ? NetworkManager.Singleton.ServerTime.Time : Time.timeAsDouble;
    private static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);

    private void Awake()
    {
        vehicle = GetComponent<Vehicle>();
        tires = GetComponent<TireSystem>();
    }

    // L with the tank dry (and no flat tire, which L is for first): call the fuel van.
    private void Update()
    {
        if (!IsSpawned || !Empty || Filling)
            return;
        UnityEngine.InputSystem.Keyboard keyboard = UnityEngine.InputSystem.Keyboard.current;
        if (keyboard == null || !keyboard.lKey.wasPressedThisFrame || (tires != null && tires.AnyFlat) || !LocalPlayerNear())
            return;
        DeliveryServerRpc();
    }

    private bool LocalPlayerNear()
    {
        NetworkManager manager = NetworkManager.Singleton;
        if (manager == null || manager.LocalClient == null || manager.LocalClient.PlayerObject == null)
            return false;
        return Vector3.Distance(manager.LocalClient.PlayerObject.transform.position, transform.position) < 25f;
    }

    public override void OnNetworkSpawn()
    {
        if (IsOwner && liters.Value < 0f)
            liters.Value = capacityLiters * startShare;
        exact = Mathf.Max(0f, liters.Value);
    }

    public override void OnGainedOwnership()
    {
        exact = Mathf.Max(0f, liters.Value);
    }

    private void FixedUpdate()
    {
        if (!IsSpawned)
            return;
        if (IsServer && fillingUntil.Value > 0)
            UpdateFilling();
        if (!IsOwner || !vehicle.EngineRunning)
            return;

        float dt = Time.fixedDeltaTime;
        float kw = Mathf.Max(0f, vehicle.EnginePowerKw);
        float load = Mathf.Clamp01(vehicle.EngineLoad);
        float rpm = vehicle.EngineRpm;
        float gramsPerKwh = bestGramsPerKwh * (1f + 0.35f * (1f - load) * (1f - load))
                                            * (1f + 0.18f * Mathf.InverseLerp(1400f, 2000f, rpm))
                                            * (1f + 0.1f * Mathf.InverseLerp(1000f, 700f, rpm));
        float litersPerHour = (idleLitersPerHour * Mathf.Max(0.5f, rpm / Mathf.Max(1f, vehicle.IdleRpm)) + kw * gramsPerKwh / 835f) * consumptionScale;
        if (exact < 0f)
            exact = Mathf.Max(0f, liters.Value);
        exact = Mathf.Max(0f, exact - litersPerHour / 3600f * dt);

        float kmh = Mathf.Abs(vehicle.ForwardSpeed) * 3.6f;
        float per100 = kmh > 7f ? litersPerHour / kmh * 100f : smoothedPer100;
        smoothedPer100 = Mathf.Lerp(smoothedPer100, per100, 1f - Mathf.Exp(-dt / 1.5f));

        if (Mathf.Abs(liters.Value - exact) > 0.05f || (exact <= 0.01f && liters.Value > 0.01f))
            liters.Value = exact;
        if (!warnedLow && exact < capacityLiters * 0.15f)
        {
            warnedLow = true;
            TripHud.Toast("Yakıt azaldı! Otogarda ya da mola tesisinde pompadan yakıt al (E).");
        }
    }

    // --- Filling up (server) ---

    [Rpc(SendTo.Server)]
    public void FillServerRpc(Vector3 pump)
    {
        if (Filling)
            return;
        if (!InReach(pump))
        {
            ToastClientRpc("Otobüsü pompanın yanına getir.");
            return;
        }
        if (Mathf.Abs(vehicle.ForwardSpeed) > 0.5f)
        {
            ToastClientRpc("Yakıt almak için dur.");
            return;
        }
        if (LitersToFill < 1f)
        {
            ToastClientRpc("Depo zaten dolu.");
            return;
        }
        pumpPosition = pump;
        fillingUntil.Value = Now + fillSeconds;
        ToastClientRpc($"Yakıt alınıyor... ({LitersToFill:0} L)");
    }

    [Rpc(SendTo.Server)]
    private void DeliveryServerRpc()
    {
        if (!Empty || Filling)
            return;
        delivery = true;
        deliveryFlag.Value = true;
        fillingUntil.Value = Now + deliverySeconds;
        ToastClientRpc($"Yakıt yardımı çağrıldı: {deliveryLiters:0} L getiriyorlar, ~{deliverySeconds:0} sn.");
    }

    // Dev tools (P): a full tank, or an empty one (to try running dry).
    public void ServerDevSetLiters(float value)
    {
        fillingUntil.Value = 0;
        deliveryFlag.Value = false;
        SetOwnerRpc(Mathf.Clamp(value, 0f, capacityLiters));
    }

    private void UpdateFilling()
    {
        if (delivery)
        {
            if (Now < fillingUntil.Value)
                return;
            fillingUntil.Value = 0;
            delivery = false;
            deliveryFlag.Value = false;
            int fee = deliveryFee + Mathf.RoundToInt(deliveryLiters * pricePerLiter * deliveryPriceFactor);
            TripManager.Instance?.ServerAddFuelCost(fee);
            SetOwnerRpc(Mathf.Min(capacityLiters, Liters + deliveryLiters));
            ToastClientRpc($"Yakıt yardımı geldi: {deliveryLiters:0} L - {fee} TL. En yakın pompada depoyu doldur.");
            return;
        }
        if (!InReach(pumpPosition) || Mathf.Abs(vehicle.ForwardSpeed) > 1f)
        {
            fillingUntil.Value = 0;
            ToastClientRpc("Pompadan ayrıldın - yakıt alma yarıda kaldı.");
            return;
        }
        if (Now < fillingUntil.Value)
            return;
        fillingUntil.Value = 0;
        float added = LitersToFill;
        int cost = Mathf.RoundToInt(added * pricePerLiter);
        TripManager.Instance?.ServerAddFuelCost(cost);
        SetOwnerRpc(capacityLiters);
        ToastClientRpc($"Yakıt alındı: {added:0} L - {cost} TL. Depo dolu.");
    }

    [Rpc(SendTo.Owner)]
    private void SetOwnerRpc(float value)
    {
        exact = value;
        liters.Value = value;
        warnedLow = value < capacityLiters * 0.15f;
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void ToastClientRpc(string message) => TripHud.Toast(message);
}
