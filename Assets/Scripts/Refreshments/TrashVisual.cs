using UnityEngine;

// The rubbish passengers leave at their feet (Passenger's floor trash: 1 tissue, 2 newspaper,
// 3 crisp packet, 4 sunflower-seed shells) and the conductor's bin bag it's collected into.
// Models from Resources/Trash (Trash_Tissue, Trash_Newspaper, Trash_Chips, Trash_Seeds,
// TrashBag) when there, primitives otherwise.
public static class TrashVisual
{
    private static readonly string[] Names = { null, "Trash_Tissue", "Trash_Newspaper", "Trash_Chips", "Trash_Seeds" };
    private static readonly float[] Heights = { 0f, 0.05f, 0.025f, 0.035f, 0.012f };

    // One piece lying on the ground, its bottom at the origin.
    public static GameObject Build(byte kind, Transform parent, int seed)
    {
        GameObject root = new GameObject("FloorTrash");
        root.transform.SetParent(parent, false);
        int k = Mathf.Clamp(kind, 1, Names.Length - 1);
        GameObject model = Resources.Load<GameObject>("Trash/" + Names[k]);
        if (model != null)
        {
            ModelFit.Instantiate(model, root.transform, Heights[k], null, Names[k]);
            return root;
        }
        var random = new System.Random(seed);
        switch (k)
        {
            case 1: // a crumpled tissue or two
                TrayVisual.Part(root.transform, new Vector3(0f, 0.02f, 0f), new Vector3(0.06f, 0.04f, 0.055f), new Color(0.96f, 0.96f, 0.94f), PrimitiveType.Sphere);
                TrayVisual.Part(root.transform, new Vector3(0.07f, 0.015f, 0.03f), new Vector3(0.045f, 0.03f, 0.04f), new Color(0.93f, 0.93f, 0.92f), PrimitiveType.Sphere);
                break;
            case 2: // a folded newspaper, a little splayed
                TrayVisual.Part(root.transform, new Vector3(0f, 0.004f, 0f), new Vector3(0.28f, 0.006f, 0.2f), new Color(0.85f, 0.84f, 0.8f));
                TrayVisual.Part(root.transform, new Vector3(0.03f, 0.009f, 0.02f), new Vector3(0.26f, 0.004f, 0.18f), new Color(0.78f, 0.77f, 0.74f))
                    .transform.localRotation = Quaternion.Euler(0f, 12f, 0f);
                break;
            case 3: // a crisp packet
                TrayVisual.Part(root.transform, new Vector3(0f, 0.012f, 0f), new Vector3(0.13f, 0.024f, 0.09f), new Color(0.9f, 0.2f, 0.12f));
                TrayVisual.Part(root.transform, new Vector3(0f, 0.025f, 0f), new Vector3(0.06f, 0.004f, 0.05f), new Color(0.98f, 0.8f, 0.15f));
                break;
            default: // a scatter of seed shells
                for (int i = 0; i < 14; i++)
                {
                    Vector3 at = new Vector3((float)random.NextDouble() * 0.16f - 0.08f, 0.003f, (float)random.NextDouble() * 0.12f - 0.06f);
                    TrayVisual.Part(root.transform, at, new Vector3(0.012f, 0.004f, 0.007f), new Color(0.16f, 0.14f, 0.12f), PrimitiveType.Sphere)
                        .transform.localRotation = Quaternion.Euler(0f, (float)random.NextDouble() * 180f, 0f);
                }
                break;
        }
        return root;
    }

    // The bin bag hanging from the hand: its tied neck at the origin, the bag below.
    public static GameObject BuildBag(Transform parent)
    {
        GameObject root = new GameObject("TrashBag");
        root.transform.SetParent(parent, false);
        GameObject model = Resources.Load<GameObject>("Trash/TrashBag");
        if (model != null)
        {
            GameObject bag = ModelFit.Instantiate(model, root.transform, 0.5f, null, "TrashBagModel");
            bag.transform.localPosition = new Vector3(0f, -0.5f, 0f);
            return root;
        }
        Color black = new Color(0.07f, 0.07f, 0.08f);
        TrayVisual.Part(root.transform, new Vector3(0f, -0.28f, 0f), new Vector3(0.3f, 0.36f, 0.26f), black, PrimitiveType.Sphere);
        TrayVisual.Part(root.transform, new Vector3(0f, -0.08f, 0f), new Vector3(0.07f, 0.1f, 0.07f), black, PrimitiveType.Sphere);
        TrayVisual.Part(root.transform, new Vector3(0f, -0.01f, 0f), new Vector3(0.05f, 0.03f, 0.02f), black, PrimitiveType.Sphere);
        return root;
    }
}
