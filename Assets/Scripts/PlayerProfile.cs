using UnityEngine;

// Who's playing on this machine: the conductor's name and their coach company (painted on the
// bus when they host). Saved with the career (PlayerPrefs).
public static class PlayerProfile
{
    private const string NameKey = "Profile.Name";
    private const string CompanyKey = "Profile.Company";

    public static bool Exists => !string.IsNullOrEmpty(PlayerPrefs.GetString(NameKey, ""));
    public static string Name => PlayerPrefs.GetString(NameKey, "Muavin");
    public static string Company => PlayerPrefs.GetString(CompanyKey, "Anadolu Turizm");

    // The conductor's uniform (Uniforms), worn on every peer (PlayerNetInfo).
    private const string UniformKey = "Profile.Uniform";
    public static event System.Action UniformChanged;
    public static int Uniform
    {
        get => Mathf.Clamp(PlayerPrefs.GetInt(UniformKey, 0), 0, Uniforms.All.Length - 1);
        set
        {
            PlayerPrefs.SetInt(UniformKey, Mathf.Clamp(value, 0, Uniforms.All.Length - 1));
            SaveVault.Commit();
            UniformChanged?.Invoke();
        }
    }

    public static void Save(string name, string company)
    {
        PlayerPrefs.SetString(NameKey, Clean(name, "Muavin", 24));
        PlayerPrefs.SetString(CompanyKey, Clean(company, "Anadolu Turizm", 28));
        SaveVault.Commit();
    }

    private static string Clean(string value, string fallback, int max)
    {
        value = (value ?? "").Trim();
        if (value.Length == 0)
            return fallback;
        return value.Length > max ? value.Substring(0, max) : value;
    }
}
