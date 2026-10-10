using UnityEngine;
using UnityEngine.UI;

// Bottom-right dashboard while the local player drives: speed (red over the limit), engine
// rpm (with a bar that turns red toward the governor), the gear, the speed limit and cruise
// control. Builds itself at startup, like SatisfactionHud.
public class VehicleHud : MonoBehaviour
{
    private GameObject panel;
    private Text speedText;
    private Text detailText;
    private Text handbrakeText;
    private Text tachographText;
    private RectTransform rpmFill;
    private Image rpmFillImage;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Create()
    {
        GameObject root = new GameObject("VehicleHud");
        DontDestroyOnLoad(root);
        root.AddComponent<VehicleHud>();
    }

    private void Awake()
    {
        Canvas canvas = gameObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 50;
        CanvasScaler scaler = gameObject.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);

        Font font = UiTheme.Font;

        panel = new GameObject("Dashboard", typeof(RectTransform), typeof(Image));
        panel.transform.SetParent(transform, false);
        RectTransform panelRect = (RectTransform)panel.transform;
        panelRect.anchorMin = panelRect.anchorMax = panelRect.pivot = new Vector2(1f, 0f);
        panelRect.anchoredPosition = new Vector2(-30f, 30f);
        panelRect.sizeDelta = new Vector2(340f, 236f);
        Image panelImage = panel.GetComponent<Image>();
        panelImage.color = new Color(0f, 0f, 0f, 0.55f);
        panelImage.raycastTarget = false;

        speedText = CreateText(panelRect, font, 64, TextAnchor.UpperRight, new Vector2(-20f, -10f), new Vector2(280f, 70f));
        detailText = CreateText(panelRect, font, 26, TextAnchor.UpperRight, new Vector2(-20f, -82f), new Vector2(300f, 70f));
        tachographText = CreateText(panelRect, font, 18, TextAnchor.UpperRight, new Vector2(-20f, -150f), new Vector2(320f, 44f));
        Text hint = CreateText(panelRect, font, 16, TextAnchor.LowerRight, new Vector2(0f, 26f), new Vector2(520f, 24f));
        hint.text = "Shift/Ctrl: vites   Z/X: sinyal   K: korna   Tekerlek: retarder   C: sabitleyici   Sol tık: paneldeki tuşlar (kapı, el freni, dörtlü...)   H: yardım";
        hint.color = new Color(1f, 1f, 1f, 0.7f);

        handbrakeText = CreateText(panelRect, font, 22, TextAnchor.LowerRight, new Vector2(0f, 56f), new Vector2(520f, 30f));
        handbrakeText.text = "<b>(P) EL FRENİ</b>";
        handbrakeText.color = new Color(0.95f, 0.3f, 0.25f);

        // Rpm bar along the bottom.
        GameObject barBack = new GameObject("RpmBar", typeof(RectTransform), typeof(Image));
        barBack.transform.SetParent(panelRect, false);
        RectTransform backRect = (RectTransform)barBack.transform;
        backRect.anchorMin = new Vector2(0f, 0f);
        backRect.anchorMax = new Vector2(1f, 0f);
        backRect.pivot = new Vector2(0.5f, 0f);
        backRect.offsetMin = new Vector2(20f, 18f);
        backRect.offsetMax = new Vector2(-20f, 34f);
        barBack.GetComponent<Image>().color = new Color(1f, 1f, 1f, 0.15f);
        barBack.GetComponent<Image>().raycastTarget = false;

        GameObject fill = new GameObject("Fill", typeof(RectTransform), typeof(Image));
        fill.transform.SetParent(backRect, false);
        rpmFill = (RectTransform)fill.transform;
        rpmFill.anchorMin = Vector2.zero;
        rpmFill.anchorMax = new Vector2(0f, 1f);
        rpmFill.offsetMin = rpmFill.offsetMax = Vector2.zero;
        rpmFillImage = fill.GetComponent<Image>();
        rpmFillImage.raycastTarget = false;

        panel.SetActive(false);
    }

    // Blinking arrows for the turn signals (and both for the hazards).
    // The dash's lamps worth a line: the engine off, no headlamps in the dark, the fog lamps,
    // ASR / ESP off or stepping in, a misted or dirty windscreen.
    private static string DashWarnings(Vehicle vehicle)
    {
        string text = "";
        bool blink = Mathf.Repeat(Time.time, 0.8f) < 0.4f;
        Vehicle.CabinSettings settings = vehicle.Cabin;
        if (!vehicle.EngineRunning)
            text += "<color=#F25A4B>MOTOR KAPALI (MARŞ)</color>   ";
        WorldEnvironment world = WorldEnvironment.Instance;
        BusExteriorLights lights = vehicle.GetComponent<BusExteriorLights>();
        if (vehicle.EngineRunning && world != null && world.Darkness > 0.45f && lights != null && !lights.HeadlampsOn)
            text += "<color=#F2D24B>FARLAR KAPALI!</color>   ";
        if (settings.Lights != Vehicle.CabinSettings.LightsOff && (settings.FogFront || settings.FogRear))
            text += "<color=#7CE07C>SİS</color>   ";
        if (settings.AsrOff)
            text += "<color=#F2B04B>ASR KAPALI</color>   ";
        else if (vehicle.AsrIntervening && blink)
            text += "<color=#F2B04B>ASR</color>   ";
        if (settings.EspOff)
            text += "<color=#F2B04B>ESP KAPALI</color>   ";
        else if (vehicle.EspIntervening && blink)
            text += "<color=#F2B04B>ESP</color>   ";
        WindscreenFilm film = vehicle.GetComponent<WindscreenFilm>();
        if (film != null && film.Fog > 0.45f)
            text += "<color=#BFD8FF>CAM BUĞULU (BUĞU)</color>   ";
        if (film != null && film.Dirt > 0.45f)
            text += "<color=#D8C39A>CAM KİRLİ (FISKİYE / MOLADA FIRÇA)</color>   ";
        return text;
    }

    private static string SignalStatus(Vehicle vehicle)
    {
        Vehicle.Signal signal = vehicle.CurrentSignal;
        if (signal == Vehicle.Signal.Off)
            return "";
        bool lit = Mathf.Repeat(Time.time * 1.5f, 1f) < 0.5f;
        string left = signal == Vehicle.Signal.Left || signal == Vehicle.Signal.Hazard ? (lit ? "<color=#5CFF6A>«</color>" : "<color=#2A4A2E>«</color>") : "  ";
        string right = signal == Vehicle.Signal.Right || signal == Vehicle.Signal.Hazard ? (lit ? "<color=#5CFF6A>»</color>" : "<color=#2A4A2E>»</color>") : "  ";
        return $"<size=30>{left} {right}</size>   ";
    }

    // The tank (or battery), and what it's burning right now.
    private static string FuelStatus(BusFuel fuel)
    {
        if (fuel == null || !fuel.IsSpawned)
            return "";
        bool electric = fuel.Electric;
        if (fuel.DeliveryComing)
            return $"   <size=16><color=#7CC8FF>{(electric ? "Mobil şarj" : "Yakıt yardımı")} yolda: {fuel.FillSecondsLeft:0} sn</color></size>";
        if (fuel.Empty)
            return electric ? "   <color=#F25A4B><b>BATARYA BİTTİ</b> - L: mobil şarj</color>" : "   <color=#F25A4B><b>YAKIT BİTTİ</b> - L: yakıt yardımı</color>";
        float share = fuel.Share;
        string color = share < 0.15f ? "#F25A4B" : share < 0.3f ? "#F2D24B" : "#FFFFFF";
        float per100 = fuel.LitersPer100;
        string use = fuel.Regenerating ? " <color=#5AC773>rejeneratif fren</color>"
            : per100 > 0f ? $" {per100:0} {fuel.Unit}/100km" : "";
        string filling = fuel.Filling ? $" <color=#7CC8FF>{(electric ? "şarj oluyor" : "dolduruluyor")}</color>" : "";
        return $"   <size=16><color={color}>{(electric ? "Batarya" : "Yakıt")} %{share * 100f:0} ({fuel.Liters:0} {fuel.Unit})</color>{use}{filling}</size>";
    }

    // The time of day and the weather (WorldEnvironment).
    private static string ClockStatus()
    {
        WorldEnvironment world = WorldEnvironment.Instance;
        if (world == null || !world.IsSpawned)
            return "";
        return $"<b>{world.ClockText}</b> {WorldEnvironment.WeatherName(world.CurrentWeather)}   ";
    }

    // The check-engine light: red stopped, amber weak, otherwise how worn it is.
    private static string EngineStatus(BusEngine engine)
    {
        if (engine == null || !engine.IsSpawned)
            return "";
        return engine.CurrentFault switch
        {
            BusEngine.Fault.Stalled => "   <color=#F25A4B><b>MOTOR</b></color>",
            BusEngine.Fault.LowPower => "   <color=#F2D24B><b>MOTOR</b></color>",
            _ => $"   <size=16><color={(engine.Health < 0.35f ? "#F2D24B" : "#FFFFFF")}>Motor %{engine.Health * 100f:0}</color></size>",
        };
    }

    // The tires: a burst one in red (the speed is capped), otherwise the most worn one.
    private static string TireStatus(TireSystem tires)
    {
        if (tires == null || !tires.IsSpawned)
            return "";
        if (tires.AnyFlat)
            return "   <color=#F25A4B><b>LASTİK PATLAK</b> (L)</color>";
        float worst = tires.WorstWear;
        string color = worst > 0.6f ? "#F25A4B" : worst > 0.35f ? "#F2D24B" : "#FFFFFF";
        return $"   <size=16><color={color}>Lastik %{worst * 100f:0}</color></size>";
    }

    // Driving time since the last break against the 4.5 h limit (yellow in its last half hour,
    // red past it), and today's driving against 9 h.
    private static string TachographLine(Tachograph tachograph)
    {
        if (tachograph == null)
            return "";
        float left = tachograph.ContinuousLimitHours - tachograph.ContinuousHours;
        string color = left < 0f ? "#F25A4B" : left < 0.5f ? "#F2D24B" : "#FFFFFF";
        string driving = $"<color={color}>Sürüş {Tachograph.Clock(tachograph.ContinuousHours)}/{Tachograph.Clock(tachograph.ContinuousLimitHours)}</color>";
        string rest = tachograph.CurrentMode == Tachograph.Mode.Rest
            ? $"   <color=#7CE07C>Mola {tachograph.BreakRunMinutes:0}/{tachograph.BreakNeededMinutes:0} dk</color>"
            : "";
        return $"Takograf: {driving}{rest}\n<size=16>Günlük {Tachograph.Clock(tachograph.DailyHours)}/{Tachograph.Clock(tachograph.DailyLimitHours)}</size>";
    }

    private static Text CreateText(RectTransform parent, Font font, int size, TextAnchor anchor, Vector2 position, Vector2 box)
    {
        GameObject obj = new GameObject("Text", typeof(RectTransform));
        obj.transform.SetParent(parent, false);
        RectTransform rect = (RectTransform)obj.transform;
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(1f, 1f);
        rect.anchoredPosition = position;
        rect.sizeDelta = box;
        Text text = obj.AddComponent<Text>();
        text.font = font;
        text.fontSize = size;
        text.alignment = anchor;
        text.supportRichText = true;
        text.raycastTarget = false;
        text.color = Color.white;
        return text;
    }

    private void Update()
    {
        Vehicle vehicle = null;
        foreach (Vehicle candidate in Vehicle.All)
        {
            if (candidate != null && candidate.IsDrivenByLocalPlayer)
            {
                vehicle = candidate;
                break;
            }
        }

        if (vehicle == null)
        {
            if (panel.activeSelf)
                panel.SetActive(false);
            return;
        }
        if (!panel.activeSelf)
            panel.SetActive(true);

        float kmh = Mathf.Abs(vehicle.ForwardSpeed) * 3.6f;
        float limit = TripManager.SpeedLimitKmh;
        string speedColor = kmh > limit + 5f ? "#F25A4B" : kmh > limit ? "#F2D24B" : "#FFFFFF";
        speedText.text = $"<color={speedColor}>{kmh:0}</color><size=28> km/h</size>";

        // Warnings row: the signals, handbrake, open doors (the interlock holds the bus), the load.
        string warnings = SignalStatus(vehicle);
        if (vehicle.Handbrake)
            warnings += "(P) EL FRENİ   ";
        if (vehicle.FrontDoorOpen)
            warnings += "ÖN KAPI AÇIK   ";
        if (vehicle.RearDoorOpen && vehicle.GetComponent<BusInterior>() is BusInterior cabin && cabin.HasRearDoor)
            warnings += "ARKA KAPI AÇIK   ";
        warnings += DashWarnings(vehicle);
        warnings += $"<color=#FFFFFF><size=18>Yük: {vehicle.TotalMass / 1000f:0.0} t</size></color>";
        handbrakeText.text = $"<b>{warnings}</b>";

        float rpm = vehicle.EngineRpm;
        string gear = vehicle.GearLabel == "R" || vehicle.GearLabel == "N" ? vehicle.GearLabel : $"{vehicle.GearModeLabel} {vehicle.GearLabel}";
        string limitLine = $"Sınır <b>{limit:0}</b>";
        if (TripManager.Instance != null && TripManager.Instance.RadarAhead)
            limitLine = $"<color=#F2D24B>RADAR</color>   " + limitLine;
        if (vehicle.CruiseSpeed > 0f)
            limitLine = $"<color=#7CC8FF>Sabit {vehicle.CruiseSpeed * 3.6f:0}</color>   " + limitLine;
        if (vehicle.RetarderStage > 0)
            limitLine = (vehicle.RetarderEngaged
                ? $"<color=#F2B04B>Retarder {vehicle.RetarderStage}/{vehicle.RetarderStages}</color>   "
                : $"<color=#8A8A8A>Retarder {vehicle.RetarderStage} (gazda bekliyor)</color>   ") + limitLine;
        detailText.text = $"{rpm:0} rpm   <b>Vites: {gear}</b>\n<size=20>{limitLine}</size>";

        tachographText.text = ClockStatus() + TachographLine(vehicle.GetComponent<Tachograph>()) + TireStatus(vehicle.GetComponent<TireSystem>())
                              + EngineStatus(vehicle.GetComponent<BusEngine>()) + FuelStatus(vehicle.GetComponent<BusFuel>());

        float fraction = Mathf.Clamp01(rpm / Mathf.Max(1f, vehicle.RedlineRpm));
        rpmFill.anchorMax = new Vector2(fraction, 1f);
        rpmFillImage.color = fraction < 0.75f ? new Color(0.4f, 0.85f, 0.4f)
            : fraction < 0.92f ? new Color(0.95f, 0.8f, 0.3f)
            : new Color(0.95f, 0.3f, 0.25f);
    }
}
