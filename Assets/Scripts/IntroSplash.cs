using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

// The game's own short intro after Unity's splash, once per launch (about 2.6 s; a key, a click or
// a pad button skips to its fade): on a dark screen the game's icon - the coach at sunset with a
// glass of tea - pulls in from the left along a road line, brakes, settles on its springs with a
// hiss of the air brakes, the title spells itself out under it, a glint runs across the icon, and
// it all fades into the title menu. Built in code over everything; not in batch mode (the tests).
public class IntroSplash : MonoBehaviour
{
    private const float Length = 2.6f;
    private const float FadeOut = 0.45f;
    private const float Arrive = 0.55f;   // the coach stopped
    private const string Title = "MUAVİN SİM";
    private const string Tagline = "ŞEHİRLERARASI YOLCULUK";
    private static readonly Color Back = new Color(0.055f, 0.063f, 0.086f, 1f);
    private static readonly Color Amber = new Color(1f, 0.69f, 0.18f, 1f);

    private static bool shown;
    private float t;
    private bool hissed;
    private CanvasGroup group;
    private RectTransform icon, road, glint;
    private RawImage glow;
    private Text title, tagline;
    private AudioSource voice;

    // Entering play mode without a domain reload keeps statics: shown again each time.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlay() => shown = false;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Create()
    {
        if (shown || Application.isBatchMode)
            return;
        shown = true;
        GameObject root = new GameObject("IntroSplash");
        DontDestroyOnLoad(root);
        root.AddComponent<IntroSplash>().Build();
    }

    private void Build()
    {
        Canvas canvas = gameObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = short.MaxValue; // over the menu and the loading screen
        CanvasScaler scaler = gameObject.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;
        gameObject.AddComponent<GraphicRaycaster>(); // the backdrop takes the clicks meant for the menu under it
        group = gameObject.AddComponent<CanvasGroup>();

        Image backdrop = Make<Image>("Backdrop", transform);
        Stretch(backdrop.rectTransform);
        backdrop.color = Back;

        // A warm glow behind the coach, the icon's sunset spilling out.
        glow = Make<RawImage>("Glow", transform);
        glow.texture = RadialTexture();
        glow.color = new Color(1f, 0.55f, 0.2f, 0f);
        glow.raycastTarget = false;
        Place(glow.rectTransform, new Vector2(0f, 70f), new Vector2(1100f, 1100f));

        Image line = Make<Image>("Road", transform);
        line.color = new Color(1f, 0.85f, 0.6f, 0.22f);
        line.raycastTarget = false;
        road = line.rectTransform;
        Place(road, new Vector2(0f, -115f), new Vector2(0f, 4f));

        // The icon, with a glint that runs across it (clipped to its square).
        RectTransform frame = Make<RectMask2D>("Icon", transform).rectTransform;
        icon = frame;
        Place(icon, new Vector2(-1100f, 70f), new Vector2(360f, 360f));
        RawImage picture = Make<RawImage>("Picture", frame);
        picture.texture = Resources.Load<Texture2D>("Branding/MuavinSimIcon");
        picture.raycastTarget = false;
        Stretch(picture.rectTransform);
        RawImage shine = Make<RawImage>("Glint", frame);
        shine.texture = BandTexture();
        shine.color = new Color(1f, 1f, 1f, 0.5f);
        shine.raycastTarget = false;
        glint = shine.rectTransform;
        Place(glint, new Vector2(-420f, 0f), new Vector2(110f, 560f));
        glint.localRotation = Quaternion.Euler(0f, 0f, -22f);

        title = Make<Text>("Title", transform);
        title.font = UiTheme.Font;
        title.fontSize = 96;
        title.fontStyle = FontStyle.Bold;
        title.alignment = TextAnchor.MiddleCenter;
        title.horizontalOverflow = HorizontalWrapMode.Overflow;
        title.supportRichText = true;
        title.raycastTarget = false;
        Outline outline = title.gameObject.AddComponent<Outline>();
        outline.effectColor = new Color(0f, 0f, 0f, 0.55f);
        outline.effectDistance = new Vector2(3f, -3f);
        Place(title.rectTransform, new Vector2(0f, -190f), new Vector2(1400f, 130f));

        tagline = Make<Text>("Tagline", transform);
        tagline.font = UiTheme.Font;
        tagline.fontSize = 30;
        tagline.alignment = TextAnchor.MiddleCenter;
        tagline.horizontalOverflow = HorizontalWrapMode.Overflow;
        tagline.color = new Color(UiTheme.TextMuted.r, UiTheme.TextMuted.g, UiTheme.TextMuted.b, 0f);
        tagline.text = Tagline;
        tagline.raycastTarget = false;
        Place(tagline.rectTransform, new Vector2(0f, -268f), new Vector2(1000f, 50f));

        voice = gameObject.AddComponent<AudioSource>();
        voice.playOnAwake = false;
        voice.spatialBlend = 0f;
        voice.volume = 0.35f;
        voice.clip = ProceduralAudio.AirHiss("IntroBrakeHiss", 0.7f, 0.2f, 1400f, 7000f, 97);
        Animate(0f);
    }

    private void Update()
    {
        // The first frames after the scene load can be long: the intro mustn't jump over its start.
        t += Mathf.Min(Time.unscaledDeltaTime, 1f / 30f);
        if (t > 0.15f && t < Length - FadeOut && SkipPressed())
            t = Length - FadeOut;
        if (t >= Length)
        {
            Destroy(gameObject);
            return;
        }
        Animate(t);
    }

    private static bool SkipPressed()
    {
        return (Keyboard.current != null && Keyboard.current.anyKey.wasPressedThisFrame)
            || (Mouse.current != null && (Mouse.current.leftButton.wasPressedThisFrame || Mouse.current.rightButton.wasPressedThisFrame))
            || (Gamepad.current != null && (Gamepad.current.buttonSouth.wasPressedThisFrame || Gamepad.current.startButton.wasPressedThisFrame));
    }

    private void Animate(float time)
    {
        // The coach pulls in, braking to a stop (decelerating), bobbing a little on the way.
        float drive = Mathf.Clamp01(time / Arrive);
        float x = Mathf.Lerp(-1100f, 0f, 1f - Mathf.Pow(1f - drive, 3f));
        float bob = drive < 1f ? Mathf.Sin(time * 38f) * 3f * (1f - drive) : 0f;
        // Stopped: it settles on its springs - a dip that rings out.
        float settle = time > Arrive ? Mathf.Sin((time - Arrive) * 22f) * Mathf.Exp(-(time - Arrive) * 7f) : 0f;
        icon.anchoredPosition = new Vector2(x, 70f + bob - settle * 6f);
        icon.localScale = new Vector3(1f + settle * 0.025f, 1f - settle * 0.04f, 1f);
        if (!hissed && time >= Arrive)
        {
            hissed = true;
            if (voice.clip != null)
                voice.Play();
        }

        road.sizeDelta = new Vector2(Mathf.Lerp(0f, 1500f, Smooth(time / 0.6f)), 4f);
        glow.color = new Color(glow.color.r, glow.color.g, glow.color.b, 0.32f * Smooth((time - 0.2f) / 0.6f));

        // The title, letter by letter.
        var built = new System.Text.StringBuilder();
        for (int i = 0; i < Title.Length; i++)
        {
            float a = Smooth((time - 0.75f - i * 0.06f) / 0.15f);
            Color color = i >= 7 ? Amber : Color.white;
            built.Append("<color=#").Append(ColorUtility.ToHtmlStringRGB(color)).Append(((int)(a * 255f)).ToString("X2")).Append('>')
                 .Append(Title[i]).Append("</color>");
        }
        title.text = built.ToString();
        title.rectTransform.anchoredPosition = new Vector2(0f, Mathf.Lerp(-172f, -190f, Smooth((time - 0.75f) / 0.5f)));

        glint.anchoredPosition = new Vector2(Mathf.Lerp(-420f, 420f, Smooth((time - 1.1f) / 0.4f)), 0f);
        Color tag = tagline.color;
        tag.a = Smooth((time - 1.3f) / 0.4f);
        tagline.color = tag;

        group.alpha = 1f - Smooth((time - (Length - FadeOut)) / FadeOut);
    }

    private static float Smooth(float x)
    {
        x = Mathf.Clamp01(x);
        return x * x * (3f - 2f * x);
    }

    private static T Make<T>(string name, Transform parent) where T : Component
    {
        GameObject child = new GameObject(name, typeof(RectTransform));
        child.transform.SetParent(parent, false);
        return child.AddComponent<T>();
    }

    private static void Stretch(RectTransform rect)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;
    }

    private static void Place(RectTransform rect, Vector2 position, Vector2 size)
    {
        rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = position;
        rect.sizeDelta = size;
    }

    // White fading out from the middle (the glow) and across (the glint's soft band).
    private static Texture2D RadialTexture()
    {
        const int size = 128;
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(size / 2f, size / 2f)) / (size / 2f);
                float a = Mathf.Clamp01(1f - d);
                texture.SetPixel(x, y, new Color(1f, 1f, 1f, a * a));
            }
        texture.Apply();
        return texture;
    }

    private static Texture2D BandTexture()
    {
        const int width = 64;
        var texture = new Texture2D(width, 1, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
        for (int x = 0; x < width; x++)
        {
            float a = Mathf.Sin((x + 0.5f) / width * Mathf.PI);
            texture.SetPixel(x, 0, new Color(1f, 1f, 1f, a * a));
        }
        texture.Apply();
        return texture;
    }
}
