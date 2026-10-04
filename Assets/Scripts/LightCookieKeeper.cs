using UnityEngine;

// A stopgap until there's a shader recording for this graphics API (ShaderWarmup): the
// headlamps draw their beam through a light cookie (BusExteriorLights), and URP turns its cookie
// shader keyword on only while some light with a cookie is in view - so by day the first flash
// of the headlamps switched every material in view to its cookie variant at once (cyan for
// seconds in the editor, a stall in a build). A light far too faint and small to see, with a
// cookie, kept in front of the camera, holds that keyword on from the start. Made by
// ShaderWarmup only when it has no recording to warm up.
public class LightCookieKeeper : MonoBehaviour
{
    private Light keeper;

    public static void Create()
    {
        GameObject host = new GameObject("LightCookieKeeper");
        DontDestroyOnLoad(host);
        host.AddComponent<LightCookieKeeper>();
    }

    private void Awake()
    {
        keeper = gameObject.AddComponent<Light>();
        keeper.type = LightType.Spot;
        keeper.range = 0.05f;
        keeper.spotAngle = 30f;
        keeper.intensity = 0.0001f;
        keeper.color = Color.white; // not black: a light giving nothing would be culled, keyword and all
        keeper.shadows = LightShadows.None;
        keeper.renderMode = LightRenderMode.ForcePixel;
        var cookie = new Texture2D(4, 4, TextureFormat.RGBA32, false, true) { name = "KeeperCookie", wrapMode = TextureWrapMode.Clamp };
        var pixels = new Color[16];
        for (int i = 0; i < pixels.Length; i++)
            pixels[i] = Color.white;
        cookie.SetPixels(pixels);
        cookie.Apply(false, true);
        keeper.cookie = cookie;
    }

    // A metre in front of whichever camera is drawing, inside its view (out of view it'd be culled
    // and the keyword dropped again).
    private void LateUpdate()
    {
        Camera view = Camera.main;
        if (view == null)
            return;
        Transform eye = view.transform;
        transform.SetPositionAndRotation(eye.position + eye.forward * Mathf.Max(1f, view.nearClipPlane * 4f), eye.rotation);
    }
}
