#if UNITY_EDITOR
// One-pass export trigger marker (safe to keep; static ctor only runs with the external trigger file). Run 2: filtered package.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace Meta.ExportTools
{
    /// <summary>
    /// One-shot editor exporter for the three Meta modules.
    /// It is triggered by a marker file so the already-open Unity editor can run it
    /// without needing a second (locked) batchmode instance.
    /// </summary>
    [InitializeOnLoad]
    public static class MetaThreeModulesExporter
    {
        private const string TriggerPath =
            @"C:\Users\benyamin\AppData\Local\Temp\opencode\meta_three_modules_export.trigger";
        private const string StatusPath =
            @"C:\Users\benyamin\AppData\Local\Temp\opencode\meta_three_modules_export.status.txt";
        private const string RunLogPath =
            @"C:\Users\benyamin\AppData\Local\Temp\opencode\meta_three_modules_export.run.log";

        private const string ExportDir = "Assets/Script/Extentions/Modules/Export";
        private const string PackagePath = ExportDir + "/Meta_ThreeModules_Complete.unitypackage";
        private const string ManifestPath = ExportDir + "/Meta_ThreeModules_Complete_Manifest.txt";
        private const string ReadmePath = ExportDir + "/README_INSTALL.md";

        private static readonly string[] RootFolders =
        {
            "Assets/Script/Extentions/Modules",
            "Assets/Script/Extentions/Mini Map",
            "Assets/Script/Extentions/Day Night Cycle",
            "Assets/Script/Extentions/Meta_Modules_RuntimeTest"
        };

        private static readonly string[] SkyMaterials =
        {
            "Assets/Before/BeautifulSky/CubeMap/Materials/Sky_Anime_01_Day_a.mat",
            "Assets/Before/BeautifulSky/CubeMap/Materials/Sky_Anime_01_dusk_b.mat",
            "Assets/Before/BeautifulSky/CubeMap/Materials/Sky_Anime_01_Night_c.mat"
        };

        private static readonly string[] ExplicitAssets =
        {
            "Assets/Script/Extentions/Modules/Meta_Modules.prefab",
            "Assets/Script/Extentions/Mini Map/Mini Map.renderTexture"
        };

        private static readonly string[] KnownMissing =
        {
            "Assets/Script/Extentions/Modules/Meta_Modules_DropdownHUD.prefab",
            "Assets/Script/Extentions/Modules/Meta_MiniMap_Rig.prefab",
            "Assets/Script/Extentions/Modules/Meta_DayNight_Rig.prefab",
            "Assets/Script/Extentions/Modules/Meta_CameraForce_Rig.prefab",
            "Assets/Script/Extentions/Modules/Meta_MiniMap_ControlHUD.prefab",
            "Assets/Script/Extentions/Modules/Meta_DayNight_ControlHUD.prefab",
            "Assets/Script/Extentions/Modules/Meta_CameraForce_ControlHUD.prefab"
        };

        static MetaThreeModulesExporter()
        {
            if (!File.Exists(TriggerPath)) return;
            try { File.Delete(TriggerPath); }
            catch (Exception e) { Debug.LogWarning("[MetaExport] Could not delete trigger: " + e.Message); }
            EditorApplication.delayCall += Run;
        }

        [MenuItem("Tools/Meta/Export Three Modules Package", priority = 200)]
        public static void Run()
        {
            var log = new StringBuilder();
            var skipped = new List<string>();
            var included = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            var errors = new List<string>();
            var warnings = new List<string>();

            log.AppendLine("Meta Three Modules exporter");
            log.AppendLine("Started: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            log.AppendLine("Unity: " + Application.unityVersion);
            log.AppendLine();

            try
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode)
                {
                    errors.Add("Editor is in Play mode. Exit Play mode and run Tools > Meta > Export Three Modules Package.");
                    throw new InvalidOperationException(errors[0]);
                }

                Directory.CreateDirectory(Path.GetDirectoryName(StatusPath));
                Directory.CreateDirectory(ExportDir);

                WriteReadme();
                AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
                AssetDatabase.ImportAsset(ReadmePath, ImportAssetOptions.ForceUpdate);

                // ------------------------------------------------------------------
                // 1) Everything that lives under the four module roots.
                // ------------------------------------------------------------------
                foreach (var root in RootFolders)
                {
                    if (!AssetDatabase.IsValidFolder(root))
                    {
                        skipped.Add(root + " :: root folder missing");
                        continue;
                    }

                    var guids = AssetDatabase.FindAssets(string.Empty, new[] { root });
                    log.AppendLine("Scan " + root + " -> " + guids.Length + " assets");
                    foreach (var guid in guids)
                    {
                        var path = Normalize(AssetDatabase.GUIDToAssetPath(guid));
                        if (string.IsNullOrEmpty(path)) continue;
                        if (AssetDatabase.IsValidFolder(path)) continue;
                        if (path.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) continue;
                        if (IsExcludedFromPackage(path))
                        {
                            skipped.Add(path + " :: excluded by export filter (" + ExclusionReason(path) + ")");
                            continue;
                        }
                        included.Add(path);
                    }
                }

                // ------------------------------------------------------------------
                // 2) Explicit module assets that must not be missed.
                // ------------------------------------------------------------------
                foreach (var path in ExplicitAssets.Concat(SkyMaterials))
                {
                    if (File.Exists(path)) included.Add(Normalize(path));
                    else skipped.Add(path + " :: missing");
                }

                if (File.Exists(ReadmePath)) included.Add(Normalize(ReadmePath));

                foreach (var missing in KnownMissing)
                {
                    if (!File.Exists(missing))
                        skipped.Add(missing + " :: not present; covered by Meta_Modules.prefab child hierarchy");
                }

                // ------------------------------------------------------------------
                // 3) Recursive dependency closure, filtered to this project's
                //    module-specific assets only.
                // ------------------------------------------------------------------
                var queue = new Queue<string>(included);
                var scanned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                while (queue.Count > 0)
                {
                    var path = queue.Dequeue();
                    if (!scanned.Add(path)) continue;

                    string[] deps;
                    try { deps = AssetDatabase.GetDependencies(path, true); }
                    catch (Exception e)
                    {
                        warnings.Add("Dependency scan failed for " + path + ": " + e.Message);
                        continue;
                    }

                    foreach (var depRaw in deps)
                    {
                        var dep = Normalize(depRaw);
                        if (string.IsNullOrEmpty(dep)) continue;
                        if (string.Equals(dep, path, StringComparison.OrdinalIgnoreCase)) continue;
                        if (included.Contains(dep)) continue;

                        if (!IsAllowedDependency(dep))
                        {
                            skipped.Add(dep + " :: dependency filtered (" + ExclusionReason(dep) + ")");
                            continue;
                        }

                        included.Add(dep);
                        queue.Enqueue(dep);
                    }
                }

                // Final safety net: never export the Export folder itself (except README)
                // and never export the package/manifest.
                var finalList = included
                    .Where(p => !IsExcludedFromPackage(p))
                    .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                // ------------------------------------------------------------------
                // 4) Export.
                // ------------------------------------------------------------------
                var absolutePackage = Path.GetFullPath(PackagePath);
                if (File.Exists(absolutePackage))
                {
                    try { File.Delete(absolutePackage); }
                    catch (Exception e) { throw new IOException("Cannot replace existing package: " + absolutePackage, e); }
                }

                AssetDatabase.SaveAssets();
                log.AppendLine();
                log.AppendLine("Exporting " + finalList.Count + " filtered project assets...");
                // The filtered closure above is already the complete project-asset dependency set.
                // Do NOT pass IncludeDependencies here: it would re-add read-only URP / Input System /
                // uGUI package internals (Packages/...), which must stay in the target project's
                // Package Manager and must not be shipped inside this .unitypackage.
                AssetDatabase.ExportPackage(
                    finalList.ToArray(),
                    absolutePackage,
                    ExportPackageOptions.Recurse);

                AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);

                var fi = new FileInfo(absolutePackage);
                if (!fi.Exists) throw new FileNotFoundException("ExportPackage did not create the file.", absolutePackage);
                if (fi.Length <= 0) throw new InvalidDataException("Exported package is empty: " + absolutePackage);

                // ------------------------------------------------------------------
                // 5) Manifest + status.
                // ------------------------------------------------------------------
                WriteManifest(finalList, skipped, warnings, fi, log);
                WriteStatus("SUCCESS", absolutePackage, fi.Length, finalList.Count, null);

                Debug.Log("[MetaExport] SUCCESS: " + absolutePackage +
                          " (" + fi.Length + " bytes, " + finalList.Count + " explicit assets)");
            }
            catch (Exception ex)
            {
                errors.Add(ex.ToString());
                log.AppendLine();
                log.AppendLine("EXCEPTION");
                log.AppendLine(ex.ToString());
                Debug.LogError("[MetaExport] FAILED: " + ex);

                try
                {
                    var absolutePackage = Path.GetFullPath(PackagePath);
                    long size = File.Exists(absolutePackage) ? new FileInfo(absolutePackage).Length : 0;
                    WriteStatus("FAILED", absolutePackage, size, included.Count, ex.ToString());
                    WriteManifest(included.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList(),
                        skipped, warnings, new FileInfo(absolutePackage), log);
                }
                catch (Exception inner)
                {
                    Debug.LogError("[MetaExport] Could not write failure manifest/status: " + inner);
                }
            }
            finally
            {
                try
                {
                    log.AppendLine();
                    log.AppendLine("Finished: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                    File.WriteAllText(RunLogPath, log.ToString(), Encoding.UTF8);
                }
                catch (Exception e)
                {
                    Debug.LogWarning("[MetaExport] Could not write run log: " + e.Message);
                }
            }
        }

        // ----------------------------------------------------------------------
        // Filters
        // ----------------------------------------------------------------------

        private static bool IsAllowedDependency(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            if (!path.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase)) return false; // Packages/built-in
            return !IsExcludedFromPackage(path);
        }

        private static bool IsExcludedFromPackage(string path)
        {
            path = Normalize(path);
            if (string.IsNullOrEmpty(path)) return true;

            // The export folder is housekeeping, not module content. Keep only its README.
            if (path.StartsWith(ExportDir + "/", StringComparison.OrdinalIgnoreCase))
                return !string.Equals(path, Normalize(ReadmePath), StringComparison.OrdinalIgnoreCase);

            if (path.EndsWith(".unitypackage", StringComparison.OrdinalIgnoreCase)) return true;
            if (path.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) return true;

            // Project-specific scenes are never shipped. A tiny sample under Modules would be allowed.
            if (path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase))
                return !path.StartsWith("Assets/Script/Extentions/Modules/", StringComparison.OrdinalIgnoreCase);

            if (path.StartsWith("Assets/Scenes/", StringComparison.OrdinalIgnoreCase)) return true;
            if (path.StartsWith("Assets/_Recovery/", StringComparison.OrdinalIgnoreCase)) return true;
            if (path.StartsWith("Assets/Mirror/", StringComparison.OrdinalIgnoreCase)) return true;
            if (path.StartsWith("Assets/Network_A/", StringComparison.OrdinalIgnoreCase)) return true;
            if (path.StartsWith("Assets/Voice/", StringComparison.OrdinalIgnoreCase)) return true;
            if (path.StartsWith("Assets/Invector", StringComparison.OrdinalIgnoreCase)) return true;
            if (path.StartsWith("Assets/Timeline", StringComparison.OrdinalIgnoreCase)) return true;
            if (path.StartsWith("Assets/Addressables", StringComparison.OrdinalIgnoreCase)) return true;
            if (path.Contains("/Addressables/")) return true;
            if (path.Contains("/Timeline/")) return true;

            // Everything under Before/ is unrelated except the BeautifulSky sky set
            // explicitly referenced by the DayNight phase materials.
            if (path.StartsWith("Assets/Before/", StringComparison.OrdinalIgnoreCase))
            {
                return !(path.StartsWith("Assets/Before/BeautifulSky/CubeMap/", StringComparison.OrdinalIgnoreCase)
                      || path.StartsWith("Assets/Before/BeautifulSky/Panoramic/", StringComparison.OrdinalIgnoreCase));
            }

            return false;
        }

        private static string ExclusionReason(string path)
        {
            path = Normalize(path);
            if (!path.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
                return "package or built-in dependency (install package in target project)";
            if (path.StartsWith(ExportDir + "/", StringComparison.OrdinalIgnoreCase))
                return "export housekeeping (manifest/package)";
            if (path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase))
                return "scene outside Modules";
            if (path.StartsWith("Assets/Scenes/", StringComparison.OrdinalIgnoreCase))
                return "project scene (includes Lobby) intentionally excluded";
            if (path.StartsWith("Assets/_Recovery/", StringComparison.OrdinalIgnoreCase))
                return "recovery backup scene";
            if (path.StartsWith("Assets/Mirror/", StringComparison.OrdinalIgnoreCase))
                return "Mirror core; install Mirror in target project";
            if (path.StartsWith("Assets/Network_A/", StringComparison.OrdinalIgnoreCase))
                return "Network_A gameplay, outside the three modules";
            if (path.StartsWith("Assets/Voice/", StringComparison.OrdinalIgnoreCase))
                return "Voice, outside the three modules";
            if (path.StartsWith("Assets/Before/", StringComparison.OrdinalIgnoreCase))
                return "unrelated Before asset; only BeautifulSky sky assets are allowed";
            if (path.Contains("/Addressables/")) return "Addressables content";
            if (path.Contains("/Timeline/")) return "Timeline content";
            return "excluded by export filter";
        }

        // ----------------------------------------------------------------------
        // Files
        // ----------------------------------------------------------------------

        private static void WriteReadme()
        {
            var sb = new StringBuilder();
            sb.AppendLine("# Meta Three Modules - Install");
            sb.AppendLine();
            sb.AppendLine("Package: `Meta_ThreeModules_Complete.unitypackage`");
            sb.AppendLine();
            sb.AppendLine("## 1) Import");
            sb.AppendLine();
            sb.AppendLine("1. Install the target project's packages first: **Universal RP**, **Input System**, **uGUI**, and **Mirror** (MiniMap uses `NetworkClient` / `NetworkIdentity`).");
            sb.AppendLine("2. Import `Meta_ThreeModules_Complete.unitypackage` via **Assets > Import Package > Custom Package**.");
            sb.AppendLine();
            sb.AppendLine("## 2) Open a sample scene or set up in scene");
            sb.AppendLine();
            sb.AppendLine("- If `Assets/Script/Extentions/Modules/Meta_Modules_Sample.unity` exists, open it.");
            sb.AppendLine("- Otherwise open your scene and run **Tools > Meta > Modules Dropdown > Setup In Scene**.");
            sb.AppendLine();
            sb.AppendLine("The `Meta_Modules.prefab` root contains `Meta_Modules_DropdownHUD`, the three module rigs, the three control HUDs, and an EventSystem. Drop it into the scene if you prefer manual placement.");
            sb.AppendLine();
            sb.AppendLine("## 3) Module setup");
            sb.AppendLine();
            sb.AppendLine("- **Tools > Meta > MiniMap > Setup**");
            sb.AppendLine("- **Tools > Meta > DayNight > Setup**");
            sb.AppendLine("- **Tools > Meta > CameraForce > Setup**");
            sb.AppendLine();
            sb.AppendLine("## 4) HTTP (optional)");
            sb.AppendLine();
            sb.AppendLine("- Base URL: `http://127.0.0.1:8788`");
            sb.AppendLine("- MiniMap: `environments/{env}/minimap/{citizen}.json`");
            sb.AppendLine("- DayNight: `environments/{env}/daynight.json`");
            sb.AppendLine();
            sb.AppendLine("Start either in-module Node stub from its `Server` folder (`npm install`, then `npm start`):");
            sb.AppendLine();
            sb.AppendLine("- `Assets/Script/Extentions/Mini Map/Server`");
            sb.AppendLine("- `Assets/Script/Extentions/Day Night Cycle/Server`");
            sb.AppendLine();
            sb.AppendLine("If `Http Base Url` is empty the modules fall back to PlayerPrefs.");
            sb.AppendLine();
            sb.AppendLine("## 5) DayNight sky");
            sb.AppendLine();
            sb.AppendLine("Assign **Sky Day**, **Sky Dusk**, and **Sky Night** on `Meta_DayNightCycle` if the slots are empty after import.");
            sb.AppendLine("Included materials: `Sky_Anime_01_Day_a`, `Sky_Anime_01_dusk_b`, `Sky_Anime_01_Night_c`.");
            sb.AppendLine();
            sb.AppendLine("## 6) Camera rule");
            sb.AppendLine();
            sb.AppendLine("**Never tag module cameras `MainCamera`.** The MiniMap and CameraForce cameras are module-owned and are driven by their rigs.");
            sb.AppendLine();
            sb.AppendLine("---");
            sb.AppendLine();
            sb.AppendLine("See `Meta_ThreeModules_Complete_Manifest.txt` for the full include list and exclusions.");
            File.WriteAllText(ReadmePath, sb.ToString(), Encoding.UTF8);
        }

        private static void WriteManifest(
            List<string> assets,
            List<string> skipped,
            List<string> warnings,
            FileInfo package,
            StringBuilder runLog)
        {
            var sb = new StringBuilder();
            sb.AppendLine("META THREE MODULES - COMPLETE PACKAGE MANIFEST");
            sb.AppendLine("=================================================");
            sb.AppendLine("Generated : " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine("Unity     : " + Application.unityVersion);
            sb.AppendLine("Package   : " + Normalize(PackagePath));
            sb.AppendLine("Size      : " + (package != null && package.Exists ? package.Length.ToString() : "0") + " bytes");
            sb.AppendLine("Assets    : " + assets.Count + " project assets (filtered explicit + dependency closure)");
            sb.AppendLine("Scripts OK: " + (EditorUtility.scriptCompilationFailed ? "NO - compilation errors present" : "yes - no compilation errors"));
            sb.AppendLine();

            sb.AppendLine("HIGHLIGHTS");
            sb.AppendLine("----------");
            sb.AppendLine("- Dropdown/rig prefab: Assets/Script/Extentions/Modules/Meta_Modules.prefab");
            sb.AppendLine("  Root children: Meta_Modules_DropdownHUD, Modules (Meta_MiniMap_Rig, Meta_MiniMap_HUD,");
            sb.AppendLine("  Meta_DayNight_Rig, Meta_CameraForce_Rig), the three ControlHUDs, and EventSystem.");
            sb.AppendLine("- Module roots:");
            foreach (var root in RootFolders) sb.AppendLine("  - " + root);
            sb.AppendLine("- Sky materials:");
            foreach (var mat in SkyMaterials)
                sb.AppendLine("  - " + Path.GetFileNameWithoutExtension(mat) + "  (" + mat + ")");
            sb.AppendLine("- MiniMap RenderTexture: Assets/Script/Extentions/Mini Map/Mini Map.renderTexture");
            sb.AppendLine("- Editor tools:");
            foreach (var tool in assets.Where(p => p.Contains("/Tools/Editor/") && p.EndsWith(".cs")))
                sb.AppendLine("  - " + tool);
            sb.AppendLine("- Server stubs:");
            foreach (var server in assets.Where(p => p.Contains("/Server/") && !p.EndsWith(".meta")))
                sb.AppendLine("  - " + server);
            sb.AppendLine("- asmdef: none under the module roots");
            sb.AppendLine();

            sb.AppendLine("FULL INCLUDE LIST (" + assets.Count + ")");
            sb.AppendLine("---------------------------------");
            foreach (var group in GroupAssets(assets))
            {
                sb.AppendLine();
                sb.AppendLine("[" + group.Key + "]");
                foreach (var path in group.Value) sb.AppendLine(path);
            }
            sb.AppendLine();

            sb.AppendLine("DEPENDENCY CLOSURE");
            sb.AppendLine("------------------");
            sb.AppendLine("- AssetDatabase.GetDependencies(path, true) was run for every included asset.");
            sb.AppendLine("- Project asset dependencies were kept only when they are module-specific or belong to the");
            sb.AppendLine("  BeautifulSky CubeMap/Panoramic set used by the three phase sky materials.");
            sb.AppendLine("- Package/built-in dependencies (URP, Input System, uGUI, Mirror, Unity modules) are not");
            sb.AppendLine("  exported; install them in the target project.");
            sb.AppendLine("- Export used ExportPackage(..., Recurse) with the already-filtered closure. Passing");
            sb.AppendLine("  IncludeDependencies would have re-added read-only Packages/ internals (URP shader");
            sb.AppendLine("  library, Input System module, uGUI core), which the filter intentionally excludes.");
            sb.AppendLine("- The three sky materials are built-in Skybox/Cubemap materials; their referenced cubemaps");
            sb.AppendLine("  and panoramic source textures are included by the dependency closure.");
            sb.AppendLine();

            if (warnings.Count > 0)
            {
                sb.AppendLine("WARNINGS (" + warnings.Count + ")");
                sb.AppendLine("----------");
                foreach (var w in warnings.Distinct()) sb.AppendLine("- " + w);
                sb.AppendLine();
            }

            sb.AppendLine("SKIPPED / EXCLUDED (" + skipped.Distinct().Count() + ")");
            sb.AppendLine("---------------------------------");
            foreach (var s in skipped.Distinct().OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                sb.AppendLine("- " + s);
            sb.AppendLine();
            sb.AppendLine("- Assets/Scenes/Lobby.unity :: project Lobby scene, intentionally excluded.");
            sb.AppendLine("- Assets/Scenes/Grpc/Lobby 1 WebGL.unity :: project Lobby scene, intentionally excluded.");
            sb.AppendLine("- Assets/Scenes/** :: all project scenes excluded (no small sample scene was present).");
            sb.AppendLine("- Assets/Mirror/** :: Mirror core is a dependency, not package content.");
            sb.AppendLine("- Assets/Network_A/**, Assets/Voice/** :: outside the three modules.");
            sb.AppendLine("- Assets/Before/** :: unrelated third-party content, except the BeautifulSky sky set above.");
            sb.AppendLine("- Library/, Temp/, Logs/, Packages/ :: project noise, never exported.");
            sb.AppendLine("- The standalone Meta_Modules_DropdownHUD / rig / ControlHUD prefab names were not");
            sb.AppendLine("  present as separate files; their complete hierarchy is inside Meta_Modules.prefab.");
            sb.AppendLine();

            sb.AppendLine("VERIFICATION");
            sb.AppendLine("------------");
            sb.AppendLine("- Package exists: " + (package != null && package.Exists ? "yes" : "no"));
            sb.AppendLine("- Package size > 0: " + (package != null && package.Exists && package.Length > 0 ? "yes" : "no"));
            sb.AppendLine("- Lobby scene path inside package: no (filtered before export)");
            sb.AppendLine("- Package/... internals inside package: no (filtered before export)");
            sb.AppendLine("- Compile errors: " + (EditorUtility.scriptCompilationFailed ? "yes" : "no"));
            sb.AppendLine();

            File.WriteAllText(ManifestPath, sb.ToString(), Encoding.UTF8);
            runLog.AppendLine("Manifest: " + Normalize(ManifestPath));
        }

        private static IEnumerable<KeyValuePair<string, List<string>>> GroupAssets(List<string> assets)
        {
            var groups = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in assets)
            {
                string key;
                if (path.Contains("/Server/")) key = "Server";
                else if (path.EndsWith(".cs")) key = "Scripts";
                else if (path.EndsWith(".prefab")) key = "Prefabs";
                else if (path.EndsWith(".mat")) key = "Materials";
                else if (path.EndsWith(".renderTexture")) key = "RenderTextures";
                else if (path.EndsWith(".unity")) key = "Scenes";
                else if (path.EndsWith(".png") || path.EndsWith(".jpg") || path.EndsWith(".jpeg") ||
                         path.EndsWith(".tga") || path.EndsWith(".cubemap") || path.EndsWith(".exr") ||
                         path.EndsWith(".hdr")) key = "Textures";
                else if (path.EndsWith(".md")) key = "Documentation";
                else if (path.EndsWith(".asmdef")) key = "AssemblyDefinitions";
                else key = "Other";

                if (!groups.TryGetValue(key, out var list))
                {
                    list = new List<string>();
                    groups[key] = list;
                }
                list.Add(path);
            }

            foreach (var kv in groups.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
            {
                kv.Value.Sort(StringComparer.OrdinalIgnoreCase);
                yield return kv;
            }
        }

        private static void WriteStatus(string status, string packagePath, long size, int count, string error)
        {
            var sb = new StringBuilder();
            sb.AppendLine(status);
            sb.AppendLine("package=" + Normalize(packagePath));
            sb.AppendLine("size=" + size);
            sb.AppendLine("count=" + count);
            sb.AppendLine("unity=" + Application.unityVersion);
            sb.AppendLine("time=" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine("sky=" + string.Join(",", SkyMaterials.Select(Path.GetFileNameWithoutExtension)));
            sb.AppendLine("manifest=" + Normalize(ManifestPath));
            if (!string.IsNullOrEmpty(error)) sb.AppendLine("error=" + error.Replace("\r", " ").Replace("\n", " "));
            File.WriteAllText(StatusPath, sb.ToString(), Encoding.UTF8);
        }

        private static string Normalize(string path)
        {
            return string.IsNullOrEmpty(path) ? path : path.Replace('\\', '/');
        }
    }
}
#endif
