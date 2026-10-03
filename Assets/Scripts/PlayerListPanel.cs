using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;

// The ESC menu's right-hand card in a game: everyone playing, their names and pings, and for the
// host a button by each of the others to remove them from the game. Built by SettingsMenu.
public class PlayerListPanel : MonoBehaviour
{
    private const int MaxRows = 8;

    private Text title, footer;
    private readonly GameObject[] rows = new GameObject[MaxRows];
    private readonly Text[] names = new Text[MaxRows];
    private readonly Text[] pings = new Text[MaxRows];
    private readonly Button[] kicks = new Button[MaxRows];
    private readonly ulong[] rowClients = new ulong[MaxRows];
    private float refreshTimer;
    private ulong armedKick = ulong.MaxValue;
    private float armedUntil;

    public static PlayerListPanel Build(Transform parent, Vector2 position, Vector2 size)
    {
        var card = new GameObject("PlayersCard", typeof(RectTransform), typeof(Image));
        card.transform.SetParent(parent, false);
        var rect = (RectTransform)card.transform;
        rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = position;
        rect.sizeDelta = size;
        UiTheme.ApplyPanelStyle(card.GetComponent<Image>(), new Color(0.07f, 0.08f, 0.11f, 0.96f));
        PlayerListPanel panel = card.AddComponent<PlayerListPanel>();
        panel.Layout(size);
        return panel;
    }

    private void Layout(Vector2 size)
    {
        float w = size.x - 64f;
        float top = size.y * 0.5f;
        title = Label(transform, "Oyuncular", 30, FontStyle.Bold, new Vector2(0f, top - 50f), new Vector2(w, 44f), TextAnchor.MiddleLeft, UiTheme.TextPrimary);
        Label(transform, "AD", 14, FontStyle.Bold, new Vector2(-w * 0.5f + 140f, top - 100f), new Vector2(280f, 24f), TextAnchor.MiddleLeft, UiTheme.TextMuted);
        Label(transform, "PING", 14, FontStyle.Bold, new Vector2(w * 0.5f - 230f, top - 100f), new Vector2(100f, 24f), TextAnchor.MiddleRight, UiTheme.TextMuted);
        for (int i = 0; i < MaxRows; i++)
        {
            int row = i;
            var go = new GameObject($"Row{i}", typeof(RectTransform), typeof(Image));
            go.transform.SetParent(transform, false);
            var rect = (RectTransform)go.transform;
            rect.anchoredPosition = new Vector2(0f, top - 144f - i * 60f);
            rect.sizeDelta = new Vector2(w, 52f);
            UiTheme.ApplyFieldStyle(go.GetComponent<Image>(), UiTheme.Surface);
            names[i] = Label(go.transform, "", 19, FontStyle.Normal, new Vector2(-w * 0.5f + 156f, 0f), new Vector2(296f, 48f), TextAnchor.MiddleLeft, UiTheme.TextPrimary);
            pings[i] = Label(go.transform, "", 18, FontStyle.Bold, new Vector2(w * 0.5f - 230f, 0f), new Vector2(100f, 48f), TextAnchor.MiddleRight, UiTheme.TextPrimary);

            var kickGo = new GameObject("Kick", typeof(RectTransform), typeof(Image));
            kickGo.transform.SetParent(go.transform, false);
            var kickRect = (RectTransform)kickGo.transform;
            kickRect.anchoredPosition = new Vector2(w * 0.5f - 76f, 0f);
            kickRect.sizeDelta = new Vector2(132f, 38f);
            Button kick = kickGo.AddComponent<Button>();
            kick.targetGraphic = kickGo.GetComponent<Image>();
            UiTheme.ApplyButtonStyle(kick, kickGo.GetComponent<Image>());
            kickGo.GetComponent<Image>().color = UiTheme.Danger;
            Label(kickGo.transform, "At", 16, FontStyle.Bold, Vector2.zero, new Vector2(132f, 38f), TextAnchor.MiddleCenter, Color.white);
            kick.onClick.AddListener(() => OnKick(row));
            kicks[i] = kick;
            rows[i] = go;
        }
        footer = Label(transform, "", 15, FontStyle.Italic, new Vector2(0f, -top + 40f), new Vector2(w, 40f), TextAnchor.MiddleLeft, UiTheme.TextMuted);
        footer.horizontalOverflow = HorizontalWrapMode.Wrap;
    }

    private static Text Label(Transform parent, string text, int size, FontStyle style, Vector2 position, Vector2 box, TextAnchor anchor, Color color)
    {
        var go = new GameObject("Label", typeof(RectTransform));
        go.transform.SetParent(parent, false);
        var rect = (RectTransform)go.transform;
        rect.anchoredPosition = position;
        rect.sizeDelta = box;
        Text label = go.AddComponent<Text>();
        label.font = UiTheme.Font;
        label.fontSize = size;
        label.fontStyle = style;
        label.alignment = anchor;
        label.color = color;
        label.supportRichText = true;
        label.horizontalOverflow = HorizontalWrapMode.Overflow;
        label.raycastTarget = false;
        label.text = text;
        return label;
    }

    private void OnEnable()
    {
        refreshTimer = 0f;
        armedKick = ulong.MaxValue;
        Refresh();
    }

    private void Update()
    {
        refreshTimer -= Time.unscaledDeltaTime;
        if (refreshTimer <= 0f)
            Refresh();
    }

    private void Refresh()
    {
        refreshTimer = 0.5f;
        NetworkManager network = NetworkManager.Singleton;
        bool host = network != null && network.IsServer;
        ulong me = network != null ? network.LocalClientId : 0;
        if (armedKick != ulong.MaxValue && Time.unscaledTime > armedUntil)
            armedKick = ulong.MaxValue;

        // Host first, then by join order.
        PlayerNetInfo.All.RemoveAll(p => p == null);
        PlayerNetInfo.All.Sort((a, b) => a.OwnerClientId.CompareTo(b.OwnerClientId));
        int count = Mathf.Min(PlayerNetInfo.All.Count, MaxRows);
        for (int i = 0; i < MaxRows; i++)
        {
            bool used = i < count;
            rows[i].SetActive(used);
            if (!used)
                continue;
            PlayerNetInfo player = PlayerNetInfo.All[i];
            rowClients[i] = player.OwnerClientId;
            string badge = player.IsHostPlayer ? "  <color=#FFC94A><size=14>KURUCU</size></color>" : "";
            string self = player.OwnerClientId == me ? "  <color=#5AC773><size=14>SEN</size></color>" : "";
            names[i].text = player.PlayerName + badge + self;
            if (player.IsHostPlayer)
            {
                pings[i].text = "-";
                pings[i].color = UiTheme.TextMuted;
            }
            else
            {
                int ms = player.Ping;
                pings[i].text = $"{ms} ms";
                pings[i].color = ms < 80 ? UiTheme.Success : ms < 160 ? UiTheme.Warning : UiTheme.Danger;
            }
            bool canKick = host && player.OwnerClientId != me;
            kicks[i].gameObject.SetActive(canKick);
            Text kickLabel = kicks[i].GetComponentInChildren<Text>();
            kickLabel.text = armedKick == player.OwnerClientId ? "Emin misin?" : "Oyundan at";
        }
        int max = 4;
        NetworkGameManager game = FindAnyObjectByType<NetworkGameManager>();
        if (game != null)
            max = game.MaxPlayers;
        title.text = $"Oyuncular  <color=#A6ADBA><size=22>{PlayerNetInfo.All.Count}/{max}</size></color>";
        footer.text = host
            ? "Bir oyuncuyu atmak için iki kez bas."
            : "Sadece oyunu kuran oyuncu birini oyundan atabilir.";
    }

    // Two presses: the first arms it for 3 s.
    private void OnKick(int row)
    {
        NetworkManager network = NetworkManager.Singleton;
        if (network == null || !network.IsServer)
            return;
        ulong client = rowClients[row];
        if (armedKick != client || Time.unscaledTime > armedUntil)
        {
            armedKick = client;
            armedUntil = Time.unscaledTime + 3f;
            Refresh();
            return;
        }
        armedKick = ulong.MaxValue;
        string name = PlayerNetInfo.All.Find(p => p != null && p.OwnerClientId == client)?.PlayerName ?? "Oyuncu";
        network.DisconnectClient(client, "Oyunu kuran oyuncu seni oyundan çıkardı.");
        TripHud.Toast($"{name} oyundan çıkarıldı.", WorldIcons.Kind.Info);
        Refresh();
    }
}
