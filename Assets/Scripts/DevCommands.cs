using Unity.Netcode;
using UnityEngine;

// Developer shortcuts from the P menu (SettingsMenu) for things the server runs: the bus's
// engine, tires, refreshments, its place on the route, the tachograph and the police. Any
// peer may ask; the server does it and tells everyone. (Weather and time are WorldEnvironment's,
// money and level are each machine's own - CareerProgress.)
public class DevCommands : NetworkBehaviour
{
    public enum Command : byte
    {
        RepairEngine,
        BreakEngine,
        NewTires,
        BurstTire,
        Restock,
        BusToStart,
        ResetTachograph,
        PoliceAhead,
        FillFuel,
        EmptyFuel,
        PowerDown,
        PowerUp,
        AccidentAhead,
        BreakdownAhead,
        RoadsideStopAhead,
        LosePassenger,
        SkipAhead,
        OtherRoute,
        PassengerTrouble,
        TollAhead,
    }

    public static DevCommands Instance { get; private set; }

    private void Awake() => Instance = this;

    public void Run(Command command) => RunServerRpc((byte)command);

    [Rpc(SendTo.Server)]
    private void RunServerRpc(byte command)
    {
        Vehicle bus = FindBus();
        string done;
        switch ((Command)command)
        {
            case Command.RepairEngine:
                done = Do(bus != null ? bus.GetComponent<BusEngine>() : null, e => e.ServerDevSetFault(BusEngine.Fault.None), "Motor onarıldı, bakımlı");
                break;
            case Command.BreakEngine:
                done = Do(bus != null ? bus.GetComponent<BusEngine>() : null, e => e.ServerDevSetFault(BusEngine.Fault.Stalled), "Motor bozuldu (kayış koptu)");
                break;
            case Command.NewTires:
                done = Do(bus != null ? bus.GetComponent<TireSystem>() : null, t => t.ServerDevNewTires(), "Bütün lastikler yenilendi");
                break;
            case Command.BurstTire:
                done = Do(bus != null ? bus.GetComponent<TireSystem>() : null, t => t.ServerDevBurst(), "Bir lastik patlatıldı");
                break;
            case Command.Restock:
                done = Do(bus != null ? bus.GetComponent<RefreshmentStock>() : null, s =>
                {
                    s.ServerRestock(out _);
                    s.ServerRefillCounter();
                }, "İkram deposu ve tezgâh dolduruldu");
                break;
            case Command.BusToStart:
                done = Do(TripManager.Instance, t => t.ServerDevBusToStart(), "Otobüs başlangıç otogarına alındı");
                break;
            case Command.ResetTachograph:
                done = Do(Tachograph.Instance, t => t.ServerNewDay(), "Takograf sıfırlandı (yeni gün)");
                break;
            case Command.PoliceAhead:
                done = Do(TripManager.Instance, t => t.ServerDevPoliceAhead(), "Yolun ilerisine polis çevirmesi kondu");
                break;
            case Command.FillFuel:
                done = Do(bus != null ? bus.GetComponent<BusFuel>() : null, f => f.ServerDevSetLiters(f.Capacity), "Depo dolduruldu");
                break;
            case Command.EmptyFuel:
                done = Do(bus != null ? bus.GetComponent<BusFuel>() : null, f => f.ServerDevSetLiters(0f), "Yakıt bitirildi (L: yakıt yardımı)");
                break;
            case Command.PowerDown:
            case Command.PowerUp:
                if (bus == null)
                {
                    done = "yapılamadı (bulunamadı)";
                    break;
                }
                bus.ServerDevScalePower((Command)command == Command.PowerUp ? 1.25f : 0.8f);
                done = $"Otobüs gücü: %{bus.PowerScale * 100f:0}";
                break;
            case Command.AccidentAhead:
            case Command.BreakdownAhead:
                done = TripManager.Instance != null ? TripManager.Instance.ServerDevIncident((Command)command == Command.AccidentAhead) : "yapılamadı (bulunamadı)";
                break;
            case Command.PassengerTrouble:
                done = TripManager.Instance != null ? TripManager.Instance.ServerDevTrouble() : "yapılamadı (bulunamadı)";
                break;
            case Command.TollAhead:
                done = TripManager.Instance != null ? TripManager.Instance.ServerDevToll() : "yapılamadı (bulunamadı)";
                break;
            case Command.RoadsideStopAhead:
                done = TripManager.Instance != null ? TripManager.Instance.ServerDevRoadsideStop() : "yapılamadı (bulunamadı)";
                break;
            case Command.LosePassenger:
                done = TripManager.Instance != null ? TripManager.Instance.ServerDevLosePassenger() : "yapılamadı (bulunamadı)";
                break;
            case Command.SkipAhead:
                done = TripManager.Instance != null ? TripManager.Instance.ServerDevSkipAhead(10000f) : "yapılamadı (bulunamadı)";
                break;
            case Command.OtherRoute:
                done = TripManager.Instance != null ? TripManager.Instance.ServerDevOtherRoute() : "yapılamadı (bulunamadı)";
                break;
            default:
                return;
        }
        ToastClientRpc("[Dev] " + done);
    }

    private static string Do<T>(T target, System.Action<T> action, string message) where T : Object
    {
        if (target == null)
            return "yapılamadı (bulunamadı)";
        action(target);
        return message;
    }

    private static Vehicle FindBus()
    {
        foreach (Vehicle vehicle in Vehicle.All)
        {
            if (vehicle != null && vehicle.GetComponent<BusEngine>() != null)
                return vehicle;
        }
        return null;
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void ToastClientRpc(string message) => TripHud.Toast(message);
}
