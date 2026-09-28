using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

// A passenger's ride: their seat on the bus, how satisfied they are, what they're asking for
// (and how long they'll wait for it), and whether the conductor has checked their ticket.
// The server runs all the rules; every peer shows the result (seated pose, the label above
// their head, short spoken replies).
//
// Runs late so the seat snap in LateUpdate wins over NetworkTransform moving the NPC.
[DefaultExecutionOrder(1000)]
public class Passenger : NetworkBehaviour
{
    // Hip pivot height of the humanoid rig above its feet (PlayerSceneSetup.HumanFigureScale).
    private const float HipHeight = 0.85f;

    public static readonly List<Passenger> All = new List<Passenger>();

    [Header("Satisfaction (0-100)")]
    [SerializeField] private float startingSatisfaction = 75f;
    [SerializeField] private float waitingDecay = 0.1f;          // per second while waiting for bags
    [SerializeField] private float comfortableAcceleration = 2.5f; // m/s², smoothed ride acceleration
    [SerializeField] private float harshRidePenalty = 2f;        // per second, per m/s² over comfortable
    [SerializeField] private float crashAcceleration = 6f;
    [SerializeField] private float crashPenalty = 12f;
    [SerializeField] private float calmRecovery = 0.05f;         // per second on a smooth ride, nothing wanted
    [SerializeField] private float thirstDecay = 0.4f;           // per second while a request waits
    [SerializeField] private float servedBonus = 15f;            // for a full cup; scaled by how full
    [SerializeField] private float wrongItemPenalty = 2f;

    [Header("Requests (seconds)")]
    [SerializeField] private Vector2 firstRequestDelay = new Vector2(15f, 30f);
    [SerializeField] private Vector2 nextRequestDelay = new Vector2(40f, 80f);
    // How long they wait for what they asked for before giving up (and sulking).
    [SerializeField] private float requestPatience = 60f;
    [SerializeField] private float gaveUpPenalty = 10f;
    // A cup emptier than this is refused.
    [SerializeField, Range(0f, 1f)] private float minimumCupFill = 0.35f;

    private readonly NetworkVariable<int> seatIndex = new NetworkVariable<int>(
        -1, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<float> satisfaction = new NetworkVariable<float>(
        75f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<byte> wantedDrink = new NetworkVariable<byte>(
        0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    // Server time when the current request runs out of patience.
    private readonly NetworkVariable<double> requestExpiresAt = new NetworkVariable<double>(
        0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<bool> ticketChecked = new NetworkVariable<bool>(
        false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    private CharacterController controller;
    private HumanoidLimbAnimator limbAnimator;
    private PassengerTicketHolder ticketHolder;
    private BusInterior interior;
    private TextMesh label;
    private string speech;
    private float speechUntil;

    // Server-side working values; pushed to the NetworkVariables only on meaningful change.
    private float serverSatisfaction;
    private float nextRequestTime;
    private float crashCooldownEnd;

    public bool IsSeated => seatIndex.Value >= 0;
    public int SeatIndex => seatIndex.Value;
    public float Satisfaction => satisfaction.Value;
    public DrinkType WantedDrink => (DrinkType)wantedDrink.Value;
    public bool TicketChecked => ticketChecked.Value;
    public string PassengerName => ticketHolder != null ? ticketHolder.PassengerName : name;
    public int BagCount => ticketHolder != null ? ticketHolder.Ticket.bagCount : 0;
    public int TicketSeat => ticketHolder != null ? ticketHolder.Ticket.seatIndex : -1;
    public float RequestSecondsLeft => WantedDrink == DrinkType.None ? 0f
        : Mathf.Max(0f, (float)(requestExpiresAt.Value - ServerNow));
    public float RequestPatience => requestPatience;

    private static double ServerNow => NetworkManager.Singleton != null ? NetworkManager.Singleton.ServerTime.Time : Time.timeAsDouble;

    private void Awake()
    {
        controller = GetComponent<CharacterController>();
        limbAnimator = GetComponentInChildren<HumanoidLimbAnimator>();
        ticketHolder = GetComponent<PassengerTicketHolder>();
        label = CreateLabel(transform);
    }

    private void OnEnable() => All.Add(this);
    private void OnDisable() => All.Remove(this);

    public override void OnNetworkSpawn()
    {
        seatIndex.OnValueChanged += HandleSeatChanged;
        ApplySeated();

        if (IsServer)
        {
            serverSatisfaction = startingSatisfaction;
            satisfaction.Value = startingSatisfaction;
        }
    }

    public override void OnNetworkDespawn()
    {
        seatIndex.OnValueChanged -= HandleSeatChanged;
    }

    // Server only - called once the passenger has walked up the stairs to their seat
    // (NpcFollower claims it from the bus when they start boarding).
    public bool Sit(BusInterior bus, int seat)
    {
        if (!IsServer || IsSeated || bus == null || bus.GetSeat(seat) == null)
            return false;

        interior = bus;
        nextRequestTime = Time.time + Random.Range(firstRequestDelay.x, firstRequestDelay.y);
        seatIndex.Value = seat;
        return true;
    }

    // Server only - getting up to leave the bus (rest stop or arrival). Any open request is
    // dropped; the seat stays theirs (the bus keeps the claim) for when they come back.
    public void Stand()
    {
        if (!IsServer || !IsSeated)
            return;
        wantedDrink.Value = 0;
        seatIndex.Value = -1;
    }

    // Server only. True when the item was what they wanted (the player's cup/bottle is used
    // up). A wrong item, or a cup that has mostly spilled, is refused.
    public bool TryServe(DrinkType drink, float cupFill)
    {
        if (!IsServer || !IsSeated || drink == DrinkType.None || wantedDrink.Value == 0)
            return false;

        if ((DrinkType)wantedDrink.Value != drink)
        {
            serverSatisfaction -= wrongItemPenalty;
            PushSatisfaction(force: true);
            SayClientRpc($"Ben {DrinkTypes.DisplayName(WantedDrink).ToLowerInvariant()} istemiştim!");
            return false;
        }

        if (DrinkTypes.CanSpill(drink) && cupFill < minimumCupFill)
        {
            serverSatisfaction -= wrongItemPenalty;
            PushSatisfaction(force: true);
            SayClientRpc("Bu bardak yarı boş!");
            return false;
        }

        float fill = DrinkTypes.CanSpill(drink) ? Mathf.Clamp01(cupFill) : 1f;
        serverSatisfaction += servedBonus * fill;
        wantedDrink.Value = 0;
        nextRequestTime = Time.time + Random.Range(nextRequestDelay.x, nextRequestDelay.y);
        PushSatisfaction(force: true);
        SayClientRpc(fill > 0.85f ? "Teşekkürler!" : "Sağ ol... biraz dökülmüş ama.");
        return true;
    }

    // E on a seated passenger: they hand over their ticket to be checked (the fare counts
    // at the end of the trip only for checked tickets).
    public void RequestTicketCheck() => CheckTicketServerRpc();

    [Rpc(SendTo.Server)]
    private void CheckTicketServerRpc()
    {
        if (!IsSeated || ticketChecked.Value)
            return;
        ticketChecked.Value = true;
        bool rightSeat = seatIndex.Value == TicketSeat;
        SayClientRpc(rightSeat ? "Buyrun, biletim." : $"Buyrun... benim koltuğum {TicketSeat + 1} numaraymış.");
    }

    // Server only: a line said out loud (shown above the head on every peer).
    public void Say(string text) => SayClientRpc(text);

    [Rpc(SendTo.ClientsAndHost)]
    private void SayClientRpc(string text)
    {
        speech = text;
        speechUntil = Time.time + 3.5f;
    }

    private void Update()
    {
        if (IsServer && IsSpawned)
            UpdateSatisfaction(Time.deltaTime);
    }

    private void UpdateSatisfaction(float dt)
    {
        if (!IsSeated)
        {
            if (ticketHolder != null && !ticketHolder.AllBagsDelivered)
                serverSatisfaction -= waitingDecay * dt;
        }
        else
        {
            if (interior == null)
                interior = FindAnyObjectByType<BusInterior>();

            float ride = interior != null ? interior.RideAcceleration : 0f;
            if (ride > crashAcceleration && Time.time > crashCooldownEnd)
            {
                serverSatisfaction -= crashPenalty;
                crashCooldownEnd = Time.time + 2f;
            }

            if (ride > comfortableAcceleration)
                serverSatisfaction -= (ride - comfortableAcceleration) * harshRidePenalty * dt;
            else if (wantedDrink.Value == 0)
                serverSatisfaction += calmRecovery * dt;

            if (wantedDrink.Value == 0 && Time.time >= nextRequestTime)
            {
                DrinkType request = DrinkTypes.Requestable[Random.Range(0, DrinkTypes.Requestable.Length)];
                wantedDrink.Value = (byte)request;
                requestExpiresAt.Value = ServerNow + requestPatience;
            }
            else if (wantedDrink.Value != 0)
            {
                serverSatisfaction -= thirstDecay * dt;
                if (ServerNow >= requestExpiresAt.Value)
                {
                    // Waited too long: gives up on it, clearly unhappy.
                    serverSatisfaction -= gaveUpPenalty;
                    wantedDrink.Value = 0;
                    nextRequestTime = Time.time + Random.Range(nextRequestDelay.x, nextRequestDelay.y);
                    PushSatisfaction(force: true);
                    SayClientRpc("Boş ver, istemiyorum artık!");
                }
            }
        }

        PushSatisfaction(force: false);
    }

    private void PushSatisfaction(bool force)
    {
        serverSatisfaction = Mathf.Clamp(serverSatisfaction, 0f, 100f);
        if (force || Mathf.Abs(serverSatisfaction - satisfaction.Value) >= 0.5f)
            satisfaction.Value = serverSatisfaction;
    }

    // Server only (trip rules), e.g. being left behind at a stop.
    public void AddSatisfaction(float amount)
    {
        if (!IsServer)
            return;
        serverSatisfaction += amount;
        PushSatisfaction(force: true);
    }

    private void HandleSeatChanged(int previous, int current) => ApplySeated();

    private void ApplySeated()
    {
        if (limbAnimator != null)
            limbAnimator.SetSeated(IsSeated);
        if (!IsSeated)
            return; // standing: NpcFollower (server) decides whether the controller is on

        // Off the ground and onto a moving bus: the CharacterController would otherwise
        // shove against the bus hull every frame.
        if (controller != null)
            controller.enabled = false;
    }

    private void LateUpdate()
    {
        if (IsSeated)
        {
            if (interior == null)
                interior = FindAnyObjectByType<BusInterior>();
            Transform seat = interior != null ? interior.GetSeat(seatIndex.Value) : null;
            if (seat != null)
                transform.SetPositionAndRotation(seat.position - seat.up * HipHeight, seat.rotation);
        }

        UpdateLabel();
    }

    private void UpdateLabel()
    {
        if (label == null)
            return;

        var text = new System.Text.StringBuilder();
        if (Time.time < speechUntil && !string.IsNullOrEmpty(speech))
            text.Append($"<color=#FFFFFF><i>\"{speech}\"</i></color>\n");
        if (WantedDrink != DrinkType.None)
            text.Append($"<color=#FFFFFF>{DrinkTypes.DisplayName(WantedDrink)} istiyor ({RequestSecondsLeft:0})</color>\n");
        if (IsSeated && !TicketChecked)
            text.Append("<color=#9FD3FF>Bilet?</color>\n");

        float value = satisfaction.Value;
        string color = value >= 70f ? "#6BE36B" : value >= 40f ? "#F2D24B" : "#F25A4B";
        text.Append($"<color={color}>%{value:0}</color>");
        label.text = text.ToString();

        Camera viewer = FindViewerCamera();
        if (viewer != null)
            label.transform.rotation = Quaternion.LookRotation(label.transform.position - viewer.transform.position);
    }

    private static Camera cachedViewer;

    // The local player's camera - other players' camera rigs are disabled, so the first
    // enabled camera is ours.
    private static Camera FindViewerCamera()
    {
        if (cachedViewer != null && cachedViewer.isActiveAndEnabled)
            return cachedViewer;

        cachedViewer = Camera.main;
        if (cachedViewer == null || !cachedViewer.isActiveAndEnabled)
            cachedViewer = Camera.allCamerasCount > 0 ? Camera.allCameras[0] : null;
        return cachedViewer;
    }

    private static TextMesh CreateLabel(Transform parent)
    {
        GameObject labelObj = new GameObject("PassengerLabel");
        labelObj.transform.SetParent(parent, false);
        labelObj.transform.localPosition = new Vector3(0f, 2.05f, 0f);

        Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        TextMesh text = labelObj.AddComponent<TextMesh>();
        text.font = font;
        text.fontSize = 48;
        text.characterSize = 0.04f;
        text.anchor = TextAnchor.LowerCenter;
        text.alignment = TextAlignment.Center;
        text.richText = true;
        labelObj.GetComponent<MeshRenderer>().sharedMaterial = font.material;
        return text;
    }
}
