using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

// The bus's outside mirrors, working: each glass shows the road behind, as a bus's convex mirror
// does - a camera on the glass looking back along the bus's side, its picture rendered into a
// texture on the glass, flipped left to right. Both show the same wide view whichever side
// they're on (the far one on the door side isn't narrower): the bus's own flank down the inner
// edge (bodyShare of the width), the lane beside it and the road behind, a little down so the
// horizon sits above the middle. The mirrors' own arms and heads are left out of the picture.
// Rendered only with the local camera nearby - in the cab, or someone standing at the front.
public class BusMirrors : MonoBehaviour
{
    [SerializeField] private Renderer[] glasses = new Renderer[0];   // a quad each, facing back
    [SerializeField] private float viewAngle = 32f;   // vertical field of view (degrees): a convex glass
    [SerializeField] private float bodyShare = 0.2f;  // how much of the width the bus's own side takes
    [SerializeField] private float downTilt = 3.5f;   // degrees the view points below level
    [SerializeField] private int resolution = 384;    // texture height at the highest quality; width by the glass's shape
    [SerializeField] private float activeDistance = 25f;

    private Camera[] cameras = new Camera[0];
    private RenderTexture[] textures = new RenderTexture[0];
    private Renderer[] ownParts = new Renderer[0];   // the mirrors' arms, heads and glasses
    private float nextCheck;
    private bool near;
    private Material[] glassMaterials = new Material[0];
    private float nextRender;
    private int turn;

    private void Start()
    {
        cameras = new Camera[glasses.Length];
        textures = new RenderTexture[glasses.Length];
        glassMaterials = new Material[glasses.Length];
        for (int i = 0; i < glasses.Length; i++)
        {
            Renderer glass = glasses[i];
            if (glass == null)
                continue;
            Material material = glass.material; // its own copy
            material.SetTextureScale("_BaseMap", new Vector2(-1f, 1f)); // a mirror's image is reversed
            material.SetTextureOffset("_BaseMap", new Vector2(1f, 0f));
            glassMaterials[i] = material;

            GameObject holder = new GameObject($"MirrorCamera_{i}");
            holder.transform.SetParent(transform, false);
            Camera camera = holder.AddComponent<Camera>();
            camera.enabled = false;
            camera.nearClipPlane = 0.12f; // clear of the mirror's own housing
            camera.farClipPlane = 300f; // a convex glass shows nothing useful further back
            camera.depth = -10f;
            var data = holder.AddComponent<UniversalAdditionalCameraData>();
            data.renderPostProcessing = false;
            data.renderShadows = false;
            data.requiresDepthTexture = false;
            data.requiresColorTexture = false;
            cameras[i] = camera;
        }
        MakeTextures();
        GraphicsQuality.Changed += MakeTextures;

        var parts = new System.Collections.Generic.List<Renderer>();
        foreach (Renderer renderer in GetComponentsInChildren<Renderer>(true))
        {
            if (renderer.name.StartsWith("Mirror"))
                parts.Add(renderer);
        }
        ownParts = parts.ToArray();
        RenderPipelineManager.beginCameraRendering += HideOwnParts;
        RenderPipelineManager.endCameraRendering += ShowOwnParts;
    }

    private void OnDestroy()
    {
        RenderPipelineManager.beginCameraRendering -= HideOwnParts;
        RenderPipelineManager.endCameraRendering -= ShowOwnParts;
        GraphicsQuality.Changed -= MakeTextures;
        ReleaseTextures();
    }

    // Each glass's picture, as sharp as the graphics quality has it (GraphicsQuality), made again
    // when that changes.
    private void MakeTextures()
    {
        ReleaseTextures();
        int height = Mathf.Min(resolution, GraphicsQuality.MirrorResolution);
        for (int i = 0; i < glasses.Length; i++)
        {
            if (glasses[i] == null || cameras[i] == null)
                continue;
            Vector3 size = glasses[i].transform.lossyScale;
            float aspect = Mathf.Clamp(Mathf.Abs(size.x / Mathf.Max(0.001f, size.y)), 0.1f, 4f);
            textures[i] = new RenderTexture(Mathf.Max(32, Mathf.RoundToInt(height * aspect)), height, 24) { name = $"Mirror_{i}" };
            cameras[i].targetTexture = textures[i];
            glassMaterials[i]?.SetTexture("_BaseMap", textures[i]);
        }
    }

    private void ReleaseTextures()
    {
        for (int i = 0; i < textures.Length; i++)
        {
            if (textures[i] == null)
                continue;
            if (i < cameras.Length && cameras[i] != null)
                cameras[i].targetTexture = null;
            textures[i].Release();
            Destroy(textures[i]);
            textures[i] = null;
        }
    }

    // A mirror doesn't see itself (or the other one's back).
    private void HideOwnParts(ScriptableRenderContext context, Camera camera) => SetPartsHidden(camera, true);
    private void ShowOwnParts(ScriptableRenderContext context, Camera camera) => SetPartsHidden(camera, false);

    private void SetPartsHidden(Camera camera, bool hidden)
    {
        if (System.Array.IndexOf(cameras, camera) < 0)
            return;
        foreach (Renderer part in ownParts)
        {
            if (part != null)
                part.forceRenderingOff = hidden;
        }
    }

    private void LateUpdate()
    {
        Camera viewer = Camera.main;
        if (viewer == null || cameras.Length == 0)
            return;

        if (Time.time >= nextCheck)
        {
            nextCheck = Time.time + 0.5f;
            near = (viewer.transform.position - transform.position).sqrMagnitude < activeDistance * activeDistance;
        }
        // One glass at a time, in turn, GraphicsQuality.MirrorRendersPerSecond in all (60 at the
        // highest: each at 30 Hz with two) - not one every frame
        // whatever the frame rate: every mirror is a whole second view of the scene to draw.
        int drawn = -1;
        if (near && Time.unscaledTime >= nextRender)
        {
            nextRender = Mathf.Max(nextRender + 1f / GraphicsQuality.MirrorRendersPerSecond, Time.unscaledTime);
            turn = (turn + 1) % cameras.Length;
            drawn = turn;
        }
        for (int i = 0; i < cameras.Length; i++)
        {
            if (cameras[i] != null)
                cameras[i].enabled = i == drawn;
        }

        for (int i = 0; i < cameras.Length; i++)
        {
            if (cameras[i] != null && cameras[i].enabled && glasses[i] != null)
                Aim(cameras[i], glasses[i].transform);
        }
    }

    private void Aim(Camera camera, Transform glass)
    {
        Vector3 up = transform.up;
        Vector3 back = transform.right; // the bus's front is its local -X
        // The side this mirror is on, away from the bus's middle.
        Vector3 outward = transform.forward * Mathf.Sign(Vector3.Dot(glass.position - transform.position, transform.forward));

        float width = Mathf.Abs(glass.lossyScale.x);
        float height = Mathf.Max(0.001f, Mathf.Abs(glass.lossyScale.y));
        camera.aspect = width / height;
        camera.fieldOfView = viewAngle;
        // Turned out from straight back so the bus's side fills only the inner bodyShare.
        float halfWidth = Mathf.Atan(Mathf.Tan(viewAngle * 0.5f * Mathf.Deg2Rad) * camera.aspect) * Mathf.Rad2Deg;
        float turnOut = halfWidth * (1f - 2f * bodyShare);
        Vector3 view = Quaternion.AngleAxis(turnOut, up) * back;
        if (Vector3.Dot(view, outward) < 0f)
            view = Quaternion.AngleAxis(-turnOut, up) * back;
        view = Quaternion.AngleAxis(downTilt, Vector3.Cross(up, view)) * view;
        camera.transform.SetPositionAndRotation(glass.position, Quaternion.LookRotation(view, up));
    }
}
