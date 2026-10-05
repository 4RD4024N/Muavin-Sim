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
        SummonCarHatch,
        SummonCarCoupe,
        SummonCarRally,
    }

    public static DevCommands Instance { get; private set; }

    private void Awake() => Instance = this;

    public void Run(Command command) => RunServerRpc((byte)command);

    [Rpc(SendTo.Server)]
    private void RunServerRpc(byte command, RpcParams rpcParams = default)
    {
        Vehicle bus = FindBus();
        ulong sender = rpcParams.Receive.SenderClientId;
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
                // The vehicle the asker drives (a car too), else the bus.
                Vehicle tuned = Vehicle.All.Find(v => v != null && v.IsOccupied && v.DriverClientId == sender) ?? bus;
                if (tuned == null)
                {
                    done = "yapılamadı (bulunamadı)";
                    break;
                }
                int step = (Command)command == Command.PowerUp ? 100 : -100;
                tuned.ServerDevAddPower(step, step);
                string what = tuned.IsCar ? tuned.Car.Spec.Name : "Otobüs";
                done = $"{what}: {tuned.Horsepower:0} hp ({tuned.ExtraHp:+0;-0;0}), tork {tuned.ExtraTorque:+0;-0;0} Nm";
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
            case Command.SummonCarHatch:
            case Command.SummonCarCoupe:
            case Command.SummonCarRally:
                string id = (Command)command == Command.SummonCarHatch ? "Car_Hatch" : (Command)command == Command.SummonCarCoupe ? "Car_Coupe" : "Car_Rally";
                done = SummonCar(id, rpcParams.Receive.SenderClientId);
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

    // The car, in front of the player who asked (5 m ahead, facing where they look) - to get
    // in with E. Not inside a bus, not one somebody drives.
    private static string SummonCar(string id, ulong clientId)
    {
        Car car = System.Array.Find(FindObjectsByType<Car>(), c => c.Id == id);
        PlayerController player = PlayerController.OfClient(clientId);
        if (car == null || player == null)
            return "yapılamadı (bulunamadı)";
        string name = car.Spec.Name;
        if (car.TryGetComponent(out Vehicle vehicle) && vehicle.IsOccupied)
            return $"{name} şu an sürülüyor";
        Vector3 forward = Vector3.ProjectOnPlane(player.transform.forward, Vector3.up);
        forward = forward.sqrMagnitude > 0.01f ? forward.normalized : Vector3.forward;
        Vector3 spot = player.transform.position + forward * 5f;
        float best = float.MaxValue;
        Vector3 ground = Vector3.zero;
        foreach (RaycastHit hit in Physics.RaycastAll(spot + Vector3.up * 4f, Vector3.down, 12f, ~0, QueryTriggerInteraction.Ignore))
        {
            if (hit.distance >= best || hit.collider.GetComponentInParent<PlayerController>() != null || hit.collider.GetComponentInParent<Car>() == car)
                continue;
            best = hit.distance;
            ground = hit.point;
            if (hit.collider.GetComponentInParent<Vehicle>() != null)
                ground = Vector3.positiveInfinity; // a bus there: the roof or its cabin
        }
        if (best == float.MaxValue)
            return $"{name} getirilemedi (önünde zemin yok)";
        if (float.IsInfinity(ground.x))
            return $"{name} getirilemedi (otobüsün dışında, boş bir yerde çağır)";
        car.ServerPark(ground + Vector3.up * 0.1f, Quaternion.LookRotation(forward, Vector3.up) * Quaternion.Euler(0f, 90f, 0f)); // its front (-X) ahead
        return $"{name} önüne getirildi - binmek için E";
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
