using System.Collections.Generic;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

// A passenger's name and ticket (seat, and each bag's size/color/code). TripManager writes a
// fresh one for every trip, matching the pool bags it hands out (BaggagePickup), so the codes
// on the ticket and on the bags always agree. A slot's "delivered" flag means loaded into the
// bay at the terminal, and handed back at the destination.
public class PassengerTicketHolder : Interactable
{
    public static readonly List<PassengerTicketHolder> All = new List<PassengerTicketHolder>();

    [SerializeField] private string passengerName = "Yolcu";
    [SerializeField] private PassengerTicket initialTicket;

    private readonly NetworkVariable<PassengerTicket> ticket = new NetworkVariable<PassengerTicket>(
        default,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<FixedString64Bytes> displayName = new NetworkVariable<FixedString64Bytes>(
        default,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    // Local-only UI notification (TicketMenu subscribes while its panel is open) - not the
    // same thing as the networked value itself, which every client already gets for free
    // via NetworkVariable replication; this just tells whoever's currently looking at the
    // ticket to redraw it.
    public event System.Action TicketChanged;

    public string PassengerName => displayName.Value.Length > 0 ? displayName.Value.ToString() : passengerName;
    public PassengerTicket Ticket => ticket.Value;
    public bool AllBagsDelivered => ticket.Value.AllDelivered();

    private void OnEnable() => All.Add(this);
    private void OnDisable() => All.Remove(this);

    // The passenger a bag belongs to this trip (only passengers on the trip hold its code).
    public static PassengerTicketHolder FindByBagCode(short code)
    {
        if (code == 0)
            return null;
        foreach (PassengerTicketHolder holder in All)
        {
            Passenger passenger = holder.GetComponent<Passenger>();
            if (passenger != null && passenger.InTrip && holder.Ticket.HasCode(code))
                return holder;
        }
        return null;
    }

    // Server: a new trip's name and ticket.
    public void ServerSetTicket(string newName, PassengerTicket newTicket)
    {
        if (!IsServer)
            return;
        displayName.Value = new FixedString64Bytes(newName);
        ticket.Value = newTicket;
    }

    // Server: one of their bags went into / came out of the bay at the terminal.
    public void ServerSetBagLoaded(short code, bool loaded)
    {
        PassengerTicket current = ticket.Value;
        if (current.SetLoaded(code, loaded))
            ticket.Value = current;
    }

    // Server: at the destination, every bag is owed back.
    public void ServerOweAllBags()
    {
        PassengerTicket current = ticket.Value;
        current.ClearDelivered();
        ticket.Value = current;
    }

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
