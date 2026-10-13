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
// Now and then one of them makes trouble on the road (TripManager picks who and what): feels
// faint (water or cologne brings them round - or it's serious and an ambulance has to come),
// lights a cigarette, shouts into their phone, has a crying baby (a bottle of water or juice
// quiets it). The ones around them mind while it lasts; the conductor sees to it with E (and
// what's in hand). Seen to: they're grateful (a tip). Left: it ends badly.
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
    [SerializeField] private float climatePenalty = 0.35f;       // per second in a cabin far too hot or cold (BusClimate)
    [SerializeField] private float servedBonus = 15f;            // for a full cup; scaled by how full
    [SerializeField] private float wrongItemPenalty = 2f;
    // Speeding scares them: this far over the limit is tolerated, beyond it satisfaction drops
    // per second per km/h, and now and then someone says so.
    [SerializeField] private float speedingGraceKmh = 10f;
    [SerializeField] private float speedingPenalty = 0.03f;
    [SerializeField] private Vector2 speedingComplaintDelay = new Vector2(20f, 45f);

    [Header("Requests (seconds)")]
    [SerializeField] private Vector2 firstRequestDelay = new Vector2(50f, 200f);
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
    // Picked up at a roadside stop: no ticket - the conductor sells one on board (E).
    private readonly NetworkVariable<bool> ticketless = new NetworkVariable<bool>(
        false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    // Wandered off at the rest stop: won't come back by themselves - someone has to find them (E).
    private readonly NetworkVariable<bool> lost = new NetworkVariable<bool>(
        false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    // How they look this trip (HumanAppearance): a new person every trip.
    private readonly NetworkVariable<int> appearanceSeed = new NetworkVariable<int>(
        0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    public enum Trouble : byte { None, Sick, SeriouslyIll, AwaitingAmbulance, Smoking, LoudPhone, CryingBaby }
    private readonly NetworkVariable<byte> trouble = new NetworkVariable<byte>(
        0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private float troubleSince;      // server
    private bool troubleWarned;      // server: told once already (a smoker may need telling twice)
    private float warnedAt;          // server
    private float troubleNextLine;   // server
    private ParticleSystem smoke;    // every peer, while they smoke
    // With a baby in their arms for the rest of the trip, once it has cried.
    private readonly NetworkVariable<bool> withBaby = new NetworkVariable<bool>(
        false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private GameObject baby, phoneAtEar, cigarette;
    private Transform headBone, handBone;

    // What they were served, in hand while they have it, then its empty (DrinkTypes.EmptyFlag)
    // left by their side until the conductor collects it (onto a tray, PlayerController).
    // Left too long, it bothers them. Server-written; every peer shows it.
    private readonly NetworkVariable<byte> consumable = new NetworkVariable<byte>(
        0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private const float EmptyBothersAfter = 150f;   // seconds before an uncollected empty is minded
    private const float EmptyDrain = 0.04f;         // satisfaction per second after that
    private float finishedAt;                       // server: when the one in hand is finished
    private float emptySince;                       // server: since when the empty has waited
    private float nextEmptyComplaint;
    private GameObject consumableShown;
    private byte consumableShownCode;
    public bool HasEmpty => inTrip.Value && IsSeated && DrinkTypes.IsEmpty(consumable.Value);

    // Rubbish dropped at their feet now and then on the way (a tissue, a newspaper, a crisp
    // packet, sunflower-seed shells) - the conductor collects it into a bin bag. Left lying,
    // it bothers them like an empty does.
    private readonly NetworkVariable<byte> floorTrash = new NetworkVariable<byte>(
        0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private float nextTrashRoll, floorTrashSince, nextTrashComplaint;
    private GameObject floorTrashShown;
    private byte floorTrashShownKind;
    public bool HasFloorTrash => inTrip.Value && IsSeated && floorTrash.Value != 0;
    public string FloorTrashName => TrashName(floorTrash.Value);

    public static string TrashName(byte kind) => kind switch
    {
        1 => "peçete",
        2 => "gazete",
        3 => "cips paketi",
        4 => "çekirdek kabukları",
        _ => "çöp",
    };
    public DrinkType EmptyOf => DrinkTypes.Of(consumable.Value);
    private AudioSource cry;          // every peer, while the baby cries
    private static AudioClip cryClip;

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
    private float nextClimateComplaint;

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
    public bool IsTicketless => ticketless.Value;
    public bool IsLost => lost.Value;
    public Trouble CurrentTrouble => (Trouble)trouble.Value;
    // Something the conductor can see to now (not just waiting for the ambulance).
    public bool NeedsAttention => trouble.Value != 0 && trouble.Value != (byte)Trouble.AwaitingAmbulance;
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
        steps.Configure(0.22f);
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
        ticketless.Value = false;
        lost.Value = false;
        seatIndex.Value = -1;
        crashCooldownEnd = 0f;
        nextSpeedingComplaint = 0f;
        trouble.Value = 0;
        withBaby.Value = false;
        appearanceSeed.Value = appearance;
        inTrip.Value = true;
    }

    // Server: picked up at a roadside stop, with no ticket yet.
    public void ServerSetTicketless(bool value)
    {
        if (IsServer)
            ticketless.Value = value;
    }

    // Server: wandered off at the rest stop (TripManager) - until someone finds them.
    public void ServerSetLost(bool value)
    {
        if (IsServer)
            lost.Value = value;
    }

    // E on a lost passenger: they're found and head back to the bus.
    public void RequestCallBack() => CallBackServerRpc();

    [Rpc(SendTo.Server)]
    private void CallBackServerRpc()
    {
        if (!lost.Value)
            return;
        lost.Value = false;
        GetComponent<NpcFollower>()?.ServerComeBack();
        SayClientRpc("Ay, kusura bakmayın - saati kaçırmışım, geliyorum!");
        TripManager.Instance?.ServerLostPassengerFound(PassengerName);
    }

    // Server: back to the pool (left the destination, or the trip ended).
    public void ServerEndTrip()
    {
        if (!IsServer)
            return;
        wantedDrink.Value = 0;
        seatIndex.Value = -1;
        lost.Value = false;
        ticketless.Value = false;
        trouble.Value = 0;
        withBaby.Value = false;
        inTrip.Value = false;
        offersTaken = 0;
        lastOfferTaken = -1000f;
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

    // Server only - seated now in 'seat' of 'bus' (the bus swapped for another under them).
    public void ServerMoveSeat(BusInterior bus, int seat)
    {
        if (!IsServer || bus == null || bus.GetSeat(seat) == null)
            return;
        interior = bus;
        seatIndex.Value = seat;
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
    public bool TryServe(DrinkType drink, float cupFill, float quality = 1f)
    {
        if (!IsServer || !IsSeated || drink == DrinkType.None)
            return false;
        if (wantedDrink.Value == 0)
            return TryOffer(drink, cupFill, quality);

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
        bool stale = quality < 0.9f;
        fill *= Mathf.Clamp01(quality);
        serverSatisfaction += servedBonus * fill;
        wantedDrink.Value = 0;
        nextRequestTime = Time.time + Random.Range(nextRequestDelay.x, nextRequestDelay.y);
        PushSatisfaction(force: true);
        SayClientRpc(drink == DrinkType.Cologne ? CologneThanks(quality)
            : stale ? "Bu çay bayatlamış ama... neyse, sağ ol." : fill > 0.85f ? "Teşekkürler!" : "Sağ ol... biraz dökülmüş ama.");
        StartHaving(drink);
        // A small tip for the service (less for a half-spilled cup), paid with the trip.
        int tip = Mathf.RoundToInt(drinkTip * fill * TipFactor / 5f) * 5;
        if (tip > 0 && TripManager.Instance != null)
        {
            TripManager.Instance.ServerAddDrinkTip(tip);
            MoneyPopClientRpc(tip);
        }
        return true;
    }

    // Something they didn't ask for, offered to cheer them up: most take it (less glad than for
    // what they wanted, and less each time), some don't care for that one, and nobody takes
    // another right after the last. Refused: no harm done, the conductor keeps it.
    [SerializeField] private float offeredBonus = 9f;
    [SerializeField] private float offerCooldown = 90f;
    private float lastOfferTaken = -1000f;
    private int offersTaken;

    private bool TryOffer(DrinkType drink, float cupFill, float quality)
    {
        if (Time.time - lastOfferTaken < offerCooldown)
        {
            SayClientRpc("Az önce aldım, sağ olun.");
            return false;
        }
        if (DrinkTypes.CanSpill(drink) && cupFill < minimumCupFill)
        {
            SayClientRpc("Yarım bardak mı? Kalsın, teşekkürler.");
            return false;
        }
        // Each passenger likes some things and not others (the same on every offer).
        uint taste = (uint)(NetworkObjectId * 2654435761UL) ^ ((uint)drink * 40503u);
        if (taste % 100 < 22)
        {
            SayClientRpc($"Teşekkürler, {DrinkTypes.DisplayName(drink).ToLowerInvariant()} sevmem.");
            return false;
        }
        float fill = (DrinkTypes.CanSpill(drink) ? Mathf.Clamp01(cupFill) : 1f) * Mathf.Clamp01(quality);
        serverSatisfaction += offeredBonus * fill * Mathf.Pow(0.6f, offersTaken);
        offersTaken++;
        lastOfferTaken = Time.time;
        StartHaving(drink);
        nextRequestTime = Mathf.Max(nextRequestTime, Time.time + Random.Range(nextRequestDelay.x, nextRequestDelay.y) * 0.5f);
        PushSatisfaction(force: true);
        string[] thanks = { "Aa, ne ince düşünce, sağ olun!", "Tam da canım çekiyordu, teşekkürler.", "Eksik olmayın!", "Çok naziksiniz." };
        SayClientRpc(thanks[Random.Range(0, thanks.Length)]);
        return true;
    }

    // E on a seated passenger: they hand over their ticket to be checked (the fare counts
    // at the end of the trip only for checked tickets).
    public void RequestTicketCheck() => CheckTicketServerRpc();

    [Rpc(SendTo.Server)]
    private void CheckTicketServerRpc(RpcParams rpcParams = default)
    {
        if (!IsSeated || ticketChecked.Value)
            return;
        PlayerController checker = PlayerController.OfClient(rpcParams.Receive.SenderClientId);
        if (checker == null || Vector3.Distance(checker.transform.position, transform.position) > PlayerController.ServerReach)
            return;
        ticketChecked.Value = true;
        int fare = TripManager.Instance != null ? TripManager.Instance.FarePerTicket : 0;
        MoneyPopClientRpc(fare);
        if (ticketless.Value)
        {
            // Picked up on the way: the ticket is sold here, for the seat they took.
            ticketless.Value = false;
            SayClientRpc($"Buyrun, {fare} TL. Bir bilet lütfen.");
            return;
        }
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
                comfortBus = Vehicle.ServiceBus;
            return comfortBus != null ? Mathf.Max(0.3f, comfortBus.Spec.comfort * comfortBus.Mods.ComfortFactor // and its suspension (BusMods)
                                                        * Company.ComfortFactor(comfortBus.Spec.id)) : 1f;   // and its wear (Company)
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
        {
            UpdateSatisfaction(Time.deltaTime);
            UpdateTrouble(Time.deltaTime);
            UpdateConsumable(Time.deltaTime);
        }
        else if (IsServer && IsSpawned && (consumable.Value != 0 || floorTrash.Value != 0))
        {
            consumable.Value = 0; // off the bus: whatever they had goes with them
            floorTrash.Value = 0;
            nextTrashRoll = 0f;
        }
        ShowTrouble();
        ShowConsumable();
        ShowFloorTrash();
        if (floorTrashShown != null)
        {
            // Collecting: the local player with the bin bag in hand sees where the litter lies.
            NetworkManager network = NetworkManager.Singleton;
            PlayerController local = network != null ? PlayerController.OfClient(network.LocalClientId) : null;
            TrashVisual.ShowMarker(floorTrashShown, local != null && local.HeldDrink == DrinkType.TrashBag);
        }
    }

    // --- Trouble on the road ---

    // How much it bothers the passengers around (per second, within NeighborRadius), and
    // how long before it ends by itself, badly.
    private const float NeighborRadius = 4.5f;

    private static float NeighborDrain(Trouble t) => t switch
    {
        Trouble.Smoking => 0.22f,
        Trouble.LoudPhone => 0.14f,
        Trouble.CryingBaby => 0.16f,
        Trouble.Sick or Trouble.SeriouslyIll or Trouble.AwaitingAmbulance => 0.04f, // worried for them
        _ => 0f,
    };

    private static float GivesUpAfter(Trouble t) => t switch
    {
        Trouble.Sick => 120f,
        Trouble.SeriouslyIll => 100f,
        Trouble.AwaitingAmbulance => float.MaxValue, // TripManager decides
        _ => 150f,
    };

    private static string[] Lines(Trouble t) => t switch
    {
        Trouble.Sick => new[] { "Başım dönüyor... fenalaştım.", "Muavin bey... biraz su?", "Midem bulanıyor..." },
        Trouble.SeriouslyIll => new[] { "Göğsüm... sıkışıyor...", "Nefes alamıyorum...", "Yardım edin..." },
        Trouble.AwaitingAmbulance => new[] { "Ambulans geliyor mu?", "Dayanamıyorum..." },
        Trouble.Smoking => new[] { "Bir tane yakayım bari...", "(sigarasını tüttürüyor)", "Camı açarım, bir şey olmaz." },
        Trouble.LoudPhone => new[] { "ALO! DUYAMIYORUM! ALOOO!", "EVET OTOBÜSTEYİM! OTOBÜSTE DİYORUM!", "NE DEDİN? ÇEKMİYOR BURASI!" },
        Trouble.CryingBaby => new[] { "Ingaaa! Ingaaa!", "Şşşt, tamam yavrum, tamam...", "Susmuyor ki... susuz kaldı galiba." },
        _ => new string[0],
    };

    // Server (TripManager): starts it.
    public void ServerStartTrouble(Trouble t)
    {
        if (!IsServer || !IsSeated)
            return;
        trouble.Value = (byte)t;
        if (t == Trouble.CryingBaby)
            withBaby.Value = true;
        troubleSince = Time.time;
        troubleWarned = false;
        troubleNextLine = Time.time + 9f;
        string[] lines = Lines(t);
        if (lines.Length > 0)
            SayClientRpc(lines[0]);
    }

    private void UpdateTrouble(float dt)
    {
        Trouble t = CurrentTrouble;
        if (t == Trouble.None)
            return;
        if (!IsSeated)
        {
            trouble.Value = 0;
            return;
        }
        // The ones around them mind; a sick one feels worse.
        float drain = NeighborDrain(t);
        foreach (Passenger other in All)
        {
            if (other == this || !other.InTrip || !other.IsSeated)
                continue;
            if ((other.transform.position - transform.position).sqrMagnitude < NeighborRadius * NeighborRadius)
                other.ServerNudgeSatisfaction(-drain * dt);
        }
        if (t == Trouble.Sick || t == Trouble.SeriouslyIll)
            ServerNudgeSatisfaction(-0.15f * dt);

        if (Time.time >= troubleNextLine)
        {
            troubleNextLine = Time.time + Random.Range(10f, 16f);
            string[] lines = Lines(t);
            if (lines.Length > 0)
                SayClientRpc(lines[Random.Range(0, lines.Length)]);
        }
        // Told once, a smoker finishes it and puts it out by themselves.
        if (t == Trouble.Smoking && troubleWarned && Time.time - warnedAt > 40f)
        {
            SayClientRpc("Tamam, söndürdüm işte.");
            ServerEndTrouble(true, 15);
            return;
        }
        if (Time.time - troubleSince > GivesUpAfter(t))
            ServerEndTrouble(false);
    }

    // Server: seen to (good) or left too long (bad). TripManager keeps the count.
    public void ServerEndTrouble(bool good, int bonus = 0)
    {
        if (!IsServer || trouble.Value == 0)
            return;
        Trouble t = CurrentTrouble;
        trouble.Value = 0;
        if (good)
        {
            serverSatisfaction += t == Trouble.Smoking || t == Trouble.LoudPhone ? -5f : 20f;
            TripManager.Instance?.ServerTroubleHandled(this, bonus);
        }
        else
        {
            serverSatisfaction -= t == Trouble.Sick || t == Trouble.SeriouslyIll || t == Trouble.AwaitingAmbulance ? 30f : 0f;
            SayClientRpc(t switch
            {
                Trouble.Sick => "Kimse ilgilenmedi... neyse, geçti.",
                Trouble.SeriouslyIll or Trouble.AwaitingAmbulance => "Allah'tan geçti... kimse yardım etmedi ama!",
                Trouble.CryingBaby => "Sonunda uyudu...",
                _ => "",
            });
            TripManager.Instance?.ServerTroubleIgnored(this, t);
        }
        PushSatisfaction(force: true);
    }

    // Server: E from the conductor with 'held' in hand - true if what they held was used up.
    public bool ServerAttend(DrinkType held)
    {
        if (!IsServer || !NeedsAttention)
            return false;
        Trouble t = CurrentTrouble;
        switch (t)
        {
            case Trouble.Sick:
            case Trouble.SeriouslyIll:
                if (held != DrinkType.Water && held != DrinkType.Cologne)
                {
                    SayClientRpc("Su... ya da biraz kolonya, lütfen...");
                    return false;
                }
                if (t == Trouble.SeriouslyIll)
                {
                    // Better for a moment - but it's serious: an ambulance (TripManager).
                    trouble.Value = (byte)Trouble.AwaitingAmbulance;
                    troubleSince = Time.time;
                    SayClientRpc("Sağ olun... ama çok kötüyüm, hastaneye gitmem lazım...");
                    TripManager.Instance?.ServerNeedAmbulance(this);
                    return true;
                }
                SayClientRpc(held == DrinkType.Cologne ? "Oh, kolonya iyi geldi... sağ olun." : "Su iyi geldi, toparlandım. Sağ olun.");
                ServerEndTrouble(true, 60);
                return true;
            case Trouble.Smoking:
                if (!troubleWarned && Random.value < 0.4f)
                {
                    troubleWarned = true;
                    warnedAt = Time.time;
                    SayClientRpc("Tamam abi, bitiriyorum şimdi...");
                    return false;
                }
                SayClientRpc("Peki, söndürdüm. Kusura bakmayın.");
                ServerEndTrouble(true, 30);
                return false;
            case Trouble.LoudPhone:
                SayClientRpc("Pardon pardon... sonra ararım, kapatıyorum.");
                ServerEndTrouble(true, 30);
                return false;
            case Trouble.CryingBaby:
                if (held != DrinkType.Water && held != DrinkType.Juice)
                {
                    SayClientRpc("Bir su ya da meyve suyu olsa, susadı galiba...");
                    return false;
                }
                SayClientRpc("Ay sağ olun, sustu bakın! Çok teşekkürler.");
                ServerEndTrouble(true, 50);
                return true;
        }
        return false;
    }

    // Server: a small change that's pushed to the peers only once it adds up.
    public void ServerNudgeSatisfaction(float amount)
    {
        if (!IsServer)
            return;
        serverSatisfaction += amount;
        PushSatisfaction(force: false);
    }

    // What the conductor should do, for the label and the prompt.
    public string TroubleHint => CurrentTrouble switch
    {
        Trouble.Sick => "Fenalaştı - su ya da kolonya götür",
        Trouble.SeriouslyIll => "Durumu ağır - su ya da kolonya götür",
        Trouble.AwaitingAmbulance => "Ambulans bekliyor - emniyet şeridinde dur, dörtlüleri yak",
        Trouble.Smoking => "Sigara içiyor - uyar",
        Trouble.LoudPhone => "Telefonda bağırıyor - uyar",
        Trouble.CryingBaby => "Bebeği ağlıyor - su ya da meyve suyu götür",
        _ => "",
    };

    // Every peer: the cigarette's smoke and the baby's crying while they last.
    private void ShowTrouble()
    {
        Trouble t = inTrip.Value ? CurrentTrouble : Trouble.None;
        bool smoking = t == Trouble.Smoking;
        if (smoking && smoke == null)
            smoke = BuildSmoke(transform);
        if (smoke != null)
        {
            var emission = smoke.emission;
            emission.rateOverTime = smoking ? 9f : 0f;
            smoke.transform.position = transform.position + Vector3.up * (IsSeated ? 1.45f : 1.7f) + transform.forward * 0.25f;
        }
        ShowHeld(t);
        bool crying = t == Trouble.CryingBaby;
        if (crying && cry == null)
        {
            if (cryClip == null)
                cryClip = BuildCry();
            GameObject host = new GameObject("BabyCry");
            host.transform.SetParent(transform, false);
            host.transform.localPosition = new Vector3(0f, 1.2f, 0.2f);
            cry = ProceduralAudio.AddLoopSource(host, cryClip, 1.5f, 18f);
            cry.volume = 0.5f;
        }
        if (cry != null)
        {
            if (crying && !cry.isPlaying)
                cry.Play();
            else if (!crying && cry.isPlaying)
                cry.Stop();
        }
    }

    // The baby in their lap (or arms, standing); the phone at the ear while they shout into it;
    // the cigarette in the right hand while they smoke (PropKit's props; a stick for the latter).
    private void ShowHeld(Trouble t)
    {
        bool inArms = inTrip.Value && withBaby.Value;
        if (inArms && baby == null)
            baby = PropKit.Spawn("Prop_Baby", transform);
        if (baby != null)
        {
            if (baby.activeSelf != inArms)
                baby.SetActive(inArms);
            baby.transform.localPosition = IsSeated ? new Vector3(0f, 1.02f, 0.22f) : new Vector3(0.05f, 1.12f, 0.24f);
            baby.transform.localRotation = Quaternion.Euler(0f, 0f, IsSeated ? 0f : 8f);
        }

        if (headBone == null || handBone == null)
        {
            foreach (Transform bone in GetComponentsInChildren<Transform>(true))
            {
                if (bone.name == "Head") headBone = bone;
                else if (bone.name == "Hand.R") handBone = bone;
            }
        }
        bool calling = t == Trouble.LoudPhone && headBone != null;
        if (calling && phoneAtEar == null)
            phoneAtEar = PropKit.Spawn("Prop_Phone", transform);
        if (phoneAtEar != null)
        {
            if (phoneAtEar.activeSelf != calling)
                phoneAtEar.SetActive(calling);
            if (calling)
            {
                // Upright against the right ear, its screen to the cheek.
                phoneAtEar.transform.SetPositionAndRotation(headBone.position + transform.right * 0.085f + transform.forward * 0.015f,
                    Quaternion.LookRotation((transform.up * 0.9f + transform.forward * 0.35f).normalized, -transform.right));
            }
        }

        bool smoking = t == Trouble.Smoking && handBone != null;
        if (smoking && cigarette == null)
        {
            cigarette = RuntimeMaterials.Primitive(PrimitiveType.Cylinder);
            Destroy(cigarette.GetComponent<Collider>());
            cigarette.name = "Cigarette";
            cigarette.transform.SetParent(handBone, false);
            cigarette.transform.localPosition = new Vector3(0f, 0.08f, 0.03f);
            cigarette.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            cigarette.transform.localScale = new Vector3(0.009f, 0.04f, 0.009f) / Mathf.Max(0.0001f, handBone.lossyScale.x);
            Renderer paper = cigarette.GetComponent<Renderer>();
            paper.material.SetColor("_BaseColor", new Color(0.95f, 0.93f, 0.88f));
            paper.material.EnableKeyword("_EMISSION");
            paper.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        }
        if (cigarette != null && cigarette.activeSelf != smoking)
            cigarette.SetActive(smoking);
    }

    private static ParticleSystem BuildSmoke(Transform parent)
    {
        GameObject host = new GameObject("CigaretteSmoke");
        host.transform.SetParent(parent, false);
        ParticleSystem system = host.AddComponent<ParticleSystem>();
        system.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = system.main;
        main.loop = true;
        main.startLifetime = new ParticleSystem.MinMaxCurve(1.8f, 2.8f);
        main.startSpeed = new ParticleSystem.MinMaxCurve(0.1f, 0.25f);
        main.startSize = new ParticleSystem.MinMaxCurve(0.08f, 0.16f);
        main.startColor = new Color(0.8f, 0.8f, 0.82f, 0.35f);
        main.gravityModifier = -0.03f;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.maxParticles = 80;
        var shape = system.shape;
        shape.shapeType = ParticleSystemShapeType.Sphere;
        shape.radius = 0.02f;
        var size = system.sizeOverLifetime;
        size.enabled = true;
        size.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 0.5f, 1f, 3f));
        var color = system.colorOverLifetime;
        color.enabled = true;
        Gradient fade = new Gradient();
        fade.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
            new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.15f), new GradientAlphaKey(0f, 1f) });
        color.color = fade;
        var emission = system.emission;
        emission.rateOverTime = 0f;
        ParticleSystemRenderer renderer = host.GetComponent<ParticleSystemRenderer>();
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        Material material = BusSpray.BuildMaterial();
        if (material != null)
            renderer.sharedMaterial = material;
        system.Play();
        return system;
    }

    // A baby's cry: wailing bursts that rise and fall, with a breath between (2.4 s, looped).
    private static AudioClip BuildCry()
    {
        int rate = ProceduralAudio.SampleRate;
        int length = Mathf.RoundToInt(rate * 2.4f);
        float[] samples = new float[length];
        double phase = 0.0;
        for (int i = 0; i < length; i++)
        {
            float t = (float)i / rate;
            float burst = Mathf.Repeat(t, 1.2f);
            float envelope = burst < 0.95f ? Mathf.Sin(Mathf.PI * burst / 0.95f) : 0f; // a breath after each
            float hz = 420f + 140f * Mathf.Sin(Mathf.PI * burst / 0.95f) + 20f * Mathf.Sin(2f * Mathf.PI * 7f * t);
            phase += 2.0 * System.Math.PI * hz / rate;
            float p = (float)phase;
            samples[i] = envelope * (Mathf.Sin(p) + 0.5f * Mathf.Sin(2f * p) + 0.3f * Mathf.Sin(3f * p) + 0.15f * Mathf.Sin(4f * p));
        }
        return ProceduralAudio.ToClip("BabyCry", samples, 0.6f);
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
                interior = Vehicle.OnServiceBus<BusInterior>();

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

            // Too hot or too cold in the cabin: the climate on the dash (BusClimate).
            BusClimate climate = interior != null ? interior.GetComponent<BusClimate>() : null;
            float discomfort = climate != null ? climate.Discomfort : 0f;
            if (discomfort > 0f)
            {
                serverSatisfaction -= discomfort * climatePenalty / Comfort * dt;
                if (Time.time >= nextClimateComplaint)
                {
                    if (nextClimateComplaint > 0f && discomfort > 0.25f && Random.value < 0.35f)
                        SayClientRpc(climate.TooHot ? "Çok sıcak burası, klimayı açar mısınız?" : "Üşüdük, kaloriferi açın lütfen!");
                    nextClimateComplaint = Time.time + Random.Range(40f, 90f);
                }
            }

            if (ride > comfortableAcceleration)
                serverSatisfaction -= (ride - comfortableAcceleration) * harshRidePenalty * roughness / Comfort * dt;
            else if (wantedDrink.Value == 0 && overSpeed <= 0f && discomfort <= 0f)
                serverSatisfaction += (calmRecovery + MoodPerSecond) * dt; // a fine bus lifts the mood

            if (wantedDrink.Value == 0 && Time.time >= nextRequestTime && OpenRequests() >= RequestCap())
            {
                // The crew has its hands full: they hold off a while before asking.
                nextRequestTime = Time.time + Random.Range(15f, 40f);
            }
            else if (wantedDrink.Value == 0 && Time.time >= nextRequestTime)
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

    // How many on this bus are waiting for something right now.
    private int OpenRequests()
    {
        int open = 0;
        foreach (Passenger passenger in All)
        {
            if (passenger != null && passenger.interior == interior && passenger.wantedDrink.Value != 0)
                open++;
        }
        return open;
    }

    // As many asking at once as the crew can get round: five for one player, two more for each
    // one after (a full bus boarding together no longer asks all in the same minute).
    private static int RequestCap()
    {
        NetworkManager manager = NetworkManager.Singleton;
        int players = manager != null && manager.IsServer ? Mathf.Max(1, manager.ConnectedClientsIds.Count) : 1;
        return 3 + 2 * players;
    }

    // What they say to cologne poured into their hands, by how well it went (ColognePour).
    private static string CologneThanks(float quality) =>
        quality >= 0.85f ? "Oh, mis gibi! Eline sağlık."
        : quality >= 0.55f ? "Sağ ol... biraz döküldü ama."
        : "Her yere döktün, üstüm başım kolonya oldu!";

    // Server: just handed 'drink' - in hand a minute or two, then its empty put down beside them.
    private void StartHaving(DrinkType drink)
    {
        if (!DrinkTypes.LeavesEmpty(drink) || consumable.Value != 0)
            return; // cologne leaves nothing; an empty already waiting stays the one shown
        consumable.Value = (byte)drink;
        finishedAt = Time.time + Random.Range(45f, 100f);
    }

    private void UpdateConsumable(float dt)
    {
        UpdateFloorTrash(dt);
        byte code = consumable.Value;
        if (code == 0)
            return;
        if (!DrinkTypes.IsEmpty(code))
        {
            if (Time.time >= finishedAt)
            {
                consumable.Value = (byte)(code | DrinkTypes.EmptyFlag);
                emptySince = Time.time;
                nextEmptyComplaint = Time.time + EmptyBothersAfter + Random.Range(10f, 60f);
            }
            return;
        }
        if (Time.time - emptySince < EmptyBothersAfter)
            return;
        serverSatisfaction -= EmptyDrain / Comfort * dt;
        if (Time.time >= nextEmptyComplaint)
        {
            nextEmptyComplaint = Time.time + Random.Range(70f, 140f);
            if (Random.value < 0.6f)
                SayClientRpc($"Şu {DrinkTypes.EmptyName(EmptyOf)} alır mısınız?");
        }
    }

    // Server: now and then something dropped at their feet; left lying long, it's minded.
    private void UpdateFloorTrash(float dt)
    {
        if (floorTrash.Value == 0)
        {
            if (nextTrashRoll <= 0f)
                nextTrashRoll = Time.time + Random.Range(150f, 420f);
            else if (Time.time >= nextTrashRoll)
            {
                nextTrashRoll = Time.time + Random.Range(240f, 600f);
                if (Random.value < 0.4f)
                {
                    floorTrash.Value = (byte)Random.Range(1, 5);
                    floorTrashSince = Time.time;
                    nextTrashComplaint = Time.time + EmptyBothersAfter + Random.Range(20f, 60f);
                }
            }
            return;
        }
        if (Time.time - floorTrashSince < EmptyBothersAfter)
            return;
        serverSatisfaction -= EmptyDrain * 0.75f / Comfort * dt;
        if (Time.time >= nextTrashComplaint)
        {
            nextTrashComplaint = Time.time + Random.Range(80f, 160f);
            if (Random.value < 0.5f)
                SayClientRpc("Yerler çöp içinde, bir poşet getirir misiniz?");
        }
    }

    // Server: the rubbish at their feet picked up (its kind, 0 for none).
    public byte ServerTakeFloorTrash()
    {
        byte kind = floorTrash.Value;
        if (!IsServer || kind == 0)
            return 0;
        floorTrash.Value = 0;
        nextTrashRoll = Time.time + Random.Range(240f, 600f);
        serverSatisfaction += Time.time - floorTrashSince < EmptyBothersAfter ? 1f : 0.4f;
        PushSatisfaction(force: true);
        return kind;
    }

    // Every peer: the rubbish lying on the floor in front of their seat (placed again if they
    // shift in it, settling into the seat after boarding).
    private Vector3 floorTrashPlacedFor;

    private void ShowFloorTrash()
    {
        byte kind = inTrip.Value && IsSeated ? floorTrash.Value : (byte)0;
        if (kind == floorTrashShownKind)
        {
            if (floorTrashShown != null && (transform.position - floorTrashPlacedFor).sqrMagnitude > 0.04f)
                PlaceFloorTrash();
            return;
        }
        floorTrashShownKind = kind;
        if (floorTrashShown != null)
            Destroy(floorTrashShown);
        floorTrashShown = null;
        if (kind == 0)
            return;
        floorTrashShown = TrashVisual.Build(kind, transform, kind * 37 + (int)NetworkObjectId);
        PlaceFloorTrash();
    }

    // On the cabin floor just ahead of the seat: the bus's floor slab under that spot (the
    // lowest of the bus's surfaces there above its underside, if no slab is found).
    private void PlaceFloorTrash()
    {
        floorTrashPlacedFor = transform.position;
        // In the aisle beside their seat (where the conductor walks and sees it; ahead of the
        // seat is under the one in front): the bus's centre line is its local z = 0.
        Vehicle bus = GetComponentInParent<Vehicle>() ?? Vehicle.ServiceBus;
        Vector3 ground = transform.position + transform.forward * 0.3f;
        if (bus != null)
        {
            Vector3 local = bus.transform.InverseTransformPoint(transform.position);
            local.z = Mathf.Sign(local.z) * Mathf.Min(Mathf.Abs(local.z), 0.22f);
            ground = bus.transform.TransformPoint(local);
        }
        Vector3 from = ground + Vector3.up * 1.4f;
        Vector3 at = ground;
        float bestFloor = float.MaxValue, bestAny = float.MaxValue;
        Vector3 anyAt = at;
        bool onFloor = false;
        foreach (RaycastHit hit in Physics.RaycastAll(from, Vector3.down, 3f, ~0, QueryTriggerInteraction.Ignore))
        {
            if (hit.collider.GetComponentInParent<Vehicle>() == null || hit.collider.GetComponentInParent<Passenger>() != null)
                continue; // only the bus itself: not people, not what someone's carrying
            if (hit.collider.name.StartsWith("Floor") && hit.distance < bestFloor)
            {
                bestFloor = hit.distance;
                at = hit.point;
                onFloor = true;
            }
            else if (hit.point.y >= transform.position.y - 0.1f && hit.point.y < bestAny)
            {
                bestAny = hit.point.y;
                anyAt = hit.point;
            }
        }
        Vector3 spot = onFloor ? at : bestAny < float.MaxValue ? anyAt : at;
        // A carpet laid over the floor slab (drawn a few cm above it): on top of that.
        if (bus != null)
        {
            foreach (Renderer renderer in bus.GetComponentsInChildren<Renderer>())
            {
                if (!renderer.name.Contains("Carpet"))
                    continue;
                Bounds b = renderer.bounds;
                if (spot.x >= b.min.x && spot.x <= b.max.x && spot.z >= b.min.z && spot.z <= b.max.z && b.max.y > spot.y && b.max.y - spot.y < 0.12f)
                    spot.y = b.max.y;
            }
        }
        floorTrashShown.transform.position = spot;
        floorTrashShown.transform.rotation = Quaternion.Euler(0f, transform.eulerAngles.y + floorTrashShownKind * 41f, 0f);
    }

    // Server: the empty taken away by the conductor (its code, 0 for none) - a little thanks,
    // more when it hadn't waited long.
    public byte ServerTakeEmpty()
    {
        byte code = consumable.Value;
        if (!IsServer || !DrinkTypes.IsEmpty(code))
            return 0;
        consumable.Value = 0;
        bool quick = Time.time - emptySince < EmptyBothersAfter;
        serverSatisfaction += quick ? 1.5f : 0.5f;
        PushSatisfaction(force: true);
        if (Random.value < 0.5f)
            SayClientRpc(quick ? "Sağ olun." : "Nihayet, sağ olun.");
        return code;
    }

    // Every peer: the drink in hand while they have it, then its empty set down on their right.
    private void ShowConsumable()
    {
        byte code = inTrip.Value && IsSeated ? consumable.Value : (byte)0;
        if (code != consumableShownCode)
        {
            consumableShownCode = code;
            if (consumableShown != null)
                Destroy(consumableShown);
            consumableShown = null;
            if (code != 0)
            {
                GameObject anchor = new GameObject(DrinkTypes.IsEmpty(code) ? "Empty" : "Having");
                anchor.transform.SetParent(transform, false);
                // In the right hand at chest height while having it; on the armrest after.
                anchor.transform.localPosition = DrinkTypes.IsEmpty(code) ? new Vector3(0.27f, 0.98f, 0.18f) : new Vector3(0.14f, 1.12f, 0.3f);
                TrayVisual.CreateItem((DrinkType)code, anchor.transform, 0.11f, 0.075f, asStock: false);
                consumableShown = anchor;
            }
        }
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
                interior = Vehicle.OnServiceBus<BusInterior>();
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
        if (IsLost && distance < 25f)
            text.Append("<color=#F2D24B><b>Kayboldu!</b> E ile otobüse çağır</color>\n");
        if (CurrentTrouble != Trouble.None && distance < 12f)
            text.Append($"<color=#FF8A5C><b>{TroubleHint}</b></color>\n");
        if (speaking)
            text.Append($"<color=#FFFFFF><i>\"{speech}\"</i></color>\n");
        if (lookedAt)
        {
            if (WantedDrink != DrinkType.None)
                text.Append($"<color=#FFD58A>{DrinkTypes.DisplayName(WantedDrink)} istiyor ({RequestSecondsLeft:0})</color>\n");
            if (IsSeated && !TicketChecked)
                text.Append(IsTicketless ? "<color=#FFB15C>Biletsiz - bilet kesilecek</color>\n" : "<color=#9FD3FF>Bileti kontrol edilmedi</color>\n");
            string color = value >= 70f ? "#6BE36B" : value >= 40f ? "#F2D24B" : "#F25A4B";
            text.Append($"<color={color}>Memnuniyet %{value:0}</color>");
        }
        label.text = text.ToString();

        // The icon: the most pressing thing about them, hidden while their words show.
        WorldIcons.Kind? kind = IsLost || CurrentTrouble != Trouble.None ? WorldIcons.Kind.Warning
            : WantedDrink != DrinkType.None ? WorldIcons.Kind.Drink
            : IsSeated && !TicketChecked ? WorldIcons.Kind.Ticket
            : value < 40f ? WorldIcons.Kind.Unhappy
            : (WorldIcons.Kind?)null;
        if (icon != null)
        {
            icon.enabled = kind.HasValue && !lookedAt && distance < (IsLost ? 120f : 40f);
            if (kind.HasValue)
                icon.sprite = kind.Value == WorldIcons.Kind.Drink ? WorldIcons.ForDrink(WantedDrink) : WorldIcons.Get(kind.Value);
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
