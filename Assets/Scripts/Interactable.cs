using Unity.Netcode;
using UnityEngine;

// A NetworkBehaviour so every interactable state change (color, rotation, light,
// pickup/throw) goes through server-authoritative NetworkVariables/RPCs and looks
// identical to every connected player, not just the one who triggered it.
public abstract class Interactable : NetworkBehaviour
{
    [SerializeField] private string prompt = "Interact";

    // What the aim text says (PlayerController shows it); one that depends on the moment
    // (what's in hand, what's aimed at) overrides it.
    public virtual string Prompt => prompt;

    // On the bus's outside skin (a hatch, the fuel filler, the engine through its cover): only
    // reached from outside the bus, though it stands within the hull's box. Everything else is
    // reached from the side of the bus's shell it's on (PlayerController).
    public virtual bool OnBusOutside => false;

    public abstract void Interact(GameObject interactor);
}
