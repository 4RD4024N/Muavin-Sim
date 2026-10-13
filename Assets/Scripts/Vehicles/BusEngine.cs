using Unity.Netcode;
using UnityEngine;

// The bus's engine. It wears with the distance driven - more when it's revved past its rated
// rpm or hauling a heavy load - and the more worn, the likelier it breaks down:
//   - a clogged fuel filter: it loses power (half the pull, a low top speed);
//   - a snapped belt: it overheats and stops - the bus can't move.
// Either one is fixed at the engine itself: stop, lift the engine cover at the back (E,
// BusHatches), then E at the engine (EngineAccess) - a while working on it, and the part goes on
// the trip report. With nothing wrong, the same gets it serviced, wearing it back to new.
[RequireComponent(typeof(Vehicle))]
public class BusEngine : NetworkBehaviour
{
    public enum Fault : byte { None, LowPower, Stalled }

    [SerializeField] private float wearOutKm = 120f;
    [SerializeField] private float freshFaultPerKm = 0.0005f;
    [SerializeField] private float wornFaultPerKm = 0.12f;
    [SerializeField] private float lowPowerShare = 0.45f;
    [SerializeField] private float lowPowerTopKmh = 45f;
    [SerializeField] private float repairSeconds = 20f;
    [SerializeField] private float serviceSeconds = 12f;
    [SerializeField] private int filterPrice = 300;
    [SerializeField] private int beltPrice = 500;
    [SerializeField] private int servicePrice = 350;

    private readonly NetworkVariable<byte> fault = new NetworkVariable<byte>(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<byte> healthPercent = new NetworkVariable<byte>(100, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<double> workUntil = new NetworkVariable<double>(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    private Vehicle vehicle;
    private float health = 1f; // server
    // How much less often this bus breaks down than Bus_Big (BusCatalog).
    private float Reliability => vehicle != null ? vehicle.Spec.reliability : 1f;

    public Fault CurrentFault => (Fault)fault.Value;
    public bool Stalled => CurrentFault == Fault.Stalled;
    public float Health => healthPercent.Value / 100f;
    public bool Working => workUntil.Value > Now;
    public float WorkSecondsLeft => Mathf.Max(0f, (float)(workUntil.Value - Now));
    // What the drivetrain gets of the throttle, and the top speed it can reach.
    public float PowerShare => CurrentFault == Fault.LowPower ? lowPowerShare : 1f;
    public float TopSpeedCap => CurrentFault == Fault.LowPower ? lowPowerTopKmh / 3.6f : float.MaxValue;

    private static double Now => NetworkManager.Singleton != null ? NetworkManager.Singleton.ServerTime.Time : Time.timeAsDouble;

    private void Awake() => vehicle = GetComponent<Vehicle>();

    private void FixedUpdate()
    {
        if (!IsServer || !IsSpawned)
            return;

        if (workUntil.Value > 0 && Now >= workUntil.Value)
            FinishWork();

        float km = Mathf.Abs(vehicle.ForwardSpeed) * Time.fixedDeltaTime / 1000f;
        if (km <= 0f || Stalled)
            return;
        float rpm = vehicle.EngineRpm;
        float strain = 1f + Mathf.Clamp01((rpm - 1900f) / 150f) * 2f               // past rated rpm
                       + Mathf.Clamp01((vehicle.TotalMass - 12000f) / 6000f) * 0.5f; // heavy
        health = Mathf.Max(0f, health - km / wearOutKm * strain);
        byte percent = (byte)Mathf.RoundToInt(health * 100f);
        if (healthPercent.Value != percent)
            healthPercent.Value = percent;

        if (CurrentFault != Fault.None)
            return;
        float worn = 1f - health;
        float perKm = Mathf.Lerp(freshFaultPerKm, wornFaultPerKm, worn * worn) * strain / Mathf.Max(0.2f, Reliability)
                      * Company.FaultFactor(vehicle.Spec.id); // and a bus worn over the trips (the host's fleet) more
        if (Random.value < perKm * km)
            Break(Random.value < 0.55f ? Fault.LowPower : Fault.Stalled);
    }

    // Dev tools (P): straight to a fault, or fixed and freshly serviced.
    public void ServerDevSetFault(Fault kind)
    {
        workUntil.Value = 0;
        if (kind == Fault.None)
        {
            health = 1f;
            healthPercent.Value = 100;
            fault.Value = (byte)Fault.None;
            return;
        }
        Break(kind);
    }

    private void Break(Fault kind)
    {
        fault.Value = (byte)kind;
        ToastClientRpc(kind == Fault.Stalled
            ? "MOTOR DURDU! V kayışı koptu, motor hararet yaptı. Sağa çek, arkadaki motor kapağını aç (E), motora bak (E)."
            : "MOTOR ARIZASI: yakıt filtresi tıkandı, motor güç kaybediyor. Durup arkadaki motor kapağından tamir et (E).");
    }

    // From EngineAccess: start fixing (or servicing) it - the cover up and the bus standing.
    [Rpc(SendTo.Server)]
    public void WorkServerRpc()
    {
        if (Working)
            return;
        if (BusHatches.Instance != null && !BusHatches.Instance.EngineOpen)
        {
            ToastClientRpc("Önce motor kapağını aç (E).");
            return;
        }
        if (Mathf.Abs(vehicle.ForwardSpeed) > 0.5f)
        {
            ToastClientRpc("Motora bakmak için otobüs durmalı.");
            return;
        }
        bool repair = CurrentFault != Fault.None;
        float seconds = repair ? repairSeconds : serviceSeconds;
        workUntil.Value = Now + seconds;
        ToastClientRpc(repair ? $"Motor tamir ediliyor ({seconds:0} sn)..." : $"Motor bakımı yapılıyor: yağ, filtre, kayışlar ({seconds:0} sn)...");
    }

    private void FinishWork()
    {
        workUntil.Value = 0;
        int cost;
        string what;
        if (CurrentFault == Fault.None)
        {
            cost = servicePrice;
            what = "Motor bakımı yapıldı";
            health = 1f;
        }
        else
        {
            cost = CurrentFault == Fault.Stalled ? beltPrice : filterPrice;
            what = CurrentFault == Fault.Stalled ? "Yeni kayış takıldı, motor soğudu" : "Yakıt filtresi değişti";
            health = Mathf.Max(health, 0.5f);
            fault.Value = (byte)Fault.None;
        }
        healthPercent.Value = (byte)Mathf.RoundToInt(health * 100f);
        TripManager.Instance?.ServerAddRepairCost(cost);
        ToastClientRpc($"{what}: {cost} TL. Motor kapağını kapatmayı unutma.");
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void ToastClientRpc(string message) => TripHud.Toast(message);
}
