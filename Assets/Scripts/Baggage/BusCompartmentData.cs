using UnityEngine;

[CreateAssetMenu(menuName = "Baggage/BusCompartment")]
public class BusCompartmentData : ScriptableObject
{
    public string busModelName;
    public Vector3Int gridSize = new Vector3Int(8, 4, 3);
    public float cellWorldSize = 0.14f;
}
