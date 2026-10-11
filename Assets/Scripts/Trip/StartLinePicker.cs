using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

// Before a game is hosted (from the title screen or the lobby - a game of one's own, a LAN
// room, a Steam room): which line the first trip runs - every line under its route, a click (or
// its number key) picks it, Enter the one picked last time; Esc or "Vazgeç" goes back. Every line
// can be picked, the locked ones too (marked with their level): starting right on the line to
// test saves the drive there. Asked before the game starts, over the menus on a screen of its
// own - nobody is spawned standing about behind it; TripManager starts the first trip on it
// (TakeChosen). While it's up the game's input is off (UiFocus).
public class StartLinePicker : MonoBehaviour
{
    private const string LastKey = "StartLinePicker.Last";

    private static StartLinePicker instance;
    private static int? chosen;
    private GameObject panel;
    private TripManager trip;
    private System.Action onPicked;

    public static bool Visible => instance != null && instance.panel != null && instance.panel.activeSelf;

    // Asked, then 'picked' runs (the game hosted) - or nothing, if it's backed out of. With no
    // lines to choose from (an old scene), straight on.
    public static void Ask(System.Action picked)
    {
        TripManager manager = FindAnyObjectByType<TripManager>(FindObjectsInactive.Include);
        if (manager == null || manager.Lines == null || manager.Lines.Length == 0)
        {
            picked?.Invoke();
            return;
        }
        if (instance == null)
        {
            GameObject root = new GameObject("StartLinePicker");
            DontDestroyOnLoad(root);
            instance = root.AddComponent<StartLinePicker>();
            instance.BuildCanvas();
        }
        instance.trip = manager;
        instance.onPicked = picked;
        instance.BuildPanel();
        instance.panel.SetActive(true);
    }

    // TripManager, starting the game's first trip: the line picked for it (once), if any.
    public static int? TakeChosen()
    {
        int? line = chosen;
        chosen = null;
        return line;
    }

    public static void Hide()
    {
        if (instance != null && instance.panel != null)
            instance.panel.SetActive(false);
    }

    private void Update()
    {
        if (!Visible)
            return;
        Keyboard keyboard = Keyboard.current;
        if (keyboard == null)
            return;
        if (keyboard.escapeKey.wasPressedThisFrame)
        {
            Hide();
            return;
        }
        if (keyboard.enterKey.wasPressedThisFrame || keyboard.numpadEnterKey.wasPressedThisFrame)
        {
            Pick(Mathf.Clamp(PlayerPrefs.GetInt(LastKey, 0), 0, trip.Lines.Length - 1));
            return;
        }
        for (int i = 0; i < Mathf.Min(9, trip.Lines.Length); i++)
        {
            if (keyboard[Key.Digit1 + i].wasPressedThisFrame || keyboard[Key.Numpad1 + i].wasPressedThisFrame)
            {
                Pick(i);
                return;
            }
        }
    }

    private void Pick(int line)
    {
        PlayerPrefs.SetInt(LastKey, line);
        PlayerPrefs.Save();
        chosen = line;
        Hide();
        System.Action then = onPicked;
        onPicked = null;
        then?.Invoke();
    }

    private void BuildCanvas()
    {
        Canvas canvas = gameObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 30; // over the title screen and the lobby, under the loading screen
        CanvasScaler scaler = gameObject.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;
        gameObject.AddComponent<GraphicRaycaster>();
    }

    private void BuildPanel()
    {
        if (panel != null)
            Destroy(panel);
        TripManager.Line[] lines = trip.Lines;
        int last = PlayerPrefs.GetInt(LastKey, 0);

        panel = Box("StartLines", transform, Vector2.zero, Vector2.one, new Color(0.03f, 0.04f, 0.06f, 1f)); // a screen of its own
        const float Width = 760f, RowHeight = 50f, HeadingHeight = 40f;
        int routes = 0, route = int.MinValue;
        foreach (TripManager.Line line in lines)
        {
            if (line.route != route)
            {
                route = line.route;
                routes++;
            }
        }
        float height = 220f + lines.Length * (RowHeight + 6f) + routes * HeadingHeight;
        GameObject card = Box("Card", panel.transform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), UiTheme.Background);
        UiTheme.ApplyPanelStyle(card.GetComponent<Image>(), UiTheme.Background);
        RectTransform cardRect = (RectTransform)card.transform;
        cardRect.sizeDelta = new Vector2(Width, height);

        float y = -30f;
        Label(card.transform, "Hangi hatla başlansın?", 34, FontStyle.Bold, UiTheme.TextPrimary, y, 44f);
        y -= 48f;
        Label(card.transform, "Tıkla ya da numarasına bas · Enter: son seçilen · Esc: geri", 20, FontStyle.Normal, UiTheme.TextMuted, y, 28f);
        y -= 44f;

        route = int.MinValue;
        for (int i = 0; i < lines.Length; i++)
        {
            TripManager.Line line = lines[i];
            if (line.route != route)
            {
                route = line.route;
                Label(card.transform, TripManager.RouteTitle(line), 22, FontStyle.Bold, UiTheme.Accent, y, HeadingHeight - 8f);
                y -= HeadingHeight;
            }
            int index = i;
            string key = i < 9 ? $"{i + 1}.  " : "     ";
            string detail = $"{line.length / 1000f:0} km" + (line.restStopAt > 0f ? ", molalı" : "");
            string locked = TripManager.LineUnlocked(line) ? "" : $"   <color=#888888>(Seviye {line.unlockLevel})</color>";
            Row(card.transform, $"{key}{trip.OriginCity} → <b>{line.destination}</b>   <color=#A6ADBD>{detail}</color>{locked}",
                y, RowHeight, i == last, () => Pick(index));
            y -= RowHeight + 6f;
        }
        y -= 14f;
        Row(card.transform, "<color=#A6ADBD>Vazgeç</color>", y, RowHeight, false, Hide);
        panel.SetActive(false);
    }

    private static GameObject Box(string name, Transform parent, Vector2 anchorMin, Vector2 anchorMax, Color color)
    {
        GameObject obj = new GameObject(name, typeof(RectTransform), typeof(Image));
        obj.transform.SetParent(parent, false);
        RectTransform rect = (RectTransform)obj.transform;
        rect.anchorMin = anchorMin;
        rect.anchorMax = anchorMax;
        rect.offsetMin = rect.offsetMax = Vector2.zero;
        obj.GetComponent<Image>().color = color;
        return obj;
    }

    // A line of text across the card, its top 'y' below the card's top.
    private static Text Label(Transform card, string content, int size, FontStyle style, Color color, float y, float height)
    {
        GameObject obj = new GameObject("Label", typeof(RectTransform));
        obj.transform.SetParent(card, false);
        RectTransform rect = (RectTransform)obj.transform;
        rect.anchorMin = new Vector2(0f, 1f);
        rect.anchorMax = new Vector2(1f, 1f);
        rect.pivot = new Vector2(0.5f, 1f);
        rect.offsetMin = new Vector2(40f, y - height);
        rect.offsetMax = new Vector2(-40f, y);
        Text text = obj.AddComponent<Text>();
        text.font = UiTheme.Font;
        text.fontSize = size;
        text.fontStyle = style;
        text.alignment = TextAnchor.MiddleLeft;
        text.color = color;
        text.supportRichText = true;
        text.raycastTarget = false;
        text.text = content;
        return text;
    }

    private static void Row(Transform card, string content, float y, float height, bool last, UnityEngine.Events.UnityAction onClick)
    {
        GameObject obj = new GameObject("Line", typeof(RectTransform), typeof(Image), typeof(Button));
        obj.transform.SetParent(card, false);
        RectTransform rect = (RectTransform)obj.transform;
        rect.anchorMin = new Vector2(0f, 1f);
        rect.anchorMax = new Vector2(1f, 1f);
        rect.pivot = new Vector2(0.5f, 1f);
        rect.offsetMin = new Vector2(30f, y - height);
        rect.offsetMax = new Vector2(-30f, y);
        Image image = obj.GetComponent<Image>();
        Button button = obj.GetComponent<Button>();
        UiTheme.ApplyButtonStyle(button, image);
        image.color = last ? UiTheme.Accent : UiTheme.SurfaceRaised; // the one Enter starts stands out
        button.onClick.AddListener(onClick);
        Text text = Label(obj.transform, content, 24, FontStyle.Normal, UiTheme.TextPrimary, 0f, height);
        RectTransform textRect = (RectTransform)text.transform;
        textRect.offsetMin = new Vector2(18f, -height);
        textRect.offsetMax = new Vector2(-18f, 0f);
    }
}
