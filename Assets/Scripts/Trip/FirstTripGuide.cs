using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;

// The first trip's guide, on the left of the screen: the conductor's job step by step - stow
// the bags (their owners board then), check the tickets, get the bus on the road, serve drinks, bring it in - each ticked
// off as it happens (read off the shared state, so it works on every peer and whoever does
// it), the current one lit with a hint. Once all are done (or the first trip ends) it says
// so and doesn't come back (PlayerPrefs "Guide.FirstTripDone").
public class FirstTripGuide : MonoBehaviour
{
    private const string DoneKey = "Guide.FirstTripDone";

    private struct Step
    {
        public string title;
        public string hint;
    }

    private static readonly Step[] Steps =
    {
        new Step { title = "Bavulları yerleştir", hint = "Bavulu E ile al, bagaj kapağını aç, bölmeye sol tıkla koy - bavulu yüklenen yolcu biner." },
        new Step { title = "Biletleri kontrol et", hint = "Oturan yolcuya bak, E ile biletine bak." },
        new Step { title = "Yola çık", hint = "Direksiyona geç (E), W ile hızlan. Kapıları kapatmayı unutma." },
        new Step { title = "İkram ver", hint = "İkram dolabından isteneni al (E), isteyen yolcuya ver (E)." },
        new Step { title = "Varış otogarına ulaş", hint = "Durağa sağ sinyalle yanaş, ön kapı durağın işaretinde dursun." },
    };

    private CanvasGroup group;
    private Text body;
    private readonly bool[] done = new bool[Steps.Length];
    private float refresh;
    private bool finished;
    private float hideAt = -1f;
    private int lastCurrent = -1;

    public static void Reset()
    {
        PlayerPrefs.DeleteKey(DoneKey);
        SaveVault.Commit();
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Create()
    {
        GameObject root = new GameObject("FirstTripGuide");
        DontDestroyOnLoad(root);
        root.AddComponent<FirstTripGuide>();
    }

    private void Awake()
    {
        finished = PlayerPrefs.GetInt(DoneKey, 0) == 1;
        Canvas canvas = gameObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 50;
        CanvasScaler scaler = gameObject.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;
        group = gameObject.AddComponent<CanvasGroup>();
        group.alpha = 0f;
        group.blocksRaycasts = group.interactable = false;

        GameObject plate = new GameObject("Plate", typeof(RectTransform), typeof(Image));
        plate.transform.SetParent(transform, false);
        RectTransform plateRect = (RectTransform)plate.transform;
        plateRect.anchorMin = plateRect.anchorMax = plateRect.pivot = new Vector2(0f, 1f);
        plateRect.anchoredPosition = new Vector2(16f, -200f);
        Image plateImage = UiTheme.ApplyPanelStyle(plate.GetComponent<Image>(), UiTheme.Panel);
        plateImage.raycastTarget = false;
        VerticalLayoutGroup column = plate.AddComponent<VerticalLayoutGroup>();
        column.padding = new RectOffset(20, 20, 14, 16);
        column.childControlWidth = column.childControlHeight = true;
        column.childForceExpandWidth = column.childForceExpandHeight = false;
        ContentSizeFitter fit = plate.AddComponent<ContentSizeFitter>();
        fit.horizontalFit = fit.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        GameObject textObject = new GameObject("Text", typeof(RectTransform));
        textObject.transform.SetParent(plate.transform, false);
        body = textObject.AddComponent<Text>();
        body.font = UiTheme.Font;
        body.fontSize = 21;
        body.lineSpacing = 1.15f;
        body.supportRichText = true;
        body.raycastTarget = false;
        body.color = UiTheme.TextPrimary;
        body.horizontalOverflow = HorizontalWrapMode.Wrap;
        LayoutElement width = textObject.AddComponent<LayoutElement>();
        width.preferredWidth = 400f;
    }

    private void Update()
    {
        TripManager trip = TripManager.Instance;
        NetworkManager network = NetworkManager.Singleton;
        bool inGame = trip != null && trip.IsSpawned && network != null && network.IsListening && !MainMenu.Visible && !SettingsMenu.AnyOpen;
        bool show = inGame && (!finished || Time.unscaledTime < hideAt);
        group.alpha = Mathf.MoveTowards(group.alpha, show ? 1f : 0f, Time.unscaledDeltaTime * 2.5f);
        if (!inGame || (finished && hideAt < 0f))
            return;

        refresh -= Time.unscaledDeltaTime;
        if (refresh > 0f)
            return;
        refresh = 0.25f;
        if (!finished)
            Check(trip);
        Draw();
    }

    private void Check(TripManager trip)
    {
        Passenger[] passengers = FindObjectsByType<Passenger>();
        foreach (Passenger passenger in passengers)
        {
            if (passenger.IsSeated && passenger.TicketChecked)
                done[1] = true;
        }
        foreach (BaggagePickup bag in FindObjectsByType<BaggagePickup>())
        {
            if (bag.InUse && bag.IsStowed)
                done[0] = true;
        }
        TripManager.Phase phase = trip.CurrentPhase;
        if (phase >= TripManager.Phase.ToRestStop && phase <= TripManager.Phase.ToDestination)
            done[2] = true;
        // A drink served: a seated passenger's request gone while the bus was on its way.
        foreach (Passenger passenger in passengers)
        {

            bool wanting = passenger.IsSeated && passenger.WantedDrink != DrinkType.None;
            if (wanted.TryGetValue(passenger, out bool was) && was && !wanting && passenger.IsSeated)
                done[3] = true;
            wanted[passenger] = wanting;
        }
        if (phase >= TripManager.Phase.Arrived)
            done[4] = true;

        bool all = true;
        foreach (bool d in done)
            all &= d;
        if (all || phase == TripManager.Phase.Finished)
        {
            finished = true;
            hideAt = Time.unscaledTime + 6f;
            PlayerPrefs.SetInt(DoneKey, 1);
            SaveVault.Commit();
            TripHud.Toast("Muavinlik eğitimi tamamlandı - iyi yolculuklar!", WorldIcons.Kind.Success);
        }
    }

    private readonly System.Collections.Generic.Dictionary<Passenger, bool> wanted = new System.Collections.Generic.Dictionary<Passenger, bool>();

    private void Draw()
    {
        int current = -1;
        for (int i = 0; i < Steps.Length; i++)
        {
            if (!done[i])
            {
                current = i;
                break;
            }
        }
        if (current != lastCurrent)
        {
            if (lastCurrent >= 0 && current != -1)
                GameAudio.Notify(WorldIcons.Kind.Success);
            lastCurrent = current;
        }

        var text = new System.Text.StringBuilder();
        text.Append("<b><color=#FFC94A>İLK SEFER</color></b>\n");
        for (int i = 0; i < Steps.Length; i++)
        {
            if (done[i])
                text.Append($"<color=#5AC773>•</color>  <color=#8F96A3>{Steps[i].title}</color>\n");
            else if (i == current)
                text.Append($"<color=#FFC94A>›</color>  <b>{Steps[i].title}</b>\n   <size=17><color=#C8CDD6>{Steps[i].hint}</color></size>\n");
            else
                text.Append($"<color=#8F96A3>•</color>  {Steps[i].title}\n");
        }
        if (finished)
            text.Append("<color=#5AC773><b>Tamamlandı!</b></color>");
        body.text = text.ToString().TrimEnd('\n');
    }
}
