using UnityEngine;

// The engine, reached through its open cover at the back: E fixes a breakdown or services it
// (BusEngine). Its box only takes aim while the cover is up (BusHatches).
public class EngineAccess : Interactable
{
    public override bool OnBusOutside => true;
    public override void Interact(GameObject interactor) => Vehicle.OnServiceBus<BusEngine>()?.WorkServerRpc();
}
