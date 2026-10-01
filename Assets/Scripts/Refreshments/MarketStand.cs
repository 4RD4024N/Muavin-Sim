using UnityEngine;

// The rest stop's market counter: E buys a supply box to restock the bus's refreshments
// (RefreshmentStock). Built with the rest stop's visual on every peer (TripManager).
public class MarketStand : Interactable
{
    public override void Interact(GameObject interactor)
    {
        PlayerController player = interactor.GetComponent<PlayerController>();
        if (player != null)
            player.RequestBuySupplies();
    }
}
