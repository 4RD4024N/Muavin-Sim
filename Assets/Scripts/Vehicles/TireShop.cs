using UnityEngine;

// A terminal's tire shop: E has the bus's worn (or burst) tires changed (TireSystem).
// Built with the terminal's stop visual on every peer (TripManager).
public class TireShop : Interactable
{
    public override void Interact(GameObject interactor)
    {
        // The bus in service's tires - not whichever bus is found first (the depot has others).
        TireSystem tires = Vehicle.OnServiceBus<TireSystem>();
        if (tires != null)
            tires.ShopServiceServerRpc();
    }
}
