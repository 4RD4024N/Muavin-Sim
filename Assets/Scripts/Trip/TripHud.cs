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
    private Text requestsText;
    private GameObject reportPanel;
    private Text reportText;
    private Text reportButtonLabel;
    // The host's pick of line for the next trip (cycled through the open ones).
    private GameObject lineButton;
    private Text lineButtonLabel;
    private int chosenLine = -1;
    private readonly Queue<string> toasts = new Queue<string>();
    private float toastUntil;
    private float refreshTimer;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Create()
    {
        GameObject root = new GameObject("TripHud");
        DontDestroyOnLoad(root);
        instance = root.AddComponent<TripHud>();
    }

    public static void Toast(string message)
    {
        if (instance == null || string.IsNullOrEmpty(message))
            return;
        instance.toasts.Enqueue(message);
    }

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
        font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

        statusText = CreateText(transform, 28, TextAnchor.UpperCenter, new Vector2(0.5f, 1f), new Vector2(0f, -16f), new Vector2(1200f, 80f));
        toastText = CreateText(transform, 30, TextAnchor.UpperCenter, new Vector2(0.5f, 1f), new Vector2(0f, -100f), new Vector2(1400f, 50f));
        toastText.color = new Color(1f, 0.92f, 0.5f);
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
        reportPanel.GetComponent<Image>().color = new Color(0.08f, 0.09f, 0.12f, 0.94f);

        reportText = CreateText(reportPanel.transform, 24, TextAnchor.UpperLeft, new Vector2(0.5f, 1f), new Vector2(0f, -24f), new Vector2(600f, 700f));

        GameObject buttonObj = new GameObject("Close", typeof(RectTransform), typeof(Image), typeof(Button));
        buttonObj.transform.SetParent(reportPanel.transform, false);
        RectTransform buttonRect = (RectTransform)buttonObj.transform;
        buttonRect.anchorMin = buttonRect.anchorMax = buttonRect.pivot = new Vector2(0.5f, 0f);
        buttonRect.anchoredPosition = new Vector2(0f, 24f);
        buttonRect.sizeDelta = new Vector2(260f, 54f);
        buttonObj.GetComponent<Image>().color = new Color(0.25f, 0.45f, 0.8f);
        buttonObj.GetComponent<Button>().onClick.AddListener(OnReportButton);
        reportButtonLabel = CreateText(buttonObj.transform, 26, TextAnchor.MiddleCenter, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(260f, 54f));
        reportButtonLabel.text = "Sonraki sefer";

        lineButton = new GameObject("Line", typeof(RectTransform), typeof(Image), typeof(Button));
        lineButton.transform.SetParent(reportPanel.transform, false);
        RectTransform lineRect = (RectTransform)lineButton.transform;
        lineRect.anchorMin = lineRect.anchorMax = lineRect.pivot = new Vector2(0.5f, 0f);
        lineRect.anchoredPosition = new Vector2(0f, 88f);
        lineRect.sizeDelta = new Vector2(520f, 46f);
        lineButton.GetComponent<Image>().color = new Color(0.2f, 0.3f, 0.4f);
        lineButton.GetComponent<Button>().onClick.AddListener(OnLineButton);
        lineButtonLabel = CreateText(lineButton.transform, 22, TextAnchor.MiddleCenter, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(520f, 46f));

        reportPanel.SetActive(false);
    }

    private void OpenReport(TripReport r)
    {
        // Into the career on every peer (the crew shares the takings).
        int levelsGained = CareerProgress.AddTrip(r);

        TripManager trip = TripManager.Instance;
        string route = trip != null ? $"{trip.OriginName} → {trip.DestinationName}" : "";
        string Money(int amount) => amount >= 0 ? $"<color=#7CE07C>+{amount} TL</color>" : $"<color=#F07070>{amount} TL</color>";
        int level = CareerProgress.Level;
        string career =
            $"\n<b>Kariyer</b>: +{r.xp} XP - Seviye {level} ({CareerProgress.Xp}/{CareerProgress.XpForLevel(level + 1)} XP)\n" +
            $"Kasa: {CareerProgress.Money} TL   Sefer: {CareerProgress.TripsCompleted}\n" +
            (levelsGained > 0 ? $"<color=#F2D24B><b>Seviye atladın! +{levelsGained} yetenek puanı (T)</b></color>\n" : "");

        reportText.text =
            $"<size=34><b>Sefer {r.tripNumber} Raporu</b></size>\n<size=20>{route}</size>\n\n" +
            $"Tahsil edilen biletler: {Money(r.fares)}\n" +
            (r.uncheckedTickets > 0 ? $"Kontrol edilmeyen bilet: {r.uncheckedTickets} ({Money(-r.lostFares)} kayıp)\n" : "") +
            $"Bahşiş (memnun yolcular): {Money(r.tips)}\n" +
            (r.lateMinutes > 0 ? $"Gecikme ({r.lateMinutes} dk): {Money(-r.latePenalty)}\n" : "Zamanında kalkış\n") +
            (r.leftBehind > 0 ? $"Yolda bırakılan yolcu ({r.leftBehind}): {Money(-r.leftBehindPenalty)}\n" : "") +
            (r.missedStops > 0 ? $"Kaçırılan durak ({r.missedStops}): {Money(-r.missedStopPenalty)}\n" : "") +
            (r.speedingTickets > 0 ? $"Polis cezası ({r.speedingTickets} hız ihlali" + (r.policeEvasions > 0 ? $", {r.policeEvasions} kez durmadın" : "") + $"): {Money(-r.speedingFines)}\n" : "") +
            (r.supplyCosts > 0 ? $"İkram alımı (market): {Money(-r.supplyCosts)}\n" : "") +
            (r.tireCosts > 0 ? $"Lastik tamiri: {Money(-r.tireCosts)}\n" : "") +
            (r.repairCosts > 0 ? $"Motor tamiri / bakımı: {Money(-r.repairCosts)}\n" : "") +
            (r.tachoViolations > 0 ? $"Takograf cezası ({r.tachoViolations} kontrol): {Money(-r.tachoFines)}\n" : "") +
            (r.lateArrivalMinutes > 0 ? $"Geç varış ({r.lateArrivalMinutes} dk): {Money(-r.lateArrivalPenalty)}\n" : $"Zamanında varış: {Money(r.arrivalBonus)}\n") +
            $"Teslim edilen bagaj: {r.bagsDelivered}" + (r.bagBonus > 0 ? $" ({Money(r.bagBonus)})" : "") + "\n" +
            (r.undeliveredBags > 0 ? $"Teslim edilmeyen bagaj ({r.undeliveredBags}): {Money(-r.undeliveredPenalty)}\n" : "") +
            $"\nOrtalama memnuniyet: %{r.averageSatisfaction:0}\n" +
            $"\n<size=32><b>Toplam: {Money(r.total)}</b></size>\n" + career;

        // The host starts the next trip; the others just close the report and wait for it.
        bool host = NetworkManager.Singleton != null && NetworkManager.Singleton.IsServer;
        reportButtonLabel.text = host ? "Sonraki sefer" : "Kapat";
        lineButton.SetActive(host && trip != null);
        if (trip != null)
        {
            if (chosenLine < 0 || chosenLine >= trip.Lines.Length || !TripManager.LineUnlocked(trip.Lines[chosenLine]))
                chosenLine = HighestOpenLine(trip);
            UpdateLineButton(trip);
            reportText.text += LinesSummary(trip);
        }
        reportPanel.SetActive(true);
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
        LocalPlayer()?.SetUiFocusLocked(true);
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

    private static PlayerController LocalPlayer()
    {
        NetworkManager networkManager = NetworkManager.Singleton;
        if (networkManager == null || networkManager.LocalClient == null || networkManager.LocalClient.PlayerObject == null)
            return null;
        return networkManager.LocalClient.PlayerObject.GetComponent<PlayerController>();
    }

    private void Update()
    {
        if (Time.time >= toastUntil)
        {
            toastText.text = toasts.Count > 0 ? toasts.Dequeue() : "";
            toastUntil = Time.time + (string.IsNullOrEmpty(toastText.text) ? 0.1f : 4.5f);
        }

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
            return;
        }

        statusText.text = StatusLine(trip) + ArrivalLine(trip) + PoliceLine(trip) + TireLine() + EngineLine() + "\n" + CountsLine(trip);
        requestsText.text = RequestsList();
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
