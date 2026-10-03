using UnityEngine;
using UnityEngine.UI;

// The local player's aim aids: a small dot at the screen center that opens into a ring when
// something can be used (PlayerController.AimingAtSomething), and the interaction prompt on a
// dark pill sized to its text, fading in - its key (the part before " - ") picked out in
// amber (Style). Added at run time to the owner's player.
public class AimHud : MonoBehaviour
{
    private const string KeyColor = "#FFC94A";
    private static Sprite dotSprite, ringSprite;

    private PlayerController player;
    private GameObject promptRoot;
    private Text promptText;
    private RectTransform plate;
    private CanvasGroup promptFade;
    private bool promptWasShown;
    private float promptShownAt;

    private Image dot, ring;
    private float open; // 0 dot, 1 ring

    // "E - Otur" -> the key in amber and bold, a wider gap; a prompt without a short key in
    // front stays as it is.
    public static string Style(string prompt)
    {
        if (string.IsNullOrEmpty(prompt))
            return prompt;
        int split = prompt.IndexOf(" - ", System.StringComparison.Ordinal);
        if (split <= 0 || split > 12)
            return prompt;
        return $"<color={KeyColor}><b>{prompt.Substring(0, split)}</b></color>   {prompt.Substring(split + 3)}";
    }

    public void Init(PlayerController owner, GameObject root, Text text)
    {
        player = owner;
        promptRoot = root;
        promptText = text;
        BuildPrompt();
        BuildCrosshair();
    }

    private void BuildPrompt()
    {
        if (promptRoot == null || promptText == null)
            return;
        // Same size on every screen (it was fixed pixels - tiny at 4K).
        CanvasScaler scaler = promptRoot.GetComponent<CanvasScaler>();
        if (scaler != null)
        {
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;
        }
        if (!promptRoot.TryGetComponent(out promptFade))
            promptFade = promptRoot.AddComponent<CanvasGroup>();
        promptFade.blocksRaycasts = promptFade.interactable = false;

        RectTransform textRect = promptText.rectTransform;
        textRect.sizeDelta = new Vector2(1200f, 44f);
        promptText.horizontalOverflow = HorizontalWrapMode.Overflow;
        promptText.supportRichText = true;
        promptText.fontSize = 24;
        if (!promptText.TryGetComponent(out Shadow shadow))
            shadow = promptText.gameObject.AddComponent<Shadow>();
        shadow.effectColor = new Color(0f, 0f, 0f, 0.6f);
        shadow.effectDistance = new Vector2(1f, -1f);

        GameObject plateObject = new GameObject("PromptPlate", typeof(RectTransform), typeof(Image));
        plateObject.transform.SetParent(promptRoot.transform, false);
        plateObject.transform.SetSiblingIndex(promptText.transform.GetSiblingIndex());
        plate = (RectTransform)plateObject.transform;
        plate.anchorMin = plate.anchorMax = plate.pivot = new Vector2(0.5f, 0.5f);
        plate.anchoredPosition = textRect.anchoredPosition;
        Image plateImage = UiTheme.ApplyPanelStyle(plateObject.GetComponent<Image>(), UiTheme.Panel);
        plateImage.raycastTarget = false;
    }

    private void BuildCrosshair()
    {
        dotSprite ??= Disc(32, 0f);
        ringSprite ??= Disc(64, 0.62f);
        GameObject canvasObject = new GameObject("CrosshairCanvas");
        canvasObject.transform.SetParent(transform, false);
        Canvas canvas = canvasObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 40;
        CanvasScaler scaler = canvasObject.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;
        dot = Mark(canvasObject.transform, "Dot", dotSprite);
        ring = Mark(canvasObject.transform, "Ring", ringSprite);
    }

    private static Image Mark(Transform parent, string name, Sprite sprite)
    {
        GameObject mark = new GameObject(name, typeof(RectTransform), typeof(Image));
        mark.transform.SetParent(parent, false);
        RectTransform rect = (RectTransform)mark.transform;
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
        Image image = mark.GetComponent<Image>();
        image.sprite = sprite;
        image.raycastTarget = false;
        return image;
    }

    private void LateUpdate()
    {
        if (player == null)
            return;

        // The crosshair: a 6 px dot, opening to a 26 px amber ring with a smaller dot.
        bool shown = player.CrosshairWanted;
        bool aiming = shown && player.AimingAtSomething;
        open = Mathf.MoveTowards(open, aiming ? 1f : 0f, Time.unscaledDeltaTime * 7f);
        float eased = Mathf.SmoothStep(0f, 1f, open);
        dot.enabled = ring.enabled = shown;
        if (shown)
        {
            Color white = new Color(1f, 1f, 1f, 0.85f);
            Color amber = new Color(1f, 0.79f, 0.29f, 0.95f);
            dot.rectTransform.sizeDelta = Vector2.one * Mathf.Lerp(6f, 4f, eased);
            dot.color = Color.Lerp(white, amber, eased);
            ring.rectTransform.sizeDelta = Vector2.one * Mathf.Lerp(10f, 26f, eased);
            Color ringColor = amber;
            ringColor.a = eased * 0.9f;
            ring.color = ringColor;
        }

        // The prompt: fades in over 0.15 s each time it appears; the plate hugs the text.
        if (promptRoot == null || plate == null)
            return;
        bool promptShown = promptRoot.activeInHierarchy;
        if (promptShown && !promptWasShown)
            promptShownAt = Time.unscaledTime;
        promptWasShown = promptShown;
        if (!promptShown)
            return;
        float age = Time.unscaledTime - promptShownAt;
        promptFade.alpha = Mathf.SmoothStep(0f, 1f, age / 0.15f);
        promptText.rectTransform.anchoredPosition = new Vector2(0f, -80f - (1f - promptFade.alpha) * 6f);
        plate.anchoredPosition = promptText.rectTransform.anchoredPosition;
        plate.sizeDelta = new Vector2(promptText.preferredWidth + 40f, 46f);
    }

    // An antialiased disc (inner = 0) or ring (inner = its hole's share of the radius).
    private static Sprite Disc(int size, float inner)
    {
        Texture2D texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
        float radius = size * 0.5f;
        Color32[] pixels = new Color32[size * size];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(radius, radius));
                float a = Mathf.Clamp01(radius - 0.5f - d + 0.5f);
                if (inner > 0f)
                    a *= Mathf.Clamp01(d - radius * inner + 0.5f);
                pixels[y * size + x] = new Color32(255, 255, 255, (byte)(a * 255f));
            }
        }
        texture.SetPixels32(pixels);
        texture.Apply(false, true);
        return Sprite.Create(texture, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f);
    }
}
