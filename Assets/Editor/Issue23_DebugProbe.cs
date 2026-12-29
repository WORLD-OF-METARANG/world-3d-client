using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using UnityEngine;
using Network_A.Avatar;

public static class Issue23_DebugProbe
{
    public static void Run()
    {
        string root = @"C:\Users\benyamin\AppData\Local\Temp\Issue23Real";
        foreach (string id in new[] { "1423", "1424" })
        {
            string dir = Path.Combine(root, id);
            string fbx = Directory.GetFiles(dir, "*.fbx", SearchOption.AllDirectories)
                .OrderBy(f => new FileInfo(f).Length).First();
            Debug.Log($"[PROBE] ===== product {id}: {fbx} ({new FileInfo(fbx).Length} bytes)");

            MethodInfo mi = typeof(FbxImporter).GetMethod("ImportInternal",
                BindingFlags.NonPublic | BindingFlags.Static);
            FbxImporter.ImportResult result;
            try
            {
                result = (FbxImporter.ImportResult)mi.Invoke(null,
                    new object[] { File.ReadAllBytes(fbx), dir, id, CancellationToken.None });
            }
            catch (TargetInvocationException tie)
            {
                Debug.LogError($"[PROBE] {id} threw: {tie.InnerException}");
                continue;
            }

            Debug.Log($"[PROBE] {id} success={result.Success} error='{result.Error}' " +
                      $"meshes={result.Meshes.Count} materials={result.Materials.Count} textures={result.Textures.Count}");
            foreach (var lim in result.Limitations) Debug.Log($"[PROBE] {id} limitation: {lim}");
            for (int i = 0; i < result.Materials.Count; i++)
            {
                var m = result.Materials[i];
                if (m == null) { Debug.Log($"[PROBE] {id} material[{i}] = null"); continue; }
                Texture baseMap = m.HasProperty("_BaseMap") ? m.GetTexture("_BaseMap") : null;
                Texture main = m.mainTexture;
                Texture bump = m.HasProperty("_BumpMap") ? m.GetTexture("_BumpMap") : null;
                Debug.Log($"[PROBE] {id} material[{i}] '{m.name}' shader={m.shader.name} " +
                          $"main={(main != null ? main.name + ":" + main.width + "x" + main.height : "null")} " +
                          $"baseMap={(baseMap != null ? baseMap.name : "null")} " +
                          $"bump={(bump != null ? bump.name : "null")} color={m.color}");
            }

            if (result.RootObject == null) { Debug.Log($"[PROBE] {id} no root"); continue; }

            Debug.Log($"[PROBE] {id} root '{result.RootObject.name}' rot={result.RootObject.transform.localRotation.eulerAngles} " +
                      $"scale={result.RootObject.transform.localScale}");
            foreach (var renderer in result.RootObject.GetComponentsInChildren<Renderer>(true))
            {
                var mats = renderer.sharedMaterials;
                Debug.Log($"[PROBE] {id} renderer '{renderer.name}' materialCount={mats.Length} " +
                          $"mats=[{string.Join(", ", mats.Select(m => m == null ? "null" : m.name + "/" + (m.mainTexture != null ? m.mainTexture.name : "no-tex")))}]");
            }
            var parsed = FbxBinaryParser.Parse(File.ReadAllBytes(fbx));
            if (parsed.Success)
            {
                foreach (var node in parsed.Document.FindRoot("Objects").Children)
                {
                    if (node.Name == "Material" || node.Name == "Model")
                    {
                        long nid = FbxBinaryParser.AsLong(node.Properties[0], 0);
                        string nm = FbxBinaryParser.AsString(node.Properties[1]);
                        string at = node.Properties.Count > 2 ? FbxBinaryParser.AsString(node.Properties[2]) : "";
                        Debug.Log($"[PROBE] {id} node {node.Name} id={nid} name='{nm}' attr='{at}'");
                    }
                }
                foreach (var c in parsed.Document.FindRoot("Connections").Children)
                {
                    if (c.Name != "C" || c.Properties.Count < 3) continue;
                    Debug.Log($"[PROBE] {id} conn {FbxBinaryParser.AsString(c.Properties[0])} " +
                              $"{FbxBinaryParser.AsLong(c.Properties[1], 0)} -> {FbxBinaryParser.AsLong(c.Properties[2], 0)}" +
                              (c.Properties.Count > 3 ? " label='" + FbxBinaryParser.AsString(c.Properties[3]) + "'" : ""));
                }
            }
            var renderers = result.RootObject.GetComponentsInChildren<Renderer>(false);
            Debug.Log($"[PROBE] {id} active renderers={renderers.Length}, all renderers={result.RootObject.GetComponentsInChildren<Renderer>(true).Length}");
            if (renderers.Length > 0)
            {
                Bounds b = renderers[0].bounds;
                for (int i = 1; i < renderers.Length; i++) b.Encapsulate(renderers[i].bounds);
                Debug.Log($"[PROBE] {id} bounds center={b.center} size={b.size} min={b.min} max={b.max} " +
                          $"height={b.size.y:F4} rootWorld={result.RootObject.transform.position}");
            }

            foreach (Transform t in result.RootObject.GetComponentsInChildren<Transform>(true))
            {
                if (t == result.RootObject.transform) continue;
                var mf = t.GetComponent<MeshFilter>();
                string mb = "";
                if (mf != null && mf.sharedMesh != null)
                    mb = $" meshBounds(center={mf.sharedMesh.bounds.center} size={mf.sharedMesh.bounds.size}) verts={mf.sharedMesh.vertexCount} sub={mf.sharedMesh.subMeshCount}";
                Debug.Log($"[PROBE] {id} xform '{t.name}' lp={t.localPosition} lr={t.localRotation.eulerAngles} ls={t.localScale}{mb}");
            }

            foreach (var m in result.Materials) if (m != null) UnityEngine.Object.DestroyImmediate(m);
            foreach (var t2 in result.Textures) if (t2 != null) UnityEngine.Object.DestroyImmediate(t2);
            foreach (var mesh in result.Meshes) if (mesh != null) UnityEngine.Object.DestroyImmediate(mesh);
            UnityEngine.Object.DestroyImmediate(result.RootObject);
        }
    }
}
