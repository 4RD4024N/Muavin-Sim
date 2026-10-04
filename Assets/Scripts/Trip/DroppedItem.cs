using UnityEngine;

// A passenger's phone or wallet dropped in the aisle (TripManager starts it as one of the
// troubles on the road): E picks it up, and the conductor has to find whose it is - its screen
// shows a name (the passengers' names are on their tickets) - and hand it over (E on them).
// Built on every peer from the synced state: on the bus's floor, or in the holder's hand.
public class DroppedItem : Interactable
{
    private TripManager trip;
    private Transform bus;

    public void Configure(TripManager owner, Transform busTransform)
    {
        trip = owner;
        bus = busTransform;
    }

    public override void Interact(GameObject interactor)
    {
        PlayerController player = interactor.GetComponent<PlayerController>();
        if (player != null)
            player.RequestTakeDroppedItem();
    }

    private void LateUpdate()
    {
        if (trip == null || bus == null)
            return;
        ulong holder = trip.DroppedItemHolder;
        if (holder == ulong.MaxValue)
        {
            transform.SetPositionAndRotation(bus.TransformPoint(trip.DroppedItemSpot), bus.rotation * Quaternion.Euler(0f, 35f, 0f));
            return;
        }
        foreach (PlayerController player in FindObjectsByType<PlayerController>())
        {
            if (player.OwnerClientId != holder)
                continue;
            if (player.IsOwner && player.HoldPoint != null)
                transform.SetPositionAndRotation(player.HoldPoint.TransformPoint(new Vector3(0.18f, -0.14f, -0.32f)),
                    player.HoldPoint.rotation * Quaternion.Euler(-60f, 0f, 0f));
            else
                transform.SetPositionAndRotation(player.transform.position + Vector3.up * 1.0f + player.transform.forward * 0.3f + player.transform.right * 0.2f,
                    player.transform.rotation);
            return;
        }
    }
}
