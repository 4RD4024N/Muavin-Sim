using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

// A passenger's ride: their seat on the bus, how satisfied they are, what they're asking for
// (and how long they'll wait for it), and whether the conductor has checked their ticket.
// The server runs all the rules; every peer shows the result (seated pose, the label above
// their head, short spoken replies).
//
// Passengers come from a pool placed in the scene: TripManager puts some of them on each trip
// (InTrip) and the rest stay hidden until a later one needs them.
//
// Runs late so the seat snap in LateUpdate wins over NetworkTransform moving the NPC.
[DefaultExecutionOrder(1000)]
public class Passenger : NetworkBehaviour
{
    // Hip pivot height of the humanoid rig above its feet (PlayerSceneSetup.HumanFigureScale).
    private const float HipHeight = 0.85f;
    private const float LabelHeight = 2.05f; // standing: over the head
    private const float IconHeight = 2.2f;

    public static readonly List<Passenger> All = new List<Passenger>();

    [Header("Satisfaction (0-100)")]
    [SerializeField] private float startingSatisfaction = 75f;
    [SerializeField] private float waitingDecay = 0.1f;          // per second while waiting for bags
    // Ride comfort: they put up with a fair bit of a bus's swaying and braking - only really
    // rough driving costs much, and slowly.
    [SerializeField] private float comfortableAcceleration = 3.2f; // m/s², smoothed ride acceleration
    [SerializeField] private float harshRidePenalty = 0.6f;      // per second, per m/s² over comfortable
    [SerializeField] private float crashAcceleration = 7.5f;
    [SerializeField] private float crashPenalty = 6f;
    [SerializeField] private float calmRecovery = 0.05f;         // per second on a smooth ride, nothing wanted
    [SerializeField] private float thirstDecay = 0.4f;           // per second while a request waits
    [SerializeField] private float servedBonus = 15f;            // for a full cup; scaled by how full
    [SerializeField] private float wrongItemPenalty = 2f;
    // Speeding scares them: this far over the limit is tolerated, beyond it satisfaction drops
    // per second per km/h, and now and then someone says so.
    [SerializeField] private float speedingGraceKmh = 10f;
    [SerializeField] private float speedingPenalty = 0.03f;
    [SerializeField] private Vector2 speedingComplaintDelay = new Vector2(20f, 45f);

    [Header("Requests (seconds)")]
    [SerializeField] private Vector2 firstRequestDelay = new Vector2(50f, 110f);
    [SerializeField] private Vector2 nextRequestDelay = new Vector2(140f, 280f);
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
    // On the current trip (shown and running) or waiting in the pool (hidden).
    private readonly NetworkVariable<bool> inTrip = new NetworkVariable<bool>(
        false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    // How they look this trip (HumanAppearance): a new person every trip.
    private readonly NetworkVariable<int> appearanceSeed = new NetworkVariable<int>(
        0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    private CharacterController controller;
    private HumanoidLimbAnimator limbAnimator;
    private HumanAnimator humanAnimator;
    private PassengerTicketHolder ticketHolder;
    private BusInterior interior;
    private TextMesh label;
    // A small icon over the head (a drink wanted, a ticket to check, or unhappy); the words
    // (request, mood, what they say) only when the local player looks at them.
    private SpriteRenderer icon;
    private string speech;
    private float speechUntil;

    // Server-side working values; pushed to the NetworkVariables only on meaningful change.
    private float serverSatisfaction;
    private float nextRequestTime;
    private float crashCooldownEnd;
    private float nextSpeedingComplaint;

    private static readonly string[] SpeedingComplaints =
    {
        "Çok hızlı gidiyoruz!",
        "Muavin bey, kaptana söyleyin yavaşlasın!",
        "Bu ne hız böyle?!",
        "Acelemiz yok, yavaş olsun!",
    };

    public bool InTrip => inTrip.Value;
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
    public float RequestPatience => requestPatience * (Skills.Has(Skills.PatientPassengers) ? 1.4f : 1f);

    private static double ServerNow => NetworkManager.Singleton != null ? NetworkManager.Singleton.ServerTime.Time : Time.timeAsDouble;

    private void Awake()
    {
        controller = GetComponent<CharacterController>();
        limbAnimator = GetComponentInChildren<HumanoidLimbAnimator>();
        humanAnimator = GetComponentInChildren<HumanAnimator>();
        ticketHolder = GetComponent<PassengerTicketHolder>();
        if (!TryGetComponent(out Footsteps steps))
            steps = gameObject.AddComponent<Footsteps>();
        steps.Configure(0.3f);
        if (!TryGetComponent(out PassengerLife _))
            gameObject.AddComponent<PassengerLife>();
        label = CreateLabel(transform);
        icon = CreateIcon(transform);
    }

    private void OnEnable() => All.Add(this);
    private void OnDisable() => All.Remove(this);

    public override void OnNetworkSpawn()
    {
        seatIndex.OnValueChanged += HandleSeatChanged;
        inTrip.OnValueChanged += HandleInTripChanged;
        appearanceSeed.OnValueChanged += HandleAppearanceChanged;
        ApplySeated();
        ApplyVisible();
        ApplyAppearance();

        if (IsServer)
        {
            serverSatisfaction = startingSatisfaction;
            satisfaction.Value = startingSatisfaction;
        }
    }

    public override void OnNetworkDespawn()
    {
        seatIndex.OnValueChanged -= HandleSeatChanged;
        inTrip.OnValueChanged -= HandleInTripChanged;
        appearanceSeed.OnValueChanged -= HandleAppearanceChanged;
    }

    private void HandleAppearanceChanged(int previous, int current) => ApplyAppearance();

    private void ApplyAppearance()
    {
        if (appearanceSeed.Value == 0)
            return;
        HumanAppearance appearance = GetComponentInChildren<HumanAppearance>(true);
        if (appearance != null)
            appearance.Apply(appearanceSeed.Value, conductor: false);
    }

    // Server: joins a new trip with a fresh mood and ticket state, looking like 'appearance'
    // (a HumanAppearance seed).
    public void ServerBeginTrip(int appearance)
    {
        if (!IsServer)
            return;
        interior = null;
        serverSatisfaction = startingSatisfaction;
        satisfaction.Value = startingSatisfaction;
        wantedDrink.Value = 0;
        ticketChecked.Value = false;
        seatIndex.Value = -1;
        crashCooldownEnd = 0f;
        nextSpeedingComplaint = 0f;
        appearanceSeed.Value = appearance;
        inTrip.Value = true;
    }

    // Server: back to the pool (left the destination, or the trip ended).
    public void ServerEndTrip()
    {
        if (!IsServer)
            return;
        wantedDrink.Value = 0;
        seatIndex.Value = -1;
        inTrip.Value = false;
    }

    private void HandleInTripChanged(bool previous, bool current) => ApplyVisible();

    // Pool passengers are hidden on every peer: no body, no label, nothing to aim at.
    private void ApplyVisible()
    {
        bool visible = inTrip.Value;
        foreach (Renderer r in GetComponentsInChildren<Renderer>(true))
            r.enabled = visible;
        foreach (Collider c in GetComponents<Collider>())
        {
            if (c is CharacterController)
                continue; // NpcFollower switches the controller itself
            c.enabled = visible;
        }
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
        // A small tip for the service (less for a half-spilled cup), paid with the trip.
        int tip = Mathf.RoundToInt(drinkTip * fill * TipFactor / 5f) * 5;
        if (tip > 0 && TripManager.Instance != null)
        {
            TripManager.Instance.ServerAddDrinkTip(tip);
            MoneyPopClientRpc(tip);
        }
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
        MoneyPopClientRpc(TripManager.Instance != null ? TripManager.Instance.FarePerTicket : 0);
        bool rightSeat = seatIndex.Value == TicketSeat;
        SayClientRpc(rightSeat ? "Buyrun, biletim." : $"Buyrun... benim koltuğum {TicketSeat + 1} numaraymış.");
    }

    [SerializeField] private int drinkTip = 25;

    // The bus's comfort (BusCatalog): a better bus wears its passengers' patience down slower.
    private static Vehicle comfortBus;
    private static float Comfort
    {
        get
        {
            if (comfortBus == null || !comfortBus.isActiveAndEnabled) // gone, or the parked scene bus after a swap
                comfortBus = FindAnyObjectByType<Vehicle>();
            return comfortBus != null ? Mathf.Max(0.3f, comfortBus.Spec.comfort) : 1f;
        }
    }
    private static float MoodPerSecond => comfortBus != null ? comfortBus.Spec.moodPerMinute / 60f : 0f;
    private static float TipFactor => comfortBus != null ? comfortBus.Spec.tipFactor : 1f;

    // Money made off this passenger, over their head on every peer.
    [Rpc(SendTo.ClientsAndHost)]
    private void MoneyPopClientRpc(int amount) => MoneyPop.Show(transform.position + Vector3.up * (IsSeated ? 1.55f : 2f), amount);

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
        if (IsServer && IsSpawned && inTrip.Value)
            UpdateSatisfaction(Time.deltaTime);
    }

    private void UpdateSatisfaction(float dt)
    {
        if (!IsSeated)
        {
            if (ticketHolder != null && !ticketHolder.AllBagsDelivered)
                serverSatisfaction -= waitingDecay * (Skills.Has(Skills.TidyHold) ? 0.3f : 1f) / Comfort * dt;
        }
        else
        {
            if (interior == null || !interior.isActiveAndEnabled) // gone, or the parked scene bus after a swap
                interior = FindAnyObjectByType<BusInterior>();

            float ride = interior != null ? interior.RideAcceleration : 0f;
            float roughness = Skills.Has(Skills.SmoothRide) ? 0.6f : 1f;
            if (ride > crashAcceleration && Time.time > crashCooldownEnd)
            {
                serverSatisfaction -= crashPenalty * roughness;
                crashCooldownEnd = Time.time + 2f;
            }

            float overSpeed = (interior != null ? interior.Speed * 3.6f : 0f) - TripManager.SpeedLimitKmh - speedingGraceKmh;
            if (overSpeed > 0f)
            {
                serverSatisfaction -= overSpeed * speedingPenalty * dt;
                if (Time.time >= nextSpeedingComplaint)
                {
                    if (nextSpeedingComplaint > 0f && Random.value < 0.5f)
                        SayClientRpc(SpeedingComplaints[Random.Range(0, SpeedingComplaints.Length)]);
                    nextSpeedingComplaint = Time.time + Random.Range(speedingComplaintDelay.x, speedingComplaintDelay.y);
                }
            }

            if (ride > comfortableAcceleration)
                serverSatisfaction -= (ride - comfortableAcceleration) * harshRidePenalty * roughness / Comfort * dt;
            else if (wantedDrink.Value == 0 && overSpeed <= 0f)
                serverSatisfaction += (calmRecovery + MoodPerSecond) * dt; // a fine bus lifts the mood

            if (wantedDrink.Value == 0 && Time.time >= nextRequestTime)
            {
                DrinkType request = DrinkTypes.Requestable[Random.Range(0, DrinkTypes.Requestable.Length)];
                wantedDrink.Value = (byte)request;
                requestExpiresAt.Value = ServerNow + RequestPatience;
            }
            else if (wantedDrink.Value != 0)
            {
                serverSatisfaction -= thirstDecay / Comfort * dt;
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
        if (humanAnimator != null)
            humanAnimator.SetSeated(IsSeated);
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
            if (interior == null || !interior.isActiveAndEnabled) // gone, or the parked scene bus after a swap
                interior = FindAnyObjectByType<BusInterior>();
            Transform seat = interior != null ? interior.GetSeat(seatIndex.Value) : null;
            if (seat != null)
                transform.SetPositionAndRotation(seat.position - seat.up * HipHeight, seat.rotation);
            PlaceOverAisle(seat);
        }
        else if (label != null && label.transform.localPosition.y != LabelHeight)
        {
            label.transform.localPosition = new Vector3(0f, LabelHeight, 0f);
            if (icon != null)
                icon.transform.localPosition = new Vector3(0f, IconHeight, 0f);
        }

        UpdateLabel();
    }

    // Seated, the window seats are under the luggage racks: the words and the icon go just over
    // the head and out toward the aisle, under the open ceiling, instead of up into the rack.
    private void PlaceOverAisle(Transform seat)
    {
        if (label == null || seat == null || interior == null)
            return;
        Transform bus = interior.transform;
        Vector3 hip = bus.InverseTransformPoint(seat.position);
        float aisleward = Mathf.Lerp(hip.z, interior.AisleZ, 0.7f);
        label.transform.position = bus.TransformPoint(new Vector3(hip.x, hip.y + 0.8f, aisleward));
        if (icon != null)
            icon.transform.position = bus.TransformPoint(new Vector3(hip.x, hip.y + 0.95f, aisleward));
    }

    private void UpdateLabel()
    {
        if (label == null)
            return;
        if (!inTrip.Value)
        {
            label.text = "";
            if (icon != null)
                icon.enabled = false;
            return;
        }

        Camera viewer = FindViewerCamera();
        Vector3 head = label.transform.position;
        float distance = viewer != null ? Vector3.Distance(viewer.transform.position, head) : 99f;
        bool lookedAt = viewer != null && distance < 10f
                        && Vector3.Angle(viewer.transform.forward, head - Vector3.up * 0.6f - viewer.transform.position) < Mathf.Lerp(14f, 5f, distance / 10f);
        bool speaking = Time.time < speechUntil && !string.IsNullOrEmpty(speech) && distance < 14f;
        float value = satisfaction.Value;

        var text = new System.Text.StringBuilder();
        if (speaking)
            text.Append($"<color=#FFFFFF><i>\"{speech}\"</i></color>\n");
        if (lookedAt)
        {
            if (WantedDrink != DrinkType.None)
                text.Append($"<color=#FFD58A>{DrinkTypes.DisplayName(WantedDrink)} istiyor ({RequestSecondsLeft:0})</color>\n");
            if (IsSeated && !TicketChecked)
                text.Append("<color=#9FD3FF>Bileti kontrol edilmedi</color>\n");
            string color = value >= 70f ? "#6BE36B" : value >= 40f ? "#F2D24B" : "#F25A4B";
            text.Append($"<color={color}>Memnuniyet %{value:0}</color>");
        }
        label.text = text.ToString();

        // The icon: the most pressing thing about them, hidden while their words show.
        WorldIcons.Kind? kind = WantedDrink != DrinkType.None ? WorldIcons.Kind.Drink
            : IsSeated && !TicketChecked ? WorldIcons.Kind.Ticket
            : value < 40f ? WorldIcons.Kind.Unhappy
            : (WorldIcons.Kind?)null;
        if (icon != null)
        {
            icon.enabled = kind.HasValue && !lookedAt && distance < 40f;
            if (kind.HasValue)
                icon.sprite = WorldIcons.Get(kind.Value);
        }

        if (viewer != null)
        {
            label.transform.rotation = Quaternion.LookRotation(label.transform.position - viewer.transform.position);
            if (icon != null)
                icon.transform.rotation = Quaternion.LookRotation(icon.transform.position - viewer.transform.position);
        }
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

    private static SpriteRenderer CreateIcon(Transform parent)
    {
        GameObject iconObj = new GameObject("PassengerIcon");
        iconObj.transform.SetParent(parent, false);
        iconObj.transform.localPosition = new Vector3(0f, IconHeight, 0f);
        iconObj.transform.localScale = Vector3.one * 0.3f;
        SpriteRenderer renderer = iconObj.AddComponent<SpriteRenderer>();
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        renderer.enabled = false;
        return renderer;
    }

    private static TextMesh CreateLabel(Transform parent)
    {
        GameObject labelObj = new GameObject("PassengerLabel");
        labelObj.transform.SetParent(parent, false);
        labelObj.transform.localPosition = new Vector3(0f, LabelHeight, 0f);

        Font font = UiTheme.Font;
        TextMesh text = labelObj.AddComponent<TextMesh>();
        text.font = font;
        text.fontSize = 48;
        text.characterSize = 0.04f;
        text.anchor = TextAnchor.LowerCenter;
        text.alignment = TextAlignment.Center;
        text.richText = true;
        labelObj.GetComponent<MeshRenderer>().sharedMaterial = UiTheme.Text3DMaterial;
        return text;
    }
}
