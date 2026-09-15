using UnityEngine;

// Play-mode smoke test: repeatedly auto-places the configured items into the compartment
// on Start so the grid, support rule, and stacking order are visible without needing NPCs
// or a real boarding flow yet.
[RequireComponent(typeof(BaggageCompartment))]
public class BaggageTestFiller : MonoBehaviour
{
    [SerializeField] private BaggageItemData[] testItems;
    [SerializeField] private int placementAttempts = 20;

    private void Start()
    {
        BaggageCompartment compartment = GetComponent<BaggageCompartment>();
        if (testItems == null || testItems.Length == 0)
            return;

        for (int i = 0; i < placementAttempts; i++)
        {
            BaggageItemData data = testItems[i % testItems.Length];
            if (!compartment.TryAutoPlace(data))
                break;
        }
    }
}
