using UnityEngine;

// The waste flap in the galley counter's aisle side: E with a tray of collected empties
// (glasses, cups, bottles, wrappers - Passenger) drops them all in.
public class GalleyBin : Interactable
{
    public override void Interact(GameObject interactor)
    {
        PlayerController player = interactor.GetComponent<PlayerController>();
        if (player != null)
            player.RequestUseBin();
    }
}
