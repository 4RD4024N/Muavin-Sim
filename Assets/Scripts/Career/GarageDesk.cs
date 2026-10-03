// The bus dealer's desk at the terminal (TripManager puts it in one of the ticket offices):
// E opens the bus dealer (GarageMenu).
public class GarageDesk : Interactable
{
    public override void Interact(UnityEngine.GameObject interactor) => GarageMenu.Open();
}
