using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

public static class CleanWebGLBuild
{
    static readonly string[] Scenes =
    {
        "Assets/Scenes/Grpc/Grpc_Login.unity",
        "Assets/Scenes/Grpc/Avatar Selector.unity",
        "Assets/Scenes/Grpc/Lobby 1 WebGL.unity",
        "Assets/Scenes/Grpc/WebGL_Enviroment.unity",
        "Assets/Scenes/Grpc/WebGL_Enviroment_Voice.unity"
    };

    const string OutputFolderName = "build";

    [MenuItem("Tools/Meta/Build Clean WebGL (build/)")]
    public static void Build()
    {
        string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
        string outputPath = Path.Combine(projectRoot, OutputFolderName);
        string stagingPath = Path.Combine(Path.GetTempPath(), "opencode", "metarang_webgl_clean_build");

        if (Directory.Exists(stagingPath))
        {
            try { Directory.Delete(stagingPath, true); }
            catch (Exception ex) { Debug.LogWarning("[CleanWebGLBuild] staging cleanup warning: " + ex.Message); }
        }
        Directory.CreateDirectory(Path.GetDirectoryName(stagingPath));

        BuildPlayerOptions options = new BuildPlayerOptions
        {
            scenes = Scenes,
            locationPathName = stagingPath,
            target = BuildTarget.WebGL,
            options = BuildOptions.None
        };

        BuildReport report = BuildPipeline.BuildPlayer(options);
        bool success = report.summary.result == BuildResult.Succeeded &&
                       File.Exists(Path.Combine(stagingPath, "index.html"));
        Debug.Log("[CleanWebGLBuild] result=" + report.summary.result +
                  " errors=" + report.summary.totalErrors +
                  " warnings=" + report.summary.totalWarnings +
                  " time=" + report.summary.totalTime +
                  " staging=" + stagingPath);
        if (!success)
        {
            if (Application.isBatchMode) EditorApplication.Exit(1);
            return;
        }

        // Only after a successful fresh build: replace build/ so stale leftovers are removed.
        try
        {
            if (Directory.Exists(outputPath)) Directory.Delete(outputPath, true);
            CopyDirectory(stagingPath, outputPath);
            try { Directory.Delete(stagingPath, true); } catch (Exception ex) { Debug.LogWarning("[CleanWebGLBuild] staging delete warning: " + ex.Message); }
            Debug.Log("[CleanWebGLBuild] PUBLISHED=" + outputPath + " | scenes=" + Scenes.Length);
            if (Application.isBatchMode) EditorApplication.Exit(0);
        }
        catch (Exception ex)
        {
            Debug.LogError("[CleanWebGLBuild] publish failed: " + ex);
            if (Application.isBatchMode) EditorApplication.Exit(1);
        }
    }

    static void CopyDirectory(string sourceDir, string destinationDir)
    {
        Directory.CreateDirectory(destinationDir);
        foreach (string file in Directory.GetFiles(sourceDir))
        {
            string destFile = Path.Combine(destinationDir, Path.GetFileName(file));
            File.Copy(file, destFile, true);
        }
        foreach (string dir in Directory.GetDirectories(sourceDir))
        {
            string destSub = Path.Combine(destinationDir, Path.GetFileName(dir));
            CopyDirectory(dir, destSub);
        }
    }
}