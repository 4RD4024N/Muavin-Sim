using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;

// Trip overlay, built at startup like SatisfactionHud:
//   top center  - where the trip is (departure countdown / distance to the next stop /
//                 break time left) and the head count and ticket checks
//   under it    - short announcements (TripHud.Toast)
//   top right   - open passenger requests, the most urgent first, with time left
//   center      - the end-of-trip report (added to the career on every peer), with the
//                 button that starts the next trip
public class TripHud : MonoBehaviour
{
    private static TripHud instance;

    private Font font;
    private Text statusText;
    private Text toastText;
    private GameObject toastPanel;
    private Image toastIcon;
    private Image toastBack;
    private Image statusBack;
    private Text requestsText;
    private GameObject reportPanel;
    private Text reportText;
    private Text reportButtonLabel;
    // The host's pick of line for the next trip (cycled through the open ones).
    private GameObject lineButton;
    private Text lineButtonLabel;
    private int chosenLine = -1;
    private readonly Queue<(string text, WorldIcons.Kind kind)> toasts = new Queue<(string, WorldIcons.Kind)>();
    private CanvasGroup toastFade;
    private RectTransform toastRect;
    private float toastShownAt;
    private float refreshTimer;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Create()
    {
        GameObject root = new GameObject("TripHud");
        DontDestroyOnLoad(root);
        instance = root.AddComponent<TripHud>();
    }

    // A notice under the status line: an icon and a colour for what kind it is - told, or read
    // off the words (fines and misses red, breakdowns and warnings amber, things done green).
    public static void Toast(string message) => Toast(message, Classify(message));

    public static void Toast(string message, WorldIcons.Kind kind)
    {
        if (instance == null || string.IsNullOrEmpty(message))
            return;
        instance.toasts.Enqueue((message, kind));
    }

    private static readonly string[] PenaltyWords = { "ceza", "kaçırıldı", "geride kaldı", "rahatsız", "gecikti", "gecikmeli", "yarıda kaldı" };
    private static readonly string[] WarningWords = { "patladı", "bozuldu", "durdu", "arıza", "azaldı", "bitti", "bitir", "dikkat", "polis", "radar", "kapalı", "dur.", "yapılamadı" };
    private static readonly string[] SuccessWords = { "alındı", "yapıldı", "değişti", "geldi", "dolduruldu", "doldu", "teslim", "onarıldı", "yenilendi", "tamam", "kazandın", "seviye" };

    private static WorldIcons.Kind Classify(string message)
    {
        string lower = message.ToLowerInvariant();
        foreach (string word in PenaltyWords)
            if (lower.Contains(word)) return WorldIcons.Kind.Penalty;
        foreach (string word in WarningWords)
            if (lower.Contains(word)) return WorldIcons.Kind.Warning;
        foreach (string word in SuccessWords)
            if (lower.Contains(word)) return WorldIcons.Kind.Success;
        return WorldIcons.Kind.Info;
    }

    public static bool ReportOpen => instance != null && instance.reportPanel != null && instance.reportPanel.activeSelf;

    public static void ShowReport(TripReport report)
    {
        if (instance != null)
            instance.OpenReport(report);
    }

    private void Awake()
    {
        Canvas canvas = gameObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 60;
        CanvasScaler scaler = gameObject.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        gameObject.AddComponent<GraphicRaycaster>();
        font = UiTheme.Font;

        // The status line on a soft dark plate.
        GameObject statusPlate = new GameObject("StatusPlate", typeof(RectTransform), typeof(Image));
        statusPlate.transform.SetParent(transform, false);
        RectTransform plateRect = (RectTransform)statusPlate.transform;
        plateRect.anchorMin = plateRect.anchorMax = plateRect.pivot = new Vector2(0.5f, 1f);
        plateRect.anchoredPosition = new Vector2(0f, -10f);
        plateRect.sizeDelta = new Vector2(1240f, 84f);
        statusBack = UiTheme.ApplyPanelStyle(statusPlate.GetComponent<Image>(), UiTheme.Panel);
        statusBack.raycastTarget = false;
        statusText = CreateText(transform, 28, TextAnchor.UpperCenter, new Vector2(0.5f, 1f), new Vector2(0f, -16f), new Vector2(1200f, 80f));

        // Notices: a pill with the kind's icon, sized to the text.
        toastPanel = new GameObject("Toast", typeof(RectTransform), typeof(Image));
        toastPanel.transform.SetParent(transform, false);
        toastRect = (RectTransform)toastPanel.transform;
        toastFade = toastPanel.AddComponent<CanvasGroup>();
        toastFade.blocksRaycasts = toastFade.interactable = false;
        toastRect.anchorMin = toastRect.anchorMax = toastRect.pivot = new Vector2(0.5f, 1f);
        toastRect.anchoredPosition = new Vector2(0f, -104f);
        toastBack = UiTheme.ApplyPanelStyle(toastPanel.GetComponent<Image>(), UiTheme.Panel);
        toastBack.raycastTarget = false;
        HorizontalLayoutGroup row = toastPanel.AddComponent<HorizontalLayoutGroup>();
        row.padding = new RectOffset(14, 22, 10, 10);
        row.spacing = 12f;
        row.childAlignment = TextAnchor.MiddleCenter;
        row.childControlWidth = row.childControlHeight = true;
        row.childForceExpandWidth = row.childForceExpandHeight = false;
        ContentSizeFitter fit = toastPanel.AddComponent<ContentSizeFitter>();
        fit.horizontalFit = fit.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        GameObject iconObj = new GameObject("Icon", typeof(RectTransform), typeof(Image));
        iconObj.transform.SetParent(toastPanel.transform, false);
        LayoutElement iconSize = iconObj.AddComponent<LayoutElement>();
        iconSize.preferredWidth = iconSize.preferredHeight = 36f;
        toastIcon = iconObj.GetComponent<Image>();
        toastIcon.raycastTarget = false;
        toastText = CreateText(toastPanel.transform, 26, TextAnchor.MiddleLeft, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(1300f, 40f));
        toastText.horizontalOverflow = HorizontalWrapMode.Wrap;
        LayoutElement textSize = toastText.gameObject.AddComponent<LayoutElement>();
        textSize.preferredWidth = -1f;
        toastPanel.SetActive(false);
        requestsText = CreateText(transform, 22, TextAnchor.UpperRight, new Vector2(1f, 1f), new Vector2(-24f, -24f), new Vector2(460f, 400f));

        BuildReportPanel();
    }

    private Text CreateText(Transform parent, int size, TextAnchor alignment, Vector2 anchor, Vector2 position, Vector2 box)
    {
        GameObject obj = new GameObject("Text", typeof(RectTransform));
        obj.transform.SetParent(parent, false);
        RectTransform rect = (RectTransform)obj.transform;
        rect.anchorMin = rect.anchorMax = rect.pivot = anchor;
        rect.anchoredPosition = position;
        rect.sizeDelta = box;
        Text text = obj.AddComponent<Text>();
        text.font = font;
        text.fontSize = size;
        text.alignment = alignment;
        text.supportRichText = true;
        text.raycastTarget = false;
        text.color = Color.white;
        obj.AddComponent<Outline>().effectColor = new Color(0f, 0f, 0f, 0.85f);
        return text;
    }

    private void BuildReportPanel()
    {
        reportPanel = new GameObject("TripReport", typeof(RectTransform), typeof(Image));
        reportPanel.transform.SetParent(transform, false);
        RectTransform rect = (RectTransform)reportPanel.transform;
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
        rect.sizeDelta = new Vector2(660f, 940f);
        UiTheme.ApplyPanelStyle(reportPanel.GetComponent<Image>(), new Color(0.08f, 0.09f, 0.12f, 0.95f));

        reportText = CreateText(reportPanel.transform, 24, TextAnchor.UpperLeft, new Vector2(0.5f, 1f), new Vector2(0f, -24f), new Vector2(600f, 700f));

        GameObject buttonObj = new GameObject("Close", typeof(RectTransform), typeof(Image), typeof(Button));
        buttonObj.transform.SetParent(reportPanel.transform, false);
        RectTransform buttonRect = (RectTransform)buttonObj.transform;
        buttonRect.anchorMin = buttonRect.anchorMax = buttonRect.pivot = new Vector2(0.5f, 0f);
        buttonRect.anchoredPosition = new Vector2(0f, 24f);
        buttonRect.sizeDelta = new Vector2(260f, 54f);
        UiTheme.ApplyButtonStyle(buttonObj.GetComponent<Button>(), buttonObj.GetComponent<Image>());
        buttonObj.GetComponent<Button>().onClick.AddListener(OnReportButton);
        reportButtonLabel = CreateText(buttonObj.transform, 26, TextAnchor.MiddleCenter, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(260f, 54f));
        reportButtonLabel.text = "Sonraki sefer";

        lineButton = new GameObject("Line", typeof(RectTransform), typeof(Image), typeof(Button));
        lineButton.transform.SetParent(reportPanel.transform, false);
        RectTransform lineRect = (RectTransform)lineButton.transform;
        lineRect.anchorMin = lineRect.anchorMax = lineRect.pivot = new Vector2(0.5f, 0f);
        lineRect.anchoredPosition = new Vector2(0f, 88f);
        lineRect.sizeDelta = new Vector2(520f, 46f);
        UiTheme.ApplyButtonStyle(lineButton.GetComponent<Button>(), lineButton.GetComponent<Image>()).GetComponent<Image>().color = UiTheme.SurfaceRaised;
        lineButton.GetComponent<Button>().onClick.AddListener(OnLineButton);
        lineButtonLabel = CreateText(lineButton.transform, 22, TextAnchor.MiddleCenter, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(520f, 46f));

        // The garage (GarageMenu): buy a better bus, or change the one in service, between trips.
        GameObject garage = new GameObject("Garage", typeof(RectTransform), typeof(Image), typeof(Button));
        garage.transform.SetParent(reportPanel.transform, false);
        RectTransform garageRect = (RectTransform)garage.transform;
        garageRect.anchorMin = garageRect.anchorMax = garageRect.pivot = new Vector2(1f, 0f);
        garageRect.anchoredPosition = new Vector2(-24f, 24f);
        garageRect.sizeDelta = new Vector2(150f, 54f);
        UiTheme.ApplyButtonStyle(garage.GetComponent<Button>(), garage.GetComponent<Image>()).GetComponent<Image>().color = UiTheme.SurfaceRaised;
        garage.GetComponent<Button>().onClick.AddListener(GarageMenu.Open);
        CreateText(garage.transform, 24, TextAnchor.MiddleCenter, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(150f, 54f)).text = "Garaj";

        reportPanel.SetActive(false);
    }

    private void OpenReport(TripReport r)
    {
        // Into the career on every peer (the crew shares the takings).
        int levelsGained = CareerProgress.AddTrip(r);
        GameAudio.TripEnd();
        if (levelsGained > 0)
            Invoke(nameof(PlayLevelUp), 1.4f);

        TripManager trip = TripManager.Instance;
        Vehicle serviceBus = FindAnyObjectByType<Vehicle>();
        string route = trip != null ? $"{trip.OriginName} → {trip.DestinationName}" : "";
        if (serviceBus != null)
            route += $"  ·  {serviceBus.Spec.name}";
        string Money(int amount) => amount >= 0 ? $"<color=#7CE07C>+{amount} TL</color>" : $"<color=#F07070>{amount} TL</color>";
        int level = CareerProgress.Level;
        string career =
            $"\n<b>Kariyer</b>: +{r.xp} XP - Seviye {level} ({CareerProgress.Xp}/{CareerProgress.XpForLevel(level + 1)} XP)\n" +
            $"Kasa: {CareerProgress.Money} TL   Sefer: {CareerProgress.TripsCompleted}\n" +
            (levelsGained > 0 ? $"<color=#F2D24B><b>Seviye atladın! +{levelsGained} yetenek puanı (T)</b></color>\n" : "");

        string header = $"<size=34><b>Sefer {r.tripNumber} Raporu</b></size>\n<size=20>{route}</size>\n\n";
        string body =
            $"Tahsil edilen biletler: {Money(r.fares)}\n" +
            (r.uncheckedTickets > 0 ? $"Kontrol edilmeyen bilet: {r.uncheckedTickets} ({Money(-r.lostFares)} kayıp)\n" : "") +
            $"Bahşiş (memnun yolcular, ikram): {Money(r.tips)}\n" +
            (r.lateMinutes > 0 ? $"Gecikme ({r.lateMinutes} dk): {Money(-r.latePenalty)}\n" : "Zamanında kalkış\n") +
            (r.leftBehind > 0 ? $"Yolda bırakılan yolcu ({r.leftBehind}): {Money(-r.leftBehindPenalty)}\n" : "") +
            (r.missedStops > 0 ? $"Kaçırılan durak ({r.missedStops}): {Money(-r.missedStopPenalty)}\n" : "") +
            (r.speedingTickets > 0 ? $"Polis cezası ({r.speedingTickets} hız ihlali" + (r.policeEvasions > 0 ? $", {r.policeEvasions} kez durmadın" : "") + $"): {Money(-r.speedingFines)}\n" : "") +
            (r.supplyCosts > 0 ? $"İkram alımı (market): {Money(-r.supplyCosts)}\n" : "") +
            (r.tireCosts > 0 ? $"Lastik tamiri: {Money(-r.tireCosts)}\n" : "") +
            (r.repairCosts > 0 ? $"Motor tamiri / bakımı: {Money(-r.repairCosts)}\n" : "") +
            (r.fuelCosts > 0 ? $"Yakıt: {Money(-r.fuelCosts)}\n" : "") +
            (r.unsignalled > 0 ? $"Sinyalsiz durak manevrası: {r.unsignalled}\n" : "") +
            (r.tachoViolations > 0 ? $"Takograf cezası ({r.tachoViolations} kontrol): {Money(-r.tachoFines)}\n" : "") +
            (r.lateArrivalMinutes > 0 ? $"Geç varış ({r.lateArrivalMinutes} dk): {Money(-r.lateArrivalPenalty)}\n" : $"Zamanında varış: {Money(r.arrivalBonus)}\n") +
            $"Teslim edilen bagaj: {r.bagsDelivered}" + (r.bagBonus > 0 ? $" ({Money(r.bagBonus)})" : "") + "\n" +
            (r.undeliveredBags > 0 ? $"Teslim edilmeyen bagaj ({r.undeliveredBags}): {Money(-r.undeliveredPenalty)}\n" : "") +
            $"\nOrtalama memnuniyet: %{r.averageSatisfaction:0}\n";
        string after = career;

        // The host starts the next trip; the others just close the report and wait for it.
        bool host = NetworkManager.Singleton != null && NetworkManager.Singleton.IsServer;
        reportButtonLabel.text = host ? "Sonraki sefer" : "Kapat";
        lineButton.SetActive(host && trip != null);
        if (trip != null)
        {
            if (chosenLine < 0 || chosenLine >= trip.Lines.Length || !TripManager.LineUnlocked(trip.Lines[chosenLine]))
                chosenLine = HighestOpenLine(trip);
            UpdateLineButton(trip);
            after += LinesSummary(trip);
        }
        reportPanel.SetActive(true);
        if (reveal != null)
            StopCoroutine(reveal);
        reveal = StartCoroutine(RevealReport(header, body.TrimEnd('\n').Split('\n'), r.total, after));
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
        LocalPlayer()?.SetUiFocusLocked(true);
    }

    private Coroutine reveal;

    // The report written out line by line, then the total counted up (ticking) and the career.
    private System.Collections.IEnumerator RevealReport(string header, string[] lines, int total, string after)
    {
        var shown = new System.Text.StringBuilder(header);
        string Total(int value) => value >= 0 ? $"<color=#7CE07C>+{value} TL</color>" : $"<color=#F07070>{value} TL</color>";
        reportText.text = header;
        foreach (string line in lines)
        {
            yield return new WaitForSecondsRealtime(0.09f);
            shown.Append(line).Append('\n');
            reportText.text = shown.ToString();
            if (line.Length > 0)
                GameAudio.Tick();
        }
        string before = shown.ToString() + "\n<size=32><b>Toplam: ";
        float t = 0f;
        float lastTick = 0f;
        while (t < 1.2f)
        {
            yield return null;
            t += Time.unscaledDeltaTime;
            float k = 1f - Mathf.Pow(1f - Mathf.Clamp01(t / 1.2f), 3f); // fast, then settling
            reportText.text = before + Total(Mathf.RoundToInt(total * k)) + "</b></size>\n";
            if (t - lastTick > 0.06f && k < 0.98f)
            {
                lastTick = t;
                GameAudio.Tick();
            }
        }
        reportText.text = before + Total(total) + "</b></size>\n" + after;
        if (total > 0)
            GameAudio.Coin();
        reveal = null;
    }

    private void OnReportButton()
    {
        CloseReport();
        if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsServer)
            TripManager.Instance?.RequestNextTrip(chosenLine);
    }

    private void OnLineButton()
    {
        TripManager trip = TripManager.Instance;
        if (trip == null)
            return;
        // The next open line, round again.
        for (int step = 1; step <= trip.Lines.Length; step++)
        {
            int candidate = (chosenLine + step) % trip.Lines.Length;
            if (TripManager.LineUnlocked(trip.Lines[candidate]))
            {
                chosenLine = candidate;
                break;
            }
        }
        UpdateLineButton(trip);
    }

    private static int HighestOpenLine(TripManager trip)
    {
        int best = 0;
        for (int i = 0; i < trip.Lines.Length; i++)
        {
            if (TripManager.LineUnlocked(trip.Lines[i]))
                best = i;
        }
        return best;
    }

    private void UpdateLineButton(TripManager trip)
    {
        TripManager.Line line = trip.Lines[chosenLine];
        lineButtonLabel.text = $"Hat: {trip.OriginName.Replace(" Otogarı", "")} → {line.destination} ({line.length / 1000f:0} km)  ▸ değiştir";
    }

    // Every line: open ones with their length and fare, the rest with the level they open at.
    private static string LinesSummary(TripManager trip)
    {
        string text = "\n<b>Hatlar</b>\n";
        foreach (TripManager.Line line in trip.Lines)
        {
            text += TripManager.LineUnlocked(line)
                ? $"<color=#7CE07C>{line.destination}</color> - {line.length / 1000f:0} km, bilet {line.fare} TL" + (line.restStopAt > 0f ? ", molalı" : "") + "\n"
                : $"<color=#888888>{line.destination} - {line.length / 1000f:0} km (Seviye {line.unlockLevel})</color>\n";
        }
        return text;
    }

    private void CloseReport()
    {
        reportPanel.SetActive(false);
        Cursor.lockState = CursorLockMode.Locked;
        Cursor.visible = false;
        LocalPlayer()?.SetUiFocusLocked(false);
    }

    private void PlayLevelUp() => GameAudio.LevelUp();

    private static PlayerController LocalPlayer()
    {
        NetworkManager networkManager = NetworkManager.Singleton;
        if (networkManager == null || networkManager.LocalClient == null || networkManager.LocalClient.PlayerObject == null)
            return null;
        return networkManager.LocalClient.PlayerObject.GetComponent<PlayerController>();
    }

    private void Update()
    {
        UpdateToast();

        refreshTimer -= Time.unscaledDeltaTime;
        if (refreshTimer > 0f)
            return;
        refreshTimer = 0.2f;

        TripManager trip = TripManager.Instance;
        NetworkManager networkManager = NetworkManager.Singleton;
        if (trip == null || !trip.IsSpawned || networkManager == null || !networkManager.IsListening)
        {
            statusText.text = "";
            requestsText.text = "";
            statusBack.enabled = false;
            return;
        }
        statusBack.enabled = true;

        statusText.text = StatusLine(trip) + ArrivalLine(trip) + PoliceLine(trip) + TireLine() + EngineLine() + "\n" + CountsLine(trip);
        requestsText.text = RequestsList();
    }

    // A notice drops in and fades up (with its kind's chime), stays 4.5 s - less when more
    // are waiting - and fades out before the next.
    private const float ToastIn = 0.22f, ToastOut = 0.3f;

    private void UpdateToast()
    {
        float now = Time.unscaledTime;
        if (toastPanel.activeSelf)
        {
            float age = now - toastShownAt;
            float hold = toasts.Count > 0 ? 2.6f : 4.5f;
            if (age >= hold + ToastOut)
                toastPanel.SetActive(false);
            else
            {
                float enter = Mathf.SmoothStep(0f, 1f, age / ToastIn);
                float leave = 1f - Mathf.Clamp01((age - hold) / ToastOut);
                toastFade.alpha = enter * leave;
                toastRect.anchoredPosition = new Vector2(0f, -104f + (1f - enter) * 22f + (1f - leave) * 10f);
                float pop = 1f + Mathf.Sin(Mathf.Clamp01(age / (ToastIn * 1.6f)) * Mathf.PI) * 0.04f;
                toastRect.localScale = new Vector3(pop, pop, 1f);
                return;
            }
        }
        if (toasts.Count == 0)
            return;
        var (text, kind) = toasts.Dequeue();
        toastText.text = text;
        toastText.color = UiTheme.TextPrimary;
        toastIcon.sprite = WorldIcons.Get(kind);
        Color edge = WorldIcons.ColorOf(kind);
        toastBack.color = new Color(edge.r * 0.25f, edge.g * 0.25f, edge.b * 0.25f, 0.88f);
        // Long notices wrap at 1100 px.
        toastText.GetComponent<LayoutElement>().preferredWidth = Mathf.Min(1100f, toastText.preferredWidth);
        toastFade.alpha = 0f;
        toastPanel.SetActive(true);
        toastShownAt = now;
        GameAudio.Notify(kind);
    }

    private static string Clock(float seconds)
    {
        int total = Mathf.CeilToInt(Mathf.Abs(seconds));
        return $"{total / 60}:{total % 60:00}";
    }

    private static string Distance(float meters) => meters >= 1000f ? $"{meters / 1000f:0.0} km" : $"{meters:0} m";

    private static string StatusLine(TripManager trip)
    {
        switch (trip.CurrentPhase)
        {
            case TripManager.Phase.Boarding:
                float left = trip.SecondsLeft;
                string where = $"<b>{trip.OriginName}</b> → {trip.DestinationName}";
                return left >= 0f
                    ? $"{where} - kalkışa <b>{Clock(left)}</b>"
                    : $"{where} - <color=#F07070>kalkış {Clock(left)} gecikti!</color>";
            case TripManager.Phase.ToRestStop:
                return $"Mola tesisine {Approach(trip)}";
            case TripManager.Phase.RestStop:
                float rest = trip.SecondsLeft;
                return rest >= 0f ? $"<b>Mola</b> - kalkışa {Clock(rest)}" : "<b>Mola bitti</b> - yoklama yapıp yola çık";
            case TripManager.Phase.ToDestination:
                return $"{trip.DestinationName}: {Approach(trip)}";
            case TripManager.Phase.Arrived:
                return $"<b>Bagaj teslimi</b> - bölmeden çıkar (R), sahibine ver (E) - {Clock(Mathf.Max(0f, trip.SecondsLeft))}";
            default:
                bool host = NetworkManager.Singleton != null && NetworkManager.Singleton.IsServer;
                return host ? "<b>Sefer tamamlandı</b> - raporda \"Sonraki sefer\"" : "<b>Sefer tamamlandı</b> - sonraki sefer bekleniyor";
        }
    }

    // Distance to the stop - close in, how far the front door is from its mark.
    private static string Approach(TripManager trip)
    {
        float along = trip.DistanceToStop;
        if (trip.CurrentStop == TripManager.StopKind.None || Mathf.Abs(along) > 40f)
            return $"<b>{Distance(Mathf.Abs(along))}</b>";
        if (Mathf.Abs(along) <= 2f)
            return "<color=#7CE07C><b>ön kapı hizada</b></color> - dur, kapıyı aç (F)";
        return along > 0f
            ? $"ön kapı işarete <b>{along:0.0} m</b> - ilerle"
            : $"<color=#F2D24B>ön kapı işareti <b>{-along:0.0} m</b> geçti - geri gel</color>";
    }

    // Time left until the timetable's arrival (once on the road).
    private static string ArrivalLine(TripManager trip)
    {
        if (!trip.HasArrivalTime)
            return "";
        float left = trip.ArrivalSecondsLeft;
        return left >= 0f
            ? $"   <size=24>Varışa: <b>{Clock(left)}</b></size>"
            : $"   <size=24><color=#F07070>Varış {Clock(left)} gecikti</color></size>";
    }

    // A breakdown: what to do about it, or how long the work still takes.
    private static string EngineLine()
    {
        BusEngine engine = FindAnyObjectByType<BusEngine>();
        if (engine == null || !engine.IsSpawned)
            return "";
        if (engine.Working)
            return $"   <size=24><color=#F2D24B>Motorda çalışılıyor: {engine.WorkSecondsLeft:0} sn</color></size>";
        return engine.CurrentFault switch
        {
            BusEngine.Fault.Stalled => "   <size=24><color=#F25A4B><b>MOTOR DURDU</b> - arkadaki motor kapağını aç (E), motora E</color></size>",
            BusEngine.Fault.LowPower => "   <size=24><color=#F2D24B><b>MOTOR ARIZASI</b> - güç düşük, durup tamir et</color></size>",
            _ => "",
        };
    }

    // A burst tire: the call to make, or how long the roadside service still takes.
    private static string TireLine()
    {
        TireSystem tires = FindAnyObjectByType<TireSystem>();
        if (tires == null || !tires.IsSpawned)
            return "";
        return tires.CurrentService switch
        {
            TireSystem.Service.Coming => $"   <size=24><color=#F2D24B>Lastikçi yolda: {Clock(tires.ServiceSecondsLeft)}</color></size>",
            TireSystem.Service.Working => $"   <size=24><color=#F2D24B>Lastik değiştiriliyor: {tires.ServiceSecondsLeft:0} sn</color></size>",
            _ => tires.AnyFlat ? "   <size=24><color=#F25A4B><b>LASTİK PATLAK</b> - L: lastikçi çağır</color></size>" : "",
        };
    }

    // A police checkpoint ahead: how far, then whether the bus is where it should stop.
    private static string PoliceLine(TripManager trip)
    {
        if (!trip.PoliceAhead)
            return "";
        float along = trip.PoliceDistance;
        string where = Mathf.Abs(along) <= 8f ? "<b>polisin yanında dur</b>" : along > 0f ? $"<b>{Distance(along)}</b> - sağa yanaş" : "geçtin!";
        return $"   <size=24><color=#7FB2FF>Polis çevirmesi: {where}</color></size>";
    }

    // Head count (who's in their seat) and ticket checks.
    private static string CountsLine(TripManager trip)
    {
        int seated = 0, checkedTickets = 0, onTrip = 0, bags = 0, bagsDone = 0;
        foreach (Passenger passenger in Passenger.All)
        {
            if (passenger == null || !passenger.IsSpawned || !passenger.InTrip)
                continue;
            onTrip++;
            PassengerTicketHolder holder = passenger.GetComponent<PassengerTicketHolder>();
            if (holder != null)
            {
                PassengerTicket ticket = holder.Ticket;
                for (int i = 0; i < ticket.bagCount; i++)
                {
                    bags++;
                    if (ticket.GetDelivered(i))
                        bagsDone++;
                }
            }
            if (!passenger.IsSeated)
                continue;
            seated++;
            if (passenger.TicketChecked)
                checkedTickets++;
        }
        int expected = Mathf.Max(0, onTrip - trip.LeftBehind);
        string heads = seated >= expected ? $"<color=#7CE07C>{seated}/{expected}</color>" : $"<color=#F2D24B>{seated}/{expected}</color>";
        string line;
        if (trip.CurrentPhase == TripManager.Phase.Boarding)
            line = $"Bagaj bölmede: {bagsDone}/{bags}   Otobüste: {heads}   Bilet kontrolü: {checkedTickets}/{seated}";
        else if (trip.CurrentPhase >= TripManager.Phase.Arrived)
            line = $"Teslim edilen bagaj: {bagsDone}/{bags}";
        else
            line = $"Otobüste: {heads}   Bilet kontrolü: {checkedTickets}/{seated}";
        if (trip.LeftBehind > 0)
            line += $"   <color=#F07070>Yolda kalan: {trip.LeftBehind}</color>";
        return $"<size=22>{line}</size>";
    }

    private static string RequestsList()
    {
        var open = new List<Passenger>();
        foreach (Passenger passenger in Passenger.All)
        {
            if (passenger != null && passenger.IsSpawned && passenger.InTrip && passenger.IsSeated && passenger.WantedDrink != DrinkType.None)
                open.Add(passenger);
        }
        if (open.Count == 0)
            return "";

        open.Sort((a, b) => a.RequestSecondsLeft.CompareTo(b.RequestSecondsLeft));
        var lines = new System.Text.StringBuilder("<b>İstekler</b>\n");
        foreach (Passenger passenger in open)
        {
            float left = passenger.RequestSecondsLeft;
            string color = left < 15f ? "#F07070" : left < 30f ? "#F2D24B" : "#FFFFFF";
            lines.AppendLine($"<color={color}>No {passenger.SeatIndex + 1} - {DrinkTypes.DisplayName(passenger.WantedDrink)} - {left:0} sn</color>");
        }
        return lines.ToString();
    }
}
