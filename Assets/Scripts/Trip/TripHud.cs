using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;

// Trip overlay, built at startup like SatisfactionHud:
//   top center  - where the trip is (departure countdown / distance to the next stop /
//                 break time left) and the head count and ticket checks
//   under it    - short announcements (TripHud.Toast)
//   top right   - open passenger requests, the most urgent first, with time left
//   center      - the end-of-trip report
public class TripHud : MonoBehaviour
{
    private static TripHud instance;

    private Font font;
    private Text statusText;
    private Text toastText;
    private Text requestsText;
    private GameObject reportPanel;
    private Text reportText;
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
        rect.sizeDelta = new Vector2(620f, 560f);
        reportPanel.GetComponent<Image>().color = new Color(0.08f, 0.09f, 0.12f, 0.94f);

        reportText = CreateText(reportPanel.transform, 26, TextAnchor.UpperLeft, new Vector2(0.5f, 1f), new Vector2(0f, -24f), new Vector2(560f, 460f));

        GameObject buttonObj = new GameObject("Close", typeof(RectTransform), typeof(Image), typeof(Button));
        buttonObj.transform.SetParent(reportPanel.transform, false);
        RectTransform buttonRect = (RectTransform)buttonObj.transform;
        buttonRect.anchorMin = buttonRect.anchorMax = buttonRect.pivot = new Vector2(0.5f, 0f);
        buttonRect.anchoredPosition = new Vector2(0f, 24f);
        buttonRect.sizeDelta = new Vector2(200f, 50f);
        buttonObj.GetComponent<Image>().color = new Color(0.25f, 0.45f, 0.8f);
        buttonObj.GetComponent<Button>().onClick.AddListener(CloseReport);
        Text label = CreateText(buttonObj.transform, 26, TextAnchor.MiddleCenter, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(200f, 50f));
        label.text = "Kapat";

        reportPanel.SetActive(false);
    }

    private void OpenReport(TripReport r)
    {
        string Money(int amount) => amount >= 0 ? $"<color=#7CE07C>+{amount} TL</color>" : $"<color=#F07070>{amount} TL</color>";
        reportText.text =
            "<size=34><b>Sefer Raporu</b></size>\n\n" +
            $"Tahsil edilen biletler: {Money(r.fares)}\n" +
            (r.uncheckedTickets > 0 ? $"Kontrol edilmeyen bilet: {r.uncheckedTickets} ({Money(-r.lostFares)} kayıp)\n" : "") +
            $"Bahşiş (memnun yolcular): {Money(r.tips)}\n" +
            (r.lateMinutes > 0 ? $"Gecikme ({r.lateMinutes} dk): {Money(-r.latePenalty)}\n" : "Zamanında kalkış\n") +
            (r.leftBehind > 0 ? $"Yolda bırakılan yolcu ({r.leftBehind}): {Money(-r.leftBehindPenalty)}\n" : "") +
            (r.missedStops > 0 ? $"Kaçırılan durak ({r.missedStops}): {Money(-r.missedStopPenalty)}\n" : "") +
            $"\nOrtalama memnuniyet: %{r.averageSatisfaction:0}\n" +
            $"\n<size=32><b>Toplam: {Money(r.total)}</b></size>";
        reportPanel.SetActive(true);
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
        LocalPlayer()?.SetUiFocusLocked(true);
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

        statusText.text = StatusLine(trip) + "\n" + CountsLine(trip);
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
                return left >= 0f
                    ? $"<b>Otogar</b> - kalkışa <b>{Clock(left)}</b>"
                    : $"<b>Otogar</b> - <color=#F07070>kalkış {Clock(left)} gecikti!</color>";
            case TripManager.Phase.ToRestStop:
                return $"Mola tesisine <b>{Distance(trip.DistanceToStop)}</b>";
            case TripManager.Phase.RestStop:
                float rest = trip.SecondsLeft;
                return rest >= 0f ? $"<b>Mola</b> - kalkışa {Clock(rest)}" : "<b>Mola bitti</b> - yoklama yapıp yola çık";
            case TripManager.Phase.ToDestination:
                return $"{trip.DestinationName}: <b>{Distance(trip.DistanceToStop)}</b>";
            default:
                return "<b>Sefer tamamlandı</b>";
        }
    }

    // Head count (who's in their seat) and ticket checks.
    private static string CountsLine(TripManager trip)
    {
        int seated = 0, checkedTickets = 0;
        foreach (Passenger passenger in Passenger.All)
        {
            if (passenger == null || !passenger.IsSpawned || !passenger.IsSeated)
                continue;
            seated++;
            if (passenger.TicketChecked)
                checkedTickets++;
        }
        int expected = Mathf.Max(0, Passenger.All.Count - trip.LeftBehind);
        string heads = seated >= expected ? $"<color=#7CE07C>{seated}/{expected}</color>" : $"<color=#F2D24B>{seated}/{expected}</color>";
        string line = $"Otobüste: {heads}   Bilet kontrolü: {checkedTickets}/{seated}";
        if (trip.LeftBehind > 0)
            line += $"   <color=#F07070>Yolda kalan: {trip.LeftBehind}</color>";
        return $"<size=22>{line}</size>";
    }

    private static string RequestsList()
    {
        var open = new List<Passenger>();
        foreach (Passenger passenger in Passenger.All)
        {
            if (passenger != null && passenger.IsSpawned && passenger.IsSeated && passenger.WantedDrink != DrinkType.None)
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
