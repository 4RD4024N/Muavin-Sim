using Unity.Netcode;
using UnityEngine;

// The bus's tachograph, on the EU/AETR driving-time rules Turkey uses too, on a sped-up clock
// (gameHourSeconds real seconds make one tachograph hour):
//   - at most 4.5 h of driving without a break; the break is 45 min, or split into 15 min then
//     30 min (in that order) - either resets the driving time;
//   - at most 9 h of driving a day; a trip's end counts as the daily rest (ServerNewDay).
// Modes, recorded by the server: driving while the bus moves; a break while it stands with no
// one in the driver's seat (the engine is off); otherwise other work, which neither adds
// driving time nor counts as a break. Driving past a limit is logged as unfined minutes; the
// police read them at a checkpoint (TripManager) and write the fine.
// The unit on the dashboard (display, optional) and the driver's HUD show the counters.
[RequireComponent(typeof(Vehicle))]
public class Tachograph : NetworkBehaviour
{
    public enum Mode : byte { Rest, Driving, Other }

    public static Tachograph Instance { get; private set; }

    [SerializeField] private float gameHourSeconds = 80f;
    [SerializeField] private float continuousLimitHours = 4.5f;
    [SerializeField] private float breakMinutes = 45f;
    [SerializeField] private float splitFirstMinutes = 15f;
    [SerializeField] private float splitSecondMinutes = 30f;
    [SerializeField] private float dailyLimitHours = 9f;
    // Over a limit by less than this doesn't get the police out (tachograph minutes).
    [SerializeField] private float violationThresholdMinutes = 5f;
    [SerializeField] private float movingSpeed = 0.3f; // m/s
    // The dashboard unit's screen (a TextMesh), when there is one.
    [SerializeField] private TextMesh display;

    [Header("Fines")]
    [SerializeField] private int continuousFineBase = 400;
    [SerializeField] private int dailyFineBase = 600;
    [SerializeField] private int finePerHalfHour = 100; // per started half hour over

    private readonly NetworkVariable<float> continuousHours = new NetworkVariable<float>(
        0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<float> dailyHours = new NetworkVariable<float>(
        0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<float> breakRunMinutes = new NetworkVariable<float>(
        0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<bool> firstSplitTaken = new NetworkVariable<bool>(
        false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<byte> mode = new NetworkVariable<byte>(
        (byte)Mode.Other, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    private Vehicle vehicle;

    // Server only: precise counters (the replicated ones are refreshed a few times a second),
    // and driving past the limits not yet fined, in tachograph hours.
    private float continuous, daily, breakRun;
    private bool firstSplit;
    private float unfinedContinuous, unfinedDaily;
    private bool warnedContinuous, warnedOver, warnedDaily;
    private float nextSync;

    public float ContinuousHours => continuousHours.Value;
    public float ContinuousLimitHours => continuousLimitHours;
    public float DailyHours => dailyHours.Value;
    public float DailyLimitHours => dailyLimitHours;
    public float BreakRunMinutes => breakRunMinutes.Value;
    // Break still needed: the full 45 min, or the split's 30 after its first 15.
    public float BreakNeededMinutes => firstSplitTaken.Value ? splitSecondMinutes : breakMinutes;
    public Mode CurrentMode => (Mode)mode.Value;
    // Server: driving past a limit that the police haven't fined yet.
    public bool HasViolation => (unfinedContinuous + unfinedDaily) * 60f >= violationThresholdMinutes;

    private void Awake()
    {
        vehicle = GetComponent<Vehicle>();
        Instance = this;
    }

    public override void OnDestroy()
    {
        if (Instance == this)
            Instance = null;
        base.OnDestroy();
    }

    private void FixedUpdate()
    {
        if (!IsServer || !IsSpawned || vehicle == null)
            return;

        float hours = Time.fixedDeltaTime / Mathf.Max(1f, gameHourSeconds);
        bool moving = Mathf.Abs(vehicle.ForwardSpeed) > movingSpeed;
        Mode now = moving ? Mode.Driving : !vehicle.IsOccupied ? Mode.Rest : Mode.Other;

        if (now == Mode.Driving)
        {
            // A break interrupted after its first 15 min still counts as the split's first part.
            if (breakRun >= splitFirstMinutes / 60f && !firstSplit)
                firstSplit = true;
            breakRun = 0f;
            continuous += hours;
            daily += hours;
            if (continuous > continuousLimitHours)
                unfinedContinuous += hours;
            if (daily > dailyLimitHours)
                unfinedDaily += hours;
            Warn();
        }
        else if (now == Mode.Rest)
        {
            breakRun += hours;
            float needed = (firstSplit ? splitSecondMinutes : breakMinutes) / 60f;
            if (continuous > 0f && breakRun >= needed)
            {
                continuous = 0f;
                firstSplit = false;
                warnedContinuous = warnedOver = false;
                ToastClientRpc("Takograf: mola tamamlandı - kesintisiz sürüş süresi sıfırlandı.");
            }
        }
        else if (breakRun > 0f)
        {
            if (breakRun >= splitFirstMinutes / 60f && !firstSplit)
                firstSplit = true;
            breakRun = 0f;
        }

        if (Time.time >= nextSync)
        {
            nextSync = Time.time + 0.25f;
            continuousHours.Value = continuous;
            dailyHours.Value = daily;
            breakRunMinutes.Value = breakRun * 60f;
            firstSplitTaken.Value = firstSplit;
            mode.Value = (byte)now;
        }
    }

    private void Warn()
    {
        if (!warnedContinuous && continuous >= continuousLimitHours - 0.5f)
        {
            warnedContinuous = true;
            ToastClientRpc($"Takograf: 30 dk içinde {breakMinutes:0} dk mola ver (sürücü koltuğundan kalk, otobüs dursun).");
        }
        if (!warnedOver && continuous > continuousLimitHours)
        {
            warnedOver = true;
            ToastClientRpc("Takograf: kesintisiz sürüş süresi aşıldı! Polis kontrolünde ceza yazılır.");
        }
        if (!warnedDaily && daily >= dailyLimitHours - 0.5f)
        {
            warnedDaily = true;
            ToastClientRpc($"Takograf: günlük sürüş süresi {dailyLimitHours:0} saate yaklaştı.");
        }
    }

    // Server: a new day (the trip's end was the daily rest) - everything starts over, including
    // what the police never saw.
    public void ServerNewDay()
    {
        if (!IsServer)
            return;
        continuous = daily = breakRun = 0f;
        firstSplit = false;
        unfinedContinuous = unfinedDaily = 0f;
        warnedContinuous = warnedOver = warnedDaily = false;
    }

    // Server, at a police check: the fine for the driving past the limits not fined yet (0
    // when there's none), and what it was for.
    public int ServerFine(out string reason)
    {
        reason = "";
        int fine = 0;
        if (unfinedContinuous * 60f >= violationThresholdMinutes)
        {
            fine += continuousFineBase + Mathf.CeilToInt(unfinedContinuous * 2f) * finePerHalfHour;
            reason += $"kesintisiz sürüş {Clock(unfinedContinuous)} fazla";
        }
        if (unfinedDaily * 60f >= violationThresholdMinutes)
        {
            fine += dailyFineBase + Mathf.CeilToInt(unfinedDaily * 2f) * finePerHalfHour;
            reason += (reason.Length > 0 ? ", " : "") + $"günlük sürüş {Clock(unfinedDaily)} fazla";
        }
        unfinedContinuous = unfinedDaily = 0f;
        return fine;
    }

    // Tachograph hours as h:mm.
    public static string Clock(float hours)
    {
        int minutes = Mathf.FloorToInt(Mathf.Max(0f, hours) * 60f);
        return $"{minutes / 60}:{minutes % 60:00}";
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void ToastClientRpc(string message) => TripHud.Toast(message);

    private void LateUpdate()
    {
        if (display == null || !IsSpawned)
            return;
        string symbol = CurrentMode switch { Mode.Driving => "SÜR", Mode.Rest => "MOLA", _ => "İŞ" };
        display.text = $"{symbol}  {Clock(ContinuousHours)}/{Clock(continuousLimitHours)}\n"
                       + $"MOLA {BreakRunMinutes:0}/{BreakNeededMinutes:0}  GÜN {Clock(DailyHours)}";
    }
}
