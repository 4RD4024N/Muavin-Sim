using UnityEngine;

// How the bus in service looks (Vehicle.BusModel). A bus driving on another's body (its own
// model not built yet, or not swapped in yet) wears its own paint (BusCatalog.paint, on the
// Bus_Paint parts); on its own body, the model's. Every peer, whenever the bus changes.
public static class BusLook
{
    private static readonly int BaseColor = Shader.PropertyToID("_BaseColor");

    public static void Apply(Vehicle bus, BusCatalog.Spec spec)
    {
        if (bus == null)
            return;
        bool ownBody = spec.model == bus.BodyModel;
        var block = new MaterialPropertyBlock();
        foreach (Renderer renderer in bus.GetComponentsInChildren<Renderer>(true))
        {
            Material[] materials = renderer.sharedMaterials;
            for (int m = 0; m < materials.Length; m++)
            {
                if (materials[m] == null || !materials[m].name.StartsWith("Bus_Paint"))
                    continue;
                renderer.GetPropertyBlock(block, m);
                if (ownBody)
                    block.Clear();
                else
                    block.SetColor(BaseColor, spec.paint);
                renderer.SetPropertyBlock(block, m);
            }
        }
    }
}
