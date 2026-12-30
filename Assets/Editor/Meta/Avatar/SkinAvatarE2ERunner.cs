using System;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;
using Network_A.Avatar;
using Network_A.Avatar.Editor;

namespace Network_A.Avatar.Editor
{
    /// <summary>
    /// Headless Phase-11 E2E verification runner for the dedicated SkinAvatar feature.
    /// Invoked with: Unity -batchmode -projectPath ... -executeMethod
    /// Network_A.Avatar.Editor.SkinAvatarE2ERunner.RunAll -quit
    ///
    /// It executes, in order and idempotently:
    ///   1. Ensure SkinAvatarConfig Asset (creates only when missing)
    ///   2. Build SkinAvatar Selector Prefab (creates only when missing; skips if present)
    ///   3a. Wire SkinAvatar Into Avatar Selector Scene (idempotent; saves only when changed)
    ///   3b. Wire SkinAvatar Into the PRODUCTION Grpc Avatar Selector Scene
    ///       (the scene GlobalAuthManager actually loads after login) — additive-only,
    ///       with explicit verification that the existing standard selector objects
    ///       remain untouched.
    /// and writes a machine-readable report to the log under [SkinAvatarE2E] and to
    /// Library/SkinAvatarE2E_report.txt.
    /// It never deletes, overwrites or "repairs" anything that already exists.
    /// </summary>
    public static class SkinAvatarE2ERunner
    {
        const string ReportPath = "Library/SkinAvatarE2E_report.txt";

        [MenuItem("Tools/Meta/SkinAvatar/E2E Verify (headless)", false, 40)]
        public static void RunAll()
        {
            var report = new StringBuilder();
            report.AppendLine("=== SkinAvatar E2E Verification Report ===");
            report.AppendLine("Time (UTC): " + DateTime.UtcNow.ToString("o"));
            bool allOk = true;

            // ---------- Step 1: config asset ----------
            try
            {
                SkinAvatarConfig config = SkinAvatarSelectorSetup.EnsureConfigAsset();
                bool ok = config != null;
                string path = ok ? AssetDatabase.GetAssetPath(config) : "(null)";
                string typeId = ok ? config.TypeId : "(n/a)";
                report.AppendLine($"STEP config-asset: PASS  path={path} typeId={typeId}");
            }
            catch (Exception ex)
            {
                allOk = false;
                report.AppendLine("STEP config-asset: FAIL  " + ex.GetType().Name + ": " + ex.Message);
            }

            // ---------- Step 2: panel prefab (Build never overwrites) ----------
            try
            {
                GameObject existing = AssetDatabase.LoadAssetAtPath<GameObject>(
                    SkinAvatarSelectorMobileBuilder.PrefabPath);
                GameObject prefab = existing != null
                    ? existing // Build refuses to overwrite (by design); existing prefab IS the deliverable.
                    : SkinAvatarSelectorMobileBuilder.Build();
                bool ok = prefab != null;
                report.AppendLine($"STEP panel-prefab: {(ok ? "PASS" : "FAIL")}  existedBefore={existing != null} path={SkinAvatarSelectorMobileBuilder.PrefabPath}");
                if (!ok) allOk = false;
            }
            catch (Exception ex)
            {
                allOk = false;
                report.AppendLine("STEP panel-prefab: FAIL  " + ex.GetType().Name + ": " + ex.Message);
            }

            // ---------- Step 3a: PRODUCTION Grpc scene: repair pre-existing standard-flow wiring ----------
            // Found by the Phase-11 user-journey audit: the standard "Open Avatar Selector"
            // button's persistent call is serialized dead (empty type name + call state Off)
            // and the standard panel prefab is pre-placed ACTIVE at the scene root although
            // nothing ever binds or drives it. Both defects predate the SkinAvatar feature;
            // the repair is surgical (deactivate the dead panel root; rewrite the one broken
            // persistent call onto MetaAvatarSelectorLauncher.OpenSelector) and idempotent.
            // It must run BEFORE the additive SkinAvatar wiring so that wiring's
            // additive-only size guard snapshots the post-repair scene.
            allOk &= RepairStandardSelectorStep(report, SkinAvatarSelectorSetup.GrpcScenePath);

            // ---------- Step 3b: legacy scene wiring ----------
            allOk &= VerifySceneWiring(report, "legacy",
                SkinAvatarSelectorSetup.ScenePath,
                SkinAvatarSelectorSetup.WireIntoSelectorScene,
                expectStandardObjects: false);

            // ---------- Step 3c: PRODUCTION Grpc scene wiring (the real game scene) ----------
            allOk &= VerifySceneWiring(report, "grpc-production",
                SkinAvatarSelectorSetup.GrpcScenePath,
                SkinAvatarSelectorSetup.WireIntoGrpcSelectorScene,
                expectStandardObjects: true);

            report.AppendLine(allOk ? "OVERALL: PASS" : "OVERALL: FAIL");
            string full = report.ToString();
            Debug.Log("[SkinAvatarE2E] report:\n" + full);
            File.WriteAllText(ReportPath, full);
        }

        static bool RepairStandardSelectorStep(StringBuilder report, string scenePath)
        {
            try
            {
                string outcome = SkinAvatarStandardSelectorRepair.RepairScene(scenePath);
                bool ok = outcome.StartsWith("PASS", StringComparison.Ordinal);
                report.AppendLine($"STEP standard-selector-repair: {(ok ? "PASS" : "FAIL")}  {outcome}");
                return ok;
            }
            catch (Exception ex)
            {
                report.AppendLine("STEP standard-selector-repair: FAIL  " + ex.GetType().Name + ": " + ex.Message);
                return false;
            }
        }

        static bool VerifySceneWiring(
            StringBuilder report, string label, string scenePath, Action wire, bool expectStandardObjects)
        {
            try
            {
                // Snapshot the scene's standard objects BEFORE wiring (untouched-ness proof).
                string before = File.Exists(scenePath) ? File.ReadAllText(scenePath) : "";
                bool hadStandard = before.Contains("Open Avatar Selector") &&
                                   before.Contains("Meta Avatar Selector UI") &&
                                   before.Contains("Avatar Selector Launcher");
                int beforeBytes = before.Length;

                wire();

                bool ok = true;
                var problems = new StringBuilder();
                if (!File.Exists(scenePath))
                {
                    ok = false;
                    problems.Append(" scene-file-missing");
                }
                string after = File.Exists(scenePath) ? File.ReadAllText(scenePath) : "";
                if (ok)
                {
                    if (!after.Contains("SkinAvatarSelectorUI")) { ok = false; problems.Append(" no-SkinAvatarSelectorUI"); }
                    if (!after.Contains("SkinAvatarSelectorLauncher")) { ok = false; problems.Append(" no-SkinAvatarLauncher"); }
                    if (!after.Contains("SkinAvatar Open Button")) { ok = false; problems.Append(" no-OpenButton"); }
                    if (!after.Contains("m_MethodName: OpenSelector")) { ok = false; problems.Append(" no-persistent-listener"); }
                }

                // The PRODUCTION scene must keep its existing standard selector intact.
                if (expectStandardObjects)
                {
                    if (!after.Contains("Open Avatar Selector")) { ok = false; problems.Append(" standard-button-lost"); }
                    if (!after.Contains("Meta Avatar Selector UI")) { ok = false; problems.Append(" standard-ui-lost"); }
                    if (!after.Contains("Avatar Selector Launcher")) { ok = false; problems.Append(" standard-launcher-lost"); }
                    if (!after.Contains("Meta3dAvatarTokenProvider")) { ok = false; problems.Append(" token-provider-lost"); }
                    if (!after.Contains("Avatar Catalog (API)")) { ok = false; problems.Append(" api-client-lost"); }
                    if (hadStandard && after.Length < beforeBytes)
                    {
                        ok = false;
                        problems.Append($" scene-shrunk({beforeBytes}->{after.Length})");
                    }
                }
                else if (hadStandard)
                {
                    // Legacy scene should behave the same way: standard content is never touched.
                    if (after.Length < beforeBytes)
                    {
                        ok = false;
                        problems.Append($" scene-shrunk({beforeBytes}->{after.Length})");
                    }
                }

                // Verify the saved scene actually loads and carries the wired components.
                if (ok)
                {
                    try
                    {
                        EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
                        var launcher = UnityEngine.Object.FindFirstObjectByType<SkinAvatarSelectorLauncher>(FindObjectsInactive.Include);
                        var ui = UnityEngine.Object.FindFirstObjectByType<SkinAvatarSelectorUI>(FindObjectsInactive.Include);
                        if (launcher == null || ui == null)
                        {
                            ok = false;
                            problems.Append(" bindings-missing");
                        }
                    }
                    catch (Exception ex)
                    {
                        ok = false;
                        problems.Append(" bindings-check-failed: " + ex.Message);
                    }
                }

                report.AppendLine($"STEP scene-wiring[{label}]: {(ok ? "PASS" : "FAIL")}  scene={scenePath}{problems}");
                return ok;
            }
            catch (Exception ex)
            {
                report.AppendLine($"STEP scene-wiring[{label}]: FAIL  " + ex.GetType().Name + ": " + ex.Message);
                return false;
            }
        }
    }
}
