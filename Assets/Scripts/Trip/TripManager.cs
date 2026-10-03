using System.Collections.Generic;
using System.Globalization;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

// The trip loop, run by the server and mirrored to everyone. Every trip runs one of the lines
// along the Ankara - Kırıkkale route, from Ankara's terminal at the route's start (the bus and
// the crew are brought back there - the day between trips): short ones open from the start,
// longer ones as the host's level rises (Line.unlockLevel). The host picks the next line on
// the report.
//   Boarding     - at the terminal: passengers wait by their bags. Load every bag into the
//                  bus's luggage bay and its owner boards; check tickets. There's a departure
//                  time; leaving late costs money, leaving without someone leaves them behind.
//   ToRestStop   - drive; a rest stop appears by the road ahead. Stop next to it with the
//                  doors open.
//   RestStop     - passengers get off for a break and come back when it ends (some late).
//                  Count heads before leaving: anyone not on board is left behind.
//   ToDestination - the same for the destination terminal.
//   Arrived      - everyone gets off and waits beside the bus for their bags: take each out
//                  of the bay (R) and hand it to its owner (E).
//   Finished     - the trip report (money, experience - see CareerProgress); the host starts
//                  the next trip from here.
//
// Passengers and bags come from pools placed in the scene (NpcFollower/Passenger,
// BaggagePickup): every trip picks some, writes their tickets and bag codes, and puts them at
// the terminal; the rest stay hidden. More passengers come as the host's level rises.
//
// On the road: the speed limit is enforced by radars that turn up ahead every so often, and
// the timetable gives an arrival time - on time earns a bonus, late costs per minute. A radar
// only records the offence; a police checkpoint (çevirme) then sets up on the shoulder ahead.
// Pull over by the officer and stop, and the fine is written there; drive past and it's
// doubled plus a fine for not stopping. Speeding gets there sooner but risks all that. The
// tachograph (driving and break times) calls the police out too, and every check reads it.
//
// Stops are placed ahead of the bus along its heading (the road is generated under the bus),
// built on each peer from the replicated position and facing: the BusStop model when there is
// one (placeholder shapes otherwise). Pulling in means lining the bus's front door up with the
// stop's Point_BusDoor - not the bus's center - then stopping with the doors open.
public class TripManager : NetworkBehaviour
{
    public enum Phase : byte { Boarding, ToRestStop, RestStop, ToDestination, Arrived, Finished }
    public enum StopKind : byte { None, RestStop, Destination, Terminal }

    public static TripManager Instance { get; private set; }

    private static readonly string[] WomenNames =
    {
        "Ayşe Yılmaz", "Fatma Demir", "Zeynep Şahin", "Emine Aydın", "Hatice Arslan", "Elif Kılıç",
        "Merve Çetin", "Esra Koç", "Selin Özdemir", "Gülsüm Aksoy", "Derya Yavuz", "Sevgi Erdem",
    };
    private static readonly string[] MenNames =
    {
        "Mehmet Kaya", "Ali Çelik", "Mustafa Yıldız", "Hüseyin Öztürk", "İbrahim Doğan", "Ahmet Aslan",
        "Hasan Kara", "Osman Kurt", "Murat Polat", "Kemal Güneş", "Yusuf Tekin", "Burak Şimşek",
    };

    private static readonly CultureInfo Turkish = new CultureInfo("tr-TR");

    [System.Serializable]
    public struct Line
    {
        public string destination;
        public float length;        // meters of route from the terminal to the destination
        public float restStopAt;    // meters in to the rest stop; 0: no break on this line
        public int fare;            // TL a checked ticket
        public int unlockLevel;
        // How many want to go: this many at level 1, and this many more each level after.
        public float demandBase;
        public float demandPerLevel;
    }

    [Header("Lines")]
    [SerializeField] private string originName = "Ankara";
    [SerializeField] private Line[] lines =
    {
        new Line { destination = "Mamak", length = 8000f, restStopAt = 0f, fare = 250, unlockLevel = 1, demandBase = 6f, demandPerLevel = 1f },
        new Line { destination = "Hasanoğlan", length = 30000f, restStopAt = 16500f, fare = 400, unlockLevel = 2, demandBase = 9f, demandPerLevel = 1.5f },
        new Line { destination = "Elmadağ", length = 38000f, restStopAt = 20000f, fare = 500, unlockLevel = 4, demandBase = 11f, demandPerLevel = 2f },
        new Line { destination = "Kırıkkale", length = 73500f, restStopAt = 40000f, fare = 800, unlockLevel = 6, demandBase = 14f, demandPerLevel = 2.5f },
    };

    [Header("Schedule")]
    [SerializeField] private float boardingSecondsBase = 120f;
    [SerializeField] private float boardingSecondsPerPassenger = 30f;
    [SerializeField] private float restSeconds = 60f;
    [SerializeField] private float unloadSeconds = 180f; // at the destination, to hand out every bag
    [SerializeField] private float restStopDistance = 1500f;  // meters driven from the terminal
    [SerializeField] private float destinationDistance = 1500f; // meters from the rest stop
    [SerializeField] private float stopShowsUpAhead = 250f;

    [Header("Stops")]
    // Prefab made from Assets/Models/stops/BusStop.glb by the scene setup. Its Point_BusDoor is
    // where the bus's front door stops, Point_SignText where the name goes, Point_Waiting_*
    // where passengers stand at the terminal.
    [SerializeField] private GameObject stopModel;
    // Prefab from Assets/Models/stops/RestStop.glb: the rest stop (bus stop model without it).
    // Same Point_BusDoor rule; Point_Stroll_* is where passengers spend the break.
    [SerializeField] private GameObject restStopModel;
    // Prefab from Assets/Models/stops/BusTerminal.glb: the big terminal (otogar) at both ends of
    // a line (the bus stop model without it). Same Point_BusDoor / Point_SignText /
    // Point_Waiting_* markers, plus Point_TireShop where its tire shop stands.
    [SerializeField] private GameObject terminalModel;
    // Assets/Models/stops/TerminalProps.glb: Peron_Sign (Point_Number_Front/Back), Ticket_Office
    // (Point_SignText, its sign lit - Light_OfficeSign) and Bench_Terminal, fronts to -Z - set
    // out on the terminal's platform (AddTerminalProps).
    [SerializeField] private GameObject terminalPropsModel;
    // The rest stop's market counter (Assets/Models/stops/MarketStand.glb, placeholder shapes
    // without it), by the building's door: E buys a supply box for the galley. Front (the
    // customer side) toward the road, local -Z like the stop's.
    [SerializeField] private GameObject marketModel;
    [SerializeField] private Vector3 marketStandLocal = new Vector3(2.7f, 0.18f, 14.2f);
    // The terminals' tire shop (Assets/Models/stops/TireShop.glb, placeholder shapes without
    // it): past the platform's end ahead of the bus, back from the curb, front to the road.
    [SerializeField] private GameObject tireShopModel;
    [SerializeField] private Vector3 tireShopLocal = new Vector3(-13f, 0f, 5f);
    // A diesel pump at the terminals and rest stops (Assets/Models/stops/FuelStation.glb, or a
    // placeholder island): on the curb just behind the parked bus - within the departure
    // radius, so it's reached without leaving - unless the stop model has a Point_FuelPump.
    [SerializeField] private GameObject fuelStationModel;
    [SerializeField] private Vector3 fuelStationLocal = new Vector3(15.5f, 0f, 1.6f); // stop +X is back along the road
    // Turn signals at stops: right when pulling in, left when pulling out - or the passengers
    // (and the report) notice.
    [SerializeField] private float signalCheckDistance = 150f;
    [SerializeField] private float unsignalledPenalty = 6f;
    // Without a road (Q): a stop ahead is this far right of the line the front door is on.
    [SerializeField] private float stopPullOver = 2.5f;
    // The stop's Point_BusDoor sits this far inside the road's right edge (the bus's side 0.2 m
    // off the curb when lined up).
    [SerializeField] private float curbGap = 0.2f;
    // How close the front door has to be to Point_BusDoor: along the road, and out from the curb.
    [SerializeField] private float dockAlongTolerance = 2f;
    [SerializeField] private float dockSideTolerance = 1.5f;

    [Header("Passengers")]
    // Passengers per trip: 2 + the host's level, at least minPassengers - no cap but the bus's
    // seats (and the scene's pool of people).
    [SerializeField] private int minPassengers = 3;
    // Chance of 0, 1, 2 or 3 bags.
    [SerializeField] private float[] bagCountWeights = { 0.15f, 0.45f, 0.3f, 0.1f };

    [Header("Money")]
    [SerializeField] private int farePerTicket = 250;
    [SerializeField] private int latePenaltyPerMinute = 150;
    [SerializeField] private int leftBehindPenalty = 400;
    [SerializeField] private int missedStopPenalty = 200;
    [SerializeField] private int tipPerHappyPassenger = 50; // satisfaction >= 70 at the end
    [SerializeField] private int bagMasterBonusPerBag = 25; // with the Bagaj Ustası skill
    [SerializeField] private int undeliveredBagPenalty = 150;

    [Header("Speed limit and radars")]
    [SerializeField] private float speedLimitKmh = 100f;
    [SerializeField] private float radarToleranceKmh = 5f; // over the limit before it counts
    [SerializeField] private Vector2 radarSpacing = new Vector2(500f, 900f); // meters driven between radars
    [SerializeField] private float radarShowsUpAhead = 300f;
    [SerializeField] private float radarSideOffset = 6f;
    [SerializeField] private int speedingFineBase = 300;
    [SerializeField] private int speedingFinePerKmh = 20; // per km/h over the limit

    [Header("Police checkpoint")]
    // Assets/Models/environment/PoliceCheckpoint.glb (placeholder shapes without it): origin
    // at the police car on the right shoulder, +Z the way traffic goes, +X away from the road.
    // Point_BusStop is where the bus's front door stops, Point_SignText the warning sign's
    // text; Light_* materials flash.
    [SerializeField] private GameObject policeModel;
    // Assets/Models/environment/SpeedRadar.glb: origin at the pole's foot on the right shoulder,
    // +Z the way traffic goes, the camera arm out over -X (the road); its sign faces -Z, the
    // limit at Point_SignText, the flash (Light_Flash) at Point_Flash.
    [SerializeField] private GameObject radarModel;
    private readonly List<(Material material, int property, Color on)> radarFlash = new List<(Material, int, Color)>();
    private float radarFlashUntil;
    // A person (inactive, in the scene) copied to be the checkpoint's officer (PoliceOfficer);
    // the model's own standing Officer is hidden then.
    [SerializeField] private GameObject officerTemplate;
    [SerializeField] private GameObject teaGlassModel; // on the rest stop's tables (RestStopCrowd)
    // Every catalog bus as a network prefab (BusCatalog index; null: no model yet - it borrows
    // the body in service). The scene starts with Bus_Big; the host's bus is swapped in.
    [SerializeField] private GameObject[] busPrefabs = new GameObject[0];
    private bool swappingBus;
    private PoliceOfficer officer;
    [SerializeField] private float policeAfterRadar = 200f;    // meters driven past the radar first
    // At most one checkpoint in this many meters: an offence in between waits for the next one
    // (its fine isn't forgotten) - one at every radar caught was far too many.
    [SerializeField] private float policeMinSpacing = 2000f;
    [SerializeField] private float policeShowsUpAhead = 500f;
    [SerializeField] private float policeShoulderOffset = 1.5f; // car center past the road's right edge
    [SerializeField] private float policeCheckSeconds = 4f;     // stopped by the officer this long
    [SerializeField] private float policeAlongTolerance = 8f;
    [SerializeField] private float policeSideTolerance = 3f;
    [SerializeField] private float policeMissedDistance = 30f;  // front door this far past: drove on
    [SerializeField] private int policeEvasionPenalty = 500;    // on top of the doubled fine

    [Header("Arrival schedule")]
    // The timetable's driving speed over both legs, plus the rest break and some slack.
    [SerializeField] private float plannedAverageKmh = 70f;
    [SerializeField] private float scheduleSlackSeconds = 90f;
    [SerializeField] private int onTimeBonus = 300;
    [SerializeField] private int lateArrivalPenaltyPerMinute = 100;

    // Rules for "departed" / "arrived".
    private const float DepartDistance = 20f;
    private const float PassedStopDistance = 80f;

    private readonly NetworkVariable<byte> phase = new NetworkVariable<byte>(
        (byte)Phase.Boarding, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<double> phaseEndsAt = new NetworkVariable<double>(
        0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<float> distanceToStop = new NetworkVariable<float>(
        0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<Vector3> stopPosition = new NetworkVariable<Vector3>(
        Vector3.zero, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<byte> stopKind = new NetworkVariable<byte>(
        (byte)StopKind.None, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    // The stop's local +Z, away from the road (its Point_BusDoor side, local -Z, faces the bus).
    private readonly NetworkVariable<Vector3> stopFacing = new NetworkVariable<Vector3>(
        Vector3.forward, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<int> leftBehindCount = new NetworkVariable<int>(
        0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    // The radar ahead: where it stands and the road direction it watches (zero = none).
    private readonly NetworkVariable<Vector3> radarPosition = new NetworkVariable<Vector3>(
        Vector3.zero, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<Vector3> radarForward = new NetworkVariable<Vector3>(
        Vector3.zero, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    // The police checkpoint ahead: the car's spot and the road direction (zero = none), and
    // how far the bus's front door still is from where it should stop.
    private readonly NetworkVariable<Vector3> policePosition = new NetworkVariable<Vector3>(
        Vector3.zero, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<Vector3> policeForward = new NetworkVariable<Vector3>(
        Vector3.zero, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<float> policeDistance = new NetworkVariable<float>(
        0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    // Server time the timetable says the bus arrives (0 until it leaves the terminal).
    private readonly NetworkVariable<double> arrivalDue = new NetworkVariable<double>(
        0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<byte> lineIndex = new NetworkVariable<byte>(
        0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<int> tripNumber = new NetworkVariable<int>(
        0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<FixedString64Bytes> originCity = new NetworkVariable<FixedString64Bytes>(
        default, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<FixedString64Bytes> destinationCity = new NetworkVariable<FixedString64Bytes>(
        default, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    // Server-only state.
    private Vehicle vehicle;
    private BusInterior bus;
    private Vector3 departurePoint;   // where "leaving" is measured from
    private Vector3 lastBusPosition;
    private float drivenSinceLastStop;
    private float legLength;
    private Vector3 stopForward;
    private float lateSeconds;
    private int missedStops;
    private float drivenSinceRadar;
    private float nextRadarAfter;
    private int speedingTickets;
    private int speedingFines;
    // Recorded by radars, not yet written by the police.
    private int pendingFine;
    private int pendingTickets;
    private float drivenSinceOffence;
    private float drivenSincePolice = float.MaxValue / 4f; // the first one can come any time
    private float stoppedAtPolice;
    private int policeEvasions;
    private int tachoViolations;
    private int tachoFines;
    private int supplyCosts;
    private int drinkTips; // tips for drinks served, this trip
    private int tireCosts;
    private int fuelCosts;
    private int unsignalled;
    private bool signalledIn;
    private bool signalledOut;
    private int repairCosts;
    private int bagsDelivered;
    private double arrivedAt;
    private float nextDockHint;
    private bool tripStarted;
    // Server: the bus is being brought to the terminal; boarding begins once it's there.
    private bool startPending;
    private double startDeadline;
    private int nextLine;
    private readonly List<NpcFollower> tripFollowers = new List<NpcFollower>();   // on this trip
    private readonly List<NpcFollower> arrivedFollowers = new List<NpcFollower>(); // got off at the destination

    // Local (every peer).
    private GameObject stopVisual;
    private GameObject marketStand;
    private GameObject tireShop;
    private GameObject fuelStation;
    private GameObject radarVisual;
    // Left behind: the stop, radar or checkpoint the bus has moved on from stays where it is
    // until the camera is beyond the draw distance (RouteCulling.Range), then it goes - so it
    // never vanishes in sight (or from under anyone still standing there).
    private readonly List<(GameObject go, Bounds bounds)> retired = new List<(GameObject, Bounds)>();
    private float retireCheck;
    private GameObject policeVisual;
    // Flashing light materials: which color property lights them, and its "on" color.
    private readonly List<(Material material, int property, Color on)> policeLights = new List<(Material, int, Color)>();
    private Vector3 policeBusStopLocal = new Vector3(-2.9f, 0f, -9f);
    private Vector3 policeSignTextLocal = new Vector3(0.5f, 1.9f, -90.05f);
    private static readonly int EmissionColor = Shader.PropertyToID("_EmissionColor");
    private static readonly int GltfEmissive = Shader.PropertyToID("emissiveFactor"); // glTFast's materials

    // The Point_* markers of a stop model (stop space); the placeholder's layout without one.
    private class StopLayout
    {
        public Vector3 door = new Vector3(0f, 0f, -2.2f);
        public Vector3 signText = new Vector3(-5f, 3.1f, -0.07f);
        public Vector3? facadeText;                          // the rest stop's building sign
        public readonly List<Vector3> waiting = new List<Vector3>();
        public readonly List<Vector3> stroll = new List<Vector3>(); // where people spend the break
        public Vector3? tireShop;
        public Vector3? fuelPump;
    }

    private readonly StopLayout busStopLayout = new StopLayout();
    private readonly StopLayout restStopLayout = new StopLayout();
    private readonly StopLayout terminalLayout = new StopLayout();

    private bool UsesRestStopModel(StopKind kind) => kind == StopKind.RestStop && restStopModel != null;
    private bool UsesTerminalModel(StopKind kind) => (kind == StopKind.Terminal || kind == StopKind.Destination) && terminalModel != null;
    private StopLayout LayoutFor(StopKind kind) => UsesRestStopModel(kind) ? restStopLayout : UsesTerminalModel(kind) ? terminalLayout : busStopLayout;
    private GameObject ModelFor(StopKind kind) => UsesRestStopModel(kind) ? restStopModel : UsesTerminalModel(kind) ? terminalModel : stopModel;
    private Vector3 stopDoorLocal => LayoutFor(CurrentStop).door;

    public Phase CurrentPhase => (Phase)phase.Value;
    public StopKind CurrentStop => (StopKind)stopKind.Value;
    public Vector3 StopPosition => stopPosition.Value;
    // Along the road from the bus's front door to the stop's Point_BusDoor (+ = still ahead).
    public float DistanceToStop => distanceToStop.Value;
    public Vector3 StopDoorPoint => StopPoint(stopDoorLocal);
    public int LeftBehind => leftBehindCount.Value;
    public int TripNumber => tripNumber.Value;
    public string OriginName => $"{originCity.Value} Otogarı";
    public string DestinationName => $"{destinationCity.Value} Otogarı";
    public string DestinationCity => destinationCity.Value.ToString();
    public Line[] Lines => lines;
    public Line CurrentLine => lines[Mathf.Clamp(lineIndex.Value, 0, lines.Length - 1)];
    public int CurrentLineIndex => lineIndex.Value;
    public static bool LineUnlocked(Line line) => CareerProgress.Level >= line.unlockLevel;

    // Passengers wanting to go on a line at the host's level (a few more or less each trip).
    // Lines from an older scene have no demand numbers: worked out from their place.
    public static int Demand(Line line, int index)
    {
        float baseline = line.demandBase > 0f ? line.demandBase : 6f + index * 3f;
        float perLevel = line.demandPerLevel > 0f ? line.demandPerLevel : 1f + index * 0.5f;
        float wanted = baseline + perLevel * (CareerProgress.Level - 1);
        return Mathf.Max(1, Mathf.RoundToInt(wanted * Random.Range(0.85f, 1.15f)));
    }
    private int lastDemand;
    public int LastDemand => lastDemand; // the server's, for its report

    private int SeatsInService => vehicle != null ? vehicle.Spec.seats : int.MaxValue;

    // --- The bus in service (GarageMenu) ---

    // The host puts another of their buses into service: between trips, or at the terminal
    // before setting off (the boarding starts over with it - its seats and its bays).
    public bool CanChangeBus(out string why)
    {
        why = null;
        Phase p = CurrentPhase;
        if (p != Phase.Finished && p != Phase.Boarding)
            why = "Otobüs sadece otogarda, sefer başlamadan ya da seferler arasında değiştirilebilir.";
        return why == null;
    }

    public void RequestBus(int index)
    {
        if (IsServer)
            ChangeBus(index);
        else
            ChangeBusServerRpc(index);
    }

    [Rpc(SendTo.Server)]
    private void ChangeBusServerRpc(int index, RpcParams rpcParams = default)
    {
        if (rpcParams.Receive.SenderClientId == NetworkManager.ServerClientId)
            ChangeBus(index);
    }

    // Dev tools: this bus now, whatever the trip's doing (at the terminal before setting off,
    // the boarding starts over with it; on the road it just carries on in the new one).
    public void DevForceBus(int index)
    {
        if (!IsServer || vehicle == null)
            return;
        vehicle.ServerSetBusModel(index);
        Announce($"[Geliştirici] Seferdeki otobüs: {BusCatalog.Get(index).name}.");
        if (CurrentPhase == Phase.Boarding && !startPending)
        {
            nextLine = lineIndex.Value;
            tripNumber.Value--;
            StartTrip(first: false);
        }
    }

    private GameObject BusPrefab(int index) => index >= 0 && index < busPrefabs.Length ? busPrefabs[index] : null;

    // This bus has a body of its own to swap in, and the one in service isn't it.
    private bool NeedsSwap(int index) =>
        vehicle != null && BusPrefab(index) != null && vehicle.BodyModel != BusCatalog.Get(index).model;

    // Server: the bus in service replaced by another catalog bus where it stands - everyone off
    // first (the driver's let go of the wheel, the rest put on the curb by the front door; a
    // player parented to a bus that goes would go with it), the bags and people of the last
    // trip back in their pools, then the old one despawned and the new one spawned in its place.
    private System.Collections.IEnumerator SwapBus(int index, System.Action then)
    {
        swappingBus = true;
        Vehicle old = vehicle;
        BusInterior oldInterior = bus != null ? bus : old.GetComponent<BusInterior>();
        Vector3 position = old.transform.position;
        Quaternion rotation = old.transform.rotation;
        Vector3 curb = oldInterior != null ? oldInterior.FrontDoorWorld + oldInterior.DoorSideWorld * 2.5f + Vector3.up * 0.4f : position + Vector3.up;
        Vector3 along = BusForward;

        old.ServerForceExit();
        float giveUp = Time.time + 4f;
        while (true)
        {
            int n = 0;
            bool anyone = false;
            foreach (PlayerController player in FindObjectsByType<PlayerController>())
            {
                bool aboard = player.transform.IsChildOf(old.transform)
                              || (oldInterior != null && oldInterior.Contains(player.transform.position + Vector3.up * 0.1f));
                if (!aboard)
                    continue;
                anyone = true;
                player.LeaveBusOwnerRpc(curb + along * (n++ * 1.2f));
            }
            if (!anyone || Time.time > giveUp)
                break;
            yield return new WaitForSeconds(0.4f);
        }
        foreach (PlayerController player in FindObjectsByType<PlayerController>())
        {
            if (player.transform.IsChildOf(old.transform))
                player.NetworkObject.TryRemoveParent(); // still aboard: let go of it anyway
        }

        foreach (BaggagePickup bag in BaggagePickup.All)
            bag.ServerPark();
        foreach (NpcFollower follower in FindObjectsByType<NpcFollower>())
        {
            if (follower.IsActive)
                follower.ServerDeactivate();
        }
        tripFollowers.Clear();
        arrivedFollowers.Clear();
        yield return null;

        // The scene's own bus is despawned and kept, switched off (Netcode tells late joiners
        // it's gone; destroying an in-scene object would leave them a ghost of it); a spawned one goes.
        if (old.NetworkObject.IsSceneObject == true)
        {
            old.NetworkObject.Despawn(false);
            old.gameObject.SetActive(false);
            old.gameObject.name = "Bus (parked)";
        }
        else
            old.NetworkObject.Despawn(true);
        GameObject made = Instantiate(BusPrefab(index), position, rotation);
        made.name = "Bus";
        made.GetComponent<NetworkObject>().Spawn();
        vehicle = made.GetComponent<Vehicle>();
        bus = made.GetComponent<BusInterior>();
        vehicle.ServerSetBusModel(index);
        Physics.SyncTransforms();
        Debug.Log($"[Buses] In service: {BusCatalog.Get(index).name} ({vehicle.BodyModel}).");
        yield return null;
        swappingBus = false;
        then?.Invoke();
    }

    private void ChangeBus(int index)
    {
        if (vehicle == null || !CanChangeBus(out string why) || vehicle.BusModel == index)
            return;
        Announce($"Seferdeki otobüs: {BusCatalog.Get(index).name}.");
        if (CurrentPhase == Phase.Boarding && !startPending)
        {
            // Again from the top, the same line and trip (StartTrip swaps the bus in).
            nextLine = lineIndex.Value;
            tripNumber.Value--;
            StartTrip(first: false);
        }
        else if (NeedsSwap(index))
            StartCoroutine(SwapBus(index, null));
        else
            vehicle.ServerSetBusModel(index);
    }

    // Road left to the destination, for the direction signs (0 when not on the way there).
    public float RoadDistanceToDestination => CurrentPhase switch
    {
        Phase.ToRestStop => Mathf.Max(0f, DistanceToStop) + destinationDistance,
        Phase.RestStop => destinationDistance,
        Phase.ToDestination => Mathf.Max(0f, DistanceToStop),
        _ => 0f,
    };
    public float SecondsLeft => phaseEndsAt.Value <= 0 ? 0f : (float)(phaseEndsAt.Value - Now);
    public bool HasArrivalTime => arrivalDue.Value > 0 && CurrentPhase < Phase.Arrived;
    public float ArrivalSecondsLeft => (float)(arrivalDue.Value - Now);
    public bool RadarAhead => radarForward.Value != Vector3.zero;
    public bool PoliceAhead => policeForward.Value != Vector3.zero;
    // Along the road from the bus's front door to where it stops for the police (+ = ahead).
    public float PoliceDistance => policeDistance.Value;
    public static float SpeedLimitKmh => Instance != null ? Instance.speedLimitKmh : 100f;
    public int FarePerTicket => farePerTicket; // the server's (set from the line)

    // Server: a passenger tipped for their drink (Passenger.TryServe).
    public void ServerAddDrinkTip(int amount) => drinkTips += Mathf.Max(0, amount);

    private static double Now => NetworkManager.Singleton != null ? NetworkManager.Singleton.ServerTime.Time : Time.timeAsDouble;

    private void Awake()
    {
        Instance = this;
        ReadStopMarkers(stopModel, busStopLayout);
        ReadStopMarkers(restStopModel, restStopLayout);
        ReadStopMarkers(terminalModel, terminalLayout);
        if (policeModel != null)
        {
            foreach (Transform marker in policeModel.GetComponentsInChildren<Transform>(true))
            {
                if (marker.name == "Point_BusStop")
                    policeBusStopLocal = policeModel.transform.InverseTransformPoint(marker.position);
                else if (marker.name == "Point_SignText")
                    policeSignTextLocal = policeModel.transform.InverseTransformPoint(marker.position);
            }
        }
    }

    private static void ReadStopMarkers(GameObject model, StopLayout layout)
    {
        if (model == null)
            return;
        Transform root = model.transform;
        var waiting = new SortedList<string, Vector3>();
        var stroll = new SortedList<string, Vector3>();
        foreach (Transform marker in root.GetComponentsInChildren<Transform>(true))
        {
            Vector3 local = root.InverseTransformPoint(marker.position);
            if (marker.name == "Point_BusDoor")
                layout.door = local;
            else if (marker.name == "Point_SignText")
                layout.signText = local;
            else if (marker.name == "Point_FacadeText")
                layout.facadeText = local;
            else if (marker.name.StartsWith("Point_Waiting"))
                waiting[marker.name] = local;
            else if (marker.name.StartsWith("Point_Stroll"))
                stroll[marker.name] = local;
            else if (marker.name == "Point_TireShop")
                layout.tireShop = local;
            else if (marker.name == "Point_FuelPump")
                layout.fuelPump = local;
        }
        layout.waiting.AddRange(waiting.Values);
        layout.stroll.AddRange(stroll.Values);
    }

    private Quaternion StopRotation => stopFacing.Value.sqrMagnitude > 0.01f
        ? Quaternion.LookRotation(stopFacing.Value, Vector3.up)
        : Quaternion.identity;

    private Vector3 StopPoint(Vector3 local) => stopPosition.Value + StopRotation * local;

    // Where the i-th passenger waits at the terminal: the model's waiting spots, then a second
    // row just behind them.
    private Vector3 WaitingPoint(int i)
    {
        List<Vector3> waiting = LayoutFor(StopKind.Terminal).waiting;
        if (waiting.Count == 0)
            return StopPoint(new Vector3((i - 5.5f) * 1.1f, 0f, -0.5f));
        Vector3 local = waiting[i % waiting.Count] + new Vector3(0.4f, 0f, 0.8f) * (i / waiting.Count);
        return StopPoint(local);
    }

    public override void OnNetworkSpawn()
    {
        stopKind.OnValueChanged += (_, _) => RebuildStopVisual();
        stopPosition.OnValueChanged += (_, _) => RebuildStopVisual();
        stopFacing.OnValueChanged += (_, _) => RebuildStopVisual();
        RebuildStopVisual();
        radarForward.OnValueChanged += (_, _) => RebuildRadarVisual();
        RebuildRadarVisual();
        policeForward.OnValueChanged += (_, _) => RebuildPoliceVisual();
        policePosition.OnValueChanged += (_, _) => RebuildPoliceVisual();
        RebuildPoliceVisual();

        if (IsServer)
            FindBus();
    }

    public override void OnDestroy()
    {
        if (Instance == this)
            Instance = null;
        if (stopVisual != null)
            Destroy(stopVisual);
        if (marketStand != null)
            Destroy(marketStand);
        if (tireShop != null)
            Destroy(tireShop);
        if (radarVisual != null)
            Destroy(radarVisual);
        if (policeVisual != null)
            Destroy(policeVisual);
        foreach ((GameObject go, Bounds _) in retired)
        {
            if (go != null)
                Destroy(go);
        }
        retired.Clear();
        base.OnDestroy();
    }

    private void Retire(GameObject go)
    {
        Bounds bounds = new Bounds(go.transform.position, Vector3.one);
        foreach (Renderer r in go.GetComponentsInChildren<Renderer>())
            bounds.Encapsulate(r.bounds);
        retired.Add((go, bounds));
    }

    // Every peer, a few times a second: what was left behind and is now beyond the draw
    // distance of this machine's camera goes.
    private void TickRetired()
    {
        retireCheck -= Time.unscaledDeltaTime;
        if (retireCheck > 0f || retired.Count == 0)
            return;
        retireCheck = 0.5f;
        Camera cam = Camera.main;
        if (cam == null)
            return;
        Vector3 eye = cam.transform.position;
        float range = RouteCulling.Range + 50f;
        for (int i = retired.Count - 1; i >= 0; i--)
        {
            (GameObject go, Bounds bounds) = retired[i];
            if (go != null && bounds.SqrDistance(eye) < range * range)
                continue;
            if (go != null)
                Destroy(go);
            retired.RemoveAt(i);
        }
        if (retired.Count == 0 && CurrentStop == StopKind.None)
        {
            RouteBuildings.Instance?.ClearArea(null);
            RoadsideGrass.Instance?.ClearArea(null);
            RouteSigns.Instance?.ClearArea(null);
        }
    }

    private void FindBus()
    {
        vehicle = FindAnyObjectByType<Vehicle>();
        bus = vehicle != null ? vehicle.GetComponent<BusInterior>() : null;
    }

    private void FixedUpdate()
    {
        if (!IsServer || !IsSpawned)
            return;
        if (vehicle == null || bus == null)
        {
            FindBus();
            if (vehicle == null || bus == null)
                return;
        }

        // The first trip starts once the scene's pools are spawned and the bus has settled.
        if (!tripStarted)
        {
            tripStarted = true;
            StartTrip(first: true);
            return;
        }
        if (startPending)
        {
            // Boarding begins once the bus is at the terminal (a client driving it moves it
            // there itself, a moment later).
            RoadGenerator road = RoadGenerator.Instance;
            bool there = road == null || !road.IsFixedRoute || road.ProgressAlong(vehicle.transform.position, out _) < road.StartDistance + 40f;
            if (there || Now > startDeadline)
            {
                startPending = false;
                BeginBoarding();
            }
            lastBusPosition = vehicle.transform.position;
            return;
        }

        Vector3 busPosition = vehicle.transform.position;
        Vector3 step = busPosition - lastBusPosition;
        step.y = 0f;
        lastBusPosition = busPosition;

        switch (CurrentPhase)
        {
            case Phase.Boarding:
                WatchPullOut(busPosition);
                if (Flat(busPosition - departurePoint).magnitude > DepartDistance)
                    Depart(fromTerminal: true);
                break;

            case Phase.ToRestStop:
            case Phase.ToDestination:
                drivenSinceLastStop += step.magnitude;
                drivenSinceRadar += step.magnitude;
                drivenSinceOffence += step.magnitude;
                drivenSincePolice += step.magnitude;
                UpdateDrivingLeg(busPosition);
                UpdateRadar(busPosition);
                UpdatePolice(busPosition);
                break;

            case Phase.RestStop:
                WatchPullOut(busPosition);
                if (Flat(busPosition - departurePoint).magnitude > DepartDistance)
                    Depart(fromTerminal: false);
                break;

            case Phase.Arrived:
                if (AllBagsHandedOut() || Now >= phaseEndsAt.Value)
                    FinishTrip();
                break;
        }
    }

    private static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);

    // Pulling out of a stop: the left signal, at some point once it's rolling.
    private void WatchPullOut(Vector3 busPosition)
    {
        if (bus.Speed > 0.5f && Signalling(Vehicle.Signal.Left))
            signalledOut = true;
    }

    private Vector3 BusForward => Flat(vehicle.transform.TransformDirection(Vector3.left)).normalized; // bus front is local -X

    // --- Starting a trip ---

    // Anyone may ask; the host (or whoever) gets the next trip going from the report, on the
    // line they picked (if the host's level has it open).
    public void RequestNextTrip(int line)
    {
        if (IsServer)
            NextTrip(line);
        else
            NextTripServerRpc(line);
    }

    [Rpc(SendTo.Server)]
    private void NextTripServerRpc(int line) => NextTrip(line);

    private void NextTrip(int line)
    {
        if (CurrentPhase != Phase.Finished || startPending)
            return;
        if (line >= 0 && line < lines.Length && LineUnlocked(lines[line]))
            nextLine = line;
        StartTrip(first: false);
    }

    private void StartTrip(bool first)
    {
        if (vehicle == null || !vehicle.isActiveAndEnabled) // gone, or the parked scene bus after a swap
            vehicle = FindAnyObjectByType<Vehicle>();
        // The host's bus in service - on its own body: swapped in first if it isn't.
        int wanted = Fleet.Active;
        if (swappingBus)
            return;
        if (NeedsSwap(wanted))
        {
            StartCoroutine(SwapBus(wanted, () => StartTrip(first)));
            return;
        }
        vehicle?.ServerSetBusModel(wanted);
        lineIndex.Value = (byte)Mathf.Clamp(nextLine, 0, lines.Length - 1);
        Line line = CurrentLine;
        restStopDistance = line.restStopAt;
        destinationDistance = line.length - line.restStopAt;
        // The bus sets the price too: a luxury coach's tickets cost more (BusCatalog.fareFactor).
        farePerTicket = Mathf.RoundToInt(line.fare * (vehicle != null ? vehicle.Spec.fareFactor : 1f) / 10f) * 10;
        originCity.Value = originName;
        destinationCity.Value = line.destination;
        tripNumber.Value++;

        // Everything from the last trip goes back to the pools.
        foreach (BaggagePickup bag in BaggagePickup.All)
            bag.ServerPark();
        NpcFollower[] pool = FindObjectsByType<NpcFollower>();
        foreach (NpcFollower follower in pool)
        {
            if (follower.IsActive)
                follower.ServerDeactivate();
        }
        tripFollowers.Clear();
        arrivedFollowers.Clear();
        bus.ResetSeats();

        lateSeconds = 0f;
        missedStops = 0;
        speedingTickets = 0;
        speedingFines = 0;
        pendingFine = 0;
        pendingTickets = 0;
        policeEvasions = 0;
        tachoViolations = 0;
        tachoFines = 0;
        supplyCosts = 0;
        drinkTips = 0;
        cabinSaid.Clear();
        tireCosts = 0;
        fuelCosts = 0;
        unsignalled = 0;
        repairCosts = 0;
        ClearPolice();
        // The time between trips is the driver's daily rest.
        Tachograph.Instance?.ServerNewDay();
        bagsDelivered = 0;
        drivenSinceLastStop = 0f;
        leftBehindCount.Value = 0;
        arrivalDue.Value = 0;
        radarForward.Value = Vector3.zero;

        // The bus back to the terminal at the route's start, in its right lane with its side just
        // off the curb (the terminal stands past that edge like every stop), and anyone not on
        // board brought along.
        RoadGenerator road = RoadGenerator.Instance;
        if (road != null)
        {
            float doorOffset = Vector3.Dot(bus.FrontDoorWorld - vehicle.transform.position, bus.DoorSideWorld);
            road.ServerResetUnderBus(road.RoadWidth * 0.5f - curbGap - doorOffset, toStart: true);
            BringCrewToStart(road);
        }
        stopKind.Value = (byte)StopKind.None;
        startPending = true;
        startDeadline = Now + 3.0;
    }

    // Players left out at the last destination (handing out bags), to the start's curb. The
    // ones on board ride along with the bus.
    private void BringCrewToStart(RoadGenerator road)
    {
        if (!road.IsFixedRoute || !road.SampleRoute(road.StartDistance, out Vector3 center, out Vector3 direction))
            return;
        Vector3 right = Vector3.Cross(Vector3.up, direction);
        Vector3 spot = center + right * (road.RoadWidth * 0.5f + 3f) + Vector3.up * 0.5f;
        int n = 0;
        foreach (PlayerController player in FindObjectsByType<PlayerController>())
        {
            if (Vector3.Distance(player.transform.position, spot) > 30f)
                player.TeleportOwnerRpc(spot + direction * (n++ * 1.2f));
        }
    }

    // The terminal, built around the bus where it now stands: the stop's Point_BusDoor at its
    // front door, passengers at the stop's waiting spots with their bags in front of them
    // (toward the curb).
    private void BeginBoarding()
    {
        signalledOut = false;
        NpcFollower[] pool = FindObjectsByType<NpcFollower>();
        Vector3 busPosition = vehicle.transform.position;
        Vector3 forward = BusForward;
        Vector3 side = bus.DoorSideWorld;
        PlaceStop(bus.FrontDoorWorld, forward, side, StopKind.Terminal);
        Physics.SyncTransforms(); // its platform is what they stand on
        // As many as want to go on this line (more the higher the level), up to the bus's seats.
        lastDemand = Demand(CurrentLine, lineIndex.Value);
        int count = Mathf.Min(Mathf.Min(pool.Length, Mathf.Min(bus.SeatCount, SeatsInService)), Mathf.Max(minPassengers, lastDemand));
        Shuffle(pool);

        var seats = new List<int>();
        for (int s = 0; s < bus.SeatCount; s++)
            seats.Add(s);
        Shuffle(seats);
        var women = new List<string>(WomenNames);
        var men = new List<string>(MenNames);
        Shuffle(women);
        Shuffle(men);
        var freeBags = new List<BaggagePickup>(BaggagePickup.All);
        Shuffle(freeBags);
        var usedCodes = new HashSet<short>();
        // No more bags than the bus's bays take (about ten a bay).
        int bagRoom = (vehicle != null ? vehicle.Spec.bays : 3) * BagsPerBay;

        for (int i = 0; i < count && i < seats.Count; i++)
        {
            NpcFollower follower = pool[i];
            PassengerTicketHolder holder = follower.GetComponent<PassengerTicketHolder>();
            Passenger passenger = follower.GetComponent<Passenger>();
            Vector3 standAt = Ground(WaitingPoint(i));

            var ticket = new PassengerTicket { seatIndex = (byte)seats[i] };
            int bags = Mathf.Min(Mathf.Min(RollBagCount(), freeBags.Count), bagRoom);
            bagRoom -= bags;
            for (int b = 0; b < bags; b++)
            {
                BaggagePickup bag = freeBags[freeBags.Count - 1];
                freeBags.RemoveAt(freeBags.Count - 1);
                short code = NewCode(usedCodes);
                ticket.SetSlot(b, bag.SizeCategory, bag.ColorIndex, code);
                ticket.bagCount = (byte)(b + 1);
                Vector3 bagAt = Ground(standAt - side * 0.6f + forward * ((b - (bags - 1) * 0.5f) * 0.5f)) + Vector3.up * 0.4f;
                bag.ServerAssign(code, bagAt);
            }

            // A name to go with how they look.
            bool feminine = Random.value < 0.5f;
            string name = feminine ? women[i % women.Count] : men[i % men.Count];
            holder.ServerSetTicket(name, ticket);
            passenger.ServerBeginTrip(HumanAppearance.NewSeed(feminine));
            follower.ServerActivate(standAt, Quaternion.LookRotation(-side, Vector3.up));
            tripFollowers.Add(follower);
        }

        phase.Value = (byte)Phase.Boarding;
        phaseEndsAt.Value = Now + boardingSecondsBase + boardingSecondsPerPassenger * tripFollowers.Count;
        departurePoint = lastBusPosition = busPosition;

        Announce($"Sefer {tripNumber.Value}: {OriginName} → {DestinationName}. {tripFollowers.Count} yolcu bekliyor.");
        Announce("Bagajları al (E), bagaj bölmesine yerleştir (sol tık) - bagajı yüklenen yolcu biner.");
    }

    private const int BagsPerBay = 10;

    private int RollBagCount()
    {
        float total = 0f;
        foreach (float w in bagCountWeights)
            total += w;
        float roll = Random.value * total;
        for (int i = 0; i < bagCountWeights.Length; i++)
        {
            roll -= bagCountWeights[i];
            if (roll <= 0f)
                return i;
        }
        return 1;
    }

    private static short NewCode(HashSet<short> used)
    {
        short code;
        do
        {
            code = (short)Random.Range(100, 1000);
        } while (!used.Add(code));
        return code;
    }

    private static void Shuffle<T>(IList<T> list)
    {
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = Random.Range(0, i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }

    // The ground (or road) under a point, ignoring the bus and anything carried around.
    private Vector3 Ground(Vector3 point)
    {
        RaycastHit[] hits = Physics.RaycastAll(point + Vector3.up * 30f, Vector3.down, 100f, ~0, QueryTriggerInteraction.Ignore);
        float best = float.MaxValue;
        Vector3 ground = point; // nothing under it (a gap in the ground): where it was asked for
        foreach (RaycastHit hit in hits)
        {
            if (vehicle != null && hit.collider.transform.IsChildOf(vehicle.transform))
                continue;
            if (stopVisual != null && hit.collider.transform.IsChildOf(stopVisual.transform) && placingStop)
                continue; // the old stop, still there until the end of the frame
            if (hit.collider.GetComponentInParent<NetworkObject>() != null && hit.collider.GetComponentInParent<Vehicle>() == null)
                continue; // bags, passengers, players
            if (hit.distance < best)
            {
                best = hit.distance;
                ground = hit.point;
            }
        }
        return ground;
    }

    // --- Bags (called by BaggagePickup / PickupInteractable on the server) ---

    // At the terminal a bag in the bay counts as loaded for its owner (who then boards).
    public void OnBagStowed(BaggagePickup bag, bool stowed)
    {
        if (!IsServer || CurrentPhase != Phase.Boarding)
            return;
        PassengerTicketHolder owner = PassengerTicketHolder.FindByBagCode(bag.DeliveryCode);
        if (owner != null)
            owner.ServerSetBagLoaded(bag.DeliveryCode, stowed);
    }

    public void OnBagDelivered()
    {
        if (IsServer)
            bagsDelivered++;
    }

    private bool AllBagsHandedOut()
    {
        foreach (NpcFollower follower in arrivedFollowers)
        {
            PassengerTicketHolder holder = follower.GetComponent<PassengerTicketHolder>();
            if (holder != null && !holder.AllBagsDelivered)
                return false;
        }
        return true;
    }

    // --- On the road ---

    // Leaving the terminal or the rest stop: whoever isn't on board stays behind.
    private void Depart(bool fromTerminal)
    {
        if (!signalledOut)
            Unsignalled("Duraktan sinyal vermeden çıktın (sol sinyal: Z). Yolcular rahatsız oldu.");
        signalledOut = false;
        if (fromTerminal)
        {
            lateSeconds = Mathf.Max(0f, -SecondsLeft);
            if (lateSeconds > 0f)
                Announce($"Otogardan {Mathf.CeilToInt(lateSeconds / 60f)} dk gecikmeli çıkıldı.");

            float drivingSeconds = (restStopDistance + destinationDistance) / Mathf.Max(1f, plannedAverageKmh / 3.6f);
            float slack = scheduleSlackSeconds + (Skills.Has(Skills.KnowsTheTimetable) ? 60f : 0f);
            arrivalDue.Value = Now + drivingSeconds + restSeconds + slack;
            drivenSinceRadar = 0f;
            nextRadarAfter = Random.Range(radarSpacing.x, radarSpacing.y);
            Announce($"Hız sınırı {speedLimitKmh:0} km/h, yolda radar var. {DestinationName}'na varışa {Clock(ArrivalSecondsLeft)}.");
        }

        int left = 0;
        foreach (NpcFollower follower in tripFollowers)
        {
            if (follower.IsAboard || follower.IsLeftBehind || follower.HasDeparted || !follower.IsActive)
                continue;
            follower.MarkLeftBehind();
            follower.GetComponent<Passenger>()?.AddSatisfaction(-40f);
            left++;
        }
        if (left > 0)
        {
            leftBehindCount.Value += left;
            Announce($"{left} yolcu geride kaldı!");
        }

        // A line without a break goes straight on to the destination.
        bool toRestStop = fromTerminal && restStopDistance > 0f;
        phase.Value = (byte)(toRestStop ? Phase.ToRestStop : Phase.ToDestination);
        phaseEndsAt.Value = 0;
        drivenSinceLastStop = 0f;
        legLength = toRestStop ? restStopDistance : fromTerminal ? restStopDistance + destinationDistance : destinationDistance;
        stopKind.Value = (byte)StopKind.None;
    }

    private bool placingStop;

    // The stop goes where its Point_BusDoor lands on 'doorPoint', facing away from the road
    // ('awayFromRoad', the bus's door side); 'roadForward' is the way the bus drives past it.
    private void PlaceStop(Vector3 doorPoint, Vector3 roadForward, Vector3 awayFromRoad, StopKind kind)
    {
        Quaternion rotation = Quaternion.LookRotation(awayFromRoad, Vector3.up);
        placingStop = true;
        Vector3 door = LayoutFor(kind).door;
        Vector3 origin = Ground(doorPoint - rotation * new Vector3(door.x, 0f, door.z));
        placingStop = false;

        stopForward = roadForward;
        stopFacing.Value = awayFromRoad;
        stopPosition.Value = origin;
        stopKind.Value = (byte)kind;
    }

    private void UpdateDrivingLeg(Vector3 busPosition)
    {
        StopKind wanted = CurrentPhase == Phase.ToRestStop ? StopKind.RestStop : StopKind.Destination;

        if (CurrentStop == StopKind.None)
        {
            float remaining = legLength - drivenSinceLastStop;
            distanceToStop.Value = remaining;
            if (remaining <= stopShowsUpAhead)
                PlaceStopAhead(busPosition, wanted);
            return;
        }

        // The front door against the stop's Point_BusDoor: how far along the road, and how
        // far out from the curb.
        Vector3 offset = Flat(StopDoorPoint - bus.FrontDoorWorld);
        float along = Vector3.Dot(offset, stopForward);
        float sideways = (offset - stopForward * along).magnitude;
        distanceToStop.Value = along;

        // Pulling in: the right signal, some time in the last stretch before it.
        if (along > 0f && along < signalCheckDistance && bus.Speed > 1f && Signalling(Vehicle.Signal.Right))
            signalledIn = true;

        // Drove past it: try again further on.
        if (along < -PassedStopDistance)
        {
            missedStops++;
            Announce(wanted == StopKind.RestStop ? "Mola tesisi kaçırıldı! Bir sonrakine yönel." : "Durak kaçırıldı! Geri dönüş yok, bir sonrakine.");
            PlaceStopAhead(busPosition, wanted);
            return;
        }

        if (bus.Speed >= 0.5f || !vehicle.DoorsOpen)
            return;
        if (Mathf.Abs(along) <= dockAlongTolerance && sideways <= dockSideTolerance)
        {
            Arrive(wanted);
        }
        else if (Mathf.Abs(along) < 40f && Time.time >= nextDockHint)
        {
            // Stopped with the doors open, but not at the mark.
            nextDockHint = Time.time + 4f;
            string hint = Mathf.Abs(along) > dockAlongTolerance
                ? (along > 0f ? $"Ön kapı durak işaretinin {along:0.0} m gerisinde - biraz ilerle." : $"Ön kapı durak işaretini {-along:0.0} m geçti - biraz geri gel.")
                : $"Ön kapı kaldırıma {sideways:0.0} m uzak - durağa yanaş.";
            Announce(hint);
        }
    }

    // On the road's right edge stopShowsUpAhead further on (or ahead of the bus without one).
    private void PlaceStopAhead(Vector3 busPosition, StopKind kind)
    {
        RoadGenerator road = RoadGenerator.Instance;
        if (road != null && road.SampleAhead(bus.FrontDoorWorld, stopShowsUpAhead, out Vector3 center, out Vector3 direction))
        {
            Vector3 right = Vector3.Cross(Vector3.up, direction);
            PlaceStop(center + right * (road.RoadWidth * 0.5f - curbGap), direction, right, kind);
        }
        else
        {
            Vector3 forward = BusForward;
            Vector3 side = bus.DoorSideWorld;
            PlaceStop(bus.FrontDoorWorld + forward * stopShowsUpAhead + side * stopPullOver, forward, side, kind);
        }
        signalledIn = false;
        Announce(kind == StopKind.RestStop
            ? $"Mola tesisi {stopShowsUpAhead:0} m ileride, sağda. Ön kapıyı durak işaretine hizala, kapıyı aç (F)."
            : $"{DestinationName} {stopShowsUpAhead:0} m ileride. Ön kapıyı durak işaretine hizala, kapıyı aç (F).");
    }

    private void Arrive(StopKind kind)
    {
        if (!signalledIn)
            Unsignalled("Durağa sinyal vermeden yanaştın (sağ sinyal: X). Yolcular rahatsız oldu.");
        signalledIn = false;
        signalledOut = false;
        Vector3 stop = stopPosition.Value;
        departurePoint = vehicle.transform.position;
        Vector3 awayFromBus = Flat(stop - departurePoint).normalized;

        if (kind == StopKind.RestStop)
        {
            phase.Value = (byte)Phase.RestStop;
            phaseEndsAt.Value = Now + restSeconds;
            // Off to the rest stop's spots (the market door, the tea garden, the benches, the WC),
            // or just past the stop without them.
            List<Vector3> stroll = LayoutFor(kind).stroll;
            int n = 0;
            foreach (NpcFollower follower in tripFollowers)
            {
                // Most are back a little early; about a third dawdle past the end of the break.
                float lateness = Random.value < 0.35f ? Random.Range(3f, 25f) : Random.Range(-15f, -3f);
                Vector3 goTo = stroll.Count > 0 ? StopPoint(stroll[n++ % stroll.Count]) : stop + awayFromBus * 3f;
                follower.BeginRestStop(goTo, Time.time + restSeconds + lateness, stroll.Count > 0 ? 1f : 4f);
            }
            Announce($"Mola: {restSeconds:0} sn. Kalkmadan önce yoklama yap - herkes otobüste olsun!");
            RefreshmentStock stock = RefreshmentStock.Instance;
            if (stock != null && stock.FillShare < 0.7f)
                Announce($"İkram deposu azaldı (%{stock.FillShare * 100f:0}) - marketten ikram kolisi al (E), orta kapıdaki depoya götür.");
            return; // the rest stop stays until the bus leaves it (Depart clears it)
        }

        // The destination: everyone off, and they wait by the luggage bays for their bags.
        arrivedAt = Now;
        radarForward.Value = Vector3.zero;
        ClearPolice();
        pendingFine = 0; // never pulled over: lucky this time
        pendingTickets = 0;
        phase.Value = (byte)Phase.Arrived;
        phaseEndsAt.Value = Now + unloadSeconds;

        Vector3 forward = BusForward;
        Vector3 side = bus.DoorSideWorld;
        int waiting = 0;
        foreach (NpcFollower follower in tripFollowers)
        {
            if (follower.CurrentState != NpcFollower.State.Seated)
                continue;
            arrivedFollowers.Add(follower);
            PassengerTicketHolder holder = follower.GetComponent<PassengerTicketHolder>();
            if (holder != null)
                holder.ServerOweAllBags();

            Vector3 waitAt = Ground(departurePoint + side * (3.2f + (waiting % 2) * 0.9f) + forward * (0.3f + (waiting / 2) * 0.8f));
            Vector3 walkTo = stop + awayFromBus * 14f + Random.insideUnitSphere * 3f;
            follower.BeginLeaving(waitAt, walkTo);
            waiting++;
        }

        Announce($"{DestinationName}'na varıldı! Bagajları bölmeden çıkar (R) ve sahiplerine ver (E).");
        if (AllBagsHandedOut())
            FinishTrip();
    }

    private void FinishTrip()
    {
        phase.Value = (byte)Phase.Finished;
        phaseEndsAt.Value = 0;
        SendReport();
    }

    private void SendReport()
    {
        int checkedTickets = 0, uncheckedTickets = 0, happy = 0, riders = 0, undelivered = 0;
        float satisfactionSum = 0f;
        foreach (NpcFollower follower in arrivedFollowers)
        {
            Passenger passenger = follower.GetComponent<Passenger>();
            PassengerTicketHolder holder = follower.GetComponent<PassengerTicketHolder>();
            if (passenger == null)
                continue;
            riders++;
            satisfactionSum += passenger.Satisfaction;
            if (passenger.TicketChecked)
                checkedTickets++;
            else
                uncheckedTickets++;
            if (passenger.Satisfaction >= 70f)
                happy++;
            if (holder != null)
            {
                PassengerTicket ticket = holder.Ticket;
                for (int i = 0; i < ticket.bagCount; i++)
                {
                    if (!ticket.GetDelivered(i))
                        undelivered++;
                }
            }
        }

        var report = new TripReport
        {
            tripNumber = tripNumber.Value,
            fares = checkedTickets * farePerTicket,
            uncheckedTickets = uncheckedTickets,
            lostFares = uncheckedTickets * farePerTicket,
            lateMinutes = Mathf.CeilToInt(lateSeconds / 60f),
            latePenalty = Mathf.CeilToInt(lateSeconds / 60f) * latePenaltyPerMinute,
            leftBehind = leftBehindCount.Value,
            leftBehindPenalty = leftBehindCount.Value * leftBehindPenalty,
            missedStops = missedStops,
            missedStopPenalty = missedStops * missedStopPenalty,
            tips = Mathf.RoundToInt(happy * tipPerHappyPassenger * (Skills.Has(Skills.WarmWelcome) ? 2 : 1) * (vehicle != null ? vehicle.Spec.tipFactor : 1f)) + drinkTips,
            speedingTickets = speedingTickets,
            speedingFines = speedingFines,
            policeEvasions = policeEvasions,
            tachoViolations = tachoViolations,
            tachoFines = tachoFines,
            supplyCosts = supplyCosts,
            tireCosts = tireCosts,
            fuelCosts = fuelCosts,
            unsignalled = unsignalled,
            repairCosts = repairCosts,
            bagsDelivered = bagsDelivered,
            bagBonus = Skills.Has(Skills.BaggageMaster) ? bagsDelivered * bagMasterBonusPerBag : 0,
            undeliveredBags = undelivered,
            undeliveredPenalty = undelivered * undeliveredBagPenalty,
            averageSatisfaction = riders > 0 ? satisfactionSum / riders : 0f,
        };

        float lateArrival = arrivalDue.Value > 0 ? (float)(arrivedAt - arrivalDue.Value) : 0f;
        if (lateArrival <= 0f)
        {
            report.arrivalBonus = onTimeBonus;
        }
        else
        {
            report.lateArrivalMinutes = Mathf.CeilToInt(lateArrival / 60f);
            report.lateArrivalPenalty = report.lateArrivalMinutes * lateArrivalPenaltyPerMinute;
        }
        report.total = report.fares + report.tips + report.arrivalBonus + report.bagBonus
                       - report.latePenalty - report.leftBehindPenalty - report.missedStopPenalty
                       - report.speedingFines - report.tachoFines - report.lateArrivalPenalty - report.undeliveredPenalty
                       - report.supplyCosts - report.tireCosts - report.repairCosts - report.fuelCosts;
        report.xp = CareerProgress.XpForTrip(report.total);
        ShowReportClientRpc(report);
    }

    private static string Clock(float seconds)
    {
        int total = Mathf.CeilToInt(Mathf.Abs(seconds));
        return $"{total / 60}:{total % 60:00}";
    }

    // A radar turns up ahead every radarSpacing meters (not right before a stop, where the bus
    // slows down anyway) and measures the bus as it passes.
    private void UpdateRadar(Vector3 busPosition)
    {
        if (!RadarAhead)
        {
            bool stopComing = CurrentStop != StopKind.None
                              || legLength - drivenSinceLastStop < stopShowsUpAhead + radarShowsUpAhead;
            if (drivenSinceRadar >= nextRadarAfter && !stopComing && !PoliceAhead)
                PlaceRadarAhead(busPosition);
            return;
        }

        Vector3 forward = radarForward.Value;
        Vector3 fromRadar = Flat(busPosition - radarPosition.Value);
        float along = Vector3.Dot(fromRadar, forward);
        if (along < 0f)
        {
            if (fromRadar.magnitude > radarShowsUpAhead * 2f)
                ClearRadar(); // turned off the road, away from it
            return;
        }

        float sideways = (fromRadar - forward * along).magnitude;
        if (sideways < radarSideOffset + 25f)
        {
            float kmh = bus.Speed * 3.6f;
            float over = kmh - speedLimitKmh;
            if (over > radarToleranceKmh)
            {
                int fine = speedingFineBase + Mathf.RoundToInt(over) * speedingFinePerKmh;
                if (Skills.Has(Skills.FamiliarFace))
                    fine /= 2;
                // Recorded only: the police further on write the fine.
                pendingTickets++;
                pendingFine += fine;
                drivenSinceOffence = 0f;
                RadarFlashClientRpc();
                Announce($"RADAR: {kmh:0} km/h (sınır {speedLimitKmh:0}) - hız ihlali kaydedildi! İleride polis çevirmesi olabilir.");
            }
            else
            {
                Announce($"Radar: {kmh:0} km/h - temiz.");
            }
        }
        ClearRadar();
    }

    // Caught: the camera flashes (twice, quickly), seen by everyone.
    [Rpc(SendTo.Everyone)]
    private void RadarFlashClientRpc() => radarFlashUntil = Time.time + 0.35f;

    private void UpdateRadarFlash()
    {
        if (radarFlash.Count == 0)
            return;
        float left = radarFlashUntil - Time.time;
        bool on = left > 0f && (left > 0.22f || left < 0.12f);
        foreach ((Material material, int property, Color lit) in radarFlash)
        {
            if (material != null)
                material.SetColor(property, on ? lit : Color.black);
        }
    }

    private void PlaceRadarAhead(Vector3 busPosition)
    {
        Vector3 forward = BusForward;
        Vector3 position = busPosition + forward * radarShowsUpAhead + bus.DoorSideWorld * radarSideOffset;
        RoadGenerator road = RoadGenerator.Instance;
        if (road != null && road.SampleAhead(busPosition, radarShowsUpAhead, out Vector3 center, out Vector3 direction))
        {
            forward = direction;
            position = center + Vector3.Cross(Vector3.up, direction) * (road.RoadWidth * 0.5f + 2.5f);
        }
        radarPosition.Value = Ground(position);
        radarForward.Value = forward;
        Announce($"Radar {radarShowsUpAhead:0} m ileride - sınır {speedLimitKmh:0} km/h.");
    }

    private void ClearRadar()
    {
        radarForward.Value = Vector3.zero;
        drivenSinceRadar = 0f;
        nextRadarAfter = Random.Range(radarSpacing.x, radarSpacing.y);
    }

    // After a radar caught the bus, or the tachograph logged driving past its limits: a
    // checkpoint on the right shoulder ahead (once there's room before the next stop -
    // otherwise on the next leg). Stopping by the officer gets the fines written (the police
    // read the tachograph at every check); driving past doubles them, plus a fine for not
    // stopping.
    // Dev tools (P): the bus back at the start terminal with the crew (the trip carries on as it
    // was), or a police checkpoint set up ahead of it now.
    public void ServerDevBusToStart()
    {
        RoadGenerator road = RoadGenerator.Instance;
        if (!IsServer || road == null || vehicle == null || bus == null)
            return;
        float doorOffset = Vector3.Dot(bus.FrontDoorWorld - vehicle.transform.position, bus.DoorSideWorld);
        road.ServerResetUnderBus(road.RoadWidth * 0.5f - curbGap - doorOffset, toStart: true);
        BringCrewToStart(road);
    }

    public void ServerDevPoliceAhead()
    {
        if (!IsServer || vehicle == null)
            return;
        if (PoliceAhead)
            ClearPolice();
        PlacePoliceAhead(vehicle.transform.position);
    }

    private void UpdatePolice(Vector3 busPosition)
    {
        Tachograph tachograph = Tachograph.Instance;
        if (!PoliceAhead)
        {
            bool room = CurrentStop == StopKind.None && !RadarAhead && drivenSincePolice >= policeMinSpacing
                        && legLength - drivenSinceLastStop > policeShowsUpAhead + stopShowsUpAhead + 100f;
            bool radarCaught = pendingFine > 0 && drivenSinceOffence >= policeAfterRadar;
            bool tachographBroken = tachograph != null && tachograph.HasViolation;
            if ((radarCaught || tachographBroken) && room)
                PlacePoliceAhead(busPosition);
            return;
        }

        Vector3 forward = policeForward.Value;
        Vector3 stopPoint = policePosition.Value + Quaternion.LookRotation(forward, Vector3.up) * policeBusStopLocal;
        Vector3 offset = Flat(stopPoint - bus.FrontDoorWorld);
        float along = Vector3.Dot(offset, forward);
        float sideways = (offset - forward * along).magnitude;
        if (Mathf.Abs(policeDistance.Value - along) > 0.5f)
            policeDistance.Value = along;

        if (along < -policeMissedDistance)
        {
            int fine = pendingFine * 2 + policeEvasionPenalty;
            speedingFines += fine;
            speedingTickets += pendingTickets;
            int tachographFine = tachograph != null ? tachograph.ServerFine(out _) * 2 : 0;
            if (tachographFine > 0)
            {
                tachoFines += tachographFine;
                tachoViolations++;
            }
            policeEvasions++;
            Announce($"Polis çevirmesinde durmadın! Cezalar iki katı + kaçma cezası: {fine + tachographFine} TL.");
            pendingFine = 0;
            pendingTickets = 0;
            ClearPolice();
            return;
        }

        bool stoppedThere = bus.Speed < 0.5f && Mathf.Abs(along) <= policeAlongTolerance && sideways <= policeSideTolerance;
        if (!stoppedThere)
        {
            stoppedAtPolice = 0f;
            return;
        }
        if (stoppedAtPolice == 0f)
            Announce("Polis: \"İyi günler, ehliyet ruhsat lütfen...\" - bekle.");
        stoppedAtPolice += Time.fixedDeltaTime;
        if (stoppedAtPolice < policeCheckSeconds)
            return;

        speedingFines += pendingFine;
        speedingTickets += pendingTickets;
        string written = pendingFine > 0 ? $"radar hız ihlali {pendingFine} TL" : "";
        string tachoReason = "";
        int tachoFine = tachograph != null ? tachograph.ServerFine(out tachoReason) : 0;
        if (tachoFine > 0)
        {
            tachoFines += tachoFine;
            tachoViolations++;
            written += (written.Length > 0 ? ", " : "") + $"takograf ({tachoReason}) {tachoFine} TL";
        }
        Announce(written.Length > 0
            ? $"Polis: ceza yazıldı - {written}. İyi yolculuklar."
            : "Polis: takograf ve belgeler tamam. İyi yolculuklar.");
        pendingFine = 0;
        pendingTickets = 0;
        ClearPolice();
    }

    private void PlacePoliceAhead(Vector3 busPosition)
    {
        Vector3 forward = BusForward;
        Vector3 position = busPosition + forward * policeShowsUpAhead + bus.DoorSideWorld * (stopPullOver + 3f);
        RoadGenerator road = RoadGenerator.Instance;
        if (road != null && road.SampleAhead(bus.FrontDoorWorld, policeShowsUpAhead, out Vector3 center, out Vector3 direction))
        {
            forward = direction;
            position = center + Vector3.Cross(Vector3.up, direction) * (road.RoadWidth * 0.5f + policeShoulderOffset);
        }
        stoppedAtPolice = 0f;
        policePosition.Value = Ground(position);
        policeForward.Value = forward;
        policeDistance.Value = policeShowsUpAhead;
        Announce($"Polis çevirmesi {policeShowsUpAhead:0} m ileride - sağa yanaş ve polisin yanında dur.");
    }

    // The checkpoint model is laid out flat, its cones up to 60 m and its warning sign 90 m back
    // along the road: on a slope or over a crest they hung in the air or sank in. Each part (the
    // model's top-level pieces) is set down on whatever ground is under it; the Point_* markers
    // (the sign's text) go along with the part nearest them.
    private static void SettleOnGround(GameObject visual)
    {
        var moved = new System.Collections.Generic.List<(Vector3 center, float lift)>();
        foreach (Transform part in visual.transform)
        {
            if (part.name.StartsWith("Point_"))
                continue;
            Renderer[] renderers = part.GetComponentsInChildren<Renderer>();
            if (renderers.Length == 0)
                continue;
            Bounds bounds = renderers[0].bounds;
            foreach (Renderer r in renderers)
                bounds.Encapsulate(r.bounds);
            Vector3 above = new Vector3(bounds.center.x, bounds.max.y + 20f, bounds.center.z);
            float best = float.MaxValue;
            float groundY = 0f;
            foreach (RaycastHit hit in Physics.RaycastAll(above, Vector3.down, 80f, ~0, QueryTriggerInteraction.Ignore))
            {
                // The road and the ground, not the bus, traffic, people or bags.
                if (hit.collider.attachedRigidbody != null || hit.collider is CharacterController || hit.transform.IsChildOf(visual.transform))
                    continue;
                if (hit.distance < best)
                {
                    best = hit.distance;
                    groundY = hit.point.y;
                }
            }
            if (best == float.MaxValue)
                continue;
            float lift = groundY - bounds.min.y;
            part.position += Vector3.up * lift;
            moved.Add((bounds.center, lift));
        }
        foreach (Transform marker in visual.transform)
        {
            if (!marker.name.StartsWith("Point_") || moved.Count == 0)
                continue;
            var nearest = moved[0];
            foreach (var m in moved)
            {
                if (Flat(m.center - marker.position).sqrMagnitude < Flat(nearest.center - marker.position).sqrMagnitude)
                    nearest = m;
            }
            marker.position += Vector3.up * nearest.lift;
        }
    }

    private void ClearPolice()
    {
        policeForward.Value = Vector3.zero;
        drivenSincePolice = 0f;
        stoppedAtPolice = 0f;
    }

    // Server: the engine fixed or serviced - an expense on the report.
    public void ServerAddRepairCost(int cost)
    {
        if (IsServer)
            repairCosts += Mathf.Max(0, cost);
    }

    // Server: the tank filled at a pump - an expense on the report.
    public void ServerAddFuelCost(int cost)
    {
        if (IsServer)
            fuelCosts += Mathf.Max(0, cost);
    }

    // Server: pulled in or out without signalling - everyone aboard minds a little.
    private void Unsignalled(string message)
    {
        unsignalled++;
        foreach (NpcFollower follower in tripFollowers)
        {
            if (follower != null && follower.IsAboard)
                follower.GetComponent<Passenger>()?.AddSatisfaction(-unsignalledPenalty);
        }
        Announce(message);
    }

    private bool Signalling(Vehicle.Signal side) =>
        vehicle.CurrentSignal == side || vehicle.CurrentSignal == Vehicle.Signal.Hazard && side == Vehicle.Signal.Right;

    // Server: a tire changed (roadside service or a terminal's shop) - an expense on the report.
    public void ServerAddTireCost(int cost)
    {
        if (IsServer)
            tireCosts += Mathf.Max(0, cost);
    }

    // Server: the galley restocked from the market's supply box - an expense on the report.
    public void ServerAddSupplyCost(int cost)
    {
        if (IsServer)
            supplyCosts += Mathf.Max(0, cost);
    }

    private void Announce(string message) => AnnounceClientRpc(message);

    // --- The conductor's announcements (N, CabinAnnouncer) ---

    // What fits now, and whether it's useful enough for the passengers to like it (said once
    // per trip each - saying it again only gets the words out).
    private enum Cabin : byte { Welcome, Service, RestComing, AtRest, ArrivalComing, Arrived }
    private readonly HashSet<Cabin> cabinSaid = new HashSet<Cabin>();
    private float nextCabinAt;

    private Cabin CabinNow(out string text)
    {
        string dest = DestinationCity;
        switch (CurrentPhase)
        {
            case Phase.Boarding:
                text = $"Hoş geldiniz! {dest} seferimiz birazdan kalkıyor. Lütfen emniyet kemerlerinizi takalım.";
                return Cabin.Welcome;
            case Phase.ToRestStop when DistanceToStop < 2000f:
                text = "Birazdan mola tesisimize giriyoruz. Kısa bir mola vereceğiz.";
                return Cabin.RestComing;
            case Phase.RestStop:
                text = $"Molamız {Mathf.Max(1, Mathf.CeilToInt(SecondsLeft / 60f))} dakika. Lütfen saatinde otobüste olalım.";
                return Cabin.AtRest;
            case Phase.ToDestination when DistanceToStop < 2500f:
                text = $"{dest} Otogarı'na varmak üzereyiz. Lütfen eşyalarınızı unutmayın.";
                return Cabin.ArrivalComing;
            case Phase.Arrived:
            case Phase.Finished:
                text = $"{Dative(dest)} vardık. Bizi tercih ettiğiniz için teşekkür eder, iyi günler dileriz.";
                return Cabin.Arrived;
            default:
                text = "İkram servisimiz başlıyor. Çay, kahve, su - ne arzu ederseniz.";
                return Cabin.Service;
        }
    }

    // "Mamak'a", "Kırıkkale'ye": the dative by the last vowel (a buffer y after a vowel).
    private static string Dative(string place)
    {
        const string back = "aıouAIOU", front = "eiöüEİÖÜ";
        char last = ' ';
        foreach (char c in place)
        {
            if (back.IndexOf(c) >= 0 || front.IndexOf(c) >= 0)
                last = c;
        }
        string vowel = front.IndexOf(last) >= 0 ? "e" : "a";
        bool endsInVowel = place.Length > 0 && (back.IndexOf(place[place.Length - 1]) >= 0 || front.IndexOf(place[place.Length - 1]) >= 0);
        return $"{place}'{(endsInVowel ? "y" : "")}{vowel}";
    }

    public void RequestCabinAnnouncement() => CabinAnnouncementServerRpc();

    [Rpc(SendTo.Server)]
    private void CabinAnnouncementServerRpc()
    {
        if (Time.time < nextCabinAt)
            return;
        nextCabinAt = Time.time + 8f;
        Cabin kind = CabinNow(out string text);
        bool fresh = cabinSaid.Add(kind);
        CabinAnnouncementClientRpc(text);

        // Seated passengers like being told (the first time each), and a couple answer.
        var listeners = new List<Passenger>();
        foreach (NpcFollower follower in tripFollowers)
        {
            Passenger p = follower != null ? follower.GetComponent<Passenger>() : null;
            if (p != null && p.IsSeated)
                listeners.Add(p);
        }
        if (fresh)
        {
            foreach (Passenger p in listeners)
                p.AddSatisfaction(4f);
        }
        string[] replies = kind switch
        {
            Cabin.Service => new[] { "Bir çay alayım.", "Su olur mu?", "Kahve var mı?" },
            Cabin.AtRest => new[] { "Tamam kaptan.", "Yetişiriz.", "Sigara içip geliyorum." },
            Cabin.ArrivalComing or Cabin.Arrived => new[] { "Sağ olun.", "Elinize sağlık.", "İyi yolculuktu." },
            _ => new[] { "Tamam.", "Sağ ol.", "Hadi bakalım." },
        };
        int answering = Mathf.Min(listeners.Count, Random.Range(1, 3));
        for (int i = 0; i < answering; i++)
        {
            Passenger p = listeners[Random.Range(0, listeners.Count)];
            StartCoroutine(ReplyLater(p, replies[Random.Range(0, replies.Length)], 1.6f + i * 1.3f + Random.value));
        }
    }

    private System.Collections.IEnumerator ReplyLater(Passenger passenger, string line, float delay)
    {
        yield return new WaitForSeconds(delay);
        if (passenger != null && passenger.IsSeated)
            passenger.Say(line);
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void CabinAnnouncementClientRpc(string text)
    {
        TripHud.Toast($"Anons: \"{text}\"", WorldIcons.Kind.Info);
        GameAudio.CabinChime(vehicle != null ? vehicle.transform.position : Vector3.zero);
        foreach (PassengerLife life in FindObjectsByType<PassengerLife>())
            life.Attend();
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void AnnounceClientRpc(string message) => TripHud.Toast(message);

    [Rpc(SendTo.ClientsAndHost)]
    private void ShowReportClientRpc(TripReport report) => TripHud.ShowReport(report);

    // --- Placeholder visuals (every peer) ---

    // A stop: the BusStop model (or placeholder shapes), its sign showing where it is, a mark on
    // the road at Point_BusDoor, and a light column over the ones to drive to.
    private void RebuildStopVisual()
    {
        // Rebuilt where it stands (the same stop again): straight away; somewhere else (or no
        // stop now): left standing until it's out of sight.
        bool inPlace = CurrentStop != StopKind.None && stopVisual != null
                       && Vector3.Distance(stopVisual.transform.position, stopPosition.Value) < 40f;
        foreach (GameObject old in new[] { stopVisual, marketStand, tireShop, fuelStation, garageDesk })
        {
            if (old == null)
                continue;
            if (inPlace)
                Destroy(old);
            else
                Retire(old);
        }
        stopVisual = null;
        marketStand = null;
        tireShop = null;
        fuelStation = null;
        garageDesk = null;
        if (CurrentStop == StopKind.None)
        {
            // The buildings come back under it once the last one left behind is gone.
            if (retired.Count == 0)
            {
                RouteBuildings.Instance?.ClearArea(null);
                RoadsideGrass.Instance?.ClearArea(null);
            }
            return;
        }
        if (CurrentStop == StopKind.RestStop)
            BuildMarketStand();
        else
            BuildTireShop(); // the terminals: where the trip starts and where it ends
        BuildFuelStation();

        Color signColor = CurrentStop == StopKind.RestStop ? new Color(0.15f, 0.45f, 0.85f) : new Color(0.15f, 0.6f, 0.3f);
        GameObject model = ModelFor(CurrentStop);
        if (model != null)
        {
            stopVisual = Instantiate(model, stopPosition.Value, StopRotation);
            stopVisual.name = $"Stop_{CurrentStop}";
            if (UsesTerminalModel(CurrentStop))
                AddTerminalProps();
            if (UsesRestStopModel(CurrentStop))
            {
                // The model's X can come mirrored: its Point_SignText is authored at -18.
                float side = restStopLayout.signText.x > 0f ? -1f : 1f;
                RestStopCrowd.Build(stopVisual.transform, officerTemplate, teaGlassModel,
                    marketStand != null ? marketStand.transform : null, side, TripNumber * 31 + 7);
            }
            foreach (Renderer r in stopVisual.GetComponentsInChildren<Renderer>())
            {
                Material[] materials = r.materials;
                for (int i = 0; i < materials.Length; i++)
                {
                    if (materials[i] != null && materials[i].name.StartsWith("Sign_Panel"))
                        materials[i].color = signColor;
                }
                r.materials = materials;
            }
        }
        else
        {
            BuildPlaceholderStop(signColor);
        }

        AddSignText();
        AddDoorMark();
        ClearBuildingsUnder(stopVisual);
    }

    // The rest stop's market counter, by the building's door (or beside the placeholder stop's
    // platform). Its root hangs under this NetworkObject (the MarketStand interactable needs
    // one above it), placed in world space at the stop.
    private void BuildMarketStand()
    {
        Vector3 local = UsesRestStopModel(StopKind.RestStop) ? marketStandLocal : new Vector3(4f, 0.2f, 1.2f);
        marketStand = new GameObject("MarketStand");
        marketStand.transform.SetParent(transform, false);
        marketStand.transform.SetPositionAndRotation(StopPoint(local), StopRotation);

        Vector3? signText = new Vector3(0f, 2.8f, -0.1f);
        if (marketModel != null)
        {
            GameObject model = Instantiate(marketModel, marketStand.transform);
            model.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
            Transform point = null;
            foreach (Transform child in model.GetComponentsInChildren<Transform>(true))
            {
                if (child.name == "Point_SignText")
                    point = child;
            }
            signText = point != null ? marketStand.transform.InverseTransformPoint(point.position) : (Vector3?)null;
        }
        else
        {
            // Counter toward the road, a shelf of goods behind it, an awning and a sign.
            Color wood = new Color(0.55f, 0.38f, 0.22f);
            AddMarketPart(PrimitiveType.Cube, new Vector3(0f, 0.5f, 0f), new Vector3(2f, 1f, 0.7f), wood);
            AddMarketPart(PrimitiveType.Cube, new Vector3(0f, 1.05f, 0.55f), new Vector3(2f, 2.1f, 0.35f), wood * 0.8f);
            Color[] goods = { new Color(0.85f, 0.2f, 0.15f), new Color(1f, 0.6f, 0.1f), new Color(0.2f, 0.6f, 0.3f), new Color(0.55f, 0.8f, 1f) };
            for (int i = 0; i < 8; i++)
                AddMarketPart(PrimitiveType.Cube, new Vector3(-0.75f + (i % 4) * 0.5f, 1.25f + (i / 4) * 0.5f, 0.35f), new Vector3(0.35f, 0.3f, 0.2f), goods[i % goods.Length]);
            AddMarketPart(PrimitiveType.Cube, new Vector3(0f, 2.55f, 0f), new Vector3(2.4f, 0.08f, 1.4f), new Color(0.8f, 0.15f, 0.15f));
        }

        // "MARKET" facing the road (a TextMesh reads from its -Z side).
        if (signText.HasValue)
        {
            GameObject textObj = new GameObject("MarketText");
            textObj.transform.SetParent(marketStand.transform, false);
            textObj.transform.localPosition = signText.Value + new Vector3(0f, 0f, -0.03f);
            Font font = UiTheme.Font;
            TextMesh text = textObj.AddComponent<TextMesh>();
            text.font = font;
            text.text = "MARKET";
            text.fontSize = 60;
            text.characterSize = 0.04f;
            text.anchor = TextAnchor.MiddleCenter;
            text.color = Color.white;
            textObj.GetComponent<MeshRenderer>().sharedMaterial = UiTheme.Text3DMaterial;
        }

        // What's aimed at (and bumped into): the counter.
        BoxCollider counter = marketStand.AddComponent<BoxCollider>();
        counter.center = new Vector3(0f, 1.1f, 0.15f);
        counter.size = new Vector3(2.2f, 2.2f, 1.1f);
        marketStand.AddComponent<MarketStand>();
    }

    // A terminal's tire shop, past the platform ahead of the bus. Its root hangs under this
    // NetworkObject (the TireShop interactable needs one above it).
    private static readonly string[] OfficeNames = { "ANKARA TURİZM", "KIRIKKALE SEYAHAT", "ELMADAĞ EKSPRES", "BAŞKENT HUZUR" };

    // The terminal's platform (model space, the road at -Z, the canopy over z 0..9.6, the kiosks
    // from z 6.5): the bay's number sign by the curb next to the front door, benches behind the
    // waiting spots, and a bus company's ticket office at each end of the canopy. The model's +X
    // can come in mirrored, so its side is read off Point_TireShop (authored at +62).
    private void AddTerminalProps()
    {
        if (terminalPropsModel == null || stopVisual == null)
            return;
        float side = terminalLayout.tireShop.HasValue && terminalLayout.tireShop.Value.x < 0f ? -1f : 1f;
        GameObject kit = Instantiate(terminalPropsModel);
        var pieces = new Dictionary<string, GameObject>();
        foreach (Transform child in kit.transform)
            pieces[child.name] = child.gameObject;

        GameObject Put(string name, float x, float z, float yaw = 0f)
        {
            if (!pieces.TryGetValue(name, out GameObject template))
                return null;
            GameObject piece = Instantiate(template, stopVisual.transform);
            piece.name = name;
            piece.transform.SetLocalPositionAndRotation(new Vector3(x * side, 0.18f, z), Quaternion.Euler(0f, yaw, 0f));
            foreach (Collider c in piece.GetComponentsInChildren<Collider>())
                Destroy(c);
            return piece;
        }

        int bay = 3 + CurrentLineIndex;
        GameObject peron = Put("Peron_Sign", -3f, 0.6f);
        RouteSigns.Write(peron, "Point_Number_Front", $"{bay}", 0.05f, Color.white, TextAnchor.MiddleCenter);
        RouteSigns.Write(peron, "Point_Number_Back", $"{bay}", 0.05f, Color.white, TextAnchor.MiddleCenter);
        foreach (float x in new[] { -21f, -13.5f, 13.5f, 21f })
            Put("Bench_Terminal", x, 5.3f);
        int office = TripNumber;
        foreach (float x in new[] { -36f, 36f })
        {
            GameObject desk = Put("Ticket_Office", x, 4f);
            // The one at +36 is the bus dealer (GarageDesk), the other a coach company's.
            bool dealer = x > 0f;
            string sign = dealer ? "OTOBÜS GALERİSİ" : OfficeNames[(office++ % OfficeNames.Length + OfficeNames.Length) % OfficeNames.Length];
            RouteSigns.Write(desk, "Point_SignText", sign, 0.034f, dealer ? new Color(0.45f, 0.05f, 0.05f) : new Color(0.05f, 0.08f, 0.22f), TextAnchor.MiddleCenter);
            if (dealer && desk != null)
                BuildGarageDesk(desk.transform);
            if (desk == null)
                continue;
            foreach (Renderer r in desk.GetComponentsInChildren<Renderer>())
            {
                foreach (Material m in r.materials)
                {
                    if (m == null || !m.name.StartsWith("Light_"))
                        continue;
                    if (m.HasProperty(GltfEmissive))
                        m.SetColor(GltfEmissive, new Color(1f, 0.97f, 0.9f) * 1.2f);
                    else if (m.HasProperty(EmissionColor))
                    {
                        m.EnableKeyword("_EMISSION");
                        m.SetColor(EmissionColor, new Color(1f, 0.97f, 0.9f) * 1.2f);
                    }
                }
            }
        }
        Destroy(kit);
    }

    // The dealer's counter: a trigger over the office's front to aim at, under this
    // NetworkObject (an Interactable needs one above it), gone with the stop.
    private GameObject garageDesk;

    private void BuildGarageDesk(Transform office)
    {
        if (garageDesk != null)
            Destroy(garageDesk);
        garageDesk = new GameObject("GarageDesk");
        garageDesk.transform.SetParent(transform, false);
        garageDesk.transform.SetPositionAndRotation(office.position + office.rotation * new Vector3(0f, 1.2f, -0.6f), office.rotation);
        BoxCollider reach = garageDesk.AddComponent<BoxCollider>();
        reach.isTrigger = true;
        reach.size = new Vector3(3f, 2.4f, 1.6f);
        GarageDesk desk = garageDesk.AddComponent<GarageDesk>();
        typeof(Interactable).GetField("prompt", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.SetValue(desk, "E - Otobüs galerisi");
    }

    private void BuildTireShop()
    {
        // Ahead of the bus, else behind it, a little further back if need be - wherever there's
        // ground (the route's ground has gaps in town).
        Vector3 preferred = LayoutFor(CurrentStop).tireShop ?? tireShopLocal;
        Vector3 spot = StopPoint(preferred);
        foreach (Vector3 local in new[] { preferred, new Vector3(-tireShopLocal.x + 6f, 0f, tireShopLocal.z),
                                          tireShopLocal + new Vector3(0f, 0f, 4f), new Vector3(-tireShopLocal.x + 6f, 0f, tireShopLocal.z + 4f) })
        {
            Vector3 candidate = StopPoint(local);
            Vector3 ground = Ground(candidate);
            if (ground != candidate && Mathf.Abs(ground.y - stopPosition.Value.y) < 3f)
            {
                spot = ground;
                break;
            }
        }
        tireShop = new GameObject("TireShop");
        tireShop.transform.SetParent(transform, false);
        tireShop.transform.SetPositionAndRotation(spot, StopRotation);
        // Its own concrete apron, so it stands on something even over a gap in the ground.
        AddShopPart(PrimitiveType.Cube, new Vector3(0f, -0.1f, -0.5f), new Vector3(9f, 0.3f, 7f), new Color(0.55f, 0.55f, 0.53f));

        if (tireShopModel != null)
        {
            GameObject model = Instantiate(tireShopModel, tireShop.transform);
            model.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
            // "LASTİKÇİ" on the model's blank sign board (its Sign_Yellow part), facing the road.
            foreach (Renderer part in model.GetComponentsInChildren<Renderer>())
            {
                if (part.sharedMaterial == null || !part.sharedMaterial.name.StartsWith("Sign_Yellow"))
                    continue;
                Bounds board = part.bounds;
                Vector3 boardCenter = tireShop.transform.InverseTransformPoint(board.center);
                float frontZ = float.MaxValue;
                for (int i = 0; i < 8; i++)
                {
                    Vector3 corner = board.center + Vector3.Scale(board.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                    frontZ = Mathf.Min(frontZ, tireShop.transform.InverseTransformPoint(corner).z);
                }
                AddShopSignText(new Vector3(boardCenter.x, boardCenter.y, frontZ - 0.03f), Color.black);
                break;
            }
        }
        else
        {
            // A small open garage with stacked tires and a sign.
            Color wall = new Color(0.82f, 0.8f, 0.74f);
            AddShopPart(PrimitiveType.Cube, new Vector3(0f, 1.8f, 2.5f), new Vector3(7f, 3.6f, 0.2f), wall);
            AddShopPart(PrimitiveType.Cube, new Vector3(-3.4f, 1.8f, 0f), new Vector3(0.2f, 3.6f, 5f), wall);
            AddShopPart(PrimitiveType.Cube, new Vector3(3.4f, 1.8f, 0f), new Vector3(0.2f, 3.6f, 5f), wall);
            AddShopPart(PrimitiveType.Cube, new Vector3(0f, 3.65f, 0f), new Vector3(7.2f, 0.15f, 5.2f), new Color(0.3f, 0.3f, 0.32f));
            for (int i = 0; i < 5; i++)
                AddShopPart(PrimitiveType.Cylinder, new Vector3(-2.6f, 0.12f + i * 0.25f, -1.6f), new Vector3(0.75f, 0.12f, 0.75f), new Color(0.07f, 0.07f, 0.08f));
            AddShopPart(PrimitiveType.Cube, new Vector3(0f, 4.2f, -2.5f), new Vector3(3f, 0.8f, 0.1f), new Color(0.95f, 0.75f, 0.1f));
            AddShopSignText(new Vector3(0f, 4.2f, -2.57f), Color.black);
        }

        // Aimed at to use it: the shop's open front.
        BoxCollider front = tireShop.AddComponent<BoxCollider>();
        front.center = new Vector3(0f, 1.5f, -1.5f);
        front.size = new Vector3(6.6f, 3f, 2f);
        front.isTrigger = true;
        TireShop shop = tireShop.AddComponent<TireShop>();
        typeof(Interactable).GetField("prompt", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
            ?.SetValue(shop, "E - Lastikçi: yıpranmış lastikleri değiştir");
    }

    // The stop's diesel pump: the model's or a placeholder island with two pumps and a sign, a
    // trigger around it to aim at (FuelPump, E). Under this NetworkObject like the tire shop.
    private void BuildFuelStation()
    {
        Vector3 local = LayoutFor(CurrentStop).fuelPump ?? fuelStationLocal;
        Vector3 spot = StopPoint(local);
        Vector3 ground = Ground(spot);
        if (ground != spot && Mathf.Abs(ground.y - stopPosition.Value.y) < 3f)
            spot = ground;
        fuelStation = new GameObject("FuelStation");
        fuelStation.transform.SetParent(transform, false);
        fuelStation.transform.SetPositionAndRotation(spot, StopRotation);

        if (fuelStationModel != null)
        {
            GameObject model = Instantiate(fuelStationModel, fuelStation.transform);
            model.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
        }
        else
        {
            AddPart(fuelStation.transform, PrimitiveType.Cube, new Vector3(0f, 0.1f, 0f), new Vector3(4.2f, 0.2f, 1.3f), new Color(0.75f, 0.74f, 0.7f));
            foreach (float x in new[] { -1f, 1f })
            {
                AddPart(fuelStation.transform, PrimitiveType.Cube, new Vector3(x, 1.05f, 0f), new Vector3(0.7f, 1.7f, 0.5f), new Color(0.85f, 0.12f, 0.1f));
                AddPart(fuelStation.transform, PrimitiveType.Cube, new Vector3(x, 1.45f, -0.26f), new Vector3(0.5f, 0.35f, 0.02f), new Color(0.05f, 0.05f, 0.06f));
            }
            AddPart(fuelStation.transform, PrimitiveType.Cube, new Vector3(0f, 2.5f, 0f), new Vector3(2.4f, 0.5f, 0.1f), new Color(0.95f, 0.95f, 0.92f));
            GameObject textObj = new GameObject("PumpSign");
            textObj.transform.SetParent(fuelStation.transform, false);
            textObj.transform.localPosition = new Vector3(0f, 2.5f, -0.07f);
            Font font = UiTheme.Font;
            TextMesh text = textObj.AddComponent<TextMesh>();
            text.font = font;
            text.text = "MOTORİN";
            text.fontSize = 60;
            text.characterSize = 0.045f;
            text.anchor = TextAnchor.MiddleCenter;
            text.color = new Color(0.1f, 0.3f, 0.7f);
            textObj.GetComponent<MeshRenderer>().sharedMaterial = UiTheme.Text3DMaterial;
        }

        BoxCollider reach = fuelStation.AddComponent<BoxCollider>();
        reach.center = new Vector3(0f, 1.1f, 0f);
        reach.size = new Vector3(4.4f, 2.4f, 1.8f);
        reach.isTrigger = true;
        FuelPump pump = fuelStation.AddComponent<FuelPump>();
        typeof(Interactable).GetField("prompt", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
            ?.SetValue(pump, "E - Tabancayı al");
        // The model's hose outlet and resting nozzle, if it has them.
        Transform anchor = null;
        GameObject resting = null;
        foreach (Transform t in fuelStation.GetComponentsInChildren<Transform>(true))
        {
            if (t.name == "Point_HoseAnchor")
                anchor = t;
            else if (resting == null && t.name.StartsWith("Nozzle"))
                resting = t.gameObject;
        }
        pump.Configure(anchor, resting);
    }

    private static void AddPart(Transform parent, PrimitiveType shape, Vector3 localPosition, Vector3 scale, Color color)
    {
        GameObject part = RuntimeMaterials.Primitive(shape);
        Destroy(part.GetComponent<Collider>());
        part.transform.SetParent(parent, false);
        part.transform.localPosition = localPosition;
        part.transform.localScale = scale;
        part.GetComponent<Renderer>().material.color = color;
    }

    // "LASTİKÇİ" in shop space (a TextMesh reads from its -Z side - the road's).
    private void AddShopSignText(Vector3 localPosition, Color color)
    {
        GameObject textObj = new GameObject("ShopText");
        textObj.transform.SetParent(tireShop.transform, false);
        textObj.transform.localPosition = localPosition;
        Font font = UiTheme.Font;
        TextMesh text = textObj.AddComponent<TextMesh>();
        text.font = font;
        text.text = "LASTİKÇİ";
        text.fontSize = 60;
        text.characterSize = 0.06f;
        text.anchor = TextAnchor.MiddleCenter;
        text.color = color;
        textObj.GetComponent<MeshRenderer>().sharedMaterial = UiTheme.Text3DMaterial;
    }

    private void AddShopPart(PrimitiveType shape, Vector3 localPosition, Vector3 scale, Color color)
    {
        GameObject part = RuntimeMaterials.Primitive(shape);
        part.transform.SetParent(tireShop.transform, false);
        part.transform.localPosition = localPosition;
        part.transform.localScale = scale;
        part.GetComponent<Renderer>().material.color = color;
    }

    private void AddMarketPart(PrimitiveType shape, Vector3 localPosition, Vector3 scale, Color color)
    {
        GameObject part = RuntimeMaterials.Primitive(shape);
        Destroy(part.GetComponent<Collider>());
        part.transform.SetParent(marketStand.transform, false);
        part.transform.localPosition = localPosition;
        part.transform.localScale = scale;
        part.GetComponent<Renderer>().material.color = color;
    }

    // The route's buildings and roadside grass where the stop is (the terminal is big) are
    // hidden while it's there.
    private static void ClearBuildingsUnder(GameObject stop)
    {
        if (stop == null)
            return;
        Renderer[] renderers = stop.GetComponentsInChildren<Renderer>();
        if (renderers.Length == 0)
            return;
        Bounds area = renderers[0].bounds;
        foreach (Renderer r in renderers)
        {
            if (!(r is MeshRenderer) || r.GetComponent<TextMesh>() == null)
                area.Encapsulate(r.bounds);
        }
        area.Expand(new Vector3(4f, 200f, 4f));
        RouteBuildings.Instance?.ClearArea(area);
        RoadsideGrass.Instance?.ClearArea(area);
        RouteSigns.Instance?.ClearArea(area);
    }

    // The stop's name on its sign, at Point_SignText. The bus stop's sign faces the road; the
    // rest stop's pylon faces the oncoming traffic, and its building carries the name too.
    private void AddSignText()
    {
        string name = CurrentStop switch
        {
            StopKind.RestStop => "MOLA TESİSİ",
            StopKind.Terminal => OriginName.ToUpper(Turkish),
            _ => DestinationName.ToUpper(Turkish),
        };
        StopLayout layout = LayoutFor(CurrentStop);
        if (UsesTerminalModel(CurrentStop))
        {
            AddText(layout.signText, Quaternion.identity, name, 0.14f); // the big sign over the terminal
        }
        else if (UsesRestStopModel(CurrentStop))
        {
            AddText(layout.signText, Quaternion.LookRotation(Vector3.left, Vector3.up), name, 0.045f);
            if (layout.facadeText.HasValue)
                AddText(layout.facadeText.Value, Quaternion.identity, name, 0.09f);
        }
        else
        {
            AddText(layout.signText, Quaternion.identity, name, 0.03f);
        }
    }

    // Text in stop space; a TextMesh reads from its -Z side, so 'rotation' turns that to face out.
    private void AddText(Vector3 localPosition, Quaternion localRotation, string value, float characterSize)
    {
        GameObject textObj = new GameObject("SignText");
        textObj.transform.SetParent(stopVisual.transform, false);
        textObj.transform.SetLocalPositionAndRotation(localPosition, localRotation);
        Font font = UiTheme.Font;
        TextMesh text = textObj.AddComponent<TextMesh>();
        text.font = font;
        text.text = value;
        text.fontSize = 60;
        text.characterSize = characterSize;
        text.anchor = TextAnchor.MiddleCenter;
        text.color = Color.white;
        textObj.GetComponent<MeshRenderer>().sharedMaterial = UiTheme.Text3DMaterial;
    }

    // A yellow bar on the road where the front door has to stop.
    private void AddDoorMark()
    {
        GameObject mark = AddPart(PrimitiveType.Cube, stopDoorLocal + new Vector3(0f, 0.02f, 0f), new Vector3(1.2f, 0.03f, 0.25f), new Color(1f, 0.85f, 0.1f));
        mark.name = "DoorMark";
        Destroy(mark.GetComponent<Collider>());
    }

    // Without the model: a platform, a pole with a sign and a bench.
    private void BuildPlaceholderStop(Color signColor)
    {
        stopVisual = new GameObject($"Stop_{CurrentStop}");
        stopVisual.transform.SetPositionAndRotation(stopPosition.Value, StopRotation);

        Color platformColor = new Color(0.6f, 0.6f, 0.62f);
        AddPart(PrimitiveType.Cube, new Vector3(0f, 0.1f, 0f), new Vector3(14f, 0.2f, 4f), platformColor);
        AddPart(PrimitiveType.Cylinder, new Vector3(-5f, 1.5f, 0f), new Vector3(0.12f, 1.5f, 0.12f), Color.gray);
        GameObject sign = AddPart(PrimitiveType.Cube, new Vector3(-5f, 3.1f, 0f), new Vector3(2.8f, 0.8f, 0.1f), signColor);
        sign.name = "Sign";
        AddPart(PrimitiveType.Cube, new Vector3(2f, 0.45f, 1.2f), new Vector3(2.5f, 0.1f, 0.6f), new Color(0.45f, 0.3f, 0.2f));
    }

    private GameObject AddPart(PrimitiveType shape, Vector3 localPosition, Vector3 scale, Color color)
    {
        GameObject part = RuntimeMaterials.Primitive(shape);
        part.transform.SetParent(stopVisual.transform, false);
        part.transform.localPosition = localPosition;
        part.transform.localScale = scale;
        Renderer renderer = part.GetComponent<Renderer>();
        renderer.material.color = color;
        return part;
    }

    // Placeholder radar: a pole with the camera box on top and a speed limit sign facing the
    // oncoming bus.
    private void RebuildRadarVisual()
    {
        if (radarVisual != null)
        {
            // Moved on: a new one replaces it; passed: it stays until out of sight.
            if (RadarAhead)
                Destroy(radarVisual);
            else
                Retire(radarVisual);
        }
        radarVisual = null;
        if (!RadarAhead)
            return;

        if (radarModel != null)
        {
            radarVisual = Instantiate(radarModel, radarPosition.Value, Quaternion.LookRotation(radarForward.Value, Vector3.up));
            radarVisual.name = "Radar";
            // glTF comes in mirrored on X: the camera arm would reach away from the road.
            radarVisual.transform.localScale = new Vector3(-1f, 1f, 1f);
            foreach (Collider c in radarVisual.GetComponentsInChildren<Collider>())
                Destroy(c);
            radarFlash.Clear();
            foreach (Renderer r in radarVisual.GetComponentsInChildren<Renderer>())
            {
                foreach (Material material in r.materials)
                {
                    if (material == null || !material.name.StartsWith("Light_"))
                        continue;
                    if (material.HasProperty(GltfEmissive))
                        radarFlash.Add((material, GltfEmissive, Color.white * 6f));
                    else if (material.HasProperty(EmissionColor))
                    {
                        material.EnableKeyword("_EMISSION");
                        radarFlash.Add((material, EmissionColor, Color.white * 6f));
                    }
                }
            }
            RouteSigns.Write(radarVisual, "Point_SignText", $"{speedLimitKmh:0}", 0.028f, Color.black, TextAnchor.MiddleCenter);
            return; // one piece on one spot: radarPosition is already on the ground
        }

        radarVisual = new GameObject("Radar");
        RoadGenerator road = RoadGenerator.Instance;
        if (road != null)
        {
            // The model speed sign (facing the oncoming bus) with the camera on its own pole
            // just past it.
            Vector3 right = Vector3.Cross(Vector3.up, radarForward.Value);
            radarVisual.transform.SetPositionAndRotation(radarPosition.Value, Quaternion.LookRotation(right, Vector3.up));
            GameObject sign = road.CreateProp("Prop_SpeedSign", radarPosition.Value, radarVisual.transform.rotation, radarVisual.transform);
            if (sign != null)
            {
                RoadGenerator.AddSignText(sign, "Point_SignText", $"{speedLimitKmh:0}", 0.04f, Color.black);
                AddRadarPart(PrimitiveType.Cylinder, new Vector3(-3f, 2.2f, 0f), Quaternion.identity, new Vector3(0.12f, 2.2f, 0.12f), Color.gray);
                AddRadarPart(PrimitiveType.Cube, new Vector3(-3f, 4.55f, 0f), Quaternion.identity, new Vector3(0.6f, 0.35f, 0.45f), new Color(0.15f, 0.15f, 0.17f));
                return;
            }
        }

        radarVisual.transform.SetPositionAndRotation(radarPosition.Value, Quaternion.LookRotation(radarForward.Value, Vector3.up));
        AddRadarPart(PrimitiveType.Cylinder, new Vector3(0f, 2.2f, 0f), Quaternion.identity, new Vector3(0.12f, 2.2f, 0.12f), Color.gray);
        AddRadarPart(PrimitiveType.Cube, new Vector3(0f, 4.55f, 0f), Quaternion.identity, new Vector3(0.45f, 0.35f, 0.6f), new Color(0.15f, 0.15f, 0.17f));
        // Limit sign: a red ring (a wider disc behind a white one) with the number in front.
        Quaternion facing = Quaternion.Euler(90f, 0f, 0f);
        AddRadarPart(PrimitiveType.Cylinder, new Vector3(0f, 3.3f, -0.08f), facing, new Vector3(0.9f, 0.02f, 0.9f), new Color(0.85f, 0.1f, 0.1f));
        AddRadarPart(PrimitiveType.Cylinder, new Vector3(0f, 3.3f, -0.11f), facing, new Vector3(0.7f, 0.02f, 0.7f), Color.white);

        GameObject textObj = new GameObject("Limit");
        textObj.transform.SetParent(radarVisual.transform, false);
        textObj.transform.localPosition = new Vector3(0f, 3.3f, -0.14f);
        Font font = UiTheme.Font;
        TextMesh text = textObj.AddComponent<TextMesh>();
        text.font = font;
        text.text = $"{speedLimitKmh:0}";
        text.fontSize = 60;
        text.characterSize = 0.045f;
        text.anchor = TextAnchor.MiddleCenter;
        text.color = Color.black;
        textObj.GetComponent<MeshRenderer>().sharedMaterial = UiTheme.Text3DMaterial;
    }

    private void AddRadarPart(PrimitiveType shape, Vector3 localPosition, Quaternion localRotation, Vector3 scale, Color color)
    {
        GameObject part = RuntimeMaterials.Primitive(shape);
        Destroy(part.GetComponent<Collider>()); // roadside dressing, not something to crash into
        part.transform.SetParent(radarVisual.transform, false);
        part.transform.SetLocalPositionAndRotation(localPosition, localRotation);
        part.transform.localScale = scale;
        part.GetComponent<Renderer>().material.color = color;
    }

    // The checkpoint: the PoliceCheckpoint model, or a placeholder police car with its light
    // bar, an officer at the lane's edge, cones leading onto the shoulder and a warning sign
    // for the oncoming bus. Checkpoint space: +Z the way traffic goes, +X away from the road.
    private void RebuildPoliceVisual()
    {
        if (officer != null)
        {
            // Done: he says goodbye and walks off; moved: a new one with the new checkpoint.
            if (PoliceAhead)
                Destroy(officer.gameObject);
            else
                officer.Leave();
            officer = null;
        }
        if (policeVisual != null)
        {
            if (PoliceAhead)
                Destroy(policeVisual);
            else
                Retire(policeVisual); // the car and its lights stay by the road behind
        }
        policeVisual = null;
        policeLights.Clear();
        if (!PoliceAhead)
            return;

        Quaternion rotation = Quaternion.LookRotation(policeForward.Value, Vector3.up);
        if (policeModel != null)
        {
            policeVisual = Instantiate(policeModel, policePosition.Value, rotation);
            policeVisual.name = "PoliceCheckpoint";
            foreach (Renderer r in policeVisual.GetComponentsInChildren<Renderer>())
            {
                foreach (Material material in r.materials)
                {
                    if (material != null && material.name.StartsWith("Light_"))
                        AddPoliceLight(material);
                }
            }
            AddPoliceSignText();
            SettleOnGround(policeVisual);
            Transform standing = FindPoliceChild("Officer");
            SpawnOfficer(standing != null ? standing.position : policeVisual.transform.TransformPoint(policeBusStopLocal + new Vector3(1.9f, 0f, 1.5f)), rotation);
            if (standing != null && officer != null)
                standing.gameObject.SetActive(false);
            return;
        }

        policeVisual = new GameObject("PoliceCheckpoint");
        policeVisual.transform.SetPositionAndRotation(policePosition.Value, rotation);
        Color navy = new Color(0.08f, 0.16f, 0.4f);
        AddPolicePart(PrimitiveType.Cube, new Vector3(0f, 0.75f, 0f), new Vector3(1.8f, 0.9f, 4.6f), Color.white);
        AddPolicePart(PrimitiveType.Cube, new Vector3(0f, 1.45f, -0.3f), new Vector3(1.6f, 0.55f, 2.4f), new Color(0.2f, 0.25f, 0.3f));
        AddPolicePart(PrimitiveType.Cube, new Vector3(0f, 0.8f, 0f), new Vector3(1.82f, 0.18f, 4.62f), navy);
        AddPoliceLight(AddPolicePart(PrimitiveType.Cube, new Vector3(-0.35f, 1.8f, -0.3f), new Vector3(0.6f, 0.14f, 0.25f), new Color(0.1f, 0.3f, 1f)).GetComponent<Renderer>().material);
        AddPoliceLight(AddPolicePart(PrimitiveType.Cube, new Vector3(0.35f, 1.8f, -0.3f), new Vector3(0.6f, 0.14f, 0.25f), new Color(1f, 0.1f, 0.1f)).GetComponent<Renderer>().material);

        // The officer, in a hi-vis vest, beside where the bus stops.
        Vector3 officerSpot = policeBusStopLocal + new Vector3(1.9f, 0f, 1.5f);
        SpawnOfficer(policeVisual.transform.TransformPoint(officerSpot), rotation);
        if (officer == null)
        {
            AddPolicePart(PrimitiveType.Capsule, officerSpot + new Vector3(0f, 0.9f, 0f), new Vector3(0.5f, 0.9f, 0.5f), navy);
            AddPolicePart(PrimitiveType.Cube, officerSpot + new Vector3(0f, 1.2f, 0f), new Vector3(0.55f, 0.45f, 0.4f), new Color(0.85f, 1f, 0.1f));
        }

        // Cones from the lane's edge out onto the shoulder, leading the bus in.
        for (int i = 0; i < 6; i++)
            AddPolicePart(PrimitiveType.Cylinder, new Vector3(-1.6f + i * 0.15f, 0.35f, -60f + i * 8f), new Vector3(0.35f, 0.35f, 0.35f), new Color(1f, 0.45f, 0.05f));

        AddPolicePart(PrimitiveType.Cube, new Vector3(0.5f, 1.9f, -90f), new Vector3(1.6f, 1f, 0.08f), new Color(0.95f, 0.8f, 0.1f));
        AddPolicePart(PrimitiveType.Cylinder, new Vector3(0.5f, 0.7f, -89.9f), new Vector3(0.08f, 0.7f, 0.08f), Color.gray);
        AddPoliceSignText();
    }

    // The warning sign's text, facing the oncoming bus (a TextMesh reads from its -Z side),
    // just in front of the panel.
    private void AddPoliceSignText()
    {
        GameObject textObj = new GameObject("SignText");
        textObj.transform.SetParent(policeVisual.transform, false);
        textObj.transform.SetLocalPositionAndRotation(policeSignTextLocal + new Vector3(0f, 0f, -0.1f), Quaternion.identity);
        Font font = UiTheme.Font;
        TextMesh text = textObj.AddComponent<TextMesh>();
        text.font = font;
        text.text = "DİKKAT\nTRAFİK KONTROL";
        text.fontSize = 60;
        text.characterSize = 0.022f;
        text.anchor = TextAnchor.MiddleCenter;
        text.alignment = TextAlignment.Center;
        text.color = Color.black;
        textObj.GetComponent<MeshRenderer>().sharedMaterial = UiTheme.Text3DMaterial;
    }

    // A light that flashes: the model's glTF material lights up through emissiveFactor, the
    // placeholder's URP Lit one through _EmissionColor.
    private void AddPoliceLight(Material material)
    {
        if (material.HasProperty(GltfEmissive))
        {
            Color on = material.GetColor(GltfEmissive);
            if (on.maxColorComponent < 0.05f && material.HasProperty("baseColorFactor"))
                on = material.GetColor("baseColorFactor") * 2f;
            policeLights.Add((material, GltfEmissive, on));
        }
        else if (material.HasProperty(EmissionColor))
        {
            material.EnableKeyword("_EMISSION");
            policeLights.Add((material, EmissionColor, material.color * 4f));
        }
    }

    private Transform FindPoliceChild(string name)
    {
        foreach (Transform t in policeVisual.GetComponentsInChildren<Transform>(true))
        {
            if (t.name == name)
                return t;
        }
        return null;
    }

    private void SpawnOfficer(Vector3 at, Quaternion carFacing)
    {
        if (officerTemplate == null)
            return;
        GameObject copy = Instantiate(officerTemplate, policeVisual.transform);
        copy.name = "PoliceOfficer";
        copy.SetActive(true);
        officer = copy.AddComponent<PoliceOfficer>();
        // Facing the road (the model's -X side is the lanes).
        officer.Place(at, Quaternion.LookRotation(carFacing * Vector3.left, Vector3.up));
    }

    private GameObject AddPolicePart(PrimitiveType shape, Vector3 localPosition, Vector3 scale, Color color)
    {
        GameObject part = RuntimeMaterials.Primitive(shape);
        Destroy(part.GetComponent<Collider>());
        part.transform.SetParent(policeVisual.transform, false);
        part.transform.localPosition = localPosition;
        part.transform.localScale = scale;
        part.GetComponent<Renderer>().material.color = color;
        return part;
    }

    private void Update()
    {
        // Clients don't know the bus until they look for it (for the stop's facing).
        if (vehicle == null || !vehicle.isActiveAndEnabled) // gone, or the parked scene bus after a swap
            vehicle = FindAnyObjectByType<Vehicle>();
        UpdateRadarFlash();
        TickRetired();

        // The light bar flashes, one side then the other.
        for (int i = 0; i < policeLights.Count; i++)
        {
            (Material material, int property, Color on) light = policeLights[i];
            if (light.material == null)
                continue;
            bool lit = (Mathf.FloorToInt(Time.time * 3f) + i) % 2 == 0;
            light.material.SetColor(light.property, lit ? light.on : Color.black);
        }
    }
}

public struct TripReport : INetworkSerializable
{
    public int tripNumber;
    public int fares;
    public int uncheckedTickets;
    public int lostFares;
    public int lateMinutes;
    public int latePenalty;
    public int leftBehind;
    public int leftBehindPenalty;
    public int missedStops;
    public int missedStopPenalty;
    public int tips;
    public int speedingTickets;
    public int speedingFines;
    public int policeEvasions;
    public int tachoViolations;
    public int tachoFines;
    public int supplyCosts;
    public int tireCosts;
    public int repairCosts;
    public int fuelCosts;
    public int unsignalled;
    public int arrivalBonus;
    public int lateArrivalMinutes;
    public int lateArrivalPenalty;
    public int bagsDelivered;
    public int bagBonus;
    public int undeliveredBags;
    public int undeliveredPenalty;
    public float averageSatisfaction;
    public int total;
    public int xp;

    public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
    {
        serializer.SerializeValue(ref tripNumber);
        serializer.SerializeValue(ref fares);
        serializer.SerializeValue(ref uncheckedTickets);
        serializer.SerializeValue(ref lostFares);
        serializer.SerializeValue(ref lateMinutes);
        serializer.SerializeValue(ref latePenalty);
        serializer.SerializeValue(ref leftBehind);
        serializer.SerializeValue(ref leftBehindPenalty);
        serializer.SerializeValue(ref missedStops);
        serializer.SerializeValue(ref missedStopPenalty);
        serializer.SerializeValue(ref tips);
        serializer.SerializeValue(ref speedingTickets);
        serializer.SerializeValue(ref speedingFines);
        serializer.SerializeValue(ref policeEvasions);
        serializer.SerializeValue(ref tachoViolations);
        serializer.SerializeValue(ref tachoFines);
        serializer.SerializeValue(ref supplyCosts);
        serializer.SerializeValue(ref tireCosts);
        serializer.SerializeValue(ref fuelCosts);
        serializer.SerializeValue(ref unsignalled);
        serializer.SerializeValue(ref repairCosts);
        serializer.SerializeValue(ref arrivalBonus);
        serializer.SerializeValue(ref lateArrivalMinutes);
        serializer.SerializeValue(ref lateArrivalPenalty);
        serializer.SerializeValue(ref bagsDelivered);
        serializer.SerializeValue(ref bagBonus);
        serializer.SerializeValue(ref undeliveredBags);
        serializer.SerializeValue(ref undeliveredPenalty);
        serializer.SerializeValue(ref averageSatisfaction);
        serializer.SerializeValue(ref total);
        serializer.SerializeValue(ref xp);
    }
}
