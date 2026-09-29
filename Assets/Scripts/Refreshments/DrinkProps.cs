using UnityEngine;

// Models used for drinks in hand (the conductor's, and a passenger's after being served).
// Lives at Resources/DrinkProps so both can load it without scene wiring; the scene builder
// creates it pointing at the models in Models/equipments.
[CreateAssetMenu(menuName = "Muavin/Drink Props")]
public class DrinkProps : ScriptableObject
{
    [System.Serializable]
    public class HeldModel
    {
        public DrinkType drink;
        public GameObject model;
        // Only for a model without materials of its own.
        public Material material;
        public float height = 0.1f;
        // The drink inside (for ones that slosh), in the fitted model's space: a column from
        // liquidBottom up to liquidTop when full. 0 diameter: no visible liquid.
        public float liquidBottom;
        public float liquidTop;
        public float liquidDiameter;
    }

    public HeldModel[] heldModels = new HeldModel[0];

    // Fallback for a spillable drink without its own model.
    public GameObject cupModel;
    public Material cupMaterial;
    public float cupHeight = 0.09f;

    private static DrinkProps cached;

    public static DrinkProps Load()
    {
        if (cached == null)
            cached = Resources.Load<DrinkProps>("DrinkProps");
        return cached;
    }

    public HeldModel Find(DrinkType drink)
    {
        if (heldModels == null)
            return null;
        foreach (HeldModel held in heldModels)
        {
            if (held != null && held.drink == drink && held.model != null)
                return held;
        }
        return null;
    }
}
