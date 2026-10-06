using UnityEngine;

// The galley's tea kettle (çaydanlık, on the tea section of the counter): E puts water on to
// boil, brews the tea once it boils, and throws out a stale pot for fresh water. The state is
// RefreshmentStock's; the glasses are poured at the tea stand next to it (RefreshmentDispenser).
public class TeaKettle : Interactable
{
    public override void Interact(GameObject interactor)
    {
        PlayerController player = interactor.GetComponent<PlayerController>();
        if (player != null)
            player.RequestUseKettle();
    }
}
