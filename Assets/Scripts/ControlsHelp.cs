using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

// H: every key on one card, on foot and at the wheel - and a small reminder in the corner
// that it's there. Builds itself at startup, like the other HUDs.
public class ControlsHelp : MonoBehaviour
{
    private const string OnFoot =
        "<b>Yürürken</b>\n" +
        "WASD - yürü   Shift - koş   Space - zıpla   C - çömel\n" +
        "Fare - bak   V - kamera görünümü\n" +
        "E - etkileşim: bilet kontrolü, ikram al / ver, ikram arabasına koy / arabadan al / arabayı it, bagaj al, direksiyona geç\n" +
        "Sol tık - bagajı bagaj bölmesine yerleştir   Fare tekerleği (ya da PgUp / PgDn) - bagajı döndür\n" +
        "R - bölmedeki bagajı çıkar   E (varışta) - bagajı sahibine ver\n" +
        "G - elindekini bırak (basılı tut: fırlat), içeceği dök\n" +
        "N (basılı tut) - mikrofonla anons (mikrofon yoksa hazır anons)\n" +
        "E - kaybolan yolcuyu otobüse çağır, ara duraktan binene bilet kes\n" +
        "E - orta kapıdaki ikram deposu: kutudaki ürüne tıkla, tepsiye koy; E ile kapat, tepsiyle tezgâha git, E ile tek tek diz\n" +
        "E - çaydanlık: su koy / demle / bayatı dök (çay 12 dk taze)   E - kahve makinesi: kapsülle kahve yap, hazır olunca al\n" +
        "E - yolcunun boşunu ya da koridordaki çöpünü çöp poşetine topla (boş elle poşet çıkar), tezgâhtaki çöp kapağına boşalt\n" +
        "Molada ön cam: E kova (al) → çeşmede E (doldur) → kitte E (yerine koy); E şampuan (al) → kovaya E: kapağı aç, dök;\n" +
        "  E fırça (al), E kova (daldır), camın önünde sol tık basılı - sil; E hortum: sol tık basılı - otobüsü ıslat, durula\n" +
        "Kolonya isteyene E: fareyle şişeyi avucun üstüne getir, sol tık basılı dök; virajda şişeyi kaydır ve alçak tut, E bitir\n" +
        "Otogarda OTOBÜS GALERİSİ (E) ve rapordaki Garaj: otobüs al, seç, sat";

    private const string Loop =
        "<b>Sefer</b>\n" +
        "Otogar: yolcuların bagajlarını bölmeye yükle, yolcu biner; biletleri kontrol et, zamanında kalk.\n" +
        "Yolda: ikram et, radara dikkat, molada yoklama yap. Varışta bagajları sahiplerine teslim et.\n" +
        "Rapor: para ve tecrübe kazanırsın; seviye atlayınca yetenek puanı (T).";

    private const string Driving =
        "<b>Sürerken</b>\n" +
        "W - gaz   S - fren (geri vitese geçirmez)   A / D - direksiyon\n" +
        "Otobüs: D / N (boş) / R (geri) yalnız vites kolundan (koltuğun sağında): sol tık basılı ileri sürükle D → N → R, geri R → N → D\n" +
        "Otobüs: Shift / Ctrl - ileri viteslerde büyüt / küçült (manuel)   M - otomatik vites\n" +
        "Araba: Shift / Ctrl - vites büyüt / küçült; dururken Ctrl D → N → R, Shift R → N → D\n" +
        "C - hız sabitleyici (o anki hızı tutar; S ile kapanır)\n" +
        "Z / X - sol / sağ sinyal (durağa sağ, çıkarken sol)   K - korna\n" +
        "U - uzun / kısa far   Y - selektör (basılı tut); sol şeritteki öndeki araca K / Y: sağa geçip yol verir\n" +
        "Fare tekerleği - retarder kademesi (aşağı: artır)   J - retarder kapat\n" +
        "V - kokpit / dış kamera   E - direksiyondan kalk\n" +
        "Sağ tık (basılı tut) - yakınlaştır; basılıyken tekerlek yakınlaştırmayı artırır / azaltır\n" +
        "Arabalar (otoparkta ya da P menüsünden getir): yanına gidip E ile bin; motor orta konsoldaki START tuşuyla çalışır\n" +
        "  Space (basılı tut) - el freni, drift; gazla kaydırmak için konsoldan ASR ve ESP'yi kapat\n" +
        "Paneldeki tuşlar (kokpitte tuşa bak, sol tık): MARŞ, far anahtarı, ön / arka sis, ön / arka kapı,\n" +
        "  el freni, dörtlü, silecek, fıskiye, buğu çözücü, kabin ışığı, ambiyans, klima, iç hava, camlar,\n" +
        "  ASR / ESP, radyo, yolcu çağrı lambası (düğmelere bakarken tekerlek de çevirir)\n" +
        "  Eski otobüslerde MARŞ yerine kontak anahtarı: tıkla çevir (kontak), bir daha tıkla (marş)\n" +
        "  Direksiyon kolları: sağ kol hız sabitleyici (ucu: tut / bırak, üstü-altı: ±5 km/s), sol kol sinyal, selektör, silecek, fıskiye\n" +
        "  Üst panel: hız sınırlayıcı (100), süspansiyon alçaltma, havalı korna, okuma lambaları; konsolda anons mikrofonu, ön camda güneşlik\n" +
        "Yakıt: otogarda ve molada pompaya E (otobüs yanındayken); yolda biterse L: yakıt yardımı";

    private const string Menus =
        "<b>Menüler</b>\n" +
        "ESC - ayarlar   P - geliştirici   T - yetenek ağacı   H - bu yardım\n" +
        "Tab - mini harita   O - büyük harita   Garaj: Boya / Logo";

    private GameObject card;
    private static ControlsHelp instance;

    // From the ESC menu's "Kontroller".
    public static void Show()
    {
        if (instance != null)
            instance.card.SetActive(true);
    }
    private Text reminder;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Create()
    {
        GameObject root = new GameObject("ControlsHelp");
        DontDestroyOnLoad(root);
        instance = root.AddComponent<ControlsHelp>();
    }

    private void Awake()
    {
        Canvas canvas = gameObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 70;
        CanvasScaler scaler = gameObject.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        Font font = UiTheme.Font;

        card = new GameObject("Card", typeof(RectTransform), typeof(Image));
        card.transform.SetParent(transform, false);
        RectTransform cardRect = (RectTransform)card.transform;
        cardRect.anchorMin = cardRect.anchorMax = cardRect.pivot = new Vector2(0.5f, 0.5f);
        cardRect.sizeDelta = new Vector2(1000f, 880f);
        Image background = card.GetComponent<Image>();
        background.color = new Color(0.08f, 0.09f, 0.12f, 0.92f);
        background.raycastTarget = false;

        Text body = CreateText(cardRect, font, 20, TextAnchor.UpperLeft, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(940f, 780f));
        body.text = "<size=32><b>Kontroller</b></size>\n\n" + Loop + "\n\n" + OnFoot + "\n\n" + Driving + "\n\n" + Menus;
        card.SetActive(false);

        reminder = CreateText((RectTransform)transform, font, 18, TextAnchor.LowerLeft, new Vector2(0f, 0f), new Vector2(20f, 16f), new Vector2(300f, 30f));
        reminder.text = "H: kontroller";
        reminder.color = new Color(1f, 1f, 1f, 0.6f);
    }

    private static Text CreateText(RectTransform parent, Font font, int size, TextAnchor alignment, Vector2 anchor, Vector2 position, Vector2 box)
    {
        GameObject obj = new GameObject("Text", typeof(RectTransform));
        obj.transform.SetParent(parent, false);
        RectTransform rect = (RectTransform)obj.transform;
        rect.anchorMin = rect.anchorMax = rect.pivot = anchor;
        rect.anchoredPosition = position;
        rect.sizeDelta = box;
        Text text = obj.AddComponent<Text>();
        text.font = font;
        text.fontSize = size;
        text.alignment = alignment;
        text.supportRichText = true;
        text.raycastTarget = false;
        text.color = Color.white;
        obj.AddComponent<Outline>().effectColor = new Color(0f, 0f, 0f, 0.8f);
        return text;
    }

    private void Update()
    {
        NetworkManager networkManager = NetworkManager.Singleton;
        bool inGame = networkManager != null && networkManager.IsListening;
        reminder.enabled = inGame && !card.activeSelf;
        if (!inGame)
        {
            card.SetActive(false);
            return;
        }

        Keyboard keyboard = Keyboard.current;
        if (keyboard != null && keyboard.hKey.wasPressedThisFrame && !UiFocus.Typing)
            card.SetActive(!card.activeSelf);
    }
}
