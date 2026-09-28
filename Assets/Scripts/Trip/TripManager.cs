using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

// One bus trip, run by the server and mirrored to everyone:
//   Boarding     - at the terminal: load bags, board passengers, check tickets. There's a
//                  departure time; leaving late costs money, leaving without someone leaves
//                  them behind.
//   ToRestStop   - drive; a rest stop appears by the road ahead. Stop next to it with the
//                  doors open.
//   RestStop     - passengers get off for a break and come back when it ends (some late).
//                  Count heads before leaving: anyone not on board is left behind.
//   ToDestination, Arrived - the same for the final stop, where everyone gets off and the
//                  trip report is shown.
//
// Stops are placed ahead of the bus along its heading (the road is generated under the bus).
// Their visuals are simple placeholders built on each peer from the replicated position.
public class TripManager : NetworkBehaviour
{
    public enum Phase : byte { Boarding, ToRestStop, RestStop, ToDestination, Arrived }
    public enum StopKind : byte { None, RestStop, Destination }

    public static TripManager Instance { get; private set; }

    [Header("Schedule")]
    [SerializeField] private float boardingSeconds = 240f;
    [SerializeField] private float restSeconds = 60f;
    [SerializeField] private float restStopDistance = 1500f;  // meters driven from the terminal
    [SerializeField] private float destinationDistance = 1500f; // meters from the rest stop
    [SerializeField] private float stopShowsUpAhead = 250f;
    [SerializeField] private float stopSideOffset = 8f;
    [SerializeField] private string destinationName = "Ankara Otogarı";

    [Header("Money")]
    [SerializeField] private int farePerTicket = 250;
    [SerializeField] private int latePenaltyPerMinute = 150;
    [SerializeField] private int leftBehindPenalty = 400;
    [SerializeField] private int missedStopPenalty = 200;
    [SerializeField] private int tipPerHappyPassenger = 50; // satisfaction >= 70 at the end

    // Rules for "departed" / "arrived".
    private const float DepartDistance = 20f;
    private const float ArriveRadius = 25f;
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
    private readonly NetworkVariable<int> leftBehindCount = new NetworkVariable<int>(
        0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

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

    // Local (every peer).
    private GameObject stopVisual;

    public Phase CurrentPhase => (Phase)phase.Value;
    public StopKind CurrentStop => (StopKind)stopKind.Value;
    public Vector3 StopPosition => stopPosition.Value;
    public float DistanceToStop => distanceToStop.Value;
    public int LeftBehind => leftBehindCount.Value;
    public string DestinationName => destinationName;
    public float SecondsLeft => phaseEndsAt.Value <= 0 ? 0f : (float)(phaseEndsAt.Value - Now);

    private static double Now => NetworkManager.Singleton != null ? NetworkManager.Singleton.ServerTime.Time : Time.timeAsDouble;

    private void Awake() => Instance = this;

    public override void OnNetworkSpawn()
    {
        stopKind.OnValueChanged += (_, _) => RebuildStopVisual();
        stopPosition.OnValueChanged += (_, _) => RebuildStopVisual();
        RebuildStopVisual();

        if (!IsServer)
            return;
        FindBus();
        phase.Value = (byte)Phase.Boarding;
        phaseEndsAt.Value = Now + boardingSeconds;
        if (vehicle != null)
            departurePoint = lastBusPosition = vehicle.transform.position;
    }

    public override void OnDestroy()
    {
        if (Instance == this)
            Instance = null;
        if (stopVisual != null)
            Destroy(stopVisual);
        base.OnDestroy();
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

        Vector3 busPosition = vehicle.transform.position;
        Vector3 step = busPosition - lastBusPosition;
        step.y = 0f;
        lastBusPosition = busPosition;

        switch (CurrentPhase)
        {
            case Phase.Boarding:
                if (Flat(busPosition - departurePoint).magnitude > DepartDistance)
                    Depart(fromTerminal: true);
                break;

            case Phase.ToRestStop:
            case Phase.ToDestination:
                drivenSinceLastStop += step.magnitude;
                UpdateDrivingLeg(busPosition);
                break;

            case Phase.RestStop:
                if (Flat(busPosition - departurePoint).magnitude > DepartDistance)
                    Depart(fromTerminal: false);
                break;
        }
    }

    private static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);

    // Leaving the terminal or the rest stop: whoever isn't on board stays behind.
    private void Depart(bool fromTerminal)
    {
        if (fromTerminal)
        {
            lateSeconds = Mathf.Max(0f, -SecondsLeft);
            if (lateSeconds > 0f)
                Announce($"Otogardan {Mathf.CeilToInt(lateSeconds / 60f)} dk gecikmeli çıkıldı.");
        }

        int left = 0;
        foreach (NpcFollower follower in FindObjectsByType<NpcFollower>(FindObjectsSortMode.None))
        {
            if (follower.IsAboard || follower.IsLeftBehind || follower.HasDeparted)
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

        phase.Value = (byte)(fromTerminal ? Phase.ToRestStop : Phase.ToDestination);
        phaseEndsAt.Value = 0;
        drivenSinceLastStop = 0f;
        legLength = fromTerminal ? restStopDistance : destinationDistance;
        stopKind.Value = (byte)StopKind.None;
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

        Vector3 toStop = Flat(stopPosition.Value - busPosition);
        distanceToStop.Value = toStop.magnitude;

        // Drove past it: try again further on.
        if (Vector3.Dot(-toStop, stopForward) > PassedStopDistance)
        {
            missedStops++;
            Announce(wanted == StopKind.RestStop ? "Mola tesisi kaçırıldı! Bir sonrakine yönel." : "Durak kaçırıldı! Geri dönüş yok, bir sonrakine.");
            PlaceStopAhead(busPosition, wanted);
            return;
        }

        bool stopped = bus.Speed < 0.5f;
        if (toStop.magnitude < ArriveRadius && stopped && vehicle.DoorsOpen)
            Arrive(wanted);
    }

    private void PlaceStopAhead(Vector3 busPosition, StopKind kind)
    {
        Vector3 forward = Flat(vehicle.transform.TransformDirection(Vector3.left)).normalized; // bus front is local -X
        Vector3 side = bus.DoorSideWorld;
        Vector3 position = busPosition + forward * stopShowsUpAhead + side * stopSideOffset;
        if (Physics.Raycast(position + Vector3.up * 50f, Vector3.down, out RaycastHit hit, 200f, ~0, QueryTriggerInteraction.Ignore))
            position.y = hit.point.y;

        stopForward = forward;
        stopPosition.Value = position;
        stopKind.Value = (byte)kind;
        Announce(kind == StopKind.RestStop
            ? $"Mola tesisi {stopShowsUpAhead:0} m ileride, kapı tarafında. Yanaşıp dur, kapıyı aç (F)."
            : $"{destinationName} {stopShowsUpAhead:0} m ileride. Yanaşıp dur, kapıyı aç (F).");
    }

    private void Arrive(StopKind kind)
    {
        Vector3 stop = stopPosition.Value;
        departurePoint = vehicle.transform.position;
        Vector3 awayFromBus = Flat(stop - departurePoint).normalized;

        var followers = FindObjectsByType<NpcFollower>(FindObjectsSortMode.None);
        if (kind == StopKind.RestStop)
        {
            phase.Value = (byte)Phase.RestStop;
            double ends = Now + restSeconds;
            phaseEndsAt.Value = ends;
            foreach (NpcFollower follower in followers)
            {
                // Most are back a little early; about a third dawdle past the end of the break.
                float lateness = Random.value < 0.35f ? Random.Range(3f, 25f) : Random.Range(-15f, -3f);
                follower.BeginRestStop(stop + awayFromBus * 3f, Time.time + restSeconds + lateness);
            }
            Announce($"Mola: {restSeconds:0} sn. Kalkmadan önce yoklama yap - herkes otobüste olsun!");
        }
        else
        {
            phase.Value = (byte)Phase.Arrived;
            phaseEndsAt.Value = 0;
            foreach (NpcFollower follower in followers)
                follower.BeginLeaving(stop + awayFromBus * 12f + Random.insideUnitSphere * 3f);
            Announce($"{destinationName}'na varıldı. İyi yolculuklar!");
            SendReport();
        }
        stopKind.Value = (byte)StopKind.None;
    }

    private void SendReport()
    {
        int checkedTickets = 0, uncheckedTickets = 0, happy = 0, riders = 0;
        float satisfactionSum = 0f;
        foreach (Passenger passenger in Passenger.All)
        {
            NpcFollower follower = passenger.GetComponent<NpcFollower>();
            if (follower != null && follower.IsLeftBehind)
                continue;
            riders++;
            satisfactionSum += passenger.Satisfaction;
            if (passenger.TicketChecked)
                checkedTickets++;
            else
                uncheckedTickets++;
            if (passenger.Satisfaction >= 70f)
                happy++;
        }

        var report = new TripReport
        {
            fares = checkedTickets * farePerTicket,
            uncheckedTickets = uncheckedTickets,
            lostFares = uncheckedTickets * farePerTicket,
            lateMinutes = Mathf.CeilToInt(lateSeconds / 60f),
            latePenalty = Mathf.CeilToInt(lateSeconds / 60f) * latePenaltyPerMinute,
            leftBehind = leftBehindCount.Value,
            leftBehindPenalty = leftBehindCount.Value * leftBehindPenalty,
            missedStops = missedStops,
            missedStopPenalty = missedStops * missedStopPenalty,
            tips = happy * tipPerHappyPassenger,
            averageSatisfaction = riders > 0 ? satisfactionSum / riders : 0f,
        };
        report.total = report.fares + report.tips - report.latePenalty - report.leftBehindPenalty - report.missedStopPenalty;
        ShowReportClientRpc(report);
    }

    private void Announce(string message) => AnnounceClientRpc(message);

    [Rpc(SendTo.ClientsAndHost)]
    private void AnnounceClientRpc(string message) => TripHud.Toast(message);

    [Rpc(SendTo.ClientsAndHost)]
    private void ShowReportClientRpc(TripReport report) => TripHud.ShowReport(report);

    // Placeholder stop: a platform, a pole with a sign and a bench, facing the road.
    private void RebuildStopVisual()
    {
        if (stopVisual != null)
            Destroy(stopVisual);
        stopVisual = null;
        if (CurrentStop == StopKind.None)
            return;

        stopVisual = new GameObject(CurrentStop == StopKind.RestStop ? "RestStop" : "DestinationStop");
        stopVisual.transform.position = stopPosition.Value;

        Color platformColor = new Color(0.6f, 0.6f, 0.62f);
        Color signColor = CurrentStop == StopKind.RestStop ? new Color(0.15f, 0.45f, 0.85f) : new Color(0.15f, 0.6f, 0.3f);
        AddPart(PrimitiveType.Cube, new Vector3(0f, 0.1f, 0f), new Vector3(14f, 0.2f, 4f), platformColor);
        AddPart(PrimitiveType.Cylinder, new Vector3(-5f, 1.5f, 0f), new Vector3(0.12f, 1.5f, 0.12f), Color.gray);
        GameObject sign = AddPart(PrimitiveType.Cube, new Vector3(-5f, 3.1f, 0f), new Vector3(2.4f, 0.8f, 0.1f), signColor);
        AddPart(PrimitiveType.Cube, new Vector3(2f, 0.45f, 1.2f), new Vector3(2.5f, 0.1f, 0.6f), new Color(0.45f, 0.3f, 0.2f));

        GameObject textObj = new GameObject("SignText");
        textObj.transform.SetParent(stopVisual.transform, false);
        textObj.transform.localPosition = new Vector3(-5f, 3.1f, -0.07f);
        Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        TextMesh text = textObj.AddComponent<TextMesh>();
        text.font = font;
        text.text = CurrentStop == StopKind.RestStop ? "MOLA TESİSİ" : destinationName.ToUpperInvariant();
        text.fontSize = 60;
        text.characterSize = 0.035f;
        text.anchor = TextAnchor.MiddleCenter;
        text.color = Color.white;
        textObj.GetComponent<MeshRenderer>().sharedMaterial = font.material;

        // Face the road: platform along the road, sign toward the bus side.
        Vector3 roadSide = vehicle != null ? Flat(vehicle.transform.position - stopPosition.Value) : Vector3.forward;
        if (roadSide.sqrMagnitude > 0.01f)
            stopVisual.transform.rotation = Quaternion.LookRotation(-roadSide.normalized, Vector3.up);
        if (sign != null)
            sign.name = "Sign";
    }

    private GameObject AddPart(PrimitiveType shape, Vector3 localPosition, Vector3 scale, Color color)
    {
        GameObject part = GameObject.CreatePrimitive(shape);
        part.transform.SetParent(stopVisual.transform, false);
        part.transform.localPosition = localPosition;
        part.transform.localScale = scale;
        Renderer renderer = part.GetComponent<Renderer>();
        renderer.material.color = color;
        return part;
    }

    private void Update()
    {
        // Clients don't know the bus until they look for it (for the stop's facing).
        if (vehicle == null)
            vehicle = FindAnyObjectByType<Vehicle>();
    }
}

public struct TripReport : INetworkSerializable
{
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
    public float averageSatisfaction;
    public int total;

    public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
    {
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
        serializer.SerializeValue(ref averageSatisfaction);
        serializer.SerializeValue(ref total);
    }
}
