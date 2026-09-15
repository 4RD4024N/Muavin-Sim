using UnityEngine;

[CreateAssetMenu(menuName = "Baggage/Item")]
public class BaggageItemData : ScriptableObject
{
    public string itemName;
    public Vector3Int gridSize = new Vector3Int(1, 1, 1);
    public float overflowMargin = 0.05f;
    public GameObject[] prefabVariants;
    public float weight;
}
