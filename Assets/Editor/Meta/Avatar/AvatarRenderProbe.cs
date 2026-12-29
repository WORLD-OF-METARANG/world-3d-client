using System;
using System.IO;
using System.Text;
using System.Threading;
using Network_A.Avatar;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Network_A.Avatar.Editor
{
    /// <summary>
    /// TEMPORARY diagnostic probe: imports cached products through the REAL
    /// AvatarApplyService/FbxImporter path in the URP project and renders
    /// orthographic-ish turntable views to PNG for visual verification of
    /// geometry/material/shading. Not part of the runtime pipeline.
    /// </summary>
    public static class AvatarRenderProbe
    {
        static readonly string OutDir = Path.Combine(
            Environment.GetEnvironmentVariable("TEMP") ?? ".",
            "opencode", "render_probe");
        const string ReportPath = "Library/AvatarRenderProbe_report.txt";
        static readonly string[] Products = { "1422", "1427", "1423" };

        public static void Run()
        {
            Directory.CreateDirectory(OutDir);
            var report = new StringBuilder();
            try
            {
                report.AppendLine("=== AVATAR RENDER PROBE " + DateTime.Now.ToString("o") + " ===");
                report.AppendLine("graphicsDevice=" + SystemInfo.graphicsDeviceType + " (" + SystemInfo.graphicsDeviceName + ")");
                report.AppendLine("pipeline=" + (GraphicsSettings.currentRenderPipeline != null ? GraphicsSettings.currentRenderPipeline.name : "<null>") +
                                  " colorSpace=" + QualitySettings.activeColorSpace);

                foreach (string productId in Products)
                {
                    report.AppendLine();
                    report.AppendLine("================ PRODUCT " + productId + " ================");
                    try { ProbeProduct(productId, report); }
                    catch (Exception ex) { report.AppendLine("EXCEPTION: " + ex); }
                }
            }
            catch (Exception ex)
            {
                report.AppendLine("FATAL: " + ex);
            }
            File.WriteAllText(ReportPath, report.ToString());
            Debug.Log(report.ToString());
        }

        static void ProbeProduct(string productId, StringBuilder report)
        {
            string cacheFolder = SkinAvatarConfig.Resolve().CacheFolderName;
            string cachePath = AvatarCacheService.GetCachePath(productId, string.Empty, cacheFolder);
            report.AppendLine("cachePath=" + cachePath + " exists=" + File.Exists(cachePath));
            if (!File.Exists(cachePath)) return;

            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.34f, 0.35f, 0.38f, 1f);
            RenderSettings.skybox = null;
            RenderSettings.fog = false;

            GameObject root = AvatarApplyService
                .InstantiateFromPath(cachePath, "zip", productId, CancellationToken.None)
                .GetAwaiter().GetResult();
            if (root == null)
            {
                report.AppendLine("IMPORT FAILED (null root)");
                return;
            }

            DumpHierarchy(root.transform, 0, report);
            foreach (Renderer r in root.GetComponentsInChildren<Renderer>(true))
            {
                DumpRenderer(r, report);
            }

            // Frame the model on a floor.
            Bounds bounds = ComputeBounds(root);
            report.AppendLine("combined world bounds size=" + bounds.size.ToString("F4") + " center=" + bounds.center.ToString("F4") + " min=" + bounds.min.ToString("F4") + " max=" + bounds.max.ToString("F4"));

            var ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
            ground.name = "ProbeGround";
            ground.transform.position = new Vector3(0f, bounds.min.y, 0f);
            ground.transform.localScale = new Vector3(0.5f, 1f, 0.5f);
            var groundMat = new Material(Shader.Find("Universal Render Pipeline/Lit"));
            groundMat.color = new Color(0.22f, 0.23f, 0.25f, 1f);
            ground.GetComponent<Renderer>().sharedMaterial = groundMat;

            var lightGo = new GameObject("ProbeSun");
            var light = lightGo.AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 1.4f;
            light.color = new Color(1f, 0.97f, 0.92f, 1f);
            light.shadows = LightShadows.Soft;
            lightGo.transform.rotation = Quaternion.Euler(40f, -35f, 0f);

            var camGo = new GameObject("ProbeCamera");
            var cam = camGo.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.12f, 0.13f, 0.16f, 1f);
            cam.fieldOfView = 32f;
            cam.nearClipPlane = 0.05f;
            cam.farClipPlane = 50f;
            cam.allowHDR = false;
            cam.allowMSAA = false;
            var urpData = camGo.AddComponent<UniversalAdditionalCameraData>();
            urpData.renderPostProcessing = false;
            urpData.antialiasing = AntialiasingMode.None;

            Vector3 center = bounds.center;
            float dist = Mathf.Max(2.6f, bounds.size.y * 1.9f);
            // angle 0 = camera on +Z looking toward -Z, 90 = +X, 180 = -Z, 270 = -X
            string[] names = { "front_+Z", "right_+X", "back_-Z", "left_-X", "threequarter" };
            float[] angles = { 0f, 90f, 180f, 270f, 35f };
            const int size = 512;
            for (int i = 0; i < names.Length; i++)
            {
                float a = angles[i] * Mathf.Deg2Rad;
                Vector3 offset = new Vector3(Mathf.Sin(a) * dist, 0.15f, Mathf.Cos(a) * dist);
                cam.transform.position = center + offset;
                cam.transform.LookAt(center, Vector3.up);
                string file = Path.Combine(OutDir, "avatar_" + productId + "_" + names[i] + ".png");
                Capture(cam, size, file, report);
            }

            report.AppendLine("rendered views for " + productId + " into " + OutDir);

            // Cleanup scene objects.
            UnityEngine.Object.DestroyImmediate(root);
            UnityEngine.Object.DestroyImmediate(ground);
            UnityEngine.Object.DestroyImmediate(groundMat);
            UnityEngine.Object.DestroyImmediate(lightGo);
            UnityEngine.Object.DestroyImmediate(camGo);
        }

        static void Capture(Camera cam, int size, string file, StringBuilder report)
        {
            var rt = new RenderTexture(size, size, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            rt.antiAliasing = 1;
            rt.Create();
            cam.targetTexture = rt;
            cam.Render();
            RenderTexture prev = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false, false);
            tex.ReadPixels(new Rect(0, 0, size, size), 0, 0);
            tex.Apply();
            RenderTexture.active = prev;
            cam.targetTexture = null;
            byte[] png = tex.EncodeToPNG();
            File.WriteAllBytes(file, png);

            // quick foreground coverage stat
            Color32[] px = tex.GetPixels32();
            Color32 bg = new Color32(31, 33, 41, 255);
            int fg = 0;
            for (int i = 0; i < px.Length; i++)
            {
                if (Math.Abs(px[i].r - bg.r) + Math.Abs(px[i].g - bg.g) + Math.Abs(px[i].b - bg.b) > 24) fg++;
            }
            report.AppendLine("  captured " + Path.GetFileName(file) + " bytes=" + png.Length + " fgCoverage=" + (100f * fg / px.Length).ToString("0.0") + "%");

            UnityEngine.Object.DestroyImmediate(tex);
            rt.Release();
            UnityEngine.Object.DestroyImmediate(rt);
        }

        static Bounds ComputeBounds(GameObject root)
        {
            Renderer[] rs = root.GetComponentsInChildren<Renderer>(true);
            bool has = false;
            Bounds b = default;
            foreach (Renderer r in rs)
            {
                if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                if (!has) { b = r.bounds; has = true; }
                else b.Encapsulate(r.bounds);
            }
            return b;
        }

        static void DumpHierarchy(Transform t, int depth, StringBuilder report)
        {
            string indent = new string(' ', depth * 2);
            report.AppendLine(indent + "GO '" + t.name + "' active=" + t.gameObject.activeSelf + " activeInHierarchy=" + t.gameObject.activeInHierarchy +
                              " localPos=" + t.localPosition.ToString("F4") + " localRotEuler=" + t.localRotation.eulerAngles.ToString("F1") +
                              " localScale=" + t.localScale.ToString("F4") + " lossyScale=" + t.lossyScale.ToString("F4"));
            Component[] comps = t.GetComponents<Component>();
            foreach (Component c in comps)
            {
                if (c == null) continue;
                report.AppendLine(indent + "  comp " + c.GetType().Name + (c is Behaviour beh ? " enabled=" + beh.enabled : "") + (c is Renderer ren ? " rendererEnabled=" + ren.enabled : ""));
            }
            for (int i = 0; i < t.childCount; i++) DumpHierarchy(t.GetChild(i), depth + 1, report);
        }

        static void DumpRenderer(Renderer r, StringBuilder report)
        {
            string path = r.name;
            for (Transform t = r.transform.parent; t != null; t = t.parent) path = t.name + "/" + path;
            report.AppendLine("RENDERER '" + path + "' type=" + r.GetType().Name + " enabled=" + r.enabled + " activeInHierarchy=" + r.gameObject.activeInHierarchy +
                              " bounds.size=" + r.bounds.size.ToString("F4") + " bounds.center=" + r.bounds.center.ToString("F4"));
            MeshFilter mf = r.GetComponent<MeshFilter>();
            Mesh mesh = mf != null ? mf.sharedMesh : (r as SkinnedMeshRenderer)?.sharedMesh;
            if (mesh != null)
            {
                Vector3[] verts = mesh.vertices;
                Vector3[] norms = mesh.normals;
                Vector2[] uvs = mesh.uv;
                Vector3 mn = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
                Vector3 mx = new Vector3(float.MinValue, float.MinValue, float.MinValue);
                int zeroN = 0, nanN = 0;
                for (int i = 0; i < verts.Length; i++)
                {
                    mn = Vector3.Min(mn, verts[i]); mx = Vector3.Max(mx, verts[i]);
                }
                if (norms != null)
                {
                    for (int i = 0; i < norms.Length; i++)
                    {
                        float sq = norms[i].sqrMagnitude;
                        if (sq <= 1e-12f) zeroN++;
                        if (float.IsNaN(sq)) nanN++;
                    }
                }
                report.AppendLine("  MESH '" + mesh.name + "' verts=" + mesh.vertexCount + " tris=" + (mesh.triangles != null ? mesh.triangles.Length / 3 : -1) +
                                  " submeshes=" + mesh.subMeshCount + " normals=" + (norms != null ? norms.Length : 0) + " uv=" + (uvs != null ? uvs.Length : 0) +
                                  " localBounds.size=" + mesh.bounds.size.ToString("F4") + " localBounds.center=" + mesh.bounds.center.ToString("F4") +
                                  " vertexMin=" + mn.ToString("F4") + " vertexMax=" + mx.ToString("F4") + " zeroNormals=" + zeroN + " nanNormals=" + nanN +
                                  " indexFormat=" + mesh.indexFormat);
                if (norms != null && norms.Length > 0)
                {
                    report.AppendLine("  normals[0..2]=" + norms[0].ToString("F3") + " " + (norms.Length > 1 ? norms[1].ToString("F3") : "") + " " + (norms.Length > 2 ? norms[2].ToString("F3") : ""));
                }
            }
            Material[] mats = r.sharedMaterials;
            report.AppendLine("  sharedMaterials=" + (mats != null ? mats.Length : 0));
            if (mats != null)
            {
                foreach (Material m in mats)
                {
                    if (m == null) { report.AppendLine("    material=<null>"); continue; }
                    report.AppendLine("    material '" + m.name + "' shader='" + (m.shader != null ? m.shader.name : "<null>") + "' renderQueue=" + m.renderQueue +
                                      " passCount=" + (m.passCount) + " enableInstancing=" + m.enableInstancing);
                    report.AppendLine("      _BaseColor=" + (m.HasProperty("_BaseColor") ? m.GetColor("_BaseColor").ToString() : "n/a") +
                                      " _Color=" + (m.HasProperty("_Color") ? m.GetColor("_Color").ToString() : "n/a") +
                                      " _Surface=" + (m.HasProperty("_Surface") ? m.GetFloat("_Surface").ToString() : "n/a") +
                                      " _Cull=" + (m.HasProperty("_Cull") ? m.GetFloat("_Cull").ToString() : "n/a") +
                                      " _Smoothness=" + (m.HasProperty("_Smoothness") ? m.GetFloat("_Smoothness").ToString() : "n/a") +
                                      " _BumpScale=" + (m.HasProperty("_BumpScale") ? m.GetFloat("_BumpScale").ToString() : "n/a"));
                    Texture baseMap = m.HasProperty("_BaseMap") ? m.GetTexture("_BaseMap") : null;
                    Texture bumpMap = m.HasProperty("_BumpMap") ? m.GetTexture("_BumpMap") : null;
                    report.AppendLine("      _BaseMap=" + DescribeTex(baseMap) + " _BumpMap=" + DescribeTex(bumpMap));
                    string kw = "";
                    foreach (string k in m.shaderKeywords) kw += k + " ";
                    report.AppendLine("      keywords=[" + kw.Trim() + "] renderTypeTag=" + m.GetTag("RenderType", true));
                }
            }
        }

        static string DescribeTex(Texture t)
        {
            if (t == null) return "<null>";
            if (t is Texture2D t2) return "'" + t2.name + "' " + t2.width + "x" + t2.height + " fmt=" + t2.format + " linear=" + t2.isDataSRGB + " srgbFlag?";
            return "'" + t.name + "' " + t.width + "x" + t.height + " (" + t.GetType().Name + ")";
        }
    }
}
