using UnityEngine;

// Tags a PickupInteractable as a piece of baggage so PlayerController knows its grid
// footprint while held and BaggageCompartment can convert the held instance in place
// instead of destroying it and spawning a fresh prefab copy.
[RequireComponent(typeof(PickupInteractable))]
public class BaggagePickup : MonoBehaviour
{
    [SerializeField] private BaggageItemData data;

    public BaggageItemData Data => data;

    public void SetData(BaggageItemData value)
    {
        data = value;
    }
}
