#if UNITY_EDITOR
using System;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

/// <summary>
/// Keeps the hardened storage-proxy/PWA Service Worker in every WebGL build.
/// Unity's built-in APPLICATION:PWA template regenerates ServiceWorker.js on each build,
/// so this post-build step replaces the generated worker with the project source template
/// (same-origin /model3d-storage/ GET caching, POST/scheme filtering, safe failures).
/// </summary>
public sealed class WebGLStorageProxyServiceWorkerPostBuild : IPostprocessBuildWithReport
{
    public int callbackOrder => 10001;

    const string SourceRelativeToAssets = "Editor/WebGL/ServiceWorker.js.txt";
    const string OutputFileName = "ServiceWorker.js";

    public void OnPostprocessBuild(BuildReport report)
    {
        if (report == null || report.summary.platform != BuildTarget.WebGL)
            return;

        string outputDir = report.summary.outputPath;
        if (string.IsNullOrEmpty(outputDir) || !Directory.Exists(outputDir))
            return;

        string sourcePath = Path.Combine(Application.dataPath, SourceRelativeToAssets);
        if (!File.Exists(sourcePath))
        {
            Debug.LogWarning("[MetaRang WebGL] Hardened ServiceWorker template not found: " + sourcePath);
            return;
        }

        string outputPath = Path.Combine(outputDir, OutputFileName);
        string workerSource = File.ReadAllText(sourcePath, Encoding.UTF8);
        File.WriteAllText(outputPath, workerSource, new UTF8Encoding(false));

        string indexPath = Path.Combine(outputDir, "index.html");
        if (File.Exists(indexPath))
        {
            string html = File.ReadAllText(indexPath);
            if (html.IndexOf("ServiceWorker.js", StringComparison.Ordinal) < 0)
            {
                Debug.LogWarning("[MetaRang WebGL] index.html does not reference ServiceWorker.js; " +
                    "the hardened Service Worker was written but will not register automatically.");
            }
        }

        Debug.Log("[MetaRang WebGL] Hardened storage proxy ServiceWorker.js written | " + outputPath);
    }
}
#endif
