using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

// A passenger's ride: their seat on the bus, how satisfied they are, and what they'd like to
// drink. The server runs all the rules; every peer shows the result (seated pose, the
// label above their head).
//
// Runs late so the seat snap in LateUpdate wins over NetworkTransform moving the NPC.
[DefaultExecutionOrder(1000)]
public class Passenger : NetworkBehaviour
{
    private const float HipHeight = 1f; // hip pivot height of the humanoid rig above its feet

    public static readonly List<Passenger> All = new List<Passenger>();

    [Header("Satisfaction (0-100)")]
    [SerializeField] private float startingSatisfaction = 75f;
    [SerializeField] private float waitingDecay = 0.1f;          // per second while waiting for bags
    [SerializeField] private float comfortableAcceleration = 2.5f; // m/s², smoothed ride acceleration
    [SerializeField] private float harshRidePenalty = 2f;        // per second, per m/s² over comfortable
    [SerializeField] private float crashAcceleration = 6f;
    [SerializeField] private float crashPenalty = 12f;
    [SerializeField] private float calmRecovery = 0.05f;         // per second on a smooth ride, nothing wanted
    [SerializeField] private float thirstDecay = 0.4f;           // per second while a drink request waits
    [SerializeField] private float servedBonus = 15f;
    [SerializeField] private float wrongDrinkPenalty = 2f;

    [Header("Drink requests (seconds)")]
    [SerializeField] private Vector2 firstRequestDelay = new Vector2(15f, 30f);
    [SerializeField] private Vector2 nextRequestDelay = new Vector2(40f, 80f);

    private readonly NetworkVariable<int> seatIndex = new NetworkVariable<int>(
        -1, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<float> satisfaction = new NetworkVariable<float>(
        75f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<byte> wantedDrink = new NetworkVariable<byte>(
        0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    private CharacterController controller;
    private HumanoidLimbAnimator limbAnimator;
    private PassengerTicketHolder ticketHolder;
    private BusInterior interior;
    private TextMesh label;

    // Server-side working values; pushed to the NetworkVariables only on meaningful change.
    private float serverSatisfaction;
    private float nextRequestTime;
    private float crashCooldownEnd;

    public bool IsSeated => seatIndex.Value >= 0;
    public float Satisfaction => satisfaction.Value;
    public DrinkType WantedDrink => (DrinkType)wantedDrink.Value;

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

    // Server only - called once the passenger reaches the bus door.
    public bool TryBoard(BusInterior bus)
    {
        if (!IsServer || IsSeated || bus == null)
            return false;

        int seat = bus.ClaimSeat();
        if (seat < 0)
            return false;

        interior = bus;
        nextRequestTime = Time.time + Random.Range(firstRequestDelay.x, firstRequestDelay.y);
        seatIndex.Value = seat;
        return true;
    }

    // Server only. True when the drink was what they wanted (the player's cup is used up);
    // a wrong drink is refused and costs a little satisfaction.
    public bool TryServe(DrinkType drink)
    {
        if (!IsServer || !IsSeated || drink == DrinkType.None || wantedDrink.Value == 0)
            return false;

        if ((DrinkType)wantedDrink.Value != drink)
        {
            serverSatisfaction -= wrongDrinkPenalty;
            PushSatisfaction(force: true);
            return false;
        }

        serverSatisfaction += servedBonus;
        wantedDrink.Value = 0;
        nextRequestTime = Time.time + Random.Range(nextRequestDelay.x, nextRequestDelay.y);
        PushSatisfaction(force: true);
        return true;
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
                wantedDrink.Value = (byte)(Random.value < 0.5f ? DrinkType.Tea : DrinkType.Water);
            else if (wantedDrink.Value != 0)
                serverSatisfaction -= thirstDecay * dt;
        }

        PushSatisfaction(force: false);
    }

    private void PushSatisfaction(bool force)
    {
        serverSatisfaction = Mathf.Clamp(serverSatisfaction, 0f, 100f);
        if (force || Mathf.Abs(serverSatisfaction - satisfaction.Value) >= 0.5f)
            satisfaction.Value = serverSatisfaction;
    }

    private void HandleSeatChanged(int previous, int current) => ApplySeated();

    private void ApplySeated()
    {
        if (!IsSeated)
            return;

        // Off the ground and onto a moving bus: the CharacterController would otherwise
        // shove against the bus hull every frame.
        if (controller != null)
            controller.enabled = false;
        if (limbAnimator != null)
            limbAnimator.SetSeated(true);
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

        float value = satisfaction.Value;
        string color = value >= 70f ? "#6BE36B" : value >= 40f ? "#F2D24B" : "#F25A4B";
        string request = WantedDrink != DrinkType.None ? $"<color=#FFFFFF>{DrinkTypes.DisplayName(WantedDrink)} istiyor!</color>\n" : "";
        label.text = $"{request}<color={color}>%{value:0}</color>";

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
        labelObj.transform.localPosition = new Vector3(0f, 2.35f, 0f);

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
