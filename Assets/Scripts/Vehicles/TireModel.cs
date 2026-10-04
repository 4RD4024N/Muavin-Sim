using UnityEngine;

// Which tire model the bus drives on, on the machine that drives it (a setting, ESC menu):
// classic - each tire pushes the hull as hard as the engine asks, up to its grip, its wheel
// always rolling with the road; or the wheel-speed model (experimental) - each wheel turning at
// its own speed, so wheels spin, lock and slide (VehicleWheel.ApplyTireForcesWithSpin).
public static class TireModel
{
    private const string PrefKey = "Settings.AdvancedTires";
    private static int cached = -1; // read once: asked every physics step

    public static bool Advanced
    {
        get
        {
            if (cached < 0)
                cached = PlayerPrefs.GetInt(PrefKey, 0);
            return cached == 1;
        }
        set
        {
            cached = value ? 1 : 0;
            PlayerPrefs.SetInt(PrefKey, cached);
            SaveVault.Commit(soon: true);
        }
    }
}
