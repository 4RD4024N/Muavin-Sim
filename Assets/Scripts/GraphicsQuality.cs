using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

// The graphics quality (ESC menu: Düşük / Orta / Yüksek), for slower machines than the one the
// game was tuned on. Each level sets the render pipeline (render scale with FSR upscaling,
// shadows, the lamps' shadows, ambient occlusion, half-size textures at the lowest) and what
// the game itself draws: the mirrors'
// resolution and rate (BusMirrors), how far small things and the route are drawn (RouteCulling),
// how many street lamps cast real light (StreetLights) and how many people stand about
// (RestStopCrowd, the terminal's vendors). The first time, the
// level is picked from the graphics card's memory; after that it's the player's choice
// (PlayerPrefs, kept in the save file like the other settings).
//
// The pipeline asset is changed in place: in a build nothing is saved back, in the editor the
// values it started with are put back when play stops.
public static class GraphicsQuality
{
    public enum Level { Low, Medium, High }

    private const string PrefKey = "Settings.GraphicsQuality";
    private static Level? current;

    public static event System.Action Changed;

    public static Level Current
    {
        get
        {
            if (current == null)
                current = PlayerPrefs.HasKey(PrefKey) ? (Level)Mathf.Clamp(PlayerPrefs.GetInt(PrefKey), 0, 2) : Detect();
            return current.Value;
        }
    }

    public static string Name(Level level) => level == Level.Low ? "Düşük" : level == Level.Medium ? "Orta" : "Yüksek";

    // A first guess from the graphics card's memory: 8 GB and up high, 4 GB and up medium.
    private static Level Detect()
    {
        int memory = SystemInfo.graphicsMemorySize;
        return memory >= 7500 ? Level.High : memory >= 3500 ? Level.Medium : Level.Low;
    }

    public static void Set(Level level)
    {
        current = level;
        PlayerPrefs.SetInt(PrefKey, (int)level);
        SaveVault.Commit(soon: true);
        Apply();
        Changed?.Invoke();
    }

    public static void Cycle() => Set(Current == Level.High ? Level.Low : (Level)((int)Current + 1));

    // --- What the game draws ---

    // The mirrors' texture height (px) and how many mirror pictures a second in all.
    public static int MirrorResolution => Pick(192, 288, 384);
    public static float MirrorRendersPerSecond => Pick(20f, 40f, 60f);
    // RouteCulling: a thing is drawn out to this many times its size; nothing past MaxViewRange.
    public static float KeepPerMeter => Pick(60f, 80f, 100f);
    public static float MaxViewRange => Pick(900f, 1200f, 1600f);
    // Share of the people standing and sitting about (the rest stop's crowd, vendors' customers).
    public static float CrowdShare => Pick(0.4f, 0.7f, 1f);
    // Real lights at the street lamps nearest the camera after dark (StreetLights; the rest only glow).
    public static int StreetLights => Pick(8, 16, 24);
    // Share of the rain and snow drops (WorldEnvironment's emission).
    public static float ParticleShare => Pick(0.35f, 0.65f, 1f);

    private static T Pick<T>(T low, T medium, T high) => Current == Level.Low ? low : Current == Level.Medium ? medium : high;

    // --- The render pipeline ---

    private const BindingFlags Field = BindingFlags.NonPublic | BindingFlags.Instance;
    private static readonly string[] Saved =
    {
        "m_RenderScale", "m_UpscalingFilter", "m_ShadowDistance", "m_ShadowCascadeCount", "m_MainLightShadowmapResolution",
        "m_SoftShadowsSupported", "m_AdditionalLightShadowsSupported", "m_Cascade2Split", "m_Cascade4Split",
    };
    private static readonly Dictionary<string, object> originalAo = new Dictionary<string, object>();
    private static readonly Dictionary<string, object> original = new Dictionary<string, object>();
    private static bool? originalAmbientOcclusion;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Init()
    {
        Apply();
        if (Application.isEditor)
            Application.quitting += Restore;
    }

    private static void Apply()
    {
        if (!(GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset asset))
            return;
        Remember(asset);
        Level level = Current;
        asset.renderScale = level == Level.Low ? 0.75f : 1f;
        asset.upscalingFilter = level == Level.Low ? UpscalingFilterSelection.FSR : UpscalingFilterSelection.Auto;
        // The sun's shadows out past the bus and the buildings by the road (they stopped at 50 m,
        // and everything further lay flat), in cascades sharp around the cab: high 4 m / 15 m /
        // 45 m / 120 m.
        asset.shadowDistance = level == Level.Low ? 40f : level == Level.Medium ? 80f : 120f;
        asset.shadowCascadeCount = level == Level.Low ? 1 : level == Level.Medium ? 2 : 4;
        asset.cascade2Split = 0.2f;
        asset.cascade4Split = new Vector3(0.035f, 0.125f, 0.375f);
        asset.mainLightShadowmapResolution = level == Level.Low ? 1024 : 2048;
        SetField(asset, "m_SoftShadowsSupported", level != Level.Low);
        SetField(asset, "m_AdditionalLightShadowsSupported", level == Level.High); // headlamps, street lamps
        AmbientOcclusion(asset, level != Level.Low);
        // Contact shading where things meet (seats on the floor, the kerb, the bus on the road),
        // on the ambient light only - over the direct light too it greyed the sunlit faces.
        AmbientOcclusionSettings(asset, level == Level.High
            ? new Dictionary<string, object> { { "Intensity", 0.85f }, { "Radius", 0.45f }, { "DirectLightingStrength", 0.15f }, { "AfterOpaque", false }, { "Downsample", false }, { "Samples", 1 }, { "BlurQuality", 0 } }
            : new Dictionary<string, object> { { "Intensity", 0.7f }, { "Radius", 0.35f }, { "DirectLightingStrength", 0.15f }, { "AfterOpaque", false }, { "Downsample", true }, { "Samples", 2 }, { "BlurQuality", 1 } });
        // Low: every texture at half size (a quarter of the video memory), the model files' too.
        QualitySettings.globalTextureMipmapLimit = level == Level.Low ? 1 : 0;
    }

    private static void Remember(UniversalRenderPipelineAsset asset)
    {
        if (!Application.isEditor || original.Count > 0)
            return;
        foreach (string name in Saved)
        {
            FieldInfo field = typeof(UniversalRenderPipelineAsset).GetField(name, Field);
            if (field != null)
                original[name] = field.GetValue(asset);
        }
        ScriptableRendererFeature ssao = FindAmbientOcclusion(asset);
        if (ssao != null)
        {
            originalAmbientOcclusion = ssao.isActive;
            object settings = AoSettings(ssao);
            if (settings != null)
            {
                foreach (FieldInfo field in settings.GetType().GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                    originalAo[field.Name] = field.GetValue(settings);
            }
        }
    }

    // Play stopping in the editor: the asset as it was (it's the project's own file).
    private static void Restore()
    {
        if (!(GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset asset))
            return;
        foreach (KeyValuePair<string, object> saved in original)
            typeof(UniversalRenderPipelineAsset).GetField(saved.Key, Field)?.SetValue(asset, saved.Value);
        if (originalAmbientOcclusion.HasValue)
            FindAmbientOcclusion(asset)?.SetActive(originalAmbientOcclusion.Value);
        if (originalAo.Count > 0)
            AmbientOcclusionSettings(asset, originalAo);
        QualitySettings.globalTextureMipmapLimit = 0;
    }

    private static void SetField(UniversalRenderPipelineAsset asset, string name, object value)
    {
        typeof(UniversalRenderPipelineAsset).GetField(name, Field)?.SetValue(asset, value);
    }

    private static void AmbientOcclusion(UniversalRenderPipelineAsset asset, bool on)
    {
        ScriptableRendererFeature ssao = FindAmbientOcclusion(asset);
        if (ssao != null && ssao.isActive != on)
            ssao.SetActive(on);
    }

    // The ambient occlusion feature's settings (an internal class: by its fields' names).
    private static object AoSettings(ScriptableRendererFeature ssao) =>
        ssao?.GetType().GetField("m_Settings", BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(ssao);

    private static void AmbientOcclusionSettings(UniversalRenderPipelineAsset asset, Dictionary<string, object> values)
    {
        object settings = AoSettings(FindAmbientOcclusion(asset));
        if (settings == null)
            return;
        foreach (KeyValuePair<string, object> value in values)
        {
            FieldInfo field = settings.GetType().GetField(value.Key, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (field == null)
                continue;
            object v = value.Value;
            if (field.FieldType.IsEnum && !(v is System.Enum))
                v = System.Enum.ToObject(field.FieldType, System.Convert.ToInt32(v));
            field.SetValue(settings, v);
        }
    }

    private static ScriptableRendererFeature FindAmbientOcclusion(UniversalRenderPipelineAsset asset)
    {
        foreach (ScriptableRendererData data in asset.rendererDataList)
        {
            if (data == null)
                continue;
            foreach (ScriptableRendererFeature feature in data.rendererFeatures)
            {
                if (feature != null && feature.GetType().Name == "ScreenSpaceAmbientOcclusion")
                    return feature;
            }
        }
        return null;
    }
}
