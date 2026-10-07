using UnityEngine;

// One piece of the wash kit to use with E.
public class WashKitPart : Interactable
{
    [SerializeField] private WashKit.Part part;
    private string promptText;

    public WashKit.Part Part => part;
    public override string Prompt => promptText ?? base.Prompt;

    public void Configure(WashKit.Part which, string prompt)
    {
        part = which;
        promptText = prompt;
    }

    public override void Interact(GameObject interactor)
    {
        PlayerController player = interactor.GetComponent<PlayerController>();
        if (player != null)
            player.RequestUseWash(part);
    }
}
