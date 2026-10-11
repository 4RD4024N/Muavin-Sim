using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

// The game's own icon (Assets/Resources/Branding/MuavinSimIcon.png - a coach at sunset with a
// glass of tea; drawn by muavin-sim-assets/icon/MuavinSimArt.ps1, with the Steam library art) as
// the player's default icon: the exe, the window and the taskbar - and so a Steam shortcut to the
// exe. Set the first time the editor loads the scripts and the icon isn't already the default;
// imported uncompressed, with mipmaps for the intro (IntroSplash) that shows it smaller.
[InitializeOnLoad]
internal static class GameIconSetup
{
    private const string IconPath = "Assets/Resources/Branding/MuavinSimIcon.png";

    static GameIconSetup()
    {
        EditorApplication.delayCall += Ensure;
    }

    [MenuItem("Muavin/Oyun Simgesini Ayarla")]
    private static void Ensure()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
            return;
        if (AssetImporter.GetAtPath(IconPath) is TextureImporter importer
            && (importer.textureCompression != TextureImporterCompression.Uncompressed || !importer.mipmapEnabled || !importer.alphaIsTransparency))
        {
            importer.textureType = TextureImporterType.Default;
            importer.textureCompression = TextureImporterCompression.Uncompressed;
            importer.mipmapEnabled = true;
            importer.filterMode = FilterMode.Trilinear;
            importer.alphaIsTransparency = true;
            importer.maxTextureSize = 1024;
            importer.SaveAndReimport();
        }
        // Unity's splash on the intro's own dark (IntroSplash), so one runs into the other.
        Color splash = new Color(0.055f, 0.063f, 0.086f, 1f);
        if (PlayerSettings.SplashScreen.backgroundColor != splash)
            PlayerSettings.SplashScreen.backgroundColor = splash;
        Texture2D icon = AssetDatabase.LoadAssetAtPath<Texture2D>(IconPath);
        if (icon == null)
            return;
        Texture2D[] current = PlayerSettings.GetIcons(NamedBuildTarget.Unknown, IconKind.Any);
        if (current.Length > 0 && current[0] == icon)
            return;
        PlayerSettings.SetIcons(NamedBuildTarget.Unknown, new[] { icon }, IconKind.Any);
        AssetDatabase.SaveAssets();
        Debug.Log("[Icon] Oyun simgesi ayarlandı: " + IconPath);
    }
}
