using UnityEngine;
using UnityEngine.UI;

// A loading screen over everything for the waits in the game (not the start - MainMenu has its
// own): a route coming in when a line on another one starts (RouteSet), the host's bus being
// swapped for another before a trip (TripManager). The heavy work is held back a frame after
// Show so this is up before it freezes the game, and it stays a moment after (HideAfter) for the
// first frames' extra work. While it's up the game's input is off (UiFocus.MenuOpen) and the
// performance measure leaves those frames out (PerfCapture). Looks like the main menu's.
public class LoadingScreen : MonoBehaviour
{
    private const float LongestShown = 15f; // never left up for good, whatever went wrong

    private static LoadingScreen instance;
    private GameObject panel;
    private Text status;
    private Text tip;
    private RectTransform sweep;
    private float shownAt;
    private float hideAt = -1f;   // real time (the load's own frame can last seconds)
    private int hideFrame;        // and not before this frame: the frames right after a load hitch too
    private const int FramesAfter = 10;

    public static bool Visible => instance != null && instance.panel.activeSelf;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Create()
    {
        if (instance != null)
            return;
        GameObject root = new GameObject("LoadingScreen");
        DontDestroyOnLoad(root);
        instance = root.AddComponent<LoadingScreen>();
        instance.Build();
    }

    public static void Show(string what)
    {
        if (instance == null)
            return;
        instance.status.text = what;
        if (!instance.panel.activeSelf)
        {
            instance.tip.text = MainMenu.Tips[Random.Range(0, MainMenu.Tips.Length)];
            instance.shownAt = Time.unscaledTime;
            instance.panel.SetActive(true);
            Debug.Log($"[Loading] {what} (frame {Time.frameCount})");
        }
        instance.hideAt = -1f;
    }

    // Down 'seconds' from now and FramesAfter frames on, whichever is later (the first frames
    // after a load have more to do: shown over them).
    public static void HideAfter(float seconds)
    {
        if (instance == null || !instance.panel.activeSelf)
            return;
        instance.hideAt = Time.realtimeSinceStartup + seconds;
        instance.hideFrame = Time.frameCount + FramesAfter;
    }

    private void Update()
    {
        if (!panel.activeSelf)
            return;
        // The bar: a stripe sweeping across, as long as it's up (how long a load takes isn't known).
        float t = Mathf.Repeat((Time.unscaledTime - shownAt) * 0.6f, 1.3f) - 0.3f;
        sweep.anchorMin = new Vector2(Mathf.Clamp01(t), 0f);
        sweep.anchorMax = new Vector2(Mathf.Clamp01(t + 0.3f), 1f);
        bool done = hideAt > 0f && Time.realtimeSinceStartup >= hideAt && Time.frameCount >= hideFrame;
        if (done || Time.unscaledTime - shownAt > LongestShown)
        {
            panel.SetActive(false);
            hideAt = -1f;
        }
    }

    private void Build()
    {
        Canvas canvas = gameObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 100; // over the HUD and every menu
        CanvasScaler scaler = gameObject.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;
        gameObject.AddComponent<GraphicRaycaster>(); // catches the clicks while it's up

        panel = Panel("Loading", transform, Vector2.zero, Vector2.one, new Color(0.03f, 0.04f, 0.06f, 1f));
        Label(panel.transform, "MUAVİN SİM", 72, FontStyle.Bold, TextAnchor.MiddleCenter, new Vector2(0.5f, 0.5f), new Vector2(0f, 160f), new Vector2(1200f, 100f), UiTheme.TextPrimary);
        status = Label(panel.transform, "", 26, FontStyle.Normal, TextAnchor.MiddleCenter, new Vector2(0.5f, 0.5f), new Vector2(0f, 40f), new Vector2(1200f, 40f), UiTheme.TextMuted);
        GameObject bar = Panel("Bar", panel.transform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), UiTheme.Surface);
        RectTransform barRect = (RectTransform)bar.transform;
        barRect.sizeDelta = new Vector2(700f, 14f);
        barRect.anchoredPosition = new Vector2(0f, -10f);
        UiTheme.ApplyFieldStyle(bar.GetComponent<Image>(), UiTheme.Surface);
        GameObject stripe = Panel("Sweep", bar.transform, Vector2.zero, new Vector2(0.3f, 1f), UiTheme.Accent);
        UiTheme.ApplyFieldStyle(stripe.GetComponent<Image>(), UiTheme.Accent);
        sweep = (RectTransform)stripe.transform;
        Label(panel.transform, "İPUCU", 20, FontStyle.Bold, TextAnchor.MiddleCenter, new Vector2(0.5f, 0f), new Vector2(0f, 250f), new Vector2(1200f, 30f), UiTheme.Accent);
        tip = Label(panel.transform, "", 26, FontStyle.Normal, TextAnchor.UpperCenter, new Vector2(0.5f, 0f), new Vector2(0f, 150f), new Vector2(1300f, 80f), UiTheme.TextPrimary);
        panel.SetActive(false);
    }

    private static GameObject Panel(string name, Transform parent, Vector2 anchorMin, Vector2 anchorMax, Color color)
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

    private static Text Label(Transform parent, string content, int size, FontStyle style, TextAnchor alignment, Vector2 anchor, Vector2 position, Vector2 box, Color color)
    {
        GameObject obj = new GameObject("Label", typeof(RectTransform));
        obj.transform.SetParent(parent, false);
        RectTransform rect = (RectTransform)obj.transform;
        rect.anchorMin = rect.anchorMax = anchor;
        rect.pivot = new Vector2(anchor.x, anchor.y);
        rect.anchoredPosition = position;
        rect.sizeDelta = box;
        Text text = obj.AddComponent<Text>();
        text.font = UiTheme.Font;
        text.fontSize = size;
        text.fontStyle = style;
        text.alignment = alignment;
        text.color = color;
        text.raycastTarget = false;
        text.text = content;
        return text;
    }
}
