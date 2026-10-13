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
    private Image statusBack;
    private Text requestsText;
    private GameObject reportPanel;
    private Text reportText;
    private Text reportButtonLabel;
    // The host's pick of line for the next trip (cycled through the open ones).
    private GameObject lineButton;
    // The passengers' rating beside the report (TripRating): the stars, the four marks, the line's
    // reputation and record (LineStanding), a few reviews, and the company's lines (Company).
    private Image[] ratingStars;
    private Text ratingVerdict, standingText, recordText, companyText;
    private readonly Image[] markFills = new Image[4];
    private readonly Text[] markValues = new Text[4];
    private readonly Image[][] reviewStars = new Image[3][];
    private readonly Text[] reviewNames = new Text[3], reviewTexts = new Text[3];
    private Coroutine starReveal;
    private Text lineButtonLabel;
    private int chosenLine = -1;
    // Notices waiting (with when they came), and the few on screen at once.
    private readonly List<(string text, WorldIcons.Kind kind, float at)> toasts = new List<(string, WorldIcons.Kind, float)>();
    private class ToastSlot
    {
        public GameObject panel;
        public RectTransform rect;
        public CanvasGroup fade;
        public Image back, icon;
        public Text text;
        public float shownAt;
        public float y;
    }
    private readonly List<ToastSlot> toastSlots = new List<ToastSlot>();
    private float lastToastSound = -10f;
    private const int ToastsAtOnce = 3;
    private const int ToastsWaiting = 6;
    private const float ToastStale = 10f;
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
        // The same notice again: the one on screen stays a little longer, a waiting one isn't doubled.
        foreach (ToastSlot slot in instance.toastSlots)
        {
            if (slot.panel.activeSelf && slot.text.text == message)
            {
                slot.shownAt = Mathf.Max(slot.shownAt, Time.unscaledTime - ToastIn);
                return;
            }
        }
        foreach ((string text, WorldIcons.Kind _, float _) in instance.toasts)
        {
            if (text == message)
                return;
        }
        instance.toasts.Add((message, kind, Time.unscaledTime));
        // Too many waiting: the oldest goes (it would only be shown late).
        while (instance.toasts.Count > ToastsWaiting)
            instance.toasts.RemoveAt(0);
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

        // Notices: pills with the kind's icon, sized to the text, a few stacked at once.
        for (int i = 0; i < ToastsAtOnce; i++)
            toastSlots.Add(BuildToastSlot());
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
        rect.anchoredPosition = new Vector2(-290f, 0f);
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

        BuildRatingPanel();
        reportPanel.SetActive(false);
    }

    private void BuildRatingPanel()
    {
        GameObject panel = new GameObject("TripRating", typeof(RectTransform), typeof(Image));
        panel.transform.SetParent(reportPanel.transform, false);
        RectTransform rect = (RectTransform)panel.transform;
        rect.anchorMin = rect.anchorMax = new Vector2(1f, 0.5f);
        rect.pivot = new Vector2(0f, 0.5f);
        rect.anchoredPosition = new Vector2(20f, 0f);
        rect.sizeDelta = new Vector2(560f, 940f);
        UiTheme.ApplyPanelStyle(panel.GetComponent<Image>(), new Color(0.08f, 0.09f, 0.12f, 0.95f));
        Transform t = panel.transform;
        Vector2 middle = new Vector2(0.5f, 0.5f);

        CreateText(t, 30, TextAnchor.MiddleCenter, middle, new Vector2(0f, 430f), new Vector2(520f, 44f)).text = "<b>Yolcu değerlendirmesi</b>";
        ratingStars = UiStars.Build(t, new Vector2(-171f, 365f), 62f, 8f);
        ratingVerdict = CreateText(t, 26, TextAnchor.MiddleCenter, middle, new Vector2(0f, 306f), new Vector2(520f, 36f));
        for (int i = 0; i < 4; i++)
        {
            float y = 255f - i * 40f;
            CreateText(t, 21, TextAnchor.MiddleLeft, middle, new Vector2(-150f, y), new Vector2(220f, 30f)).text = TripRating.CategoryNames[i];
            GameObject track = new GameObject($"Mark{i}", typeof(RectTransform), typeof(Image));
            track.transform.SetParent(t, false);
            RectTransform trackRect = (RectTransform)track.transform;
            trackRect.anchorMin = trackRect.anchorMax = trackRect.pivot = middle;
            trackRect.anchoredPosition = new Vector2(70f, y);
            trackRect.sizeDelta = new Vector2(240f, 12f);
            track.GetComponent<Image>().color = new Color(1f, 1f, 1f, 0.12f);
            GameObject fill = new GameObject("Fill", typeof(RectTransform), typeof(Image));
            fill.transform.SetParent(track.transform, false);
            RectTransform fillRect = (RectTransform)fill.transform;
            fillRect.anchorMin = fillRect.anchorMax = fillRect.pivot = new Vector2(0f, 0.5f);
            fillRect.anchoredPosition = Vector2.zero;
            fillRect.sizeDelta = new Vector2(0f, 12f);
            markFills[i] = fill.GetComponent<Image>();
            markValues[i] = CreateText(t, 21, TextAnchor.MiddleRight, middle, new Vector2(232f, y), new Vector2(60f, 30f));
        }
        standingText = CreateText(t, 20, TextAnchor.UpperLeft, middle, new Vector2(0f, 62f), new Vector2(520f, 64f));
        standingText.horizontalOverflow = HorizontalWrapMode.Wrap;
        recordText = CreateText(t, 24, TextAnchor.MiddleCenter, middle, new Vector2(0f, 12f), new Vector2(520f, 32f));
        CreateText(t, 21, TextAnchor.MiddleLeft, middle, new Vector2(0f, -26f), new Vector2(520f, 30f)).text = "<b>Yolcular ne dedi?</b>";
        for (int i = 0; i < 3; i++)
        {
            float y = -66f - i * 84f;
            reviewStars[i] = UiStars.Build(t, new Vector2(-260f, y), 17f, 2f);
            reviewNames[i] = CreateText(t, 18, TextAnchor.MiddleLeft, middle, new Vector2(70f, y), new Vector2(400f, 24f));
            reviewTexts[i] = CreateText(t, 19, TextAnchor.UpperLeft, middle, new Vector2(0f, y - 36f), new Vector2(520f, 50f));
            reviewTexts[i].horizontalOverflow = HorizontalWrapMode.Wrap;
        }
        companyText = CreateText(t, 19, TextAnchor.UpperLeft, middle, new Vector2(0f, -360f), new Vector2(520f, 110f));
        companyText.horizontalOverflow = HorizontalWrapMode.Wrap;

        GameObject company = new GameObject("Company", typeof(RectTransform), typeof(Image), typeof(Button));
        company.transform.SetParent(t, false);
        RectTransform companyRect = (RectTransform)company.transform;
        companyRect.anchorMin = companyRect.anchorMax = companyRect.pivot = new Vector2(0.5f, 0f);
        companyRect.anchoredPosition = new Vector2(0f, 24f);
        companyRect.sizeDelta = new Vector2(260f, 54f);
        UiTheme.ApplyButtonStyle(company.GetComponent<Button>(), company.GetComponent<Image>()).GetComponent<Image>().color = UiTheme.SurfaceRaised;
        company.GetComponent<Button>().onClick.AddListener(CompanyMenu.Open);
        CreateText(company.transform, 24, TextAnchor.MiddleCenter, middle, Vector2.zero, new Vector2(260f, 54f)).text = "Şirket";
    }

    // The rating filled in for this trip: the marks at once, the stars counted up after a moment.
    private void ShowRating(TripReport r, string line, float reputationChange, bool starRecord, bool moneyRecord, Company.Round round, bool hosting)
    {
        UiStars.Set(ratingStars, 0f);
        ratingVerdict.text = $"<b>{r.stars:0.#} / 5</b>  ·  {TripRating.Verdict(r.stars)}";
        for (int i = 0; i < 4; i++)
        {
            int mark = TripRating.Mark(r, i);
            ((RectTransform)markFills[i].transform).sizeDelta = new Vector2(240f * mark / 100f, 12f);
            markFills[i].color = mark >= 75 ? UiTheme.Success : mark >= 50 ? UiTheme.Warning : UiTheme.Danger;
            markValues[i].text = mark.ToString();
        }

        if (line != null)
        {
            LineStanding.Entry standing = LineStanding.Get(line);
            string change = Mathf.Abs(reputationChange) < 0.05f ? "değişmedi"
                : reputationChange > 0f ? $"<color=#7CE07C>+{reputationChange:0.#}</color>" : $"<color=#F07070>{reputationChange:0.#}</color>";
            standingText.text = $"<b>{line}</b> hattında itibar: <b>{standing.reputation:0}</b> ({LineStanding.ReputationWord(standing.reputation)}), {change}\n" +
                                $"<size=17><color=#A6ADBA>Talep %{LineStanding.DemandFactor(line) * 100f:0}  ·  bilet %{LineStanding.FareFactor(line) * 100f:0}  ·  " +
                                $"en iyi {standing.bestStars:0.#} yıldız, {standing.bestTotal:N0} TL  ·  {standing.trips} sefer</color></size>";
        }
        else
            standingText.text = "";
        recordText.text = starRecord && moneyRecord ? "<color=#FFC94A><b>YENİ HAT REKORU! (yıldız ve kazanç)</b></color>"
            : starRecord ? "<color=#FFC94A><b>YENİ HAT REKORU! (yıldız)</b></color>"
            : moneyRecord ? "<color=#FFC94A><b>YENİ HAT REKORU! (kazanç)</b></color>" : "";

        System.Collections.Generic.List<TripRating.Review> reviews = TripRating.Reviews(r);
        for (int i = 0; i < 3; i++)
        {
            bool shown = i < reviews.Count;
            UiStars.Set(reviewStars[i], shown ? reviews[i].stars : 0f);
            foreach (Image star in reviewStars[i])
                star.transform.parent.gameObject.SetActive(shown);
            reviewNames[i].text = shown ? $"<b>{reviews[i].name}</b>" : "";
            reviewTexts[i].text = shown ? $"<i>\"{reviews[i].text}\"</i>" : "";
        }

        if (!hosting)
            companyText.text = "<color=#A6ADBA>Şirketin hatları oyunu kuran oyuncunun.</color>";
        else if (round.runs == null || round.runs.Count == 0)
            companyText.text = Company.AssignedCount > 0 ? "<b>Şirket hatları</b>: bu arada biten sefer yok."
                : "<color=#A6ADBA>Filondaki diğer otobüsleri ekipleriyle hatlara koy, sen sürerken onlar da kazansın (Şirket).</color>";
        else
        {
            string Money(int amount) => amount >= 0 ? $"<color=#7CE07C>+{amount:N0} TL</color>" : $"<color=#F07070>{amount:N0} TL</color>";
            var text = new System.Text.StringBuilder($"<b>Şirket hatları</b>: {Money(round.total)}\n");
            int shownRuns = 0;
            foreach (Company.LineRun run in round.runs)
            {
                if (shownRuns++ >= 3)
                    break;
                text.Append($"<size=17>{run.bus} · {run.line}: ");
                text.Append(run.trips > 0 ? $"{run.trips} sefer, {Money(run.net)}" : "");
                if (run.note != null)
                    text.Append(run.trips > 0 ? $" ({run.note})" : run.note);
                text.Append("</size>\n");
            }
            companyText.text = text.ToString();
        }

        if (starReveal != null)
            StopCoroutine(starReveal);
        starReveal = StartCoroutine(RevealStars(r.stars));
    }

    private System.Collections.IEnumerator RevealStars(float stars)
    {
        yield return new WaitForSecondsRealtime(0.5f);
        float shown = 0f;
        float lastHalf = 0f;
        while (shown < stars)
        {
            yield return null;
            shown = Mathf.Min(stars, shown + Time.unscaledDeltaTime * 3.2f);
            UiStars.Set(ratingStars, shown);
            if (shown - lastHalf >= 0.5f)
            {
                lastHalf += 0.5f;
                GameAudio.Tick();
            }
        }
        if (stars >= 4.5f)
            GameAudio.Coin();
        starReveal = null;
    }

    private void OpenReport(TripReport r)
    {
        // Into the career on every peer (the crew shares the takings).
        int levelsGained = CareerProgress.AddTrip(r);
        // The line's opinion of the company (each peer's own career), and - on the host, whose
        // company it is - what the buses on the other lines have done meanwhile.
        TripManager tripNow = TripManager.Instance;
        string ratedLine = tripNow != null && r.lineIndex >= 0 && r.lineIndex < tripNow.Lines.Length ? tripNow.Lines[r.lineIndex].destination : null;
        float reputationChange = 0f;
        bool starRecord = false, moneyRecord = false;
        if (ratedLine != null)
            LineStanding.RecordTrip(ratedLine, r.stars, r.total, out reputationChange, out starRecord, out moneyRecord);
        bool hosting = NetworkManager.Singleton == null || !NetworkManager.Singleton.IsListening || NetworkManager.Singleton.IsServer;
        Company.Round round = hosting ? Company.Settle() : default;
        GameAudio.TripEnd();
        if (levelsGained > 0)
            Invoke(nameof(PlayLevelUp), 1.4f);

        TripManager trip = TripManager.Instance;
        Vehicle serviceBus = Vehicle.ServiceBus;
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
            (r.supplyCosts > 0 ? $"İkram ve alışveriş (market, büfe, çay): {Money(-r.supplyCosts)}\n" : "") +
            (r.tireCosts > 0 ? $"Lastik tamiri: {Money(-r.tireCosts)}\n" : "") +
            (r.repairCosts > 0 ? $"Motor tamiri / bakımı: {Money(-r.repairCosts)}\n" : "") +
            (r.fuelCosts > 0 ? $"Yakıt: {Money(-r.fuelCosts)}\n" : "") +
            (r.tollCosts > 0 ? $"Otoyol gişesi: {Money(-r.tollCosts)}\n" : "") +
            (r.troublesHandled > 0 ? $"Yolcu olayları ({r.troublesHandled} çözüldü): {Money(r.troubleBonus)}\n" : "") +
            (r.troublesIgnored > 0 ? $"İlgilenilmeyen olay: {r.troublesIgnored}\n" : "") +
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
        ShowRating(r, ratedLine, reputationChange, starRecord, moneyRecord, round, hosting);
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

    // Every line, under its route: open ones with their length and fare, the rest with the
    // level they open at.
    private static string LinesSummary(TripManager trip)
    {
        string text = "\n<b>Hatlar</b>\n";
        int route = -1;
        foreach (TripManager.Line line in trip.Lines)
        {
            if (line.route != route)
            {
                route = line.route;
                text += $"<i>{TripManager.RouteTitle(line)}</i>\n";
            }
            text += TripManager.LineUnlocked(line)
                ? $"<color=#7CE07C>{line.destination}</color> - {line.length / 1000f:0} km, bilet {line.fare} TL" + (line.restStopAt > 0f ? ", molalı" : "")
                  + $", itibar {LineStanding.Get(line.destination).reputation:0}\n"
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

        statusText.text = StatusLine(trip) + SpeedLine(trip) + ArrivalLine(trip) + PoliceLine(trip) + TireLine() + EngineLine() + "\n" + CountsLine(trip);
        requestsText.text = RequestsList();
    }

    private ToastSlot BuildToastSlot()
    {
        var slot = new ToastSlot();
        slot.panel = new GameObject("Toast", typeof(RectTransform), typeof(Image));
        slot.panel.transform.SetParent(transform, false);
        slot.rect = (RectTransform)slot.panel.transform;
        slot.fade = slot.panel.AddComponent<CanvasGroup>();
        slot.fade.blocksRaycasts = slot.fade.interactable = false;
        slot.rect.anchorMin = slot.rect.anchorMax = slot.rect.pivot = new Vector2(0.5f, 1f);
        slot.rect.anchoredPosition = new Vector2(0f, -104f);
        slot.back = UiTheme.ApplyPanelStyle(slot.panel.GetComponent<Image>(), UiTheme.Panel);
        slot.back.raycastTarget = false;
        HorizontalLayoutGroup row = slot.panel.AddComponent<HorizontalLayoutGroup>();
        row.padding = new RectOffset(14, 22, 8, 8);
        row.spacing = 12f;
        row.childAlignment = TextAnchor.MiddleCenter;
        row.childControlWidth = row.childControlHeight = true;
        row.childForceExpandWidth = row.childForceExpandHeight = false;
        ContentSizeFitter fit = slot.panel.AddComponent<ContentSizeFitter>();
        fit.horizontalFit = fit.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        GameObject iconObj = new GameObject("Icon", typeof(RectTransform), typeof(Image));
        iconObj.transform.SetParent(slot.panel.transform, false);
        LayoutElement iconSize = iconObj.AddComponent<LayoutElement>();
        iconSize.preferredWidth = iconSize.preferredHeight = 32f;
        slot.icon = iconObj.GetComponent<Image>();
        slot.icon.raycastTarget = false;
        slot.text = CreateText(slot.panel.transform, 24, TextAnchor.MiddleLeft, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(1300f, 40f));
        slot.text.horizontalOverflow = HorizontalWrapMode.Wrap;
        slot.text.gameObject.AddComponent<LayoutElement>().preferredWidth = -1f;
        slot.panel.SetActive(false);
        return slot;
    }

    // Up to three notices at once, stacked under each other (the oldest on top), each up 4 s -
    // less while more are waiting - fading in and out. A notice that waited too long is dropped,
    // and the chime doesn't ring for every one of a burst.
    private const float ToastIn = 0.22f, ToastOut = 0.3f;

    private void UpdateToast()
    {
        float now = Time.unscaledTime;
        toasts.RemoveAll(waiting => now - waiting.at > ToastStale);
        float hold = toasts.Count > 0 ? 2.4f : 4f;

        foreach (ToastSlot slot in toastSlots)
        {
            if (!slot.panel.activeSelf)
                continue;
            float age = now - slot.shownAt;
            if (age >= hold + ToastOut)
            {
                slot.panel.SetActive(false);
                continue;
            }
            float enter = Mathf.SmoothStep(0f, 1f, age / ToastIn);
            float leave = 1f - Mathf.Clamp01((age - hold) / ToastOut);
            slot.fade.alpha = enter * leave;
        }

        // Free places filled from the queue, oldest first.
        foreach (ToastSlot slot in toastSlots)
        {
            if (slot.panel.activeSelf || toasts.Count == 0)
                continue;
            var (text, kind, _) = toasts[0];
            toasts.RemoveAt(0);
            slot.text.text = text;
            slot.text.color = UiTheme.TextPrimary;
            slot.icon.sprite = WorldIcons.Get(kind);
            Color edge = WorldIcons.ColorOf(kind);
            slot.back.color = new Color(edge.r * 0.25f, edge.g * 0.25f, edge.b * 0.25f, 0.88f);
            // Long notices wrap at 1100 px.
            slot.text.GetComponent<LayoutElement>().preferredWidth = Mathf.Min(1100f, slot.text.preferredWidth);
            slot.fade.alpha = 0f;
            slot.panel.SetActive(true);
            slot.shownAt = now;
            slot.y = -104f - 70f * toastSlots.Count;
            if (now - lastToastSound > 0.7f)
            {
                lastToastSound = now;
                GameAudio.Notify(kind);
            }
        }

        // Stacked by age, sliding into place.
        var shown = new List<ToastSlot>();
        foreach (ToastSlot slot in toastSlots)
        {
            if (slot.panel.activeSelf)
                shown.Add(slot);
        }
        shown.Sort((a, b) => a.shownAt.CompareTo(b.shownAt));
        float y = -104f;
        foreach (ToastSlot slot in shown)
        {
            slot.y = Mathf.Lerp(slot.y, y, 1f - Mathf.Exp(-14f * Time.unscaledDeltaTime));
            slot.rect.anchoredPosition = new Vector2(0f, slot.y);
            y -= Mathf.Max(52f, slot.rect.sizeDelta.y) + 8f;
        }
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
            return "<color=#7CE07C><b>ön kapı hizada</b></color> - dur, yolcu kapısını aç (panel)";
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
        BusEngine engine = Vehicle.OnServiceBus<BusEngine>();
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
        TireSystem tires = Vehicle.OnServiceBus<TireSystem>();
        if (tires == null || !tires.IsSpawned)
            return "";
        return tires.CurrentService switch
        {
            TireSystem.Service.Coming => $"   <size=24><color=#F2D24B>Lastikçi yolda: {Clock(tires.ServiceSecondsLeft)}</color></size>",
            TireSystem.Service.Working => $"   <size=24><color=#F2D24B>Lastik değiştiriliyor: {tires.ServiceSecondsLeft:0} sn</color></size>",
            _ => tires.AnyFlat ? "   <size=24><color=#F25A4B><b>LASTİK PATLAK</b> - L: lastikçi çağır</color></size>" : "",
        };
    }

    // The bus's speed for everyone aboard (the driver has it on the dashboard too): on the road,
    // or whenever it's rolling - yellow over the limit, red well over it.
    private static string SpeedLine(TripManager trip)
    {
        Vehicle bus = Vehicle.ServiceBus;
        if (bus == null)
            return "";
        float kmh = Mathf.Abs(bus.ForwardSpeed) * 3.6f;
        TripManager.Phase phase = trip.CurrentPhase;
        bool onTheRoad = phase == TripManager.Phase.ToRestStop || phase == TripManager.Phase.ToDestination;
        if (!onTheRoad && kmh < 1f)
            return "";
        float limit = TripManager.SpeedLimitKmh;
        string color = kmh > limit + 5f ? "#F25A4B" : kmh > limit ? "#F2D24B" : "#FFFFFF";
        return $"   <size=24><color={color}><b>{kmh:0}</b> km/h</color></size>";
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
