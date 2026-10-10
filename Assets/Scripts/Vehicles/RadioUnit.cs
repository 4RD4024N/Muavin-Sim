using UnityEngine;

// The radio in the dashboard: E switches to the next channel (BusRadio).
public class RadioUnit : Interactable
{
    public override void Interact(GameObject interactor) => Vehicle.OnServiceBus<BusRadio>()?.NextChannelServerRpc();
}
