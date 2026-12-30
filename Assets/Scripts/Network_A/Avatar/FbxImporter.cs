using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;

namespace Network_A.Avatar
{
    /// <summary>
    /// Runtime FBX binary importer (Unity side). Parses via FbxBinaryParser and builds
    /// meshes/materials/textures with the same ownership contract as GlbImporter:
    /// every created Mesh/Material/Texture is registered in ImportResult lists so the
    /// caller can transfer ownership (AvatarOwnedAssets) or destroy everything on failure.
    ///
    /// Verified against real Meta3D product files (FBX 7500, 3ds Max exports):
    ///   - Geometry: Vertices (d triplets), PolygonVertexIndex (i, last index encoded as
    ///     -(v+1)), LayerElementNormal (ByPolygonVertex/Direct + separate NormalsW),
    ///     LayerElementUV (ByPolygonVertex/IndexToDirect), LayerElementMaterial
    ///     (AllSame/ByPolygon).
    ///   - Model "Mesh" nodes carry Lcl Translation/Rotation/Scaling in Properties70.
    ///   - Materials carry DiffuseColor/SpecularColor/SpecularFactor/ShininessExponent/
    ///     TransparencyFactor/EmissiveColor/EmissiveFactor in Properties70.
    ///   - Texture nodes carry FileName/RelativeFilename; the referenced images are
    ///     EXTERNAL files shipped in the product ZIP (Videos have no embedded Content).
    ///   - Texture-to-Material connection labels include both standard names
    ///     (DiffuseColor/NormalMap/BumpMap/EmissiveColor) and 3ds Max forms
    ///     (3dsMax|maps|texmap_diffuse / texmap_bump / texmap_opacity ...).
    ///   - Connections are [S "OO"/"OP", childId, parentId, label?]; parent 0 = scene root.
    ///
    /// Supported: static meshes (triangles + n-gon fan triangulation), material setup on
    /// URP Lit / Standard, external + embedded textures (JPG/PNG), per-model transforms,
    /// global axis/unit conversion matching Unity's FBX importer defaults.
    /// NOT supported (reported, never silent): skinning/skeletons, animation, blend
    /// shapes, ASCII FBX files (explicit error), non-XYZ rotation orders.
    /// </summary>
    public static class FbxImporter
    {
        const int MaxFbxLength = 256 * 1024 * 1024;
        const int CancellationCheckInterval = 4096;
        const int MaxVertexCount = 2_000_000;
        const int MaxIndexCount = 6_000_000;

        static SynchronizationContext s_mainThreadContext;

        public class ImportResult
        {
            public bool Success;
            public string Error;
            public GameObject RootObject;
            public List<Mesh> Meshes = new List<Mesh>();
            public List<Material> Materials = new List<Material>();
            public List<Texture2D> Textures = new List<Texture2D>();
            public List<string> Limitations = new List<string>();

            // Diagnostics required by the avatar pipeline: whether the FBX carried a
            // usable skeleton, how many bones were bound, and how many texture slots
            // were actually attached to the imported materials.
            public bool Skinned;
            public int BoneCount;
            public int TextureAssigned;
        }

        // ------------------------------------------------------------------ entry points

        public static async Task<ImportResult> ImportFromPathAsync(
            string path, string textureSearchDir, string productId, CancellationToken ct = default)
        {
            var result = new ImportResult();
            if (string.IsNullOrWhiteSpace(path))
            {
                result.Error = "Empty path";
                return result;
            }
            if (!File.Exists(path))
            {
                result.Error = $"File not found: {path}";
                return result;
            }

            try
            {
                var info = new FileInfo(path);
                if (info.Length > MaxFbxLength)
                {
                    result.Error = $"FBX file size ({info.Length} bytes) exceeds the maximum allowed ({MaxFbxLength} bytes).";
                    return result;
                }
            }
            catch (Exception ex)
            {
                result.Error = "Failed to inspect file: " + ex.Message;
                return result;
            }

            byte[] data;
            // WebGL: FileStream async I/O is backed by ThreadPool and hangs the
            // browser (File.ReadAllBytesAsync never completes). Read synchronously.
            try
            {
                ct.ThrowIfCancellationRequested();
                data = File.ReadAllBytes(path);
                ct.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                result.Error = "Failed to read file: " + ex.Message;
                return result;
            }

            return await ImportFromBytesAsync(data, textureSearchDir, productId, ct);
        }

        public static async Task<ImportResult> ImportFromBytesAsync(
            byte[] data, string textureSearchDir, string productId, CancellationToken ct = default)
        {
            var result = new ImportResult();

            SynchronizationContext mainThread = ResolveMainThreadContext();
            if (mainThread == null)
            {
                result.Error = "FbxImporter: no Unity main-thread context available.";
                return result;
            }

            if (ReferenceEquals(SynchronizationContext.Current, mainThread))
            {
                try { return ImportInternal(data, textureSearchDir, productId, ct); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    result.Error = $"Import exception: {ex.Message}";
                    return result;
                }
            }

            var completion = new TaskCompletionSource<ImportResult>();
            mainThread.Post(_ =>
            {
                if (ct.IsCancellationRequested) { completion.TrySetCanceled(); return; }
                try { completion.TrySetResult(ImportInternal(data, textureSearchDir, productId, ct)); }
                catch (OperationCanceledException) { completion.TrySetCanceled(); }
                catch (Exception ex)
                {
                    var failed = new ImportResult();
                    failed.Error = $"Import exception: {ex.Message}";
                    completion.TrySetResult(failed);
                }
            }, null);

            return await completion.Task;
        }

        static SynchronizationContext ResolveMainThreadContext()
        {
            SynchronizationContext current = SynchronizationContext.Current;
            if (current != null &&
                (current.GetType().Name == "UnitySynchronizationContext" ||
                 // EditMode tests run on the editor's synchronization context.
                 current.GetType().Name == "UnityEditorSynchronizationContext"))
            {
                s_mainThreadContext = current;
                return current;
            }
            return s_mainThreadContext;
        }

        // ------------------------------------------------------------------ import

        static ImportResult ImportInternal(byte[] data, string textureSearchDir, string productId, CancellationToken ct)
        {
            var result = new ImportResult();

            try
            {
                FbxBinaryParser.FbxParseResult parsed = FbxBinaryParser.Parse(data);
                if (!parsed.Success)
                {
                    result.Error = parsed.Error;
                    if (parsed.IsAscii)
                        result.Error += " (ASCII FBX files are not supported; only binary FBX)";
                    return result;
                }

                var document = parsed.Document;
                Debug.Log($"[AvatarIssue23] FbxImporter: parsed FBX v{document.Version}, {document.NodeCount} nodes, productId={productId}");

                FbxBinaryParser.FbxNode objects = document.FindRoot("Objects");
                FbxBinaryParser.FbxNode connections = document.FindRoot("Connections");
                FbxBinaryParser.FbxNode globalSettings = document.FindRoot("GlobalSettings");
                if (objects == null || connections == null)
                {
                    result.Error = "FBX file has no Objects/Connections section.";
                    return result;
                }

                // ---- Global settings: axis + unit scale ---------------------------------
                AxisMapping axis = ReadAxisMapping(globalSettings);
                Debug.Log($"[AvatarIssue23] FbxImporter: upAxis={axis.UpAxis} sign={axis.UpAxisSign} unitScale={axis.UnitScaleFactor} -> rootEuler={axis.RootEuler}, windingFlip={axis.WindingFlip}, scale={axis.ScaleFactor}");

                // ---- index objects by id ------------------------------------------------
                var byId = new Dictionary<long, FbxBinaryParser.FbxNode>();
                foreach (FbxBinaryParser.FbxNode obj in objects.Children)
                {
                    if (obj.Properties.Count == 0) continue;
                    long id = FbxBinaryParser.AsLong(obj.Properties[0], 0);
                    if (id != 0 && !byId.ContainsKey(id)) byId.Add(id, obj);
                }

                // ---- connections ---------------------------------------------------------
                var connectionsList = new List<FbxConnection>();
                foreach (FbxBinaryParser.FbxNode c in connections.Children)
                {
                    if (!string.Equals(c.Name, "C", StringComparison.Ordinal)) continue;
                    // [S "OO"/"OP", L childId, L parentId, S label?]
                    if (c.Properties.Count < 3) continue;
                    string kind = FbxBinaryParser.AsString(c.Properties[0]);
                    long childId = FbxBinaryParser.AsLong(c.Properties[1], 0);
                    long parentId = FbxBinaryParser.AsLong(c.Properties[2], 0);
                    string label = c.Properties.Count >= 4 ? FbxBinaryParser.AsString(c.Properties[3]) : null;
                    if (string.IsNullOrEmpty(kind)) kind = "OO";
                    connectionsList.Add(new FbxConnection { Kind = kind, Child = childId, Parent = parentId, Label = label });
                }

                // ---- texture metadata (images resolved lazily per slot) ------------------
                var textureFiles = CollectTextureFiles(textureSearchDir);
                var texturesById = new Dictionary<long, FbxTextureData>();
                foreach (FbxBinaryParser.FbxNode obj in objects.Children)
                {
                    if (!string.Equals(obj.Name, "Texture", StringComparison.Ordinal)) continue;
                    ct.ThrowIfCancellationRequested();
                    var tex = BuildTextureData(obj, byId, connectionsList, textureFiles, textureSearchDir, ct);
                    if (tex != null) texturesById[tex.Id] = tex;
                }

                int resolvedTextureCount = 0;
                foreach (FbxTextureData tex in texturesById.Values)
                {
                    if (tex.ImageBytes != null && tex.ImageBytes.Length > 0) resolvedTextureCount++;
                }
                Debug.Log($"[AvatarIssue23] FbxImporter: texture resolution summary | resolved={resolvedTextureCount}/{texturesById.Count} unresolved={texturesById.Count - resolvedTextureCount} filesScanned={textureFiles.Count} productId={productId}");

                // ---- materials ------------------------------------------------------------
                var materialsById = new Dictionary<long, FbxMaterialData>();
                foreach (FbxBinaryParser.FbxNode obj in objects.Children)
                {
                    if (!string.Equals(obj.Name, "Material", StringComparison.Ordinal)) continue;
                    ct.ThrowIfCancellationRequested();
                    var mat = BuildMaterialData(obj, texturesById, connectionsList, result, ct);
                    if (mat != null && mat.Material != null) materialsById[mat.Id] = mat;
                }

                // ---- geometries ------------------------------------------------------------
                var geometriesById = new Dictionary<long, FbxGeometryData>();
                foreach (FbxBinaryParser.FbxNode obj in objects.Children)
                {
                    if (!string.Equals(obj.Name, "Geometry", StringComparison.Ordinal)) continue;
                    if (!HasAttrType(obj, "Mesh")) continue;
                    ct.ThrowIfCancellationRequested();
                    var geo = BuildGeometryData(obj, axis, result, ct);
                    if (geo != null) geometriesById[geo.Id] = geo;
                }

                // ---- skin (bones + weights) ------------------------------------------------
                Dictionary<long, FbxSkinData> skinsByGeometryId =
                    CollectSkins(connectionsList, byId, geometriesById, ct);

                // ---- detect unsupported features (report, never silent) --------------------
                int skinDeformers = 0, deformerCount = 0, animationNodes = 0;
                foreach (FbxBinaryParser.FbxNode obj in objects.Children)
                {
                    string attrType = GetAttrType(obj);
                    switch (obj.Name)
                    {
                        case "Deformer":
                            deformerCount++;
                            if (attrType == "Skin" || attrType == "Cluster") skinDeformers++;
                            break;
                        case "AnimationStack":
                        case "AnimationLayer":
                        case "AnimationCurveNode":
                        case "AnimationCurve":
                            animationNodes++;
                            break;
                    }
                }

                // ---- build the hierarchy ---------------------------------------------------
                GameObject root = new GameObject(string.IsNullOrEmpty(productId) ? "Avatar_FBX" : "Avatar_" + productId);
                result.RootObject = root;
                root.transform.localPosition = Vector3.zero;
                root.transform.localRotation = axis.RootQuaternion;
                root.transform.localScale = Vector3.one;

                int modelCount = BuildModelHierarchy(
                    objects, connectionsList, geometriesById, materialsById,
                    skinsByGeometryId, axis, root, result, ct);

                if (modelCount == 0)
                {
                    result.Error = "FBX contains no Mesh models with importable geometry.";
                    DestroyResultObjects(result);
                    SafeDestroy(root);
                    result.RootObject = null;
                    return result;
                }

                if (!NormalizeImportedRoot(root, result, productId))
                {
                    result.Error = "FBX imported geometry has no finite, usable vertical bounds.";
                    DestroyResultObjects(result);
                    SafeDestroy(root);
                    result.RootObject = null;
                    return result;
                }

                if (skinDeformers > 0 && !result.Skinned)
                    result.Limitations.Add($"Skeleton/skin deformer data present ({skinDeformers} deformers) but no usable bone binding was produced; the static bind pose is rendered.");
                if (animationNodes > 0)
                    result.Limitations.Add($"Animation data present ({animationNodes} animation nodes) but animation is not imported; a static pose is rendered.");

                result.Success = true;
                Debug.Log($"[AvatarIssue23] FbxImporter: imported {modelCount} model(s), {result.Meshes.Count} mesh(es), {result.Materials.Count} material(s), {result.Textures.Count} texture(s), textureAssigned={result.TextureAssigned}, skinned={result.Skinned}, boneCount={result.BoneCount}, productId={productId}");
                foreach (string limitation in result.Limitations)
                    Debug.LogWarning("[AvatarIssue23] FbxImporter limitation: " + limitation);
                return result;
            }
            catch (OperationCanceledException)
            {
                DestroyResultObjects(result);
                if (result.RootObject != null) SafeDestroy(result.RootObject);
                result.RootObject = null;
                throw;
            }
            catch (Exception ex)
            {
                DestroyResultObjects(result);
                if (result.RootObject != null) SafeDestroy(result.RootObject);
                result.RootObject = null;
                result.Success = false;
                result.Error = $"FBX import exception: {ex.Message}";
                return result;
            }
        }

        static void DestroyResultObjects(ImportResult result)
        {
            if (result.Meshes != null) { foreach (var m in result.Meshes) SafeDestroy(m); result.Meshes.Clear(); }
            if (result.Materials != null) { foreach (var m in result.Materials) SafeDestroy(m); result.Materials.Clear(); }
            if (result.Textures != null) { foreach (var t in result.Textures) SafeDestroy(t); result.Textures.Clear(); }
        }

        /// <summary>
        /// Lifecycle-aware destruction (Issue 23). UnityEngine.Object.Destroy is
        /// deferred until the end of the frame and is rejected outright in the
        /// editor's EditMode ("Destroy may not be called from edit mode!"), which
        /// both leaked objects after failed imports and spammed EditMode tests.
        /// - EditMode (editor, not playing): DestroyImmediate — synchronous, no warning.
        /// - PlayMode / player builds: Destroy — existing runtime behavior unchanged.
        /// Null and already-destroyed objects are ignored (Unity's overloaded
        /// == null also matches "fake null" references, which prevents double
        /// destruction), and persistent assets on disk are never touched.
        /// </summary>
        static void SafeDestroy(UnityEngine.Object obj)
        {
            if (obj == null) return;
            try
            {
#if UNITY_EDITOR
                if (!Application.isPlaying)
                {
                    if (UnityEditor.EditorUtility.IsPersistent(obj)) return; // never destroy assets on disk
                    UnityEngine.Object.DestroyImmediate(obj);
                    return;
                }
#endif
                UnityEngine.Object.Destroy(obj);
            }
            catch (Exception ex) { Debug.LogWarning($"[AvatarIssue23] FbxImporter SafeDestroy failed: {ex.Message}"); }
        }

        // ------------------------------------------------------------------ axis / scale

        class AxisMapping
        {
            public int UpAxis = 1;             // 0=X, 1=Y, 2=Z
            public int UpAxisSign = 1;
            public int FrontAxis = 2;
            public int FrontAxisSign = 1;
            public double UnitScaleFactor = 1.0;
            public Vector3 RootEuler = Vector3.zero;
            public Quaternion RootQuaternion = Quaternion.identity;
            public float ScaleFactor = 0.01f;  // cm -> Unity meters (x UnitScaleFactor)
            public bool WindingFlip = true;
        }

        static AxisMapping ReadAxisMapping(FbxBinaryParser.FbxNode globalSettings)
        {
            var axis = new AxisMapping();
            FbxBinaryParser.FbxNode props = globalSettings != null ? globalSettings.FindChild("Properties70") : null;
            if (props != null)
            {
                foreach (FbxBinaryParser.FbxNode p in props.Children)
                {
                    if (!string.Equals(p.Name, "P", StringComparison.Ordinal)) continue;
                    if (p.Properties.Count == 0) continue;
                    string name = FbxBinaryParser.AsString(p.Properties[0]);
                    if (string.IsNullOrEmpty(name)) continue;
                    if (!TryReadNumericTail(p, out double[] values) || values.Length == 0) continue;
                    double value = values[0];
                    switch (name)
                    {
                        case "UpAxis": axis.UpAxis = (int)value; break;
                        case "UpAxisSign": axis.UpAxisSign = (int)value; break;
                        case "FrontAxis": axis.FrontAxis = (int)value; break;
                        case "FrontAxisSign": axis.FrontAxisSign = (int)value; break;
                        case "UnitScaleFactor":
                        case "OriginalUnitScaleFactor":
                            axis.UnitScaleFactor = value;
                            break;
                    }
                }
            }

            if (axis.UnitScaleFactor <= 0) axis.UnitScaleFactor = 1.0;
            axis.ScaleFactor = 0.01f * (float)axis.UnitScaleFactor;

            // FBX right-handed (CCW front faces) -> Unity left-handed (CW front faces):
            // a proper rotation preserves handedness, so triangle winding must flip.
            // A mirrored mapping (det < 0) flips handedness already, so no winding flip.
            switch (axis.UpAxis)
            {
                case 1: // Y-up: identity
                    axis.RootEuler = Vector3.zero;
                    axis.RootQuaternion = Quaternion.identity;
                    axis.WindingFlip = axis.UpAxisSign >= 0;
                    break;
                case 2: // Z-up
                    if (axis.UpAxisSign >= 0)
                    {
                        // Unity(x, y, z) = FBX(x, z, -y)  == Rotate(-90, 0, 0)
                        axis.RootEuler = new Vector3(-90f, 0f, 0f);
                        axis.WindingFlip = true;
                    }
                    else
                    {
                        // up = -Z: Unity(x, y, z) = FBX(x, -z, -y) == Rotate(90, 0, 0)
                        axis.RootEuler = new Vector3(90f, 0f, 0f);
                        axis.WindingFlip = false;
                    }
                    break;
                case 0: // X-up
                    if (axis.UpAxisSign >= 0)
                    {
                        axis.RootEuler = new Vector3(0f, 0f, 90f);
                        axis.WindingFlip = true;
                    }
                    else
                    {
                        axis.RootEuler = new Vector3(0f, 0f, -90f);
                        axis.WindingFlip = false;
                    }
                    break;
                default:
                    Debug.LogWarning($"[AvatarIssue23] FbxImporter: unexpected UpAxis {axis.UpAxis}; using Y-up.");
                    axis.UpAxis = 1;
                    axis.RootQuaternion = Quaternion.identity;
                    axis.WindingFlip = true;
                    break;
            }

            return axis;
        }

        // ------------------------------------------------------------------ object helpers

        static string GetAttrType(FbxBinaryParser.FbxNode obj)
        {
            return obj != null && obj.Properties.Count >= 3 ? FbxBinaryParser.AsString(obj.Properties[2]) : null;
        }

        static bool HasAttrType(FbxBinaryParser.FbxNode obj, string attrType)
        {
            return string.Equals(GetAttrType(obj), attrType, StringComparison.Ordinal);
        }

        class FbxConnection
        {
            public string Kind;
            public long Child;
            public long Parent;
            public string Label;
        }

        class FbxTextureData
        {
            public long Id;
            public string FileName;
            public string RelativeFileName;
            public byte[] ImageBytes;      // resolved encoded image (jpg/png), may be null
            public string ResolvedPath;    // extract-dir file the reference resolved to
            public string ResolveMethod;   // exact | fuzzy <score>
        }

        class FbxMaterialData
        {
            public long Id;
            public string Name;
            public Material Material;
        }

        class FbxGeometryData
        {
            public long Id;
            public Mesh Mesh;
            public int SubmeshCount;

            // Expanded per-corner vertices in Mesh.vertices order. The value at [corner]
            // is the FBX control-point index that vertex came from; skin weights are
            // authored per control point, so this map lets us duplicate them onto the
            // expanded corner stream.
            public int ControlPointCount;
            public int[] CornerControlPoints;
        }

        class FbxSkinCluster
        {
            public long BoneModelId;
            public int[] Indexes;   // control-point indices
            public float[] Weights; // parallel to Indexes
        }

        class FbxSkinData
        {
            public long GeometryId;
            public List<FbxSkinCluster> Clusters = new List<FbxSkinCluster>();
        }

        enum TextureSlot { Diffuse, Normal, Emissive, Alpha, Specular, Ignore }

        static TextureSlot ClassifyTextureSlot(string label)
        {
            if (string.IsNullOrEmpty(label)) return TextureSlot.Ignore;
            string l = label.ToLowerInvariant();
            if (l.Contains("texmap_diffuse") || l == "diffusecolor" || l.Contains("diffusetexture") ||
                l.Contains("diffuse") || l.Contains("albedo") || l.Contains("_d.") ||
                l.Contains("_d_") || l.EndsWith("_d") || l.Contains("_basecolor") ||
                l.Contains("_color")) return TextureSlot.Diffuse;
            if (l.Contains("texmap_bump") || l == "normalmap" || l == "bumpmap" ||
                l.Contains("normaltexture") || l.Contains("normal") || l.Contains("_n.") ||
                l.Contains("_n_") || l.EndsWith("_n") || l.Contains("_bump")) return TextureSlot.Normal;
            if (l.Contains("texmap_emission") || l.Contains("texmap_selfillum") || l == "emissivecolor" || l.Contains("emissivetexture")) return TextureSlot.Emissive;
            if (l.Contains("texmap_opacity") || l.Contains("transparencycolor")) return TextureSlot.Alpha;
            if (l == "specularcolor" || l.Contains("speculartexture") || l.Contains("texmap_reflection") || l.Contains("texmap_refract")) return TextureSlot.Specular;
            return TextureSlot.Ignore;
        }

        // ------------------------------------------------------------------ textures

        static List<string> CollectTextureFiles(string textureSearchDir)
        {
            var files = new List<string>();
            if (string.IsNullOrWhiteSpace(textureSearchDir) || !Directory.Exists(textureSearchDir)) return files;
            try
            {
                foreach (string file in Directory.EnumerateFiles(textureSearchDir, "*", SearchOption.AllDirectories))
                    files.Add(file);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[AvatarIssue23] FbxImporter: texture file enumeration failed: " + ex.Message);
            }
            return files;
        }

        /// <summary>Collects texture metadata only; images are decoded during material build.</summary>
        static FbxTextureData BuildTextureData(
            FbxBinaryParser.FbxNode obj,
            Dictionary<long, FbxBinaryParser.FbxNode> byId,
            List<FbxConnection> connections,
            List<string> textureFiles,
            string textureSearchDir,
            CancellationToken ct)
        {
            var tex = new FbxTextureData { Id = FbxBinaryParser.AsLong(obj.Properties.Count > 0 ? obj.Properties[0] : null, 0) };

            FbxBinaryParser.FbxNode fileNameNode = obj.FindChild("FileName");
            FbxBinaryParser.FbxNode relativeNode = obj.FindChild("RelativeFilename");
            tex.FileName = fileNameNode != null && fileNameNode.Properties.Count > 0 ? FbxBinaryParser.AsString(fileNameNode.Properties[0]) : null;
            tex.RelativeFileName = relativeNode != null && relativeNode.Properties.Count > 0 ? FbxBinaryParser.AsString(relativeNode.Properties[0]) : null;

            // Embedded content from the connected Video node (OO Video -> Texture), if any.
            byte[] embedded = null;
            foreach (FbxConnection c in connections)
            {
                if (c.Kind != "OO" || c.Parent != tex.Id) continue;
                if (!byId.TryGetValue(c.Child, out FbxBinaryParser.FbxNode video)) continue;
                if (!string.Equals(video.Name, "Video", StringComparison.Ordinal)) continue;
                FbxBinaryParser.FbxNode content = video.FindChild("Content");
                if (content != null && content.Properties.Count > 0 && content.Properties[0].Type == 'R')
                {
                    embedded = content.Properties[0].Bytes;
                    break;
                }
            }

            if (tex.FileName == null && tex.RelativeFileName == null && embedded == null)
                return null; // nothing usable

            // Resolve the image bytes: exact basename first, then a token-normalized match
            // (the archive renumbers the scan folder: FBX 10003_w_Myriam_* ships as
            // 10016_w_Myriam_*), then embedded content.
            byte[] imageBytes = null;
            if (textureFiles.Count > 0)
            {
                string requestedRelative = SanitizeFileName(tex.RelativeFileName);
                string requestedFile = SanitizeFileName(tex.FileName);
                string resolveMethod;
                string resolved = ResolveTextureFile(textureFiles, requestedRelative, requestedFile, out resolveMethod);
                if (resolved != null)
                {
                    try
                    {
                        imageBytes = File.ReadAllBytes(resolved);
                        tex.ResolvedPath = resolved;
                        tex.ResolveMethod = resolveMethod;
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning($"[AvatarIssue23] FbxImporter: failed to read texture file '{resolved}': {ex.Message}");
                    }
                }

                Debug.Log($"[AvatarIssue23] FbxImporter: texture resolve | relative='{tex.RelativeFileName}' file='{tex.FileName}' -> '{(resolved != null ? Path.GetFileName(resolved) : "<not found>")}' via {resolveMethod ?? "none"}");
            }
            if (imageBytes == null && embedded != null && embedded.Length > 0)
                imageBytes = embedded;

            if (imageBytes == null)
            {
                Debug.LogWarning($"[AvatarIssue23] FbxImporter: texture not found | relative='{tex.RelativeFileName}' file='{tex.FileName}' | scanned {textureFiles.Count} file(s) under '{textureSearchDir}'; material will be untextured.");
                return tex;
            }

            tex.ImageBytes = imageBytes;
            return tex;
        }

        static Texture2D CreateTextureFromImage(byte[] imageBytes, bool srgb, string slotLabel, string resolvedPath, ImportResult result)
        {
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, mipChain: true, linear: !srgb);
            result.Textures.Add(texture);
            if (!texture.LoadImage(imageBytes, markNonReadable: false))
            {
                result.Textures.Remove(texture);
                SafeDestroy(texture);
                Debug.LogWarning($"[AvatarIssue23] FbxImporter: texture '{Path.GetFileName(resolvedPath ?? slotLabel)}' image bytes could not be decoded (LoadImage failed).");
                return null;
            }
            texture.name = string.IsNullOrEmpty(resolvedPath)
                ? (string.IsNullOrEmpty(slotLabel) ? "FBX_Texture" : slotLabel)
                : Path.GetFileNameWithoutExtension(resolvedPath);
            texture.wrapMode = TextureWrapMode.Repeat;
            texture.filterMode = FilterMode.Bilinear;
            texture.anisoLevel = 4;
            return texture;
        }

        static string SanitizeFileName(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return null;
            string s = raw.Replace("\\", "/");
            int idx = s.LastIndexOf('/');
            return idx >= 0 ? s.Substring(idx + 1) : s;
        }

        static string FindFileByName(List<string> files, string fileName)
        {
            if (string.IsNullOrEmpty(fileName)) return null;
            string target = fileName.ToLowerInvariant();
            foreach (string file in files)
            {
                string name = Path.GetFileName(file);
                if (!string.IsNullOrEmpty(name) && name.ToLowerInvariant() == target) return file;
            }
            return null;
        }

        // ---- texture filename normalization -----------------------------------------
        // Real Meta3D archives renumber the scan folder when the product is packed:
        // the FBX references C:\__SHARE\_Modelos Scans 3D\10003_w_Myriam\tex\
        // 10003_w_Myriam_Body_D_8k.jpg while the ZIP ships
        // tex\10016_w_Myriam_Body_D_2k.jpg. Exact basename matching therefore finds
        // nothing and the material is imported untextured. The helpers below compare
        // filenames by their meaningful tokens (ignoring the numeric model prefix,
        // resolution tags and extension) and require the texture slot token to agree
        // so a normal map can never be bound as a diffuse map.

        static readonly char[] TextureTokenSeparators =
            { '_', '-', ' ', '.', '(', ')', '[', ']', '+', '@', '#', '&' };

        static string ResolveTextureFile(
            List<string> files, string relativeName, string fileName, out string method)
        {
            method = null;
            if (files == null || files.Count == 0) return null;

            if (!string.IsNullOrEmpty(relativeName))
            {
                string exact = FindFileByName(files, relativeName);
                if (exact != null) { method = "exact relative"; return PreferLowerResolutionSibling(files, exact, ref method); }
            }

            if (!string.IsNullOrEmpty(fileName))
            {
                string exact = FindFileByName(files, fileName);
                if (exact != null) { method = "exact file"; return PreferLowerResolutionSibling(files, exact, ref method); }
            }

            string fuzzy = FindFuzzyTextureFile(files, relativeName, out method);
            if (fuzzy == null &&
                !string.Equals(fileName, relativeName, StringComparison.OrdinalIgnoreCase))
            {
                fuzzy = FindFuzzyTextureFile(files, fileName, out method);
            }
            return fuzzy;
        }

        /// <summary>
        /// Exact-name resolution still prefers the 2k sibling over an 8k/16k file that
        /// ships next to it. A single 8k normal map decodes to ~268 MB RGBA and is not
        /// viable in WebGL. Only same-directory files with an identical token sequence
        /// qualify, so unrelated maps can never replace the requested one.
        /// </summary>
        static string PreferLowerResolutionSibling(List<string> files, string exactFile, ref string method)
        {
            List<string> exactTokens = TokenizeTextureName(Path.GetFileName(exactFile));
            if (exactTokens.Count == 0) return exactFile;

            int bestRank = ResolutionRank(exactFile);
            if (bestRank == 0) return exactFile; // already the preferred 2k variant

            string directory = Path.GetDirectoryName(exactFile);
            string bestFile = exactFile;

            foreach (string file in files)
            {
                if (string.Equals(file, exactFile, StringComparison.OrdinalIgnoreCase)) continue;
                if (!string.Equals(Path.GetDirectoryName(file), directory, StringComparison.OrdinalIgnoreCase)) continue;

                List<string> tokens = TokenizeTextureName(Path.GetFileName(file));
                if (!TokenSequencesEqual(tokens, exactTokens)) continue;

                int rank = ResolutionRank(file);
                if (rank >= bestRank) continue;

                bestFile = file;
                bestRank = rank;
            }

            if (!string.Equals(bestFile, exactFile, StringComparison.OrdinalIgnoreCase))
            {
                method += $" (preferred {Path.GetFileName(bestFile)} over {Path.GetFileName(exactFile)})";
            }
            return bestFile;
        }

        static bool TokenSequencesEqual(List<string> a, List<string> b)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
            {
                if (!string.Equals(a[i], b[i], StringComparison.Ordinal)) return false;
            }
            return true;
        }

        static string FindFuzzyTextureFile(List<string> files, string requestedName, out string method)
        {
            method = null;
            List<string> requestedTokens = TokenizeTextureName(requestedName);
            if (requestedTokens.Count == 0) return null;

            string requestedSlot = ClassifyTextureNameSlot(requestedTokens);
            string bestFile = null;
            double bestScore = 0.0;
            int bestResolutionRank = int.MaxValue;

            foreach (string file in files)
            {
                List<string> candidateTokens = TokenizeTextureName(Path.GetFileName(file));
                if (candidateTokens.Count == 0) continue;

                if (!string.IsNullOrEmpty(requestedSlot))
                {
                    string candidateSlot = ClassifyTextureNameSlot(candidateTokens);
                    if (!string.IsNullOrEmpty(candidateSlot) &&
                        !string.Equals(candidateSlot, requestedSlot, StringComparison.Ordinal))
                    {
                        continue;
                    }
                }

                int shared = 0;
                foreach (string token in requestedTokens)
                {
                    if (candidateTokens.Contains(token)) shared++;
                }
                if (shared == 0) continue;

                double score = (double)shared / Math.Max(requestedTokens.Count, candidateTokens.Count);
                int resolutionRank = ResolutionRank(file);
                bool better =
                    score > bestScore + 0.0001 ||
                    (Math.Abs(score - bestScore) <= 0.0001 && resolutionRank < bestResolutionRank);
                if (!better) continue;

                bestFile = file;
                bestScore = score;
                bestResolutionRank = resolutionRank;
            }

            if (bestFile == null || bestScore < 0.5) return null;

            method = $"fuzzy {bestScore:0.00}";
            return bestFile;
        }

        static List<string> TokenizeTextureName(string rawFileName)
        {
            var tokens = new List<string>();
            if (string.IsNullOrEmpty(rawFileName)) return tokens;

            string stem = Path.GetFileNameWithoutExtension(rawFileName).ToLowerInvariant();
            string[] parts = stem.Split(TextureTokenSeparators, StringSplitOptions.RemoveEmptyEntries);
            foreach (string part in parts)
            {
                string token = part.Trim();
                if (token.Length == 0) continue;
                if (IsAllDigits(token)) continue;       // 10003 / 10016 model-id prefix or sequence
                if (IsResolutionToken(token)) continue; // 1k / 2k / 4k / 8k / 16k
                tokens.Add(token);
            }
            return tokens;
        }

        static bool IsAllDigits(string token)
        {
            if (string.IsNullOrEmpty(token)) return false;
            for (int i = 0; i < token.Length; i++)
            {
                if (token[i] < '0' || token[i] > '9') return false;
            }
            return true;
        }

        static bool IsResolutionToken(string token)
        {
            if (token.Length < 2 || token.Length > 3) return false;
            if (token[token.Length - 1] != 'k') return false;
            for (int i = 0; i < token.Length - 1; i++)
            {
                if (token[i] < '0' || token[i] > '9') return false;
            }
            return true;
        }

        /// <summary>
        /// Conservative slot detection from filename tokens. Only a clear D/N/E/A/S token
        /// counts; ambiguous names return null and are allowed to match any slot.
        /// </summary>
        static string ClassifyTextureNameSlot(List<string> tokens)
        {
            foreach (string token in tokens)
            {
                switch (token)
                {
                    case "d":
                    case "diff":
                    case "diffuse":
                    case "diffusecolor":
                    case "basecolor":
                    case "albedo":
                    case "col":
                    case "color":
                        return "diffuse";
                    case "n":
                    case "nrm":
                    case "norm":
                    case "normal":
                    case "normalmap":
                    case "bump":
                    case "bumpmap":
                        return "normal";
                    case "e":
                    case "emis":
                    case "emissive":
                    case "emission":
                        return "emissive";
                    case "a":
                    case "alpha":
                    case "opacity":
                    case "mask":
                        return "alpha";
                    case "s":
                    case "spec":
                    case "specular":
                    case "rough":
                    case "roughness":
                    case "metal":
                    case "metallic":
                        return "specular";
                }
            }
            return null;
        }

        /// <summary>
        /// Lower is preferred. 2k keeps scan avatars sharp enough for a character
        /// while avoiding 8k normal maps (8192^2 RGBA is ~268 MB and kills WebGL).
        /// </summary>
        static int ResolutionRank(string file)
        {
            string stem = Path.GetFileNameWithoutExtension(file).ToLowerInvariant();
            if (ContainsResolutionTag(stem, "2k")) return 0;
            if (ContainsResolutionTag(stem, "1k")) return 1;
            if (ContainsResolutionTag(stem, "4k")) return 2;
            if (ContainsResolutionTag(stem, "8k")) return 4;
            if (ContainsResolutionTag(stem, "16k")) return 5;
            return 3;
        }

        static bool ContainsResolutionTag(string stem, string tag)
        {
            return stem.EndsWith(tag, StringComparison.Ordinal) ||
                   stem.Contains("_" + tag) ||
                   stem.Contains(tag + "_");
        }

        // ------------------------------------------------------------------ materials

        static FbxMaterialData BuildMaterialData(
            FbxBinaryParser.FbxNode obj,
            Dictionary<long, FbxTextureData> texturesById,
            List<FbxConnection> connections,
            ImportResult result,
            CancellationToken ct)
        {
            var data = new FbxMaterialData { Id = FbxBinaryParser.AsLong(obj.Properties.Count > 0 ? obj.Properties[0] : null, 0) };
            data.Name = obj.Properties.Count >= 2 ? FbxBinaryParser.AsString(obj.Properties[1]) : null;
            if (string.IsNullOrEmpty(data.Name)) data.Name = "FBX_Material_" + data.Id;

            Color diffuse = new Color(0.8f, 0.8f, 0.8f, 1f);
            Color specular = Color.black;
            double specularFactor = 1.0;
            double shininess = 100.0;
            double transparencyFactor = 0.0;
            double opacityFactor = 1.0;
            Color emissive = Color.black;
            double emissiveFactor = 0.0;

            FbxBinaryParser.FbxNode props = obj.FindChild("Properties70");
            if (props != null)
            {
                foreach (FbxBinaryParser.FbxNode p in props.Children)
                {
                    if (!string.Equals(p.Name, "P", StringComparison.Ordinal) || p.Properties.Count == 0) continue;
                    string name = FbxBinaryParser.AsString(p.Properties[0]);
                    if (string.IsNullOrEmpty(name)) continue;

                    if (!TryReadNumericTail(p, out double[] values) || values.Length == 0) continue;
                    double a = values[0];
                    double b = values.Length > 1 ? values[1] : 0;
                    double c = values.Length > 2 ? values[2] : 0;
                    double d = values.Length > 3 ? values[3] : 1;

                    switch (name)
                    {
                        case "DiffuseColor": diffuse = new Color((float)a, (float)b, (float)c, (float)d); break;
                        case "SpecularColor": specular = new Color((float)a, (float)b, (float)c, 1f); break;
                        case "SpecularFactor": specularFactor = a; break;
                        case "ShininessExponent": shininess = a; break;
                        case "TransparencyFactor": transparencyFactor = a; break;
                        case "OpacityFactor": opacityFactor = a; break;
                        case "EmissiveColor": emissive = new Color((float)a, (float)b, (float)c, 1f); break;
                        case "EmissiveFactor": emissiveFactor = a; break;
                    }
                }
            }

            Shader shader = ResolveLitShader();
            if (shader == null)
            {
                Debug.LogError("[AvatarIssue23] FbxImporter: no Lit shader found (URP/Lit nor Standard).");
                return null;
            }

            var material = new Material(shader) { name = data.Name };
            result.Materials.Add(material);

            // Issue 23: the material was created and registered but never handed to the
            // FbxMaterialData, so `materialsById` dropped every Material node and every
            // model silently rendered with FBX_Fallback (no real material, no textures).
            // Material connections in the real Meta3D FBX files are valid; only this
            // hand-off was missing.
            data.Material = material;

            // Smoothness: scan-like assets often have zero specular; respect that.
            float specStrength = Mathf.Clamp01((float)(specularFactor * specular.maxColorComponent));
            float smoothness = specStrength * Mathf.Clamp01((float)(shininess / 1024.0));
            material.color = diffuse;
            if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", diffuse);
            if (material.HasProperty("_Color")) material.SetColor("_Color", diffuse);
            if (material.HasProperty("_Smoothness")) material.SetFloat("_Smoothness", smoothness);
            if (material.HasProperty("_Glossiness")) material.SetFloat("_Glossiness", smoothness);
            if (material.HasProperty("_SpecularHighlights") && specStrength <= 0.01f)
                material.SetFloat("_SpecularHighlights", 0f);

            if (emissiveFactor > 0.001 && emissive.maxColorComponent > 0.001f)
            {
                material.EnableKeyword("_EMISSION");
                if (material.HasProperty("_EmissionColor")) material.SetColor("_EmissionColor", emissive * (float)emissiveFactor);
            }

            // Transparency: FBX TransparencyFactor is "how transparent" (0 = opaque).
            bool transparent = transparencyFactor > 0.01 || opacityFactor < 0.99;
            if (shader.name.StartsWith("Universal Render Pipeline/", StringComparison.Ordinal))
                ConfigureAlpha(material, transparent);
            else
                ConfigureStandardAlpha(material, transparent);

            // Connected textures (OP Texture -> Material, label selects the slot).
            foreach (FbxConnection c in connections)
            {
                if (c.Kind != "OP" || c.Parent != data.Id) continue;
                if (!texturesById.TryGetValue(c.Child, out FbxTextureData tex)) continue;
                if (tex.ImageBytes == null) continue;
                ct.ThrowIfCancellationRequested();

                TextureSlot slot = ClassifyTextureSlot(c.Label);
                switch (slot)
                {
                    case TextureSlot.Diffuse:
                    case TextureSlot.Alpha:
                    {
                        Texture2D colorTex = CreateTextureFromImage(tex.ImageBytes, srgb: true, c.Label, tex.ResolvedPath, result);
                        if (colorTex == null) break;
                        bool colorBound = false;
                        if (material.HasProperty("_BaseMap")) { material.SetTexture("_BaseMap", colorTex); colorBound = true; }
                        if (material.HasProperty("_MainTex")) { material.SetTexture("_MainTex", colorTex); colorBound = true; }
                        if (colorBound) result.TextureAssigned++;
                        Debug.Log($"[AvatarIssue23] FbxImporter: bound diffuse texture '{colorTex.name}' to material '{data.Name}' (slot={c.Label}, source={tex.ResolveMethod ?? "embedded"})");
                        if (slot == TextureSlot.Alpha && !transparent)
                        {
                            // A texture-driven alpha implies the material is not opaque.
                            if (material.HasProperty("_Surface"))
                                ConfigureAlpha(material, true);
                        }
                        break;
                    }
                    case TextureSlot.Normal:
                    {
                        Texture2D normalTex = CreateTextureFromImage(tex.ImageBytes, srgb: false, c.Label, tex.ResolvedPath, result);
                        if (normalTex == null) break;
                        if (material.HasProperty("_BumpMap")) { material.SetTexture("_BumpMap", normalTex); result.TextureAssigned++; }
                        material.EnableKeyword("_NORMALMAP");
                        Debug.Log($"[AvatarIssue23] FbxImporter: bound normal texture '{normalTex.name}' to material '{data.Name}' (slot={c.Label}, source={tex.ResolveMethod ?? "embedded"})");
                        break;
                    }
                    case TextureSlot.Emissive:
                    {
                        Texture2D emissiveTex = CreateTextureFromImage(tex.ImageBytes, srgb: true, c.Label, tex.ResolvedPath, result);
                        if (emissiveTex == null) break;
                        material.EnableKeyword("_EMISSION");
                        if (material.HasProperty("_EmissionMap")) { material.SetTexture("_EmissionMap", emissiveTex); result.TextureAssigned++; }
                        Debug.Log($"[AvatarIssue23] FbxImporter: bound emissive texture '{emissiveTex.name}' to material '{data.Name}' (slot={c.Label})");
                        break;
                    }
                    case TextureSlot.Specular:
                    {
                        Texture2D specTex = CreateTextureFromImage(tex.ImageBytes, srgb: true, c.Label, tex.ResolvedPath, result);
                        if (specTex == null) break;
                        // URP Lit approximates specular maps via smoothness boost.
                        if (material.HasProperty("_Smoothness")) material.SetFloat("_Smoothness", Mathf.Max(smoothness, 0.35f));
                        if (material.HasProperty("_SpecGlossMap")) { material.SetTexture("_SpecGlossMap", specTex); result.TextureAssigned++; }
                        Debug.Log($"[AvatarIssue23] FbxImporter: bound specular texture '{specTex.name}' to material '{data.Name}' (slot={c.Label})");
                        break;
                    }
                    default:
                        Debug.LogWarning($"[AvatarIssue23] FbxImporter: ignoring texture slot '{c.Label}' on material '{data.Name}'.");
                        break;
                }
            }

            // Some 3ds Max / scan exports omit usable OP labels or label their textures
            // only with filenames. Bind the resolved diffuse and normal files by filename
            // as a last resort so an avatar never stays on a textureless magenta material.
            bool diffuseBound = material.HasProperty("_BaseMap") && material.GetTexture("_BaseMap") != null ||
                                material.HasProperty("_MainTex") && material.GetTexture("_MainTex") != null;
            bool normalBound = material.HasProperty("_BumpMap") && material.GetTexture("_BumpMap") != null;

            foreach (FbxTextureData tex in texturesById.Values)
            {
                ct.ThrowIfCancellationRequested();
                if (tex.ImageBytes == null) continue;

                TextureSlot fallbackSlot = ClassifyTextureSlot(tex.RelativeFileName);
                if (fallbackSlot == TextureSlot.Ignore)
                    fallbackSlot = ClassifyTextureSlot(tex.FileName);
                if (fallbackSlot == TextureSlot.Ignore)
                    fallbackSlot = ClassifyTextureSlot(tex.ResolvedPath);

                if (fallbackSlot == TextureSlot.Diffuse && !diffuseBound)
                {
                    Texture2D colorTex = CreateTextureFromImage(tex.ImageBytes, srgb: true, tex.RelativeFileName ?? tex.FileName, tex.ResolvedPath, result);
                    if (colorTex != null)
                    {
                        if (material.HasProperty("_BaseMap")) material.SetTexture("_BaseMap", colorTex);
                        if (material.HasProperty("_MainTex")) material.SetTexture("_MainTex", colorTex);
                        result.TextureAssigned++;
                        diffuseBound = true;
                        Debug.Log($"[AvatarIssue23] FbxImporter: fallback-bound diffuse texture '{colorTex.name}' to material '{data.Name}' from filename/source");
                    }
                }
                else if (fallbackSlot == TextureSlot.Normal && !normalBound)
                {
                    Texture2D normalTex = CreateTextureFromImage(tex.ImageBytes, srgb: false, tex.RelativeFileName ?? tex.FileName, tex.ResolvedPath, result);
                    if (normalTex != null)
                    {
                        if (material.HasProperty("_BumpMap")) material.SetTexture("_BumpMap", normalTex);
                        material.EnableKeyword("_NORMALMAP");
                        result.TextureAssigned++;
                        normalBound = true;
                        Debug.Log($"[AvatarIssue23] FbxImporter: fallback-bound normal texture '{normalTex.name}' to material '{data.Name}' from filename/source");
                    }
                }

                if (diffuseBound && normalBound) break;
            }

            return data;
        }

        static Shader ResolveLitShader()
        {
            Shader urpLit = Shader.Find("Universal Render Pipeline/Lit");
            if (urpLit != null) return urpLit;

            // In a URP project the built-in Standard shader is not rendered at all
            // (objects show up magenta), so never use it while a render pipeline is
            // active. Prefer another URP shader and report the configuration problem.
            if (GraphicsSettings.currentRenderPipeline != null)
            {
                Shader urpUnlit = Shader.Find("Universal Render Pipeline/Unlit");
                if (urpUnlit != null)
                {
                    Debug.LogError("[AvatarIssue23] FbxImporter: 'Universal Render Pipeline/Lit' was not found (stripped from this build?). Falling back to URP/Unlit so avatars do not render magenta. Add URP/Lit to Project Settings > Graphics > Always Included Shaders.");
                    return urpUnlit;
                }

                Debug.LogError("[AvatarIssue23] FbxImporter: no URP shader found. Avatar materials would render magenta. Add URP/Lit to Project Settings > Graphics > Always Included Shaders.");
                return null;
            }

            return Shader.Find("Standard");
        }

        static void ConfigureAlpha(Material mat, bool transparent)
        {
            if (!transparent)
            {
                mat.SetFloat("_Surface", 0f);
                mat.SetFloat("_AlphaClip", 0f);
                mat.SetFloat("_SrcBlend", (float)BlendMode.One);
                mat.SetFloat("_DstBlend", (float)BlendMode.Zero);
                mat.SetFloat("_ZWrite", 1f);
                mat.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");
                mat.DisableKeyword("_ALPHATEST_ON");
                mat.SetOverrideTag("RenderType", "Opaque");
                mat.renderQueue = (int)RenderQueue.Geometry;
            }
            else
            {
                mat.SetFloat("_Surface", 1f);
                mat.SetFloat("_Blend", 0f);
                mat.SetFloat("_AlphaClip", 0f);
                mat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
                mat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
                mat.SetFloat("_ZWrite", 0f);
                mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                mat.DisableKeyword("_ALPHATEST_ON");
                mat.SetOverrideTag("RenderType", "Transparent");
                mat.renderQueue = (int)RenderQueue.Transparent;
            }
        }

        static void ConfigureStandardAlpha(Material mat, bool transparent)
        {
            if (!transparent)
            {
                mat.SetFloat("_Mode", 0f);
                mat.SetOverrideTag("RenderType", "Opaque");
                mat.SetInt("_SrcBlend", (int)BlendMode.One);
                mat.SetInt("_DstBlend", (int)BlendMode.Zero);
                mat.SetInt("_ZWrite", 1);
                mat.DisableKeyword("_ALPHATEST_ON");
                mat.DisableKeyword("_ALPHABLEND_ON");
                mat.DisableKeyword("_ALPHAPREMULTIPLY_ON");
                mat.renderQueue = (int)RenderQueue.Geometry;
            }
            else
            {
                mat.SetFloat("_Mode", 3f);
                mat.SetOverrideTag("RenderType", "Transparent");
                mat.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
                mat.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
                mat.SetInt("_ZWrite", 0);
                mat.DisableKeyword("_ALPHATEST_ON");
                mat.EnableKeyword("_ALPHABLEND_ON");
                mat.DisableKeyword("_ALPHAPREMULTIPLY_ON");
                mat.renderQueue = (int)RenderQueue.Transparent;
            }
        }

        // ------------------------------------------------------------------ geometry

        class GeometryStreams
        {
            public float[] Vertices;             // triplets
            public int[] PolygonVertexIndex;     // last index of each polygon encoded as -(v+1)
            public float[] Normals;              // triplets
            public int[] NormalsIndex;
            public string NormalMapping;         // ByPolygonVertex / ByVertice / ByPolygon
            public string NormalReference;       // Direct / IndexToDirect
            public float[] Uvs;                  // pairs
            public int[] UvIndex;
            public string UvMapping;
            public string UvReference;
            public int[] MaterialIndices;        // per polygon (ByPolygon) or per polygon-vertex (ByPolygonVertex)
            public string MaterialMapping;       // AllSame / ByPolygon / ByPolygonVertex
            public float[] GeometricTranslation; // optional, 3 values
        }

        static GeometryStreams ReadGeometryStreams(FbxBinaryParser.FbxNode geoNode)
        {
            var s = new GeometryStreams();

            foreach (FbxBinaryParser.FbxNode child in geoNode.Children)
            {
                if (child.Properties.Count == 0) continue;
                switch (child.Name)
                {
                    case "Vertices":
                        s.Vertices = FbxBinaryParser.AsFloatArray(child.Properties[0]);
                        break;
                    case "PolygonVertexIndex":
                        s.PolygonVertexIndex = FbxBinaryParser.AsIntArray(child.Properties[0]);
                        break;
                    case "GeometricTranslation":
                        s.GeometricTranslation = FbxBinaryParser.AsFloatArray(child.Properties[0]);
                        break;
                    case "LayerElementNormal":
                        if (s.Normals == null)
                            ReadLayerElement(child, out s.NormalMapping, out s.NormalReference, out s.Normals, out s.NormalsIndex, "Normals", "NormalsIndex");
                        break;
                    case "LayerElementUV":
                        if (s.Uvs == null)
                            ReadLayerElement(child, out s.UvMapping, out s.UvReference, out s.Uvs, out s.UvIndex, "UV", "UVIndex");
                        break;
                    case "LayerElementMaterial":
                        if (s.MaterialIndices == null)
                        {
                            s.MaterialMapping = GetStringProp(child, "MappingInformationType");
                            s.MaterialIndices = GetIntArrayProp(child, "Materials");
                        }
                        break;
                }
            }

            return s;
        }

        static void ReadLayerElement(
            FbxBinaryParser.FbxNode node,
            out string mapping, out string reference, out float[] values, out int[] indices,
            string valueName, string indexName)
        {
            mapping = GetStringProp(node, "MappingInformationType");
            reference = GetStringProp(node, "ReferenceInformationType");
            values = GetFloatArrayProp(node, valueName);
            indices = GetIntArrayProp(node, indexName);
        }

        static string GetStringProp(FbxBinaryParser.FbxNode node, string childName)
        {
            FbxBinaryParser.FbxNode c = node.FindChild(childName);
            return c != null && c.Properties.Count > 0 ? FbBinaryParserSafeString(c) : null;
        }

        static string FbBinaryParserSafeString(FbxBinaryParser.FbxNode c)
        {
            return FbxBinaryParser.AsString(c.Properties[0]);
        }

        static float[] GetFloatArrayProp(FbxBinaryParser.FbxNode node, string childName)
        {
            FbxBinaryParser.FbxNode c = node.FindChild(childName);
            return c != null && c.Properties.Count > 0 ? FbxBinaryParser.AsFloatArray(c.Properties[0]) : null;
        }

        static int[] GetIntArrayProp(FbxBinaryParser.FbxNode node, string childName)
        {
            FbxBinaryParser.FbxNode c = node.FindChild(childName);
            return c != null && c.Properties.Count > 0 ? FbxBinaryParser.AsIntArray(c.Properties[0]) : null;
        }

        /// <summary>
        /// A decoded polygon with its global starting corner index in the expanded
        /// per-corner vertex stream.
        /// </summary>
        struct FbxPolygon
        {
            public int[] Vertices;
            public int StartCorner;
        }

        static FbxGeometryData BuildGeometryData(
            FbxBinaryParser.FbxNode geoNode, AxisMapping axis, ImportResult result, CancellationToken ct)
        {
            var data = new FbxGeometryData { Id = FbxBinaryParser.AsLong(geoNode.Properties.Count > 0 ? geoNode.Properties[0] : null, 0) };
            GeometryStreams s = ReadGeometryStreams(geoNode);

            if (s.Vertices == null || s.PolygonVertexIndex == null ||
                s.Vertices.Length < 3 || s.PolygonVertexIndex.Length < 3)
            {
                Debug.LogWarning($"[AvatarIssue23] FbxImporter: geometry {data.Id} has no usable Vertices/PolygonVertexIndex; skipped.");
                return null;
            }

            int controlPointCount = s.Vertices.Length / 3;
            int polygonVertexCount = s.PolygonVertexIndex.Length;
            if (polygonVertexCount > MaxVertexCount)
            {
                Debug.LogError($"[AvatarIssue23] FbxImporter: geometry {data.Id} polygon-vertex count {polygonVertexCount} exceeds the cap ({MaxVertexCount}); skipped.");
                return null;
            }

            // Decode polygons: the LAST index of each polygon is encoded as -(v+1).
            var polygons = new List<FbxPolygon>(64);
            var current = new List<int>(16);
            int startCorner = 0;
            for (int i = 0; i < s.PolygonVertexIndex.Length; i++)
            {
                int encoded = s.PolygonVertexIndex[i];
                int v = encoded >= 0 ? encoded : -encoded - 1;
                if (v < 0 || v >= controlPointCount)
                {
                    Debug.LogError($"[AvatarIssue23] FbxImporter: geometry {data.Id} references control point {v} outside [0,{controlPointCount}); skipped.");
                    return null;
                }
                current.Add(v);
                if (encoded < 0)
                {
                    polygons.Add(new FbxPolygon { Vertices = current.ToArray(), StartCorner = startCorner });
                    startCorner += current.Count;
                    current = new List<int>(16);
                }
                if ((i & (CancellationCheckInterval - 1)) == 0) ct.ThrowIfCancellationRequested();
            }
            if (current.Count >= 3)
            {
                polygons.Add(new FbxPolygon { Vertices = current.ToArray(), StartCorner = startCorner });
                startCorner += current.Count;
            }

            // Expanded per-corner positions.
            var positions = new Vector3[polygonVertexCount];
            var cornerControlPoints = new int[polygonVertexCount];
            bool applyGeometricTranslation = s.GeometricTranslation != null && s.GeometricTranslation.Length >= 3;
            float scale = axis.ScaleFactor;

            for (int corner = 0; corner < polygonVertexCount; corner++)
            {
                if ((corner & (CancellationCheckInterval - 1)) == 0) ct.ThrowIfCancellationRequested();
                int encoded = s.PolygonVertexIndex[corner];
                int v = encoded >= 0 ? encoded : -encoded - 1;
                cornerControlPoints[corner] = v;
                float x = s.Vertices[v * 3 + 0];
                float y = s.Vertices[v * 3 + 1];
                float z = s.Vertices[v * 3 + 2];
                if (applyGeometricTranslation)
                {
                    x += s.GeometricTranslation[0];
                    y += s.GeometricTranslation[1];
                    z += s.GeometricTranslation[2];
                }
                if (!IsFinite(x) || !IsFinite(y) || !IsFinite(z))
                {
                    Debug.LogError($"[AvatarIssue23] FbxImporter: geometry {data.Id} has a non-finite vertex at control point {v}; skipped.");
                    return null;
                }
                positions[corner] = new Vector3(x * scale, y * scale, z * scale);
            }

            // Triangulate (fan). One entry per triangle corner; material index per triangle.
            var triangleCorners = new List<int>(polygonVertexCount);
            var triangleMaterial = new List<int>(64);
            for (int pi = 0; pi < polygons.Count; pi++)
            {
                FbxPolygon poly = polygons[pi];
                if (poly.Vertices.Length < 3) continue;
                int materialIndex = ResolveMaterialIndex(poly, pi, s);
                for (int i = 1; i < poly.Vertices.Length - 1; i++)
                {
                    int c0 = poly.StartCorner;
                    int c1 = poly.StartCorner + i;
                    int c2 = poly.StartCorner + i + 1;
                    if (axis.WindingFlip)
                    {
                        int tmp = c1; c1 = c2; c2 = tmp;
                    }
                    triangleCorners.Add(c0);
                    triangleCorners.Add(c1);
                    triangleCorners.Add(c2);
                    triangleMaterial.Add(materialIndex);
                }
                if ((poly.StartCorner & (CancellationCheckInterval - 1)) == 0) ct.ThrowIfCancellationRequested();
            }

            if (triangleCorners.Count < 3 || triangleCorners.Count > MaxIndexCount)
            {
                Debug.LogError($"[AvatarIssue23] FbxImporter: geometry {data.Id} produced {triangleCorners.Count} triangle corners (cap {MaxIndexCount}); skipped.");
                return null;
            }
            if (triangleCorners.Count % 3 != 0)
            {
                Debug.LogError($"[AvatarIssue23] FbxImporter: geometry {data.Id} triangle corner count is not a multiple of 3; skipped.");
                return null;
            }

            // Per-corner normals and UVs (indexed by global corner).
            Vector3[] normals = null;
            if (s.Normals != null && s.Normals.Length >= 3)
                normals = ResolvePerCorner3(s.Normals, s.NormalsIndex, s.NormalMapping, s.NormalReference, polygons, polygonVertexCount, ct);

            Vector2[] uvs = null;
            if (s.Uvs != null && s.Uvs.Length >= 2)
                uvs = ResolvePerCorner2(s.Uvs, s.UvIndex, s.UvMapping, s.UvReference, polygons, polygonVertexCount, ct);

            var mesh = new Mesh { indexFormat = IndexFormat.UInt32 };
            result.Meshes.Add(mesh);
            mesh.vertices = positions;

            // Group triangles into submeshes by material index when the data is complete.
            var submeshes = new SortedDictionary<int, List<int>>();
            if (triangleMaterial.Count == triangleCorners.Count / 3)
            {
                for (int t = 0; t < triangleMaterial.Count; t++)
                {
                    int mi = triangleMaterial[t];
                    if (!submeshes.TryGetValue(mi, out List<int> list))
                    {
                        list = new List<int>();
                        submeshes[mi] = list;
                    }
                    list.Add(triangleCorners[t * 3 + 0]);
                    list.Add(triangleCorners[t * 3 + 1]);
                    list.Add(triangleCorners[t * 3 + 2]);
                }
            }
            else
            {
                submeshes.Clear(); // mismatched data -> single submesh
            }

            if (submeshes.Count > 1)
            {
                mesh.subMeshCount = submeshes.Count;
                int si = 0;
                foreach (KeyValuePair<int, List<int>> kv in submeshes)
                    mesh.SetTriangles(kv.Value, si++);
                data.SubmeshCount = submeshes.Count;
            }
            else
            {
                mesh.triangles = triangleCorners.ToArray();
                data.SubmeshCount = 1;
            }

            if (normals != null && normals.Length == positions.Length)
                mesh.normals = normals;
            else
                mesh.RecalculateNormals();

            if (uvs != null && uvs.Length == positions.Length)
                mesh.uv = uvs;

            mesh.RecalculateBounds();

            var bounds = mesh.bounds;
            if (bounds.extents.sqrMagnitude <= 0.0000001f)
            {
                Debug.LogWarning($"[AvatarIssue23] FbxImporter: geometry {data.Id} has degenerate bounds; skipped.");
                result.Meshes.Remove(mesh);
                SafeDestroy(mesh);
                return null;
            }

            // Issue 23: the mesh was fully built and registered, but data.Mesh was never
            // assigned, so CreateModelObject saw geometry.Mesh == null for every model and
            // the import failed with "FBX contains no Mesh models with importable geometry."
            // The association Geometry -> Model (OO connection) was already correct; only
            // this hand-off was missing.
            data.Mesh = mesh;
            data.ControlPointCount = controlPointCount;
            data.CornerControlPoints = cornerControlPoints;

            Debug.Log($"[AvatarIssue23] FbxImporter: geometry {data.Id}: {controlPointCount} control points, {polygons.Count} polygons, {triangleCorners.Count / 3} triangles, submeshes={mesh.subMeshCount}, bounds={bounds.size.ToString("0.###")}");
            return data;
        }

        static int ResolveMaterialIndex(FbxPolygon poly, int polygonIndex, GeometryStreams s)
        {
            if (s.MaterialIndices == null || s.MaterialIndices.Length == 0) return 0;
            if (string.Equals(s.MaterialMapping, "AllSame", StringComparison.OrdinalIgnoreCase))
                return Mathf.Max(0, s.MaterialIndices[0]);
            if (string.Equals(s.MaterialMapping, "ByPolygon", StringComparison.OrdinalIgnoreCase))
                return polygonIndex < s.MaterialIndices.Length ? Mathf.Max(0, s.MaterialIndices[polygonIndex]) : 0;
            if (string.Equals(s.MaterialMapping, "ByPolygonVertex", StringComparison.OrdinalIgnoreCase))
            {
                int corner = poly.StartCorner;
                return corner < s.MaterialIndices.Length ? Mathf.Max(0, s.MaterialIndices[corner]) : 0;
            }
            return 0;
        }

        static Vector3[] ResolvePerCorner3(
            float[] values, int[] indices, string mapping, string reference,
            List<FbxPolygon> polygons, int cornerCount, CancellationToken ct)
        {
            var result = new Vector3[cornerCount];
            int directCount = values.Length / 3;
            bool indexToDirect = string.Equals(reference, "IndexToDirect", StringComparison.OrdinalIgnoreCase);

            foreach (FbxPolygon poly in polygons)
            {
                if (poly.Vertices.Length < 3) continue;
                for (int i = 0; i < poly.Vertices.Length; i++)
                {
                    int corner = poly.StartCorner + i;
                    if (corner >= cornerCount) break;
                    int source;
                    if (string.Equals(mapping, "ByPolygonVertex", StringComparison.OrdinalIgnoreCase))
                        source = corner;
                    else if (string.Equals(mapping, "ByVertice", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(mapping, "ByVertex", StringComparison.OrdinalIgnoreCase))
                        source = poly.Vertices[i];
                    else if (string.Equals(mapping, "ByPolygon", StringComparison.OrdinalIgnoreCase))
                        source = poly.StartCorner; // one value per polygon: use the polygon's first corner source
                    else
                        source = corner;

                    int index = indexToDirect
                        ? (indices != null && indices.Length > source ? indices[source] : 0)
                        : source;
                    index = Mathf.Clamp(index, 0, directCount - 1);
                    result[corner] = new Vector3(values[index * 3], values[index * 3 + 1], values[index * 3 + 2]);
                }
                if ((poly.StartCorner & (CancellationCheckInterval - 1)) == 0) ct.ThrowIfCancellationRequested();
            }
            return result;
        }

        static Vector2[] ResolvePerCorner2(
            float[] values, int[] indices, string mapping, string reference,
            List<FbxPolygon> polygons, int cornerCount, CancellationToken ct)
        {
            var result = new Vector2[cornerCount];
            int directCount = values.Length / 2;
            bool indexToDirect = string.Equals(reference, "IndexToDirect", StringComparison.OrdinalIgnoreCase);

            foreach (FbxPolygon poly in polygons)
            {
                if (poly.Vertices.Length < 3) continue;
                for (int i = 0; i < poly.Vertices.Length; i++)
                {
                    int corner = poly.StartCorner + i;
                    if (corner >= cornerCount) break;
                    int source;
                    if (string.Equals(mapping, "ByPolygonVertex", StringComparison.OrdinalIgnoreCase))
                        source = corner;
                    else if (string.Equals(mapping, "ByVertice", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(mapping, "ByVertex", StringComparison.OrdinalIgnoreCase))
                        source = poly.Vertices[i];
                    else if (string.Equals(mapping, "ByPolygon", StringComparison.OrdinalIgnoreCase))
                        source = poly.StartCorner;
                    else
                        source = corner;

                    int index = indexToDirect
                        ? (indices != null && indices.Length > source ? indices[source] : 0)
                        : source;
                    index = Mathf.Clamp(index, 0, directCount - 1);
                    result[corner] = new Vector2(values[index * 2], values[index * 2 + 1]);
                }
                if ((poly.StartCorner & (CancellationCheckInterval - 1)) == 0) ct.ThrowIfCancellationRequested();
            }
            return result;
        }

        static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);

        static bool TryReadNumericTail(FbxBinaryParser.FbxNode property, out double[] values)
        {
            var numericValues = new List<double>();
            bool started = false;
            for (int i = 1; i < property.Properties.Count; i++)
            {
                FbxBinaryParser.FbxValue value = property.Properties[i];
                bool numeric = value != null && (value.Type == 'Y' || value.Type == 'C' ||
                    value.Type == 'I' || value.Type == 'F' || value.Type == 'D' || value.Type == 'L');
                if (numeric)
                {
                    started = true;
                    numericValues.Add(FbxBinaryParser.AsDouble(value, 0));
                }
                else if (started)
                {
                    break;
                }
            }

            values = numericValues.ToArray();
            return values.Length > 0;
        }

        // ------------------------------------------------------------------ skinning

        static Dictionary<long, FbxSkinData> CollectSkins(
            List<FbxConnection> connections,
            Dictionary<long, FbxBinaryParser.FbxNode> byId,
            Dictionary<long, FbxGeometryData> geometriesById,
            CancellationToken ct)
        {
            var skinsByGeometryId = new Dictionary<long, FbxSkinData>();

            // Skin deformer -> geometry (OO). Multiple skins per geometry are rare but
            // legal; their clusters are merged into one skin.
            foreach (FbxConnection c in connections)
            {
                if (c.Kind != "OO") continue;
                if (!byId.TryGetValue(c.Child, out FbxBinaryParser.FbxNode skinNode)) continue;
                if (!string.Equals(skinNode.Name, "Deformer", StringComparison.Ordinal)) continue;
                if (!string.Equals(GetAttrType(skinNode), "Skin", StringComparison.Ordinal)) continue;
                if (!geometriesById.ContainsKey(c.Parent)) continue;

                long skinId = c.Child;
                if (!skinsByGeometryId.TryGetValue(c.Parent, out FbxSkinData skin))
                {
                    skin = new FbxSkinData { GeometryId = c.Parent };
                    skinsByGeometryId.Add(c.Parent, skin);
                }

                // Clusters attached to this skin (OO Cluster -> Skin), each bound to one
                // bone Model (the bone -> cluster edge is child=boneModel, parent=cluster).
                foreach (FbxConnection clusterConn in connections)
                {
                    if (clusterConn.Kind != "OO" || clusterConn.Parent != skinId) continue;
                    if (!byId.TryGetValue(clusterConn.Child, out FbxBinaryParser.FbxNode clusterNode)) continue;
                    if (!string.Equals(clusterNode.Name, "Deformer", StringComparison.Ordinal)) continue;
                    if (!string.Equals(GetAttrType(clusterNode), "Cluster", StringComparison.Ordinal)) continue;
                    ct.ThrowIfCancellationRequested();

                    long boneModelId = 0;
                    // FBX stores the bone -> cluster edge as child=boneModel, parent=cluster
                    // (verified on Avatar_1.fbx: C [S "OO", L boneModelId, L clusterId]).
                    // The bone Model is therefore the *child* of the edge whose parent is
                    // the cluster node.
                    foreach (FbxConnection boneConn in connections)
                    {
                        if (boneConn.Kind != "OO" || boneConn.Parent != clusterConn.Child) continue;
                        if (!byId.TryGetValue(boneConn.Child, out FbxBinaryParser.FbxNode boneNode)) continue;
                        if (!string.Equals(boneNode.Name, "Model", StringComparison.Ordinal)) continue;
                        boneModelId = boneConn.Child;
                        break;
                    }
                    if (boneModelId == 0) continue;

                    int[] indexes = GetIntArrayProp(clusterNode, "Indexes");
                    float[] weights = GetFloatArrayProp(clusterNode, "Weights");
                    if (indexes == null || weights == null || indexes.Length == 0 || weights.Length == 0) continue;

                    skin.Clusters.Add(new FbxSkinCluster
                    {
                        BoneModelId = boneModelId,
                        Indexes = indexes,
                        Weights = weights
                    });
                }
            }

            int clusterTotal = 0;
            foreach (FbxSkinData s in skinsByGeometryId.Values) clusterTotal += s.Clusters.Count;
            if (skinsByGeometryId.Count > 0)
                Debug.Log($"[AvatarIssue23] FbxImporter: skin data | skinnedGeometries={skinsByGeometryId.Count} clusters={clusterTotal}");

            return skinsByGeometryId;
        }

        struct BoneInfluence
        {
            public int BoneIndex;
            public float Weight;
        }

        // ------------------------------------------------------------------ model hierarchy

        static int BuildModelHierarchy(
            FbxBinaryParser.FbxNode objects,
            List<FbxConnection> connections,
            Dictionary<long, FbxGeometryData> geometriesById,
            Dictionary<long, FbxMaterialData> materialsById,
            Dictionary<long, FbxSkinData> skinsByGeometryId,
            AxisMapping axis,
            GameObject root,
            ImportResult result,
            CancellationToken ct)
        {
            var modelNodes = new Dictionary<long, FbxBinaryParser.FbxNode>();
            foreach (FbxBinaryParser.FbxNode obj in objects.Children)
            {
                if (!string.Equals(obj.Name, "Model", StringComparison.Ordinal)) continue;
                if (obj.Properties.Count == 0) continue;
                long id = FbxBinaryParser.AsLong(obj.Properties[0], 0);
                if (id == 0 || modelNodes.ContainsKey(id)) continue;
                modelNodes.Add(id, obj);
            }

            // First pass: create one GameObject per Model. Mesh models without importable
            // geometry are skipped (they cannot render); skeleton joints, armatures and
            // other Null models are kept so the bone hierarchy survives.
            var modelObjects = new Dictionary<long, GameObject>();
            foreach (KeyValuePair<long, FbxBinaryParser.FbxNode> kv in modelNodes)
            {
                ct.ThrowIfCancellationRequested();
                string attrType = GetAttrType(kv.Value);
                if (string.Equals(attrType, "Camera", StringComparison.Ordinal) ||
                    string.Equals(attrType, "Light", StringComparison.Ordinal))
                    continue;
                if (string.Equals(attrType, "Mesh", StringComparison.Ordinal) &&
                    !TryGetGeometryForModel(kv.Key, geometriesById, connections, out _))
                    continue;

                var go = new GameObject(GetModelName(kv.Value, kv.Key));
                go.transform.SetParent(root.transform, false);
                ApplyModelTransform(kv.Value, go.transform, axis);
                modelObjects.Add(kv.Key, go);
            }

            // Second pass: restore the FBX Model -> Model hierarchy (bones under the
            // armature, and the armature under the imported root).
            foreach (FbxConnection c in connections)
            {
                if (c.Kind != "OO") continue;
                if (!modelObjects.TryGetValue(c.Child, out GameObject child)) continue;
                if (!modelObjects.TryGetValue(c.Parent, out GameObject parent)) continue;
                child.transform.SetParent(parent.transform, false);
            }

            // Third pass: attach the geometry to the mesh models. Skinned meshes become
            // SkinnedMeshRenderer with real bones/weights/bind poses; everything else
            // keeps the static MeshRenderer path.
            var skinnedBoneIds = new HashSet<long>();
            int modelCount = 0;
            foreach (KeyValuePair<long, FbxBinaryParser.FbxNode> kv in modelNodes)
            {
                if (!string.Equals(GetAttrType(kv.Value), "Mesh", StringComparison.Ordinal)) continue;
                if (!modelObjects.TryGetValue(kv.Key, out GameObject go)) continue;
                if (!TryGetGeometryForModel(kv.Key, geometriesById, connections, out FbxGeometryData geometry)) continue;

                AttachMeshComponents(
                    go, kv.Key, geometry, connections, materialsById,
                    skinsByGeometryId, modelObjects, skinnedBoneIds, result);
                modelCount++;
            }

            result.BoneCount = skinnedBoneIds.Count;
            return modelCount;
        }

        static string GetModelName(FbxBinaryParser.FbxNode modelNode, long modelId)
        {
            string modelName = modelNode.Properties.Count >= 2 ? FbxBinaryParser.AsString(modelNode.Properties[1]) : null;
            if (string.IsNullOrEmpty(modelName)) modelName = "FBX_Model_" + modelId;

            // FBX names carry an internal suffix ("Hips\0\1Model"); strip it so the
            // Unity hierarchy stays readable.
            int nul = modelName.IndexOf('\0');
            if (nul >= 0) modelName = modelName.Substring(0, nul);

            if (modelName.Contains("::"))
                modelName = modelName.Substring(modelName.IndexOf("::", StringComparison.Ordinal) + 2);
            return modelName;
        }

        static bool TryGetGeometryForModel(
            long modelId,
            Dictionary<long, FbxGeometryData> geometriesById,
            List<FbxConnection> connections,
            out FbxGeometryData geometry)
        {
            geometry = null;
            foreach (FbxConnection c in connections)
            {
                if (c.Kind != "OO" || c.Parent != modelId) continue;
                if (geometriesById.TryGetValue(c.Child, out FbxGeometryData g)) { geometry = g; return true; }
            }
            return false;
        }

        static void AttachMeshComponents(
            GameObject go,
            long modelId,
            FbxGeometryData geometry,
            List<FbxConnection> connections,
            Dictionary<long, FbxMaterialData> materialsById,
            Dictionary<long, FbxSkinData> skinsByGeometryId,
            Dictionary<long, GameObject> modelObjects,
            HashSet<long> skinnedBoneIds,
            ImportResult result)
        {
            Material[] assigned = ResolveModelMaterials(modelId, geometry, connections, materialsById, result);

            bool skinned = false;
            if (skinsByGeometryId.TryGetValue(geometry.Id, out FbxSkinData skin) && skin.Clusters.Count > 0)
            {
                skinned = TryCreateSkinnedRenderer(go, geometry, skin, assigned, modelObjects, skinnedBoneIds, result);
                if (!skinned && skin.Clusters.Count > 0)
                    Debug.LogWarning($"[AvatarIssue23] FbxImporter: model '{go.name}' has skin clusters but no resolvable bones; rendering the static bind pose.");
            }

            if (skinned) return;

            var meshFilter = go.AddComponent<MeshFilter>();
            meshFilter.sharedMesh = geometry.Mesh;
            var meshRenderer = go.AddComponent<MeshRenderer>();
            meshRenderer.sharedMaterials = assigned;
        }

        static Material[] ResolveModelMaterials(
            long modelId,
            FbxGeometryData geometry,
            List<FbxConnection> connections,
            Dictionary<long, FbxMaterialData> materialsById,
            ImportResult result)
        {
            // Materials connected to this model (OO Material -> Model), in connection order.
            var modelMaterials = new List<FbxMaterialData>();
            foreach (FbxConnection c in connections)
            {
                if (c.Kind != "OO" || c.Parent != modelId) continue;
                if (materialsById.TryGetValue(c.Child, out FbxMaterialData m)) modelMaterials.Add(m);
            }
            if (modelMaterials.Count == 0)
            {
                foreach (FbxConnection c in connections)
                {
                    if (c.Kind != "OO" || c.Parent != geometry.Id) continue;
                    if (materialsById.TryGetValue(c.Child, out FbxMaterialData m)) modelMaterials.Add(m);
                }
            }
            if (modelMaterials.Count == 0)
            {
                FbxMaterialData texturedMaterial = materialsById.Values
                    .OrderBy(m => m.Id)
                    .FirstOrDefault(m => m.Material != null &&
                        ((m.Material.HasProperty("_BaseMap") && m.Material.GetTexture("_BaseMap") != null) ||
                         (m.Material.HasProperty("_MainTex") && m.Material.GetTexture("_MainTex") != null)));
                if (texturedMaterial != null)
                {
                    Debug.LogWarning($"[AvatarIssue23] FbxImporter: model {modelId} has no material connection; using textured material '{texturedMaterial.Name}'.");
                    modelMaterials.Add(texturedMaterial);
                }
            }

            int submeshCount = Mathf.Max(1, geometry.Mesh.subMeshCount);
            var assigned = new Material[submeshCount];
            for (int i = 0; i < submeshCount; i++)
            {
                if (modelMaterials.Count > 0)
                    assigned[i] = modelMaterials[Mathf.Min(i, modelMaterials.Count - 1)].Material;
                else
                    assigned[i] = BuildFallbackMaterial(result);
            }
            return assigned;
        }

        static bool TryCreateSkinnedRenderer(
            GameObject go,
            FbxGeometryData geometry,
            FbxSkinData skin,
            Material[] assigned,
            Dictionary<long, GameObject> modelObjects,
            HashSet<long> skinnedBoneIds,
            ImportResult result)
        {
            var bones = new List<Transform>();
            var boneIndexByModelId = new Dictionary<long, int>();
            var clusters = new List<FbxSkinCluster>();

            foreach (FbxSkinCluster cluster in skin.Clusters)
            {
                if (cluster.BoneModelId == 0) continue;
                if (!modelObjects.TryGetValue(cluster.BoneModelId, out GameObject boneGo) || boneGo == null) continue;
                if (!boneIndexByModelId.TryGetValue(cluster.BoneModelId, out int boneIndex))
                {
                    boneIndex = bones.Count;
                    boneIndexByModelId.Add(cluster.BoneModelId, boneIndex);
                    bones.Add(boneGo.transform);
                }
                clusters.Add(cluster);
                skinnedBoneIds.Add(cluster.BoneModelId);
            }

            int controlPointCount = geometry.ControlPointCount;
            int[] cornerControlPoints = geometry.CornerControlPoints;
            if (bones.Count == 0 || clusters.Count == 0 || controlPointCount <= 0 ||
                cornerControlPoints == null || cornerControlPoints.Length == 0)
                return false;

            // Cluster weights are per FBX control point; expand them onto the per-corner
            // vertex stream (corners that share a control point get identical weights).
            var weightsByControlPoint = new List<BoneInfluence>[controlPointCount];
            int influenceCount = 0;
            foreach (FbxSkinCluster cluster in clusters)
            {
                int boneIndex = boneIndexByModelId[cluster.BoneModelId];
                int count = Mathf.Min(cluster.Indexes.Length, cluster.Weights.Length);
                for (int i = 0; i < count; i++)
                {
                    int cp = cluster.Indexes[i];
                    float w = cluster.Weights[i];
                    if (cp < 0 || cp >= controlPointCount || !(w > 0f) || !IsFinite(w)) continue;

                    List<BoneInfluence> list = weightsByControlPoint[cp];
                    if (list == null)
                    {
                        list = new List<BoneInfluence>(4);
                        weightsByControlPoint[cp] = list;
                    }

                    bool merged = false;
                    for (int k = 0; k < list.Count; k++)
                    {
                        if (list[k].BoneIndex != boneIndex) continue;
                        BoneInfluence mergedInfluence = list[k];
                        mergedInfluence.Weight += w;
                        list[k] = mergedInfluence;
                        merged = true;
                        break;
                    }
                    if (!merged)
                        list.Add(new BoneInfluence { BoneIndex = boneIndex, Weight = w });
                    influenceCount++;
                }
            }

            if (influenceCount == 0) return false;

            int vertexCount = cornerControlPoints.Length;
            var boneWeights = new BoneWeight[vertexCount];
            for (int v = 0; v < vertexCount; v++)
            {
                int cp = cornerControlPoints[v];
                List<BoneInfluence> list = cp >= 0 && cp < controlPointCount ? weightsByControlPoint[cp] : null;
                boneWeights[v] = BuildBoneWeight(list);
            }

            // At rest the bind pose must reproduce the static mesh exactly:
            //   bone.worldToLocalMatrix * renderer.localToWorldMatrix.
            // Bindposes are invariant under the uniform normalization applied later.
            Matrix4x4 rendererToWorld = go.transform.localToWorldMatrix;
            var bindposes = new Matrix4x4[bones.Count];
            for (int i = 0; i < bones.Count; i++)
                bindposes[i] = bones[i].worldToLocalMatrix * rendererToWorld;

            geometry.Mesh.boneWeights = boneWeights;
            geometry.Mesh.bindposes = bindposes;

            var renderer = go.AddComponent<SkinnedMeshRenderer>();
            renderer.sharedMesh = geometry.Mesh;
            renderer.bones = bones.ToArray();
            renderer.rootBone = FindCommonAncestor(bones);
            renderer.updateWhenOffscreen = true;
            renderer.sharedMaterials = assigned;

            result.Skinned = true;
            Debug.Log($"[AvatarIssue23] FbxImporter: skinned model '{go.name}' | bones={bones.Count}, vertexCount={vertexCount}, weightEntries={influenceCount}, rootBone={(renderer.rootBone != null ? renderer.rootBone.name : "<none>")}");
            return true;
        }

        static BoneWeight BuildBoneWeight(List<BoneInfluence> influences)
        {
            if (influences == null || influences.Count == 0)
                return new BoneWeight { boneIndex0 = 0, weight0 = 1f };

            BoneInfluence i0 = default, i1 = default, i2 = default, i3 = default;
            float w0 = 0f, w1 = 0f, w2 = 0f, w3 = 0f;

            foreach (BoneInfluence influence in influences)
            {
                float w = influence.Weight;
                if (!(w > 0f)) continue;
                if (w > w0) { i3 = i2; w3 = w2; i2 = i1; w2 = w1; i1 = i0; w1 = w0; i0 = influence; w0 = w; }
                else if (w > w1) { i3 = i2; w3 = w2; i2 = i1; w2 = w1; i1 = influence; w1 = w; }
                else if (w > w2) { i3 = i2; w3 = w2; i2 = influence; w2 = w; }
                else if (w > w3) { i3 = influence; w3 = w; }
            }

            float total = w0 + w1 + w2 + w3;
            if (!(total > 0.0000001f))
                return new BoneWeight { boneIndex0 = 0, weight0 = 1f };

            return new BoneWeight
            {
                boneIndex0 = i0.BoneIndex, weight0 = w0 / total,
                boneIndex1 = i1.BoneIndex, weight1 = w1 / total,
                boneIndex2 = i2.BoneIndex, weight2 = w2 / total,
                boneIndex3 = i3.BoneIndex, weight3 = w3 / total
            };
        }

        static Transform FindCommonAncestor(List<Transform> bones)
        {
            if (bones == null || bones.Count == 0) return null;
            Transform common = bones[0];
            for (int i = 1; i < bones.Count && common != null; i++)
                common = FindCommonAncestor(common, bones[i]);
            return common;
        }

        static Transform FindCommonAncestor(Transform a, Transform b)
        {
            var chain = new HashSet<Transform>();
            for (Transform t = a; t != null; t = t.parent) chain.Add(t);
            for (Transform t = b; t != null; t = t.parent)
                if (chain.Contains(t)) return t;
            return null;
        }

        static Material BuildFallbackMaterial(ImportResult result)
        {
            Shader shader = ResolveLitShader();
            if (shader == null) return null;
            var mat = new Material(shader) { name = "FBX_Fallback" };
            result.Materials.Add(mat);
            return mat;
        }

        static void ApplyModelTransform(FbxBinaryParser.FbxNode modelNode, Transform transform, AxisMapping axis)
        {
            Vector3 translation = Vector3.zero;
            Vector3 rotationDegrees = Vector3.zero;
            Vector3 scaling = Vector3.one;
            Vector3 preRotationDegrees = Vector3.zero;
            Vector3 postRotationDegrees = Vector3.zero;
            Vector3 rotationOffsetDegrees = Vector3.zero;
            Vector3 rotationPivot = Vector3.zero;
            int rotationOrder = 0; // eEulerXYZ (FBX default)
            bool rotationActive = true;

            FbxBinaryParser.FbxNode props = modelNode.FindChild("Properties70");
            if (props != null)
            {
                foreach (FbxBinaryParser.FbxNode p in props.Children)
                {
                    if (!string.Equals(p.Name, "P", StringComparison.Ordinal)) continue;
                    if (p.Properties.Count == 0) continue;
                    string name = FbxBinaryParser.AsString(p.Properties[0]);
                    if (string.IsNullOrEmpty(name)) continue;
                    if (!TryReadNumericTail(p, out double[] values) || values.Length == 0) continue;

                    switch (name)
                    {
                        case "Lcl Translation":
                            translation = ReadFbxVector(values, Vector3.zero) * axis.ScaleFactor;
                            break;
                        case "Lcl Rotation":
                            rotationDegrees = ReadFbxVector(values, Vector3.zero);
                            break;
                        case "Lcl Scaling":
                            // Some exporters collapse a uniform scale into a single value
                            // (e.g. "Lcl Scaling" = 10). Reading Y/Z as 0 flattened the
                            // model to a plane and made normalization fail (product 1423).
                            scaling = values.Length >= 3
                                ? ReadFbxVector(values, Vector3.one)
                                : Vector3.one * (float)values[0];
                            break;
                        case "PreRotation":
                            preRotationDegrees = ReadFbxVector(values, Vector3.zero);
                            break;
                        case "PostRotation":
                            postRotationDegrees = ReadFbxVector(values, Vector3.zero);
                            break;
                        case "RotationOffset":
                            rotationOffsetDegrees = ReadFbxVector(values, Vector3.zero);
                            break;
                        case "RotationPivot":
                            rotationPivot = ReadFbxVector(values, Vector3.zero) * axis.ScaleFactor;
                            break;
                        case "RotationOrder":
                            rotationOrder = (int)values[0];
                            break;
                        case "RotationActive":
                            rotationActive = values[0] != 0;
                            break;
                    }
                }
            }

            // FBX local transform (FbxNode::GetLocalTransform):
            //   T * Roff * Rp * Rpre * R * Rpost^-1 * Rp^-1 * S
            // PreRotation is the DCC axis convention (real products carry e.g.
            // PreRotation=-90X with Lcl Rotation=+90X); ignoring it left characters
            // rotated/lying down. Pivot and offsets are applied around the pivot.
            Quaternion qRotation = rotationActive ? FromFbxEuler(rotationDegrees, rotationOrder) : Quaternion.identity;
            Quaternion qPre = rotationActive ? FromFbxEuler(preRotationDegrees, 0) : Quaternion.identity;
            Quaternion qPost = rotationActive ? FromFbxEuler(postRotationDegrees, 0) : Quaternion.identity;
            Quaternion qOffset = rotationActive ? FromFbxEuler(rotationOffsetDegrees, 0) : Quaternion.identity;

            Matrix4x4 local = Matrix4x4.Translate(translation);
            local *= Matrix4x4.Translate(rotationPivot);
            local *= Matrix4x4.Rotate(qOffset);
            local *= Matrix4x4.Rotate(qPre);
            local *= Matrix4x4.Rotate(qRotation);
            local *= Matrix4x4.Rotate(Quaternion.Inverse(qPost));
            local *= Matrix4x4.Translate(-rotationPivot);
            local *= Matrix4x4.Scale(scaling);

            transform.localPosition = local.GetColumn(3);
            transform.localRotation = local.rotation;
            transform.localScale = scaling;
        }

        static Vector3 ReadFbxVector(double[] values, Vector3 fallback)
        {
            return new Vector3(
                values.Length > 0 ? (float)values[0] : fallback.x,
                values.Length > 1 ? (float)values[1] : fallback.y,
                values.Length > 2 ? (float)values[2] : fallback.z);
        }

        /// <summary>
        /// FBX Euler order (eRotationOrder): XYZ=0, XZY=1, YZX=2, YXZ=3, ZXY=4,
        /// ZYX=5, SphericXYZ=6.
        /// FBX Euler orders are extrinsic ("rotate about X first, then Y, then Z"
        /// for XYZ), so the rotation matrix is the product of the axis matrices
        /// in reverse order (e.g. XYZ -> Rz * Ry * Rx), and the quaternion is
        /// the product of the axis quaternions in reverse order as well.
        /// Composing them in the declared order instead mis-rotated models
        /// whose Lcl Rotation carries more than one non-zero component
        /// (e.g. 1427: PreRotation=-90X with Lcl Rotation=+90X,-110Z came
        /// out rolled 250 deg instead of upright).
        /// </summary>
        static Quaternion FromFbxEuler(Vector3 degrees, int order)
        {
            Quaternion x = Quaternion.AngleAxis(degrees.x, Vector3.right);
            Quaternion y = Quaternion.AngleAxis(degrees.y, Vector3.up);
            Quaternion z = Quaternion.AngleAxis(degrees.z, Vector3.forward);

            switch (order)
            {
                case 1: return y * z * x; // XZY
                case 2: return x * z * y; // YZX
                case 3: return z * x * y; // YXZ
                case 4: return y * x * z; // ZXY
                case 5: return x * y * z; // ZYX
                default: return z * y * x; // XYZ / SphericXYZ
            }
        }

        static bool NormalizeImportedRoot(GameObject root, ImportResult result, string productId)
        {
            const float targetHeight = 1.8f;
            const float minimumHeight = 0.0001f;

            if (!TryGetRendererBounds(root, out Bounds bounds) ||
                !IsFinite(bounds.size.y) || bounds.size.y <= minimumHeight)
                return false;

            float scale = targetHeight / bounds.size.y;
            foreach (Transform child in root.transform)
                child.localScale *= scale;

            if (!TryGetRendererBounds(root, out bounds))
                return false;

            Vector3 centerInRoot = root.transform.InverseTransformPoint(bounds.center);
            foreach (Transform child in root.transform)
                child.localPosition -= centerInRoot;

            if (!TryGetRendererBounds(root, out bounds) ||
                !IsFinite(bounds.size.y) || bounds.size.y <= minimumHeight)
                return false;

            Debug.Log($"[AvatarIssue23] FbxImporter: normalized productId={productId}, height={bounds.size.y:F3}, center={root.transform.InverseTransformPoint(bounds.center)}");
            return true;
        }

        static bool TryGetRendererBounds(GameObject root, out Bounds bounds)
        {
            bool found = false;
            bounds = default;
            foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                // Issue 23: normalization must use the bounds of the visuals that are
                // actually rendered. Inactive/disabled renderers (e.g. an authored
                // spare/low-poly variant left disabled in a source file) must not
                // influence the canonical height or the centering offset.
                if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy)
                    continue;

                // A SkinnedMeshRenderer has no evaluated pose bounds yet when it is
                // created in EditMode/import, so renderer.bounds can be empty. The mesh
                // bounds mapped by the renderer transform are exact at the bind pose.
                Bounds rendererBounds;
                var skinned = renderer as SkinnedMeshRenderer;
                if (skinned != null && skinned.sharedMesh != null)
                {
                    Bounds local = skinned.sharedMesh.bounds;
                    Vector3 scale = skinned.transform.lossyScale;
                    rendererBounds = new Bounds(
                        skinned.transform.TransformPoint(local.center),
                        new Vector3(
                            Mathf.Abs(scale.x) * local.size.x,
                            Mathf.Abs(scale.y) * local.size.y,
                            Mathf.Abs(scale.z) * local.size.z));
                }
                else
                {
                    rendererBounds = renderer.bounds;
                }

                if (!found)
                {
                    bounds = rendererBounds;
                    found = true;
                }
                else
                {
                    bounds.Encapsulate(rendererBounds);
                }
            }
            return found;
        }
    }
}
