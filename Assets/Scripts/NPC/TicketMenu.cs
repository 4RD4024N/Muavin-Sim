using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;

// Global overlay panel (same pattern as SettingsMenu/SkillTreeMenu - one canvas built into
// the scene, toggled on demand) rather than per-player UI, since only the local viewer's
// own screen needs to show a ticket and nothing about it is player-specific state.
public class TicketMenu : MonoBehaviour
{
    private static TicketMenu instance;

    [SerializeField] private GameObject panelRoot;
    [SerializeField] private Text titleText;
    [SerializeField] private Text bodyText;
    [SerializeField] private Button closeButton;

    private PassengerTicketHolder shownHolder;

    private void Awake()
    {
        instance = this;
        if (panelRoot != null)
            panelRoot.SetActive(false);

        if (closeButton != null)
            closeButton.onClick.AddListener(Close);
    }

    private void OnDestroy()
    {
        if (instance == this)
            instance = null;
        UnsubscribeFromShownHolder();
    }

    public static bool Visible => instance != null && instance.panelRoot != null && instance.panelRoot.activeSelf;

    // ESC (SettingsMenu) closes it first.
    public static bool CloseIfOpen()
    {
        if (!Visible)
            return false;
        instance.Close();
        return true;
    }

    public static void ShowFor(PassengerTicketHolder holder)
    {
        if (instance != null)
            instance.Show(holder);
    }

    private void Show(PassengerTicketHolder holder)
    {
        if (panelRoot == null || holder == null)
            return;

        UnsubscribeFromShownHolder();
        shownHolder = holder;
        // Live-updates the panel if a bag gets delivered to this same passenger while their
        // ticket is still open on screen (e.g. deliver, then immediately reopen the ticket
        // to confirm) - a one-time snapshot at open time would otherwise go stale.
        shownHolder.TicketChanged += Refresh;

        Refresh();

        panelRoot.SetActive(true);
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
        GetLocalPlayer()?.SetUiFocusLocked(true);
    }

    private void Refresh()
    {
        if (shownHolder == null)
            return;

        if (titleText != null)
            titleText.text = $"{shownHolder.PassengerName} - Otobüs Bileti";

        if (bodyText != null)
            bodyText.text = FormatPassengerLine(shownHolder.GetComponent<Passenger>()) + FormatTicketBody(shownHolder.Ticket);
    }

    // Satisfaction keeps changing while the ticket is open, unlike the ticket itself.
    private void Update()
    {
        if (shownHolder == null || panelRoot == null || !panelRoot.activeSelf)
            return;

        refreshTimer -= Time.unscaledDeltaTime;
        if (refreshTimer <= 0f)
        {
            refreshTimer = 0.25f;
            Refresh();
        }
    }

    private float refreshTimer;

    private static string FormatPassengerLine(Passenger passenger)
    {
        if (passenger == null)
            return "";

        string seat = passenger.IsTicketless || passenger.TicketSeat >= 255
            ? "<color=#FFB15C>Biletsiz - ara duraktan bindi</color>"
            : $"Koltuk No: {passenger.TicketSeat + 1}";
        if (passenger.IsSeated && passenger.SeatIndex != passenger.TicketSeat)
            seat += $" <color=#F2D24B>(şu an {passenger.SeatIndex + 1} numarada)</color>";
        string check = passenger.TicketChecked ? "<color=#7CE07C>Kontrol edildi</color>" : "<color=#9FD3FF>Kontrol edilmedi</color>";
        string line = $"{seat}  -  {check}\nMemnuniyet: %{passenger.Satisfaction:0}";
        if (passenger.WantedDrink != DrinkType.None)
            line += $"  -  {DrinkTypes.DisplayName(passenger.WantedDrink)} istiyor ({passenger.RequestSecondsLeft:0} sn)";
        return line + "\n";
    }

    private void Close()
    {
        if (panelRoot != null)
            panelRoot.SetActive(false);
        Cursor.lockState = CursorLockMode.Locked;
        Cursor.visible = false;
        GetLocalPlayer()?.SetUiFocusLocked(false);
        UnsubscribeFromShownHolder();
    }

    private void UnsubscribeFromShownHolder()
    {
        if (shownHolder != null)
            shownHolder.TicketChanged -= Refresh;
        shownHolder = null;
    }

    private static PlayerController GetLocalPlayer()
    {
        NetworkManager networkManager = NetworkManager.Singleton;
        if (networkManager == null || networkManager.LocalClient == null || networkManager.LocalClient.PlayerObject == null)
            return null;

        return networkManager.LocalClient.PlayerObject.GetComponent<PlayerController>();
    }

    private static string FormatTicketBody(PassengerTicket ticket)
    {
        if (ticket.bagCount == 0)
            return "Bagaj yok.";

        var lines = new System.Text.StringBuilder();
        lines.AppendLine($"Bagaj sayısı: {ticket.bagCount}");
        lines.AppendLine();

        for (int i = 0; i < ticket.bagCount; i++)
        {
            string sizeName = SizeDisplayName(ticket.GetSize(i));
            string colorName = ColorDisplayName(ticket.GetColorIndex(i));
            string status = BagStatus(ticket.GetDelivered(i));
            lines.AppendLine($"{i + 1}. Bavul: {colorName}, {sizeName} boy - Kod: {ticket.GetCode(i)} ({status})");
        }

        return lines.ToString();
    }

    // "Delivered" means loaded into the bay on the way out, handed back at the destination.
    private static string BagStatus(bool delivered)
    {
        bool unloading = TripManager.Instance != null && TripManager.Instance.CurrentPhase >= TripManager.Phase.Arrived;
        if (unloading)
            return delivered ? "<color=#7CE07C>Teslim edildi</color>" : "<color=#F2D24B>Bölmede - teslim bekliyor</color>";
        return delivered ? "<color=#7CE07C>Bagaj bölmesinde</color>" : "<color=#F2D24B>Yüklenmedi</color>";
    }

    private static string SizeDisplayName(BaggageSizeCategory size) => size switch
    {
        BaggageSizeCategory.Small => "Küçük",
        BaggageSizeCategory.Medium => "Orta",
        BaggageSizeCategory.Large => "Büyük",
        _ => "Bilinmeyen",
    };

    // Matches the color names BaggageSceneSetup derives from the bag model filenames
    // (Bag_SmallBlue.glb etc.) - index order must stay in sync with KnownBagColors there.
    private static string ColorDisplayName(byte colorIndex) => colorIndex switch
    {
        0 => "Mavi",
        1 => "Yeşil",
        2 => "Kırmızı",
        _ => "Bilinmeyen",
    };
}
