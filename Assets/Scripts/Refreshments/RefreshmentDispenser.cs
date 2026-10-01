using UnityEngine;

// Tea urn / water cooler inside the bus. E hands the player a drink of this type (one at a
// time, and not while carrying a bag, while any is left - RefreshmentStock); they then serve
// it to a seated passenger with E. With a crate from the depot in hand, E tops the counter up.
public class RefreshmentDispenser : Interactable
{
    [SerializeField] private DrinkType drinkType = DrinkType.Tea;

    public DrinkType Drink => drinkType;

    public override void Interact(GameObject interactor)
    {
        PlayerController player = interactor.GetComponent<PlayerController>();
        if (player != null)
            player.RequestTakeDrink(drinkType);
    }
}
