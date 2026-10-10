using UnityEngine;

// Small round icons drawn in code (cached): over passengers' heads and in the HUD's notices.
public static class WorldIcons
{
    public enum Kind { Ticket, Drink, Unhappy, Info, Success, Warning, Penalty }

    private static readonly Sprite[] sprites = new Sprite[7];

    public static Color ColorOf(Kind kind) => kind switch
    {
        Kind.Ticket => new Color(0.25f, 0.55f, 0.95f),
        Kind.Drink => new Color(0.95f, 0.62f, 0.15f),
        Kind.Unhappy => new Color(0.9f, 0.3f, 0.28f),
        Kind.Success => new Color(0.3f, 0.75f, 0.4f),
        Kind.Warning => new Color(0.95f, 0.68f, 0.18f),
        Kind.Penalty => new Color(0.9f, 0.3f, 0.28f),
        _ => new Color(0.3f, 0.6f, 0.95f),
    };

    public static Sprite Get(Kind kind)
    {
        int i = (int)kind;
        if (sprites[i] == null)
            sprites[i] = Draw(kind);
        return sprites[i];
    }

    // What a passenger asks for, drawn on the request's disc: a tea glass, a water bottle, a
    // cologne flask, a slice of cake, a juice box, a soda can, a coffee cup.
    private static readonly System.Collections.Generic.Dictionary<DrinkType, Sprite> drinkSprites =
        new System.Collections.Generic.Dictionary<DrinkType, Sprite>();

    public static Sprite ForDrink(DrinkType drink)
    {
        if (!drinkSprites.TryGetValue(drink, out Sprite sprite) || sprite == null)
            drinkSprites[drink] = sprite = Draw(Kind.Drink, (u, v) => DrinkGlyph(drink, u, v), $"Icon_{drink}");
        return sprite;
    }

    private static Sprite Draw(Kind kind) => Draw(kind, (u, v) => Glyph(kind, u, v), $"Icon_{kind}");

    private static Sprite Draw(Kind kind, System.Func<float, float, float> glyphAt, string name)
    {
        const int size = 96;
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, name = name };
        Color fill = ColorOf(kind);
        Color ink = Color.white;
        var pixels = new Color[size * size];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                // -1..1 across the icon, y up.
                float u = (x + 0.5f) / size * 2f - 1f, v = (y + 0.5f) / size * 2f - 1f;
                float r = Mathf.Sqrt(u * u + v * v);
                float disc = Mathf.Clamp01((0.96f - r) * size * 0.5f);
                float rim = Mathf.Clamp01((r - 0.86f) * size * 0.5f) * disc;
                float glyph = glyphAt(u, v);
                Color c = Color.Lerp(fill, ink, glyph);
                c = Color.Lerp(c, fill * 0.6f, rim);
                c.a = disc;
                pixels[y * size + x] = c;
            }
        }
        texture.SetPixels(pixels);
        texture.Apply();
        return Sprite.Create(texture, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), size);
    }

    // How much of the white symbol covers (u, v), anti-aliased a little.
    private static float Glyph(Kind kind, float u, float v)
    {
        float Box(float x0, float y0, float x1, float y1) =>
            Mathf.Clamp01(Mathf.Min(Mathf.Min(u - x0, x1 - u), Mathf.Min(v - y0, y1 - v)) * 40f);
        float Circle(float cx, float cy, float radius) => Mathf.Clamp01((radius - Mathf.Sqrt((u - cx) * (u - cx) + (v - cy) * (v - cy))) * 40f);
        float Ring(float cx, float cy, float radius, float width) =>
            Mathf.Clamp01((width * 0.5f - Mathf.Abs(Mathf.Sqrt((u - cx) * (u - cx) + (v - cy) * (v - cy)) - radius)) * 40f);
        switch (kind)
        {
            case Kind.Ticket: // a ticket with notched sides and a stub line
                return Mathf.Clamp01(Box(-0.52f, -0.3f, 0.52f, 0.3f) - Circle(-0.52f, 0f, 0.12f) - Circle(0.52f, 0f, 0.12f)
                                     - Box(0.18f, -0.22f, 0.22f, 0.22f) * 0.8f);
            case Kind.Drink: // a tea glass on a saucer
                return Mathf.Clamp01(Box(-0.24f, -0.3f, 0.24f, 0.42f) - Box(-0.16f, -0.22f, 0.16f, 0.42f) * 0.6f
                                     + Box(-0.42f, -0.46f, 0.42f, -0.36f));
            case Kind.Unhappy: // a frown
                return Mathf.Clamp01(Circle(-0.25f, 0.2f, 0.1f) + Circle(0.25f, 0.2f, 0.1f)
                                     + Ring(0f, -0.48f, 0.36f, 0.1f) * (v > -0.3f ? 1f : 0f));
            case Kind.Success: // a check
                float a = Mathf.Clamp01((0.07f - Mathf.Abs((v + 0.1f) - (-(u + 0.15f)))) * 40f) * (u > -0.45f && u < -0.12f ? 1f : 0f);
                float b = Mathf.Clamp01((0.07f - Mathf.Abs((v + 0.1f) - (u + 0.15f) * 1.25f + 0.0f)) * 40f) * (u > -0.15f && u < 0.45f ? 1f : 0f);
                return Mathf.Clamp01(a + b);
            case Kind.Warning: // !
            case Kind.Penalty:
                return Mathf.Clamp01(Box(-0.08f, -0.12f, 0.08f, 0.5f) + Circle(0f, -0.38f, 0.09f));
            default: // i
                return Mathf.Clamp01(Box(-0.08f, -0.5f, 0.08f, 0.15f) + Circle(0f, 0.38f, 0.09f));
        }
    }

    // The white shape of each request (u, v: -1..1 across the disc, y up).
    private static float DrinkGlyph(DrinkType drink, float u, float v)
    {
        float Box(float x0, float y0, float x1, float y1) =>
            Mathf.Clamp01(Mathf.Min(Mathf.Min(u - x0, x1 - u), Mathf.Min(v - y0, y1 - v)) * 40f);
        float Circle(float cx, float cy, float radius) => Mathf.Clamp01((radius - Mathf.Sqrt((u - cx) * (u - cx) + (v - cy) * (v - cy))) * 40f);
        float Ring(float cx, float cy, float radius, float width) =>
            Mathf.Clamp01((width * 0.5f - Mathf.Abs(Mathf.Sqrt((u - cx) * (u - cx) + (v - cy) * (v - cy)) - radius)) * 40f);
        // Between two heights, a width that changes linearly from 'w0' (at y0) to 'w1' (at y1).
        float Taper(float y0, float y1, float w0, float w1)
        {
            if (v < y0 || v > y1)
                return 0f;
            float half = Mathf.Lerp(w0, w1, (v - y0) / (y1 - y0)) * 0.5f;
            return Mathf.Clamp01(Mathf.Min(half - Mathf.Abs(u), Mathf.Min(v - y0, y1 - v)) * 40f);
        }
        switch (drink)
        {
            case DrinkType.Tea: // the tulip glass on its saucer, tea in it
                float glass = Mathf.Max(Taper(-0.28f, 0.02f, 0.26f, 0.18f), Taper(0.02f, 0.44f, 0.18f, 0.32f));
                float hollow = Mathf.Max(Taper(-0.2f, 0.02f, 0.14f, 0.08f), Taper(0.02f, 0.44f, 0.08f, 0.22f)) * (v > 0.12f ? 0.75f : 0f);
                return Mathf.Clamp01(glass - hollow + Box(-0.38f, -0.42f, 0.38f, -0.33f));
            case DrinkType.Water: // a bottle: cap, neck, shoulders, label band
                float bottle = Mathf.Max(Mathf.Max(Box(-0.06f, 0.42f, 0.06f, 0.52f), Box(-0.09f, 0.28f, 0.09f, 0.42f)),
                    Mathf.Max(Taper(0.12f, 0.28f, 0.32f, 0.18f), Box(-0.16f, -0.5f, 0.16f, 0.12f)));
                return Mathf.Clamp01(bottle - Box(-0.17f, -0.2f, 0.17f, -0.04f) * 0.55f);
            case DrinkType.Cologne: // a square flask with a long neck and cap, a drop beside it
                float flask = Mathf.Max(Box(-0.2f, -0.44f, 0.14f, 0.1f), Box(-0.07f, 0.1f, 0.01f, 0.3f));
                float cap = Box(-0.1f, 0.3f, 0.04f, 0.42f);
                float drop = Mathf.Max(Circle(0.33f, -0.05f, 0.09f), Taper(-0.05f, 0.18f, 0.17f, 0.0f) * (u > 0.2f ? 1f : 0f));
                float label = Box(-0.15f, -0.3f, 0.09f, -0.08f) * 0.5f;
                return Mathf.Clamp01(flask + cap + drop - label);
            case DrinkType.Cake: // a slice of layer cake from the side - tall at the back, sloping down - a cherry on top
                float slice = Box(-0.42f, -0.32f, 0.42f, 0.22f) * Mathf.Clamp01((0.22f - (u + 0.42f) * 0.3f - v) * 40f);
                float layer = Box(-0.42f, -0.1f, 0.42f, -0.03f) * 0.6f;
                return Mathf.Clamp01(slice - layer + Circle(-0.26f, 0.3f, 0.08f));
            case DrinkType.Juice: // a carton with a bent straw
                float box = Box(-0.22f, -0.46f, 0.22f, 0.22f);
                float straw = Mathf.Max(Box(0.06f, 0.22f, 0.12f, 0.46f), Box(0.06f, 0.4f, 0.28f, 0.46f));
                float fruit = Circle(0f, -0.14f, 0.11f) * 0.6f;
                return Mathf.Clamp01(box - fruit + straw);
            case DrinkType.Soda: // a can: rounded rims, a band
                float can = Mathf.Max(Box(-0.2f, -0.4f, 0.2f, 0.36f), Mathf.Max(Box(-0.16f, -0.46f, 0.16f, -0.38f), Box(-0.16f, 0.36f, 0.16f, 0.44f)));
                return Mathf.Clamp01(can - Box(-0.21f, -0.06f, 0.21f, 0.06f) * 0.55f);
            case DrinkType.Coffee: // a cup with a handle on a saucer, steam rising
                float cup = Taper(-0.26f, 0.12f, 0.34f, 0.46f);
                float handle = Ring(0.3f, -0.06f, 0.11f, 0.07f) * (u > 0.24f ? 1f : 0f);
                float steam = (Mathf.Clamp01((0.035f - Mathf.Abs(u - 0.06f * Mathf.Sin(v * 14f) + 0.08f)) * 40f)
                               + Mathf.Clamp01((0.035f - Mathf.Abs(u - 0.06f * Mathf.Sin(v * 14f + 2f) - 0.08f)) * 40f)) * (v > 0.2f && v < 0.48f ? 1f : 0f);
                return Mathf.Clamp01(cup + handle + steam + Box(-0.4f, -0.36f, 0.4f, -0.28f));
            default:
                return Glyph(Kind.Drink, u, v);
        }
    }
}
