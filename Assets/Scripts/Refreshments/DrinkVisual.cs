using UnityEngine;

// What's in hand: the item's model from DrinkProps (a tea glass with the tea inside at its
// fill level, a water bottle, a cologne bottle, a snack), or a primitive stand-in.
public static class DrinkVisual
{
    public static GameObject Create(DrinkType drink, Transform parent, out Transform liquid)
    {
        liquid = null;
        DrinkProps props = DrinkProps.Load();
        DrinkProps.HeldModel held = props != null ? props.Find(drink) : null;

        if (held != null)
        {
            GameObject item = ModelFit.Instantiate(held.model, parent, held.height, held.material, DrinkTypes.DisplayName(drink));
            if (DrinkTypes.CanSpill(drink) && held.liquidDiameter > 0f)
                liquid = CreateLiquid(drink, item.transform, held.liquidBottom, held.liquidTop, held.liquidDiameter);
            return item;
        }

        if (drink == DrinkType.CounterRefill)
        {
            // A plastic crate with a few things in it.
            GameObject crate = new GameObject("DepotCrate");
            crate.transform.SetParent(parent, false);
            Part(PrimitiveType.Cube, crate.transform, new Vector3(0f, 0.06f, 0f), new Vector3(0.32f, 0.12f, 0.22f), DrinkTypes.DisplayColor(drink));
            Part(PrimitiveType.Cylinder, crate.transform, new Vector3(-0.08f, 0.15f, 0f), new Vector3(0.05f, 0.05f, 0.05f), DrinkTypes.DisplayColor(DrinkType.Water));
            Part(PrimitiveType.Cube, crate.transform, new Vector3(0.06f, 0.14f, 0f), new Vector3(0.09f, 0.05f, 0.06f), DrinkTypes.DisplayColor(DrinkType.Cake));
            return crate;
        }

        if (drink == DrinkType.Supplies)
        {
            // A cardboard box.
            GameObject box = new GameObject("SupplyBox");
            box.transform.SetParent(parent, false);
            Part(PrimitiveType.Cube, box.transform, new Vector3(0f, 0.1f, 0f), new Vector3(0.3f, 0.2f, 0.24f), DrinkTypes.DisplayColor(drink));
            Part(PrimitiveType.Cube, box.transform, new Vector3(0f, 0.2f, 0f), new Vector3(0.31f, 0.01f, 0.05f), new Color(0.85f, 0.8f, 0.7f));
            return box;
        }

        if (!DrinkTypes.CanSpill(drink))
        {
            // A small primitive bottle with a cap.
            GameObject bottle = new GameObject("Bottle");
            bottle.transform.SetParent(parent, false);
            Part(PrimitiveType.Cylinder, bottle.transform, new Vector3(0f, 0.055f, 0f), new Vector3(0.045f, 0.055f, 0.045f), DrinkTypes.DisplayColor(drink));
            Part(PrimitiveType.Cylinder, bottle.transform, new Vector3(0f, 0.12f, 0f), new Vector3(0.022f, 0.012f, 0.022f), new Color(0.85f, 0.75f, 0.3f));
            return bottle;
        }

        float height = props != null ? props.cupHeight : 0.09f;
        GameObject cup;
        if (props != null && props.cupModel != null)
        {
            cup = ModelFit.Instantiate(props.cupModel, parent, height, props.cupMaterial, "Cup");
        }
        else
        {
            cup = new GameObject("Cup");
            cup.transform.SetParent(parent, false);
            Part(PrimitiveType.Cylinder, cup.transform, new Vector3(0f, height * 0.5f, 0f), new Vector3(0.065f, height * 0.5f, 0.065f), Color.white);
        }
        liquid = CreateLiquid(drink, cup.transform, height * 0.08f, height * 0.9f, height * 0.6f);
        return cup;
    }

    // As it's kept in the depot and on the counter: a clean empty tea glass (filled when poured
    // from the kettle), a coffee capsule (the machine makes the cup); the rest as they're handed out.
    public static GameObject CreateStock(DrinkType drink, Transform parent)
    {
        if (drink == DrinkType.Coffee)
        {
            GameObject pod = Resources.Load<GameObject>("DepotPicker/CoffeePod");
            if (pod != null)
                return ModelFit.Instantiate(pod, parent, 0.032f, null, "CoffeePod");
            GameObject capsule = new GameObject("CoffeePod");
            capsule.transform.SetParent(parent, false);
            Part(PrimitiveType.Cylinder, capsule.transform, new Vector3(0f, 0.014f, 0f), new Vector3(0.036f, 0.014f, 0.036f), new Color(0.35f, 0.2f, 0.1f));
            Part(PrimitiveType.Cylinder, capsule.transform, new Vector3(0f, 0.029f, 0f), new Vector3(0.04f, 0.0015f, 0.04f), new Color(0.85f, 0.7f, 0.3f));
            return capsule;
        }
        GameObject item = Create(drink, parent, out Transform liquid);
        if (drink == DrinkType.Tea)
            SetFill(liquid, 0f);
        return item;
    }

    // What's left of it once had: the glass or cup drained, a bottle or box gone light and a
    // little crumpled, the cake's wrapper scrunched up.
    public static GameObject CreateEmpty(DrinkType drink, Transform parent)
    {
        GameObject item = Create(drink, parent, out Transform liquid);
        if (liquid != null)
        {
            SetFill(liquid, 0f);
            return item;
        }
        if (drink == DrinkType.Cake)
            item.transform.localScale = Vector3.Scale(item.transform.localScale, new Vector3(0.6f, 0.45f, 0.75f));
        else
            item.transform.localRotation = Quaternion.Euler(0f, 0f, 8f) * item.transform.localRotation;
        foreach (Renderer renderer in item.GetComponentsInChildren<Renderer>(true))
        {
            var block = new MaterialPropertyBlock();
            renderer.GetPropertyBlock(block);
            block.SetColor("_BaseColor", new Color(0.72f, 0.72f, 0.72f));
            block.SetColor("_Color", new Color(0.72f, 0.72f, 0.72f));
            block.SetColor("baseColorFactor", new Color(0.72f, 0.72f, 0.72f)); // glTFast's own shaders
            renderer.SetPropertyBlock(block);
        }
        return item;
    }

    public static void SetFill(Transform liquid, float fill)
    {
        if (liquid != null && liquid.TryGetComponent(out LiquidLevel level))
            level.SetFill(fill);
    }

    // A pivot at the bottom of the drink, scaled up to its level; the column spans 0..1 in it.
    private static Transform CreateLiquid(DrinkType drink, Transform parent, float bottom, float top, float diameter)
    {
        GameObject pivot = new GameObject("Liquid");
        pivot.transform.SetParent(parent, false);
        pivot.transform.localPosition = new Vector3(0f, bottom, 0f);
        Part(PrimitiveType.Cylinder, pivot.transform, new Vector3(0f, 0.5f, 0f), new Vector3(diameter, 0.5f, diameter), DrinkTypes.DisplayColor(drink));

        LiquidLevel level = pivot.AddComponent<LiquidLevel>();
        level.depth = Mathf.Max(0f, top - bottom);
        level.SetFill(1f);
        return pivot.transform;
    }

    private static GameObject Part(PrimitiveType shape, Transform parent, Vector3 position, Vector3 scale, Color color)
    {
        GameObject part = RuntimeMaterials.Primitive(shape);
        Object.Destroy(part.GetComponent<Collider>());
        part.transform.SetParent(parent, false);
        part.transform.localPosition = position;
        part.transform.localScale = scale;
        part.GetComponent<Renderer>().material.color = color;
        return part;
    }
}
