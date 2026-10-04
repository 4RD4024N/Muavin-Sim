using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

// The garage's Modifiye page (from GarageMenu): one row per BusMods category for the bus picked
// there - browse its options (◀ ▶), see the price or that it's fitted, and fit it (bought the
// first time, free to swap back to after). Browsing shows the option on the bus in service when
// it's that one (a preview: only here, undone on leaving). The host's buses, so only the host
// fits anything. Built at startup.
public class ModMenu : MonoBehaviour
{
    private static ModMenu instance;
    public static bool Visible => instance != null && instance.root != null && instance.root.activeSelf;

    private GameObject root;
    private Text title, footer, notice, detail;
    private readonly Text[] optionLabels = new Text[BusMods.CategoryCount];
    private readonly Text[] stateLabels = new Text[BusMods.CategoryCount];
    private readonly Button[] fitButtons = new Button[BusMods.CategoryCount];
    private readonly Text[] fitLabels = new Text[BusMods.CategoryCount];
    private readonly int[] browsing = new int[BusMods.CategoryCount];
    private int bus;
    private float noticeUntil;

    // The accessory pieces each category needs from the BusModParts model.
    private static string[] PartsFor(BusMods.Category category, int option) => category switch
    {
        BusMods.Category.Visor => new[] { "Mod_SunVisor" },
        BusMods.Category.BullBar => new[] { "Mod_BullBar" },
        BusMods.Category.RoofHorns => new[] { "Mod_RoofHorns" },
        BusMods.Category.MudFlaps => new[] { "Mod_MudFlap" },
        BusMods.Category.Charm => option == 2 ? new[] { "Mod_Tespih" } : new[] { "Mod_Nazar" },
        _ => new string[0],
    };

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Create()
    {
        GameObject host = new GameObject("ModMenu");
        DontDestroyOnLoad(host);
        instance = host.AddComponent<ModMenu>();
    }

    public static void Open(int busIndex)
    {
        if (instance == null)
            return;
        instance.bus = busIndex;
        BusMods.Set set = BusMods.For(busIndex);
        for (int c = 0; c < BusMods.CategoryCount; c++)
            instance.browsing[c] = set[(BusMods.Category)c];
        instance.root.SetActive(true);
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
        ServiceLivery(instance.bus)?.RestoreMods(); // the preview undone
        GarageMenu.Open();
    }

    private static PlayerController LocalPlayer()
    {
        NetworkManager network = NetworkManager.Singleton;
        return network != null && network.LocalClient != null && network.LocalClient.PlayerObject != null
            ? network.LocalClient.PlayerObject.GetComponent<PlayerController>()
            : null;
    }

    private static bool IsHost => NetworkManager.Singleton == null || !NetworkManager.Singleton.IsListening || NetworkManager.Singleton.IsServer;

    // The bus in service's livery, when it's 'busIndex' (the one the preview shows on).
    private static BusLivery ServiceLivery(int busIndex)
    {
        foreach (Vehicle vehicle in Vehicle.All)
        {
            if (vehicle != null && vehicle.isActiveAndEnabled && vehicle.BusModel == busIndex && vehicle.TryGetComponent(out BusLivery livery))
                return livery;
        }
        return null;
    }

    private void Awake()
    {
        Canvas canvas = gameObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 81;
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

        GameObject card = Box(root.transform, "Card", Vector2.zero, new Vector2(1360f, 900f), UiTheme.Background, UiTheme.PanelSprite);
        title = Label(card.transform, "MODİFİYE", 34, FontStyle.Bold, new Vector2(0f, 410f), new Vector2(1280f, 50f), TextAnchor.MiddleLeft, UiTheme.TextPrimary);
        footer = Label(card.transform, "", 22, FontStyle.Normal, new Vector2(0f, 412f), new Vector2(1280f, 40f), TextAnchor.MiddleRight, UiTheme.TextMuted);

        for (int c = 0; c < BusMods.CategoryCount; c++)
        {
            int category = c;
            float y = 345f - c * 56f;
            BusMods.CategoryInfo info = BusMods.Categories[c];
            Label(card.transform, info.name, 21, FontStyle.Bold, new Vector2(-470f, y), new Vector2(300f, 44f), TextAnchor.MiddleLeft, UiTheme.TextPrimary);
            Small(card.transform, new Vector2(-270f, y), "◀", () => Browse(category, -1));
            optionLabels[c] = Label(card.transform, "", 21, FontStyle.Normal, new Vector2(-95f, y), new Vector2(290f, 44f), TextAnchor.MiddleCenter, UiTheme.TextPrimary);
            Small(card.transform, new Vector2(80f, y), "▶", () => Browse(category, 1));
            stateLabels[c] = Label(card.transform, "", 20, FontStyle.Normal, new Vector2(290f, y), new Vector2(330f, 44f), TextAnchor.MiddleLeft, UiTheme.TextMuted);
            fitButtons[c] = Action(card.transform, new Vector2(545f, y), new Vector2(170f, 44f), "Tak", () => Fit(category), out fitLabels[c]);
        }
        detail = Label(card.transform, "", 20, FontStyle.Italic, new Vector2(0f, -340f), new Vector2(1280f, 40f), TextAnchor.MiddleLeft, UiTheme.TextMuted);
        notice = Label(card.transform, "", 20, FontStyle.Normal, new Vector2(0f, -380f), new Vector2(1280f, 36f), TextAnchor.MiddleLeft, UiTheme.Warning);
        Action(card.transform, new Vector2(545f, -405f), new Vector2(170f, 50f), "Geri", Close, out _).GetComponent<Image>().color = UiTheme.SurfaceRaised;

        root.SetActive(false);
        BusMods.Changed += () => { if (Visible) Refresh(); };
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

    private bool PartsAvailable(BusMods.Category category, int option)
    {
        if (!BusMods.Categories[(int)category].accessory || option == 0)
            return true;
        BusLivery livery = null;
        foreach (Vehicle vehicle in Vehicle.All)
        {
            if (vehicle != null && vehicle.TryGetComponent(out livery))
                break;
        }
        if (livery == null)
            return false;
        foreach (string part in PartsFor(category, option))
        {
            if (!livery.HasModPart(part))
                return false;
        }
        return true;
    }

    private void Browse(int category, int step)
    {
        int count = BusMods.Categories[category].options.Length;
        browsing[category] = ((browsing[category] + step) % count + count) % count;
        Preview();
        Refresh();
        BusMods.Option option = BusMods.Categories[category].options[browsing[category]];
        detail.text = $"{BusMods.Categories[category].name}: {option.name}" + (string.IsNullOrEmpty(option.effect) ? "" : $" - {option.effect}");
    }

    // The options being looked at, on the bus in service (when it's this one) - here only.
    private void Preview()
    {
        BusLivery livery = ServiceLivery(bus);
        if (livery == null)
            return;
        var set = new BusMods.Set();
        for (int c = 0; c < BusMods.CategoryCount; c++)
        {
            int option = browsing[c];
            set[(BusMods.Category)c] = PartsAvailable((BusMods.Category)c, option) ? option : 0;
        }
        livery.ShowMods(set);
    }

    private void Fit(int category)
    {
        if (!IsHost)
            return;
        int option = browsing[category];
        if (!PartsAvailable((BusMods.Category)category, option))
        {
            Say("Bu parçanın modeli henüz oyunda yok.");
            return;
        }
        string busId = BusCatalog.Get(bus).id;
        bool bought = !BusMods.Owns(busId, (BusMods.Category)category, option);
        if (!BusMods.Install(bus, (BusMods.Category)category, option, out string why))
        {
            Say(why);
            return;
        }
        if (bought && BusMods.Categories[category].options[option].price > 0)
            GameAudio.Coin();
        Say($"{BusMods.Categories[category].name}: {BusMods.Categories[category].options[option].name} takıldı.");
    }

    private void Say(string text)
    {
        notice.text = text;
        noticeUntil = Time.unscaledTime + 4f;
    }

    private void Refresh()
    {
        BusCatalog.Spec spec = BusCatalog.Get(bus);
        title.text = $"MODİFİYE - {spec.name}";
        footer.text = $"Kasa: <b>{CareerProgress.Money:N0} TL</b>";
        BusMods.Set fitted = BusMods.For(bus);
        bool host = IsHost;
        for (int c = 0; c < BusMods.CategoryCount; c++)
        {
            var category = (BusMods.Category)c;
            BusMods.CategoryInfo info = BusMods.Categories[c];
            int option = browsing[c];
            optionLabels[c].text = info.options[option].name;
            bool isFitted = fitted[category] == option;
            bool owned = BusMods.Owns(spec.id, category, option);
            bool available = PartsAvailable(category, option);
            stateLabels[c].text = !available ? "<color=#8F96A3>model bekleniyor</color>"
                : isFitted ? "<color=#5AC773>TAKILI</color>"
                : owned ? "<color=#7FB2F0>alındı - ücretsiz tak</color>"
                : $"<color=#FFC94A>{info.options[option].price:N0} TL</color>";
            fitButtons[c].interactable = host && available && !isFitted;
            fitLabels[c].text = isFitted ? "Takılı" : owned ? "Tak" : "Satın al";
        }
        if (!host)
            notice.text = "Modifiyeyi oyunu kuran oyuncu yapar.";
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

    private static void Small(Transform parent, Vector2 position, string value, UnityEngine.Events.UnityAction onClick)
    {
        GameObject obj = Box(parent, value, position, new Vector2(48f, 44f), UiTheme.SurfaceRaised, UiTheme.ButtonSprite);
        Button button = obj.AddComponent<Button>();
        UiTheme.ApplyButtonStyle(button, obj.GetComponent<Image>());
        button.onClick.AddListener(onClick);
        Label(obj.transform, value, 22, FontStyle.Bold, Vector2.zero, new Vector2(48f, 44f), TextAnchor.MiddleCenter, UiTheme.TextPrimary);
    }
}
