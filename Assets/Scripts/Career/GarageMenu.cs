using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

// The bus dealer at the terminal (GarageDesk) and the garage behind the trip report: every bus
// in the catalog, worst to best, with what it does - power, top speed, seats, comfort,
// reliability, tank, luggage - its price and the level it's sold from. Buy, put into service,
// sell (for 60%). The host's fleet runs the game; the others can only look. Built at startup.
public class GarageMenu : MonoBehaviour
{
    private static GarageMenu instance;
    public static bool Visible => instance != null && instance.root != null && instance.root.activeSelf;

    private GameObject root;
    private readonly Button[] rows = new Button[BusCatalog.All.Length];
    private readonly Text[] rowLabels = new Text[BusCatalog.All.Length];
    private readonly int[] displayOrder = BusCatalog.DisplayOrder;
    private Text title, blurb, perk, priceText, footer, notice;
    private readonly Image[] bars = new Image[StatCount];
    private readonly Text[] statNames = new Text[StatCount];
    private readonly Text[] statValues = new Text[StatCount];
    private Button buyButton, useButton, sellButton, modButton;
    private Text buyLabel, useLabel, sellLabel;
    private int selected;
    private float noticeUntil;

    private const int StatCount = 11;
    private static readonly string[] StatNames =
    {
        "Motor gücü", "Azami hız", "Koltuk", "Konfor", "Yolcu keyfi", "Dayanıklılık", "Depo / batarya", "Yakıt verimi",
        "Bilet ücreti", "Bahşiş", "Bagaj bölmesi",
    };

    private const float DieselCost = BusCatalog.DieselPer100 * BusCatalog.DieselPrice;

    // The stat's value as shown, and as a number where more is better (for the bar).
    private static (string shown, float value) Stat(BusCatalog.Spec s, int i) => i switch
    {
        0 => ($"{s.horsepower:0} hp", s.horsepower),
        1 => ($"{s.topKmh:0} km/s", s.topKmh),
        2 => ($"{s.seats}", s.seats),
        3 => ($"%{s.comfort * 100f:0}", s.comfort),
        4 => (s.moodPerMinute > 0f ? $"+{s.moodPerMinute:0.#} / dk" : "-", s.moodPerMinute),
        5 => ($"%{s.reliability * 100f:0}", s.reliability),
        // The tank in its own unit, the bar by its range (litres and kWh don't compare).
        6 => ($"{s.tankLiters:0} {s.EnergyUnit}", s.RangeKm),
        // Running cost against a standard diesel's (an electric one's charging is cheaper).
        7 => ($"%{DieselCost / s.CostPer100 * 100f:0}", DieselCost / s.CostPer100),
        8 => ($"%{s.fareFactor * 100f:0}", s.fareFactor),
        9 => ($"%{s.tipFactor * 100f:0}", s.tipFactor),
        _ => ($"{s.bays}", s.bays),
    };

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Create()
    {
        GameObject host = new GameObject("GarageMenu");
        DontDestroyOnLoad(host);
        instance = host.AddComponent<GarageMenu>();
    }

    public static void Open()
    {
        if (instance == null)
            return;
        instance.selected = Fleet.Active;
        instance.root.SetActive(true);
        instance.Refresh();
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
        LocalPlayer()?.SetUiFocusLocked(true);
    }

    public static int ClosedFrame { get; private set; } = -1;

    public static void Close()
    {
        if (instance == null || !Visible)
            return;
        ClosedFrame = Time.frameCount;
        instance.root.SetActive(false);
        LocalPlayer()?.SetUiFocusLocked(false);
        // Back to the report if it's still up, else to the game.
        if (!TripHud.ReportOpen)
        {
            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;
        }
        else
            LocalPlayer()?.SetUiFocusLocked(true);
    }

    private static PlayerController LocalPlayer()
    {
        NetworkManager network = NetworkManager.Singleton;
        return network != null && network.LocalClient != null && network.LocalClient.PlayerObject != null
            ? network.LocalClient.PlayerObject.GetComponent<PlayerController>()
            : null;
    }

    private static bool IsHost => NetworkManager.Singleton == null || !NetworkManager.Singleton.IsListening || NetworkManager.Singleton.IsServer;

    private void Awake()
    {
        Canvas canvas = gameObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 80;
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

        GameObject card = Box(root.transform, "Card", Vector2.zero, new Vector2(1360f, 780f), UiTheme.Background, UiTheme.PanelSprite);
        Label(card.transform, "OTOBÜS GALERİSİ", 36, FontStyle.Bold, new Vector2(0f, 350f), new Vector2(1280f, 50f), TextAnchor.MiddleLeft, UiTheme.TextPrimary);
        footer = Label(card.transform, "", 22, FontStyle.Normal, new Vector2(0f, 352f), new Vector2(1280f, 40f), TextAnchor.MiddleRight, UiTheme.TextMuted);

        // Left: the catalog, cheapest to dearest - the rows closer together the more buses there
        // are, down to the card's bottom.
        float step = Mathf.Min(78f, 620f / Mathf.Max(1, displayOrder.Length - 1));
        for (int rank = 0; rank < displayOrder.Length; rank++)
        {
            int i = displayOrder[rank];
            int index = i;
            GameObject row = Box(card.transform, $"Row{i}", new Vector2(-440f, 270f - rank * step), new Vector2(440f, step - 10f), UiTheme.SurfaceRaised, UiTheme.ButtonSprite);
            Button button = row.AddComponent<Button>();
            button.targetGraphic = row.GetComponent<Image>();
            button.onClick.AddListener(() => { selected = index; Refresh(); });
            rows[i] = button;
            rowLabels[i] = Label(row.transform, "", step < 70f ? 19 : 21, FontStyle.Normal, new Vector2(10f, 0f), new Vector2(400f, step - 14f), TextAnchor.MiddleLeft, UiTheme.TextPrimary);
        }

        // Right: the one picked.
        title = Label(card.transform, "", 32, FontStyle.Bold, new Vector2(200f, 270f), new Vector2(780f, 46f), TextAnchor.MiddleLeft, UiTheme.TextPrimary);
        blurb = Label(card.transform, "", 20, FontStyle.Italic, new Vector2(200f, 215f), new Vector2(780f, 56f), TextAnchor.UpperLeft, UiTheme.TextMuted);
        blurb.horizontalOverflow = HorizontalWrapMode.Wrap;
        perk = Label(card.transform, "", 20, FontStyle.Bold, new Vector2(200f, 168f), new Vector2(780f, 30f), TextAnchor.MiddleLeft, new Color(1f, 0.79f, 0.29f));
        for (int b = 0; b < bars.Length; b++)
        {
            float y = 130f - b * 28f;
            statNames[b] = Label(card.transform, StatNames[b], 19, FontStyle.Normal, new Vector2(-70f, y), new Vector2(240f, 26f), TextAnchor.MiddleLeft, UiTheme.TextMuted);
            statValues[b] = Label(card.transform, "", 19, FontStyle.Bold, new Vector2(130f, y), new Vector2(160f, 26f), TextAnchor.MiddleRight, UiTheme.TextPrimary);
            GameObject track = Box(card.transform, $"Track{b}", new Vector2(400f, y), new Vector2(300f, 12f), new Color(1f, 1f, 1f, 0.12f), UiTheme.FieldSprite);
            GameObject fill = Box(track.transform, "Fill", Vector2.zero, new Vector2(300f, 14f), UiTheme.Accent, UiTheme.FieldSprite);
            RectTransform fillRect = (RectTransform)fill.transform;
            fillRect.anchorMin = fillRect.anchorMax = fillRect.pivot = new Vector2(0f, 0.5f);
            fillRect.anchoredPosition = new Vector2(-150f, 0f);
            fillRect.anchorMin = fillRect.anchorMax = new Vector2(0f, 0.5f);
            fillRect.anchoredPosition = Vector2.zero;
            bars[b] = fill.GetComponent<Image>();
        }
        priceText = Label(card.transform, "", 24, FontStyle.Bold, new Vector2(200f, -188f), new Vector2(780f, 40f), TextAnchor.MiddleLeft, UiTheme.TextPrimary);
        notice = Label(card.transform, "", 20, FontStyle.Normal, new Vector2(200f, -222f), new Vector2(780f, 36f), TextAnchor.MiddleLeft, UiTheme.Warning);

        buyButton = Action(card.transform, new Vector2(-20f, -280f), "Satın al", OnBuy, out buyLabel);
        useButton = Action(card.transform, new Vector2(250f, -280f), "Seferde kullan", OnUse, out useLabel);
        sellButton = Action(card.transform, new Vector2(520f, -280f), "Sat", OnSell, out sellLabel);
        Action(card.transform, new Vector2(520f, -345f), "Kapat", Close, out _).GetComponent<Image>().color = UiTheme.SurfaceRaised;
        Action(card.transform, new Vector2(250f, -345f), "Boya / Logo", () => { Close(); LiveryEditor.Open(); }, out _);
        modButton = Action(card.transform, new Vector2(-20f, -345f), "Modifiye", () =>
        {
            int bus = selected;
            Close();
            ModMenu.Open(bus);
        }, out _);

        // The company: the fleet's wear and service, buses on lines of their own, the uniform.
        Action(card.transform, new Vector2(520f, 300f), "Şirket", () => { Close(); CompanyMenu.Open(); }, out _).GetComponent<Image>().color = UiTheme.SurfaceRaised;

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
    }

    private void Say(string text)
    {
        notice.text = text;
        noticeUntil = Time.unscaledTime + 4f;
    }

    private void Refresh()
    {
        Vehicle bus = Vehicle.ServiceBus;
        int inService = bus != null && bus.IsSpawned ? bus.BusModel : Fleet.Active;
        footer.text = $"Kasa: <b>{CareerProgress.Money:N0} TL</b>   ·   Seviye {CareerProgress.Level}";
        for (int rank = 0; rank < displayOrder.Length; rank++)
        {
            int i = displayOrder[rank];
            BusCatalog.Spec s = BusCatalog.All[i];
            string tag = i == inService ? "<color=#5AC773>SEFERDE</color>"
                : Fleet.Owns(i) ? "<color=#7FB2F0>FİLODA</color>"
                : CareerProgress.Level < s.unlockLevel ? $"<color=#8F96A3>Seviye {s.unlockLevel}</color>"
                : $"<color=#FFC94A>{s.price:N0} TL</color>";
            rowLabels[i].text = $"<b>{rank + 1}. {s.name}</b>   {tag}";
            rows[i].GetComponent<Image>().color = i == selected ? UiTheme.Accent * new Color(1f, 1f, 1f, 1f) : UiTheme.SurfaceRaised;
        }

        BusCatalog.Spec spec = BusCatalog.Get(selected);
        title.text = spec.name;
        blurb.text = spec.blurb;
        perk.text = spec.perk;
        // Against the one in service: green where it's better, red where worse.
        BusCatalog.Spec current = BusCatalog.Get(inService);
        for (int b = 0; b < bars.Length; b++)
        {
            float max = 0.001f;
            foreach (BusCatalog.Spec other in BusCatalog.All)
                max = Mathf.Max(max, Stat(other, b).value);
            var (shown, value) = Stat(spec, b);
            float now = Stat(current, b).value;
            statValues[b].text = shown;
            ((RectTransform)bars[b].transform).sizeDelta = new Vector2(300f * Mathf.Clamp01(value / max), 12f);
            bars[b].color = selected == inService || Mathf.Approximately(value, now) ? UiTheme.Accent
                : value > now ? UiTheme.Success : UiTheme.Danger;
        }

        bool owned = Fleet.Owns(selected);
        float condition = Company.Condition(spec.id);
        priceText.text = owned ? $"Senin.  Durum %{condition * 100f:0} ({Company.ConditionWord(condition)})  ·  Satarsan: {Fleet.ResaleValue(selected):N0} TL" : spec.price == 0 ? "Başlangıç otobüsü" : $"Fiyat: {spec.price:N0} TL   ·   Seviye {spec.unlockLevel}";

        bool host = IsHost;
        buyButton.gameObject.SetActive(!owned);
        buyButton.interactable = host && Fleet.CanBuy(selected, out _);
        buyLabel.text = spec.price > 0 ? $"Satın al" : "Satın al";
        useButton.gameObject.SetActive(owned);
        useButton.interactable = host && selected != inService;
        useLabel.text = selected == inService ? "Seferde" : "Seferde kullan";
        sellButton.gameObject.SetActive(owned);
        modButton.gameObject.SetActive(owned); // its own buses only
        sellButton.interactable = host && Fleet.CanSell(selected, out _);
        sellLabel.text = "Sat";
        if (!host)
            notice.text = "Otobüsleri oyunu kuran oyuncu seçer.";
        else if (!owned && !Fleet.CanBuy(selected, out string why))
            notice.text = why;
        else if (Time.unscaledTime > noticeUntil)
            notice.text = "";
    }

    private void OnBuy()
    {
        if (!Fleet.Buy(selected))
            return;
        GameAudio.Coin();
        PutIntoService(selected, $"{BusCatalog.Get(selected).name} filona katıldı!");
    }

    private void OnUse() => PutIntoService(selected, null);

    private void PutIntoService(int index, string bought)
    {
        Fleet.Use(index);
        TripManager trip = TripManager.Instance;
        if (trip != null && trip.IsSpawned)
        {
            if (trip.CanChangeBus(out string why))
                trip.RequestBus(index);
            else
                Say((bought != null ? bought + " " : "") + "Bir sonraki seferde bu otobüsle çıkacaksın.");
        }
        if (bought != null && Time.unscaledTime > noticeUntil)
            Say(bought);
        Refresh();
    }

    private void OnSell()
    {
        int value = Fleet.ResaleValue(selected);
        if (Fleet.Sell(selected))
            Say($"{BusCatalog.Get(selected).name} {value:N0} TL'ye satıldı.");
        Refresh();
    }

    // --- Building blocks ---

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

    private static Button Action(Transform parent, Vector2 position, string value, UnityEngine.Events.UnityAction onClick, out Text label)
    {
        GameObject obj = Box(parent, value, position, new Vector2(250f, 54f), UiTheme.Accent, UiTheme.ButtonSprite);
        Button button = obj.AddComponent<Button>();
        UiTheme.ApplyButtonStyle(button, obj.GetComponent<Image>());
        button.onClick.AddListener(onClick);
        label = Label(obj.transform, value, 24, FontStyle.Bold, Vector2.zero, new Vector2(250f, 54f), TextAnchor.MiddleCenter, UiTheme.TextPrimary);
        return button;
    }
}
