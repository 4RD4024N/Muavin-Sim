using UnityEngine;

// The rest stop's windscreen wash kit, on the platform just ahead of where the bus's nose
// stops (TripManager builds it with the stop's extras, on every peer): a bucket, a jug of car
// shampoo and a long-handled brush. E at the bucket fills it from the tap, E at the jug soaps
// it up, E at the brush takes it; with the brush, E at the bucket wets it - then the windscreen
// is scrubbed with the left button held (PlayerController). The state (water, foam, who has
// the brush) is TripManager's; this shows it. Models from Resources/WashKit when there.
public class WashKit : MonoBehaviour
{
    public enum Part : byte { Bucket, Shampoo, Brush }

    private GameObject water, foam, brushResting;

    public void Build()
    {
        GameObject bucket = Piece("WashBucket", new Vector3(0f, 0f, 0f), 0.36f, Part.Bucket, "E - Kova", new Vector3(0.36f, 0.42f, 0.36f));
        if (Resources.Load<GameObject>("WashKit/WashBucket") != null)
        {
            water = FindDeep(bucket.transform, "Bucket_Water")?.gameObject;
            foam = FindDeep(bucket.transform, "Bucket_Foam")?.gameObject;
        }
        else
            TrayVisual.Part(bucket.transform, new Vector3(0f, 0.15f, 0f), new Vector3(0.3f, 0.15f, 0.3f), new Color(0.55f, 0.58f, 0.62f), PrimitiveType.Cylinder);
        if (water == null)
            water = TrayVisual.Part(bucket.transform, new Vector3(0f, 0.25f, 0f), new Vector3(0.27f, 0.005f, 0.27f), new Color(0.35f, 0.5f, 0.6f), PrimitiveType.Cylinder);
        if (foam == null)
            foam = TrayVisual.Part(bucket.transform, new Vector3(0f, 0.27f, 0f), new Vector3(0.28f, 0.03f, 0.28f), new Color(0.96f, 0.97f, 1f), PrimitiveType.Sphere);
        Piece("ShampooBottle", new Vector3(0.38f, 0f, 0.05f), 0.32f, Part.Shampoo, "E - Şampuan", new Vector3(0.2f, 0.36f, 0.16f),
            fallback: t =>
            {
                TrayVisual.Part(t, new Vector3(0f, 0.13f, 0f), new Vector3(0.16f, 0.26f, 0.1f), new Color(0.15f, 0.5f, 0.85f));
                TrayVisual.Part(t, new Vector3(0f, 0.28f, 0f), new Vector3(0.05f, 0.04f, 0.05f), new Color(0.95f, 0.85f, 0.2f), PrimitiveType.Cylinder);
            });
        // The brush lies along the platform beside the bucket.
        GameObject brush = Piece("WashBrushRest", new Vector3(-0.45f, 0.02f, 0.1f), 0f, Part.Brush, "E - Fırça", new Vector3(0.3f, 0.2f, 1.5f));
        brushResting = new GameObject("Brush");
        brushResting.transform.SetParent(brush.transform, false);
        brushResting.transform.localRotation = Quaternion.Euler(90f, 0f, 0f); // its handle (+Y) along the platform
        BrushVisual(brushResting.transform);
        Refresh(0, 0, false);
    }

    // The brush as it's made: its handle up +Y from the grip at the origin, the head at the top.
    public static GameObject BrushVisual(Transform parent)
    {
        GameObject model = Resources.Load<GameObject>("WashKit/WashBrush");
        if (model != null)
            return ModelFit.Instantiate(model, parent, 1.45f, null, "WashBrush");
        GameObject brush = new GameObject("WashBrush");
        brush.transform.SetParent(parent, false);
        TrayVisual.Part(brush.transform, new Vector3(0f, 0.62f, 0f), new Vector3(0.028f, 0.62f, 0.028f), new Color(0.2f, 0.45f, 0.85f), PrimitiveType.Cylinder);
        TrayVisual.Part(brush.transform, new Vector3(0f, 1.32f, 0f), new Vector3(0.3f, 0.06f, 0.05f), new Color(0.12f, 0.12f, 0.13f));
        TrayVisual.Part(brush.transform, new Vector3(0f, 1.32f, 0.04f), new Vector3(0.28f, 0.05f, 0.04f), new Color(0.95f, 0.75f, 0.2f));
        TrayVisual.Part(brush.transform, new Vector3(0f, 1.38f, -0.03f), new Vector3(0.3f, 0.025f, 0.012f), new Color(0.08f, 0.08f, 0.08f));
        return brush;
    }

    // What it shows: the water's level and the foam on it, the brush there or not.
    public void Refresh(int waterLevel, int foamLevel, bool brushTaken)
    {
        if (water != null && water.activeSelf != waterLevel > 0)
            water.SetActive(waterLevel > 0);
        if (foam != null && foam.activeSelf != (waterLevel > 0 && foamLevel > 0))
            foam.SetActive(waterLevel > 0 && foamLevel > 0);
        if (brushResting != null && brushResting.activeSelf == brushTaken)
            brushResting.SetActive(!brushTaken);
    }

    private GameObject Piece(string name, Vector3 local, float height, Part part, string prompt, Vector3 reach,
        System.Action<Transform> fallback = null)
    {
        GameObject piece = new GameObject(name);
        piece.transform.SetParent(transform, false);
        piece.transform.localPosition = local;
        if (height > 0f)
        {
            GameObject model = Resources.Load<GameObject>("WashKit/" + name);
            if (model != null)
                ModelFit.Instantiate(model, piece.transform, height, null, name + "Model");
            else
                fallback?.Invoke(piece.transform);
        }
        BoxCollider box = piece.AddComponent<BoxCollider>();
        box.center = new Vector3(0f, reach.y * 0.5f, 0f);
        box.size = reach;
        box.isTrigger = true;
        WashKitPart use = piece.AddComponent<WashKitPart>();
        use.Configure(part, prompt);
        return piece;
    }

    private static Transform FindDeep(Transform root, string name)
    {
        foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
        {
            if (t.name == name)
                return t;
        }
        return null;
    }

    private void OnDestroy() => TripManager.Instance?.ServerWashKitGone();
}
