using UnityEngine;

// The bus door: E from outside steps the conductor inside (walking the aisle, serving
// passengers), E from inside steps back out. Its trigger volume pokes out past the hull so
// it's hit before the hull itself (which would offer "drive" instead).
public class BusDoor : Interactable
{
    [SerializeField] private BusInterior interior;

    public override void Interact(GameObject interactor)
    {
        PlayerController player = interactor.GetComponent<PlayerController>();
        if (player == null || interior == null)
            return;

        if (player.IsInBusInterior)
            player.ExitBusInterior();
        else
            player.EnterBusInterior(interior);
    }
}
