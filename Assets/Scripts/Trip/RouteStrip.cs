using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;

// The trip at a glance, bottom center: the line from the origin terminal to the destination as
// a bar - the rest stop on it when the line has one, a police checkpoint when one is ahead -
// with the bus sliding along it, the stretch behind filled in, and the road left to the next
// stop over the bus. Built at startup like TripHud; read off TripManager on every peer (the
// line's lengths, so clients don't need the server's leg bookkeeping).
public class RouteStrip : MonoBehaviour
{
    private const float BarWidth = 640f;

    private Font font;
    private CanvasGroup group;
    private RectTransform filled;
    private RectTransform bus;
    private Text busLabel;
    private RectTransform restDot;
    private Text restLabel;
    private RectTransform policeDot;
    private Text originLabel;
    private Text destinationLabel;
    private float shownProgress = -1f; // 0..1, eased toward the trip's
    private float targetProgress;
    private bool visible;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Create()
    {
        GameObject root = new GameObject("RouteStrip");
        DontDestroyOnLoad(root);
        root.AddComponent<RouteStrip>();
    }

    private void Awake()
    {
        font = UiTheme.Font;
        Canvas canvas = gameObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 55;
        CanvasScaler scaler = gameObject.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;
        group = gameObject.AddComponent<CanvasGroup>();
        group.blocksRaycasts = group.interactable = false;
        group.alpha = 0f;

        RectTransform plate = Box(transform, "Plate", new Vector2(0f, 18f), new Vector2(BarWidth + 260f, 76f), UiTheme.Panel, UiTheme.PanelSprite, new Vector2(0.5f, 0f));
        // The bar, its ends at the plate's sides; children are placed from its left end.
        RectTransform bar = Box(plate, "Bar", new Vector2(0f, -12f), new Vector2(BarWidth, 6f), new Color(1f, 1f, 1f, 0.22f), UiTheme.FieldSprite, new Vector2(0.5f, 0.5f));
        filled = Box(bar, "Filled", Vector2.zero, new Vector2(0f, 6f), UiTheme.Accent, UiTheme.FieldSprite, new Vector2(0f, 0.5f));
        filled.anchorMin = filled.anchorMax = new Vector2(0f, 0.5f);

        Dot(bar, 0f, new Color(0.85f, 0.88f, 0.92f));
        Dot(bar, 1f, new Color(0.4f, 1f, 0.5f));
        restDot = Dot(bar, 0.5f, new Color(0.35f, 0.65f, 1f));
        policeDot = Dot(bar, 0.5f, new Color(0.95f, 0.3f, 0.28f));
        policeDot.sizeDelta = new Vector2(10f, 10f);

        originLabel = Label(plate, TextAnchor.MiddleRight, new Vector2(-BarWidth * 0.5f - 16f, -12f), new Vector2(200f, 24f), new Vector2(1f, 0.5f));
        destinationLabel = Label(plate, TextAnchor.MiddleLeft, new Vector2(BarWidth * 0.5f + 16f, -12f), new Vector2(200f, 24f), new Vector2(0f, 0.5f));
        restLabel = Label(restDot, TextAnchor.LowerCenter, new Vector2(0f, 10f), new Vector2(120f, 20f), new Vector2(0.5f, 0f));
        restLabel.text = "Mola";
        restLabel.fontSize = 15;

        // The bus: an amber pill with the distance to the next stop above it.
        bus = Box(bar, "Bus", Vector2.zero, new Vector2(22f, 14f), new Color(1f, 0.79f, 0.29f), UiTheme.ButtonSprite, new Vector2(0.5f, 0.5f));
        bus.anchorMin = bus.anchorMax = new Vector2(0f, 0.5f);
        busLabel = Label(bus, TextAnchor.LowerCenter, new Vector2(0f, 12f), new Vector2(160f, 22f), new Vector2(0.5f, 0f));
        busLabel.fontSize = 16;
    }

    private RectTransform Box(Transform parent, string name, Vector2 position, Vector2 size, Color color, Sprite sprite, Vector2 anchor)
    {
        GameObject obj = new GameObject(name, typeof(RectTransform), typeof(Image));
        obj.transform.SetParent(parent, false);
        RectTransform rect = (RectTransform)obj.transform;
        rect.anchorMin = rect.anchorMax = anchor;
        rect.pivot = anchor == new Vector2(0f, 0.5f) ? new Vector2(0f, 0.5f) : new Vector2(0.5f, anchor.y == 0f ? 0f : 0.5f);
        rect.anchoredPosition = position;
        rect.sizeDelta = size;
        Image image = obj.GetComponent<Image>();
        image.sprite = sprite;
        image.type = Image.Type.Sliced;
        image.color = color;
        image.raycastTarget = false;
        return rect;
    }

    private RectTransform Dot(RectTransform bar, float at, Color color)
    {
        RectTransform dot = Box(bar, "Dot", Vector2.zero, new Vector2(14f, 14f), color, UiTheme.FieldSprite, new Vector2(0f, 0.5f));
        dot.pivot = new Vector2(0.5f, 0.5f);
        dot.anchoredPosition = new Vector2(at * BarWidth, 0f);
        return dot;
    }

    private Text Label(Transform parent, TextAnchor alignment, Vector2 position, Vector2 size, Vector2 pivot)
    {
        GameObject obj = new GameObject("Label", typeof(RectTransform));
        obj.transform.SetParent(parent, false);
        RectTransform rect = (RectTransform)obj.transform;
        rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
        rect.pivot = pivot;
        rect.anchoredPosition = position;
        rect.sizeDelta = size;
        Text text = obj.AddComponent<Text>();
        text.font = font;
        text.fontSize = 17;
        text.alignment = alignment;
        text.horizontalOverflow = HorizontalWrapMode.Overflow;
        text.raycastTarget = false;
        text.color = UiTheme.TextPrimary;
        return text;
    }

    private static string Distance(float meters) => meters >= 1000f ? $"{meters / 1000f:0.0} km" : $"{Mathf.Max(0f, meters):0} m";

    private void Update()
    {
        TripManager trip = TripManager.Instance;
        NetworkManager network = NetworkManager.Singleton;
        bool on = trip != null && trip.IsSpawned && network != null && network.IsListening && !MainMenu.Visible
            && trip.CurrentPhase <= TripManager.Phase.ToDestination;
        group.alpha = Mathf.MoveTowards(group.alpha, on ? 1f : 0f, Time.unscaledDeltaTime * 3f);
        if (!on)
        {
            visible = false;
            return;
        }

        TripManager.Line line = trip.CurrentLine;
        float length = Mathf.Max(1f, line.length);
        float rest = line.restStopAt;
        float toDestination = length - rest;
        float remaining = trip.CurrentPhase switch
        {
            TripManager.Phase.Boarding => length,
            TripManager.Phase.ToRestStop => Mathf.Max(0f, trip.DistanceToStop) + toDestination,
            TripManager.Phase.RestStop => toDestination,
            _ => Mathf.Max(0f, trip.DistanceToStop),
        };
        targetProgress = Mathf.Clamp01(1f - remaining / length);
        if (!visible || shownProgress < 0f)
            shownProgress = targetProgress;
        visible = true;
        shownProgress = Mathf.Lerp(shownProgress, targetProgress, 1f - Mathf.Exp(-4f * Time.unscaledDeltaTime));

        float x = shownProgress * BarWidth;
        bus.anchoredPosition = new Vector2(x, 0f);
        filled.sizeDelta = new Vector2(x, 6f);

        originLabel.text = trip.OriginName.Replace(" Otogarı", "");
        destinationLabel.text = trip.DestinationCity;
        restDot.gameObject.SetActive(rest > 0f);
        if (rest > 0f)
        {
            restDot.anchoredPosition = new Vector2(rest / length * BarWidth, 0f);
            restLabel.color = trip.CurrentPhase > TripManager.Phase.RestStop ? UiTheme.TextMuted : UiTheme.TextPrimary;
        }
        policeDot.gameObject.SetActive(trip.PoliceAhead && trip.PoliceDistance > 0f);
        if (policeDot.gameObject.activeSelf)
            policeDot.anchoredPosition = new Vector2(Mathf.Clamp01(targetProgress + trip.PoliceDistance / length) * BarWidth, 0f);

        busLabel.text = trip.CurrentPhase switch
        {
            TripManager.Phase.Boarding => "Biniş",
            TripManager.Phase.RestStop => "Molada",
            _ => Distance(trip.CurrentPhase == TripManager.Phase.ToRestStop ? remaining - toDestination : remaining),
        };
    }
}
