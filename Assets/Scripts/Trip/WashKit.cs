using UnityEngine;

// The rest stop's windscreen wash kit, on the platform just ahead of where the bus's nose
// stops (TripManager builds it with the stop's extras, on every peer): a bucket, a jug of car
// shampoo, a long-handled brush and a hose on its reel. The bucket is carried to the rest stop's
// fountain to be filled (E there) and put back (E at its place); the shampoo is taken and, at
// the bucket, its cap unscrewed and poured in (ColognePour) - it foams; the brush is dipped in
// the bucket and the windscreen scrubbed with the left button held (PlayerController); the hose
// sprays the bus, rinsing a little grime off. The state (water, foam, who has what) is
// TripManager's; this shows it. Models from Resources/WashKit when there.
public class WashKit : MonoBehaviour
{
    public enum Part : byte { Bucket, Shampoo, Brush, Hose }

    private GameObject water, foam, brushResting, shampooResting, hoseResting;
    private Transform bucketPiece, hoseReel;

    public Vector3 BucketPosition => bucketPiece != null ? bucketPiece.position : transform.position;
    public Vector3 HoseReelPosition => hoseReel != null ? hoseReel.position + Vector3.up * 0.35f : transform.position;

    public void Build()
    {
        GameObject bucket = Piece("WashBucket", new Vector3(0f, 0f, 0f), 0.36f, Part.Bucket, "E - Kova", new Vector3(0.36f, 0.42f, 0.36f));
        bucketPiece = bucket.transform;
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
        // What's shown at the kit while it's there (hidden while someone carries it).
        Transform shampooPiece = transform.Find("ShampooBottle");
        shampooResting = shampooPiece != null && shampooPiece.childCount > 0 ? shampooPiece.GetChild(0).gameObject : null;
        // The hose on its reel beside the shampoo, its nozzle hooked on the front.
        GameObject reel = Piece("HoseReel", new Vector3(0.95f, 0f, 0.05f), 0.55f, Part.Hose, "E - Hortum", new Vector3(0.5f, 0.7f, 0.5f),
            fallback: t =>
            {
                Color green = new Color(0.2f, 0.55f, 0.25f), frame = new Color(0.35f, 0.36f, 0.38f);
                TrayVisual.Part(t, new Vector3(0f, 0.3f, 0f), new Vector3(0.42f, 0.12f, 0.42f), green, PrimitiveType.Cylinder)
                    .transform.localRotation = Quaternion.Euler(0f, 0f, 90f);
                TrayVisual.Part(t, new Vector3(0f, 0.15f, 0.12f), new Vector3(0.04f, 0.3f, 0.04f), frame);
                TrayVisual.Part(t, new Vector3(0f, 0.15f, -0.12f), new Vector3(0.04f, 0.3f, 0.04f), frame);
            });
        hoseReel = reel.transform;
        hoseResting = new GameObject("Nozzle");
        hoseResting.transform.SetParent(reel.transform, false);
        hoseResting.transform.localPosition = new Vector3(0.18f, 0.35f, 0f);
        HoseNozzleVisual(hoseResting.transform);
        Refresh(0, 0, false, false, false, false);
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

    // What it shows: the water's level and the foam on it, each piece there or carried off.
    public void Refresh(int waterLevel, int foamLevel, bool brushTaken, bool bucketTaken, bool shampooTaken, bool hoseTaken)
    {
        // The bucket: all of it gone while carried; at its place, its water and foam as they are.
        if (bucketPiece != null)
        {
            foreach (Transform child in bucketPiece)
            {
                if (child.gameObject.activeSelf == bucketTaken)
                    child.gameObject.SetActive(!bucketTaken);
            }
        }
        if (!bucketTaken)
        {
            if (water != null && water.activeSelf != waterLevel > 0)
                water.SetActive(waterLevel > 0);
            if (foam != null && foam.activeSelf != (waterLevel > 0 && foamLevel > 0))
                foam.SetActive(waterLevel > 0 && foamLevel > 0);
        }
        if (shampooResting != null && shampooResting.activeSelf == shampooTaken)
            shampooResting.SetActive(!shampooTaken);
        if (hoseResting != null && hoseResting.activeSelf == hoseTaken)
            hoseResting.SetActive(!hoseTaken);
        if (brushResting != null && brushResting.activeSelf == brushTaken)
            brushResting.SetActive(!brushTaken);
    }

    // The bucket as carried: its handle at the origin (the hand), the bucket below, water and
    // foam in it as there are.
    public static GameObject BucketVisual(Transform parent, bool watered, bool foamy)
    {
        GameObject root = new GameObject("CarriedBucket");
        root.transform.SetParent(parent, false);
        GameObject model = Resources.Load<GameObject>("WashKit/WashBucket");
        Transform body;
        if (model != null)
        {
            // At its own (real) size, hung by its handle: Point_Handle at the hand.
            body = Object.Instantiate(model, root.transform, false).transform;
            body.name = "WashBucketModel";
            StripColliders(body);
            Transform handle = FindDeep(body, "Point_Handle");
            body.localPosition = handle != null ? -root.transform.InverseTransformPoint(handle.position) : new Vector3(0f, -0.36f, 0f);
            Transform waterPart = FindDeep(body, "Bucket_Water"), foamPart = FindDeep(body, "Bucket_Foam");
            if (waterPart != null)
                waterPart.gameObject.SetActive(watered);
            if (foamPart != null)
                foamPart.gameObject.SetActive(watered && foamy);
            if (waterPart != null || foamPart != null)
                return root;
        }
        else
        {
            body = new GameObject("Bucket").transform;
            body.SetParent(root.transform, false);
            body.localPosition = new Vector3(0f, -0.4f, 0f);
            TrayVisual.Part(body, new Vector3(0f, 0.15f, 0f), new Vector3(0.3f, 0.15f, 0.3f), new Color(0.55f, 0.58f, 0.62f), PrimitiveType.Cylinder);
            TrayVisual.Part(root.transform, new Vector3(0f, -0.04f, 0f), new Vector3(0.3f, 0.01f, 0.01f), new Color(0.3f, 0.3f, 0.32f));
        }
        if (watered)
            TrayVisual.Part(body, new Vector3(0f, 0.26f, 0f), new Vector3(0.27f, 0.005f, 0.27f), new Color(0.35f, 0.5f, 0.6f), PrimitiveType.Cylinder);
        if (watered && foamy)
            TrayVisual.Part(body, new Vector3(0f, 0.28f, 0f), new Vector3(0.28f, 0.03f, 0.28f), new Color(0.96f, 0.97f, 1f), PrimitiveType.Sphere);
        return root;
    }

    // The shampoo jug in the hand (its bottom at the origin).
    public static GameObject ShampooVisual(Transform parent)
    {
        GameObject root = new GameObject("CarriedShampoo");
        root.transform.SetParent(parent, false);
        GameObject model = Resources.Load<GameObject>("WashKit/ShampooBottle");
        if (model != null)
        {
            ModelFit.Instantiate(model, root.transform, 0.32f, null, "ShampooModel");
            return root;
        }
        TrayVisual.Part(root.transform, new Vector3(0f, 0.13f, 0f), new Vector3(0.16f, 0.26f, 0.1f), new Color(0.15f, 0.5f, 0.85f));
        TrayVisual.Part(root.transform, new Vector3(0f, 0.28f, 0f), new Vector3(0.05f, 0.04f, 0.05f), new Color(0.95f, 0.85f, 0.2f), PrimitiveType.Cylinder);
        return root;
    }

    // The hose's spray gun (grip at the origin, the nozzle pointing along +Z); "Point_Nozzle"
    // marks where the water comes out.
    public static GameObject HoseNozzleVisual(Transform parent)
    {
        GameObject model = Resources.Load<GameObject>("WashKit/HoseNozzle");
        GameObject root;
        if (model != null)
        {
            // At its own size, the grip at the origin as modelled.
            root = Object.Instantiate(model, parent, false);
            root.name = "HoseNozzle";
            StripColliders(root.transform);
        }
        else
        {
            root = new GameObject("HoseNozzle");
            root.transform.SetParent(parent, false);
            Color body = new Color(0.95f, 0.55f, 0.1f), black = new Color(0.1f, 0.1f, 0.11f);
            TrayVisual.Part(root.transform, new Vector3(0f, -0.05f, 0f), new Vector3(0.035f, 0.1f, 0.04f), black);
            TrayVisual.Part(root.transform, new Vector3(0f, 0.01f, 0.06f), new Vector3(0.04f, 0.04f, 0.16f), body);
            TrayVisual.Part(root.transform, new Vector3(0f, 0.01f, 0.15f), new Vector3(0.03f, 0.03f, 0.03f), black, PrimitiveType.Cylinder)
                .transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
        }
        if (FindDeep(root.transform, "Point_Nozzle") == null)
        {
            Transform tip = new GameObject("Point_Nozzle").transform;
            tip.SetParent(root.transform, false);
            tip.localPosition = new Vector3(0f, 0.01f, 0.17f);
        }
        return root;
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

    private static void StripColliders(Transform root)
    {
        foreach (Collider collider in root.GetComponentsInChildren<Collider>(true))
            Object.Destroy(collider);
    }

    public static Transform FindDeep(Transform root, string name)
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
