using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;

// Top-left overlay: how happy the passengers on board are overall, and what the local
// player is carrying. Builds itself at startup so the scene needs no setup for it.
public class SatisfactionHud : MonoBehaviour
{
    private Text text;
    private float refreshTimer;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Create()
    {
        GameObject root = new GameObject("SatisfactionHud");
        DontDestroyOnLoad(root);
        root.AddComponent<SatisfactionHud>();
    }

    private void Awake()
    {
        Canvas canvas = gameObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 50;
        CanvasScaler scaler = gameObject.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);

        GameObject textObj = new GameObject("Text");
        textObj.transform.SetParent(transform, false);
        RectTransform rect = textObj.AddComponent<RectTransform>();
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
        rect.anchoredPosition = new Vector2(20f, -20f);
        rect.sizeDelta = new Vector2(700f, 160f);

        text = textObj.AddComponent<Text>();
        text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        text.fontSize = 28;
        text.supportRichText = true;
        text.raycastTarget = false;
        textObj.AddComponent<Outline>().effectColor = new Color(0f, 0f, 0f, 0.8f);
    }

    private void Update()
    {
        refreshTimer -= Time.unscaledDeltaTime;
        if (refreshTimer > 0f)
            return;
        refreshTimer = 0.25f;

        NetworkManager networkManager = NetworkManager.Singleton;
        if (networkManager == null || !networkManager.IsListening)
        {
            text.text = "";
            return;
        }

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
        lines.AppendLine($"<size=22>Seviye {level} ({CareerProgress.Xp}/{CareerProgress.XpForLevel(level + 1)} XP)   Kasa: {CareerProgress.Money} TL</size>");
        if (seated > 0)
        {
            float average = total / seated;
            string color = average >= 70f ? "#6BE36B" : average >= 40f ? "#F2D24B" : "#F25A4B";
            lines.AppendLine($"Yolcu memnuniyeti: <color={color}>%{average:0}</color>  ({seated} yolcu)");
            if (thirsty > 0)
                lines.AppendLine($"İkram bekleyen: {thirsty}");
        }
        else
        {
            lines.AppendLine("Otobüste yolcu yok");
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
            lines.AppendLine(held == DrinkType.Supplies ? "Elinde: İkram kolisi (orta kapıdaki ikram deposuna götür, E)"
                : held == DrinkType.CounterRefill ? "Elinde: İkram kasası (ikram tezgâhına götür, E)"
                : $"Elinde: {DrinkTypes.DisplayName(held)}{fill} (G: dök)");
        }

        text.text = lines.ToString();
    }
}
