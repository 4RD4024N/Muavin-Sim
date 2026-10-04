using UnityEngine;

// The company's look, saved on this machine with the career: the bus's paint (its own model's,
// or a colour picked in the livery editor) and the logo beside the company name - a shape, its
// colour and background, and up to three letters. The host's is what every bus in the game wears
// (BusLivery sends it to the others).
public static class LiveryStyle
{
    public enum Shape : byte { None, Circle, Square, Shield, Star, Hexagon, Diamond }

    public struct Style
    {
        public bool customPaint;
        public Color paint;
        public Shape shape;
        public Color logoColor;
        public Color logoBack;
        public string letters;
    }

    private const string Prefix = "Livery.";
    public static event System.Action Changed;

    public static Style Current
    {
        get
        {
            return new Style
            {
                customPaint = PlayerPrefs.GetInt(Prefix + "CustomPaint", 0) == 1,
                paint = Load("Paint", new Color(0.12f, 0.28f, 0.62f)),
                shape = (Shape)PlayerPrefs.GetInt(Prefix + "Shape", (int)Shape.Circle),
                logoColor = Load("LogoColor", Color.white),
                logoBack = Load("LogoBack", new Color(0.85f, 0.12f, 0.1f)),
                letters = PlayerPrefs.GetString(Prefix + "Letters", DefaultLetters()),
            };
        }
    }

    public static void Save(Style style)
    {
        PlayerPrefs.SetInt(Prefix + "CustomPaint", style.customPaint ? 1 : 0);
        Store("Paint", style.paint);
        PlayerPrefs.SetInt(Prefix + "Shape", (int)style.shape);
        Store("LogoColor", style.logoColor);
        Store("LogoBack", style.logoBack);
        PlayerPrefs.SetString(Prefix + "Letters", Clean(style.letters));
        SaveVault.Commit();
        Changed?.Invoke();
    }

    // Up to three letters, upper case (Turkish rules: i → İ).
    public static string Clean(string letters)
    {
        string upper = (letters ?? "").Trim().ToUpper(new System.Globalization.CultureInfo("tr-TR"));
        return upper.Length > 3 ? upper.Substring(0, 3) : upper;
    }

    // The company's initials, at most two (ANADOLU TURİZM → AT).
    private static string DefaultLetters()
    {
        string letters = "";
        foreach (string word in (PlayerProfile.Company ?? "").Split(' '))
        {
            if (word.Length > 0 && letters.Length < 2)
                letters += word[0];
        }
        return Clean(letters);
    }

    private static Color Load(string key, Color fallback)
    {
        string value = PlayerPrefs.GetString(Prefix + key, "");
        return ColorUtility.TryParseHtmlString("#" + value, out Color color) ? color : fallback;
    }

    private static void Store(string key, Color color) => PlayerPrefs.SetString(Prefix + key, ColorUtility.ToHtmlStringRGB(color));

    // Colours over the network as 0xRRGGBB.
    public static uint Pack(Color color)
    {
        Color32 c = color;
        return ((uint)c.r << 16) | ((uint)c.g << 8) | c.b;
    }

    public static Color Unpack(uint value) => new Color32((byte)(value >> 16), (byte)(value >> 8), (byte)value, 255);

    // --- The logo's badge (cached per shape and colours) ---

    private static readonly System.Collections.Generic.Dictionary<(Shape, uint, uint), Texture2D> badges =
        new System.Collections.Generic.Dictionary<(Shape, uint, uint), Texture2D>();

    // The shape filled with 'back', a ring of 'rim' round its edge, transparent outside.
    public static Texture2D Badge(Shape shape, Color back, Color rim)
    {
        var key = (shape, Pack(back), Pack(rim));
        if (badges.TryGetValue(key, out Texture2D cached) && cached != null)
            return cached;
        const int size = 128;
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Clamp, name = $"Logo_{shape}" };
        var pixels = new Color32[size * size];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                Vector2 p = new Vector2((x + 0.5f) / size * 2f - 1f, (y + 0.5f) / size * 2f - 1f); // -1..1
                float d = Distance(shape, p);          // < 0 inside
                float alpha = Mathf.Clamp01(0.5f - d * size * 0.5f);
                bool onRim = d > -0.09f;
                Color color = onRim ? rim : back;
                color.a = alpha;
                pixels[y * size + x] = color;
            }
        }
        texture.SetPixels32(pixels);
        texture.Apply(true);
        badges[key] = texture;
        return texture;
    }

    // Signed distance (roughly, in the -1..1 square) to the shape's edge.
    private static float Distance(Shape shape, Vector2 p)
    {
        switch (shape)
        {
            case Shape.Circle:
                return p.magnitude - 0.92f;
            case Shape.Square:
            {
                Vector2 q = new Vector2(Mathf.Abs(p.x), Mathf.Abs(p.y)) - new Vector2(0.72f, 0.72f);
                return Vector2.Max(q, Vector2.zero).magnitude + Mathf.Min(Mathf.Max(q.x, q.y), 0f) - 0.2f;
            }
            case Shape.Shield:
            {
                // Square shoulders, the sides curving in to a point at the bottom.
                float halfWidth = p.y > 0.1f ? 0.82f : Mathf.Lerp(0f, 0.82f, Mathf.Sqrt(Mathf.Clamp01((p.y + 0.95f) / 1.05f)));
                return Mathf.Max(Mathf.Abs(p.x) - halfWidth, p.y - 0.85f, -0.95f - p.y);
            }
            case Shape.Star:
            {
                float angle = Mathf.Atan2(p.x, p.y);
                float sector = Mathf.Repeat(angle, Mathf.PI * 2f / 5f) - Mathf.PI / 5f;
                float radius = Mathf.Lerp(0.42f, 0.95f, Mathf.Abs(sector) / (Mathf.PI / 5f) < 1f ? 1f - Mathf.Abs(sector) / (Mathf.PI / 5f) : 0f);
                return p.magnitude - radius;
            }
            case Shape.Hexagon:
            {
                Vector2 q = new Vector2(Mathf.Abs(p.x), Mathf.Abs(p.y));
                return Mathf.Max(q.x * 0.866f + q.y * 0.5f, q.y) - 0.86f;
            }
            case Shape.Diamond:
                return (Mathf.Abs(p.x) + Mathf.Abs(p.y)) * 0.707f - 0.66f;
            default:
                return 1f;
        }
    }
}
