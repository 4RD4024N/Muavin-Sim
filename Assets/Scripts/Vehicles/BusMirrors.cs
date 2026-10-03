using UnityEngine;
using UnityEngine.Rendering.Universal;

// The bus's outside mirrors, working: each glass shows what a mirror there would - a camera at
// the driver's eye reflected in the glass's plane, looking through it, the near plane laid on
// the glass (oblique), rendered into a texture on the glass, flipped left to right. The glass
// is set a few degrees in toward the bus (adjustment) and down (tilt), so it shows down the bus's side to the
// road behind. The eye: the local player's head when they drive this bus in the cockpit view,
// else the driver's seat's eye point.
// Rendered only with the local camera nearby - in the cab, or someone standing at the front.
public class BusMirrors : MonoBehaviour
{
    [SerializeField] private Renderer[] glasses = new Renderer[0];   // a quad each, facing back
    [SerializeField] private Transform driverEye;
    [SerializeField] private float adjustment = 12f;  // degrees the glass turns in toward the bus
    [SerializeField] private float tilt = 11f;        // and down (the eye is under the glass: down the road, not the sky)
    [SerializeField] private int resolution = 384;    // texture height; width by the glass's shape
    [SerializeField] private float activeDistance = 25f;

    private Camera[] cameras = new Camera[0];
    private RenderTexture[] textures = new RenderTexture[0];
    private Vehicle vehicle;
    private float nextCheck;

    private void Start()
    {
        vehicle = GetComponent<Vehicle>();
        cameras = new Camera[glasses.Length];
        textures = new RenderTexture[glasses.Length];
        for (int i = 0; i < glasses.Length; i++)
        {
            Renderer glass = glasses[i];
            if (glass == null)
                continue;
            Vector3 size = glass.transform.lossyScale;
            float aspect = Mathf.Clamp(Mathf.Abs(size.x / Mathf.Max(0.001f, size.y)), 0.1f, 4f);
            textures[i] = new RenderTexture(Mathf.Max(32, Mathf.RoundToInt(resolution * aspect)), resolution, 24)
            {
                name = $"Mirror_{i}",
            };
            Material material = glass.material; // its own copy
            material.SetTexture("_BaseMap", textures[i]);
            material.SetTextureScale("_BaseMap", new Vector2(-1f, 1f)); // a mirror's image is reversed
            material.SetTextureOffset("_BaseMap", new Vector2(1f, 0f));

            GameObject holder = new GameObject($"MirrorCamera_{i}");
            holder.transform.SetParent(transform, false);
            Camera camera = holder.AddComponent<Camera>();
            camera.targetTexture = textures[i];
            camera.enabled = false;
            camera.nearClipPlane = 0.05f;
            camera.farClipPlane = 600f;
            camera.depth = -10f;
            var data = holder.AddComponent<UniversalAdditionalCameraData>();
            data.renderPostProcessing = false;
            data.renderShadows = false;
            data.requiresDepthTexture = false;
            data.requiresColorTexture = false;
            cameras[i] = camera;
        }
    }

    private void OnDestroy()
    {
        foreach (RenderTexture texture in textures)
        {
            if (texture != null)
                texture.Release();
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
            bool near = (viewer.transform.position - transform.position).sqrMagnitude < activeDistance * activeDistance;
            foreach (Camera camera in cameras)
            {
                if (camera != null)
                    camera.enabled = near;
            }
        }

        bool driving = vehicle != null && vehicle.IsOccupied && vehicle.IsSpawned
                       && vehicle.DriverClientId == vehicle.NetworkManager.LocalClientId;
        // The driver's own head in the cockpit view (it turns and leans); else the seat's eye
        // point (the outside camera, someone else driving, or nobody).
        Vector3 eye = driverEye != null ? driverEye.position : viewer.transform.position;
        if (driving && (viewer.transform.position - eye).sqrMagnitude < 1f)
            eye = viewer.transform.position;
        for (int i = 0; i < cameras.Length; i++)
        {
            if (cameras[i] != null && cameras[i].enabled && glasses[i] != null)
                Aim(cameras[i], glasses[i].transform, eye);
        }
    }

    private void Aim(Camera camera, Transform glass, Vector3 eye)
    {
        Vector3 center = glass.position;
        // The glass faces the driver; turned in toward the bus by the adjustment.
        Vector3 normal = glass.forward;
        if (Vector3.Dot(eye - center, normal) < 0f)
            normal = -normal;
        Vector3 inward = Vector3.ProjectOnPlane(transform.position - center, transform.up);
        float turn = Mathf.Sign(Vector3.Dot(Vector3.Cross(normal, inward), transform.up)) * adjustment;
        normal = Quaternion.AngleAxis(turn, transform.up) * normal;
        Vector3 across = Vector3.Cross(normal, transform.up).normalized;
        normal = Quaternion.AngleAxis(-tilt, across) * normal;

        // The eye's reflection, looking through the glass's middle.
        Vector3 mirrored = eye - 2f * Vector3.Dot(eye - center, normal) * normal;
        Vector3 look = center - mirrored;
        float distance = look.magnitude;
        camera.transform.SetPositionAndRotation(mirrored, Quaternion.LookRotation(look, transform.up));
        float height = Mathf.Abs(glass.lossyScale.y);
        float width = Mathf.Abs(glass.lossyScale.x);
        camera.aspect = width / Mathf.Max(0.001f, height);
        camera.fieldOfView = Mathf.Clamp(2f * Mathf.Atan(height * 0.5f / Mathf.Max(0.05f, distance)) * Mathf.Rad2Deg, 5f, 120f);
        camera.ResetProjectionMatrix();

        // Nothing between the reflected eye and the glass: the near plane on the glass, keeping
        // the driver's side of it.
        Vector4 plane = CameraSpacePlane(camera, center, normal);
        camera.projectionMatrix = camera.CalculateObliqueMatrix(plane);
    }

    private static Vector4 CameraSpacePlane(Camera camera, Vector3 point, Vector3 normal)
    {
        Matrix4x4 world = camera.worldToCameraMatrix;
        Vector3 p = world.MultiplyPoint(point + normal * 0.01f);
        Vector3 n = world.MultiplyVector(normal).normalized;
        return new Vector4(n.x, n.y, n.z, -Vector3.Dot(p, n));
    }
}
