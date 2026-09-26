using UnityEngine;

// Tags a PickupInteractable as a piece of baggage so PlayerController knows its grid
// footprint while held and BaggageCompartment can convert the held instance in place
// instead of destroying it and spawning a fresh prefab copy.
[RequireComponent(typeof(PickupInteractable))]
public class BaggagePickup : MonoBehaviour
{
    [SerializeField] private BaggageItemData data;
    // 0 = not tied to any passenger's ticket (e.g. the free-standing test pickups near the
    // compartment) - real 3-digit delivery codes are always >= 100, so 0 is a safe sentinel.
    [SerializeField] private short deliveryCode;

    private BaggageCompartment placedCompartment;
    private Vector3Int placedOrigin;
    private Vector3Int placedGridSize;

    public BaggageItemData Data => data;
    public short DeliveryCode => deliveryCode;
    public bool IsPlacedInCompartment => placedCompartment != null;

    public void SetData(BaggageItemData value)
    {
        data = value;
    }

    public void SetDeliveryCode(short value)
    {
        deliveryCode = value;
    }

    // Remembered only so Retrieve (R) can tell the grid its cells are free again - the
    // compartment doesn't track this itself since PickupInteractable, not BaggageCompartment,
    // is the source of truth for whether the bag is still actually sitting there. gridSize is
    // the footprint actually used at placement (may be rotated 90 degrees from data.gridSize).
    public void MarkPlaced(BaggageCompartment compartment, Vector3Int origin, Vector3Int gridSize)
    {
        placedCompartment = compartment;
        placedOrigin = origin;
        placedGridSize = gridSize;
    }

    public void MarkRetrieved()
    {
        if (placedCompartment != null)
            placedCompartment.RemovePlaced(placedOrigin, placedGridSize, gameObject);

        placedCompartment = null;
    }
}
