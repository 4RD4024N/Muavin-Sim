using System.Collections.Generic;
using System.IO;
using UnityEngine;

// Everything the game keeps on this machine - the career, the skills, the profile, the settings
// - lives in PlayerPrefs (the registry on Windows) and is mirrored to a file next to it
// (Application.persistentDataPath/save.json, written to a temp file and swapped in, the one
// before kept as save.json.bak). Starting up, if the registry has lost it (wiped, or older than
// the file - a crash between the two writes), it comes back from the file. Everything that
// saves goes through Commit: the career and profile at once, sliders a moment later.
public static class SaveVault
{
    private const string StampKey = "Save.Stamp";

    // What's kept, and its kind.
    private static readonly (string key, char kind)[] Keys =
    {
        ("Career.Money", 'i'), ("Career.Xp", 'i'), ("Career.Trips", 'i'), ("Skills.Unlocked", 's'),
        ("Profile.Name", 's'), ("Profile.Company", 's'), ("Guide.FirstTripDone", 'i'),
        ("Settings.MouseSensitivity", 'f'), ("Settings.MasterVolume", 'f'), ("Settings.MusicVolume", 'f'),
        ("Settings.EffectsVolume", 'f'), ("Settings.FieldOfView", 'f'), ("Settings.CameraDistance", 'f'),
        ("Settings.HeadBob", 'i'), ("Settings.GraphicsQuality", 'i'), ("Fleet.Owned", 's'), ("Fleet.Active", 's'),
        ("Livery.CustomPaint", 'i'), ("Livery.Paint", 's'), ("Livery.Shape", 'i'), ("Livery.LogoColor", 's'),
        ("Livery.LogoBack", 's'), ("Livery.Letters", 's'),
        ("Lines.Standing", 's'), ("Company.Fleet", 's'), ("Company.Assign", 's'), ("Profile.Uniform", 'i'),
    };

    // ... and every bus's modifications (BusMods: what's fitted, and what's been bought).
    private static IEnumerable<(string key, char kind)> AllKeys()
    {
        foreach ((string key, char kind) entry in Keys)
            yield return entry;
        foreach (BusCatalog.Spec spec in BusCatalog.All)
        {
            yield return ($"Mods.{spec.id}", 's');
            for (int half = 0; half < 4; half++)
                yield return ($"Mods.{spec.id}.Owned{half}", 's');
        }
    }

    [System.Serializable]
    private class Entry
    {
        public string key;
        public string kind;
        public string value;
    }

    [System.Serializable]
    private class Snapshot
    {
        public int stamp;
        public List<Entry> entries = new List<Entry>();
    }

    private static string FilePath => Path.Combine(Application.persistentDataPath, "save.json");
    private static bool dirty;
    private static float writeAt;
    private static Pump pump;

    public static string LastError { get; private set; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Load()
    {
        Snapshot file = Read(FilePath) ?? Read(FilePath + ".bak");
        int prefsStamp = PlayerPrefs.GetInt(StampKey, 0);
        if (file != null && file.stamp > prefsStamp)
        {
            foreach (Entry e in file.entries)
            {
                switch (e.kind)
                {
                    case "i": if (int.TryParse(e.value, out int i)) PlayerPrefs.SetInt(e.key, i); break;
                    case "f": if (float.TryParse(e.value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float f)) PlayerPrefs.SetFloat(e.key, f); break;
                    default: PlayerPrefs.SetString(e.key, e.value ?? ""); break;
                }
            }
            PlayerPrefs.SetInt(StampKey, file.stamp);
            PlayerPrefs.Save();
            Debug.Log($"[Save] Restored from {FilePath} (file {file.stamp} > registry {prefsStamp}).");
        }
        else if (file == null && PlayerPrefs.HasKey("Profile.Name"))
        {
            Write(); // a career from before the file existed: mirror it now
        }

        GameObject host = new GameObject("SaveVault");
        Object.DontDestroyOnLoad(host);
        host.hideFlags = HideFlags.HideInHierarchy;
        pump = host.AddComponent<Pump>();
        Application.quitting += Flush;
    }

    // Saved now ('soon': within half a second - for sliders being dragged).
    public static void Commit(bool soon = false)
    {
        if (soon)
        {
            if (!dirty)
                writeAt = Time.unscaledTime + 0.5f;
            dirty = true;
            return;
        }
        Write();
    }

    public static void Flush()
    {
        if (dirty)
            Write();
    }

    private static void Write()
    {
        dirty = false;
        int stamp = PlayerPrefs.GetInt(StampKey, 0) + 1;
        PlayerPrefs.SetInt(StampKey, stamp);
        PlayerPrefs.Save();

        var snapshot = new Snapshot { stamp = stamp };
        foreach ((string key, char kind) in AllKeys())
        {
            if (!PlayerPrefs.HasKey(key))
                continue;
            string value = kind switch
            {
                'i' => PlayerPrefs.GetInt(key).ToString(),
                'f' => PlayerPrefs.GetFloat(key).ToString("R", System.Globalization.CultureInfo.InvariantCulture),
                _ => PlayerPrefs.GetString(key),
            };
            snapshot.entries.Add(new Entry { key = key, kind = kind.ToString(), value = value });
        }
        try
        {
            string path = FilePath;
            string temp = path + ".tmp";
            File.WriteAllText(temp, JsonUtility.ToJson(snapshot, true));
            if (File.Exists(path))
                File.Replace(temp, path, path + ".bak");
            else
                File.Move(temp, path);
            LastError = null;
        }
        catch (System.Exception e)
        {
            LastError = e.Message;
            Debug.LogWarning($"[Save] Couldn't write {FilePath}: {e.Message}");
        }
    }

    private static Snapshot Read(string path)
    {
        try
        {
            if (!File.Exists(path))
                return null;
            Snapshot s = JsonUtility.FromJson<Snapshot>(File.ReadAllText(path));
            return s != null && s.stamp > 0 ? s : null;
        }
        catch (System.Exception e)
        {
            Debug.LogWarning($"[Save] Couldn't read {path}: {e.Message}");
            return null;
        }
    }

    // Writes the pending save on time, and when the game loses focus (alt-tab, a crash dialog
    // often comes after that).
    private class Pump : MonoBehaviour
    {
        private void Update()
        {
            if (dirty && Time.unscaledTime >= writeAt)
                Write();
        }

        private void OnApplicationFocus(bool focused)
        {
            if (!focused)
                Flush();
        }

        private void OnApplicationPause(bool paused)
        {
            if (paused)
                Flush();
        }
    }
}
