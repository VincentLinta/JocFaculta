using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

/// <summary>Tools > Murder Seek > Build Windows: builds the game to Build/MurderSeek.exe.</summary>
public static class MurderSeekBuild
{
    const string ExePath = "Build/MurderSeek.exe";

    [MenuItem("Tools/Murder Seek/Build Windows (MurderSeek.exe)")]
    static void BuildWindows()
    {
        string[] scenes = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray();
        if (scenes.Length == 0)
        {
            Debug.LogError("[Build] No scenes are enabled in the build settings.");
            return;
        }

        BuildReport report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
        {
            scenes = scenes,
            locationPathName = ExePath,
            target = BuildTarget.StandaloneWindows64,
            options = BuildOptions.None,
        });

        if (report.summary.result == BuildResult.Succeeded)
        {
            Debug.Log($"[Build] {ExePath} built ({report.summary.totalSize / (1024 * 1024)} MB).");
            EditorUtility.RevealInFinder(Path.GetFullPath(ExePath));
        }
        else Debug.LogError($"[Build] Failed: {report.summary.result}, {report.summary.totalErrors} errors.");
    }
}
