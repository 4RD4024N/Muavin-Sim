using UnityEngine;

// Materials made in code at run time start from these templates (Resources/RuntimeMaterials,
// made by the scene builder), not from Shader.Find or a bare CreatePrimitive: in a build only
// the shaders - and shader variants - some shipped material uses are there. Shader.Find came
// back empty there (the rain had no material), and CreatePrimitive gives the built-in pipeline's
// default material, which URP draws pink (the tea in the cup, the radar's pole). Each template
// carries the keywords it's used with (opaque, transparent, emissive), so those variants ship.
public static class RuntimeMaterials
{
    private static Material lit, litEmission, litTransparent, unlit, unlitTransparent, particles;

    public static Material Lit => Load(ref lit, "Lit");
    public static Material LitEmission => Load(ref litEmission, "LitEmission");
    public static Material LitTransparent => Load(ref litTransparent, "LitTransparent");
    public static Material Unlit => Load(ref unlit, "Unlit");
    public static Material UnlitTransparent => Load(ref unlitTransparent, "UnlitTransparent");
    public static Material ParticlesTransparent => Load(ref particles, "ParticlesUnlitTransparent");

    private static Material Load(ref Material cached, string name)
    {
        if (cached == null)
            cached = Resources.Load<Material>("RuntimeMaterials/" + name);
        return cached;
    }

    // A primitive in its own copy of the lit template (not the built-in default material).
    public static GameObject Primitive(PrimitiveType shape)
    {
        GameObject part = GameObject.CreatePrimitive(shape);
        if (Lit != null)
            part.GetComponent<Renderer>().sharedMaterial = new Material(Lit);
        return part;
    }
}
