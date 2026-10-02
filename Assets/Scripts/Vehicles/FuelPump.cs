using UnityEngine;

// A diesel pump at a terminal or a rest stop: E fills the bus's tank (BusFuel) while it
// stands beside it. Built with the stop's visuals on every peer (TripManager).
public class FuelPump : Interactable
{
    public override void Interact(GameObject interactor) => FindAnyObjectByType<BusFuel>()?.FillServerRpc(transform.position);
}
