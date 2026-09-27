using UnityEngine;

// Tea urn / water cooler inside the bus. E hands the player a drink of this type (one at a
// time, and not while carrying a bag); they then serve it to a seated passenger with E.
public class RefreshmentDispenser : Interactable
{
    [SerializeField] private DrinkType drinkType = DrinkType.Tea;

    public override void Interact(GameObject interactor)
    {
        PlayerController player = interactor.GetComponent<PlayerController>();
        if (player != null)
            player.RequestTakeDrink(drinkType);
    }
}
