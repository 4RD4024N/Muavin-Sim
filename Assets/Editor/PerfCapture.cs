using UnityEditor;

// Muavin > Performans Ölçümü Başlat / Bitir: the game's own PerfCapture, run from the editor
// while playing. Also keeps the frame timing stats on in builds (the GPU frame time needs them).
[InitializeOnLoad]
internal static class PerfCaptureMenu
{
    static PerfCaptureMenu()
    {
        if (!PlayerSettings.enableFrameTimingStats)
            PlayerSettings.enableFrameTimingStats = true;
    }

    [MenuItem("Muavin/Performans Ölçümü Başlat")]
    private static void Start()
    {
        if (!EditorApplication.isPlaying)
        {
            EditorUtility.DisplayDialog("Performans Ölç", "Önce oyunu başlat (Play), ölçmek istediğin ana gel, sonra bunu seç. Profiler penceresi kapalı olsun - o da süre yer.", "Tamam");
            return;
        }
        // The profiler recording (no window needed): each script's own time ("X.Update()") is only
        // there with it on. It costs a little itself - the scripts' shares are what to read here.
        UnityEditorInternal.ProfilerDriver.enabled = true;
        UnityEngine.Profiling.Profiler.enabled = true;
        PerfCapture.Begin();
    }

    [MenuItem("Muavin/Performans Ölçümü Başlat", true)]
    private static bool CanStart() => !PerfCapture.Running;

    [MenuItem("Muavin/Performans Ölçümünü Bitir")]
    private static void Stop()
    {
        PerfCapture.End();
        UnityEditorInternal.ProfilerDriver.enabled = false;
    }

    [MenuItem("Muavin/Performans Ölçümünü Bitir", true)]
    private static bool CanStop() => PerfCapture.Running;
}
