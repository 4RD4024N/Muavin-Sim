using UnityEngine;
using UnityEngine.UI;

// Shared visual language for the game's UGUI overlays (lobby, ticket, settings, etc.) - one
// dark/accent color palette and a procedurally-generated rounded-rect sprite so panels don't
// all read as plain flat rectangles. Lives in Assets/Scripts (not Assets/Editor) because
// MultiplayerMenu.cs (a runtime script) needs it too, alongside PlayerSceneSetup's editor-time
// panel building - the sprite generation itself (Texture2D/Sprite.Create) works fine at
// runtime, there's just no per-frame cost since callers cache the result.
public static class UiTheme
{
    public static readonly Color Background = new Color(0.07f, 0.08f, 0.11f, 0.97f);
    public static readonly Color BackgroundDim = new Color(0.03f, 0.03f, 0.05f, 0.82f);
    public static readonly Color Surface = new Color(0.12f, 0.13f, 0.17f, 1f);
    public static readonly Color SurfaceRaised = new Color(0.16f, 0.18f, 0.23f, 1f);
    public static readonly Color Accent = new Color(0.30f, 0.62f, 0.96f, 1f);
    public static readonly Color TextPrimary = new Color(0.95f, 0.96f, 0.98f, 1f);
    public static readonly Color TextMuted = new Color(0.65f, 0.68f, 0.74f, 1f);
    public static readonly Color Success = new Color(0.35f, 0.78f, 0.45f, 1f);
    public static readonly Color Warning = new Color(0.95f, 0.65f, 0.25f, 1f);

    // The game's typeface (Rubik, Resources/Fonts - SIL OFL), the built-in font without it.
    private static Font font;
    public static Font Font => font != null ? font : font = Resources.Load<Font>("Fonts/Rubik") ?? Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

    // The material for 3D text (TextMesh) in the world: depth-tested (Resources/Shaders/Text3D),
    // fed the font's glyph atlas - kept current when the dynamic font rebuilds it.
    private static Material text3D;
    public static Material Text3DMaterial
    {
        get
        {
            if (text3D != null)
                return text3D;
            Shader shader = Shader.Find("Muavin/Text3D");
            if (shader == null)
                return Font.material;
            text3D = new Material(shader) { name = "Text3D" };
            text3D.mainTexture = Font.material.mainTexture;
            Font.textureRebuilt += rebuilt =>
            {
                if (rebuilt == Font && text3D != null)
                    text3D.mainTexture = rebuilt.material.mainTexture;
            };
            return text3D;
        }
    }

    // Lettering painted on a surface (the bus livery): one-sided, sits on the paint
    // (Resources/Shaders/PaintText3D).
    private static Material paintText;
    public static Material PaintTextMaterial
    {
        get
        {
            if (paintText != null)
                return paintText;
            Shader shader = Shader.Find("Muavin/PaintText3D");
            if (shader == null)
                return Text3DMaterial;
            paintText = new Material(shader) { name = "PaintText3D" };
            paintText.mainTexture = Font.material.mainTexture;
            Font.textureRebuilt += rebuilt =>
            {
                if (rebuilt == Font && paintText != null)
                    paintText.mainTexture = rebuilt.material.mainTexture;
            };
            return paintText;
        }
    }

    // Every TextMesh in the loaded scene drawn with it (the ones built at edit time).
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void UseDepthTestedText()
    {
        FixSceneText();
        UnityEngine.SceneManagement.SceneManager.sceneLoaded += (_, _) => FixSceneText();
    }

    private static void FixSceneText()
    {
        foreach (TextMesh text in Object.FindObjectsByType<TextMesh>(FindObjectsInactive.Include))
        {
            if (text.font == Font && text.TryGetComponent(out MeshRenderer renderer))
                renderer.sharedMaterial = Text3DMaterial;
        }
    }

    public static readonly Color Danger = new Color(0.94f, 0.36f, 0.32f, 1f);
    public static readonly Color Panel = new Color(0.06f, 0.07f, 0.1f, 0.78f); // HUD backdrops

    private static Sprite panelSprite;
    private static Sprite fieldSprite;
    private static Sprite buttonSprite;

    // A generous border (so the 9-slice corner radius reads clearly even on a small button)
    // rendered into a small texture once and cached for the rest of the process's lifetime -
    // every panel/button/field built (whether at edit time by PlayerSceneSetup or at runtime
    // by MultiplayerMenu) shares the same sprite instance instead of rasterizing a new one
    // per call.
    public static Sprite PanelSprite => panelSprite != null ? panelSprite : panelSprite = CreateRoundedSprite(64, 18, Color.white);
    public static Sprite FieldSprite => fieldSprite != null ? fieldSprite : fieldSprite = CreateRoundedSprite(32, 8, Color.white);
    public static Sprite ButtonSprite => buttonSprite != null ? buttonSprite : buttonSprite = CreateRoundedSprite(32, 10, Color.white);

    public static Image ApplyPanelStyle(Image image, Color color)
    {
        image.sprite = PanelSprite;
        image.type = Image.Type.Sliced;
        image.color = color;
        return image;
    }

    public static Image ApplyFieldStyle(Image image, Color color)
    {
        image.sprite = FieldSprite;
        image.type = Image.Type.Sliced;
        image.color = color;
        return image;
    }

    // Colors/transitions match Unity's default Button behavior (slightly brighter on
    // hover, darker while pressed) so buttons still feel interactive without needing a
    // custom script - just a properly configured ColorBlock on the built-in Button state.
    public static Button ApplyButtonStyle(Button button, Image image)
    {
        image.sprite = ButtonSprite;
        image.type = Image.Type.Sliced;
        image.color = Accent;

        // Button.colors multiplies these against the target graphic's own color (Accent,
        // set above), so 1.0 white = "no change", and the hover/press tints just need to
        // be brightness multipliers rather than absolute colors.
        ColorBlock colors = button.colors;
        colors.normalColor = Color.white;
        colors.highlightedColor = new Color(1.15f, 1.15f, 1.2f, 1f);
        colors.pressedColor = new Color(0.8f, 0.8f, 0.85f, 1f);
        colors.selectedColor = Color.white;
        colors.disabledColor = new Color(1f, 1f, 1f, 0.4f);
        button.colors = colors;

        return button;
    }

    // Renders a filled rounded-rect into a texture, then wraps it as a 9-sliced sprite -
    // this is the standard trick for getting rounded corners in UGUI without importing an
    // external art asset (which the CDN/import restrictions on this project's tooling can't
    // fetch anyway). Border thickness must exceed corner radius so the 9-slice doesn't
    // stretch the rounded corners themselves, only the flat edges/center.
    private static Sprite CreateRoundedSprite(int size, int cornerRadius, Color color)
    {
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            name = $"UiTheme_Rounded_{size}_{cornerRadius}",
            filterMode = FilterMode.Bilinear,
            wrapMode = TextureWrapMode.Clamp,
        };

        var pixels = new Color32[size * size];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                pixels[y * size + x] = InsideRoundedRect(x, y, size, cornerRadius) ? (Color32)color : new Color32(0, 0, 0, 0);
            }
        }

        texture.SetPixels32(pixels);
        texture.Apply(false, false);

        int border = cornerRadius + 2;
        Sprite sprite = Sprite.Create(
            texture,
            new Rect(0, 0, size, size),
            new Vector2(0.5f, 0.5f),
            100f,
            0,
            SpriteMeshType.FullRect,
            new Vector4(border, border, border, border));
        sprite.name = texture.name;

        return sprite;
    }

    private static bool InsideRoundedRect(int x, int y, int size, int radius)
    {
        float px = x + 0.5f;
        float py = y + 0.5f;
        float min = radius;
        float max = size - radius;

        if (px >= min && px <= max) return true;
        if (py >= min && py <= max) return true;

        float cx = px < min ? min : max;
        float cy = py < min ? min : max;
        float dx = px - cx;
        float dy = py - cy;
        return dx * dx + dy * dy <= radius * radius;
    }
}
