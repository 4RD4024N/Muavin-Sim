using Unity.Netcode;
using UnityEngine;

// A NetworkBehaviour so every interactable state change (color, rotation, light,
// pickup/throw) goes through server-authoritative NetworkVariables/RPCs and looks
// identical to every connected player, not just the one who triggered it.
public abstract class Interactable : NetworkBehaviour
{
    [SerializeField] private string prompt = "Interact";

    public string Prompt => prompt;

    public abstract void Interact(GameObject interactor);
}
