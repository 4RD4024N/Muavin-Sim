using UnityEngine;

// Places an imported model at a known size regardless of how it was authored (scale, origin
// offset): instantiated under a wrapper, uniformly scaled so its height matches, and moved so
// the bottom-center of its bounds sits at the wrapper's origin. Materialless models (which
// glTFast would give a generated default material) get the material passed in.
public static class ModelFit
{
    public static GameObject Instantiate(GameObject model, Transform parent, float height, Material material = null, string name = null)
    {
        GameObject wrapper = new GameObject(name ?? model.name);
        wrapper.transform.SetParent(parent, false);

        GameObject instance = Object.Instantiate(model, wrapper.transform, false);
        instance.transform.localPosition = Vector3.zero;
        instance.transform.localRotation = Quaternion.identity;
        instance.transform.localScale = Vector3.one;
        Fit(wrapper.transform, instance.transform, height);

        if (material != null)
        {
            foreach (Renderer renderer in instance.GetComponentsInChildren<Renderer>(true))
            {
                var materials = new Material[Mathf.Max(1, renderer.sharedMaterials.Length)];
                for (int i = 0; i < materials.Length; i++)
                    materials[i] = material;
                renderer.sharedMaterials = materials;
            }
        }

        foreach (Collider collider in instance.GetComponentsInChildren<Collider>(true))
        {
            if (Application.isPlaying)
                Object.Destroy(collider);
            else
                Object.DestroyImmediate(collider);
        }
        return wrapper;
    }

    // Scales 'content' (a child of 'wrapper') so its renderer bounds are 'height' tall in
    // the wrapper's space and sit bottom-center on the wrapper's origin.
    public static void Fit(Transform wrapper, Transform content, float height)
    {
        Renderer[] renderers = content.GetComponentsInChildren<Renderer>(true);
        if (renderers.Length == 0)
            return;

        Bounds bounds = LocalBounds(wrapper, renderers);
        float scale = height / Mathf.Max(0.0001f, bounds.size.y);
        content.localScale *= scale;

        bounds = LocalBounds(wrapper, renderers);
        content.localPosition -= new Vector3(bounds.center.x, bounds.min.y, bounds.center.z);
    }

    // From the meshes themselves (Renderer.bounds can lag a transform change made the same
    // frame, e.g. in the editor scene builder).
    private static Bounds LocalBounds(Transform space, Renderer[] renderers)
    {
        bool first = true;
        Bounds result = new Bounds();
        foreach (Renderer renderer in renderers)
        {
            MeshFilter filter = renderer.GetComponent<MeshFilter>();
            Mesh mesh = filter != null ? filter.sharedMesh : (renderer as SkinnedMeshRenderer)?.sharedMesh;
            if (mesh == null)
                continue;
            Bounds meshBounds = mesh.bounds;
            Vector3 c = meshBounds.center, e = meshBounds.extents;
            Matrix4x4 toSpace = space.worldToLocalMatrix * renderer.transform.localToWorldMatrix;
            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = c + Vector3.Scale(e, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                Vector3 local = toSpace.MultiplyPoint3x4(corner);
                if (first)
                {
                    result = new Bounds(local, Vector3.zero);
                    first = false;
                }
                else
                {
                    result.Encapsulate(local);
                }
            }
        }
        return result;
    }
}
