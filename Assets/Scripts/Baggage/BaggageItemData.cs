using UnityEngine;

// Pairs each color's prefab with a human-readable name so tickets/UI can say "Blue" instead
// of picking a random index out of prefabVariants with no way to know what color it was.
[System.Serializable]
public struct BaggageColorVariant
{
    public string colorName;
    public GameObject prefab;
}

[CreateAssetMenu(menuName = "Baggage/Item")]
public class BaggageItemData : ScriptableObject
{
    public string itemName;
    public Vector3Int gridSize = new Vector3Int(1, 1, 1);
    public float overflowMargin = 0.05f;
    public BaggageColorVariant[] colorVariants;
    public float weight;

    // Kept for existing pickup/placement code that just needs "a" visual, not which color -
    // derived from colorVariants so there's a single source of truth instead of two arrays
    // that could drift out of sync.
    public GameObject[] prefabVariants
    {
        get
        {
            if (colorVariants == null)
                return System.Array.Empty<GameObject>();

            var prefabs = new GameObject[colorVariants.Length];
            for (int i = 0; i < colorVariants.Length; i++)
                prefabs[i] = colorVariants[i].prefab;
            return prefabs;
        }
    }
}
