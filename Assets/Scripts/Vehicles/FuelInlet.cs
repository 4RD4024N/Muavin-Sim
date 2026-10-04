using UnityEngine;

// The bus's fuel filler (the model's Point_FuelInlet, or a spot on its side): E with the pump's
// nozzle in hand puts it in, E again takes it out (BusFuel).
public class FuelInlet : Interactable
{
    public override bool OnBusOutside => true;
    public override void Interact(GameObject interactor) => GetComponentInParent<BusFuel>()?.InletServerRpc();
}
