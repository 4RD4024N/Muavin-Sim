using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

// The company screen (from the trip report and the bus dealer): every bus in the fleet with its
// wear and what it's doing; a picked one serviced, or put on an open line with a hired crew to
// run trips of its own while you play (Company), with what a trip should bring in; how each line
// thinks of the company (LineStanding); and the conductor's uniform (Uniforms). The host's
// company runs the lines; anyone picks their own uniform. Built at startup.
public class CompanyMenu : MonoBehaviour
{
    private static CompanyMenu instance;
    public static bool Visible => instance != null && instance.root != null && instance.root.activeSelf;

    private const int MaxRows = 12;

    private GameObject root;
    private readonly Button[] rows = new Button[MaxRows];
    private readonly Text[] rowLabels = new Text[MaxRows];
    private Text title, footer, busTitle, conditionText, statusText, estimateText, linesText, notice, uniformText;
    private Image conditionFill;
    private Button lineButton, crewButton, assignButton, unassignButton, serviceButton, uniformButton, wearButton;
    private Text lineLabel, crewLabel, assignLabel, serviceLabel, uniformLabel, wearLabel;
    private int selected;           // a BusCatalog index (an owned bus)
    private int lineChoice = -1;    // TripManager.Lines index
    private Company.Crew crewChoice = Company.Crew.Veteran;
    private int uniformChoice;
    private float noticeUntil, refreshAt;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Create()
    {
        GameObject host = new GameObject("CompanyMenu");
        DontDestroyOnLoad(host);
        instance = host.AddComponent<CompanyMenu>();
    }

    public static void Open()
    {
        if (instance == null)
            return;
        if (GarageMenu.Visible)
            GarageMenu.Close();
        instance.root.SetActive(true);
        // What the lines have done up to now, paid in as the screen opens (the host's company).
        if (IsHost)
        {
            Company.Round round = Company.Settle();
            if (round.total != 0)
                instance.Say($"Hatlardaki otobüsler bu arada {round.total:N0} TL kazandırdı.");
        }
        var owned = Fleet.Owned;
        instance.selected = BusCatalog.IndexOf(owned[owned.Count > 1 ? 1 : 0]);
        instance.uniformChoice = PlayerProfile.Uniform;
        instance.PickDefaults();
        instance.Refresh();
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
        LocalPlayer()?.SetUiFocusLocked(true);
    }

    public static void Close()
    {
        if (instance == null || !Visible)
            return;
        instance.root.SetActive(false);
        if (!TripHud.ReportOpen)
        {
            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;
            LocalPlayer()?.SetUiFocusLocked(false);
        }
    }

    private static PlayerController LocalPlayer()
    {
        NetworkManager network = NetworkManager.Singleton;
        return network != null && network.LocalClient != null && network.LocalClient.PlayerObject != null
            ? network.LocalClient.PlayerObject.GetComponent<PlayerController>()
            : null;
    }

    private static bool IsHost => NetworkManager.Singleton == null || !NetworkManager.Singleton.IsListening || NetworkManager.Singleton.IsServer;

    private static TripManager.Line[] Lines => TripManager.Instance != null ? TripManager.Instance.Lines : new TripManager.Line[0];

    private void Awake()
    {
        Canvas canvas = gameObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 82;
        CanvasScaler scaler = gameObject.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;
        gameObject.AddComponent<GraphicRaycaster>();

        root = Box(transform, "Shade", Vector2.zero, Vector2.zero, new Color(0f, 0f, 0f, 0.6f), null);
        RectTransform shade = (RectTransform)root.transform;
        shade.anchorMin = Vector2.zero;
        shade.anchorMax = Vector2.one;
        shade.sizeDelta = Vector2.zero;

        GameObject card = Box(root.transform, "Card", Vector2.zero, new Vector2(1400f, 860f), UiTheme.Background, UiTheme.PanelSprite);
        Transform c = card.transform;
        title = Label(c, "", 34, FontStyle.Bold, new Vector2(0f, 385f), new Vector2(1320f, 50f), TextAnchor.MiddleLeft, UiTheme.TextPrimary);
        footer = Label(c, "", 21, FontStyle.Normal, new Vector2(0f, 387f), new Vector2(1320f, 40f), TextAnchor.MiddleRight, UiTheme.TextMuted);

        // Left: the fleet.
        Label(c, "Filo", 24, FontStyle.Bold, new Vector2(-460f, 335f), new Vector2(440f, 34f), TextAnchor.MiddleLeft, UiTheme.TextMuted);
        for (int i = 0; i < MaxRows; i++)
        {
            int row = i;
            GameObject obj = Box(c, $"Row{i}", new Vector2(-460f, 290f - i * 50f), new Vector2(440f, 44f), UiTheme.SurfaceRaised, UiTheme.ButtonSprite);
            Button button = obj.AddComponent<Button>();
            button.targetGraphic = obj.GetComponent<Image>();
            button.onClick.AddListener(() => OnRow(row));
            rows[i] = button;
            rowLabels[i] = Label(obj.transform, "", 18, FontStyle.Normal, new Vector2(8f, 0f), new Vector2(420f, 40f), TextAnchor.MiddleLeft, UiTheme.TextPrimary);
        }

        // Middle: the bus picked.
        busTitle = Label(c, "", 28, FontStyle.Bold, new Vector2(110f, 335f), new Vector2(620f, 40f), TextAnchor.MiddleLeft, UiTheme.TextPrimary);
        GameObject track = Box(c, "Condition", new Vector2(0f, 296f), new Vector2(400f, 14f), new Color(1f, 1f, 1f, 0.12f), UiTheme.FieldSprite);
        GameObject fill = Box(track.transform, "Fill", Vector2.zero, new Vector2(400f, 14f), UiTheme.Success, UiTheme.FieldSprite);
        RectTransform fillRect = (RectTransform)fill.transform;
        fillRect.anchorMin = fillRect.anchorMax = fillRect.pivot = new Vector2(0f, 0.5f);
        fillRect.anchoredPosition = Vector2.zero;
        conditionFill = fill.GetComponent<Image>();
        conditionText = Label(c, "", 19, FontStyle.Normal, new Vector2(110f, 268f), new Vector2(620f, 28f), TextAnchor.MiddleLeft, UiTheme.TextMuted);
        statusText = Label(c, "", 21, FontStyle.Normal, new Vector2(110f, 236f), new Vector2(620f, 32f), TextAnchor.MiddleLeft, UiTheme.TextPrimary);

        lineButton = Action(c, new Vector2(-50f, 188f), new Vector2(300f, 46f), "", NextLine, out lineLabel);
        crewButton = Action(c, new Vector2(270f, 188f), new Vector2(300f, 46f), "", NextCrew, out crewLabel);
        lineButton.GetComponent<Image>().color = crewButton.GetComponent<Image>().color = UiTheme.SurfaceRaised;
        estimateText = Label(c, "", 18, FontStyle.Normal, new Vector2(110f, 112f), new Vector2(620f, 110f), TextAnchor.UpperLeft, UiTheme.TextMuted);
        estimateText.horizontalOverflow = HorizontalWrapMode.Wrap;
        assignButton = Action(c, new Vector2(-50f, 30f), new Vector2(300f, 52f), "", OnAssign, out assignLabel);
        unassignButton = Action(c, new Vector2(270f, 30f), new Vector2(300f, 52f), "Hattan çek", OnUnassign, out _);
        unassignButton.GetComponent<Image>().color = UiTheme.SurfaceRaised;
        serviceButton = Action(c, new Vector2(-50f, -32f), new Vector2(300f, 52f), "", OnService, out serviceLabel);
        wearButton = Action(c, new Vector2(270f, -32f), new Vector2(300f, 52f), "", OnUse, out wearLabel);
        wearButton.GetComponent<Image>().color = UiTheme.SurfaceRaised;
        notice = Label(c, "", 19, FontStyle.Normal, new Vector2(110f, -78f), new Vector2(620f, 30f), TextAnchor.MiddleLeft, UiTheme.Warning);

        // Right: the lines' opinion of the company.
        Label(c, "Hatlar", 24, FontStyle.Bold, new Vector2(565f, 335f), new Vector2(250f, 34f), TextAnchor.MiddleLeft, UiTheme.TextMuted);
        linesText = Label(c, "", 16, FontStyle.Normal, new Vector2(565f, 40f), new Vector2(250f, 560f), TextAnchor.UpperLeft, UiTheme.TextPrimary);
        linesText.horizontalOverflow = HorizontalWrapMode.Wrap;

        // Bottom: the uniform.
        Label(c, "Muavin üniforması", 24, FontStyle.Bold, new Vector2(110f, -150f), new Vector2(620f, 34f), TextAnchor.MiddleLeft, UiTheme.TextMuted);
        Action(c, new Vector2(-50f, -205f), new Vector2(300f, 48f), "Önceki", () => StepUniform(-1), out _).GetComponent<Image>().color = UiTheme.SurfaceRaised;
        Action(c, new Vector2(270f, -205f), new Vector2(300f, 48f), "Sonraki", () => StepUniform(1), out _).GetComponent<Image>().color = UiTheme.SurfaceRaised;
        uniformText = Label(c, "", 21, FontStyle.Normal, new Vector2(110f, -258f), new Vector2(620f, 32f), TextAnchor.MiddleLeft, UiTheme.TextPrimary);
        uniformButton = Action(c, new Vector2(-50f, -312f), new Vector2(300f, 50f), "Giy", OnWear, out uniformLabel);

        Action(c, new Vector2(530f, -370f), new Vector2(260f, 54f), "Kapat", Close, out _).GetComponent<Image>().color = UiTheme.SurfaceRaised;
        Action(c, new Vector2(250f, -370f), new Vector2(260f, 54f), "Otobüs galerisi", () => { Close(); GarageMenu.Open(); }, out _);

        root.SetActive(false);
        Fleet.Changed += () => { if (Visible) Refresh(); };
        CareerProgress.Changed += () => { if (Visible) Refresh(); };
    }

    private void Update()
    {
        if (!Visible)
            return;
        Keyboard keyboard = Keyboard.current;
        if (keyboard != null && keyboard.escapeKey.wasPressedThisFrame)
            Close();
        if (Time.unscaledTime > noticeUntil && notice.text.Length > 0)
            notice.text = "";
        // The trips on the way move on while it's open.
        if (Time.unscaledTime > refreshAt)
        {
            refreshAt = Time.unscaledTime + 1f;
            Refresh();
        }
    }

    private void Say(string text)
    {
        notice.text = text;
        noticeUntil = Time.unscaledTime + 5f;
    }

    // The bus's own line and crew if it has them, else the best open line and an experienced crew.
    private void PickDefaults()
    {
        BusCatalog.Spec spec = BusCatalog.Get(selected);
        if (Company.IsAssigned(spec.id, out string line, out Company.Crew crew))
        {
            lineChoice = System.Array.FindIndex(Lines, l => l.destination == line);
            crewChoice = crew;
            return;
        }
        lineChoice = -1;
        for (int i = 0; i < Lines.Length; i++)
        {
            if (TripManager.LineUnlocked(Lines[i]))
                lineChoice = i;
        }
        crewChoice = Company.Crew.Veteran;
    }

    private void OnRow(int row)
    {
        var owned = Fleet.Owned;
        if (row >= owned.Count)
            return;
        selected = BusCatalog.IndexOf(owned[row]);
        PickDefaults();
        Refresh();
    }

    private void NextLine()
    {
        TripManager.Line[] lines = Lines;
        for (int step = 1; step <= lines.Length; step++)
        {
            int candidate = (Mathf.Max(0, lineChoice) + step) % lines.Length;
            if (TripManager.LineUnlocked(lines[candidate]))
            {
                lineChoice = candidate;
                break;
            }
        }
        Refresh();
    }

    private void NextCrew()
    {
        crewChoice = crewChoice >= Company.Crew.Master ? Company.Crew.Rookie : crewChoice + 1;
        Refresh();
    }

    private void OnAssign()
    {
        TripManager.Line[] lines = Lines;
        if (lineChoice < 0 || lineChoice >= lines.Length)
            return;
        if (Company.Assign(selected, lines[lineChoice], crewChoice, out string why))
        {
            GameAudio.Coin();
            Say($"{BusCatalog.Get(selected).name} artık {lines[lineChoice].destination} hattında ({Company.Crews[(int)crewChoice].name}).");
        }
        else
            Say(why);
        Refresh();
    }

    private void OnUnassign()
    {
        Company.Unassign(BusCatalog.Get(selected).id);
        Say("Otobüs hattan çekildi, ekip dağıldı.");
        Refresh();
    }

    private void OnService()
    {
        int cost = Company.ServiceCost(selected);
        if (Company.Service(selected, out string why))
        {
            GameAudio.Coin();
            Say($"Bakım yapıldı: {cost:N0} TL. Otobüs yeni gibi.");
        }
        else
            Say(why);
        Refresh();
    }

    // Into service for your own trips (as from the bus dealer): off its line first.
    private void OnUse()
    {
        if (selected == Fleet.Active)
            return;
        Company.Unassign(BusCatalog.Get(selected).id);
        Fleet.Use(selected);
        TripManager trip = TripManager.Instance;
        if (trip != null && trip.IsSpawned)
        {
            if (trip.CanChangeBus(out _))
                trip.RequestBus(selected);
            else
                Say("Bir sonraki seferde bu otobüsle çıkacaksın.");
        }
        Refresh();
    }

    private void StepUniform(int step)
    {
        uniformChoice = (uniformChoice + step + Uniforms.All.Length) % Uniforms.All.Length;
        Refresh();
    }

    private void OnWear()
    {
        if (!Uniforms.Unlocked(uniformChoice, out string how))
        {
            Say($"Bu üniforma henüz kazanılmadı: {how}.");
            return;
        }
        PlayerProfile.Uniform = uniformChoice;
        Say($"{Uniforms.Get(uniformChoice).name} üniformayı giydin.");
        Refresh();
    }

    private void Refresh()
    {
        bool host = IsHost;
        TripManager.Line[] lines = Lines;
        title.text = $"ŞİRKET  ·  {PlayerProfile.Company}";
        footer.text = $"Kasa: <b>{CareerProgress.Money:N0} TL</b>   ·   Seviye {CareerProgress.Level}   ·   Hatta çalışan otobüs: {Company.AssignedCount}/{Company.MaxAssigned}";

        var owned = Fleet.Owned;
        if (!Fleet.Owns(selected))
            selected = BusCatalog.IndexOf(owned[0]);
        for (int i = 0; i < MaxRows; i++)
        {
            bool shown = i < owned.Count;
            rows[i].gameObject.SetActive(shown);
            if (!shown)
                continue;
            int index = BusCatalog.IndexOf(owned[i]);
            BusCatalog.Spec s = BusCatalog.Get(index);
            float condition = Company.Condition(s.id);
            string doing = index == Fleet.Active ? "<color=#5AC773>SEFERDE</color>"
                : Company.IsAssigned(s.id, out string line, out _) ? $"<color=#7FB2F0>{line}</color>"
                : "<color=#8F96A3>boşta</color>";
            string wear = condition < Company.ServiceBelow ? "<color=#F07070>" : condition < 0.6f ? "<color=#FFC94A>" : "<color=#A6ADBA>";
            rowLabels[i].text = $"<b>{s.name}</b>  {wear}%{condition * 100f:0}</color>  {doing}";
            rows[i].GetComponent<Image>().color = index == selected ? UiTheme.Accent : UiTheme.SurfaceRaised;
        }

        BusCatalog.Spec spec = BusCatalog.Get(selected);
        float c = Company.Condition(spec.id);
        busTitle.text = spec.name;
        ((RectTransform)conditionFill.transform).sizeDelta = new Vector2(400f * c, 14f);
        conditionFill.color = c >= 0.6f ? UiTheme.Success : c >= 0.35f ? UiTheme.Warning : UiTheme.Danger;
        conditionText.text = $"%{c * 100f:0} · {Company.ConditionWord(c)} · {Company.Kilometres(spec.id):N0} km";

        bool active = selected == Fleet.Active;
        bool assigned = Company.IsAssigned(spec.id, out string assignedLine, out Company.Crew assignedCrew);
        statusText.text = active ? "Seferde - bu otobüsü sen kullanıyorsun."
            : assigned ? $"{assignedLine} hattında, {Company.Crews[(int)assignedCrew].name.ToLowerInvariant()} ile. Yoldaki sefer: %{Company.Progress(spec.id) * 100f:0}"
            : "Boşta. Bir hatta koy, ekibiyle senin yerine sefer yapsın.";

        bool lineValid = lineChoice >= 0 && lineChoice < lines.Length;
        lineLabel.text = lineValid ? $"Hat: {lines[lineChoice].destination} ▸" : "Hat yok";
        Company.CrewInfo crewInfo = Company.Crews[(int)crewChoice];
        crewLabel.text = $"{crewInfo.name} ▸";
        lineButton.gameObject.SetActive(!active);
        crewButton.gameObject.SetActive(!active);
        if (!active && lineValid)
        {
            TripManager.Line line = lines[lineChoice];
            Company.TripMoney money = Company.Expected(spec, line, crewChoice);
            float minutes = Company.TripSeconds(line) / 60f;
            estimateText.text =
                $"Sefer başı tahmini: {money.riders} yolcu · bilet {money.fares:N0} TL · maaş -{money.wages:N0} TL · yakıt -{money.fuel:N0} TL\n" +
                $"<b>Net ~{money.Net:N0} TL</b> / sefer, bir sefer ~{Mathf.FloorToInt(minutes / 60f)} sa {Mathf.RoundToInt(minutes % 60f)} dk\n" +
                $"<size=17>{crewInfo.name}: işe alım {crewInfo.hireFee:N0} TL, biletlerin %{crewInfo.efficiency * 100f:0}'ini toplar, " +
                $"otobüsü {(crewInfo.wear > 1f ? "çabuk" : crewInfo.wear < 1f ? "az" : "normal")} yıpratır, hattın itibarına {(crewInfo.stars >= 3.5f ? "iyi" : crewInfo.stars >= 3f ? "nötr" : "kötü")} gelir.</size>";
        }
        else
            estimateText.text = active ? "Seferdeki otobüs hatta konamaz; filondaki başka bir otobüsü seç." : "";

        bool sameCrew = assigned && lineValid && lines[lineChoice].destination == assignedLine && assignedCrew == crewChoice;
        assignButton.gameObject.SetActive(!active);
        assignButton.interactable = host && !sameCrew && lineValid;
        assignLabel.text = sameCrew ? "Hatta çalışıyor" : assigned ? $"Değiştir ({(assignedCrew == crewChoice ? 0 : crewInfo.hireFee):N0} TL)" : $"Hatta koy ({crewInfo.hireFee:N0} TL)";
        unassignButton.gameObject.SetActive(assigned && !active);
        unassignButton.interactable = host;
        int serviceCost = Company.ServiceCost(selected);
        serviceButton.interactable = host && serviceCost > 0;
        serviceLabel.text = serviceCost > 0 ? $"Bakım yap ({serviceCost:N0} TL)" : "Bakımlı";
        wearButton.gameObject.SetActive(!active);
        wearButton.interactable = host;
        wearLabel.text = "Seferde kullan";

        // The lines, under their routes: reputation, the best trip, trips made, buses on it.
        var text = new System.Text.StringBuilder();
        int route = -1;
        foreach (TripManager.Line line in lines)
        {
            if (line.route != route)
            {
                route = line.route;
                text.Append($"<i><color=#A6ADBA>{TripManager.RouteTitle(line)}</color></i>\n");
            }
            if (!TripManager.LineUnlocked(line))
            {
                text.Append($"<color=#6F7682>{line.destination} - Seviye {line.unlockLevel}</color>\n");
                continue;
            }
            LineStanding.Entry e = LineStanding.Get(line.destination);
            int buses = 0;
            foreach (string id in owned)
            {
                if (Company.IsAssigned(id, out string l, out _) && l == line.destination)
                    buses++;
            }
            string colour = e.reputation >= 70f ? "#7CE07C" : e.reputation >= 40f ? "#FFC94A" : "#F07070";
            text.Append($"<b>{line.destination}</b>  <color={colour}>{e.reputation:0}</color> {LineStanding.ReputationWord(e.reputation)}\n");
            text.Append($"<size=15><color=#A6ADBA>  en iyi {e.bestStars:0.#}/5 · {e.trips} sefer{(buses > 0 ? $" · {buses} otobüs" : "")}</color></size>\n");
        }
        linesText.text = text.ToString();

        bool earned = Uniforms.Unlocked(uniformChoice, out string how);
        bool wearing = uniformChoice == PlayerProfile.Uniform;
        uniformText.text = $"<b>{Uniforms.Get(uniformChoice).name}</b>" + (wearing ? "  <color=#5AC773>(giyiyorsun)</color>" : earned ? "" : $"  <color=#8F96A3>kilitli: {how}</color>");
        uniformButton.interactable = earned && !wearing;
        uniformLabel.text = wearing ? "Giyiliyor" : "Giy";

        if (!host && notice.text.Length == 0)
            notice.text = "Şirketi oyunu kuran oyuncu yönetir; üniformanı sen seçersin.";
    }

    // --- Building blocks (as GarageMenu's) ---

    private static GameObject Box(Transform parent, string name, Vector2 position, Vector2 size, Color color, Sprite sprite)
    {
        GameObject obj = new GameObject(name, typeof(RectTransform), typeof(Image));
        obj.transform.SetParent(parent, false);
        RectTransform rect = (RectTransform)obj.transform;
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = position;
        rect.sizeDelta = size;
        Image image = obj.GetComponent<Image>();
        image.color = color;
        if (sprite != null)
        {
            image.sprite = sprite;
            image.type = Image.Type.Sliced;
        }
        return obj;
    }

    private static Text Label(Transform parent, string value, int size, FontStyle style, Vector2 position, Vector2 box, TextAnchor anchor, Color color)
    {
        GameObject obj = new GameObject("Text", typeof(RectTransform));
        obj.transform.SetParent(parent, false);
        RectTransform rect = (RectTransform)obj.transform;
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = position;
        rect.sizeDelta = box;
        Text text = obj.AddComponent<Text>();
        text.font = UiTheme.Font;
        text.fontSize = size;
        text.fontStyle = style;
        text.alignment = anchor;
        text.color = color;
        text.supportRichText = true;
        text.raycastTarget = false;
        text.text = value;
        return text;
    }

    private static Button Action(Transform parent, Vector2 position, Vector2 size, string value, UnityEngine.Events.UnityAction onClick, out Text label)
    {
        GameObject obj = Box(parent, value, position, size, UiTheme.Accent, UiTheme.ButtonSprite);
        Button button = obj.AddComponent<Button>();
        UiTheme.ApplyButtonStyle(button, obj.GetComponent<Image>());
        button.onClick.AddListener(onClick);
        label = Label(obj.transform, value, 21, FontStyle.Bold, Vector2.zero, size, TextAnchor.MiddleCenter, UiTheme.TextPrimary);
        return button;
    }
}
