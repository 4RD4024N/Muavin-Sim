using System.Collections.Generic;
using System.Globalization;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

// The trip loop, run by the server and mirrored to everyone. Every trip runs one of the lines
// along one of the fixed routes (Ankara - Kırıkkale, Ankara - Eskişehir: Line.route, RouteSet),
// from Ankara's terminal at the route's start (the bus and the crew are brought back there -
// the day between trips): short ones open from the start,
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
    public enum StopKind : byte { None, RestStop, Destination, Terminal, Roadside }
    public enum Incident : byte { None, Crash, Breakdown }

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
        public int route;           // which of the scene's routes (RouteSet): 0 Kırıkkale, 1 Eskişehir
    }

    [Header("Lines")]
    [SerializeField] private string originName = "Ankara";
    [SerializeField] private Line[] lines =
    {
        new Line { destination = "Mamak", length = 8000f, restStopAt = 0f, fare = 250, unlockLevel = 1, demandBase = 6f, demandPerLevel = 1f },
        new Line { destination = "Hasanoğlan", length = 30000f, restStopAt = 15500f, fare = 400, unlockLevel = 2, demandBase = 9f, demandPerLevel = 1.5f },
        new Line { destination = "Elmadağ", length = 38000f, restStopAt = 15500f, fare = 500, unlockLevel = 4, demandBase = 11f, demandPerLevel = 2f },
        new Line { destination = "Kırıkkale", length = 73500f, restStopAt = 40000f, fare = 800, unlockLevel = 6, demandBase = 14f, demandPerLevel = 2.5f },
        // Ankara - Eskişehir (D200 / O-20 west): the towns where the route's sections meet. The
        // route models of 2026-10-06 lost the 299 m interchange loop at km 7: every place past
        // it is 300 m nearer than in the first models (P1 13.64 km; joints 71.85 / 132.36 / 178.87 km).
        new Line { destination = "Sincan", length = 13500f, restStopAt = 0f, fare = 300, unlockLevel = 1, demandBase = 7f, demandPerLevel = 1f, route = 1 },
        new Line { destination = "Polatlı", length = 71600f, restStopAt = 37700f, fare = 800, unlockLevel = 5, demandBase = 13f, demandPerLevel = 2.5f, route = 1 },
        new Line { destination = "Sivrihisar", length = 132100f, restStopAt = 72200f, fare = 1300, unlockLevel = 7, demandBase = 14f, demandPerLevel = 2.5f, route = 1 },
        new Line { destination = "Eskişehir", length = 224700f, restStopAt = 111700f, fare = 2000, unlockLevel = 8, demandBase = 16f, demandPerLevel = 3f, route = 1 },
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
    // The electric buses' charger beside it (Assets/Models/stops/EvCharger.glb, or a placeholder
    // cabinet), in the pump's space: on the bus's side of it, where the plug reaches the socket.
    [SerializeField] private GameObject chargerModel;
    [SerializeField] private Vector3 chargerLocal = new Vector3(-3.6f, 0f, 0f);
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

    [Header("On the way")]
    // A roadside stop part way along some legs, people waiting there to be picked up - with no
    // tickets: the conductor sells them one on board (E).
    [SerializeField, Range(0f, 1f)] private float roadsideChance = 0.6f;
    [SerializeField] private Vector2Int roadsidePeople = new Vector2Int(1, 3);
    // Someone wandering off at the rest stop, not coming back until they're found.
    [SerializeField, Range(0f, 1f)] private float lostChance = 0.35f;
    // An accident blocking a lane, or a broken-down car on the shoulder, part way along some legs.
    [SerializeField, Range(0f, 1f)] private float incidentChance = 0.5f;
    [SerializeField] private float incidentShowsUpAhead = 600f;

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
    // The terminals' sellers (Assets/Models/stops/TerminalVendors.glb: a simit cart, a tea stall
    // and a kiosk) and the rest stops' extras (RestStopExtras.glb: a stone fountain and a tea
    // garden set), each with a person tending it. The kiosk sells the galley's supply box like
    // the rest stop's market, the tea stall a glass of tea to hand a passenger, the cart a simit;
    // the fountain gives a drink. Under this NetworkObject (their interactables need one),
    // placed in the stop's own space, gone with it.
    // Trouble on the road (Passenger.Trouble, DroppedItem): every few minutes on a leg, one
    // passenger feels faint, smokes, shouts into a phone, has a crying baby - or drops their
    // phone or wallet in the aisle. One at a time. Seen to: a tip on the report; left: it ends
    // badly. A seriously ill one needs an ambulance: the bus stopped with its hazards on, it
    // comes and takes them.
    [SerializeField] private Vector2 troubleFirstAfter = new Vector2(80f, 140f);
    [SerializeField] private Vector2 troubleEvery = new Vector2(120f, 220f);
    [SerializeField] private float ambulanceArrivesAfter = 25f;
    [SerializeField] private float ambulanceWaitLimit = 240f;
    [SerializeField] private int droppedItemTip = 100;
    [SerializeField] private int ambulanceBonus = 150;
    private float nextTroubleAt = -1f;
    private int troublesHandled, troublesIgnored, troubleBonus;
    private Passenger ambulancePatient;
    private float ambulanceNeededAt, hazardStoppedFor, ambulanceCalledAt = -1f, ambulanceArrivedAt = -1f;
    private GameObject ambulanceVisual;
    private readonly List<(Renderer renderer, int slot, bool blue)> ambulanceSirens = new List<(Renderer, int, bool)>();
    private float droppedAt;
    private bool droppedHinted;
    private GameObject droppedVisual;
    private static readonly string[] DroppedNames = { "telefon", "cüzdan" };
    private static readonly string[] DroppedNamesAccusative = { "telefonu", "cüzdanı" };
    [SerializeField] private GameObject vendorsModel;
    // A motorway toll plaza (Assets/Models/environment/TollPlaza.glb, one lane wide) across the
    // road on a long leg: HGS - slow to tollPassKmh in your lane and its barrier opens, the
    // fee goes on the report; come at it faster and it stays down, and the bus breaks it - a
    // fine, and the passengers mind. The traffic slows for it too; the oncoming side's
    // barriers stand open.
    [SerializeField] private GameObject tollModel;
    [SerializeField] private int tollFee = 85;
    [SerializeField] private int tollBarrierFine = 1500;
    [SerializeField] private float tollPassKmh = 30f;
    [SerializeField] private float tollShowsUpAhead = 1200f;
    [SerializeField] private float tollMinLeg = 30000f;
    [SerializeField] private float tollBrokenPenalty = 10f;
    private static readonly float[] TollLanes = { 3f, -3f, -17f, -23f }; // ours (slow, fast), the oncoming
    private const float TollBarrierBeyond = 1.5f; // the barrier past the booth, along the road
    private float tollAt = -1f; // meters into the leg, -1: none on this one
    private bool tollPaid, tollBroken;
    private int tollCosts;
    private GameObject tollVisual;
    private readonly List<(Transform barrier, Quaternion closed, float openSign, Renderer[] red, Renderer[] green, int lane)> tollBarriers
        = new List<(Transform, Quaternion, float, Renderer[], Renderer[], int)>();
    [SerializeField] private GameObject restStopExtrasModel;
    private GameObject stopExtras;

    // The rest stop's windscreen wash kit (WashKit, with the stop's extras): the bucket's water
    // and foam (0-100) and who has the brush (NoBrushHolder: it's lying there).
    private const ulong NoBrushHolder = ulong.MaxValue;
    private readonly NetworkVariable<byte> washWater = new NetworkVariable<byte>(
        0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<byte> washFoam = new NetworkVariable<byte>(
        0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<ulong> washBrushHolder = new NetworkVariable<ulong>(
        NoBrushHolder, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    // ... and who carries the bucket (to the fountain and back), the shampoo, the hose.
    private readonly NetworkVariable<ulong> washBucketHolder = new NetworkVariable<ulong>(
        NoBrushHolder, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<ulong> washShampooHolder = new NetworkVariable<ulong>(
        NoBrushHolder, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<ulong> washHoseHolder = new NetworkVariable<ulong>(
        NoBrushHolder, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private WashKit washKit;
    private int washRouteHint;
    public int WashWater => washWater.Value;
    public int WashFoam => washFoam.Value;
    public bool WashBucketAtKit => washBucketHolder.Value == NoBrushHolder;
    public ulong WashHoseHolder => washHoseHolder.Value;
    // The kit's pieces, where they stand (every peer: the hose is drawn from its reel to its holder).
    public Vector3 WashBucketSpot => washKit != null ? washKit.BucketPosition : Vector3.zero;
    public Vector3 WashHoseReel => washKit != null ? washKit.HoseReelPosition : Vector3.zero;
    public bool HasWashKit => washKit != null;
    // How far the hose reaches from its reel.
    public const float HoseLength = 15f;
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
    // The line's route (RouteSet): every peer makes it the road.
    private readonly NetworkVariable<byte> routeIndex = new NetworkVariable<byte>(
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
    private float roadsideAt = -1f;  // meters into the leg, -1: none on this one
    private float incidentAt = -1f;
    private readonly List<NpcFollower> roadsideWaiting = new List<NpcFollower>();
    private bool roadsideDocked;
    private NpcFollower lostOne;
    private bool lostAnnounced;

    // The incident on the road (every peer builds it): what, where along the route, how far
    // right of our carriageway's center line.
    private readonly NetworkVariable<byte> incidentKind = new NetworkVariable<byte>(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<float> incidentDistance = new NetworkVariable<float>(0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    // The toll ahead (route distance of its booths, -1: none), and which of our lanes' barriers
    // are up for the bus (bits 0-1) or broken by it (bits 4-5).
    private readonly NetworkVariable<float> tollDistance = new NetworkVariable<float>(-1f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<byte> tollState = new NetworkVariable<byte>(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    public float TollRouteDistance => tollDistance.Value;
    // The ambulance come for a passenger (route space, zero: none) and its heading.
    private readonly NetworkVariable<Vector3> ambulancePosition = new NetworkVariable<Vector3>(Vector3.zero, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<Vector3> ambulanceForward = new NetworkVariable<Vector3>(Vector3.forward, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    // The stretcher brought to the bus's passenger door (route space; zero: none).
    private readonly NetworkVariable<Vector3> stretcherPosition = new NetworkVariable<Vector3>(Vector3.zero, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private bool askedForDoors;
    // A dropped phone or wallet: whose (their NetworkObjectId, 0: none), where on the bus's floor
    // (bus space), which, and who's carrying it (MaxValue: on the floor).
    private readonly NetworkVariable<ulong> droppedOwner = new NetworkVariable<ulong>(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<Vector3> droppedSpot = new NetworkVariable<Vector3>(Vector3.zero, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<byte> droppedKind = new NetworkVariable<byte>(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<ulong> droppedHolder = new NetworkVariable<ulong>(ulong.MaxValue, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    public bool HasDroppedItem => droppedOwner.Value != 0;
    public ulong DroppedItemHolder => HasDroppedItem ? droppedHolder.Value : ulong.MaxValue;
    public Vector3 DroppedItemSpot => droppedSpot.Value;
    public string DroppedItemName => DroppedNames[Mathf.Clamp(droppedKind.Value, 0, DroppedNames.Length - 1)];
    public string DroppedItemAccusative => DroppedNamesAccusative[Mathf.Clamp(droppedKind.Value, 0, DroppedNamesAccusative.Length - 1)];
    // What's written on it: its owner's first name (on their ticket too).
    public string DroppedItemClue
    {
        get
        {
            if (!HasDroppedItem || NetworkManager == null || !NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(droppedOwner.Value, out NetworkObject owner))
                return "";
            Passenger passenger = owner.GetComponent<Passenger>();
            string name = passenger != null ? passenger.PassengerName : "";
            int space = name.IndexOf(' ');
            return space > 0 ? name.Substring(0, space) : name;
        }
    }
    public float TollPassSpeed => tollPassKmh / 3.6f;
    private readonly NetworkVariable<float> incidentLateral = new NetworkVariable<float>(0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    // Where along the route this trip's terminal, rest stop and destination are (the map); -1: none.
    private readonly NetworkVariable<float> originRoute = new NetworkVariable<float>(-1f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<float> restStopRoute = new NetworkVariable<float>(-1f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<float> destinationRoute = new NetworkVariable<float>(-1f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private GameObject incidentVisual;
    private readonly List<Renderer> incidentHazards = new List<Renderer>();
    private readonly List<(Transform triangle, Material material)> incidentTriangles = new List<(Transform, Material)>();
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
    // Out-of-sight stops being taken apart a slice a frame (Dismantle): the big terminal is
    // thousands of objects and ~200 colliders - destroyed at once it held a frame up ~25 ms.
    private readonly List<(Transform node, int next)> dismantling = new List<(Transform, int)>();
    private const int DismantlePerFrame = 150;
    private float retireCheck;
    // The route (RouteSet.Version) the stop standing now was built on: one built on a route
    // that's gone since is taken down at once, not left standing (OnRouteChanged).
    private int stopRouteVersion = int.MinValue;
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
    // In route space over the network (WorldOrigin); here, in this peer's world.
    private Vector3 StopAt => WorldOrigin.ToWorld(stopPosition.Value);
    private Vector3 RadarAt => WorldOrigin.ToWorld(radarPosition.Value);
    private Vector3 PoliceAt => WorldOrigin.ToWorld(policePosition.Value);
    public Vector3 StopPosition => StopAt;
    // Along the road from the bus's front door to the stop's Point_BusDoor (+ = still ahead).
    public float DistanceToStop => distanceToStop.Value;
    public Vector3 StopDoorPoint => StopPoint(stopDoorLocal);
    public int LeftBehind => leftBehindCount.Value;
    public int TripNumber => tripNumber.Value;
    public string OriginName => $"{originCity.Value} Otogarı";
    // Where every line starts (the trip's own origin may not be set yet: StartLinePicker).
    public string OriginCity => originName;
    public string DestinationName => $"{destinationCity.Value} Otogarı";
    public string DestinationCity => destinationCity.Value.ToString();
    public Line[] Lines => lines;
    public Line CurrentLine => lines[Mathf.Clamp(lineIndex.Value, 0, lines.Length - 1)];
    public int CurrentRoute => routeIndex.Value;
    // The route's name for a line ("Ankara - Eskişehir"), from the scene's routes.
    public static string RouteTitle(Line line) => RouteSet.Instance != null && RouteSet.Instance.PathOf(line.route) != null
        ? RouteSet.Instance.PathOf(line.route).title : line.route == 1 ? "Ankara - Eskişehir" : "Ankara - Kırıkkale";
    public int CurrentLineIndex => lineIndex.Value;
    public static bool LineUnlocked(Line line) => CareerProgress.Level >= line.unlockLevel;

    // Passengers wanting to go on a line at the host's level (a few more or less each trip).
    // Lines from an older scene have no demand numbers: worked out from their place.
    public static int Demand(Line line, int index)
    {
        float baseline = line.demandBase > 0f ? line.demandBase : 6f + index * 3f;
        float perLevel = line.demandPerLevel > 0f ? line.demandPerLevel : 1f + index * 0.5f;
        float wanted = (baseline + perLevel * (CareerProgress.Level - 1)) * LineStanding.DemandFactor(line.destination);
        return Mathf.Max(1, Mathf.RoundToInt(wanted * Random.Range(0.85f, 1.15f)));
    }
    private int lastDemand;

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
    // Server: the loading screen up on every peer (a route coming in, the bus being swapped -
    // from the dev tools or the garage, whoever asked): nobody plays on while the world changes
    // under them. Down again on every peer a moment after it's done.
    private void ShowLoadingEveryone(string what) => LoadingEveryoneRpc(what);
    private void HideLoadingEveryone(float after) => LoadingDoneEveryoneRpc(after);

    [Rpc(SendTo.ClientsAndHost)]
    private void LoadingEveryoneRpc(string what) => LoadingScreen.Show(what);

    [Rpc(SendTo.ClientsAndHost)]
    private void LoadingDoneEveryoneRpc(float after) => LoadingScreen.HideAfter(after);

    public void DevForceBus(int index)
    {
        if (!IsServer || vehicle == null || swappingBus)
            return;
        Announce($"[Geliştirici] Seferdeki otobüs: {BusCatalog.Get(index).name}.");
        if (CurrentPhase == Phase.Boarding && !startPending)
            ChangeBusAtTerminal(index);
        else if (NeedsSwap(index) && CurrentPhase != Phase.Finished)
            StartCoroutine(SwapBusOnTheRoad(index)); // the body too, not only the numbers
        else if (NeedsSwap(index))
            StartCoroutine(SwapBus(index, null));
        else
            vehicle.ServerSetBusModel(index);
    }

    // Server: the bus in service swapped for another where it drives - same place, same speed,
    // the driver still at the wheel, everyone aboard where they stood or sat (a smaller bus seats
    // the ones without a seat elsewhere, or they get off), the bags in its bays (where they fit),
    // the fuel as it was.
    private System.Collections.IEnumerator SwapBusOnTheRoad(int index)
    {
        swappingBus = true;
        ShowLoadingEveryone("Otobüs değiştiriliyor...");
        yield return null; // up before the swap holds the game up
        Vehicle old = vehicle;
        BusInterior oldInterior = bus;
        Transform oldTransform = old.transform;
        Vector3 position = oldTransform.position;
        Quaternion rotation = oldTransform.rotation;
        Vector3 oldDoor = oldInterior.FrontDoorWorld;
        float speed = old.ForwardSpeed;
        bool hadDriver = old.IsOccupied;
        ulong driver = old.DriverClientId;
        BusFuel oldFuel = old.GetComponent<BusFuel>();
        float liters = oldFuel != null ? oldFuel.Liters : -1f;
        float share = oldFuel != null ? oldFuel.Share : -1f;
        bool wasElectric = oldFuel != null && oldFuel.Electric;

        // Who's aboard and where, in the bus's own space.
        var riders = new List<(PlayerController player, Vector3 local, float yaw)>();
        foreach (PlayerController player in FindObjectsByType<PlayerController>())
        {
            if (hadDriver && player.OwnerClientId == driver)
                continue;
            bool aboard = player.transform.IsChildOf(oldTransform) || oldInterior.Contains(player.transform.position + Vector3.up * 0.1f);
            if (aboard)
                riders.Add((player, oldTransform.InverseTransformPoint(player.transform.position),
                    Mathf.DeltaAngle(oldTransform.eulerAngles.y, player.transform.eulerAngles.y)));
        }
        var seated = new List<(NpcFollower follower, int seat)>();
        foreach (NpcFollower follower in tripFollowers)
        {
            if (follower != null && follower.CurrentState == NpcFollower.State.Seated)
                seated.Add((follower, follower.ClaimedSeat));
        }

        old.ServerForceExit();
        foreach ((PlayerController player, Vector3 _, float _) in riders)
            player.NetworkObject.TryRemoveParent();
        yield return null;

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
        if (made.TryGetComponent(out BusInterior madeInterior))
        {
            Vector3 shift = oldDoor - madeInterior.FrontDoorWorld;
            shift.y = 0f;
            made.transform.position += shift;
        }
        made.GetComponent<NetworkObject>().Spawn();
        vehicle = made.GetComponent<Vehicle>();
        bus = made.GetComponent<BusInterior>();
        vehicle.ServerSetBusModel(index);
        Physics.SyncTransforms();
        vehicle.ServerCarrySpeed(speed);
        // The fuel carried over - as a share between diesel and battery (litres aren't kWh).
        if (liters >= 0f && made.TryGetComponent(out BusFuel fuel))
            fuel.ServerDevSetLiters(fuel.Electric == wasElectric ? Mathf.Min(liters, fuel.Capacity) : share * fuel.Capacity);

        // The passengers in their seats (claimed again in the new bus), or elsewhere.
        bus.ResetSeats();
        int offBus = 0;
        foreach ((NpcFollower follower, int seat) in seated)
        {
            int claimed = seat >= 0 && seat < bus.SeatCount ? bus.ClaimSeat(seat) : -1;
            if (claimed != seat)
                claimed = bus.ClaimSeat();
            if (claimed < 0)
            {
                follower.ServerDeactivate();
                tripFollowers.Remove(follower);
                offBus++;
                continue;
            }
            follower.ServerReseat(bus, claimed);
        }
        int bagsLost = 0;
        foreach (BaggagePickup bag in BaggagePickup.All)
        {
            if (bag != null && !bag.ServerRestowAfterSwap())
                bagsLost++;
        }
        foreach ((PlayerController player, Vector3 local, float yaw) in riders)
        {
            if (player != null)
                player.MoveIntoBusOwnerRpc(WorldOrigin.ToRoute(made.transform.TransformPoint(local)), made.transform.eulerAngles.y + yaw);
        }

        // The driver back at the wheel a moment later - after the speed has reached them.
        yield return new WaitForSeconds(0.15f);
        if (hadDriver && NetworkManager.ConnectedClients.ContainsKey(driver))
            vehicle.ServerTakeDriver(driver);
        swappingBus = false;
        HideLoadingEveryone(0.6f);
        Debug.Log($"[Buses] Swapped on the road: {BusCatalog.Get(index).name} ({vehicle.BodyModel}) at {speed * 3.6f:0} km/h.");
        if (offBus > 0)
            Announce($"Yeni otobüste koltuk yetmedi: {offBus} yolcu indi.");
        if (bagsLost > 0)
            Announce($"{bagsLost} bagaj yeni otobüsün bölmelerine sığmadı.");
    }

    // At the terminal before setting off: the bus changed where it stands - the new one's front
    // door where the old one's was, the terminal left standing as it is (it used to be built
    // again, and on top of the last one) - and the boarding begun again around it for the new
    // bus: its seats, bays and fares, everyone back out on the platform.
    private void ChangeBusAtTerminal(int index)
    {
        if (NeedsSwap(index))
        {
            StartCoroutine(SwapBus(index, RestartBoarding));
            return;
        }
        vehicle.ServerSetBusModel(index);
        RestartBoarding();
    }

    private void RestartBoarding()
    {
        foreach (BaggagePickup bag in BaggagePickup.All)
            bag.ServerPark();
        foreach (NpcFollower follower in FindObjectsByType<NpcFollower>())
        {
            if (follower.IsActive)
                follower.ServerDeactivate();
        }
        tripFollowers.Clear();
        arrivedFollowers.Clear();
        bus.ResetSeats();
        farePerTicket = Mathf.RoundToInt(CurrentLine.fare * vehicle.Spec.fareFactor * LineStanding.FareFactor(CurrentLine.destination) / 10f) * 10;
        if (CurrentStop == StopKind.Terminal)
            FillTerminal();
        else
            BeginBoarding(); // no terminal standing here: one built around the bus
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
        ShowLoadingEveryone("Otobüs hazırlanıyor...");
        Vehicle old = vehicle;
        BusInterior oldInterior = bus != null ? bus : old.GetComponent<BusInterior>();
        Vector3 position = old.transform.position;
        Quaternion rotation = old.transform.rotation;
        Vector3 oldDoor = oldInterior != null ? oldInterior.FrontDoorWorld : position;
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
                player.LeaveBusOwnerRpc(WorldOrigin.ToRoute(curb + along * (n++ * 1.2f)));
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
        // Its front door where the old one's was (the terminal's door mark), whatever its length.
        if (made.TryGetComponent(out BusInterior madeInterior))
        {
            Vector3 shift = oldDoor - madeInterior.FrontDoorWorld;
            shift.y = 0f;
            made.transform.position += shift;
        }
        made.GetComponent<NetworkObject>().Spawn();
        vehicle = made.GetComponent<Vehicle>();
        bus = made.GetComponent<BusInterior>();
        vehicle.ServerSetBusModel(index);
        Physics.SyncTransforms();
        Debug.Log($"[Buses] In service: {BusCatalog.Get(index).name} ({vehicle.BodyModel}).");
        yield return null;
        swappingBus = false;
        then?.Invoke();
        HideLoadingEveryone(0.6f); // (a trip started next keeps it up while its route loads)
    }

    private void ChangeBus(int index)
    {
        if (vehicle == null || swappingBus || !CanChangeBus(out string why) || vehicle.BusModel == index)
            return;
        Announce($"Seferdeki otobüs: {BusCatalog.Get(index).name}.");
        if (CurrentPhase == Phase.Boarding && !startPending)
            ChangeBusAtTerminal(index);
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
    public Incident CurrentIncident => (Incident)incidentKind.Value;
    public bool IncidentBlocksLane => CurrentIncident == Incident.Crash;
    public float IncidentRouteDistance => incidentDistance.Value;
    public float IncidentLateral => incidentLateral.Value;
    public float OriginRouteDistance => originRoute.Value;
    public float RestStopRouteDistance => restStopRoute.Value;
    public float DestinationRouteDistance => destinationRoute.Value;
    public Vector3 StopPositionWorld => StopAt;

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

    private Vector3 StopPoint(Vector3 local) => StopAt + StopRotation * local;

    // Where the i-th passenger would wait with nowhere better (PlaceGroup): the stop's waiting
    // spots, then rows behind them.
    private Vector3 WaitingPoint(StopKind kind, int i)
    {
        List<Vector3> waiting = LayoutFor(kind).waiting;
        if (waiting.Count == 0)
            return StopPoint(new Vector3((i - 5.5f) * 1.1f, 0f, -0.5f));
        Vector3 local = waiting[i % waiting.Count] + new Vector3(0.4f, 0f, 1.2f) * (i / waiting.Count);
        return StopPoint(local);
    }

    // --- The waiting crowd ---
    //
    // In the stop's frame (x along the curb, z in from it): rows along the curb from the
    // model's front waiting spots inward - the strip at the curb kept clear to walk to the bus.
    // Each passenger is a group, them and their bags in a line beside them on the side away
    // from the bus's passenger door (their way there isn't through their own bags), put as near
    // the middle as there's room - abreast of the bus's middle at the terminal (the bays, where
    // the bags go), the passenger door at a roadside stop; one with no bags (they board at
    // once) in the front row by the door - with a gap to the next group, only where the
    // platform is under all of it and nothing stands in it (a pillar, a bench, a kiosk, a cart,
    // the bus). The bags stand upright on their bottoms, still, square to the curb - nothing
    // spawned inside anything for the physics to fling about.

    private const float CrowdRowStep = 1.2f, CrowdGap = 0.75f, CrowdPersonWidth = 0.7f, CrowdBagGap = 0.12f, CrowdDepth = 0.8f;
    private const int CrowdRows = 4;
    private readonly List<List<Vector2>> crowdTaken = new List<List<Vector2>>(); // per row: x stretches in use
    private readonly List<float> crowdRowZ = new List<float>();
    private StopKind crowdKind;
    private float crowdMiddle, crowdDoorX, crowdFloorY;
    private readonly Collider[] crowdHits = new Collider[16];

    private void BeginCrowd(StopKind kind)
    {
        crowdKind = kind;
        List<Vector3> waiting = LayoutFor(kind).waiting;
        float xMin = -5f, xMax = 5f, zMin = 0.5f;
        if (waiting.Count > 0)
        {
            xMin = zMin = float.MaxValue;
            xMax = float.MinValue;
            foreach (Vector3 spot in waiting)
            {
                xMin = Mathf.Min(xMin, spot.x);
                xMax = Mathf.Max(xMax, spot.x);
                zMin = Mathf.Min(zMin, spot.z);
            }
        }
        crowdTaken.Clear();
        crowdRowZ.Clear();
        for (int r = 0; r < CrowdRows; r++)
        {
            crowdTaken.Add(new List<Vector2>());
            crowdRowZ.Add(zMin - 0.3f + r * CrowdRowStep);
        }
        Quaternion toStop = Quaternion.Inverse(StopRotation);
        float areaMiddle = (xMin + xMax) * 0.5f;
        // At the terminal the bus is already beside it; a roadside stop shows up well ahead of
        // it, where its front door will draw up (Point_BusDoor).
        crowdDoorX = kind == StopKind.Terminal && bus != null ? (toStop * (bus.DoorOutsideWorld - StopAt)).x : LayoutFor(kind).door.x;
        float busMiddle = vehicle != null ? (toStop * (vehicle.transform.position - StopAt)).x : areaMiddle;
        crowdMiddle = Mathf.Clamp(kind == StopKind.Terminal ? busMiddle : crowdDoorX, xMin - 3f, xMax + 3f);
        crowdFloorY = Floor(StopPoint(new Vector3(crowdMiddle, 0f, crowdRowZ[0])), out float floor) ? floor : StopAt.y;
    }

    // The i-th passenger's place and their bags' (none for 'bags' null): where they stand.
    private Vector3 PlaceGroup(List<BaggagePickup> bags, int i, out List<(Vector3 position, Quaternion rotation)> bagSpots)
    {
        bagSpots = new List<(Vector3, Quaternion)>();
        int count = bags != null ? bags.Count : 0;
        float width = CrowdPersonWidth;
        for (int b = 0; b < count; b++)
            width += CrowdBagGap + bags[b].Size.x;

        float y = crowdFloorY;
        if (!FindCrowdRoom(width, count == 0 ? crowdDoorX : crowdMiddle, count == 0 ? 5f : 1.6f, out float left, out float z))
        {
            // Nowhere left on the platform: the stop's own spots (with the bags beside them).
            Vector3 spot = Ground(WaitingPoint(crowdKind, i));
            Vector3 local = Quaternion.Inverse(StopRotation) * (spot - StopAt);
            left = local.x - CrowdPersonWidth * 0.5f;
            z = local.z;
            y = spot.y;
        }
        // Them at the end toward the door, their bags trailing away from it.
        bool doorRight = crowdDoorX > left + width * 0.5f;
        float sign = doorRight ? -1f : 1f;
        float personX = doorRight ? left + width - CrowdPersonWidth * 0.5f : left + CrowdPersonWidth * 0.5f;
        float cursor = personX + sign * CrowdPersonWidth * 0.5f;
        for (int b = 0; b < count; b++)
        {
            Vector3 size = bags[b].Size;
            cursor += sign * CrowdBagGap;
            float x = cursor + sign * size.x * 0.5f;
            cursor += sign * size.x;
            Vector3 at = StopPoint(new Vector3(x, 0f, z));
            at.y = (Floor(at, out float floor) ? floor : y) + size.y * 0.5f + 0.02f;
            bagSpots.Add((at, StopRotation * Quaternion.Euler(0f, Random.Range(-6f, 6f), 0f)));
        }
        Vector3 stand = StopPoint(new Vector3(personX, 0f, z));
        stand.y = Floor(stand, out float under) ? under : y;
        return stand;
    }

    // A free stretch 'width' long in one of the rows, nearest 'middle' (each row further back
    // counting as 'rowCost' meters further along): its left end and the row's z, and it's taken.
    private bool FindCrowdRoom(float width, float middle, float rowCost, out float left, out float z)
    {
        left = z = 0f;
        int bestRow = -1;
        float best = float.MaxValue;
        for (int r = 0; r < crowdRowZ.Count; r++)
        {
            for (int k = 0; k < 200; k++)
            {
                float offset = ((k + 1) / 2) * 0.25f * (k % 2 == 0 ? 1f : -1f);
                float cost = Mathf.Abs(offset) + r * rowCost;
                if (cost >= best)
                    break;
                float x0 = middle + offset - width * 0.5f;
                if (!CrowdRowFree(r, x0, width) || !CrowdGroundClear(x0, width, crowdRowZ[r]))
                    continue;
                best = cost;
                bestRow = r;
                left = x0;
                break;
            }
        }
        if (bestRow < 0)
            return false;
        z = crowdRowZ[bestRow];
        crowdTaken[bestRow].Add(new Vector2(left - CrowdGap * 0.5f, left + width + CrowdGap * 0.5f));
        return true;
    }

    private bool CrowdRowFree(int row, float x0, float width)
    {
        float from = x0 - CrowdGap * 0.5f, to = x0 + width + CrowdGap * 0.5f;
        foreach (Vector2 taken in crowdTaken[row])
        {
            if (from < taken.y && to > taken.x)
                return false;
        }
        return true;
    }

    // The platform (at the crowd's floor height) under both ends and the middle, and nothing
    // solid standing in the stretch from just over the floor to head height.
    private bool CrowdGroundClear(float x0, float width, float z)
    {
        for (int k = 0; k <= 2; k++)
        {
            Vector3 at = StopPoint(new Vector3(x0 + width * 0.5f * k, 0f, z));
            if (!Floor(at, out float floor) || Mathf.Abs(floor - crowdFloorY) > 0.1f)
                return false;
        }
        Vector3 middle = StopPoint(new Vector3(x0 + width * 0.5f, 0f, z));
        middle.y = crowdFloorY + 0.25f + 0.85f;
        int hits = Physics.OverlapBoxNonAlloc(middle, new Vector3(width * 0.5f, 0.85f, CrowdDepth * 0.5f), crowdHits, StopRotation, ~0, QueryTriggerInteraction.Ignore);
        for (int h = 0; h < hits; h++)
        {
            Collider hit = crowdHits[h];
            // The trip's own people and bags are kept apart by the rows; players walk off.
            if (hit.GetComponentInParent<NpcFollower>() != null || hit.GetComponentInParent<BaggagePickup>() != null
                || hit.GetComponentInParent<PlayerController>() != null)
                continue;
            return false;
        }
        return true;
    }

    // The walkable surface under a point: the highest within 1.5 m above it and 3 m below it -
    // not a roof over it - ignoring the bus, people and bags.
    private bool Floor(Vector3 point, out float height)
    {
        height = point.y;
        float best = float.MaxValue;
        foreach (RaycastHit hit in Physics.RaycastAll(point + Vector3.up * 1.5f, Vector3.down, 4.5f, ~0, QueryTriggerInteraction.Ignore))
        {
            if (hit.collider.GetComponentInParent<Vehicle>() != null || hit.collider.GetComponentInParent<NetworkObject>() != null)
                continue;
            if (hit.distance < best)
            {
                best = hit.distance;
                height = hit.point.y;
            }
        }
        return best < float.MaxValue;
    }

    public override void OnNetworkSpawn()
    {
        // The line's route is the road here too (before the stops are built on it).
        // Behind the loading screen when it has to be loaded (each peer).
        routeIndex.OnValueChanged += (_, route) => RouteSet.Instance?.ActivateWithScreen(route);
        RouteSet.Instance?.Activate(routeIndex.Value);
        RouteSet.Changed += OnRouteChanged;
        WorldOrigin.Shifted += OnWorldShifted;
        stopKind.OnValueChanged += (_, _) => RebuildStopVisual();
        stopPosition.OnValueChanged += (_, _) => RebuildStopVisual();
        stopFacing.OnValueChanged += (_, _) => RebuildStopVisual();
        RebuildStopVisual();
        radarForward.OnValueChanged += (_, _) => RebuildRadarVisual();
        RebuildRadarVisual();
        policeForward.OnValueChanged += (_, _) => RebuildPoliceVisual();
        policePosition.OnValueChanged += (_, _) => RebuildPoliceVisual();
        RebuildPoliceVisual();
        ambulancePosition.OnValueChanged += (_, _) => RebuildAmbulanceVisual();
        stretcherPosition.OnValueChanged += (_, _) => RebuildAmbulanceVisual();
        RebuildAmbulanceVisual();
        droppedOwner.OnValueChanged += (_, _) => RebuildDroppedVisual();
        RebuildDroppedVisual();
        tollDistance.OnValueChanged += (_, _) => RebuildTollVisual();
        RebuildTollVisual();
        incidentKind.OnValueChanged += (_, _) => RebuildIncidentVisual();
        incidentDistance.OnValueChanged += (_, _) => RebuildIncidentVisual();
        RebuildIncidentVisual();

        if (IsServer)
            FindBus();
    }

    public override void OnDestroy()
    {
        if (Instance == this)
            Instance = null;
        RouteSet.Changed -= OnRouteChanged;
        WorldOrigin.Shifted -= OnWorldShifted;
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
        if (incidentVisual != null)
            Destroy(incidentVisual);
        if (tollVisual != null)
            Destroy(tollVisual);
        if (ambulanceVisual != null)
            Destroy(ambulanceVisual);
        foreach ((GameObject go, Bounds _) in retired)
        {
            if (go != null)
                Destroy(go);
        }
        retired.Clear();
        base.OnDestroy();
    }

    // The world's origin moved (WorldOrigin): what's built here moves with it, and the
    // server's remembered positions too.
    private void OnWorldShifted(Vector3 delta)
    {
        var moved = new HashSet<GameObject>();
        foreach (GameObject go in new[] { stopVisual, marketStand, tireShop, fuelStation, garageDesk, stopExtras, radarVisual, policeVisual, incidentVisual, tollVisual, ambulanceVisual })
        {
            if (go != null && moved.Add(go))
                go.transform.position += delta;
        }
        for (int i = 0; i < retired.Count; i++)
        {
            (GameObject go, Bounds bounds) = retired[i];
            if (go != null && moved.Add(go))
                go.transform.position += delta;
            bounds.center += delta;
            retired[i] = (go, bounds);
        }
        departurePoint += delta;
        lastBusPosition += delta;
    }

    private void Retire(GameObject go)
    {
        Bounds bounds = new Bounds(go.transform.position, Vector3.one);
        foreach (Renderer r in go.GetComponentsInChildren<Renderer>())
            bounds.Encapsulate(r.bounds);
        retired.Add((go, bounds));
    }

    // Gone now: switched off this frame (its colliders with it - nothing stands on it or hits
    // it any more), then taken apart a slice a frame.
    private void Dismantle(GameObject go)
    {
        if (go == null)
            return;
        go.SetActive(false);
        dismantling.Add((go.transform, 0));
    }

    // Another route is the road now (RouteSet). The stops left behind stood on the one that's
    // gone: they go at once, not when out of sight - both routes leave Ankara from the same
    // spot, so the old terminal would stand right across the new one (and its road), 86 m
    // from it and turned the other way, for as long as anyone was there to see it. The stop
    // standing now: on the server StartTrip takes it down itself a moment later (the trip's
    // route changes there, before the terminal is set up again); on a client it may have
    // arrived ahead of the route's load and been built on the old ground - built again.
    private void OnRouteChanged()
    {
        foreach ((GameObject go, Bounds _) in retired)
            Dismantle(go);
        retired.Clear();
        if (CurrentStop == StopKind.None || stopVisual == null)
        {
            RouteBuildings.ClearAreas(null);
            RoadsideGrass.Instance?.ClearArea(null);
            RouteSigns.Instance?.ClearArea(null);
            return;
        }
        if (!IsServer && stopRouteVersion != RouteSet.Version)
            RebuildStopVisual();
    }

    // A slice of what's being taken apart: big branches opened up, small ones destroyed whole,
    // DismantlePerFrame objects a frame; a node goes once its children are gone.
    private void TickDismantle()
    {
        int budget = DismantlePerFrame;
        while (budget > 0 && dismantling.Count > 0)
        {
            int top = dismantling.Count - 1;
            (Transform node, int next) = dismantling[top];
            if (node == null)
            {
                dismantling.RemoveAt(top);
                continue;
            }
            if (next >= node.childCount)
            {
                Destroy(node.gameObject);
                dismantling.RemoveAt(top);
                budget--;
                continue;
            }
            dismantling[top] = (node, next + 1);
            Transform child = node.GetChild(next);
            if (child.childCount > 32)
            {
                dismantling.Add((child, 0));
                continue;
            }
            Destroy(child.gameObject);
            budget -= 1 + child.childCount;
        }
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
                dismantling.Add((go.transform, 0));
            retired.RemoveAt(i);
        }
        if (retired.Count == 0 && CurrentStop == StopKind.None)
        {
            RouteBuildings.ClearAreas(null);
            RoadsideGrass.Instance?.ClearArea(null);
            RouteSigns.Instance?.ClearArea(null);
        }
    }

    private void FindBus()
    {
        vehicle = Vehicle.ServiceBus;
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

        // The first trip starts once the scene's pools are spawned and the bus has settled, on
        // the line the host picked before hosting (StartLinePicker).
        if (!tripStarted)
        {
            int? picked = StartLinePicker.TakeChosen();
            if (picked.HasValue)
                nextLine = Mathf.Clamp(picked.Value, 0, lines.Length - 1); // locked or not: the starting point asked for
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
            lastProgress = -1f; // the bus was moved to the terminal: measured afresh from there
            return;
        }

        Vector3 busPosition = vehicle.transform.position;
        Vector3 step = busPosition - lastBusPosition;
        step.y = 0f;
        lastBusPosition = busPosition;
        float stepLength = RouteStep(busPosition, step.magnitude);

        switch (CurrentPhase)
        {
            case Phase.Boarding:
                WatchPullOut(busPosition);
                if (Flat(busPosition - departurePoint).magnitude > DepartDistance)
                {
                    Depart(fromTerminal: true);
                    drivenSinceLastStop = Mathf.Max(0f, stepLength); // a dev skip away from the terminal is on the trip too
                }
                break;

            case Phase.ToRestStop:
            case Phase.ToDestination:
                drivenSinceLastStop = Mathf.Max(0f, drivenSinceLastStop + stepLength);
                float forward = Mathf.Max(0f, stepLength);
                drivenSinceRadar += forward;
                drivenSinceOffence += forward;
                drivenSincePolice += forward;
                UpdateDrivingLeg(busPosition);
                UpdateRadar(busPosition);
                UpdatePolice(busPosition);
                break;

            case Phase.RestStop:
                WatchPullOut(busPosition);
                // The break's over and someone's still out there.
                if (lostOne != null && !lostAnnounced && Now >= phaseEndsAt.Value)
                {
                    Passenger missing = lostOne.GetComponent<Passenger>();
                    if (missing != null && missing.IsLost)
                    {
                        lostAnnounced = true;
                        Announce($"{missing.PassengerName} moladan dönmedi! Mola yerinde ara - başının üstündeki işareti takip et, bulunca E.");
                    }
                }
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
        else if (!LineUnlocked(lines[Mathf.Clamp(nextLine, 0, lines.Length - 1)]))
            nextLine = HighestOpenLine(); // a locked first line (StartLinePicker) is for that trip only
        StartTrip(first: false);
    }

    private int HighestOpenLine()
    {
        int best = 0;
        for (int i = 0; i < lines.Length; i++)
        {
            if (LineUnlocked(lines[i]))
                best = i;
        }
        return best;
    }

    private bool routeLoadHeld;

    // How far the bus got along the road this step. On a fixed route it's the progress along the
    // road - backwards counts back - so reversing, turning round or circling the terminal doesn't
    // bring the next stop nearer, and a dev skip counts the road it skipped, not the straight
    // line across its bends; on the generated road, the ground covered ('flat').
    // Off the road (parked at a rest stop's apron, a pump, the tire shop) nothing is counted
    // until it's back on it - then the way it got along in all counts at once - so a nearest
    // point flipping to another bend while it stands there doesn't add or take hundreds of
    // meters. The search stays near the last answer; the whole route (it's long) is looked
    // through only after a jump, and while off the road at most once a second.
    private const float OffRoadSideways = 25f;
    private float lastProgress = -1f;
    private int progressHint;
    private float nextWideSearch;

    private float RouteStep(Vector3 busPosition, float flat)
    {
        RoadGenerator road = RoadGenerator.Instance;
        if (road == null || !road.IsFixedRoute)
            return flat;
        float progress = road.ProgressAlong(busPosition, ref progressHint, out float sideways, widen: false);
        if (sideways > OffRoadSideways)
        {
            if (Time.time < nextWideSearch)
                return 0f;
            nextWideSearch = Time.time + 1f;
            progress = road.ProgressAlong(busPosition, ref progressHint, out sideways, widen: true);
            if (sideways > OffRoadSideways)
                return 0f;
        }
        float step = lastProgress < 0f ? 0f : progress - lastProgress;
        lastProgress = progress;
        return step;
    }

    private System.Collections.IEnumerator StartTripNextFrame(bool first)
    {
        yield return null;
        StartTrip(first);
    }

    private void StartTrip(bool first)
    {
        if (vehicle == null || !vehicle.isActiveAndEnabled) // gone, or the parked scene bus after a swap
            vehicle = Vehicle.ServiceBus;
        // The host's bus in service - on its own body: swapped in first if it isn't.
        int wanted = Fleet.Active;
        if (swappingBus)
            return;
        if (NeedsSwap(wanted))
        {
            ShowLoadingEveryone("Otobüs hazırlanıyor...");
            StartCoroutine(SwapBus(wanted, () => StartTrip(first)));
            return;
        }
        // A line on a route that has to be loaded first: the loading screen up, and the trip
        // started a frame later behind it (the load holds the game up a moment).
        int wantedRoute = Mathf.Max(0, lines[Mathf.Clamp(nextLine, 0, lines.Length - 1)].route);
        if (!routeLoadHeld && RouteSet.Instance != null && RouteSet.Instance.NeedsLoad(wantedRoute))
        {
            routeLoadHeld = true;
            ShowLoadingEveryone(RouteSet.Instance.LoadingText(wantedRoute));
            StartCoroutine(StartTripNextFrame(first));
            return;
        }
        routeLoadHeld = false;
        vehicle?.ServerSetBusModel(wanted);
        lineIndex.Value = (byte)Mathf.Clamp(nextLine, 0, lines.Length - 1);
        Line line = CurrentLine;
        // The line's route becomes the road (here at once; the others from routeIndex).
        routeIndex.Value = (byte)Mathf.Max(0, line.route);
        RouteSet.Instance?.Activate(routeIndex.Value);
        HideLoadingEveryone(0.6f); // up for a route load or a bus swap: down after the first frames, everywhere
        restStopDistance = line.restStopAt;
        destinationDistance = line.length - line.restStopAt;
        // The bus sets the price too: a luxury coach's tickets cost more (BusCatalog.fareFactor).
        // ... and the line's opinion of the company (LineStanding): a well-liked one asks a little more.
        farePerTicket = Mathf.RoundToInt(line.fare * (vehicle != null ? vehicle.Spec.fareFactor : 1f) * LineStanding.FareFactor(line.destination) / 10f) * 10;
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
        // The expenses (supplies, tires, fuel, tolls, repairs) are cleared when a report takes
        // them (SendReport), so what's spent between trips - the tank filled at the terminal
        // after the report - goes on the next one, not for free; a boarding started over keeps
        // them too. Only a trip given up on the road (a dev route change) drops its own.
        if (CurrentPhase != Phase.Finished && CurrentPhase != Phase.Boarding)
            supplyCosts = tireCosts = fuelCosts = tollCosts = repairCosts = 0;
        drinkTips = 0;
        cabinSaid.Clear();
        troublesHandled = troublesIgnored = troubleBonus = 0;
        nextTroubleAt = Time.time + Random.Range(troubleFirstAfter.x, troubleFirstAfter.y);
        ambulancePatient = null;
        ambulancePosition.Value = Vector3.zero;
        ClearDroppedItem();
        unsignalled = 0;
        ClearPolice();
        // The time between trips is the driver's daily rest.
        Tachograph.Instance?.ServerNewDay();
        bagsDelivered = 0;
        drivenSinceLastStop = 0f;
        lastProgress = -1f; // maybe another route now: measured afresh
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
            road.ServerResetUnderBus(road.RightEdgeAt(road.StartDistance) - curbGap - doorOffset, toStart: true);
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
        Vector3 spot = center + right * (road.RightEdgeAt(road.StartDistance) + 3f) + Vector3.up * 0.5f;
        int n = 0;
        foreach (PlayerController player in FindObjectsByType<PlayerController>())
        {
            if (Vector3.Distance(player.transform.position, spot) > 30f)
                player.TeleportOwnerRpc(WorldOrigin.ToRoute(spot + direction * (n++ * 1.2f)));
        }
    }

    // The terminal, built around the bus where it now stands: the stop's Point_BusDoor at its
    // front door, passengers at the stop's waiting spots with their bags in front of them
    // (toward the curb).
    private void BeginBoarding()
    {
        signalledOut = false;
        PlaceStop(bus.FrontDoorWorld, BusForward, bus.DoorSideWorld, StopKind.Terminal);
        Physics.SyncTransforms(); // its platform is what they stand on
        FillTerminal();
        ParkCars();
    }

    // The cars nobody drives, back in the terminal's car park every trip: the empty bays of its
    // front row (model x 61-71, z 25.5; its +X can come mirrored, read off Point_TireShop), nose
    // out to the aisle.
    private static readonly Vector2[] CarBays = { new Vector2(61.05f, 25.5f), new Vector2(66.05f, 25.5f), new Vector2(71.05f, 25.5f) };

    private void ParkCars()
    {
        if (!UsesTerminalModel(StopKind.Terminal))
            return;
        float side = terminalLayout.tireShop.HasValue && terminalLayout.tireShop.Value.x < 0f ? -1f : 1f;
        Car[] cars = FindObjectsByType<Car>();
        System.Array.Sort(cars, (a, b) => string.CompareOrdinal(a.Id, b.Id));
        int bay = 0;
        foreach (Car car in cars)
        {
            if (bay >= CarBays.Length)
                break;
            if (car.TryGetComponent(out Vehicle vehicle) && vehicle.IsOccupied)
                continue;
            Vector2 at = CarBays[bay++];
            Vector3 spot = Ground(StopPoint(new Vector3(at.x * side, 0f, at.y)));
            car.ServerPark(spot + Vector3.up * 0.05f, StopRotation * Quaternion.Euler(0f, 90f, 0f)); // its front (-X) to +Z
        }
    }

    // The terminal that stands there now: passengers for this bus at its waiting spots, their
    // bags in front of them, and the boarding clock started.
    private void FillTerminal()
    {
        SetRouteMarks();
        NpcFollower[] pool = FindObjectsByType<NpcFollower>();
        Vector3 busPosition = vehicle.transform.position;
        Vector3 side = bus.DoorSideWorld;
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
        BeginCrowd(StopKind.Terminal);
        var groupBags = new List<BaggagePickup>();

        for (int i = 0; i < count && i < seats.Count; i++)
        {
            NpcFollower follower = pool[i];
            PassengerTicketHolder holder = follower.GetComponent<PassengerTicketHolder>();
            Passenger passenger = follower.GetComponent<Passenger>();

            var ticket = new PassengerTicket { seatIndex = (byte)seats[i] };
            int bags = Mathf.Min(Mathf.Min(RollBagCount(), freeBags.Count), bagRoom);
            bagRoom -= bags;
            groupBags.Clear();
            for (int b = 0; b < bags; b++)
                groupBags.Add(DrawBag(freeBags));
            Vector3 standAt = PlaceGroup(groupBags, i, out List<(Vector3 position, Quaternion rotation)> bagSpots);
            for (int b = 0; b < bags; b++)
            {
                BaggagePickup bag = groupBags[b];
                short code = NewCode(usedCodes);
                ticket.SetSlot(b, bag.SizeCategory, bag.ColorIndex, code);
                ticket.bagCount = (byte)(b + 1);
                bag.ServerAssign(code, bagSpots[b].position, bagSpots[b].rotation);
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

    // How often each size is handed out (the pool holds as many of each): backpacks rarely.
    [SerializeField] private float[] bagSizeWeights = { 0.15f, 0.5f, 0.35f }; // small, medium, large

    // A bag of a size rolled by bagSizeWeights out of 'free' (shuffled), or any left.
    private BaggagePickup DrawBag(List<BaggagePickup> free)
    {
        float total = 0f;
        foreach (float w in bagSizeWeights)
            total += w;
        float roll = Random.value * total;
        int size = bagSizeWeights.Length - 1;
        for (int i = 0; i < bagSizeWeights.Length; i++)
        {
            roll -= bagSizeWeights[i];
            if (roll <= 0f)
            {
                size = i;
                break;
            }
        }
        int pick = free.Count - 1;
        for (int i = free.Count - 1; i >= 0; i--)
        {
            if ((int)free[i].SizeCategory == size)
            {
                pick = i;
                break;
            }
        }
        BaggagePickup bag = free[pick];
        free.RemoveAt(pick);
        return bag;
    }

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
            if (hit.collider.GetComponentInParent<Vehicle>() != null)
                continue; // a bus (this one, or one on its way out)
            if (placingStop && IsTripStructure(hit.collider.transform))
                continue; // a stop being placed stands on the ground, never on the last one's platform
            if (hit.collider.GetComponentInParent<NetworkObject>() != null)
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
        if (fromTerminal)
            SetRouteMarks();
        ScheduleLegEvents();
    }

    // Some legs get a roadside stop with people waiting, some an accident or a breakdown ahead
    // (not both at the same spot).
    private void ScheduleLegEvents()
    {
        roadsideAt = legLength > 5000f && Random.value < roadsideChance ? Random.Range(0.3f, 0.65f) * legLength : -1f;
        incidentAt = legLength > 4000f && Random.value < incidentChance ? Random.Range(0.25f, 0.8f) * legLength : -1f;
        if (roadsideAt > 0f && incidentAt > 0f && Mathf.Abs(roadsideAt - incidentAt) < 2000f)
            incidentAt = -1f;
        // A toll on a long leg, clear of the roadside stop and the incident, not by the leg's end.
        tollAt = tollModel != null && legLength >= tollMinLeg ? Random.Range(0.3f, 0.7f) * legLength : -1f;
        foreach (float other in new[] { roadsideAt, incidentAt })
        {
            if (tollAt > 0f && other > 0f && Mathf.Abs(other - tollAt) < 3000f)
                tollAt = other < tollAt ? other + 3000f : other - 3000f;
        }
        if (tollAt > legLength - 4000f || tollAt < 3000f)
            tollAt = -1f;
        roadsideWaiting.Clear();
        roadsideDocked = false;
    }

    // Where along the route the trip's stops are, for the map (the bus is at the terminal now,
    // or just leaving it).
    private void SetRouteMarks()
    {
        RoadGenerator road = RoadGenerator.Instance;
        if (road == null || !road.IsFixedRoute || bus == null)
            return;
        float progress = road.ProgressAlong(bus.FrontDoorWorld, out _);
        originRoute.Value = progress;
        restStopRoute.Value = restStopDistance > 0f ? progress + restStopDistance : -1f;
        destinationRoute.Value = progress + restStopDistance + destinationDistance;
    }

    private bool placingStop;

    // Built by the trip: a stop and its market, tire shop, fuel pumps and garage desk, or one of
    // those left behind (still standing until out of sight).
    private bool IsTripStructure(Transform part)
    {
        foreach (GameObject built in new[] { stopVisual, marketStand, tireShop, fuelStation, garageDesk, stopExtras })
        {
            if (built != null && part.IsChildOf(built.transform))
                return true;
        }
        foreach ((GameObject go, Bounds _) in retired)
        {
            if (go != null && part.IsChildOf(go.transform))
                return true;
        }
        return false;
    }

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
        stopPosition.Value = WorldOrigin.ToRoute(origin);
        stopKind.Value = (byte)kind;
    }

    private void UpdateDrivingLeg(Vector3 busPosition)
    {
        if (tollAt > 0f && drivenSinceLastStop >= tollAt - tollShowsUpAhead)
        {
            tollAt = -1f;
            PlaceToll();
        }
        UpdateToll();
        UpdateTroubles();
        UpdateAmbulance();
        UpdateDroppedItem();

        if (incidentAt > 0f && drivenSinceLastStop >= incidentAt - incidentShowsUpAhead)
        {
            incidentAt = -1f;
            PlaceIncident(Random.value < 0.6f ? Incident.Crash : Incident.Breakdown);
        }
        UpdateIncident();

        if (CurrentStop == StopKind.Roadside)
        {
            UpdateRoadside();
            return;
        }
        if (CurrentStop == StopKind.None && roadsideAt > 0f && drivenSinceLastStop >= roadsideAt - stopShowsUpAhead
            && legLength - drivenSinceLastStop > stopShowsUpAhead * 3f)
        {
            roadsideAt = -1f;
            OpenRoadsideStop();
            return;
        }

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

        if (bus.Speed >= 0.5f || !vehicle.PassengerDoorOpen)
            return;
        if (Mathf.Abs(along) <= dockAlongTolerance && sideways <= dockSideTolerance)
        {
            Arrive(wanted);
        }
        else if (Mathf.Abs(along) < 40f && Time.time >= nextDockHint)
        {
            // Stopped with the doors open, but not at the mark.
            nextDockHint = Time.time + 7f;
            string hint = Mathf.Abs(along) > dockAlongTolerance
                ? (along > 0f ? $"Ön kapı durak işaretinin {along:0.0} m gerisinde - biraz ilerle." : $"Ön kapı durak işaretini {-along:0.0} m geçti - biraz geri gel.")
                : $"Ön kapı kaldırıma {sideways:0.0} m uzak - durağa yanaş.";
            Announce(hint);
        }
    }

    // --- On the way: a roadside stop, someone lost at the break, an incident ahead ---

    // A stop stopShowsUpAhead on with a few people waiting there, no tickets: pulled in at with
    // the doors open they get on, and the conductor sells them a ticket (E). Passed: they stay.
    private void OpenRoadsideStop()
    {
        int aboard = 0;
        foreach (NpcFollower follower in tripFollowers)
        {
            if (follower != null && follower.IsActive)
                aboard++;
        }
        int room = Mathf.Min(bus.SeatCount, SeatsInService) - aboard;
        var pool = new List<NpcFollower>();
        foreach (NpcFollower follower in FindObjectsByType<NpcFollower>())
        {
            if (!follower.IsActive)
                pool.Add(follower);
        }
        int count = Mathf.Min(Mathf.Min(room, pool.Count), Random.Range(roadsidePeople.x, roadsidePeople.y + 1));
        if (count <= 0)
            return;

        PlaceStopAhead(vehicle.transform.position, StopKind.Roadside);
        Physics.SyncTransforms(); // its platform is what they stand on
        Shuffle(pool);
        roadsideWaiting.Clear();
        roadsideDocked = false;
        BeginCrowd(StopKind.Roadside);
        for (int i = 0; i < count; i++)
        {
            NpcFollower follower = pool[i];
            PassengerTicketHolder holder = follower.GetComponent<PassengerTicketHolder>();
            Passenger passenger = follower.GetComponent<Passenger>();
            bool feminine = Random.value < 0.5f;
            string name = feminine ? WomenNames[Random.Range(0, WomenNames.Length)] : MenNames[Random.Range(0, MenNames.Length)];
            holder.ServerSetTicket(name, new PassengerTicket { seatIndex = 255 }); // whichever seat is free
            passenger.ServerBeginTrip(HumanAppearance.NewSeed(feminine));
            passenger.ServerSetTicketless(true);
            follower.ServerActivateForPickup(PlaceGroup(null, i, out _), Quaternion.LookRotation(-stopFacing.Value, Vector3.up));
            tripFollowers.Add(follower);
            roadsideWaiting.Add(follower);
        }
        Announce($"İleride durakta {count} yolcu el sallıyor ({stopShowsUpAhead:0} m, sağda). Almak istersen yanaş, yolcu kapısını aç (paneldeki ARKA KAPI tuşu); biletleri yok, içeride kes (E).");
    }

    private void UpdateRoadside()
    {
        Vector3 offset = Flat(StopDoorPoint - bus.FrontDoorWorld);
        float along = Vector3.Dot(offset, stopForward);
        float sideways = (offset - stopForward * along).magnitude;
        distanceToStop.Value = along;
        if (along > 0f && along < signalCheckDistance && bus.Speed > 1f && Signalling(Vehicle.Signal.Right))
            signalledIn = true;

        roadsideWaiting.RemoveAll(follower => follower == null || !follower.IsActive);
        bool everyoneOn = roadsideWaiting.TrueForAll(follower => follower.IsAboard);
        // Gone past it, or picked them up and drove on: the stop's done with.
        if (along < -PassedStopDistance || (roadsideDocked && everyoneOn && bus.Speed > 2f))
        {
            int stranded = 0;
            foreach (NpcFollower follower in roadsideWaiting)
            {
                if (follower.IsAboard)
                    continue;
                follower.ServerDeactivate();
                tripFollowers.Remove(follower);
                stranded++;
            }
            if (!roadsideDocked)
                Announce("Duraktaki yolcuları almadan geçtin.");
            else if (stranded > 0)
                Announce($"{stranded} yolcu binemeden kalktın.");
            roadsideWaiting.Clear();
            stopKind.Value = (byte)StopKind.None;
            return;
        }

        if (!roadsideDocked && bus.Speed < 0.5f && vehicle.PassengerDoorOpen
            && Mathf.Abs(along) <= dockAlongTolerance * 2f && sideways <= dockSideTolerance * 1.5f)
        {
            roadsideDocked = true;
            if (!signalledIn)
                Unsignalled("Durağa sinyal vermeden yanaştın (sağ sinyal: X). Yolcular rahatsız oldu.");
            signalledIn = false;
            Announce($"{roadsideWaiting.Count} yolcu biniyor - biletleri yok, oturunca kes (E).");
        }
    }

    // 'follower' goes off well past 'near' (away from the bus) and won't come back by themselves.
    private void LoseAt(NpcFollower follower, Vector3 near, Vector3 awayFromBus)
    {
        Vector3 across = Vector3.Cross(Vector3.up, awayFromBus);
        Vector3 far = Ground(near + awayFromBus * Random.Range(22f, 38f) + across * Random.Range(-18f, 18f));
        follower.BeginRestStop(far, float.MaxValue, 2f);
        follower.GetComponent<Passenger>()?.ServerSetLost(true);
        lostOne = follower;
        lostAnnounced = false;
    }

    // Passenger: someone found the lost one.
    public void ServerLostPassengerFound(string name)
    {
        if (!IsServer)
            return;
        lostOne = null;
        Announce($"{name} bulundu, otobüse dönüyor.");
    }

    // incidentShowsUpAhead on along the route: a crash across one of our lanes (the traffic
    // stops for it and goes round), or a car broken down on the shoulder.
    private bool PlaceIncident(Incident kind)
    {
        RoadGenerator road = RoadGenerator.Instance;
        if (road == null || !road.IsFixedRoute || bus == null)
            return false;
        float progress = road.ProgressAlong(bus.FrontDoorWorld, out _);
        bool fastLane = Random.value < 0.5f;
        incidentLateral.Value = kind == Incident.Crash ? (fastLane ? -3f : 3f) : road.RightEdgeAt(progress + incidentShowsUpAhead) + 0.9f;
        incidentDistance.Value = progress + incidentShowsUpAhead;
        incidentKind.Value = (byte)kind;
        Announce(kind == Incident.Crash
            ? $"İleride kaza var ({incidentShowsUpAhead:0} m): {(fastLane ? "sol" : "sağ")} şerit kapalı. Yavaşla, diğer şeritten dikkatle geç."
            : $"İleride emniyet şeridinde arızalı bir araç var ({incidentShowsUpAhead:0} m) - yavaşla, dikkatli geç.");
        return true;
    }

    // --- Trouble on the road ---

    private bool AnyTrouble()
    {
        if (HasDroppedItem || ambulancePatient != null)
            return true;
        foreach (NpcFollower follower in tripFollowers)
        {
            Passenger passenger = follower != null ? follower.GetComponent<Passenger>() : null;
            if (passenger != null && passenger.CurrentTrouble != Passenger.Trouble.None)
                return true;
        }
        return false;
    }

    // Server, on a leg: when it's time and nothing else is going on, someone seated makes some.
    private void UpdateTroubles()
    {
        if (nextTroubleAt < 0f || Time.time < nextTroubleAt || AnyTrouble())
            return;
        var seated = new List<Passenger>();
        foreach (NpcFollower follower in tripFollowers)
        {
            Passenger passenger = follower != null ? follower.GetComponent<Passenger>() : null;
            if (passenger != null && follower.CurrentState == NpcFollower.State.Seated && !passenger.IsLost && passenger.IsSeated)
                seated.Add(passenger);
        }
        if (seated.Count < 2)
        {
            nextTroubleAt = Time.time + 30f;
            return;
        }
        nextTroubleAt = -1f; // the next once this one's over
        Passenger who = seated[Random.Range(0, seated.Count)];
        float roll = Random.value;
        if (roll < 0.22f)
        {
            bool serious = Random.value < 0.35f;
            who.ServerStartTrouble(serious ? Passenger.Trouble.SeriouslyIll : Passenger.Trouble.Sick);
            Announce(serious ? $"Bir yolcu ({who.PassengerName}) çok fenalaştı! Hemen ilgilen." : $"Bir yolcu ({who.PassengerName}) fenalaştı - su ya da kolonya götür.");
        }
        else if (roll < 0.42f)
            who.ServerStartTrouble(Passenger.Trouble.Smoking);
        else if (roll < 0.62f)
            who.ServerStartTrouble(Passenger.Trouble.LoudPhone);
        else if (roll < 0.8f)
            who.ServerStartTrouble(Passenger.Trouble.CryingBaby);
        else
            StartDroppedItem(who);
    }

    private void ScheduleNextTrouble() => nextTroubleAt = Time.time + Random.Range(troubleEvery.x, troubleEvery.y);

    // Server (Passenger): seen to.
    public void ServerTroubleHandled(Passenger passenger, int bonus)
    {
        if (!IsServer)
            return;
        troublesHandled++;
        troubleBonus += Mathf.Max(0, bonus);
        if (bonus > 0)
            MoneyPopFor(passenger, bonus);
        ScheduleNextTrouble();
    }

    // Server (Passenger): left until it ended by itself.
    public void ServerTroubleIgnored(Passenger passenger, Passenger.Trouble trouble)
    {
        if (!IsServer)
            return;
        troublesIgnored++;
        Announce(trouble switch
        {
            Passenger.Trouble.Smoking => "Sigara içen yolcuyu uyarmadın - kabin dumana boğuldu.",
            Passenger.Trouble.LoudPhone => "Telefonda bağıran yolcu herkesi rahatsız etti.",
            Passenger.Trouble.CryingBaby => "Bebek uzun süre ağladı - yolcular rahatsız.",
            _ => $"{passenger.PassengerName} ile kimse ilgilenmedi.",
        });
        if (trouble == Passenger.Trouble.AwaitingAmbulance && passenger == ambulancePatient)
            ambulancePatient = null;
        ScheduleNextTrouble();
    }

    private void MoneyPopFor(Passenger passenger, int amount)
    {
        if (passenger != null)
            MoneyPopClientRpc(passenger.transform.position + Vector3.up * 1.6f, amount);
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void MoneyPopClientRpc(Vector3 at, int amount) => MoneyPop.Show(at, amount);

    // --- The ambulance ---

    // Server (Passenger): seriously ill, seen to - an ambulance has to come.
    public void ServerNeedAmbulance(Passenger passenger)
    {
        if (!IsServer)
            return;
        ambulancePatient = passenger;
        ambulanceNeededAt = Time.time;
        hazardStoppedFor = 0f;
        ambulanceCalledAt = ambulanceArrivedAt = -1f;
        Announce($"{passenger.PassengerName} hastaneye gitmeli! Emniyet şeridine çek, dur ve dörtlüleri yak - 112 aranacak.");
    }

    // Server: stopped with the hazards on, the ambulance is called; it comes up behind the bus,
    // takes the passenger and stays there until the bus has gone.
    private void UpdateAmbulance()
    {
        if (ambulancePosition.Value != Vector3.zero && ambulancePatient == null && vehicle != null
            && Flat(vehicle.transform.position - WorldOrigin.ToWorld(ambulancePosition.Value)).magnitude > 200f)
        {
            ambulancePosition.Value = Vector3.zero;
            stretcherPosition.Value = Vector3.zero;
        }
        if (ambulancePatient == null)
            return;
        if (!ambulancePatient.InTrip || ambulancePatient.CurrentTrouble != Passenger.Trouble.AwaitingAmbulance)
        {
            ambulancePatient = null;
            return;
        }
        float speed = vehicle != null ? Mathf.Abs(vehicle.ForwardSpeed) : 0f;
        if (ambulanceCalledAt < 0f)
        {
            bool stopped = vehicle != null && speed < 0.5f && vehicle.CurrentSignal == Vehicle.Signal.Hazard;
            hazardStoppedFor = stopped ? hazardStoppedFor + Time.deltaTime : 0f;
            if (hazardStoppedFor > 2f)
            {
                ambulanceCalledAt = Time.time;
                Announce($"112 arandı: ambulans yolda (~{ambulanceArrivesAfter:0} sn). Hareket etme.");
            }
            else if (Time.time - ambulanceNeededAt > ambulanceWaitLimit)
            {
                Passenger patient = ambulancePatient;
                ambulancePatient = null;
                patient.ServerEndTrouble(false);
                foreach (NpcFollower follower in tripFollowers)
                {
                    if (follower != null && follower.IsAboard)
                        follower.GetComponent<Passenger>()?.AddSatisfaction(-8f);
                }
            }
            return;
        }
        if (ambulanceArrivedAt < 0f)
        {
            if (speed > 1f)
            {
                ambulanceCalledAt = -1f;
                hazardStoppedFor = 0f;
                Announce("Ambulans gelmeden hareket ettin! Dur ve dörtlüleri yak.");
                return;
            }
            if (Time.time - ambulanceCalledAt < ambulanceArrivesAfter)
                return;
            // Up behind the bus, on its door side; the crew bring the stretcher to the passenger
            // door.
            Vector3 forward = BusForward;
            Vector3 behind = vehicle.transform.position - forward * 13f + bus.DoorSideWorld * 0.6f;
            ambulanceForward.Value = forward;
            ambulancePosition.Value = WorldOrigin.ToRoute(Ground(behind));
            stretcherPosition.Value = WorldOrigin.ToRoute(Ground(bus.DoorOutsideWorld + bus.DoorSideWorld * 1.2f - forward * 1.5f));
            ambulanceArrivedAt = Time.time;
            askedForDoors = false;
            Announce("Ambulans geldi - sağlık ekibi sedyeyi kapıya getirdi.");
            return;
        }
        if (speed > 1f)
        {
            // Drove off with the crew at the door: they're left standing.
            ambulancePosition.Value = Vector3.zero;
            stretcherPosition.Value = Vector3.zero;
            ambulanceCalledAt = ambulanceArrivedAt = -1f;
            hazardStoppedFor = 0f;
            Announce("Hasta yolcu alınmadan hareket ettin! Dur ve dörtlüleri yak, ambulans yeniden çağrılacak.");
            return;
        }
        if (Time.time - ambulanceArrivedAt < 4f)
            return;
        // The passenger walks out to the stretcher: the door has to be open.
        if (vehicle != null && !vehicle.PassengerDoorOpen)
        {
            if (!askedForDoors)
            {
                askedForDoors = true;
                Announce("Yolcu kapısını aç (paneldeki ARKA KAPI tuşu) - hasta yolcu sedyeye geçecek.");
            }
            return;
        }
        Passenger leaving = ambulancePatient;
        ambulancePatient = null;
        leaving.ServerEndTrouble(true, ambulanceBonus);
        NpcFollower patientFollower = leaving.GetComponent<NpcFollower>();
        if (patientFollower != null)
        {
            tripFollowers.Remove(patientFollower);
            patientFollower.BeginLeavingNow(WorldOrigin.ToWorld(stretcherPosition.Value));
        }
        Announce($"{leaving.PassengerName} sedyeyle ambulansa alınıyor. Geçmiş olsun! Kapıyı kapatıp yola devam edebilirsin.");
    }

    // Every peer: the ambulance standing behind the bus, beacons going.
    private void RebuildAmbulanceVisual()
    {
        if (ambulanceVisual != null)
            Destroy(ambulanceVisual);
        ambulanceVisual = null;
        ambulanceSirens.Clear();
        TrafficManager traffic = TrafficManager.Instance;
        if (ambulancePosition.Value == Vector3.zero || traffic == null)
            return;
        ambulanceVisual = new GameObject("PatientAmbulance");
        GameObject car = traffic.BuildStandingCar(TrafficManager.Model.Ambulance, 0, WorldOrigin.ToWorld(ambulancePosition.Value),
            Quaternion.LookRotation(ambulanceForward.Value, Vector3.up), ambulanceVisual.transform, null);
        ambulanceSirens.AddRange(TrafficManager.SirenLamps(car));
        // The stretcher at the bus's door, along the bus, the crew at its ends.
        if (stretcherPosition.Value == Vector3.zero)
            return;
        GameObject stretcher = PropKit.Spawn("Prop_Stretcher", ambulanceVisual.transform);
        if (stretcher == null)
            return;
        stretcher.transform.SetPositionAndRotation(WorldOrigin.ToWorld(stretcherPosition.Value), Quaternion.LookRotation(ambulanceForward.Value, Vector3.up));
        int look = Mathf.RoundToInt(stretcherPosition.Value.x * 7f);
        foreach (Transform end in stretcher.GetComponentsInChildren<Transform>(true))
        {
            if ((end.name == "Point_PushHead" || end.name == "Point_PushFoot") && officerTemplate != null)
            {
                GameObject medic = RestStopCrowd.SpawnPerson(officerTemplate, ambulanceVisual.transform, end.position, end.rotation, look++);
                if (medic != null)
                    medic.AddComponent<PassengerLife>();
            }
        }
    }

    // --- A dropped phone or wallet ---

    private void StartDroppedItem(Passenger owner)
    {
        if (bus == null || owner.NetworkObject == null)
            return;
        Transform seat = bus.GetSeat(owner.SeatIndex);
        float along = seat != null ? bus.transform.InverseTransformPoint(seat.position).x : 0f;
        droppedSpot.Value = new Vector3(along + Random.Range(-1.2f, 1.2f), bus.FloorY + 0.012f, bus.AisleZ + Random.Range(-0.12f, 0.12f));
        droppedKind.Value = (byte)Random.Range(0, DroppedNames.Length);
        droppedHolder.Value = ulong.MaxValue;
        droppedOwner.Value = owner.NetworkObjectId;
        droppedAt = Time.time;
        droppedHinted = false;
    }

    private void ClearDroppedItem()
    {
        droppedOwner.Value = 0;
        droppedHolder.Value = ulong.MaxValue;
    }

    private Passenger DroppedOwner() =>
        HasDroppedItem && NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(droppedOwner.Value, out NetworkObject owner)
            ? owner.GetComponent<Passenger>() : null;

    // Server: the owner notices after a while (a hint); never found, they're upset.
    private void UpdateDroppedItem()
    {
        if (!HasDroppedItem)
            return;
        Passenger owner = DroppedOwner();
        if (owner == null || !owner.InTrip)
        {
            ClearDroppedItem();
            ScheduleNextTrouble();
            return;
        }
        if (!droppedHinted && Time.time - droppedAt > 45f && droppedHolder.Value == ulong.MaxValue)
        {
            droppedHinted = true;
            owner.Say($"{(droppedKind.Value == 0 ? "Telefonum" : "Cüzdanım")} nerede? Düşürdüm galiba... gören oldu mu?");
        }
        if (Time.time - droppedAt > 360f)
        {
            owner.AddSatisfaction(-15f);
            owner.Say("Kimse bulamadı mı yani? Çok ayıp!");
            troublesIgnored++;
            ClearDroppedItem();
            ScheduleNextTrouble();
        }
    }

    // Server (PlayerController): picked up off the floor.
    public void ServerTakeDroppedItem(ulong client)
    {
        if (IsServer && HasDroppedItem && droppedHolder.Value == ulong.MaxValue)
            droppedHolder.Value = client;
    }

    // Server (PlayerController): handed to a passenger - theirs, or not.
    public void ServerReturnDroppedItem(Passenger passenger, ulong client)
    {
        if (!IsServer || !HasDroppedItem || droppedHolder.Value != client || passenger == null)
            return;
        if (passenger.NetworkObjectId != droppedOwner.Value)
        {
            passenger.Say($"Benim değil, sağ olun. Üstünde bir isim yazmıyor mu?");
            return;
        }
        passenger.Say(droppedKind.Value == 0 ? "Aa, telefonum! Çok teşekkür ederim, Allah razı olsun!" : "Cüzdanım! Çok sağ olun, içinde her şeyim vardı!");
        passenger.AddSatisfaction(20f);
        ClearDroppedItem();
        ServerTroubleHandled(passenger, droppedItemTip);
    }

    // Every peer: the item on the floor (or in someone's hand), to aim at.
    private void RebuildDroppedVisual()
    {
        if (droppedVisual != null)
            Destroy(droppedVisual);
        droppedVisual = null;
        BusInterior interior = bus != null ? bus : Vehicle.OnServiceBus<BusInterior>();
        if (!HasDroppedItem || interior == null)
            return;
        droppedVisual = new GameObject("DroppedItem");
        droppedVisual.transform.SetParent(transform, false);
        bool phone = droppedKind.Value == 0;
        // The models (PropKit), or a few shapes.
        GameObject model = PropKit.Spawn(phone ? "Prop_Phone" : "Prop_Wallet", droppedVisual.transform);
        if (model != null)
        {
            model.transform.localPosition = phone ? new Vector3(0f, 0.01f, 0f) : Vector3.zero;
            model.transform.localRotation = Quaternion.identity;
        }
        GameObject body = model != null ? null : RuntimeMaterials.Primitive(PrimitiveType.Cube);
        if (body != null)
        {
            Destroy(body.GetComponent<Collider>());
            body.transform.SetParent(droppedVisual.transform, false);
            body.transform.localScale = phone ? new Vector3(0.075f, 0.009f, 0.155f) : new Vector3(0.11f, 0.022f, 0.09f);
            body.transform.localPosition = new Vector3(0f, body.transform.localScale.y * 0.5f, 0f);
            body.GetComponent<Renderer>().material.color = phone ? new Color(0.06f, 0.06f, 0.07f) : new Color(0.38f, 0.2f, 0.1f);
        }
        if (phone && model == null)
        {
            // Its screen, lit.
            GameObject screen = RuntimeMaterials.Primitive(PrimitiveType.Cube);
            Destroy(screen.GetComponent<Collider>());
            screen.transform.SetParent(droppedVisual.transform, false);
            screen.transform.localScale = new Vector3(0.066f, 0.002f, 0.14f);
            screen.transform.localPosition = new Vector3(0f, 0.0095f, 0f);
            Material glow = screen.GetComponent<Renderer>().material;
            glow.color = new Color(0.35f, 0.55f, 0.85f);
            glow.EnableKeyword("_EMISSION");
            glow.SetColor("_EmissionColor", new Color(0.3f, 0.5f, 0.9f) * 1.5f);
        }
        BoxCollider reach = droppedVisual.AddComponent<BoxCollider>();
        reach.isTrigger = true;
        reach.center = new Vector3(0f, 0.08f, 0f);
        reach.size = new Vector3(0.45f, 0.3f, 0.45f);
        DroppedItem item = droppedVisual.AddComponent<DroppedItem>();
        item.Configure(this, interior.transform);
        typeof(Interactable).GetField("prompt", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
            ?.SetValue(item, $"E - Yerdeki {DroppedItemAccusative} al");
    }

    // --- The motorway toll ---

    private void PlaceToll()
    {
        RoadGenerator road = RoadGenerator.Instance;
        if (road == null || !road.IsFixedRoute || bus == null || tollModel == null)
            return;
        float progress = road.ProgressAlong(bus.FrontDoorWorld, out _);
        // On a straight bit: the road turning under 3 degrees across the plaza.
        float at = progress + tollShowsUpAhead;
        for (int step = 0; step < 12; step++)
        {
            float candidate = progress + tollShowsUpAhead + step * 60f;
            if (road.SampleRoute(candidate - 80f, out _, out Vector3 before) && road.SampleRoute(candidate + 80f, out _, out Vector3 after)
                && Vector3.Angle(before, after) < 3f)
            {
                at = candidate;
                break;
            }
        }
        tollPaid = tollBroken = false;
        tollState.Value = 0;
        tollDistance.Value = at;
        Announce($"İleride otoyol gişesi ({at - progress:0} m, HGS): şeridinde {tollPassKmh:0} km/s'nin altına yavaşla, bariyer kendiliğinden açılır.");
    }

    // Server: the bus at the toll - its lane's barrier up when it comes slow enough, the fee
    // taken; through a closed one, broken and fined. Gone once the bus is well past.
    private void UpdateToll()
    {
        if (tollDistance.Value < 0f || bus == null)
            return;
        RoadGenerator road = RoadGenerator.Instance;
        if (road == null)
            return;
        Vector3 front = bus.FrontDoorWorld;
        float progress = road.ProgressAlong(front, out _);
        float toBarrier = tollDistance.Value + TollBarrierBeyond - progress;
        if (toBarrier < -300f)
        {
            tollDistance.Value = -1f;
            tollState.Value = 0;
            return;
        }
        if (!road.SampleRoute(progress, out Vector3 center, out Vector3 direction))
            return;
        float lateral = Vector3.Dot(front - center, Vector3.Cross(Vector3.up, direction));
        int lane = Mathf.Abs(lateral - TollLanes[0]) < 2.6f ? 0 : Mathf.Abs(lateral - TollLanes[1]) < 2.6f ? 1 : -1;
        byte state = tollState.Value;
        float kmh = vehicle != null ? Mathf.Abs(vehicle.ForwardSpeed) * 3.6f : 0f;
        if (lane >= 0 && toBarrier > 0f && toBarrier < 35f && kmh <= tollPassKmh + 3f && (state & (1 << lane)) == 0)
        {
            state |= (byte)(1 << lane);
            if (!tollPaid)
            {
                tollPaid = true;
                tollCosts += tollFee;
                Announce($"HGS: gişeden geçiş - {tollFee} TL (sefer raporundan düşülür).");
            }
        }
        // Through a barrier that was down: broken.
        if (lane >= 0 && !tollBroken && toBarrier < 0f && toBarrier > -6f && (state & (1 << lane)) == 0)
        {
            tollBroken = true;
            state |= (byte)(1 << (lane + 4));
            int fine = tollBarrierFine + (tollPaid ? 0 : tollFee);
            tollPaid = true;
            tollCosts += fine;
            foreach (NpcFollower follower in tripFollowers)
            {
                if (follower != null && follower.IsAboard)
                    follower.GetComponent<Passenger>()?.AddSatisfaction(-tollBrokenPenalty);
            }
            Announce($"Gişe bariyerini kırdın! Hasar ve ceza: {fine} TL. Gişeye {tollPassKmh:0} km/s'nin altında gir.");
        }
        // Down again behind the bus.
        if (toBarrier < -20f)
            state &= 0xF0;
        if (state != tollState.Value)
            tollState.Value = state;
    }

    // Every peer: a booth for each lane, both ways - ours facing the traffic that comes up,
    // the oncoming side's the other way, barriers up. The model's booth stands on its lane's
    // right: mirrored here, on the left - the driver's side.
    private void RebuildTollVisual()
    {
        if (tollVisual != null)
            Destroy(tollVisual);
        tollVisual = null;
        tollBarriers.Clear();
        RoadGenerator road = RoadGenerator.Instance;
        if (tollDistance.Value < 0f || tollModel == null || road == null || !road.SampleRoute(tollDistance.Value, out Vector3 center, out Vector3 direction))
            return;
        Vector3 right = Vector3.Cross(Vector3.up, direction);
        tollVisual = new GameObject("TollPlaza");
        for (int i = 0; i < TollLanes.Length; i++)
        {
            bool ours = i < 2;
            Vector3 at = Ground(center + right * TollLanes[i] + Vector3.up * 0.5f);
            // The model's front (+Z, where its traffic comes from) toward that traffic.
            Quaternion rotation = Quaternion.LookRotation(ours ? -direction : direction, Vector3.up);
            GameObject module = Instantiate(tollModel, at, rotation, tollVisual.transform);
            module.name = $"TollLane_{i}";
            module.transform.localScale = new Vector3(-1f, 1f, 1f);
            foreach (Collider c in module.GetComponentsInChildren<Collider>())
                Destroy(c);

            // The island and booth are solid (a box in world space: colliders dislike the mirror).
            Vector3 islandCenter = module.transform.TransformPoint(new Vector3(-2.26f, 1.25f, 0f));
            GameObject island = new GameObject("TollIsland");
            island.transform.SetParent(tollVisual.transform, false);
            island.transform.SetPositionAndRotation(islandCenter, rotation);
            BoxCollider box = island.AddComponent<BoxCollider>();
            box.size = new Vector3(1.0f, 2.5f, 8f);

            Transform barrier = null;
            var red = new List<Renderer>();
            var green = new List<Renderer>();
            Transform sign = null;
            foreach (Transform t in module.GetComponentsInChildren<Transform>(true))
            {
                if (t.name == "Toll_Barrier")
                    barrier = t;
                else if (t.name == "Toll_LaneSign")
                    sign = t;
                if (t.name.StartsWith("Toll_Light_Red") && t.TryGetComponent(out Renderer r))
                    red.Add(r);
                else if (t.name.StartsWith("Toll_Light_Green") && t.TryGetComponent(out Renderer g))
                    green.Add(g);
            }
            if (barrier != null)
            {
                // Which way round lifts its far end, with the mirror.
                Quaternion closed = barrier.localRotation;
                float sign_ = 1f;
                Renderer arm = barrier.GetComponentInChildren<Renderer>();
                if (arm != null)
                {
                    float before = arm.bounds.center.y;
                    barrier.localRotation = closed * Quaternion.Euler(0f, 0f, 80f);
                    float after = arm.bounds.center.y;
                    sign_ = after > before ? 1f : -1f;
                    barrier.localRotation = closed;
                }
                tollBarriers.Add((barrier, closed, sign_, red.ToArray(), green.ToArray(), ours ? i : -1));
            }
            if (sign != null && ours)
            {
                // "HGS" over the lane, read by the traffic coming up (outside the mirror).
                GameObject text = new GameObject("TollSignText");
                text.transform.SetParent(tollVisual.transform, false);
                Vector3 face = sign.position + rotation * Vector3.forward * 0.06f;
                text.transform.SetPositionAndRotation(face, Quaternion.LookRotation(-(rotation * Vector3.forward), Vector3.up));
                TextMesh mesh = text.AddComponent<TextMesh>();
                mesh.font = UiTheme.Font;
                mesh.text = "HGS";
                mesh.fontSize = 80;
                mesh.characterSize = 0.05f;
                mesh.anchor = TextAnchor.MiddleCenter;
                mesh.color = new Color(0.3f, 1f, 0.4f);
                text.GetComponent<MeshRenderer>().sharedMaterial = UiTheme.Text3DMaterial;
            }
        }
    }

    // Every peer: the barriers up for the bus (synced), for traffic coming through (each peer
    // from the cars it sees), always on the oncoming side; broken ones stay up. Lights to match.
    private void AnimateToll()
    {
        if (tollBarriers.Count == 0)
            return;
        byte state = tollState.Value;
        TrafficManager traffic = TrafficManager.Instance;
        float distance = tollDistance.Value;
        foreach ((Transform barrier, Quaternion closed, float sign, Renderer[] red, Renderer[] green, int lane) in tollBarriers)
        {
            if (barrier == null)
                continue;
            bool open = lane < 0
                || (state & (1 << lane)) != 0 || (state & (1 << (lane + 4))) != 0
                || (traffic != null && traffic.CarNear(distance + TollBarrierBeyond, TollLanes[lane], 30f, 12f));
            bool broken = lane >= 0 && (state & (1 << (lane + 4))) != 0;
            Quaternion target = closed * Quaternion.Euler(0f, 0f, sign * (broken ? 100f : open ? 82f : 0f));
            barrier.localRotation = Quaternion.RotateTowards(barrier.localRotation, target, 90f * Time.deltaTime);
            foreach (Renderer r in red)
                TrafficManager.SetLampGlow(r, 0, open && !broken ? Color.black : new Color(1f, 0.05f, 0.03f) * 6f);
            foreach (Renderer g in green)
                TrafficManager.SetLampGlow(g, 0, open && !broken ? new Color(0.1f, 1f, 0.2f) * 6f : Color.black);
        }
    }

    // Left well behind: cleared away.
    private void UpdateIncident()
    {
        if (CurrentIncident == Incident.None)
            return;
        RoadGenerator road = RoadGenerator.Instance;
        if (road == null || road.ProgressAlong(bus.FrontDoorWorld, out _) > incidentDistance.Value + 300f)
            incidentKind.Value = (byte)Incident.None;
    }

    // Every peer: the wrecks (or the broken-down car), warning triangles behind them, hazards.
    private void RebuildIncidentVisual()
    {
        if (incidentVisual != null)
            Destroy(incidentVisual);
        incidentVisual = null;
        incidentHazards.Clear();
        incidentTriangles.Clear();
        incidentSirens.Clear();
        Incident kind = CurrentIncident;
        RoadGenerator road = RoadGenerator.Instance;
        TrafficManager traffic = TrafficManager.Instance;
        if (kind == Incident.None || road == null || traffic == null
            || !road.SampleRoute(incidentDistance.Value, out Vector3 center, out Vector3 direction))
            return;
        Vector3 right = Vector3.Cross(Vector3.up, direction);
        Vector3 spot = Ground(center + right * incidentLateral.Value);
        incidentVisual = new GameObject("Incident");
        var random = new System.Random(Mathf.RoundToInt(incidentDistance.Value));
        var cars = new[] { TrafficManager.Model.Hatchback, TrafficManager.Model.Sedan, TrafficManager.Model.SUV, TrafficManager.Model.Wagon, TrafficManager.Model.Van };
        if (kind == Incident.Crash)
        {
            // Two cars that met: one turned across the lane, the other nosed into it.
            traffic.BuildStandingCar(cars[random.Next(cars.Length)], random.Next(8), spot + direction * 2.6f,
                Quaternion.LookRotation(Quaternion.AngleAxis(35f, Vector3.up) * direction, Vector3.up), incidentVisual.transform, incidentHazards);
            traffic.BuildStandingCar(cars[random.Next(cars.Length)], random.Next(8), Ground(spot - direction * 2.8f + right * 0.6f),
                Quaternion.LookRotation(Quaternion.AngleAxis(-20f, Vector3.up) * direction, Vector3.up), incidentVisual.transform, incidentHazards);
            WarningTriangle(Ground(spot - direction * 25f), direction);
            WarningTriangle(Ground(spot - direction * 45f), direction);
            // Help already there: an ambulance past the wrecks, a police car behind them, both
            // on the right shoulder (out of every lane the traffic uses), beacons going.
            Vector3 shoulder = center + right * (road.RightEdgeAt(incidentDistance.Value) + 1.6f);
            GameObject ambulance = traffic.BuildStandingCar(TrafficManager.Model.Ambulance, 0, Ground(shoulder + direction * 11f),
                Quaternion.LookRotation(direction, Vector3.up), incidentVisual.transform, null);
            GameObject police = traffic.BuildStandingCar(TrafficManager.Model.PoliceCar, 0, Ground(shoulder - direction * 12f),
                Quaternion.LookRotation(Quaternion.AngleAxis(10f, Vector3.up) * direction, Vector3.up), incidentVisual.transform, null);
            incidentSirens.AddRange(TrafficManager.SirenLamps(ambulance));
            incidentSirens.AddRange(TrafficManager.SirenLamps(police));
        }
        else
        {
            traffic.BuildStandingCar(cars[random.Next(cars.Length)], random.Next(8), spot,
                Quaternion.LookRotation(direction, Vector3.up), incidentVisual.transform, incidentHazards);
            WarningTriangle(Ground(spot - direction * 22f), direction);
        }
    }

    // A red warning triangle on the road, facing the traffic coming up to it.
    private void WarningTriangle(Vector3 at, Vector3 roadForward)
    {
        var triangle = new GameObject("WarningTriangle");
        triangle.transform.SetParent(incidentVisual.transform, false);
        triangle.transform.SetPositionAndRotation(at, Quaternion.LookRotation(-roadForward, Vector3.up));
        // Both faces with their own corners and normals: sharing them, the normals averaged out
        // to zero and the sun's light on it came out as a blinding, blooming glare.
        var mesh = new Mesh { name = "Triangle" };
        Vector3 left = new Vector3(-0.25f, 0.05f, 0f), top = new Vector3(0f, 0.48f, 0f), right = new Vector3(0.25f, 0.05f, 0f);
        mesh.vertices = new[] { left, top, right, left, top, right };
        mesh.normals = new[] { Vector3.back, Vector3.back, Vector3.back, Vector3.forward, Vector3.forward, Vector3.forward };
        mesh.triangles = new[] { 0, 1, 2, 5, 4, 3 };
        mesh.RecalculateBounds();
        triangle.AddComponent<MeshFilter>().sharedMesh = mesh;
        // Red paint; the glow comes only from headlights falling on it (ReflectHeadlights).
        var material = new Material(RuntimeMaterials.LitEmission != null ? RuntimeMaterials.LitEmission : RuntimeMaterials.Lit);
        material.color = new Color(0.75f, 0.04f, 0.03f);
        material.SetFloat("_Smoothness", 0.3f);
        material.EnableKeyword("_EMISSION");
        material.SetColor("_EmissionColor", Color.black);
        triangle.AddComponent<MeshRenderer>().sharedMaterial = material;
        incidentTriangles.Add((triangle.transform, material));
    }

    // A warning triangle is a retroreflector: it sends a bus's own headlights back at it - bright
    // inside the beam, ahead and close, nothing by day or with the lights off.
    private void ReflectHeadlights()
    {
        foreach ((Transform triangle, Material material) in incidentTriangles)
        {
            if (triangle == null)
                continue;
            float shine = 0f;
            foreach (Vehicle bus in Vehicle.All)
            {
                if (bus == null || !bus.isActiveAndEnabled || !bus.TryGetComponent(out BusExteriorLights lights) || lights.HeadlightLevel < 0.01f)
                    continue;
                Vector3 forward = bus.FrontRotation * Vector3.forward;
                Vector3 toTriangle = triangle.position - bus.transform.position;
                float distance = toTriangle.magnitude;
                float inBeam = Mathf.InverseLerp(0.94f, 0.995f, Vector3.Dot(forward, toTriangle / Mathf.Max(0.01f, distance)));
                float facing = Mathf.Clamp01(Vector3.Dot(triangle.forward, -toTriangle.normalized)); // its face toward the bus
                float near = Mathf.Clamp01(1f - distance / 160f);
                shine = Mathf.Max(shine, lights.HeadlightLevel * inBeam * near * near * Mathf.Max(0.3f, facing));
            }
            material.SetColor("_EmissionColor", new Color(1f, 0.06f, 0.04f) * (shine * 2.5f));
        }
    }

    // The beacons of the help at an incident.
    private readonly List<(Renderer renderer, int slot, bool blue)> incidentSirens = new List<(Renderer, int, bool)>();

    private void BlinkHazards()
    {
        bool redPhase = TrafficManager.SirenRedPhase(Time.time);
        foreach ((Renderer lamp, int slot, bool blue) in incidentSirens)
        {
            if (lamp != null)
                TrafficManager.SetLampGlow(lamp, slot, TrafficManager.SirenGlow(blue, true, redPhase));
        }
        foreach ((Renderer lamp, int slot, bool blue) in ambulanceSirens)
        {
            if (lamp != null)
                TrafficManager.SetLampGlow(lamp, slot, TrafficManager.SirenGlow(blue, true, redPhase));
        }
        if (incidentHazards.Count == 0)
            return;
        bool on = Mathf.Repeat(Time.time, 0.8f) < 0.45f;
        foreach (Renderer lamp in incidentHazards)
        {
            if (lamp == null)
                continue;
            lamp.material.color = on ? new Color(1f, 0.6f, 0.05f) : new Color(0.25f, 0.12f, 0.02f);
            lamp.material.EnableKeyword("_EMISSION");
            lamp.material.SetColor("_EmissionColor", on ? new Color(4f, 1.8f, 0.1f) : Color.black);
        }
    }

    // --- Dev tools ---

    public string ServerDevIncident(bool crash)
    {
        if (CurrentPhase != Phase.ToRestStop && CurrentPhase != Phase.ToDestination)
            return "yalnızca yolda";
        return PlaceIncident(crash ? Incident.Crash : Incident.Breakdown) ? (crash ? "İleriye kaza kondu" : "İleriye arızalı araç kondu") : "yapılamadı (sabit rota yok)";
    }

    // Dev tools (P): a passenger's trouble right now, the toll ahead.
    public string ServerDevTrouble()
    {
        if (CurrentPhase != Phase.ToRestStop && CurrentPhase != Phase.ToDestination)
            return "yalnızca yolda";
        if (AnyTrouble())
            return "şu an zaten bir olay var";
        nextTroubleAt = Time.time;
        UpdateTroubles();
        return nextTroubleAt < 0f ? "Bir yolcu olayı başladı" : "yapılamadı (en az 2 oturan yolcu gerek)";
    }

    public string ServerDevToll()
    {
        if (CurrentPhase != Phase.ToRestStop && CurrentPhase != Phase.ToDestination)
            return "yalnızca yolda";
        if (tollModel == null)
            return "gişe modeli yok";
        PlaceToll();
        return "İleriye gişe kondu";
    }

    public string ServerDevRoadsideStop()
    {
        if (CurrentPhase != Phase.ToRestStop && CurrentPhase != Phase.ToDestination)
            return "yalnızca yolda";
        if (CurrentStop != StopKind.None)
            return "şu an ileride başka bir durak var";
        OpenRoadsideStop();
        return CurrentStop == StopKind.Roadside ? "İleriye ara durak kondu" : "yapılamadı (otobüs dolu)";
    }

    public string ServerDevLosePassenger()
    {
        if (CurrentPhase != Phase.RestStop)
            return "yalnızca molada";
        foreach (NpcFollower follower in tripFollowers)
        {
            Passenger passenger = follower != null ? follower.GetComponent<Passenger>() : null;
            if (passenger == null || passenger.IsLost || follower.CurrentState != NpcFollower.State.AtRest)
                continue;
            Vector3 away = Flat(follower.transform.position - vehicle.transform.position).normalized;
            follower.ServerWanderOff(Ground(follower.transform.position + away * 30f));
            passenger.ServerSetLost(true);
            lostOne = follower;
            lostAnnounced = false;
            return $"{passenger.PassengerName} kayboldu";
        }
        return "molada dolaşan yolcu yok";
    }

    // On the road's right edge stopShowsUpAhead further on (or ahead of the bus without one).
    private void PlaceStopAhead(Vector3 busPosition, StopKind kind)
    {
        RoadGenerator road = RoadGenerator.Instance;
        // Not on an added lane, a slip road, a bridge... (RoutePath.noStops): on past it.
        float ahead = stopShowsUpAhead;
        if (road != null && road.IsFixedRoute && road.FixedPath != null)
        {
            float door = road.ProgressAlong(bus.FrontDoorWorld, out _);
            float clear = road.FixedPath.ClearForStop(door + stopShowsUpAhead);
            if (clear <= door + 60f) // the way back is behind the bus: on, however far
                clear = road.FixedPath.ClearForStop(door + stopShowsUpAhead, float.MaxValue);
            if (clear > door + 60f)
                ahead = clear - door;
        }
        if (road != null && road.SampleAhead(bus.FrontDoorWorld, ahead, out Vector3 center, out Vector3 direction))
        {
            Vector3 right = Vector3.Cross(Vector3.up, direction);
            PlaceStop(center + right * (road.RightEdgeAhead(bus.FrontDoorWorld, ahead) - curbGap), direction, right, kind);
        }
        else
        {
            Vector3 forward = BusForward;
            Vector3 side = bus.DoorSideWorld;
            PlaceStop(bus.FrontDoorWorld + forward * stopShowsUpAhead + side * stopPullOver, forward, side, kind);
        }
        signalledIn = false;
        if (kind == StopKind.Roadside)
            return; // OpenRoadsideStop says who's waiting
        Announce(kind == StopKind.RestStop
            ? $"Mola tesisi {ahead:0} m ileride, sağda. Ön kapıyı durak işaretine hizala, yolcu kapısını aç (paneldeki ARKA KAPI tuşu)."
            : $"{DestinationName} {ahead:0} m ileride. Ön kapıyı durak işaretine hizala, yolcu kapısını aç (paneldeki ARKA KAPI tuşu).");
    }

    private void Arrive(StopKind kind)
    {
        if (!signalledIn)
            Unsignalled("Durağa sinyal vermeden yanaştın (sağ sinyal: X). Yolcular rahatsız oldu.");
        signalledIn = false;
        signalledOut = false;
        Vector3 stop = StopAt;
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
            int lostIndex = tripFollowers.Count > 0 && Random.value < lostChance ? Random.Range(0, tripFollowers.Count) : -1;
            lostOne = null;
            lostAnnounced = false;
            int index = -1;
            foreach (NpcFollower follower in tripFollowers)
            {
                index++;
                if (index == lostIndex && follower.CurrentState == NpcFollower.State.Seated)
                {
                    Vector3 near = stroll.Count > 0 ? StopPoint(stroll[n++ % stroll.Count]) : stop + awayFromBus * 3f;
                    LoseAt(follower, near, awayFromBus);
                    continue;
                }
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
        if (HasDroppedItem)
        {
            troublesIgnored++;
            ClearDroppedItem();
        }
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
        // The road wears the bus (the host's fleet, Company): the line's length.
        if (vehicle != null)
            Company.Wear(vehicle.Spec.id, CurrentLine.length / 1000f);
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
            lineIndex = lineIndex.Value,
            checkedTickets = checkedTickets,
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
            tollCosts = tollCosts,
            troublesHandled = troublesHandled,
            troublesIgnored = troublesIgnored,
            troubleBonus = troubleBonus,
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
        report.total = report.fares + report.tips + report.arrivalBonus + report.bagBonus + report.troubleBonus
                       - report.latePenalty - report.leftBehindPenalty - report.missedStopPenalty
                       - report.speedingFines - report.tachoFines - report.lateArrivalPenalty - report.undeliveredPenalty
                       - report.supplyCosts - report.tireCosts - report.repairCosts - report.fuelCosts - report.tollCosts;
        report.xp = CareerProgress.XpForTrip(report.total);
        TripRating.Rate(ref report); // the passengers' marks and stars, the same on every peer
        // Taken by this report: whatever's spent from now on goes on the next.
        supplyCosts = tireCosts = fuelCosts = tollCosts = repairCosts = 0;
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
        Vector3 fromRadar = Flat(busPosition - RadarAt);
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
            position = center + Vector3.Cross(Vector3.up, direction) * (road.RightEdgeAhead(busPosition, radarShowsUpAhead) + 2.5f);
        }
        radarPosition.Value = WorldOrigin.ToRoute(Ground(position));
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
        road.ServerResetUnderBus(road.RightEdgeAt(road.StartDistance) - curbGap - doorOffset, toStart: true);
        BringCrewToStart(road);
    }

    // Dev tools: the bus 'meters' on along the route (not past a stop that's up ahead).
    public string ServerDevSkipAhead(float meters)
    {
        RoadGenerator road = RoadGenerator.Instance;
        if (!IsServer || road == null || !road.IsFixedRoute || vehicle == null || bus == null)
            return "yapılamadı (bulunamadı)";
        float now = road.ProgressAlong(vehicle.transform.position, out _);
        float to = now + meters;
        if (CurrentStop != StopKind.None)
        {
            float stop = road.ProgressAlong(StopAt, out _);
            if (stop > now + 60f) // not the one the bus stands at
                to = Mathf.Min(to, stop - 300f);
        }
        if (to <= now + 50f || to > road.RouteLength - 100f)
            return "yapılamadı (önde durak var ya da rota bitiyor)";
        road.ServerPutBusAt(to, road.RoadWidth * 0.25f);
        return $"Otobüs rotada {(to - now) / 1000f:0.0} km ileri alındı (km {(to - road.StartDistance) / 1000f:0.0})";
    }

    // Dev tools: a trip on the other route now (its longest line, whatever the level).
    public string ServerDevOtherRoute()
    {
        if (!IsServer || swappingBus || startPending)
            return "yapılamadı (şimdi değil)";
        int route = RouteSet.Instance != null && RouteSet.Instance.Count > 1 ? (CurrentRoute + 1) % RouteSet.Instance.Count : CurrentRoute;
        int pick = -1;
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].route == route && (pick < 0 || lines[i].length > lines[pick].length))
                pick = i;
        }
        if (pick < 0)
            return "yapılamadı (o güzergâhta hat yok)";
        nextLine = pick;
        StartTrip(first: false);
        return $"Yeni sefer: {originName} → {lines[pick].destination} ({RouteTitle(lines[pick])})";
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
        Vector3 stopPoint = PoliceAt + Quaternion.LookRotation(forward, Vector3.up) * policeBusStopLocal;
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
            position = center + Vector3.Cross(Vector3.up, direction) * (road.RightEdgeAhead(bus.FrontDoorWorld, policeShowsUpAhead) + policeShoulderOffset);
        }
        stoppedAtPolice = 0f;
        policePosition.Value = WorldOrigin.ToRoute(Ground(position));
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

    // Server: an ambulance or a police car on a call came up behind the bus in its lane
    // (TrafficManager) - the driver's told; kept stuck behind it, the passengers mind.
    [SerializeField] private float heldUpEmergencyPenalty = 8f;

    public void ServerEmergencyBehind(TrafficManager.Model model, bool heldUp)
    {
        if (!IsServer)
            return;
        string what = model == TrafficManager.Model.PoliceCar ? "polis aracı" : "ambulans";
        if (!heldUp)
        {
            Announce($"Arkadan sirenli {what} geliyor - sağ şeride geç, yol ver.");
            return;
        }
        foreach (NpcFollower follower in tripFollowers)
        {
            if (follower != null && follower.IsAboard)
                follower.GetComponent<Passenger>()?.AddSatisfaction(-heldUpEmergencyPenalty);
        }
        Announce($"Sirenli {what} arkanda kaldı - yol vermedin, yolcular rahatsız oldu.");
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

    // 'voice': spoken into the microphone (CabinVoice) - the chime and the passengers' notice,
    // not the words on screen.
    public void RequestCabinAnnouncement(bool voice = false) => CabinAnnouncementServerRpc(voice);

    [Rpc(SendTo.Server)]
    private void CabinAnnouncementServerRpc(bool voice, RpcParams rpcParams = default)
    {
        if (Time.time < nextCabinAt)
            return;
        nextCabinAt = Time.time + 8f;
        Cabin kind = CabinNow(out string text);
        bool fresh = cabinSaid.Add(kind);
        string speakerName = "Muavin";
        foreach (PlayerNetInfo player in PlayerNetInfo.All)
        {
            if (player != null && player.OwnerClientId == rpcParams.Receive.SenderClientId)
                speakerName = player.PlayerName;
        }
        CabinAnnouncementClientRpc(text, voice, speakerName);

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
    private void CabinAnnouncementClientRpc(string text, bool voice, string speakerName)
    {
        TripHud.Toast(voice ? $"Anons: {speakerName} mikrofonda" : $"Anons: \"{text}\"", WorldIcons.Kind.Info);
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
        // stop now): left standing until it's out of sight - unless it stood on a route that's
        // been swapped out since (the trip moved to the other one): then it goes now.
        bool inPlace = CurrentStop != StopKind.None && stopVisual != null
                       && Vector3.Distance(stopVisual.transform.position, StopAt) < 40f;
        bool stale = stopRouteVersion != RouteSet.Version;
        foreach (GameObject old in new[] { stopVisual, marketStand, tireShop, fuelStation, garageDesk, stopExtras })
        {
            if (old == null)
                continue;
            if (inPlace)
                Destroy(old);
            else if (stale)
                Dismantle(old);
            else
                Retire(old);
        }
        stopVisual = null;
        marketStand = null;
        tireShop = null;
        fuelStation = null;
        garageDesk = null;
        stopExtras = null;
        stopRouteVersion = RouteSet.Version;
        if (CurrentStop == StopKind.None)
        {
            // The buildings come back under it once the last one left behind is gone.
            if (retired.Count == 0)
            {
                RouteBuildings.ClearAreas(null);
                RoadsideGrass.Instance?.ClearArea(null);
            }
            return;
        }
        // A stop built again on the spot of one left behind (the trip restarted at the same
        // terminal, as after a bus swap): the old one would never leave sight and stand doubled.
        for (int i = retired.Count - 1; i >= 0; i--)
        {
            GameObject left = retired[i].go;
            if (left != null && Vector3.Distance(left.transform.position, StopAt) > 80f)
                continue;
            if (left != null)
                Destroy(left);
            retired.RemoveAt(i);
        }
        if (CurrentStop == StopKind.RestStop)
            BuildMarketStand();
        else if (CurrentStop != StopKind.Roadside)
            BuildTireShop(); // the terminals: where the trip starts and where it ends

        Color signColor = CurrentStop == StopKind.RestStop ? new Color(0.15f, 0.45f, 0.85f) : new Color(0.15f, 0.6f, 0.3f);
        GameObject model = ModelFor(CurrentStop);
        if (model != null)
        {
            stopVisual = Instantiate(model, StopAt, StopRotation);
            stopVisual.name = $"Stop_{CurrentStop}";
            if (UsesTerminalModel(CurrentStop))
            {
                AddTerminalProps();
                BuildVendors();
            }
            if (UsesRestStopModel(CurrentStop))
            {
                BuildRestStopExtras(); // its seats join the crowd's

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
        // The pump once the stop stands: grounded on its platform, not on the road under it
        // (built before the stop, it stood on the added lane, sunk 0.8 m into the platform).
        if (CurrentStop != StopKind.Roadside)
        {
            Physics.SyncTransforms();
            BuildFuelStation();
        }

        AddSignText();
        AddDoorMark();
        AddCurbApron();
        ClearBuildingsUnder(stopVisual);
    }

    // A strip of paving from the road's edge in under the platform, the stop's whole length:
    // the route models leave a gap here and there between their shoulder and where a stop
    // stands (a hole into nothing beside the added lane) - now nothing shows through, and nobody
    // steps into it. Its top just under the road, so the bus never feels it.
    private void AddCurbApron()
    {
        if (stopVisual == null)
            return;
        Transform stop = stopVisual.transform;
        float min = float.MaxValue, max = float.MinValue;
        foreach (Renderer r in stopVisual.GetComponentsInChildren<Renderer>())
        {
            Bounds b = r.bounds;
            foreach (Vector3 corner in new[] { b.min, b.max, new Vector3(b.min.x, b.min.y, b.max.z), new Vector3(b.max.x, b.min.y, b.min.z) })
            {
                float x = stop.InverseTransformPoint(corner).x;
                min = Mathf.Min(min, x);
                max = Mathf.Max(max, x);
            }
        }
        if (min > max)
            return;
        // 8 m past both ends: a bus standing at the stop is longer than the stop's own model, and
        // its front wheels were left over the bare shoulder.
        float length = Mathf.Clamp(max - min + 16f, 6f, 140f);
        Vector3 door = stopDoorLocal;
        GameObject apron = RuntimeMaterials.Primitive(PrimitiveType.Cube);
        apron.name = "CurbApron";
        apron.transform.SetParent(stop, false);
        // From 0.4 m into the road (under the shoulder) to 1.5 m under the platform; 1 m deep.
        apron.transform.localPosition = new Vector3((min + max) * 0.5f, -0.52f, door.z + 0.55f);
        apron.transform.localRotation = Quaternion.identity;
        apron.transform.localScale = new Vector3(length, 1f, 1.9f);
        Renderer renderer = apron.GetComponent<Renderer>();
        renderer.sharedMaterial = RuntimeMaterials.Lit;
        var block = new MaterialPropertyBlock();
        block.SetColor("_BaseColor", new Color(0.46f, 0.46f, 0.47f));
        renderer.SetPropertyBlock(block);
        StartCoroutine(SettleCurbApron(apron.transform, stop, door.z));
    }

    // The apron's height from the road itself, not from the stop's origin: at the terminal that
    // origin sits lower than the road, which left the strip ~0.7 m down - a trench the parked
    // bus's right wheels dropped into. Waits for the road's collider cells if they aren't in yet.
    private System.Collections.IEnumerator SettleCurbApron(Transform apron, Transform stop, float doorZ)
    {
        for (int attempt = 0; attempt < 40 && apron != null; attempt++)
        {
            Physics.SyncTransforms();
            float half = apron.localScale.x * 0.5f;
            var xs = new System.Collections.Generic.List<float>();
            var ys = new System.Collections.Generic.List<float>();
            for (int i = 0; i <= 6; i++)
            {
                float x = Mathf.Lerp(-half, half, i / 6f) * 0.9f;
                Vector3 local = apron.localPosition + new Vector3(x, 0f, 0f);
                local.z = doorZ - 1.2f; // on the road, just beside the strip
                Vector3 from = stop.TransformPoint(local) + Vector3.up * 6f;
                foreach (RaycastHit hit in Physics.RaycastAll(from, Vector3.down, 14f, ~0, QueryTriggerInteraction.Ignore))
                {
                    if (hit.collider.name == "RoadSurface")
                    {
                        // the road height in the stop's own frame, so the strip can follow its slope
                        xs.Add(x);
                        ys.Add(stop.InverseTransformPoint(hit.point).y);
                        break;
                    }
                }
            }
            if (xs.Count >= 2)
            {
                // least-squares line through the road heights along the strip
                float mx = 0f, my = 0f;
                for (int i = 0; i < xs.Count; i++) { mx += xs[i]; my += ys[i]; }
                mx /= xs.Count; my /= ys.Count;
                float sxy = 0f, sxx = 0f;
                for (int i = 0; i < xs.Count; i++) { sxy += (xs[i] - mx) * (ys[i] - my); sxx += (xs[i] - mx) * (xs[i] - mx); }
                float slope = sxx > 1e-4f ? sxy / sxx : 0f;
                float centreRoadY = my - slope * mx; // road height at the strip's centre
                apron.localRotation = Quaternion.Euler(0f, 0f, Mathf.Atan(slope) * Mathf.Rad2Deg);
                Vector3 p = apron.localPosition;
                p.y = centreRoadY - 0.02f - apron.localScale.y * 0.5f;
                apron.localPosition = p;
                yield break;
            }
            yield return new WaitForSeconds(0.25f);
        }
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

    // --- Sellers and extras at the stops ---

    // The terminal's platform (its prefab's space, the road at -Z): the simit cart between the
    // canopy columns ahead of the bus, the tea stall and the kiosk at either end of the kiosk
    // rows, all fronts to the platform's walkway.
    private void BuildVendors()
    {
        if (vendorsModel == null || stopVisual == null)
            return;
        BeginStopExtras();
        Dictionary<string, GameObject> kit = KitPieces(vendorsModel);
        PlaceExtra(kit, "Vendor_SimitCart", new Vector3(-9f, 0.18f, 4.4f), 180f, VendorStall.Goods.Simit, "E - Simit al (15 TL)", 101);
        PlaceExtra(kit, "Vendor_TeaStall", new Vector3(-31.5f, 0.18f, 7.7f), 180f, VendorStall.Goods.Tea, "E - Çay al (10 TL), yolcuya götür", 102);
        GameObject kiosk = PlaceExtra(kit, "Vendor_Kiosk", new Vector3(31.5f, 0.18f, 7.6f), 180f, null, "E - Büfe: ikram kolisi al", 103);
        if (kiosk != null)
        {
            Transform window = FindChild(kiosk.transform, "Point_Interact");
            if (window != null)
                AddCounter<MarketStand>(window, "E - Büfe: ikram kolisi al (otobüsün ikram deposu için)");
        }
        DestroyKit(kit);
    }

    // The rest stop's plaza (its prefab's space): two more tea garden tables on the right, past
    // the market, and the fountain against the plaza's left edge by the WC, facing in. The
    // tables' seats are added to the stop's own (Point_Seat_*), so the crowd sits there too.
    private void BuildRestStopExtras()
    {
        if (restStopExtrasModel == null || stopVisual == null)
            return;
        BeginStopExtras();
        Dictionary<string, GameObject> kit = KitPieces(restStopExtrasModel);
        int table = 0;
        foreach (Vector3 at in new[] { new Vector3(14.6f, 0.18f, 10.4f), new Vector3(14.6f, 0.18f, 13.3f) })
        {
            GameObject garden = PlaceExtra(kit, "RestStop_TeaGarden", at, 0f, null, null, 0);
            if (garden == null)
                continue;
            table++;
            Marker($"Point_Table_Extra{table}", garden.transform.position + Vector3.up * 0.56f, Quaternion.identity);
            int seat = 0;
            foreach (Transform t in garden.GetComponentsInChildren<Transform>(true))
            {
                if (t.name.StartsWith("Point_Seat_"))
                    Marker($"Point_Seat_Extra{table}_{++seat}", t.position, t.rotation);
            }
        }
        PlaceExtra(kit, "RestStop_Fountain", new Vector3(-19.2f, 0.18f, 16.5f), 90f, VendorStall.Goods.Fountain, "E - Çeşmeden su iç", 104,
            interactAt: "Point_Tap", personAt: "Point_Drinker", personChance: 0.35f);
        DestroyKit(kit);
        BuildWashKit();

        // A marker among the stop's own (RestStopCrowd reads its direct children).
        void Marker(string name, Vector3 position, Quaternion rotation)
        {
            Transform marker = new GameObject(name).transform;
            marker.SetParent(stopVisual.transform, false);
            marker.SetPositionAndRotation(position, rotation);
        }
    }

    // The wash kit on the platform just ahead of where the bus's nose stops (the route's way on
    // from the front door's mark, and in from the road's edge).
    private void BuildWashKit()
    {
        Vector3 door = StopDoorPoint;
        Vector3 away = StopRotation * Vector3.forward;
        away.y = 0f;
        away = away.sqrMagnitude > 0.01f ? away.normalized : Vector3.forward;
        Vector3 ahead = Vector3.Cross(away, Vector3.up);
        RoadGenerator road = RoadGenerator.Instance;
        if (road != null && road.IsFixedRoute)
        {
            float progress = road.ProgressAlong(door, ref washRouteHint, out _);
            if (road.SampleRoute(progress, out _, out Vector3 direction))
            {
                direction.y = 0f;
                if (direction.sqrMagnitude > 0.01f)
                    ahead = direction.normalized;
            }
        }
        Vector3 spot = door + ahead * 2.8f + away * 1.5f;
        // The platform under it (a short ray: the stop's canopy is overhead).
        float best = float.MaxValue;
        foreach (RaycastHit hit in Physics.RaycastAll(spot + Vector3.up * 1.2f, Vector3.down, 3f, ~0, QueryTriggerInteraction.Ignore))
        {
            if (hit.distance >= best || hit.collider.GetComponentInParent<Vehicle>() != null || hit.collider.GetComponentInParent<NetworkObject>() != null)
                continue;
            best = hit.distance;
            spot.y = hit.point.y;
        }
        GameObject kitObject = new GameObject("WashKit");
        kitObject.transform.SetParent(stopExtras != null ? stopExtras.transform : transform, true);
        kitObject.transform.SetPositionAndRotation(spot, Quaternion.LookRotation(-away, Vector3.up));
        washKit = kitObject.AddComponent<WashKit>();
        washKit.Build();
        if (IsServer)
        {
            washWater.Value = 0;
            washFoam.Value = 0;
            ServerWashKitGone(); // a brush from an earlier stop's kit, if one's still held
        }
    }

    // Server: E at a piece of the wash kit by 'player' - what happened, for them.
    public string ServerUseWash(WashKit.Part part, PlayerController player)
    {
        if (!IsServer || player == null || washKit == null)
            return null;
        ulong who = player.OwnerClientId;
        DrinkType held = player.HeldDrink;
        bool hasBrush = washBrushHolder.Value == who && held == DrinkType.Brush;
        bool handsFree = held == DrinkType.None && !player.IsHoldingPickup;
        switch (part)
        {
            case WashKit.Part.Bucket:
                if (washBucketHolder.Value == who && held == DrinkType.Bucket)
                {
                    player.ServerDropWashGear(DrinkType.Bucket);
                    return washWater.Value > 0 ? "Kova yerine kondu - şampuanı kat, fırçayı daldır." : "Kova yerine kondu (boş - çeşmeden doldur).";
                }
                if (!WashBucketAtKit)
                    return "Kova başkasında.";
                if (hasBrush)
                {
                    if (washWater.Value == 0)
                        return "Kova boş - kovayı al, çeşmeye götürüp doldur.";
                    bool soapy = washFoam.Value > 0;
                    player.ServerWetBrush(soapy);
                    washWater.Value = (byte)Mathf.Max(0, washWater.Value - 8);
                    washFoam.Value = (byte)Mathf.Max(0, washFoam.Value - 14);
                    return soapy ? "Fırça köpürdü - camın önünde sol tık basılı tut." : "Fırça ıslandı (şampuansız, az temizler) - kovaya şampuan kat.";
                }
                if (held == DrinkType.Shampoo && washShampooHolder.Value == who)
                {
                    if (washWater.Value == 0)
                        return "Kova boş - önce çeşmeden su doldur.";
                    if (washFoam.Value >= 90)
                        return "Kova zaten köpüklü.";
                    player.OpenShampooPourOwnerRpc(WorldOrigin.ToRoute(WashBucketSpot));
                    return null;
                }
                if (!handsFree)
                    return "Elin dolu - önce elindekini bırak.";
                washBucketHolder.Value = who;
                player.ServerTakeWashGear(DrinkType.Bucket);
                return washWater.Value > 0 ? "Kova alındı." : "Kova alındı - çeşmeye götür, E ile doldur.";
            case WashKit.Part.Shampoo:
                if (washShampooHolder.Value == who && held == DrinkType.Shampoo)
                {
                    player.ServerDropWashGear(DrinkType.Shampoo);
                    return "Şampuan yerine kondu.";
                }
                if (washShampooHolder.Value != NoBrushHolder)
                    return "Şampuan başkasında.";
                if (!handsFree)
                    return "Elin dolu - önce elindekini bırak.";
                washShampooHolder.Value = who;
                player.ServerTakeWashGear(DrinkType.Shampoo);
                return "Şampuan alındı - yerindeki kovaya E: kapağı aç, suya dök.";
            case WashKit.Part.Hose:
                if (washHoseHolder.Value == who && held == DrinkType.Hose)
                {
                    player.ServerDropWashGear(DrinkType.Hose);
                    return "Hortum makarasına sarıldı.";
                }
                if (washHoseHolder.Value != NoBrushHolder)
                    return "Hortum başkasında.";
                if (!handsFree)
                    return "Elin dolu - önce elindekini bırak.";
                washHoseHolder.Value = who;
                player.ServerTakeWashGear(DrinkType.Hose);
                return "Hortum alındı - otobüse tut, sol tık basılı: su sık.";
            default:
                if (hasBrush)
                {
                    player.ServerDropBrush();
                    return "Fırça yerine kondu.";
                }
                if (washBrushHolder.Value != NoBrushHolder)
                    return "Fırça başkasında.";
                if (!handsFree)
                    return "Elin dolu - önce elindekini bırak.";
                washBrushHolder.Value = who;
                player.ServerTakeBrush();
                return "Fırça alındı - kovaya daldır (E kova).";
        }
    }

    // Server: the bucket filled at the rest stop's fountain (carried there in hand).
    public string ServerFillBucket(PlayerController player)
    {
        if (!IsServer || player == null || washBucketHolder.Value != player.OwnerClientId || player.HeldDrink != DrinkType.Bucket)
            return null;
        if (washWater.Value >= 95)
            return "Kova zaten dolu - kitteki yerine götür (E).";
        washWater.Value = 100;
        return washFoam.Value > 0 ? "Kova çeşmeden dolduruldu." : "Kova çeşmeden dolduruldu - kitteki yerine koy, şampuanı kat.";
    }

    // Server: the shampoo poured into the bucket (ColognePour's shampoo mode), as well as it
    // went - the bucket foams that much, the bottle goes back to the kit.
    public string ServerShampooPoured(PlayerController player, float quality)
    {
        if (!IsServer || player == null || washShampooHolder.Value != player.OwnerClientId || player.HeldDrink != DrinkType.Shampoo)
            return null;
        if (!WashBucketAtKit || washWater.Value == 0 || (player.transform.position - WashBucketSpot).sqrMagnitude > 4f * 4f)
            return null;
        washFoam.Value = (byte)Mathf.Clamp(washFoam.Value + Mathf.RoundToInt(Mathf.Lerp(30f, 100f, Mathf.Clamp01(quality))), 0, 100);
        player.ServerDropWashGear(DrinkType.Shampoo);
        return washFoam.Value >= 90 ? "Kova köpürdü - fırçayı al, daldır." : $"Biraz köpürdü (%{washFoam.Value}) - daha fazla dökmek için şampuanı tekrar al.";
    }

    // Server: the hose's spray on the bus's windscreen at 'at' - washes the brush's foam off and
    // a little grime with it (the soap and brush do the real cleaning), as long as the hose reaches.
    public void ServerHoseRinse(PlayerController player, Vehicle bus, Vector2 at)
    {
        if (!IsServer || player == null || bus == null || washHoseHolder.Value != player.OwnerClientId || !bus.TryGetComponent(out WindscreenRain glass))
            return;
        if ((player.transform.position - WashHoseReel).sqrMagnitude > HoseLength * HoseLength)
            return;
        bus.ServerRinseGlass(at, glass.GlassHalfSize, 0.45f, 0.035f);
    }

    // Server: a wash kit piece out of someone's hands (put back, dropped, its holder gone).
    public void ServerWashGearReturned(DrinkType gear, ulong clientId)
    {
        if (!IsServer)
            return;
        NetworkVariable<ulong> holder = gear == DrinkType.Bucket ? washBucketHolder : gear == DrinkType.Shampoo ? washShampooHolder
            : gear == DrinkType.Hose ? washHoseHolder : null;
        if (holder != null && holder.Value == clientId)
            holder.Value = NoBrushHolder;
    }

    // Server: the brush back in the kit (put down, dropped, its holder gone).
    public void ServerBrushReturned(ulong clientId)
    {
        if (IsServer && washBrushHolder.Value == clientId)
            washBrushHolder.Value = NoBrushHolder;
    }

    // Server: the kit's gone (the bus left the stop) - a brush still in someone's hands goes too.
    public void ServerWashKitGone()
    {
        if (!IsServer || !IsSpawned)
            return;
        ulong holder = washBrushHolder.Value;
        washBrushHolder.Value = NoBrushHolder;
        if (holder != NoBrushHolder)
            PlayerController.OfClient(holder)?.ServerDropBrush();
        foreach (NetworkVariable<ulong> gear in new[] { washBucketHolder, washShampooHolder, washHoseHolder })
        {
            ulong carrier = gear.Value;
            gear.Value = NoBrushHolder;
            if (carrier != NoBrushHolder)
                PlayerController.OfClient(carrier)?.ServerDropWashGear(DrinkType.None);
        }
    }

    private void BeginStopExtras()
    {
        if (stopExtras != null)
            return;
        stopExtras = new GameObject("StopExtras");
        stopExtras.transform.SetParent(transform, false);
        stopExtras.transform.SetPositionAndRotation(stopVisual.transform.position, stopVisual.transform.rotation);
    }

    private static Dictionary<string, GameObject> KitPieces(GameObject model)
    {
        GameObject kit = Instantiate(model);
        kit.SetActive(false);
        var pieces = new Dictionary<string, GameObject> { ["__kit"] = kit };
        foreach (Transform child in kit.transform)
            pieces[child.name] = child.gameObject;
        return pieces;
    }

    private static void DestroyKit(Dictionary<string, GameObject> kit) => Destroy(kit["__kit"]);

    // One piece of a kit at 'local' (the stop's space) turned 'yaw', solid (a box round it), with
    // its seller at Point_Vendor - or someone at 'personAt', now and then - and, with 'sells', a
    // counter at its Point_Interact to aim at.
    private GameObject PlaceExtra(Dictionary<string, GameObject> kit, string name, Vector3 local, float yaw,
        VendorStall.Goods? sells, string prompt, int seed, string interactAt = "Point_Interact", string personAt = "Point_Vendor", float personChance = 1f)
    {
        if (!kit.TryGetValue(name, out GameObject template))
            return null;
        GameObject piece = Instantiate(template, stopExtras.transform);
        piece.SetActive(true);
        piece.name = name;
        piece.transform.SetLocalPositionAndRotation(local, Quaternion.Euler(0f, yaw, 0f));
        foreach (Collider c in piece.GetComponentsInChildren<Collider>())
            Destroy(c);
        // Template children came out at the kit's offset: the piece's own pivot is its origin.
        piece.transform.localPosition = local;

        // Solid: a box around its meshes (in its own space), so nobody walks through it.
        Bounds bounds = new Bounds();
        bool any = false;
        foreach (MeshFilter filter in piece.GetComponentsInChildren<MeshFilter>())
        {
            if (filter.sharedMesh == null)
                continue;
            Bounds b = filter.sharedMesh.bounds;
            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = piece.transform.InverseTransformPoint(filter.transform.TransformPoint(new Vector3(
                    (i & 1) == 0 ? b.min.x : b.max.x, (i & 2) == 0 ? b.min.y : b.max.y, (i & 4) == 0 ? b.min.z : b.max.z)));
                if (!any)
                    bounds = new Bounds(corner, Vector3.zero);
                bounds.Encapsulate(corner);
                any = true;
            }
        }
        if (any && name != "RestStop_TeaGarden") // the tea garden: stools and a parasol to walk among
        {
            BoxCollider box = piece.AddComponent<BoxCollider>();
            box.center = bounds.center;
            box.size = bounds.size;
        }

        var random = new System.Random(seed + TripNumber * 17);
        Transform spot = FindChild(piece.transform, personAt);
        if (spot != null && officerTemplate != null && random.NextDouble() < personChance)
        {
            GameObject person = RestStopCrowd.SpawnPerson(officerTemplate, stopExtras.transform, spot.position, spot.rotation, random.Next());
            if (person != null)
                person.AddComponent<PassengerLife>();
        }
        // Now and then a customer at the cart or the stall.
        Transform customer = FindChild(piece.transform, "Point_Customer");
        if (customer != null && officerTemplate != null && name != "Vendor_Kiosk" && random.NextDouble() < 0.5 * GraphicsQuality.CrowdShare)
        {
            GameObject person = RestStopCrowd.SpawnPerson(officerTemplate, stopExtras.transform, customer.position, customer.rotation, random.Next());
            if (person != null)
                person.AddComponent<PassengerLife>();
        }

        if (sells.HasValue)
        {
            Transform counter = FindChild(piece.transform, interactAt);
            if (counter != null)
                AddCounter<VendorStall>(counter, prompt).Configure(sells.Value);
        }
        return piece;
    }

    // A trigger to aim at over a counter, with the interactable that serves there.
    private T AddCounter<T>(Transform at, string prompt) where T : Interactable
    {
        GameObject counter = new GameObject($"Counter_{typeof(T).Name}");
        counter.transform.SetParent(stopExtras.transform, true);
        counter.transform.SetPositionAndRotation(at.position, at.rotation);
        BoxCollider reach = counter.AddComponent<BoxCollider>();
        reach.isTrigger = true;
        reach.size = new Vector3(1.1f, 0.9f, 0.9f);
        T interactable = counter.AddComponent<T>();
        typeof(Interactable).GetField("prompt", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
            ?.SetValue(interactable, prompt);
        return interactable;
    }

    private static Transform FindChild(Transform root, string name)
    {
        foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
        {
            if (t.name == name)
                return t;
        }
        return null;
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
            if (ground != candidate && Mathf.Abs(ground.y - StopAt.y) < 3f)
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
        if (ground != spot && Mathf.Abs(ground.y - StopAt.y) < 3f)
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
        BuildCharger(fuelStation.transform);
    }

    // The charger beside the pump: the model's or a placeholder cabinet (white, a green band, a
    // screen and a plug holstered on its side), its own trigger and FuelPump in charger mode.
    private void BuildCharger(Transform station)
    {
        GameObject charger = new GameObject("Charger");
        charger.transform.SetParent(station, false);
        charger.transform.localPosition = ClearChargerSpot(station);
        // On whatever it stands on there (stepped back, that can be another level of the stop).
        Vector3 ground = Ground(charger.transform.position + Vector3.up * 0.5f);
        if (Mathf.Abs(ground.y - charger.transform.position.y) < 1f)
            charger.transform.position = ground;
        Transform anchor = null;
        GameObject resting = null;
        Vector3 screenAt = new Vector3(0f, 1.45f, -0.235f);
        if (chargerModel != null)
        {
            GameObject model = Instantiate(chargerModel, charger.transform);
            model.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
            foreach (Transform t in model.GetComponentsInChildren<Transform>(true))
            {
                if (t.name == "Point_CableAnchor")
                    anchor = t;
                else if (t.name == "Point_ScreenText")
                    screenAt = charger.transform.InverseTransformPoint(t.position);
                else if (resting == null && t.name.StartsWith("Connector"))
                    resting = t.gameObject;
            }
        }
        else
        {
            AddPart(charger.transform, PrimitiveType.Cube, new Vector3(0f, 0.08f, 0f), new Vector3(1.1f, 0.16f, 0.7f), new Color(0.75f, 0.74f, 0.7f));
            AddPart(charger.transform, PrimitiveType.Cube, new Vector3(0f, 1.05f, 0f), new Vector3(0.75f, 1.8f, 0.45f), new Color(0.93f, 0.94f, 0.93f));
            AddPart(charger.transform, PrimitiveType.Cube, new Vector3(0f, 1.9f, 0f), new Vector3(0.77f, 0.12f, 0.47f), new Color(0.1f, 0.7f, 0.35f));
            AddPart(charger.transform, PrimitiveType.Cube, new Vector3(0f, 1.45f, -0.226f), new Vector3(0.42f, 0.3f, 0.02f), new Color(0.04f, 0.05f, 0.06f));
            // The holstered plug, and where its cable leaves the cabinet - on the bus's side (-X).
            GameObject holster = new GameObject("Connector_Resting");
            holster.transform.SetParent(charger.transform, false);
            holster.transform.localPosition = new Vector3(-0.42f, 1.15f, -0.05f);
            AddPart(holster.transform, PrimitiveType.Cube, Vector3.zero, new Vector3(0.07f, 0.18f, 0.1f), new Color(0.08f, 0.08f, 0.09f));
            AddPart(holster.transform, PrimitiveType.Cylinder, new Vector3(0f, -0.12f, 0f), new Vector3(0.07f, 0.04f, 0.07f), new Color(0.1f, 0.6f, 0.3f));
            resting = holster;
            GameObject outlet = new GameObject("Point_CableAnchor");
            outlet.transform.SetParent(charger.transform, false);
            outlet.transform.localPosition = new Vector3(-0.38f, 0.95f, -0.1f);
            anchor = outlet.transform;
            GameObject label = new GameObject("ChargerSign");
            label.transform.SetParent(charger.transform, false);
            label.transform.localPosition = new Vector3(0f, 1.9f, -0.245f);
            TextMesh sign = label.AddComponent<TextMesh>();
            sign.font = UiTheme.Font;
            sign.text = "ŞARJ";
            sign.fontSize = 60;
            sign.characterSize = 0.022f;
            sign.anchor = TextAnchor.MiddleCenter;
            sign.color = Color.white;
            label.GetComponent<MeshRenderer>().sharedMaterial = UiTheme.Text3DMaterial;
        }

        // The screen: ready, or the charge and the time left while it's plugged in.
        GameObject screenObj = new GameObject("ChargerScreen");
        screenObj.transform.SetParent(charger.transform, false);
        screenObj.transform.localPosition = screenAt;
        TextMesh screen = screenObj.AddComponent<TextMesh>();
        screen.font = UiTheme.Font;
        screen.text = "HAZIR";
        screen.fontSize = 60;
        screen.characterSize = 0.012f;
        screen.lineSpacing = 0.9f;
        screen.anchor = TextAnchor.MiddleCenter;
        screen.alignment = TextAlignment.Center;
        screen.color = new Color(0.45f, 1f, 0.6f);
        screenObj.GetComponent<MeshRenderer>().sharedMaterial = UiTheme.Text3DMaterial;

        BoxCollider reach = charger.AddComponent<BoxCollider>();
        reach.center = new Vector3(0f, 1.1f, 0f);
        reach.size = new Vector3(1.2f, 2.3f, 1f);
        reach.isTrigger = true;
        FuelPump unit = charger.AddComponent<FuelPump>();
        typeof(Interactable).GetField("prompt", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
            ?.SetValue(unit, "E - Şarj fişini al");
        unit.Configure(anchor, resting, true, screen);
    }

    // Where the charger goes: chargerLocal, or - if the stop has something there or just in
    // front of its screen, where one stands to use it (a canopy column, a bench, a raised
    // platform) - the first clear spot further toward the bus along the curb, or a step back
    // from it. Something: a solid collider, or a pillar, pole or sign of the stop's model.
    private Vector3 ClearChargerSpot(Transform station)
    {
        Physics.SyncTransforms();
        var standing = new List<Renderer>();
        foreach (MeshRenderer r in FindObjectsByType<MeshRenderer>())
        {
            Bounds b = r.bounds;
            if (b.size.y > 1f && b.size.x < 1.5f && b.size.z < 1.5f && !r.transform.IsChildOf(station) && Fixed(r))
                standing.Add(r);
        }
        Vector3 half = new Vector3(0.6f, 0.8f, 0.8f);
        for (int i = 0; i < 12; i++)
        {
            Vector3 local = chargerLocal + new Vector3(-0.6f * (i / 2), 0f, i % 2 == 0 ? 0f : 0.9f);
            Vector3 center = station.TransformPoint(local + new Vector3(0f, 1.15f, -0.4f));
            bool blocked = false;
            foreach (Collider hit in Physics.OverlapBox(center, half, station.rotation, ~0, QueryTriggerInteraction.Ignore))
            {
                // (A floor slab under it isn't in the way.)
                if (hit.attachedRigidbody == null && hit.bounds.size.y > 0.3f && Fixed(hit))
                {
                    blocked = true;
                    break;
                }
            }
            // The turned box's world bounds, for the renderers.
            Vector3 extents = new Vector3(
                Mathf.Abs(station.right.x) * half.x + Mathf.Abs(station.up.x) * half.y + Mathf.Abs(station.forward.x) * half.z,
                half.y,
                Mathf.Abs(station.right.z) * half.x + Mathf.Abs(station.up.z) * half.y + Mathf.Abs(station.forward.z) * half.z);
            Bounds area = new Bounds(center, extents * 2f);
            for (int r = 0; r < standing.Count && !blocked; r++)
                blocked = standing[r].bounds.Intersects(area);
            if (!blocked)
                return local;
        }
        return chargerLocal;
    }

    // Stands there for good: not a bus, a player or a passenger.
    private static bool Fixed(Component c) =>
        c.GetComponentInParent<Vehicle>() == null && c.GetComponentInParent<PlayerController>() == null && c.GetComponentInParent<NpcFollower>() == null;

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
        RouteBuildings.ClearAreas(area);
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
            StopKind.Roadside => "DURAK",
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
        stopVisual.transform.SetPositionAndRotation(StopAt, StopRotation);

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
            radarVisual = Instantiate(radarModel, RadarAt, Quaternion.LookRotation(radarForward.Value, Vector3.up));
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
            radarVisual.transform.SetPositionAndRotation(RadarAt, Quaternion.LookRotation(right, Vector3.up));
            GameObject sign = road.CreateProp("Prop_SpeedSign", RadarAt, radarVisual.transform.rotation, radarVisual.transform);
            if (sign != null)
            {
                RoadGenerator.AddSignText(sign, "Point_SignText", $"{speedLimitKmh:0}", 0.04f, Color.black);
                AddRadarPart(PrimitiveType.Cylinder, new Vector3(-3f, 2.2f, 0f), Quaternion.identity, new Vector3(0.12f, 2.2f, 0.12f), Color.gray);
                AddRadarPart(PrimitiveType.Cube, new Vector3(-3f, 4.55f, 0f), Quaternion.identity, new Vector3(0.6f, 0.35f, 0.45f), new Color(0.15f, 0.15f, 0.17f));
                return;
            }
        }

        radarVisual.transform.SetPositionAndRotation(RadarAt, Quaternion.LookRotation(radarForward.Value, Vector3.up));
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
            policeVisual = Instantiate(policeModel, PoliceAt, rotation);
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
        policeVisual.transform.SetPositionAndRotation(PoliceAt, rotation);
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
            vehicle = Vehicle.ServiceBus;
        UpdateRadarFlash();
        if (washKit != null)
            washKit.Refresh(washWater.Value, washFoam.Value, washBrushHolder.Value != NoBrushHolder,
                washBucketHolder.Value != NoBrushHolder, washShampooHolder.Value != NoBrushHolder, washHoseHolder.Value != NoBrushHolder);
        TickRetired();
        TickDismantle();
        BlinkHazards();
        ReflectHeadlights();
        AnimateToll();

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
    public int lineIndex;       // TripManager.Lines
    public int checkedTickets;
    // The passengers' marks (0-100) and the stars they make (TripRating).
    public int punctuality, comfort, service, rules;
    public float stars;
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
    public int tollCosts;
    public int troublesHandled;
    public int troublesIgnored;
    public int troubleBonus;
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
        serializer.SerializeValue(ref lineIndex);
        serializer.SerializeValue(ref checkedTickets);
        serializer.SerializeValue(ref punctuality);
        serializer.SerializeValue(ref comfort);
        serializer.SerializeValue(ref service);
        serializer.SerializeValue(ref rules);
        serializer.SerializeValue(ref stars);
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
        serializer.SerializeValue(ref tollCosts);
        serializer.SerializeValue(ref troublesHandled);
        serializer.SerializeValue(ref troublesIgnored);
        serializer.SerializeValue(ref troubleBonus);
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
