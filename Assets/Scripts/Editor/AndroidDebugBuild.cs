using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

/// <summary>
/// Builds a debug Android APK without requiring a Unity Cloud project ID.
/// </summary>
public static class AndroidDebugBuild
{
    public static void PerformBuild()
    {
        var outputPath = GetOutputPath();
        var outputDirectory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(outputDirectory))
        {
            Directory.CreateDirectory(outputDirectory);
        }

        var scenes = new List<string>();
        foreach (var scene in EditorBuildSettings.scenes)
        {
            if (scene.enabled)
            {
                scenes.Add(scene.path);
            }
        }

        var options = new BuildPlayerOptions
        {
            scenes = scenes.ToArray(),
            locationPathName = outputPath,
            target = BuildTarget.Android,
            options = BuildOptions.Development
        };

        EditorUserBuildSettings.buildAppBundle = false;
        PlayerSettings.Android.useCustomKeystore = false;

        var report = BuildPipeline.BuildPlayer(options);
        if (report.summary.result != BuildResult.Succeeded)
        {
            throw new System.Exception($"Android debug build failed: {report.summary.totalErrors} errors");
        }

        Debug.Log($"Android debug APK written to {report.summary.outputPath}");
    }

    static string GetOutputPath()
    {
        var args = System.Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "-buildOutput")
            {
                return args[i + 1];
            }
        }

        return Path.Combine(Directory.GetParent(Application.dataPath).FullName, "Builds", "Android", "BossRoom.apk");
    }
}
