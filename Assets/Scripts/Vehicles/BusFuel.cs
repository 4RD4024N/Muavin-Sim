using Unity.Netcode;
using UnityEngine;

// The bus's diesel tank. The engine burns fuel for the power it makes - a diesel's specific
// consumption is best low in the rev range under a good load (195 g/kWh around 1100-1400 rpm),
// worse revved high or loafing at a light load - plus a trickle at idle. So driving on the
// torque, short-shifting and coasting with the retarder save fuel. Run it dry and the engine
// dies (Vehicle). The machine simulating the bus (its owner) burns it and writes the level;
// filling up is the server's, by hand: at a terminal's or rest stop's pump (FuelPump) E takes
// the nozzle off it (a hose runs back to the pump), E at the bus's filler (FuelInlet) puts it in
// and the tank fills while it's there - the bus standing by the pump - E takes it out again and
// E at the pump hangs it back. Walk further than the hose reaches, or drive off with it in, and
// it springs back to the pump. Paid on the trip report. Run dry on the road and L calls a fuel
// delivery: a van brings enough to reach the next pump, for a callout fee.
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
    [SerializeField] private float pumpReach = 18f; // bus center to the pump
    [SerializeField] private float hoseLength = 9f;
    [SerializeField] private float pumpLitersPerSecond = 18f;
    [SerializeField] private Transform inlet; // the filler on the bus's side (FuelInlet)

    // The pump's nozzle: on the pump, in someone's hands, or in the filler.
    public enum NozzleState : byte { AtPump, InHand, InTank }
    private readonly NetworkVariable<byte> nozzle = new NetworkVariable<byte>(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<ulong> nozzleHolder = new NetworkVariable<ulong>(ulong.MaxValue, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<Vector3> hoseAnchor = new NetworkVariable<Vector3>(Vector3.zero, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<bool> pumping = new NetworkVariable<bool>(false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private float pumped;          // server: litres in this time the nozzle is in
    private float pumpedFrom;      // server: the level when it went in
    private float pushTimer;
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
    private bool delivery;         // server: this fill is the roadside van, not a pump
    private TireSystem tires;

    public float Capacity => TankLiters;
    // The tank of the bus in service (BusCatalog), or this one's own.
    private Vehicle owner;
    private float TankLiters => (owner != null || TryGetComponent(out owner)) ? owner.Spec.tankLiters : capacityLiters;
    public float Liters => Mathf.Max(0f, liters.Value);
    public float Share => liters.Value < 0f ? startShare : Liters / TankLiters;
    public bool Empty => liters.Value >= 0f && liters.Value <= 0.01f;
    public bool Filling => fillingUntil.Value > Now || pumping.Value;
    public NozzleState Nozzle => (NozzleState)nozzle.Value;
    public ulong NozzleHolder => nozzleHolder.Value;
    public Vector3 HoseAnchor => hoseAnchor.Value;
    public float HoseLength => hoseLength;
    public Transform Inlet => inlet != null ? inlet : transform;
    public bool HeldByLocalPlayer => Nozzle == NozzleState.InHand && NetworkManager != null && nozzleHolder.Value == NetworkManager.LocalClientId;
    public float FillSecondsLeft => Mathf.Max(0f, (float)(fillingUntil.Value - Now));
    public float PricePerLiter => pricePerLiter;
    public float LitersToFill => Mathf.Max(0f, TankLiters - Liters);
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
            liters.Value = TankLiters * startShare;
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
        if (IsServer)
            UpdateNozzle();
        if (!IsOwner || !vehicle.EngineRunning)
            return;

        float dt = Time.fixedDeltaTime;
        float kw = Mathf.Max(0f, vehicle.EnginePowerKw);
        float load = Mathf.Clamp01(vehicle.EngineLoad);
        float rpm = vehicle.EngineRpm;
        float gramsPerKwh = bestGramsPerKwh * (1f + 0.35f * (1f - load) * (1f - load))
                                            * (1f + 0.18f * Mathf.InverseLerp(1400f, 2000f, rpm))
                                            * (1f + 0.1f * Mathf.InverseLerp(1000f, 700f, rpm));
        float litersPerHour = (idleLitersPerHour * Mathf.Max(0.5f, rpm / Mathf.Max(1f, vehicle.IdleRpm)) + kw * gramsPerKwh / 835f) * consumptionScale
                              * vehicle.Spec.fuelUse; // the bus's own thirst (BusCatalog)
        if (exact < 0f)
            exact = Mathf.Max(0f, liters.Value);
        exact = Mathf.Max(0f, exact - litersPerHour / 3600f * dt);

        float kmh = Mathf.Abs(vehicle.ForwardSpeed) * 3.6f;
        float per100 = kmh > 7f ? litersPerHour / kmh * 100f : smoothedPer100;
        smoothedPer100 = Mathf.Lerp(smoothedPer100, per100, 1f - Mathf.Exp(-dt / 1.5f));

        if (Mathf.Abs(liters.Value - exact) > 0.05f || (exact <= 0.01f && liters.Value > 0.01f))
            liters.Value = exact;
        if (!warnedLow && exact < TankLiters * 0.15f)
        {
            warnedLow = true;
            TripHud.Toast("Yakıt azaldı! Otogarda ya da mola tesisinde pompadan yakıt al (E).");
        }
    }

    // --- Filling up (server) ---

    // E at the pump ('anchor': where its hose comes out): takes the nozzle, or hangs it back.
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void PumpServerRpc(Vector3 anchor, RpcParams rpcParams = default)
    {
        ulong sender = rpcParams.Receive.SenderClientId;
        switch (Nozzle)
        {
            case NozzleState.AtPump:
                if (fillingUntil.Value > 0)
                    return; // the fuel van is on its way
                if (!InReach(anchor))
                {
                    ToastClientRpc("Otobüsü pompanın yanına getir.");
                    return;
                }
                hoseAnchor.Value = anchor;
                nozzleHolder.Value = sender;
                nozzle.Value = (byte)NozzleState.InHand;
                ToastClientRpc("Tabancayı aldın - otobüsün yakıt kapağına götür (E).");
                break;
            case NozzleState.InHand:
                if (nozzleHolder.Value != sender)
                    return;
                HangUp("Tabanca yerine asıldı.");
                break;
            case NozzleState.InTank:
                ToastClientRpc("Önce tabancayı depodan çıkar.");
                break;
        }
    }

    // E at the bus's filler: the nozzle in (filling from then on), or out into the hands again.
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void InletServerRpc(RpcParams rpcParams = default)
    {
        ulong sender = rpcParams.Receive.SenderClientId;
        if (Nozzle == NozzleState.InHand && nozzleHolder.Value == sender)
        {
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
            nozzle.Value = (byte)NozzleState.InTank;
            pumped = 0f;
            pumpedFrom = Liters;
            pumping.Value = true;
            ToastClientRpc($"Yakıt dolduruluyor... ({LitersToFill:0} L)");
        }
        else if (Nozzle == NozzleState.InTank)
        {
            Bill();
            nozzleHolder.Value = sender;
            nozzle.Value = (byte)NozzleState.InHand;
        }
    }

    // The nozzle back on the pump (whatever was pumped paid for).
    private void HangUp(string message)
    {
        Bill();
        nozzle.Value = (byte)NozzleState.AtPump;
        nozzleHolder.Value = ulong.MaxValue;
        if (message != null)
            ToastClientRpc(message);
    }

    private void Bill()
    {
        pumping.Value = false;
        if (pumped < 0.5f)
            return;
        int cost = Mathf.RoundToInt(pumped * pricePerLiter);
        TripManager.Instance?.ServerAddFuelCost(cost);
        ToastClientRpc($"Yakıt alındı: {pumped:0} L - {cost} TL.");
        pumped = 0f;
    }

    // Server, every physics step: the hose's reach, the bus moving off, the tank filling.
    private void UpdateNozzle()
    {
        if (Nozzle == NozzleState.InHand)
        {
            NetworkClient holder = NetworkManager.ConnectedClients.TryGetValue(nozzleHolder.Value, out NetworkClient client) ? client : null;
            if (holder == null || holder.PlayerObject == null)
                HangUp(null);
            else if (Flat(holder.PlayerObject.transform.position - hoseAnchor.Value).magnitude > hoseLength + 0.5f)
                HangUp("Hortum yetmedi - tabanca pompaya geri döndü.");
            return;
        }
        if (Nozzle != NozzleState.InTank)
            return;
        if (Mathf.Abs(vehicle.ForwardSpeed) > 1f || (Inlet.position - hoseAnchor.Value).magnitude > hoseLength + 1f)
        {
            HangUp("Otobüs hareket etti - tabanca depodan çekildi, pompaya döndü.");
            return;
        }
        if (!pumping.Value)
            return;
        float room = TankLiters - pumpedFrom - pumped;
        pumped += Mathf.Min(room, pumpLitersPerSecond * Time.fixedDeltaTime);
        pushTimer -= Time.fixedDeltaTime;
        bool full = TankLiters - pumpedFrom - pumped < 0.05f;
        if (pushTimer <= 0f || full)
        {
            pushTimer = 0.25f;
            SetOwnerRpc(Mathf.Min(TankLiters, pumpedFrom + pumped));
        }
        if (full)
        {
            pumping.Value = false;
            ToastClientRpc("Depo doldu - tabancayı çıkar (E), pompaya as.");
        }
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
        SetOwnerRpc(Mathf.Clamp(value, 0f, TankLiters));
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
            SetOwnerRpc(Mathf.Min(TankLiters, Liters + deliveryLiters));
            ToastClientRpc($"Yakıt yardımı geldi: {deliveryLiters:0} L - {fee} TL. En yakın pompada depoyu doldur.");
            return;
        }
        fillingUntil.Value = 0; // only the van fills on a timer
    }

    [Rpc(SendTo.Owner)]
    private void SetOwnerRpc(float value)
    {
        exact = value;
        liters.Value = value;
        warnedLow = value < TankLiters * 0.15f;
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void ToastClientRpc(string message) => TripHud.Toast(message);
}
