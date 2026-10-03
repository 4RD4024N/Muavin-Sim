using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;

// Top-left overlay: how happy the passengers on board are overall, and what the local
// player is carrying. Builds itself at startup so the scene needs no setup for it.
public class SatisfactionHud : MonoBehaviour
{
    private const float Width = 318f; // clear of the trip bar across the top (TripHud)

    private GameObject panel;
    private Text header, text;
    private RectTransform xpFill;
    private float refreshTimer;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Create()
    {
        GameObject root = new GameObject("SatisfactionHud");
        DontDestroyOnLoad(root);
        root.AddComponent<SatisfactionHud>();
    }

    // A card at the top left: level and money over an XP bar, then the passengers and what's
    // in hand - sized to its lines.
    private void Awake()
    {
        Canvas canvas = gameObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 50;
        CanvasScaler scaler = gameObject.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);

        panel = new GameObject("Card", typeof(RectTransform), typeof(Image));
        panel.transform.SetParent(transform, false);
        RectTransform rect = (RectTransform)panel.transform;
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
        rect.anchoredPosition = new Vector2(16f, -16f);
        rect.sizeDelta = new Vector2(Width, 100f);
        UiTheme.ApplyPanelStyle(panel.GetComponent<Image>(), UiTheme.Panel);
        panel.GetComponent<Image>().raycastTarget = false;
        VerticalLayoutGroup layout = panel.AddComponent<VerticalLayoutGroup>();
        layout.padding = new RectOffset(16, 16, 12, 14);
        layout.spacing = 6f;
        layout.childControlWidth = layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;
        panel.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        header = MakeText("Header", 19, UiTheme.TextMuted);
        GameObject track = new GameObject("XpTrack", typeof(RectTransform), typeof(Image));
        track.transform.SetParent(panel.transform, false);
        UiTheme.ApplyFieldStyle(track.GetComponent<Image>(), new Color(1f, 1f, 1f, 0.12f)).raycastTarget = false;
        track.AddComponent<LayoutElement>().preferredHeight = 6f;
        GameObject fill = new GameObject("Fill", typeof(RectTransform), typeof(Image));
        fill.transform.SetParent(track.transform, false);
        UiTheme.ApplyFieldStyle(fill.GetComponent<Image>(), new Color(1f, 0.79f, 0.29f)).raycastTarget = false;
        xpFill = (RectTransform)fill.transform;
        xpFill.anchorMin = Vector2.zero;
        xpFill.anchorMax = new Vector2(0f, 1f);
        xpFill.offsetMin = xpFill.offsetMax = Vector2.zero;
        text = MakeText("Text", 22, UiTheme.TextPrimary);
        panel.SetActive(false);
    }

    private Text MakeText(string name, int size, Color color)
    {
        GameObject go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(panel.transform, false);
        Text label = go.AddComponent<Text>();
        label.font = UiTheme.Font;
        label.fontSize = size;
        label.color = color;
        label.supportRichText = true;
        label.raycastTarget = false;
        label.horizontalOverflow = HorizontalWrapMode.Wrap;
        label.verticalOverflow = VerticalWrapMode.Overflow;
        label.lineSpacing = 1.05f;
        return label;
    }

    private void Update()
    {
        refreshTimer -= Time.unscaledDeltaTime;
        if (refreshTimer > 0f)
            return;
        refreshTimer = 0.25f;

        NetworkManager networkManager = NetworkManager.Singleton;
        bool inGame = networkManager != null && networkManager.IsListening && !MainMenu.Visible;
        if (panel.activeSelf != inGame)
            panel.SetActive(inGame);
        if (!inGame)
            return;

        int seated = 0;
        int thirsty = 0;
        float total = 0f;
        foreach (Passenger passenger in Passenger.All)
        {
            if (passenger == null || !passenger.IsSpawned || !passenger.InTrip || !passenger.IsSeated)
                continue;
            seated++;
            total += passenger.Satisfaction;
            if (passenger.WantedDrink != DrinkType.None)
                thirsty++;
        }

        var lines = new System.Text.StringBuilder();
        int level = CareerProgress.Level;
        int from = CareerProgress.XpForLevel(level), to = CareerProgress.XpForLevel(level + 1);
        header.text = $"<b><color=#FFC94A>Seviye {level}</color></b>   <color=#F2F4F8>{CareerProgress.Money:N0} TL</color>";
        xpFill.anchorMax = new Vector2(Mathf.Clamp01(Mathf.InverseLerp(from, to, CareerProgress.Xp)), 1f);
        if (seated > 0)
        {
            float average = total / seated;
            string color = average >= 70f ? "#6BE36B" : average >= 40f ? "#F2D24B" : "#F25A4B";
            lines.Append($"Memnuniyet <b><color={color}>%{average:0}</color></b>  <color=#A6ADBA>· {seated} yolcu</color>");
            if (thirsty > 0)
                lines.Append($"\n<color=#F0A040>İkram bekleyen: {thirsty}</color>");
        }
        else
        {
            lines.Append("<color=#A6ADBA>Otobüste yolcu yok</color>");
        }

        PlayerController localPlayer = networkManager.LocalClient?.PlayerObject != null
            ? networkManager.LocalClient.PlayerObject.GetComponent<PlayerController>()
            : null;
        if (localPlayer != null && localPlayer.HeldDrink != DrinkType.None)
        {
            DrinkType held = localPlayer.HeldDrink;
            string fill = "";
            if (DrinkTypes.CanSpill(held))
            {
                float amount = localPlayer.DrinkFill;
                string color = amount >= 0.7f ? "#7CE07C" : amount >= 0.35f ? "#F2D24B" : "#F07070";
                fill = $" <color={color}>%{amount * 100f:0} dolu</color>";
            }
            lines.Append('\n');
            lines.Append(held == DrinkType.Supplies ? "Elinde: İkram kolisi (orta kapıdaki ikram deposuna götür, E)"
                : held == DrinkType.CounterRefill ? "Elinde: İkram kasası (ikram tezgâhına götür, E)"
                : $"Elinde: {DrinkTypes.DisplayName(held)}{fill} (G: dök)");
        }

        text.text = lines.ToString();
    }
}
