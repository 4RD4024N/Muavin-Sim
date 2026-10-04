using UnityEngine;

// One of the bus's outside hatches (a luggage bay door, the engine cover): E right beside it
// opens or closes it (BusHatches). Its box moves with the panel.
public class BusHatch : Interactable
{
    [SerializeField] private int index;

    public int Index => index;
    public override bool OnBusOutside => true;

    public override void Interact(GameObject interactor) => BusHatches.Instance?.ToggleServerRpc(index);
}
