using UnityEngine;

// The rubbish passengers leave at their feet (Passenger's floor trash: 1 tissue, 2 newspaper,
// 3 crisp packet, 4 sunflower-seed shells) and the conductor's bin bag it's collected into.
// Models from Resources/Trash (Trash_Tissue, Trash_Newspaper, Trash_Chips, Trash_Seeds,
// TrashBag) when there, primitives otherwise.
public static class TrashVisual
{
    private static readonly string[] Names = { null, "Trash_Tissue", "Trash_Newspaper", "Trash_Chips", "Trash_Seeds" };
    // A little bigger than life: at the real sizes (1-5 cm) they were lost on the dark floor.
    private static readonly float[] Heights = { 0f, 0.08f, 0.04f, 0.055f, 0.02f };

    // One piece lying on the ground, its bottom at the origin. Under it a soft light ring
    // ("Marker", off at first): shown while the local player carries the bin bag (Passenger).
    public static GameObject Build(byte kind, Transform parent, int seed)
    {
        GameObject root = new GameObject("FloorTrash");
        root.transform.SetParent(parent, false);
        AddMarker(root.transform);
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

    private static Material markerMaterial;

    // A flat, faintly glowing ring on the floor around the piece (unlit, see-through).
    private static void AddMarker(Transform root)
    {
        GameObject marker = RuntimeMaterials.Primitive(PrimitiveType.Quad);
        Object.Destroy(marker.GetComponent<Collider>());
        marker.name = "Marker";
        marker.transform.SetParent(root, false);
        marker.transform.localPosition = new Vector3(0f, 0.004f, 0f);
        marker.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
        marker.transform.localScale = Vector3.one * 0.32f;
        if (markerMaterial == null && RuntimeMaterials.UnlitTransparent != null)
        {
            markerMaterial = new Material(RuntimeMaterials.UnlitTransparent) { name = "TrashMarker" };
            markerMaterial.mainTexture = RingTexture();
            markerMaterial.SetColor("_BaseColor", new Color(1f, 0.92f, 0.55f, 0.85f));
        }
        if (markerMaterial != null)
            marker.GetComponent<Renderer>().sharedMaterial = markerMaterial;
        marker.GetComponent<Renderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        marker.SetActive(false);
    }

    private static Texture2D RingTexture()
    {
        const int size = 64;
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, name = "TrashRing" };
        var pixels = new Color[size * size];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float u = (x + 0.5f) / size * 2f - 1f, v = (y + 0.5f) / size * 2f - 1f;
                float r = Mathf.Sqrt(u * u + v * v);
                float ring = Mathf.Clamp01(1f - Mathf.Abs(r - 0.78f) / 0.14f);
                float glow = Mathf.Clamp01(1f - r) * 0.25f;
                pixels[y * size + x] = new Color(1f, 1f, 1f, Mathf.Max(ring, glow) * (r < 1f ? 1f : 0f));
            }
        }
        texture.SetPixels(pixels);
        texture.Apply();
        return texture;
    }

    // The ring under a piece shown or hidden, pulsing softly while shown.
    public static void ShowMarker(GameObject piece, bool shown)
    {
        if (piece == null)
            return;
        Transform marker = piece.transform.Find("Marker");
        if (marker == null)
            return;
        if (marker.gameObject.activeSelf != shown)
            marker.gameObject.SetActive(shown);
        if (shown)
            marker.localScale = Vector3.one * (0.3f + 0.04f * Mathf.Sin(Time.time * 4f));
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
