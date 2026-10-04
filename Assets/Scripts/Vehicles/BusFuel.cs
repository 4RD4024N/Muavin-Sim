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
// An electric bus (BusCatalog.Spec.electric) has a battery instead, in kWh ("Liters" below is
// the store in its own unit): the motor draws its power plus the heating, cooling and lights,
// the brakes and retarder win some back (regeneration), and it's charged the same way at the
// charger next to the pump (FuelPump with charger set) - at half the running cost of diesel,
// but slowly, and slower still above 80%. Its roadside help is a mobile charger.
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

    [Header("Battery (an electric bus)")]
    [SerializeField] private float auxKw = 4f;            // heating, cooling, lights, screens
    [SerializeField] private float motorEfficiency = 0.9f;
    // Game scale on top, as with diesel: ~116 kWh/100 km at a steady 90, like a real e-coach.
    [SerializeField] private float electricScale = 1.6f;
    [SerializeField] private float regenEfficiency = 0.6f; // of what the brakes and retarder take out
    [SerializeField] private float maxRegenKw = 200f;
    [SerializeField] private float pricePerKwh = BusCatalog.ChargePrice;
    // ~2 minutes empty to full against the pump's ~20 s: a top-up fits in boarding, a full
    // charge costs time.
    [SerializeField] private float chargeKwhPerSecond = 3f;
    [SerializeField, Range(0f, 1f)] private float taperFrom = 0.8f; // above this share the charger slows...
    [SerializeField, Range(0f, 1f)] private float taperTo = 0.3f;   // ...to this much of its rate at full
    [SerializeField] private float chargeDeliverySeconds = 80f;
    [SerializeField] private float chargeDeliveryKwh = 50f;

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
    private float lastSpeed;       // owner: for the energy braking takes out
    private bool regenerating;     // owner

    public float Capacity => TankLiters;
    // The tank (or battery) of the bus in service (BusCatalog), or this one's own.
    private Vehicle owner;
    private Vehicle Owner => owner != null || TryGetComponent(out owner) ? owner : null;
    private float TankLiters => Owner != null ? owner.Spec.tankLiters : capacityLiters;
    public bool Electric => Owner != null && owner.Spec.electric;
    public string Unit => Electric ? "kWh" : "L";
    public bool Regenerating => IsOwner && regenerating;
    public float Liters => Mathf.Max(0f, liters.Value);
    public float Share => liters.Value < 0f ? startShare : Liters / TankLiters;
    public bool Empty => liters.Value >= 0f && liters.Value <= 0.01f;
    public bool Filling => fillingUntil.Value > Now || pumping.Value;
    public NozzleState Nozzle => (NozzleState)nozzle.Value;
    public ulong NozzleHolder => nozzleHolder.Value;
    // Where the hose comes out of the pump (zero: none) - in route space over the network.
    public Vector3 HoseAnchor => hoseAnchor.Value == Vector3.zero ? Vector3.zero : WorldOrigin.ToWorld(hoseAnchor.Value);
    public float HoseLength => hoseLength;
    public Transform Inlet => inlet != null ? inlet : transform;
    public bool HeldByLocalPlayer => Nozzle == NozzleState.InHand && NetworkManager != null && nozzleHolder.Value == NetworkManager.LocalClientId;
    public float FillSecondsLeft => Mathf.Max(0f, (float)(fillingUntil.Value - Now));
    public float PricePerUnit => Electric ? pricePerKwh : pricePerLiter;
    public float LitersToFill => Mathf.Max(0f, TankLiters - Liters);
    // How long filling up from here takes: the pump's steady flow, or the charger tapering off.
    public float SecondsToFill
    {
        get
        {
            if (!Electric)
                return LitersToFill / pumpLitersPerSecond;
            float seconds = 0f;
            for (float level = Liters; level < TankLiters - 0.05f;)
            {
                float step = Mathf.Min(1f, TankLiters - level);
                seconds += step / FillRate(level);
                level += step;
            }
            return seconds;
        }
    }
    // Units a second at this level: the pump's flow, or the charger's (slower above taperFrom).
    private float FillRate(float level)
    {
        if (!Electric)
            return pumpLitersPerSecond;
        float share = level / Mathf.Max(1f, TankLiters);
        return chargeKwhPerSecond * Mathf.Lerp(1f, taperTo, Mathf.InverseLerp(taperFrom, 1f, share));
    }
    // What the pump's handle is called here.
    public string HandleName => Electric ? "Şarj fişi" : "Tabanca";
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
        if (keyboard == null || !keyboard.lKey.wasPressedThisFrame || UiFocus.GameInputBlocked || (tires != null && tires.AnyFlat) || !LocalPlayerNear())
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
        float litersPerHour = Electric ? KwhPerHour(kw, load, dt) : DieselLitersPerHour(kw, load);
        if (exact < 0f)
            exact = Mathf.Max(0f, liters.Value);
        exact = Mathf.Clamp(exact - litersPerHour / 3600f * dt, 0f, TankLiters);

        float kmh = Mathf.Abs(vehicle.ForwardSpeed) * 3.6f;
        float per100 = kmh > 7f ? litersPerHour / kmh * 100f : smoothedPer100;
        smoothedPer100 = Mathf.Lerp(smoothedPer100, per100, 1f - Mathf.Exp(-dt / 1.5f));

        if (Mathf.Abs(liters.Value - exact) > 0.05f || (exact <= 0.01f && liters.Value > 0.01f))
            liters.Value = exact;
        if (!warnedLow && exact < TankLiters * 0.15f)
        {
            warnedLow = true;
            TripHud.Toast(Electric
                ? "Batarya azaldı! Otogarda ya da mola tesisinde şarj ünitesinden şarj et (E)."
                : "Yakıt azaldı! Otogarda ya da mola tesisinde pompadan yakıt al (E).");
        }
    }

    private float DieselLitersPerHour(float kw, float load)
    {
        float rpm = vehicle.EngineRpm;
        float gramsPerKwh = bestGramsPerKwh * (1f + 0.35f * (1f - load) * (1f - load))
                                            * (1f + 0.18f * Mathf.InverseLerp(1400f, 2000f, rpm))
                                            * (1f + 0.1f * Mathf.InverseLerp(1000f, 700f, rpm));
        return (idleLitersPerHour * Mathf.Max(0.5f, rpm / Mathf.Max(1f, vehicle.IdleRpm)) + kw * gramsPerKwh / 835f) * consumptionScale
               * vehicle.Spec.fuelUse // the bus's own thirst (BusCatalog)
               * vehicle.Mods.FuelFactor; // and a tuned engine's
    }

    // The battery's draw: the motor's power (none standing - a motor doesn't idle) and the
    // auxiliaries, less what braking wins back - a share of the kinetic energy the brakes and
    // retarder take out. Negative while regenerating.
    private float KwhPerHour(float kw, float load, float dt)
    {
        float drive = kw * Mathf.Clamp01(load / 0.05f);
        float draw = (auxKw + drive / motorEfficiency) * electricScale * vehicle.Spec.fuelUse * vehicle.Mods.FuelFactor;
        float speed = Mathf.Abs(vehicle.ForwardSpeed);
        float decel = (lastSpeed - speed) / Mathf.Max(0.0001f, dt);
        lastSpeed = speed;
        regenerating = (vehicle.BrakeAmount > 0.02f || vehicle.RetarderEngaged) && decel > 0f && speed > 1.5f;
        if (regenerating)
            draw -= Mathf.Min(maxRegenKw, vehicle.TotalMass * decel * speed / 1000f) * regenEfficiency;
        return draw;
    }

    // --- Filling up (server) ---

    // E at the pump or the charger ('anchor': where its hose or cable comes out): takes the
    // nozzle or plug, or hangs it back. A diesel bus can't use the charger, nor an electric one
    // the pump.
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void PumpServerRpc(Vector3 anchorInRoute, bool charger, RpcParams rpcParams = default)
    {
        Vector3 anchor = WorldOrigin.ToWorld(anchorInRoute);
        ulong sender = rpcParams.Receive.SenderClientId;
        if (charger != Electric)
        {
            ToastClientRpc(Electric ? "Bu otobüs elektrikli - yanındaki şarj ünitesini kullan." : "Bu otobüs dizel - şarj ünitesi değil, pompayı kullan.");
            return;
        }
        switch (Nozzle)
        {
            case NozzleState.AtPump:
                if (fillingUntil.Value > 0)
                    return; // the roadside help is on its way
                if (!InReach(anchor))
                {
                    ToastClientRpc(Electric ? "Otobüsü şarj ünitesinin yanına getir." : "Otobüsü pompanın yanına getir.");
                    return;
                }
                hoseAnchor.Value = anchorInRoute;
                nozzleHolder.Value = sender;
                nozzle.Value = (byte)NozzleState.InHand;
                ToastClientRpc(Electric ? "Şarj fişini aldın - otobüsün şarj soketine götür (E)." : "Tabancayı aldın - otobüsün yakıt kapağına götür (E).");
                break;
            case NozzleState.InHand:
                if (nozzleHolder.Value != sender)
                    return;
                HangUp(Electric ? "Şarj fişi yerine asıldı." : "Tabanca yerine asıldı.");
                break;
            case NozzleState.InTank:
                ToastClientRpc(Electric ? "Önce şarj fişini soketten çıkar." : "Önce tabancayı depodan çıkar.");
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
                ToastClientRpc(Electric ? "Şarj için dur." : "Yakıt almak için dur.");
                return;
            }
            if (LitersToFill < 1f)
            {
                ToastClientRpc(Electric ? "Batarya zaten dolu." : "Depo zaten dolu.");
                return;
            }
            nozzle.Value = (byte)NozzleState.InTank;
            pumped = 0f;
            pumpedFrom = Liters;
            pumping.Value = true;
            ToastClientRpc(Electric
                ? $"Şarj oluyor... ({LitersToFill:0} kWh, tam dolması ~{SecondsToFill:0} sn)"
                : $"Yakıt dolduruluyor... ({LitersToFill:0} L)");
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
        int cost = Mathf.RoundToInt(pumped * PricePerUnit);
        TripManager.Instance?.ServerAddFuelCost(cost);
        ToastClientRpc(Electric ? $"Şarj edildi: {pumped:0} kWh - {cost} TL." : $"Yakıt alındı: {pumped:0} L - {cost} TL.");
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
            else if (Flat(holder.PlayerObject.transform.position - HoseAnchor).magnitude > hoseLength + 0.5f)
                HangUp(Electric ? "Kablo yetmedi - şarj fişi üniteye geri döndü." : "Hortum yetmedi - tabanca pompaya geri döndü.");
            return;
        }
        if (Nozzle != NozzleState.InTank)
            return;
        if (Mathf.Abs(vehicle.ForwardSpeed) > 1f || (Inlet.position - HoseAnchor).magnitude > hoseLength + 1f)
        {
            HangUp(Electric ? "Otobüs hareket etti - şarj fişi soketten çekildi, üniteye döndü." : "Otobüs hareket etti - tabanca depodan çekildi, pompaya döndü.");
            return;
        }
        if (!pumping.Value)
            return;
        float room = TankLiters - pumpedFrom - pumped;
        pumped += Mathf.Min(room, FillRate(pumpedFrom + pumped) * Time.fixedDeltaTime);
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
            ToastClientRpc(Electric ? "Batarya doldu - şarj fişini çıkar (E), üniteye as." : "Depo doldu - tabancayı çıkar (E), pompaya as.");
        }
    }

    // The roadside help: a fuel van, or for an electric bus a mobile charger (slower, smaller).
    private float DeliverySeconds => Electric ? chargeDeliverySeconds : deliverySeconds;
    private float DeliveryAmount => Electric ? chargeDeliveryKwh : deliveryLiters;

    [Rpc(SendTo.Server)]
    private void DeliveryServerRpc()
    {
        if (!Empty || Filling)
            return;
        delivery = true;
        deliveryFlag.Value = true;
        fillingUntil.Value = Now + DeliverySeconds;
        ToastClientRpc(Electric
            ? $"Mobil şarj aracı çağrıldı: {DeliveryAmount:0} kWh şarj edecek, ~{DeliverySeconds:0} sn."
            : $"Yakıt yardımı çağrıldı: {DeliveryAmount:0} L getiriyorlar, ~{DeliverySeconds:0} sn.");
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
            int fee = deliveryFee + Mathf.RoundToInt(DeliveryAmount * PricePerUnit * deliveryPriceFactor);
            TripManager.Instance?.ServerAddFuelCost(fee);
            SetOwnerRpc(Mathf.Min(TankLiters, Liters + DeliveryAmount));
            ToastClientRpc(Electric
                ? $"Mobil şarj tamam: {DeliveryAmount:0} kWh - {fee} TL. En yakın şarj ünitesinde bataryayı doldur."
                : $"Yakıt yardımı geldi: {DeliveryAmount:0} L - {fee} TL. En yakın pompada depoyu doldur.");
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
