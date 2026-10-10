using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

// The paint shop (from the garage): the bus's paint - the model's own or a colour of the
// company's (hue, saturation, brightness, or a ready one) - and its logo: a shape, the colours
// of its letters and its background, and up to three letters. Changes show on the bus at once
// (on this machine); Kaydet keeps them with the career and, for the host, puts them on the bus
// for everyone. Vazgeç (or ESC) puts the bus back as it was. Built at startup.
public class LiveryEditor : MonoBehaviour
{
    private static LiveryEditor instance;
    public static bool Visible => instance != null && instance.root != null && instance.root.activeSelf;
    // The frame it was closed in (the ESC that closed it doesn't also open the settings).
    public static int ClosedFrame { get; private set; } = -1;

    private static readonly Color[] Swatches =
    {
        new Color(0.95f, 0.95f, 0.95f), new Color(0.72f, 0.73f, 0.75f), new Color(0.25f, 0.26f, 0.28f), new Color(0.06f, 0.06f, 0.07f),
        new Color(0.80f, 0.10f, 0.09f), new Color(0.95f, 0.45f, 0.08f), new Color(0.98f, 0.80f, 0.10f), new Color(0.20f, 0.55f, 0.22f),
        new Color(0.08f, 0.45f, 0.42f), new Color(0.12f, 0.35f, 0.75f), new Color(0.07f, 0.12f, 0.35f), new Color(0.45f, 0.15f, 0.55f),
    };
    private static readonly string[] ShapeNames = { "Yok", "Daire", "Kare", "Kalkan", "Yıldız", "Altıgen", "Elmas" };

    private GameObject root;
    private LiveryStyle.Style editing;
    private Slider hue, saturation, brightness;
    private Button ownPaintButton, customPaintButton;
    private readonly Button[] shapeButtons = new Button[ShapeNames.Length];
    private InputField lettersField;
    private RawImage badgePreview;
    private Text badgeLetters, notice;
    private Image paintPreview;
    private bool refreshing;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Create()
    {
        GameObject host = new GameObject("LiveryEditor");
        DontDestroyOnLoad(host);
        instance = host.AddComponent<LiveryEditor>();
    }

    public static void Open()
    {
        if (instance == null)
            return;
        instance.editing = LiveryStyle.Current;
        instance.notice.text = "";
        instance.root.SetActive(true);
        instance.Refresh();
    }

    private void Awake()
    {
        Canvas canvas = gameObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 81; // over the garage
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
        Transform card = Box(root.transform, "Card", Vector2.zero, new Vector2(1180f, 760f), UiTheme.Background, UiTheme.PanelSprite).transform;
        Label(card, "BOYA VE LOGO", 34, FontStyle.Bold, new Vector2(0f, 340f), new Vector2(1100f, 50f), TextAnchor.MiddleLeft);

        // Left: the paint.
        Label(card, "Otobüs boyası", 24, FontStyle.Bold, new Vector2(-300f, 280f), new Vector2(480f, 36f), TextAnchor.MiddleLeft);
        ownPaintButton = MakeButton(card, new Vector2(-420f, 230f), new Vector2(230f, 50f), "Modelin boyası", () => { editing.customPaint = false; Changed(); });
        customPaintButton = MakeButton(card, new Vector2(-180f, 230f), new Vector2(230f, 50f), "Özel renk", () => { editing.customPaint = true; Changed(); });
        hue = SliderRow(card, "Renk tonu", 160f);
        saturation = SliderRow(card, "Doygunluk", 105f);
        brightness = SliderRow(card, "Parlaklık", 50f);
        SwatchGrid(card, new Vector2(-300f, -40f), color =>
        {
            editing.customPaint = true;
            editing.paint = color;
            Changed();
        });
        paintPreview = Box(card, "PaintPreview", new Vector2(-300f, -170f), new Vector2(470f, 70f), Color.white, UiTheme.FieldSprite).GetComponent<Image>();

        // Right: the logo.
        Label(card, "Logo", 24, FontStyle.Bold, new Vector2(280f, 280f), new Vector2(480f, 36f), TextAnchor.MiddleLeft);
        for (int i = 0; i < ShapeNames.Length; i++)
        {
            int shape = i;
            shapeButtons[i] = MakeButton(card, new Vector2(110f + (i % 4) * 128f, 230f - (i / 4) * 58f), new Vector2(120f, 48f), ShapeNames[i],
                () => { editing.shape = (LiveryStyle.Shape)shape; Changed(); });
        }
        Label(card, "Harf rengi", 19, FontStyle.Normal, new Vector2(280f, 115f), new Vector2(480f, 26f), TextAnchor.MiddleLeft);
        SwatchGrid(card, new Vector2(280f, 60f), color => { editing.logoColor = color; Changed(); });
        Label(card, "Zemin rengi", 19, FontStyle.Normal, new Vector2(280f, -12f), new Vector2(480f, 26f), TextAnchor.MiddleLeft);
        SwatchGrid(card, new Vector2(280f, -67f), color => { editing.logoBack = color; Changed(); });
        Label(card, "Harfler (en çok 3)", 19, FontStyle.Normal, new Vector2(200f, -140f), new Vector2(320f, 26f), TextAnchor.MiddleLeft);
        lettersField = Field(card, new Vector2(200f, -185f), new Vector2(320f, 50f));
        lettersField.characterLimit = 3;
        lettersField.onValueChanged.AddListener(value =>
        {
            if (refreshing)
                return;
            editing.letters = value;
            Changed();
        });
        badgePreview = new GameObject("Badge", typeof(RectTransform), typeof(RawImage)).GetComponent<RawImage>();
        badgePreview.transform.SetParent(card, false);
        ((RectTransform)badgePreview.transform).anchoredPosition = new Vector2(450f, -165f);
        ((RectTransform)badgePreview.transform).sizeDelta = new Vector2(150f, 150f);
        badgeLetters = Label(badgePreview.transform, "", 52, FontStyle.Bold, Vector2.zero, new Vector2(150f, 150f), TextAnchor.MiddleCenter);

        notice = Label(card, "", 20, FontStyle.Normal, new Vector2(0f, -268f), new Vector2(1100f, 30f), TextAnchor.MiddleCenter);
        notice.color = UiTheme.Warning;
        MakeButton(card, new Vector2(330f, -325f), new Vector2(240f, 56f), "Kaydet", OnSave);
        MakeButton(card, new Vector2(80f, -325f), new Vector2(220f, 56f), "Vazgeç", Close).GetComponent<Image>().color = UiTheme.SurfaceRaised;

        root.SetActive(false);
    }

    private void Update()
    {
        if (Visible && Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame && !UiFocus.Typing)
            Close();
    }

    // The sliders and the fields from 'editing', and the preview on the bus.
    private void Refresh()
    {
        refreshing = true;
        Color.RGBToHSV(editing.paint, out float h, out float s, out float v);
        hue.SetValueWithoutNotify(h);
        saturation.SetValueWithoutNotify(s);
        brightness.SetValueWithoutNotify(v);
        lettersField.SetTextWithoutNotify(LiveryStyle.Clean(editing.letters));
        refreshing = false;

        ownPaintButton.GetComponent<Image>().color = editing.customPaint ? UiTheme.SurfaceRaised : UiTheme.Accent;
        customPaintButton.GetComponent<Image>().color = editing.customPaint ? UiTheme.Accent : UiTheme.SurfaceRaised;
        for (int i = 0; i < shapeButtons.Length; i++)
            shapeButtons[i].GetComponent<Image>().color = (int)editing.shape == i ? UiTheme.Accent : UiTheme.SurfaceRaised;
        paintPreview.color = editing.customPaint ? editing.paint : new Color(1f, 1f, 1f, 0.15f);
        bool badge = editing.shape != LiveryStyle.Shape.None;
        badgePreview.enabled = badge;
        badgePreview.texture = badge ? LiveryStyle.Badge(editing.shape, editing.logoBack, editing.logoColor) : null;
        badgeLetters.text = badge ? LiveryStyle.Clean(editing.letters) : "";
        badgeLetters.color = editing.logoColor;
        foreach (BusLivery livery in FindObjectsByType<BusLivery>())
            livery.ShowStyle(editing);
    }

    private void Changed() => Refresh();

    private void OnSlider()
    {
        if (refreshing)
            return;
        editing.customPaint = true;
        editing.paint = Color.HSVToRGB(hue.value, saturation.value, brightness.value);
        Refresh();
    }

    private void OnSave()
    {
        editing.letters = LiveryStyle.Clean(editing.letters);
        LiveryStyle.Save(editing);
        NetworkManager network = NetworkManager.Singleton;
        bool inGame = network != null && network.IsListening;
        if (!inGame || network.IsServer)
        {
            foreach (BusLivery livery in FindObjectsByType<BusLivery>())
            {
                if (livery.IsSpawned)
                    livery.ServerSetStyle(editing);
                else
                    livery.ShowStyle(editing);
            }
            TripHud.Toast("Boya ve logo kaydedildi.", WorldIcons.Kind.Success);
            root.SetActive(false);
            return;
        }
        // A guest: on the bus for everyone too (and kept for the games they host).
        foreach (BusLivery livery in FindObjectsByType<BusLivery>())
        {
            if (livery.IsSpawned)
                livery.RequestStyle(editing);
            else
                livery.ShowStyle(editing);
        }
        TripHud.Toast("Boya ve logo kaydedildi - herkeste görünür.", WorldIcons.Kind.Success);
        root.SetActive(false);
    }

    private void Close()
    {
        foreach (BusLivery livery in FindObjectsByType<BusLivery>())
            livery.RestoreStyle();
        root.SetActive(false);
        ClosedFrame = Time.frameCount;
    }

    // --- Building ---

    private Slider SliderRow(Transform card, string name, float y)
    {
        Label(card, name, 19, FontStyle.Normal, new Vector2(-440f, y), new Vector2(160f, 30f), TextAnchor.MiddleLeft);
        var holder = new GameObject(name, typeof(RectTransform));
        holder.transform.SetParent(card, false);
        RectTransform rect = (RectTransform)holder.transform;
        rect.anchoredPosition = new Vector2(-230f, y);
        rect.sizeDelta = new Vector2(300f, 24f);
        GameObject track = Box(holder.transform, "Background", Vector2.zero, new Vector2(300f, 10f), new Color(1f, 1f, 1f, 0.15f), UiTheme.FieldSprite);
        ((RectTransform)track.transform).anchorMin = new Vector2(0f, 0.5f);
        ((RectTransform)track.transform).anchorMax = new Vector2(1f, 0.5f);
        ((RectTransform)track.transform).sizeDelta = new Vector2(0f, 10f);
        var handleArea = new GameObject("Handle Slide Area", typeof(RectTransform));
        handleArea.transform.SetParent(holder.transform, false);
        RectTransform areaRect = (RectTransform)handleArea.transform;
        areaRect.anchorMin = Vector2.zero;
        areaRect.anchorMax = Vector2.one;
        areaRect.offsetMin = new Vector2(10f, 0f);
        areaRect.offsetMax = new Vector2(-10f, 0f);
        GameObject handle = Box(handleArea.transform, "Handle", Vector2.zero, new Vector2(20f, 28f), UiTheme.Accent, UiTheme.ButtonSprite);
        Slider slider = holder.AddComponent<Slider>();
        slider.handleRect = (RectTransform)handle.transform;
        slider.targetGraphic = handle.GetComponent<Image>();
        slider.minValue = 0f;
        slider.maxValue = 1f;
        slider.onValueChanged.AddListener(_ => OnSlider());
        return slider;
    }

    private void SwatchGrid(Transform card, Vector2 center, System.Action<Color> picked)
    {
        for (int i = 0; i < Swatches.Length; i++)
        {
            Color color = Swatches[i];
            Vector2 at = center + new Vector2((i % 6 - 2.5f) * 76f, i < 6 ? 22f : -22f);
            GameObject swatch = Box(card, "Swatch", at, new Vector2(66f, 36f), color, UiTheme.FieldSprite);
            Button button = swatch.AddComponent<Button>();
            button.targetGraphic = swatch.GetComponent<Image>();
            button.onClick.AddListener(() => picked(color));
        }
    }

    private static GameObject Box(Transform parent, string name, Vector2 position, Vector2 size, Color color, Sprite sprite)
    {
        var box = new GameObject(name, typeof(RectTransform), typeof(Image));
        box.transform.SetParent(parent, false);
        RectTransform rect = (RectTransform)box.transform;
        rect.anchoredPosition = position;
        rect.sizeDelta = size;
        Image image = box.GetComponent<Image>();
        image.color = color;
        if (sprite != null)
        {
            image.sprite = sprite;
            image.type = Image.Type.Sliced;
        }
        return box;
    }

    private static Text Label(Transform parent, string value, int size, FontStyle style, Vector2 position, Vector2 box, TextAnchor anchor)
    {
        var holder = new GameObject("Label", typeof(RectTransform), typeof(Text));
        holder.transform.SetParent(parent, false);
        RectTransform rect = (RectTransform)holder.transform;
        rect.anchoredPosition = position;
        rect.sizeDelta = box;
        Text text = holder.GetComponent<Text>();
        text.font = UiTheme.Font;
        text.fontSize = size;
        text.fontStyle = style;
        text.alignment = anchor;
        text.color = UiTheme.TextPrimary;
        text.text = value;
        text.raycastTarget = false;
        return text;
    }

    private static Button MakeButton(Transform parent, Vector2 position, Vector2 size, string value, UnityEngine.Events.UnityAction onClick)
    {
        GameObject box = Box(parent, value, position, size, UiTheme.Accent, UiTheme.ButtonSprite);
        Button button = box.AddComponent<Button>();
        button.targetGraphic = box.GetComponent<Image>();
        button.onClick.AddListener(onClick);
        Label(box.transform, value, 20, FontStyle.Bold, Vector2.zero, size, TextAnchor.MiddleCenter);
        return button;
    }

    private static InputField Field(Transform parent, Vector2 position, Vector2 size)
    {
        GameObject box = Box(parent, "Letters", position, size, UiTheme.SurfaceRaised, UiTheme.FieldSprite);
        Text text = Label(box.transform, "", 24, FontStyle.Bold, Vector2.zero, size - new Vector2(16f, 8f), TextAnchor.MiddleLeft);
        text.supportRichText = false;
        Text placeholder = Label(box.transform, "ör. AT", 22, FontStyle.Italic, Vector2.zero, size - new Vector2(16f, 8f), TextAnchor.MiddleLeft);
        placeholder.color = UiTheme.TextMuted;
        InputField field = box.AddComponent<InputField>();
        field.targetGraphic = box.GetComponent<Image>();
        field.textComponent = text;
        field.placeholder = placeholder;
        return field;
    }
}
