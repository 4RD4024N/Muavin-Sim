using UnityEngine;

// A terminal's tire shop: E has the bus's worn (or burst) tires changed (TireSystem).
// Built with the terminal's stop visual on every peer (TripManager).
public class TireShop : Interactable
{
    public override void Interact(GameObject interactor)
    {
        TireSystem tires = FindAnyObjectByType<TireSystem>();
        if (tires != null)
            tires.ShopServiceServerRpc(WorldOrigin.ToRoute(transform.position));
    }
}
