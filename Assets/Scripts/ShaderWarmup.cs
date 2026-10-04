using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

// Shaders made before they're needed: the first time something new shows up - the headlamps'
// cookie at the first flash, the first rain, a bus model not seen yet - every material in view
// had to have a new shader variant made right then: a stall in a build, everything cyan for
// seconds in the editor. A recording of the variants (and the graphics states they're drawn
// with) a play-through used - Resources/ShaderWarmup/*.graphicsstate, one per graphics API - is
// made in advance from the main menu on, a few each frame.
//
// Recording (the developer panel, P): "Shader kaydı başlat", play through what should be
// covered (night, a flash, fog lamps, rain, snow, every bus...), "Shader kaydı bitir". In the
// editor it's written straight into Resources/ShaderWarmup, adding to what's there; in a build
// it's saved next to the player's data (the path is shown) and sent to a connected editor.
// While a recording is warmed up in the editor, anything it missed is noted and added to it
// when play mode ends - it keeps itself complete as the game grows.
public class ShaderWarmup : MonoBehaviour
{
    public const string Folder = "ShaderWarmup";
    private const int StatesPerFrame = 24;

    public static ShaderWarmup Instance { get; private set; }

    private readonly List<GraphicsStateCollection> warming = new List<GraphicsStateCollection>();
    private GraphicsStateCollection recording;
    private bool warmed;

    // Whether a recording made for this graphics API was found (the cookie light isn't needed).
    public static bool HasRecording { get; private set; }
    public static bool Recording => Instance != null && Instance.recording != null;
    // 0..1 while making the recorded shaders, 1 when done (or nothing to do).
    public static float Progress { get; private set; } = 1f;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Create()
    {
        GameObject host = new GameObject("ShaderWarmup");
        DontDestroyOnLoad(host);
        host.AddComponent<ShaderWarmup>();
    }

    private void Awake()
    {
        Instance = this;
        GraphicsDeviceType api = SystemInfo.graphicsDeviceType;
        foreach (GraphicsStateCollection collection in Resources.LoadAll<GraphicsStateCollection>(Folder))
        {
            if (collection == null || collection.graphicsDeviceType != api)
                continue;
            warming.Add(collection);
        }
        HasRecording = warming.Count > 0;
        Progress = HasRecording ? 0f : 1f;
        Debug.Log(HasRecording
            ? $"[ShaderWarmup] {warming.Count} kayıt ({api}): {Total()} grafik durumu önceden hazırlanacak."
            : $"[ShaderWarmup] {api} için shader kaydı yok - ilk görülen efektler bir an takılabilir (P menüsü: Shader kaydı).");
        // Until there's a recording for this API, the headlamps' cookie variant is held on instead.
        if (!HasRecording)
            LightCookieKeeper.Create();
    }

    private int Total()
    {
        int total = 0;
        foreach (GraphicsStateCollection collection in warming)
            total += collection.totalGraphicsStateCount;
        return total;
    }

    // A few at a time, so the main menu stays smooth.
    private void Update()
    {
        if (warmed || warming.Count == 0)
            return;
        int total = 0, done = 0;
        bool all = true;
        foreach (GraphicsStateCollection collection in warming)
        {
            total += collection.totalGraphicsStateCount;
            done += collection.completedWarmupCount;
            if (collection.isWarmedUp)
                continue;
            all = false;
            // In the editor, what wasn't in the recording is noted (and added on leaving play mode).
            collection.WarmUpProgressively(StatesPerFrame, default, Application.isEditor).Complete();
            break; // one collection at a time
        }
        Progress = total > 0 ? Mathf.Clamp01((float)done / total) : 1f;
        if (all)
        {
            warmed = true;
            Progress = 1f;
            Debug.Log($"[ShaderWarmup] Hazır: {total} grafik durumu.");
        }
    }

    // --- Recording ---

    public static void ToggleRecording()
    {
        if (Instance == null)
            return;
        if (Instance.recording == null)
            Instance.StartRecording();
        else
            Instance.StopRecording();
    }

    private void StartRecording()
    {
        // In the editor, adding to this API's recording; in a build, a fresh one.
        string existing = Application.isEditor ? EditorFilePath() : null;
        recording = existing != null && File.Exists(existing) ? new GraphicsStateCollection(existing) : new GraphicsStateCollection();
        if (!recording.BeginTrace())
        {
            recording = null;
            TripHud.Toast("Shader kaydı başlatılamadı (bu grafik API'si desteklemiyor olabilir).");
            return;
        }
        TripHud.Toast("Shader kaydı başladı - gece, selektör, sis farı, yağmur, kar, her otobüs... ne görülsün istiyorsan dolaş. Bitince P menüsünden bitir.");
    }

    private void StopRecording()
    {
        GraphicsStateCollection done = recording;
        recording = null;
        done.EndTrace();
        string name = FileName();
        if (Application.isEditor)
        {
            string path = EditorFilePath();
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            bool saved = done.SaveToFile(path);
            RefreshAssets();
            TripHud.Toast(saved ? $"Shader kaydı yazıldı: {done.totalGraphicsStateCount} grafik durumu ({path})." : "Shader kaydı yazılamadı.");
            return;
        }
        string local = Path.Combine(Application.persistentDataPath, name);
        bool written = done.SaveToFile(local);
        done.SendToEditor(name); // a development build with the editor connected gets it straight away
        TripHud.Toast(written
            ? $"Shader kaydı kaydedildi ({done.totalGraphicsStateCount} durum): {local} - bu dosyayı Assets/Resources/{Folder} klasörüne kopyala."
            : "Shader kaydı yazılamadı.");
    }

    // One file per graphics API (and platform): Muavin_Direct3D11_WindowsPlayer.graphicsstate.
    private static string FileName() => $"Muavin_{SystemInfo.graphicsDeviceType}_{Application.platform}.graphicsstate";

    private static string EditorFilePath() => Path.Combine(Application.dataPath, "Resources", Folder, FileName());

    // In the editor, leaving play mode: what the warm-up missed is added to its recording.
    private void OnApplicationQuit()
    {
        if (!Application.isEditor)
            return;
        if (recording != null)
            StopRecording();
#if UNITY_EDITOR
        bool changed = false;
        foreach (GraphicsStateCollection collection in warming)
        {
            GraphicsStateCollection missed = collection.cacheMissCollection;
            string asset = UnityEditor.AssetDatabase.GetAssetPath(collection);
            if (missed == null || missed.totalGraphicsStateCount == 0 || string.IsNullOrEmpty(asset))
                continue;
            collection.Append(missed);
            changed |= collection.SaveToFile(Path.GetFullPath(asset));
            Debug.Log($"[ShaderWarmup] Kayıtta olmayan {missed.totalGraphicsStateCount} grafik durumu {asset} dosyasına eklendi.");
        }
        if (changed)
            RefreshAssets();
#endif
    }

    private static void RefreshAssets()
    {
#if UNITY_EDITOR
        UnityEditor.AssetDatabase.Refresh();
#endif
    }
}
