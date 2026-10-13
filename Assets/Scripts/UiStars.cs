using UnityEngine;
using UnityEngine.UI;

// A row of five stars for the UI, filled to any half (the trip's rating, a passenger's review).
// The star is drawn here (the UI font has no star glyph): a five-pointed one, its edges smoothed.
public static class UiStars
{
    public static readonly Color Gold = new Color(1f, 0.79f, 0.29f);
    public static readonly Color Empty = new Color(1f, 1f, 1f, 0.16f);

    private static Sprite star;

    public static Sprite Star
    {
        get
        {
            if (star != null)
                return star;
            const int size = 128;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
            // The outline: ten corners alternating between the outer and the inner radius.
            var corners = new Vector2[10];
            for (int i = 0; i < 10; i++)
            {
                float angle = Mathf.PI / 2f + i * Mathf.PI / 5f;
                float radius = (i % 2 == 0 ? 0.48f : 0.2f) * size;
                corners[i] = new Vector2(size / 2f + Mathf.Cos(angle) * radius, size / 2f + Mathf.Sin(angle) * radius - size * 0.03f);
            }
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    // 4x4 samples a pixel: the edge anti-aliased.
                    int inside = 0;
                    for (int sy = 0; sy < 4; sy++)
                    for (int sx = 0; sx < 4; sx++)
                    {
                        if (Inside(corners, new Vector2(x + (sx + 0.5f) / 4f, y + (sy + 0.5f) / 4f)))
                            inside++;
                    }
                    pixels[y * size + x] = new Color32(255, 255, 255, (byte)(inside * 255 / 16));
                }
            }
            texture.SetPixels32(pixels);
            texture.Apply();
            star = Sprite.Create(texture, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f);
            star.name = "UiStar";
            return star;
        }
    }

    private static bool Inside(Vector2[] polygon, Vector2 p)
    {
        bool inside = false;
        for (int i = 0, j = polygon.Length - 1; i < polygon.Length; j = i++)
        {
            if ((polygon[i].y > p.y) != (polygon[j].y > p.y)
                && p.x < (polygon[j].x - polygon[i].x) * (p.y - polygon[i].y) / (polygon[j].y - polygon[i].y) + polygon[i].x)
                inside = !inside;
        }
        return inside;
    }

    // Five stars left to right from 'position' (the row's left edge, middle), each 'size' wide.
    // Returns the fills to pass to Set.
    public static Image[] Build(Transform parent, Vector2 position, float size, float gap = 4f)
    {
        var fills = new Image[5];
        for (int i = 0; i < 5; i++)
        {
            Vector2 at = position + new Vector2(i * (size + gap) + size / 2f, 0f);
            Image back = Make(parent, $"Star{i}", at, size, Empty);
            Image fill = Make(back.transform, "Fill", Vector2.zero, size, Gold);
            fill.type = Image.Type.Filled;
            fill.fillMethod = Image.FillMethod.Horizontal;
            fill.fillOrigin = 0;
            fill.fillAmount = 0f;
            fills[i] = fill;
        }
        return fills;
    }

    // 0-5, to any fraction (a half star half filled).
    public static void Set(Image[] fills, float stars)
    {
        if (fills == null)
            return;
        for (int i = 0; i < fills.Length; i++)
        {
            if (fills[i] != null)
                fills[i].fillAmount = Mathf.Clamp01(stars - i);
        }
    }

    private static Image Make(Transform parent, string name, Vector2 position, float size, Color color)
    {
        var obj = new GameObject(name, typeof(RectTransform), typeof(Image));
        obj.transform.SetParent(parent, false);
        var rect = (RectTransform)obj.transform;
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = position;
        rect.sizeDelta = new Vector2(size, size);
        Image image = obj.GetComponent<Image>();
        image.sprite = Star;
        image.color = color;
        image.raycastTarget = false;
        image.preserveAspect = true;
        return image;
    }
}
