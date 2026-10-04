using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;

// A Windows build gets steam_appid.txt (480, SteamHub.AppId) beside its .exe: without it Steam
// doesn't know which app the game is when it's started outside Steam, and SteamAPI.Init fails.
public class SteamBuildPostprocess : IPostprocessBuildWithReport
{
    public int callbackOrder => 0;

    public void OnPostprocessBuild(BuildReport report)
    {
        if (report.summary.platform != BuildTarget.StandaloneWindows && report.summary.platform != BuildTarget.StandaloneWindows64)
            return;
        string folder = Path.GetDirectoryName(report.summary.outputPath);
        if (!string.IsNullOrEmpty(folder))
            File.WriteAllText(Path.Combine(folder, "steam_appid.txt"), SteamHub.AppId.ToString());
    }
}
