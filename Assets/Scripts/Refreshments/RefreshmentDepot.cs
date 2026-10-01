using UnityEngine;

// The refreshment depot's main box, in the compartment by the middle door (left of the stairs
// going in). Empty-handed, E takes a crate to top the galley counter back up (RefreshmentStock);
// with the market's supply box in hand, E empties it into the depot.
public class RefreshmentDepot : Interactable
{
    public override void Interact(GameObject interactor)
    {
        PlayerController player = interactor.GetComponent<PlayerController>();
        if (player != null)
            player.RequestUseDepot();
    }
}
