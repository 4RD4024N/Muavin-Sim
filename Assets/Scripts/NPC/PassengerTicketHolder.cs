using Unity.Netcode;
using UnityEngine;

// The ticket contents (bag count, each slot's size/color/code) are generated once at edit
// time by BaggageSceneSetup, the same way the bus/compartment/pickups are pre-placed static
// NetworkObjects rather than runtime-instantiated - it also spawns one matching coded
// BaggagePickup per slot in the baggage area, so the codes on the ticket and on the physical
// bags always agree without any runtime spawn/RPC plumbing. This component just replicates
// that baked-in starting value and handles delivery.
public class PassengerTicketHolder : Interactable
{
    [SerializeField] private string passengerName = "Yolcu";
    [SerializeField] private PassengerTicket initialTicket;

    private readonly NetworkVariable<PassengerTicket> ticket = new NetworkVariable<PassengerTicket>(
        default,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    // Local-only UI notification (TicketMenu subscribes while its panel is open) - not the
    // same thing as the networked value itself, which every client already gets for free
    // via NetworkVariable replication; this just tells whoever's currently looking at the
    // ticket to redraw it.
    public event System.Action TicketChanged;

    public string PassengerName => passengerName;
    public PassengerTicket Ticket => ticket.Value;
    public bool AllBagsDelivered => ticket.Value.AllDelivered();

    public override void OnNetworkSpawn()
    {
        if (IsServer)
            ticket.Value = initialTicket;

        ticket.OnValueChanged += HandleTicketChanged;
    }

    public override void OnNetworkDespawn()
    {
        ticket.OnValueChanged -= HandleTicketChanged;
    }

    private void HandleTicketChanged(PassengerTicket previous, PassengerTicket current)
    {
        TicketChanged?.Invoke();
    }

    // E while not holding a matching bag shows the ticket; E while holding the exact bag
    // this passenger is waiting on hands it over instead - PlayerController decides which
    // case applies based on what's in the player's hands (see OnInteract there), so this
    // method only ever needs to do one or the other, never both.
    public override void Interact(GameObject interactor)
    {
        TicketMenu.ShowFor(this);

        // Looking at a seated passenger's ticket is the ticket check (the fare is collected).
        Passenger passenger = GetComponent<Passenger>();
        if (passenger != null && passenger.IsSeated && !passenger.TicketChecked)
            passenger.RequestTicketCheck();
    }

    // Server-only: PickupInteractable.RequestDeliverServerRpc is the sole caller, and that
    // RPC only ever executes on the server, so there's no client-side path here to guard
    // against - the actual trust boundary (validating who's allowed to despawn the bag)
    // lives in that RPC, not here.
    public bool TryDeliverBag(short bagCode)
    {
        PassengerTicket current = ticket.Value;
        bool delivered = current.TryDeliver(bagCode);
        if (delivered)
            ticket.Value = current;

        return delivered;
    }
}
