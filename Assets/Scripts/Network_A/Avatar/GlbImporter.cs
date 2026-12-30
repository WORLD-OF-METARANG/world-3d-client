using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;

namespace Network_A.Avatar
{
    /// <summary>
    /// Minimal GLB/GLTF importer for runtime model loading.
    ///
    /// SCOPE:
    ///   - Only GLB binary v2 (asset.version must be exactly "2.0").
    ///   - Textures: image/jpeg + image/png from bufferView or data: URI; slots
    ///     baseColor, metallicRoughness (channel-swizzled to Unity's layout),
    ///     normal (linear + scale), occlusion (strength), emissive. Sampler wrap
    ///     and filter modes are honored. External file URIs and KTX/WebP codecs
    ///     are rejected/reported. KHR_texture_transform and other material
    ///     extensions are ignored with a warning.
    ///   - Skin / Bone / Animation / Morph Targets / Sparse accessors / Extensions
    ///     are NOT supported; they are rejected with a clear error.
    ///   - Only TRIANGLES (mode 4) primitives are supported.
    ///   - Accessors must have a bufferView; constant-zero accessors are rejected.
    ///   - RecalculateNormals is called when NORMAL is absent.
    ///
    /// Index fields (mesh, skin, indices, material, attribute indices, scene,
    /// node.children, scene.nodes):
    ///   - In glTF, if a property is present it must be a non-negative index.
    ///   - This importer uses -1 ONLY internally for "property absent".
    ///   - Explicit negative values in JSON are rejected by the Binder.
    ///   - All cross-references are validated by ValidateReferences before any
    ///     Unity object is created.
    ///
    /// Transform handling:
    ///   - TRS is converted directly to Unity localPosition/localRotation/localScale.
    ///   - Matrix is converted via C * M * C and decomposed with a RELATIVE tolerance.
    ///     If decomposition is not exact (shear, non-affine), the node is rejected.
    ///   - Zero or near-zero quaternion is rejected (not replaced with identity).
    ///   - Affine bottom-row check uses a float tolerance (1e-6).
    ///
    /// Material handling:
    ///   - ConfigureUrpMaterial / ConfigureStandardMaterial split setup per shader.
    ///
    /// Performance:
    ///   - Large loops check CancellationToken periodically (every 4096 items).
    ///   - Unknown chunks are skipped without allocating.
    ///   - MaxGlbLength and MaxVertexCount / MaxIndexCount guard memory.
    ///
    /// Finite-check helpers are named explicitly (IsFiniteVec2/Vec3/Vec4/Quat/Float)
    /// to avoid CS0121 overload ambiguity between Vector2/Vector3/Vector4.
    /// </summary>
    public static class GlbImporter
    {
        const uint GLB_MAGIC = 0x46546C67;
        const uint CHUNK_JSON = 0x4E4F534A;
        const uint CHUNK_BIN = 0x004E4942;

        const int MaxJsonLength = 16 * 1024 * 1024;
        const int MaxJsonDepth = 128;
        const int CancellationCheckInterval = 4096;
        const int MaxGlbLength = 256 * 1024 * 1024;

        // Per-accessor caps to bound array allocation on mobile devices.
        const int MaxVertexCount = 2_000_000;
        const int MaxIndexCount = 6_000_000;

        public class ImportResult
        {
            public bool Success;
            public string Error;
            public GameObject RootObject;
            public List<Mesh> Meshes = new List<Mesh>();
            public List<Material> Materials = new List<Material>();
            public List<Texture2D> Textures = new List<Texture2D>();

            /// <summary>Per-import image byte cache keyed by image index (runtime only).</summary>
            internal Dictionary<int, byte[]> ImageBytesCache;

            /// <summary>Per-import decoded texture cache keyed by imageIndex*2 + (linear?1:0) (runtime only).</summary>
            internal Dictionary<int, Texture2D> TextureInstanceCache;
        }

        static SynchronizationContext s_mainThreadContext;
        static readonly Matrix4x4 s_coordinateConversion = Matrix4x4.Scale(new Vector3(1f, 1f, -1f));

        // -------------------------------------------------------------------------
        // Public entry points
        // -------------------------------------------------------------------------

        public static async Task<ImportResult> ImportFromBytesAsync(byte[] data, string productId, CancellationToken ct = default)
        {
            var result = new ImportResult();
            if (data == null || data.Length < 12)
            {
                result.Error = "Data too small for GLB header";
                return result;
            }
            if (data.Length > MaxGlbLength)
            {
                result.Error = $"GLB size ({data.Length} bytes) exceeds the maximum allowed ({MaxGlbLength} bytes).";
                return result;
            }

            SynchronizationContext mainThread = ResolveMainThreadContext();
            if (mainThread == null)
            {
                result.Error = "GlbImporter: no Unity main-thread context available.";
                return result;
            }

            if (ReferenceEquals(SynchronizationContext.Current, mainThread))
            {
                try { return ImportFromBytesInternal(data, productId, ct); }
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
                try { completion.TrySetResult(ImportFromBytesInternal(data, productId, ct)); }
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

        public static async Task<ImportResult> ImportFromPathAsync(string path, string productId, CancellationToken ct = default)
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
                if (info.Length > MaxGlbLength)
                {
                    result.Error = $"GLB file size ({info.Length} bytes) exceeds the maximum allowed ({MaxGlbLength} bytes).";
                    return result;
                }
            }
            catch (Exception ex)
            {
                result.Error = $"Failed to inspect file: {ex.Message}";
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
                result.Error = $"Failed to read file: {ex.Message}";
                return result;
            }

            if (data.Length > MaxGlbLength)
            {
                result.Error = $"GLB file size ({data.Length} bytes) exceeds the maximum allowed ({MaxGlbLength} bytes).";
                return result;
            }

            return await ImportFromBytesAsync(data, productId, ct);
        }

        static SynchronizationContext ResolveMainThreadContext()
        {
            SynchronizationContext current = SynchronizationContext.Current;
            if (IsUnitySynchronizationContext(current))
            {
                s_mainThreadContext = current;
                return current;
            }
            return s_mainThreadContext;
        }

        static bool IsUnitySynchronizationContext(SynchronizationContext context)
            => context != null &&
               (context.GetType().Name == "UnitySynchronizationContext" ||
                // EditMode tests run on the editor's synchronization context.
                context.GetType().Name == "UnityEditorSynchronizationContext");

        // -------------------------------------------------------------------------
        // GLB parsing
        // -------------------------------------------------------------------------

        static ImportResult ImportFromBytesInternal(byte[] data, string productId, CancellationToken ct)
        {
            var result = new ImportResult();
            bool sceneCreated = false;
            try
            {
                if (data.Length < 12)
                {
                    result.Error = "Data too small for GLB header";
                    return result;
                }
                if (data.Length > MaxGlbLength)
                {
                    result.Error = $"GLB size ({data.Length} bytes) exceeds the maximum allowed ({MaxGlbLength} bytes).";
                    return result;
                }

                uint magic = BitConverter.ToUInt32(data, 0);
                if (magic != GLB_MAGIC)
                {
                    result.Error = $"Invalid GLB magic: 0x{magic:X8} (expected 0x{GLB_MAGIC:X8})";
                    return result;
                }

                uint version = BitConverter.ToUInt32(data, 4);
                if (version != 2)
                {
                    result.Error = $"Unsupported GLB version: {version} (only version 2 supported)";
                    return result;
                }

                uint totalLength = BitConverter.ToUInt32(data, 8);
                if (totalLength != data.Length)
                {
                    result.Error = $"GLB length mismatch: header says {totalLength}, actual {data.Length}";
                    return result;
                }

                int offset = 12;
                byte[] jsonData = null;
                byte[] binData = null;
                int chunkIndex = 0;

                while (offset < data.Length)
                {
                    ct.ThrowIfCancellationRequested();

                    if (offset + 8 > data.Length)
                    {
                        result.Error = $"Truncated chunk header at offset {offset}";
                        return result;
                    }

                    uint chunkLength = BitConverter.ToUInt32(data, offset);
                    uint chunkType = BitConverter.ToUInt32(data, offset + 4);
                    offset += 8;

                    if (chunkLength % 4 != 0)
                    {
                        result.Error = $"Chunk length {chunkLength} is not a multiple of 4.";
                        return result;
                    }

                    if (offset + chunkLength > data.Length)
                    {
                        result.Error = $"Chunk length exceeds data bounds: {chunkLength}";
                        return result;
                    }

                    if (chunkLength > (uint)int.MaxValue)
                    {
                        result.Error = $"Chunk length {chunkLength} exceeds supported size.";
                        return result;
                    }

                    int chunkSize = (int)chunkLength;

                    if (chunkType == CHUNK_JSON)
                    {
                        if (chunkIndex != 0)
                        {
                            result.Error = "JSON chunk must be the first chunk in the GLB.";
                            return result;
                        }
                        if (jsonData != null)
                        {
                            result.Error = "Multiple JSON chunks are not allowed.";
                            return result;
                        }
                        if (chunkSize > MaxJsonLength)
                        {
                            result.Error = $"JSON chunk exceeds the maximum allowed size ({MaxJsonLength} bytes).";
                            return result;
                        }
                        jsonData = new byte[chunkSize];
                        Buffer.BlockCopy(data, offset, jsonData, 0, chunkSize);
                    }
                    else if (chunkType == CHUNK_BIN)
                    {
                        if (binData != null)
                        {
                            result.Error = "Multiple BIN chunks are not allowed.";
                            return result;
                        }
                        if (chunkIndex != 1)
                        {
                            result.Error = "BIN chunk must be the second chunk in the GLB.";
                            return result;
                        }
                        binData = new byte[chunkSize];
                        Buffer.BlockCopy(data, offset, binData, 0, chunkSize);
                    }
                    // Unknown chunks: skipped without allocating.

                    offset += chunkSize;
                    chunkIndex++;
                }

                if (offset != data.Length)
                {
                    result.Error = "GLB chunk structure does not fill the file exactly.";
                    return result;
                }

                if (jsonData == null)
                {
                    result.Error = "No JSON chunk found in GLB";
                    return result;
                }

                string json = Encoding.UTF8.GetString(jsonData);
                GLTFRoot gltf;
                try { gltf = ParseGLTFJson(json); }
                catch (Exception ex)
                {
                    result.Error = "Failed to parse GLTF JSON: " + ex.Message;
                    return result;
                }
                if (gltf == null)
                {
                    result.Error = "Failed to parse GLTF JSON";
                    return result;
                }

                NormalizeDTOs(gltf);

                if (!ValidateAsset(gltf, out string assetError))
                {
                    result.Error = assetError;
                    return result;
                }

                if (!ValidateUnsupportedFeatures(gltf, out string unsupportedError))
                {
                    result.Error = unsupportedError;
                    return result;
                }

                if (!ValidateStructure(gltf, out string structureError))
                {
                    result.Error = structureError;
                    return result;
                }

                if (!ValidateReferences(gltf, out string refError))
                {
                    result.Error = refError;
                    return result;
                }

                if (!ValidateNodeGraph(gltf, out string graphError))
                {
                    result.Error = graphError;
                    return result;
                }

                if (!ValidateBuffers(gltf, binData, out string bufferError))
                {
                    result.Error = bufferError;
                    return result;
                }

                var root = new GameObject($"Avatar_{productId}");
                result.RootObject = root;

                bool ok = BuildScene(gltf, binData, root, result, ct);
                if (!ok)
                {
                    if (string.IsNullOrEmpty(result.Error))
                        result.Error = "Failed to build scene from GLTF";
                    return result;
                }

                if (result.Meshes.Count == 0)
                {
                    result.Error = "GLB contains no supported mesh geometry.";
                    return result;
                }

                sceneCreated = true;
                result.Success = true;
                return result;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                result.Error = $"Import exception: {ex.Message}";
                return result;
            }
            finally
            {
                if (!sceneCreated)
                    CleanupResult(result);
            }
        }

        static void CleanupResult(ImportResult result)
        {
            if (result == null) return;

            if (result.RootObject != null)
            {
                SafeDestroy(result.RootObject);
                result.RootObject = null;
            }

            var seenMeshes = new HashSet<Mesh>();
            foreach (var m in result.Meshes)
            {
                if (m != null && seenMeshes.Add(m))
                    SafeDestroy(m);
            }
            result.Meshes.Clear();

            var seenMaterials = new HashSet<Material>();
            foreach (var m in result.Materials)
            {
                if (m != null && seenMaterials.Add(m))
                    SafeDestroy(m);
            }
            result.Materials.Clear();

            var seenTextures = new HashSet<Texture2D>();
            foreach (var t in result.Textures)
            {
                if (t != null && seenTextures.Add(t))
                    SafeDestroy(t);
            }
            result.Textures.Clear();
        }

        static bool ValidateAsset(GLTFRoot gltf, out string error)
        {
            error = null;

            if (gltf.Asset == null)
            {
                error = "GLB JSON has no 'asset' object.";
                return false;
            }
            if (string.IsNullOrEmpty(gltf.Asset.Version))
            {
                error = "GLB 'asset.version' is missing.";
                return false;
            }
            if (gltf.Asset.Version != "2.0")
            {
                error = $"GLB 'asset.version' is '{gltf.Asset.Version}'; only 2.0 is supported.";
                return false;
            }

            if (gltf.ExtensionsRequired != null && gltf.ExtensionsRequired.Count > 0)
            {
                error = $"GLB requires unsupported extension(s): {string.Join(", ", gltf.ExtensionsRequired)}.";
                return false;
            }

            return true;
        }

        static bool ValidateUnsupportedFeatures(GLTFRoot gltf, out string error)
        {
            error = null;

            if (gltf.AnimationsPresent)
            {
                error = "GLB animations are not supported.";
                return false;
            }

            if (gltf.Meshes != null)
            {
                for (int i = 0; i < gltf.Meshes.Count; i++)
                {
                    var mesh = gltf.Meshes[i];
                    if (mesh?.Primitives == null) continue;
                    for (int p = 0; p < mesh.Primitives.Count; p++)
                    {
                        var prim = mesh.Primitives[p];
                        if (prim != null && prim.HasMorphTargets)
                        {
                            error = $"Mesh {i}, primitive {p} contains unsupported morph targets.";
                            return false;
                        }
                    }
                }
            }

            return true;
        }

        static bool ValidateStructure(GLTFRoot gltf, out string error)
        {
            error = null;

            if (gltf.Meshes == null || gltf.Meshes.Count == 0)
            {
                error = "GLB has no meshes.";
                return false;
            }

            for (int i = 0; i < gltf.Meshes.Count; i++)
            {
                var mesh = gltf.Meshes[i];
                if (mesh == null)
                {
                    error = $"Mesh {i} is null.";
                    return false;
                }
                if (mesh.Primitives == null || mesh.Primitives.Count == 0)
                {
                    error = $"Mesh {i} has no primitives.";
                    return false;
                }
                for (int p = 0; p < mesh.Primitives.Count; p++)
                {
                    var prim = mesh.Primitives[p];
                    if (prim == null)
                    {
                        error = $"Mesh {i} primitive {p} is null.";
                        return false;
                    }
                    if (prim.Attributes == null)
                    {
                        error = $"Mesh {i} primitive {p} has no attributes.";
                        return false;
                    }
                    int mode = prim.Mode ?? 4;
                    if (mode == 4)
                    {
                        int posIdx = prim.Attributes.POSITION ?? -1;
                        if (posIdx < 0)
                        {
                            error = $"Mesh {i} primitive {p} has no POSITION (required for TRIANGLES).";
                            return false;
                        }
                    }
                }
            }

            if (gltf.Accessors != null)
            {
                for (int i = 0; i < gltf.Accessors.Count; i++)
                {
                    var a = gltf.Accessors[i];
                    if (a == null)
                    {
                        error = $"Accessor {i} is null.";
                        return false;
                    }
                    if (!a.ComponentType.HasValue)
                    {
                        error = $"Accessor {i} is missing componentType.";
                        return false;
                    }
                    if (!a.Count.HasValue)
                    {
                        error = $"Accessor {i} is missing count.";
                        return false;
                    }
                    if (string.IsNullOrEmpty(a.Type))
                    {
                        error = $"Accessor {i} is missing type.";
                        return false;
                    }
                }
            }

            if (gltf.BufferViews != null)
            {
                for (int i = 0; i < gltf.BufferViews.Count; i++)
                {
                    var bv = gltf.BufferViews[i];
                    if (bv == null)
                    {
                        error = $"BufferView {i} is null.";
                        return false;
                    }
                    if (bv.Buffer == null || bv.Buffer.Value < 0)
                    {
                        error = $"BufferView {i} is missing a valid buffer index.";
                        return false;
                    }
                    if (bv.ByteLength == null || bv.ByteLength.Value < 0)
                    {
                        error = $"BufferView {i} is missing a valid byteLength.";
                        return false;
                    }
                }
            }

            return true;
        }

        static bool ValidateReferences(GLTFRoot gltf, out string error)
        {
            error = null;

            if (gltf.Scene.HasValue)
            {
                if (gltf.Scenes == null || gltf.Scene.Value >= gltf.Scenes.Count)
                {
                    error = $"Scene index {gltf.Scene.Value} is out of range [0,{gltf.Scenes?.Count ?? 0}).";
                    return false;
                }
            }

            if (gltf.Scenes != null)
            {
                for (int i = 0; i < gltf.Scenes.Count; i++)
                {
                    var scene = gltf.Scenes[i];
                    if (scene?.Nodes == null) continue;
                    for (int n = 0; n < scene.Nodes.Length; n++)
                    {
                        int nodeIdx = scene.Nodes[n];
                        if (gltf.Nodes == null || nodeIdx < 0 || nodeIdx >= gltf.Nodes.Count)
                        {
                            error = $"Scene {i} references node {nodeIdx} outside [0,{gltf.Nodes?.Count ?? 0}).";
                            return false;
                        }
                    }
                }
            }

            if (gltf.Nodes != null)
            {
                for (int i = 0; i < gltf.Nodes.Count; i++)
                {
                    var node = gltf.Nodes[i];
                    if (node == null) continue;

                    if (node.Mesh.HasValue && node.Mesh.Value >= 0)
                    {
                        if (gltf.Meshes == null || node.Mesh.Value >= gltf.Meshes.Count)
                        {
                            error = $"Node {i} references mesh {node.Mesh.Value} outside [0,{gltf.Meshes?.Count ?? 0}).";
                            return false;
                        }
                    }

                    if (node.Skin.HasValue && node.Skin.Value >= 0)
                    {
                        error = $"Node {i} references skin {node.Skin.Value}, but skins are not supported.";
                        return false;
                    }

                    if (node.Children != null)
                    {
                        for (int c = 0; c < node.Children.Length; c++)
                        {
                            int childIdx = node.Children[c];
                            if (gltf.Nodes == null || childIdx < 0 || childIdx >= gltf.Nodes.Count)
                            {
                                error = $"Node {i} references child {childIdx} outside [0,{gltf.Nodes?.Count ?? 0}).";
                                return false;
                            }
                        }
                    }
                }
            }

            if (gltf.Meshes != null)
            {
                for (int m = 0; m < gltf.Meshes.Count; m++)
                {
                    var mesh = gltf.Meshes[m];
                    if (mesh?.Primitives == null) continue;

                    for (int p = 0; p < mesh.Primitives.Count; p++)
                    {
                        var prim = mesh.Primitives[p];
                        if (prim == null) continue;

                        if (prim.Indices.HasValue && prim.Indices.Value >= 0)
                        {
                            if (gltf.Accessors == null || prim.Indices.Value >= gltf.Accessors.Count)
                            {
                                error = $"Mesh {m} primitive {p} references indices accessor {prim.Indices.Value} outside [0,{gltf.Accessors?.Count ?? 0}).";
                                return false;
                            }
                        }

                        if (prim.Material.HasValue && prim.Material.Value >= 0)
                        {
                            if (gltf.Materials == null || prim.Material.Value >= gltf.Materials.Count)
                            {
                                error = $"Mesh {m} primitive {p} references material {prim.Material.Value} outside [0,{gltf.Materials?.Count ?? 0}).";
                                return false;
                            }
                        }

                        if (prim.Attributes != null)
                        {
                            if (!ValidateAttributeIndex(prim.Attributes.POSITION, "POSITION", gltf, m, p, out error)) return false;
                            if (!ValidateAttributeIndex(prim.Attributes.NORMAL, "NORMAL", gltf, m, p, out error)) return false;
                            if (!ValidateAttributeIndex(prim.Attributes.TANGENT, "TANGENT", gltf, m, p, out error)) return false;
                            if (!ValidateAttributeIndex(prim.Attributes.TEXCOORD_0, "TEXCOORD_0", gltf, m, p, out error)) return false;
                        }

                        // Texture references from the material must resolve to images.
                        var matDef = prim.Material.HasValue && prim.Material.Value >= 0 && gltf.Materials != null && prim.Material.Value < gltf.Materials.Count
                            ? gltf.Materials[prim.Material.Value]
                            : null;
                        if (matDef != null)
                        {
                            if (!ValidateTextureInfo(matDef.PbrMetallicRoughness?.BaseColorTexture, gltf, "baseColorTexture", m, p, out error)) return false;
                            if (!ValidateTextureInfo(matDef.PbrMetallicRoughness?.MetallicRoughnessTexture, gltf, "metallicRoughnessTexture", m, p, out error)) return false;
                            if (!ValidateTextureInfo(matDef.NormalTexture, gltf, "normalTexture", m, p, out error)) return false;
                            if (!ValidateTextureInfo(matDef.OcclusionTexture, gltf, "occlusionTexture", m, p, out error)) return false;
                            if (!ValidateTextureInfo(matDef.EmissiveTexture, gltf, "emissiveTexture", m, p, out error)) return false;
                        }
                    }
                }
            }

            return true;
        }

        static bool ValidateTextureInfo(GLTFTextureInfo info, GLTFRoot gltf, string slotName, int meshIdx, int primIdx, out string error)
        {
            error = null;
            if (info == null || info.Index < 0) return true;

            if (gltf.Textures == null || info.Index >= gltf.Textures.Count)
            {
                error = $"Mesh {meshIdx} primitive {primIdx} material slot '{slotName}' references texture {info.Index} outside [0,{gltf.Textures?.Count ?? 0}).";
                return false;
            }

            var texture = gltf.Textures[info.Index];
            if (texture == null)
            {
                error = $"Mesh {meshIdx} primitive {primIdx} material slot '{slotName}' references a null texture ({info.Index}).";
                return false;
            }

            if (texture.Source < 0 || gltf.Images == null || texture.Source >= gltf.Images.Count)
            {
                error = $"Texture {info.Index} (slot '{slotName}') references image {texture.Source} outside [0,{gltf.Images?.Count ?? 0}).";
                return false;
            }

            var image = gltf.Images[texture.Source];
            if (image == null)
            {
                error = $"Texture {info.Index} (slot '{slotName}') references a null image ({texture.Source}).";
                return false;
            }

            if (image.BufferView < 0 && string.IsNullOrEmpty(image.Uri))
            {
                error = $"Image {texture.Source} (slot '{slotName}') has neither bufferView nor uri.";
                return false;
            }

            if (image.BufferView >= 0 &&
                (gltf.BufferViews == null || image.BufferView >= gltf.BufferViews.Count))
            {
                error = $"Image {texture.Source} references bufferView {image.BufferView} outside [0,{gltf.BufferViews?.Count ?? 0}).";
                return false;
            }

            if (info.TexCoord != 0)
            {
                error = $"Texture slot '{slotName}' uses texCoord {info.TexCoord}; only TEXCOORD_0 is supported.";
                return false;
            }

            return true;
        }

        static bool ValidateAttributeIndex(int? idx, string name, GLTFRoot gltf, int meshIdx, int primIdx, out string error)
        {
            error = null;
            if (!idx.HasValue || idx.Value < 0) return true;
            if (gltf.Accessors == null || idx.Value >= gltf.Accessors.Count)
            {
                error = $"Mesh {meshIdx} primitive {primIdx} attribute {name} references accessor {idx.Value} outside [0,{gltf.Accessors?.Count ?? 0}).";
                return false;
            }
            return true;
        }

        // Validate the entire node graph (all nodes, not just scene-reachable ones)
        // for cycles, multi-parent references, and duplicate entries in scene.nodes.
        static bool ValidateNodeGraph(GLTFRoot gltf, out string error)
        {
            error = null;

            if (gltf.Nodes == null || gltf.Nodes.Count == 0)
                return true;

            // 1. Multi-parent detection: each node can be a child of at most one node.
            var childToParent = new Dictionary<int, int>();
            for (int i = 0; i < gltf.Nodes.Count; i++)
            {
                var node = gltf.Nodes[i];
                if (node?.Children == null) continue;

                for (int c = 0; c < node.Children.Length; c++)
                {
                    int child = node.Children[c];
                    if (childToParent.TryGetValue(child, out int existingParent) && existingParent != i)
                    {
                        error = $"Node {child} is a child of both node {existingParent} and node {i}.";
                        return false;
                    }
                    childToParent[child] = i;
                }
            }

            // 2. Cycle detection with an iterative DFS over all nodes.
            //    0 = unvisited, 1 = on-stack, 2 = done.
            var state = new byte[gltf.Nodes.Count];
            var stack = new Stack<int>();
            var frameIndex = new Stack<int>();

            for (int start = 0; start < gltf.Nodes.Count; start++)
            {
                if (state[start] != 0) continue;

                stack.Push(start);
                frameIndex.Push(0);
                state[start] = 1;

                while (stack.Count > 0)
                {
                    int current = stack.Peek();
                    int frame = frameIndex.Pop();

                    var node = gltf.Nodes[current];
                    int childCount = node?.Children != null ? node.Children.Length : 0;

                    if (frame < childCount)
                    {
                        frameIndex.Push(frame + 1);
                        int child = node.Children[frame];

                        if (state[child] == 1)
                        {
                            error = $"Cycle detected in node graph at node {child} (reached from node {current}).";
                            return false;
                        }
                        if (state[child] == 0)
                        {
                            state[child] = 1;
                            stack.Push(child);
                            frameIndex.Push(0);
                        }
                    }
                    else
                    {
                        state[current] = 2;
                        stack.Pop();
                    }
                }
            }

            // 3. Duplicate entries in scene.nodes.
            if (gltf.Scenes != null)
            {
                for (int i = 0; i < gltf.Scenes.Count; i++)
                {
                    var scene = gltf.Scenes[i];
                    if (scene?.Nodes == null) continue;

                    var seen = new HashSet<int>();
                    for (int n = 0; n < scene.Nodes.Length; n++)
                    {
                        if (!seen.Add(scene.Nodes[n]))
                        {
                            error = $"Scene {i} references node {scene.Nodes[n]} more than once.";
                            return false;
                        }
                    }
                }
            }

            return true;
        }

        static bool ValidateBuffers(GLTFRoot gltf, byte[] binData, out string error)
        {
            error = null;
            if (gltf.Buffers == null || gltf.Buffers.Count == 0)
            {
                error = "GLB has no buffers.";
                return false;
            }
            if (gltf.Buffers.Count != 1)
            {
                error = $"GLB has {gltf.Buffers.Count} buffers; only 1 embedded BIN is supported.";
                return false;
            }

            var buffer = gltf.Buffers[0];
            if (buffer == null)
            {
                error = "GLB buffer[0] is null.";
                return false;
            }
            if (!string.IsNullOrEmpty(buffer.Uri))
            {
                error = "GLB embedded buffer must not have a uri.";
                return false;
            }
            if (!buffer.ByteLength.HasValue)
            {
                error = "GLB buffer byteLength is missing.";
                return false;
            }
            if (buffer.ByteLength.Value < 0)
            {
                error = "GLB buffer byteLength is negative.";
                return false;
            }
            if (binData == null)
            {
                error = "GLB has no BIN chunk.";
                return false;
            }
            if (buffer.ByteLength.Value > binData.Length || binData.Length - buffer.ByteLength.Value > 3)
            {
                error = $"GLB buffer byteLength ({buffer.ByteLength.Value}) does not match BIN length ({binData.Length}).";
                return false;
            }
            return true;
        }

        // -------------------------------------------------------------------------
        // DTOs
        // -------------------------------------------------------------------------

        class GLTFRoot
        {
            public GLTFAsset Asset;
            public List<string> ExtensionsRequired;
            public List<string> ExtensionsUsed;
            public int? Scene;
            public List<GLTFScene> Scenes;
            public List<GLTFNode> Nodes;
            public List<GLTFMesh> Meshes;
            public List<GLTFMaterial> Materials;
            public List<GLTFTexture> Textures;
            public List<GLTFImage> Images;
            public List<GLTFSampler> Samplers;
            public List<GLTFBufferView> BufferViews;
            public List<GLTFAccessor> Accessors;
            public List<GLTFBuffer> Buffers;
            public bool AnimationsPresent;
        }

        class GLTFAsset { public string Version; }
        class GLTFScene { public int[] Nodes; }

        class GLTFNode
        {
            public string Name;
            public int? Mesh;
            public int? Skin;
            public int[] Children;
            public float[] Translation;
            public float[] Rotation;
            public float[] Scale;
            public float[] Matrix;
        }

        class GLTFMesh
        {
            public string Name;
            public List<GLTFMeshPrimitive> Primitives;
        }

        class GLTFMeshPrimitive
        {
            public GLTFAttributes Attributes;
            public int? Indices;
            public int? Material;
            public int? Mode;
            public bool HasMorphTargets;
        }

        class GLTFAttributes
        {
            public int? POSITION;
            public int? NORMAL;
            public int? TANGENT;
            public int? TEXCOORD_0;
        }

        class GLTFMaterial
        {
            public string Name;
            public GLTFPBRMetallicRoughness PbrMetallicRoughness;
            public float[] EmissiveFactor;
            public GLTFTextureInfo BaseColorTexture;
            public GLTFTextureInfo MetallicRoughnessTexture;
            public GLTFTextureInfo NormalTexture;      // carries scale
            public GLTFTextureInfo OcclusionTexture;   // carries strength
            public GLTFTextureInfo EmissiveTexture;
            public float NormalTextureScale = 1f;
            public float OcclusionTextureScale = 1f;
            public string AlphaMode;
            public float? AlphaCutoff;
            public bool? DoubleSided;
        }

        class GLTFPBRMetallicRoughness
        {
            public float[] BaseColorFactor;
            public float? MetallicFactor;
            public float? RoughnessFactor;
            public GLTFTextureInfo BaseColorTexture;
            public GLTFTextureInfo MetallicRoughnessTexture;
        }

        class GLTFTextureInfo
        {
            public int Index = -1;    // texture index (validated: non-negative when present)
            public int TexCoord = 0;  // only TEXCOORD_0 supported; others validated/rejected
        }

        class GLTFTexture
        {
            public int Sampler = -1;
            public int Source = -1;   // image index
        }

        class GLTFImage
        {
            public string Name;
            public string MimeType;
            public int BufferView = -1;  // embedded image in the BIN chunk
            public string Uri;           // data: URI supported; external files are not
        }

        class GLTFSampler
        {
            public int? WrapS;      // 10497 repeat, 33071 clamp, 33648 mirrored
            public int? WrapT;
            public int? MagFilter;  // 9728 nearest, 9729 linear
            public int? MinFilter;  // 9728/9729 no mips, 9984-9987 with mips
        }

        class GLTFBufferView
        {
            public int? Buffer;
            public int? ByteOffset;
            public int? ByteLength;
            public int? ByteStride;
        }

        class GLTFAccessor
        {
            public int? BufferView;
            public int? ByteOffset;
            public int? ComponentType;
            public bool? Normalized;
            public int? Count;
            public string Type;
            public bool HasSparse;
        }

        class GLTFBuffer
        {
            public string Uri;
            public int? ByteLength;
        }

        // -------------------------------------------------------------------------
        // Normalization
        // -------------------------------------------------------------------------

        static void NormalizeDTOs(GLTFRoot gltf)
        {
            if (gltf == null) return;

            if (gltf.Nodes != null)
            {
                foreach (var n in gltf.Nodes)
                {
                    if (n == null) continue;
                    if (n.Mesh == null) n.Mesh = -1;
                    if (n.Skin == null) n.Skin = -1;
                }
            }

            if (gltf.Meshes != null)
            {
                foreach (var m in gltf.Meshes)
                {
                    if (m?.Primitives == null) continue;
                    foreach (var p in m.Primitives)
                    {
                        if (p == null) continue;
                        if (p.Indices == null) p.Indices = -1;
                        if (p.Material == null) p.Material = -1;
                        if (p.Mode == null) p.Mode = 4;

                        if (p.Attributes == null) p.Attributes = new GLTFAttributes();
                        if (p.Attributes.POSITION == null) p.Attributes.POSITION = -1;
                        if (p.Attributes.NORMAL == null) p.Attributes.NORMAL = -1;
                        if (p.Attributes.TANGENT == null) p.Attributes.TANGENT = -1;
                        if (p.Attributes.TEXCOORD_0 == null) p.Attributes.TEXCOORD_0 = -1;
                    }
                }
            }

            if (gltf.BufferViews != null)
            {
                foreach (var bv in gltf.BufferViews)
                {
                    if (bv == null) continue;
                    if (bv.ByteOffset == null) bv.ByteOffset = 0;
                    if (bv.ByteStride == null) bv.ByteStride = 0;
                }
            }

            if (gltf.Accessors != null)
            {
                foreach (var a in gltf.Accessors)
                {
                    if (a == null) continue;
                    if (a.ByteOffset == null) a.ByteOffset = 0;
                    if (a.Normalized == null) a.Normalized = false;
                }
            }

            if (gltf.Materials != null)
            {
                foreach (var mat in gltf.Materials)
                {
                    if (mat == null) continue;
                    if (mat.AlphaCutoff == null) mat.AlphaCutoff = 0.5f;
                    if (mat.DoubleSided == null) mat.DoubleSided = false;
                    if (mat.PbrMetallicRoughness != null)
                    {
                        if (mat.PbrMetallicRoughness.MetallicFactor == null) mat.PbrMetallicRoughness.MetallicFactor = 1f;
                        if (mat.PbrMetallicRoughness.RoughnessFactor == null) mat.PbrMetallicRoughness.RoughnessFactor = 1f;
                    }
                }
            }
        }

        // -------------------------------------------------------------------------
        // JSON parser + DTO binder
        // -------------------------------------------------------------------------

        static GLTFRoot ParseGLTFJson(string json)
        {
            if (json == null) throw new FormatException("JSON is null.");
            if (json.Length > MaxJsonLength) throw new FormatException("JSON exceeds maximum length.");

            var node = JsonParser.Parse(json);
            if (node == null || node.Type != JsonValueType.Object)
                throw new FormatException("Root of GLTF JSON must be an object.");

            var gltf = new GLTFRoot();

            if (node.TryGet("asset", out JsonValue assetVal))
            {
                if (assetVal.Type != JsonValueType.Object)
                    throw new FormatException("Property 'asset' must be an object.");
                gltf.Asset = new GLTFAsset { Version = ReadOptString(assetVal, "version") };
            }

            if (node.TryGet("extensionsRequired", out JsonValue extReq))
            {
                if (extReq.Type != JsonValueType.Array)
                    throw new FormatException("Property 'extensionsRequired' must be an array.");
                gltf.ExtensionsRequired = new List<string>();
                foreach (var item in extReq.Array)
                {
                    if (item == null || item.Type != JsonValueType.String)
                        throw new FormatException("extensionsRequired entries must be strings.");
                    gltf.ExtensionsRequired.Add(item.String);
                }
            }

            if (node.TryGet("extensionsUsed", out JsonValue extUsed))
            {
                if (extUsed.Type != JsonValueType.Array)
                    throw new FormatException("Property 'extensionsUsed' must be an array.");
                gltf.ExtensionsUsed = new List<string>();
                foreach (var item in extUsed.Array)
                {
                    if (item == null || item.Type != JsonValueType.String)
                        throw new FormatException("extensionsUsed entries must be strings.");
                    gltf.ExtensionsUsed.Add(item.String);
                }
            }

            if (node.TryGet("animations", out JsonValue anims))
            {
                if (anims.Type != JsonValueType.Array)
                    throw new FormatException("Property 'animations' must be an array.");
                gltf.AnimationsPresent = anims.Array.Count > 0;
            }

            gltf.Scene = ReadOptIndex(node, "scene");

            gltf.Scenes = BindArray(node, "scenes", BindScene);
            gltf.Nodes = BindArray(node, "nodes", BindNode);
            gltf.Meshes = BindArray(node, "meshes", BindMesh);
            gltf.Materials = BindArray(node, "materials", BindMaterial);
            gltf.Textures = BindArray(node, "textures", BindTexture);
            gltf.Images = BindArray(node, "images", BindImage);
            gltf.Samplers = BindArray(node, "samplers", BindSampler);
            gltf.BufferViews = BindArray(node, "bufferViews", BindBufferView);
            gltf.Accessors = BindArray(node, "accessors", BindAccessor);
            gltf.Buffers = BindArray(node, "buffers", BindBuffer);

            return gltf;
        }

        static List<T> BindArray<T>(JsonValue obj, string key, Func<JsonValue, T> binder)
        {
            if (!obj.TryGet(key, out JsonValue val))
                return null;
            if (val.Type != JsonValueType.Array)
                throw new FormatException($"Property '{key}' must be an array.");
            var list = new List<T>(val.Array.Count);
            for (int i = 0; i < val.Array.Count; i++)
            {
                var item = val.Array[i];
                if (item == null || item.Type != JsonValueType.Object)
                    throw new FormatException($"Property '{key}[{i}]' must be an object.");
                list.Add(binder(item));
            }
            return list;
        }

        static int[] ReadIndexArray(JsonValue obj, string key)
        {
            if (!obj.TryGet(key, out JsonValue val))
                return null;
            if (val.Type != JsonValueType.Array)
                throw new FormatException($"Property '{key}' must be an array of non-negative indices.");
            var result = new int[val.Array.Count];
            for (int i = 0; i < val.Array.Count; i++)
            {
                var item = val.Array[i];
                if (item == null || item.Type != JsonValueType.Number ||
                    double.IsNaN(item.Number) || double.IsInfinity(item.Number) ||
                    item.Number != Math.Truncate(item.Number) ||
                    item.Number < 0 || item.Number > int.MaxValue)
                {
                    throw new FormatException($"Property '{key}[{i}]' must be a non-negative integer index.");
                }
                result[i] = (int)item.Number;
            }
            return result;
        }

        static float[] ReadFloatArray(JsonValue obj, string key)
        {
            if (!obj.TryGet(key, out JsonValue val))
                return null;
            if (val.Type != JsonValueType.Array)
                throw new FormatException($"Property '{key}' must be an array of numbers.");
            var result = new float[val.Array.Count];
            for (int i = 0; i < val.Array.Count; i++)
            {
                var item = val.Array[i];
                if (item == null || item.Type != JsonValueType.Number ||
                    double.IsNaN(item.Number) || double.IsInfinity(item.Number) ||
                    item.Number < float.MinValue || item.Number > float.MaxValue)
                {
                    throw new FormatException($"Property '{key}[{i}]' must be a finite number.");
                }
                result[i] = (float)item.Number;
            }
            return result;
        }

        static int? ReadOptIndex(JsonValue obj, string key)
        {
            if (!obj.TryGet(key, out JsonValue val))
                return null;
            if (val.Type != JsonValueType.Number ||
                double.IsNaN(val.Number) || double.IsInfinity(val.Number) ||
                val.Number != Math.Truncate(val.Number) ||
                val.Number < 0 || val.Number > int.MaxValue)
            {
                throw new FormatException($"Property '{key}' must be a non-negative integer index.");
            }
            return (int)val.Number;
        }

        static int? ReadOptInt(JsonValue obj, string key)
        {
            if (!obj.TryGet(key, out JsonValue val))
                return null;
            if (val.Type != JsonValueType.Number ||
                double.IsNaN(val.Number) || double.IsInfinity(val.Number) ||
                val.Number != Math.Truncate(val.Number) ||
                val.Number < int.MinValue || val.Number > int.MaxValue)
            {
                throw new FormatException($"Property '{key}' must be an integer.");
            }
            return (int)val.Number;
        }

        static float? ReadOptFloat(JsonValue obj, string key)
        {
            if (!obj.TryGet(key, out JsonValue val))
                return null;
            if (val.Type != JsonValueType.Number ||
                double.IsNaN(val.Number) || double.IsInfinity(val.Number) ||
                val.Number < float.MinValue || val.Number > float.MaxValue)
            {
                throw new FormatException($"Property '{key}' must be a finite number.");
            }
            return (float)val.Number;
        }

        static string ReadOptString(JsonValue obj, string key)
        {
            if (obj.TryGet(key, out JsonValue val) && val.Type == JsonValueType.String)
                return val.String;
            if (obj.TryGet(key, out val) && val.Type != JsonValueType.Null && val.Type != JsonValueType.String)
                throw new FormatException($"Property '{key}' must be a string.");
            return null;
        }

        static bool? ReadOptBool(JsonValue obj, string key)
        {
            if (obj.TryGet(key, out JsonValue val) && val.Type == JsonValueType.Boolean)
                return val.Boolean;
            if (obj.TryGet(key, out val) && val.Type != JsonValueType.Null && val.Type != JsonValueType.Boolean)
                throw new FormatException($"Property '{key}' must be a boolean.");
            return null;
        }

        static GLTFScene BindScene(JsonValue o) => new GLTFScene { Nodes = ReadIndexArray(o, "nodes") };

        static GLTFNode BindNode(JsonValue o)
        {
            return new GLTFNode
            {
                Name = ReadOptString(o, "name"),
                Mesh = ReadOptIndex(o, "mesh"),
                Skin = ReadOptIndex(o, "skin"),
                Children = ReadIndexArray(o, "children"),
                Translation = ReadFloatArray(o, "translation"),
                Rotation = ReadFloatArray(o, "rotation"),
                Scale = ReadFloatArray(o, "scale"),
                Matrix = ReadFloatArray(o, "matrix"),
            };
        }

        static GLTFMesh BindMesh(JsonValue o)
        {
            return new GLTFMesh
            {
                Name = ReadOptString(o, "name"),
                Primitives = BindArray(o, "primitives", BindPrimitive),
            };
        }

        static GLTFMeshPrimitive BindPrimitive(JsonValue o)
        {
            var prim = new GLTFMeshPrimitive
            {
                Indices = ReadOptIndex(o, "indices"),
                Material = ReadOptIndex(o, "material"),
                Mode = ReadOptInt(o, "mode"),
            };

            if (o.TryGet("attributes", out JsonValue attrs))
            {
                if (attrs.Type != JsonValueType.Object)
                    throw new FormatException("Primitive 'attributes' must be an object.");
                prim.Attributes = new GLTFAttributes
                {
                    POSITION = ReadOptIndex(attrs, "POSITION"),
                    NORMAL = ReadOptIndex(attrs, "NORMAL"),
                    TANGENT = ReadOptIndex(attrs, "TANGENT"),
                    TEXCOORD_0 = ReadOptIndex(attrs, "TEXCOORD_0"),
                };
            }

            if (o.TryGet("targets", out JsonValue targets))
            {
                if (targets.Type != JsonValueType.Array)
                    throw new FormatException("Primitive 'targets' must be an array.");
                prim.HasMorphTargets = targets.Array.Count > 0;
            }

            return prim;
        }

        static GLTFMaterial BindMaterial(JsonValue o)
        {
            var mat = new GLTFMaterial
            {
                Name = ReadOptString(o, "name"),
                EmissiveFactor = ReadFloatArray(o, "emissiveFactor"),
                AlphaMode = ReadOptString(o, "alphaMode"),
                AlphaCutoff = ReadOptFloat(o, "alphaCutoff"),
                DoubleSided = ReadOptBool(o, "doubleSided"),
            };

            // standard texture slots. occlusionTexture.scale / normalTexture.scale are
            // read into the same TextureInfo when present (kept in TexCoord? no — stored
            // via dedicated fields below to preserve slot semantics).
            if (o.TryGet("occlusionTexture", out JsonValue occlusion) && occlusion.Type == JsonValueType.Object)
            {
                mat.OcclusionTexture = BindTextureInfo(occlusion);
                if (occlusion.TryGet("strength", out JsonValue strength) && strength.Type == JsonValueType.Number)
                    mat.OcclusionTextureScale = Mathf.Clamp01((float)strength.Number);
            }
            if (o.TryGet("normalTexture", out JsonValue normal) && normal.Type == JsonValueType.Object)
            {
                mat.NormalTexture = BindTextureInfo(normal);
                if (normal.TryGet("scale", out JsonValue scale) && scale.Type == JsonValueType.Number)
                    mat.NormalTextureScale = (float)scale.Number;
            }
            if (o.TryGet("emissiveTexture", out JsonValue emissive) && emissive.Type == JsonValueType.Object)
                mat.EmissiveTexture = BindTextureInfo(emissive);
            if (o.TryGet("baseColorTexture", out JsonValue baseColor) && baseColor.Type == JsonValueType.Object)
            {
                // Per glTF spec baseColorTexture lives under pbrMetallicRoughness; some
                // exporters put it here too — accept it at both levels (pbr wins).
                mat.BaseColorTexture = BindTextureInfo(baseColor);
            }

            if (o.TryGet("pbrMetallicRoughness", out JsonValue pbr))
            {
                if (pbr.Type != JsonValueType.Object)
                    throw new FormatException("Material 'pbrMetallicRoughness' must be an object.");
                mat.PbrMetallicRoughness = new GLTFPBRMetallicRoughness
                {
                    BaseColorFactor = ReadFloatArray(pbr, "baseColorFactor"),
                    MetallicFactor = ReadOptFloat(pbr, "metallicFactor"),
                    RoughnessFactor = ReadOptFloat(pbr, "roughnessFactor"),
                };
                if (pbr.TryGet("baseColorTexture", out JsonValue pbrBase) && pbrBase.Type == JsonValueType.Object)
                    mat.PbrMetallicRoughness.BaseColorTexture = BindTextureInfo(pbrBase);
                if (pbr.TryGet("metallicRoughnessTexture", out JsonValue pbrMr) && pbrMr.Type == JsonValueType.Object)
                    mat.PbrMetallicRoughness.MetallicRoughnessTexture = BindTextureInfo(pbrMr);
            }

            if (o.TryGet("extensions", out JsonValue extensions) && extensions.Type == JsonValueType.Object)
            {
                ReportIgnoredMaterialExtensions(extensions, mat.Name);
            }

            return mat;
        }

        static void ReportIgnoredMaterialExtensions(JsonValue extensions, string materialName)
        {
            foreach (var kvp in extensions.Object)
            {
                switch (kvp.Key)
                {
                    case "KHR_texture_transform":
                    case "KHR_materials_emissive_strength":
                    case "KHR_materials_unlit":
                    case "KHR_materials_sheen":
                    case "KHR_materials_clearcoat":
                    case "KHR_materials_transmission":
                    case "KHR_materials_volume":
                    case "KHR_materials_ior":
                    case "KHR_materials_specular":
                    case "KHR_materials_anisotropy":
                    case "KHR_materials_pbrSpecularGlossiness":
                        Debug.LogWarning($"[AvatarIssue23] GLBImporter: material '{materialName}' uses extension '{kvp.Key}'; it is not supported and will be ignored (standard PBR path used).");
                        break;
                }
            }
        }

        static GLTFTextureInfo BindTextureInfo(JsonValue o)
        {
            // index is REQUIRED for textureInfo objects; read strictly.
            if (!o.TryGet("index", out JsonValue idx) || idx.Type != JsonValueType.Number ||
                double.IsNaN(idx.Number) || double.IsInfinity(idx.Number) ||
                idx.Number != Math.Truncate(idx.Number) || idx.Number < 0 || idx.Number > int.MaxValue)
            {
                throw new FormatException("TextureInfo 'index' must be a non-negative integer.");
            }

            var info = new GLTFTextureInfo { Index = (int)idx.Number };
            if (o.TryGet("texCoord", out JsonValue texCoord) && texCoord.Type == JsonValueType.Number)
            {
                if (texCoord.Number != Math.Truncate(texCoord.Number) || texCoord.Number < 0 || texCoord.Number > int.MaxValue)
                    throw new FormatException("TextureInfo 'texCoord' must be a non-negative integer.");
                info.TexCoord = (int)texCoord.Number;
            }
            return info;
        }

        static GLTFTexture BindTexture(JsonValue o)
        {
            var tex = new GLTFTexture
            {
                Sampler = ReadOptIndex(o, "sampler") ?? -1,
                Source = ReadOptIndex(o, "source") ?? -1,
            };
            if (o.TryGet("extensions", out JsonValue extensions) && extensions.Type == JsonValueType.Object)
            {
                foreach (var kvp in extensions.Object)
                {
                    if (kvp.Key == "KHR_texture_basis_u" || kvp.Key == "EXT_texture_webp")
                        throw new FormatException($"Texture uses unsupported image codec extension '{kvp.Key}' (only image/jpeg and image/png are supported).");
                }
            }
            return tex;
        }

        static GLTFImage BindImage(JsonValue o)
        {
            return new GLTFImage
            {
                Name = ReadOptString(o, "name"),
                MimeType = ReadOptString(o, "mimeType"),
                BufferView = ReadOptIndex(o, "bufferView") ?? -1,
                Uri = ReadOptString(o, "uri"),
            };
        }

        static GLTFSampler BindSampler(JsonValue o)
        {
            return new GLTFSampler
            {
                WrapS = ReadOptInt(o, "wrapS"),
                WrapT = ReadOptInt(o, "wrapT"),
                MagFilter = ReadOptInt(o, "magFilter"),
                MinFilter = ReadOptInt(o, "minFilter"),
            };
        }

        static GLTFBufferView BindBufferView(JsonValue o)
        {
            return new GLTFBufferView
            {
                Buffer = ReadOptIndex(o, "buffer"),
                ByteOffset = ReadOptInt(o, "byteOffset"),
                ByteLength = ReadOptInt(o, "byteLength"),
                ByteStride = ReadOptInt(o, "byteStride"),
            };
        }

        static GLTFAccessor BindAccessor(JsonValue o)
        {
            bool hasSparse = false;
            if (o.TryGet("sparse", out JsonValue sparseVal))
            {
                if (sparseVal.Type != JsonValueType.Object)
                    throw new FormatException("Accessor 'sparse' must be an object.");
                hasSparse = true;
            }
            return new GLTFAccessor
            {
                BufferView = ReadOptIndex(o, "bufferView"),
                ByteOffset = ReadOptInt(o, "byteOffset"),
                ComponentType = ReadOptInt(o, "componentType"),
                Normalized = ReadOptBool(o, "normalized"),
                Count = ReadOptInt(o, "count"),
                Type = ReadOptString(o, "type"),
                HasSparse = hasSparse,
            };
        }

        static GLTFBuffer BindBuffer(JsonValue o)
        {
            return new GLTFBuffer
            {
                Uri = ReadOptString(o, "uri"),
                ByteLength = ReadOptInt(o, "byteLength"),
            };
        }

        // -------------------------------------------------------------------------
        // JSON parser
        // -------------------------------------------------------------------------

        enum JsonValueType { Null, Boolean, Number, String, Array, Object }

        sealed class JsonValue
        {
            public JsonValueType Type;
            public bool Boolean;
            public double Number;
            public string String;
            public List<JsonValue> Array;
            public Dictionary<string, JsonValue> Object;

            public bool TryGet(string key, out JsonValue value)
            {
                value = null;
                return Object != null && Object.TryGetValue(key, out value);
            }
        }

        static class JsonParser
        {
            public static JsonValue Parse(string text)
            {
                int pos = 0;
                int depth = 0;
                var value = ParseValue(text, ref pos, ref depth);
                SkipWhitespace(text, ref pos);
                if (pos != text.Length)
                    throw new FormatException($"Unexpected trailing characters at position {pos}.");
                return value;
            }

            static JsonValue ParseValue(string text, ref int pos, ref int depth)
            {
                if (depth > MaxJsonDepth)
                    throw new FormatException($"JSON nesting depth exceeds the maximum of {MaxJsonDepth}.");
                depth++;
                try
                {
                    SkipWhitespace(text, ref pos);
                    if (pos >= text.Length) throw new FormatException("Unexpected end of JSON.");

                    char c = text[pos];
                    switch (c)
                    {
                        case '{': return ParseObject(text, ref pos, ref depth);
                        case '[': return ParseArray(text, ref pos, ref depth);
                        case '"': return new JsonValue { Type = JsonValueType.String, String = ParseString(text, ref pos) };
                        case 't': ExpectLiteral(text, ref pos, "true"); return new JsonValue { Type = JsonValueType.Boolean, Boolean = true };
                        case 'f': ExpectLiteral(text, ref pos, "false"); return new JsonValue { Type = JsonValueType.Boolean, Boolean = false };
                        case 'n': ExpectLiteral(text, ref pos, "null"); return new JsonValue { Type = JsonValueType.Null };
                        default:
                            if (c == '-' || (c >= '0' && c <= '9'))
                                return new JsonValue { Type = JsonValueType.Number, Number = ParseNumber(text, ref pos) };
                            throw new FormatException($"Unexpected character '{c}' at position {pos}.");
                    }
                }
                finally
                {
                    depth--;
                }
            }

            static JsonValue ParseObject(string text, ref int pos, ref int depth)
            {
                var obj = new JsonValue { Type = JsonValueType.Object, Object = new Dictionary<string, JsonValue>() };
                pos++;
                SkipWhitespace(text, ref pos);
                if (pos < text.Length && text[pos] == '}') { pos++; return obj; }
                while (true)
                {
                    SkipWhitespace(text, ref pos);
                    if (pos >= text.Length || text[pos] != '"') throw new FormatException("Expected '\"' for object key.");
                    string key = ParseString(text, ref pos);
                    SkipWhitespace(text, ref pos);
                    if (pos >= text.Length || text[pos] != ':') throw new FormatException("Expected ':' after object key.");
                    pos++;
                    if (obj.Object.ContainsKey(key))
                        throw new FormatException($"Duplicate JSON property '{key}'.");
                    obj.Object.Add(key, ParseValue(text, ref pos, ref depth));
                    SkipWhitespace(text, ref pos);
                    if (pos >= text.Length) throw new FormatException("Unterminated object.");
                    if (text[pos] == ',') { pos++; continue; }
                    if (text[pos] == '}') { pos++; return obj; }
                    throw new FormatException($"Expected ',' or '}}' at position {pos}.");
                }
            }

            static JsonValue ParseArray(string text, ref int pos, ref int depth)
            {
                var arr = new JsonValue { Type = JsonValueType.Array, Array = new List<JsonValue>() };
                pos++;
                SkipWhitespace(text, ref pos);
                if (pos < text.Length && text[pos] == ']') { pos++; return arr; }
                while (true)
                {
                    arr.Array.Add(ParseValue(text, ref pos, ref depth));
                    SkipWhitespace(text, ref pos);
                    if (pos >= text.Length) throw new FormatException("Unterminated array.");
                    if (text[pos] == ',') { pos++; continue; }
                    if (text[pos] == ']') { pos++; return arr; }
                    throw new FormatException($"Expected ',' or ']' at position {pos}.");
                }
            }

            static string ParseString(string text, ref int pos)
            {
                pos++;
                var sb = new StringBuilder();
                while (pos < text.Length)
                {
                    char c = text[pos++];
                    if (c == '"') return sb.ToString();
                    if (c < 0x20)
                        throw new FormatException($"Unescaped control character 0x{(int)c:X2} in string.");
                    if (c == '\\')
                    {
                        if (pos >= text.Length) throw new FormatException("Unterminated escape.");
                        char e = text[pos++];
                        switch (e)
                        {
                            case '"': sb.Append('"'); break;
                            case '\\': sb.Append('\\'); break;
                            case '/': sb.Append('/'); break;
                            case 'b': sb.Append('\b'); break;
                            case 'f': sb.Append('\f'); break;
                            case 'n': sb.Append('\n'); break;
                            case 'r': sb.Append('\r'); break;
                            case 't': sb.Append('\t'); break;
                            case 'u':
                                if (pos + 4 > text.Length) throw new FormatException("Truncated \\u escape.");
                                string hex = text.Substring(pos, 4);
                                pos += 4;
                                sb.Append((char)Convert.ToInt32(hex, 16));
                                break;
                            default: throw new FormatException($"Invalid escape '\\{e}'.");
                        }
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
                throw new FormatException("Unterminated string.");
            }

            static double ParseNumber(string text, ref int pos)
            {
                int start = pos;
                if (pos < text.Length && text[pos] == '-') pos++;
                if (pos >= text.Length || text[pos] < '0' || text[pos] > '9')
                    throw new FormatException($"Invalid number at position {start}.");
                while (pos < text.Length && text[pos] >= '0' && text[pos] <= '9') pos++;
                if (pos < text.Length && text[pos] == '.')
                {
                    pos++;
                    if (pos >= text.Length || text[pos] < '0' || text[pos] > '9')
                        throw new FormatException($"Invalid number at position {start}.");
                    while (pos < text.Length && text[pos] >= '0' && text[pos] <= '9') pos++;
                }
                if (pos < text.Length && (text[pos] == 'e' || text[pos] == 'E'))
                {
                    pos++;
                    if (pos < text.Length && (text[pos] == '-' || text[pos] == '+')) pos++;
                    if (pos >= text.Length || text[pos] < '0' || text[pos] > '9')
                        throw new FormatException($"Invalid number at position {start}.");
                    while (pos < text.Length && text[pos] >= '0' && text[pos] <= '9') pos++;
                }
                string token = text.Substring(start, pos - start);
                if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
                    throw new FormatException($"Invalid number '{token}'.");
                if (double.IsNaN(value) || double.IsInfinity(value))
                    throw new FormatException($"Number '{token}' is not finite.");
                return value;
            }

            static void SkipWhitespace(string text, ref int pos)
            {
                while (pos < text.Length && (text[pos] == ' ' || text[pos] == '\t' || text[pos] == '\n' || text[pos] == '\r')) pos++;
            }

            static void ExpectLiteral(string text, ref int pos, string literal)
            {
                if (pos + literal.Length > text.Length) throw new FormatException("Truncated literal.");
                for (int i = 0; i < literal.Length; i++)
                {
                    if (text[pos + i] != literal[i]) throw new FormatException($"Expected '{literal}'.");
                }
                pos += literal.Length;
            }
        }

        // -------------------------------------------------------------------------
        // Scene building
        // -------------------------------------------------------------------------

        static bool BuildScene(GLTFRoot gltf, byte[] binData, GameObject root, ImportResult result, CancellationToken ct)
        {
            if (gltf.Meshes == null || gltf.Meshes.Count == 0)
            {
                Debug.LogWarning($"[AvatarIssue23] GLBImporter: No meshes in GLB for {root.name}");
                return true;
            }

            if (!TryResolveRootNodes(gltf, out List<int> rootNodes, out string rootError))
            {
                Debug.LogError($"[AvatarIssue23] GLBImporter: {rootError}");
                result.Error = rootError;
                return false;
            }

            if (rootNodes == null || rootNodes.Count == 0)
            {
                Debug.LogWarning($"[AvatarIssue23] GLBImporter: no root nodes resolvable for {root.name}");
                return true;
            }

            var visited = new HashSet<int>();
            var recursionStack = new HashSet<int>();
            foreach (int nodeIndex in rootNodes)
            {
                ct.ThrowIfCancellationRequested();
                if (!BuildNode(gltf, nodeIndex, root.transform, binData, result, visited, recursionStack, ct))
                    return false;
            }

            return true;
        }

        static bool TryResolveRootNodes(GLTFRoot gltf, out List<int> roots, out string error)
        {
            roots = null;
            error = null;

            if (gltf.Scene.HasValue)
            {
                if (gltf.Scenes == null || gltf.Scene.Value >= gltf.Scenes.Count)
                {
                    error = $"Declared scene index {gltf.Scene.Value} is outside [0,{gltf.Scenes?.Count ?? 0}).";
                    return false;
                }
                var scene = gltf.Scenes[gltf.Scene.Value];
                if (scene?.Nodes == null || scene.Nodes.Length == 0)
                {
                    roots = new List<int>();
                    return true;
                }
                roots = new List<int>(scene.Nodes);
                return true;
            }

            if (gltf.Nodes == null)
            {
                roots = new List<int>();
                return true;
            }

            var referenced = new HashSet<int>();
            foreach (var node in gltf.Nodes)
            {
                if (node?.Children == null) continue;
                foreach (int child in node.Children) referenced.Add(child);
            }

            roots = new List<int>();
            for (int i = 0; i < gltf.Nodes.Count; i++)
            {
                if (!referenced.Contains(i)) roots.Add(i);
            }
            return true;
        }

        static bool BuildNode(
            GLTFRoot gltf,
            int nodeIndex,
            Transform parent,
            byte[] binData,
            ImportResult result,
            HashSet<int> visited,
            HashSet<int> recursionStack,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();

            if (gltf.Nodes == null || nodeIndex < 0 || nodeIndex >= gltf.Nodes.Count)
            {
                Debug.LogError($"[AvatarIssue23] GLBImporter: node index {nodeIndex} out of range [0,{gltf.Nodes?.Count ?? 0}); aborting scene build.");
                return false;
            }

            if (recursionStack.Contains(nodeIndex))
            {
                Debug.LogError($"[AvatarIssue23] GLBImporter: cycle detected at node {nodeIndex}; aborting scene build.");
                return false;
            }

            if (!visited.Add(nodeIndex))
            {
                Debug.LogError($"[AvatarIssue23] GLBImporter: node {nodeIndex} referenced multiple times; only one parent allowed.");
                return false;
            }

            recursionStack.Add(nodeIndex);
            try
            {
                var node = gltf.Nodes[nodeIndex];
                if (node == null)
                {
                    Debug.LogError($"[AvatarIssue23] GLBImporter: node at index {nodeIndex} is null; aborting scene build.");
                    return false;
                }

                if (node.Matrix != null)
                {
                    if (node.Matrix.Length != 16)
                    {
                        Debug.LogError($"[AvatarIssue23] GLBImporter: node {nodeIndex} has matrix of length {node.Matrix.Length}; must be 16.");
                        return false;
                    }
                    if (node.Translation != null || node.Rotation != null || node.Scale != null)
                    {
                        Debug.LogError($"[AvatarIssue23] GLBImporter: node {nodeIndex} has both matrix and TRS; not allowed by glTF.");
                        return false;
                    }
                }

                if (node.Translation != null && node.Translation.Length != 3)
                {
                    Debug.LogError($"[AvatarIssue23] GLBImporter: node {nodeIndex} translation length must be 3.");
                    return false;
                }
                if (node.Rotation != null && node.Rotation.Length != 4)
                {
                    Debug.LogError($"[AvatarIssue23] GLBImporter: node {nodeIndex} rotation length must be 4.");
                    return false;
                }
                if (node.Scale != null && node.Scale.Length != 3)
                {
                    Debug.LogError($"[AvatarIssue23] GLBImporter: node {nodeIndex} scale length must be 3.");
                    return false;
                }

                int skin = node.Skin ?? -1;
                if (skin >= 0)
                {
                    Debug.LogError($"[AvatarIssue23] GLBImporter: node {nodeIndex} uses skin {skin}; skinned meshes are not supported.");
                    return false;
                }

                var go = new GameObject(string.IsNullOrEmpty(node.Name) ? $"Node_{nodeIndex}" : node.Name);
                go.transform.SetParent(parent, false);

                if (!ApplyNodeTransform(go.transform, node, out string transformError))
                {
                    Debug.LogError($"[AvatarIssue23] GLBImporter: node {nodeIndex} invalid transform: {transformError}");
                    return false;
                }

                int meshIdx = node.Mesh ?? -1;
                if (meshIdx >= 0)
                {
                    if (gltf.Meshes == null || meshIdx >= gltf.Meshes.Count)
                    {
                        Debug.LogError($"[AvatarIssue23] GLBImporter: node {nodeIndex} references mesh {meshIdx} outside [0,{gltf.Meshes?.Count ?? 0}); aborting.");
                        return false;
                    }
                    var mesh = gltf.Meshes[meshIdx];
                    if (mesh == null)
                    {
                        Debug.LogError($"[AvatarIssue23] GLBImporter: node {nodeIndex} references null mesh {meshIdx}; aborting.");
                        return false;
                    }

                    GameObject builtMesh = BuildMesh(gltf, mesh, go.transform, binData, result, ct);
                    if (builtMesh == null)
                    {
                        Debug.LogError($"[AvatarIssue23] GLBImporter: failed to build mesh {meshIdx} for node {nodeIndex}; aborting scene build.");
                        return false;
                    }
                }

                if (node.Children != null)
                {
                    foreach (int childIndex in node.Children)
                    {
                        if (!BuildNode(gltf, childIndex, go.transform, binData, result, visited, recursionStack, ct))
                            return false;
                    }
                }

                return true;
            }
            finally
            {
                recursionStack.Remove(nodeIndex);
            }
        }

        // -------------------------------------------------------------------------
        // Node transform
        // -------------------------------------------------------------------------

        static bool ApplyNodeTransform(Transform t, GLTFNode node, out string error)
        {
            error = null;

            if (node.Matrix != null && node.Matrix.Length == 16)
            {
                Matrix4x4 mGltf = GltfMatrixToUnity(node.Matrix);
                if (!IsFiniteMatrix(mGltf))
                {
                    error = "matrix contains NaN/Infinity.";
                    return false;
                }

                const float affineTolerance = 1e-6f;
                if (Mathf.Abs(mGltf.m30) > affineTolerance ||
                    Mathf.Abs(mGltf.m31) > affineTolerance ||
                    Mathf.Abs(mGltf.m32) > affineTolerance ||
                    Mathf.Abs(mGltf.m33 - 1f) > affineTolerance)
                {
                    error = "matrix has non-affine bottom row (projection); Unity Transform cannot represent it.";
                    return false;
                }

                Matrix4x4 mUnity = s_coordinateConversion * mGltf * s_coordinateConversion;

                if (!TryDecompose(mUnity, out Vector3 matrixPos, out Quaternion matrixRot, out Vector3 matrixScale))
                {
                    error = "matrix contains shear or a transform that Unity Transform cannot represent accurately.";
                    return false;
                }

                t.localPosition = matrixPos;
                t.localRotation = matrixRot;
                t.localScale = matrixScale;
                return true;
            }

            var translation = ReadVector3(node.Translation, Vector3.zero);
            if (!IsFiniteVec3(translation))
            {
                error = "translation contains non-finite values.";
                return false;
            }

            Quaternion rotation;
            if (!TryReadQuaternion(node.Rotation, out rotation, out string rotError))
            {
                error = rotError;
                return false;
            }

            var scale = ReadVector3(node.Scale, Vector3.one);
            if (!IsFiniteVec3(scale))
            {
                error = "scale contains non-finite values.";
                return false;
            }

            t.localPosition = new Vector3(translation.x, translation.y, -translation.z);
            t.localRotation = new Quaternion(-rotation.x, -rotation.y, rotation.z, rotation.w);
            t.localScale = scale;
            return true;
        }

        static Matrix4x4 GltfMatrixToUnity(float[] m)
        {
            var result = new Matrix4x4();
            for (int row = 0; row < 4; row++)
            {
                for (int column = 0; column < 4; column++)
                {
                    result[row, column] = m[column * 4 + row];
                }
            }
            return result;
        }

        static bool IsFiniteMatrix(Matrix4x4 m)
        {
            for (int row = 0; row < 4; row++)
            {
                for (int column = 0; column < 4; column++)
                {
                    float v = m[row, column];
                    if (float.IsNaN(v) || float.IsInfinity(v)) return false;
                }
            }
            return true;
        }

        static bool TryDecompose(Matrix4x4 m, out Vector3 position, out Quaternion rotation, out Vector3 scale)
        {
            position = m.GetColumn(3);
            rotation = m.rotation;
            scale = m.lossyScale;

            if (!IsFiniteVec3(position) || !IsFiniteQuat(rotation) || !IsFiniteVec3(scale))
            {
                position = Vector3.zero;
                rotation = Quaternion.identity;
                scale = Vector3.one;
                return false;
            }

            Matrix4x4 rebuilt = Matrix4x4.TRS(position, rotation, scale);

            float error = 0f;
            float magnitude = 0f;
            for (int row = 0; row < 4; row++)
            {
                for (int column = 0; column < 4; column++)
                {
                    float a = m[row, column];
                    float b = rebuilt[row, column];
                    error += Mathf.Abs(a - b);
                    magnitude += Mathf.Abs(a);
                }
            }

            float tolerance = 1e-4f * Mathf.Max(1f, magnitude);
            return error <= tolerance;
        }

        // -------------------------------------------------------------------------
        // Explicit finite-check helpers (avoid CS0121 overload ambiguity)
        // -------------------------------------------------------------------------

        static bool IsFiniteFloat(float f) => !float.IsNaN(f) && !float.IsInfinity(f);
        static bool IsFiniteVec2(Vector2 v) => IsFiniteFloat(v.x) && IsFiniteFloat(v.y);
        static bool IsFiniteVec3(Vector3 v) => IsFiniteFloat(v.x) && IsFiniteFloat(v.y) && IsFiniteFloat(v.z);
        static bool IsFiniteVec4(Vector4 v) => IsFiniteFloat(v.x) && IsFiniteFloat(v.y) && IsFiniteFloat(v.z) && IsFiniteFloat(v.w);
        static bool IsFiniteQuat(Quaternion q) => IsFiniteFloat(q.x) && IsFiniteFloat(q.y) && IsFiniteFloat(q.z) && IsFiniteFloat(q.w);

        static Vector3 ReadVector3(float[] v, Vector3 fallback = default)
        {
            if (v == null) return fallback;
            if (v.Length != 3) return fallback;
            var result = new Vector3(v[0], v[1], v[2]);
            if (!IsFiniteVec3(result)) return fallback;
            return result;
        }

        static bool TryReadQuaternion(float[] q, out Quaternion rotation, out string error)
        {
            error = null;
            rotation = Quaternion.identity;

            if (q == null) return true;
            if (q.Length != 4)
            {
                error = $"rotation array length must be 4, got {q.Length}.";
                return false;
            }

            var raw = new Quaternion(q[0], q[1], q[2], q[3]);
            if (!IsFiniteQuat(raw))
            {
                error = "rotation contains non-finite values.";
                return false;
            }

            float magSq = raw.x * raw.x + raw.y * raw.y + raw.z * raw.z + raw.w * raw.w;
            if (magSq < 1e-10f)
            {
                error = "rotation is zero-length or near-zero.";
                return false;
            }

            rotation = Quaternion.Normalize(raw);
            return true;
        }

        // -------------------------------------------------------------------------
        // Mesh building
        // -------------------------------------------------------------------------

        static GameObject BuildMesh(
            GLTFRoot gltf,
            GLTFMesh mesh,
            Transform parent,
            byte[] binData,
            ImportResult result,
            CancellationToken ct)
        {
            if (mesh?.Primitives == null || mesh.Primitives.Count == 0) return null;

            var meshRootGo = new GameObject(string.IsNullOrEmpty(mesh.Name) ? "MeshRoot" : mesh.Name);
            meshRootGo.transform.SetParent(parent, false);

            int validPrimitives = 0;
            int rejectedPrimitives = 0;

            for (int p = 0; p < mesh.Primitives.Count; p++)
            {
                ct.ThrowIfCancellationRequested();
                var prim = mesh.Primitives[p];
                if (prim == null) { rejectedPrimitives++; continue; }

                Shader shader = ResolveLitShader();
                if (shader == null)
                {
                    Debug.LogError("[AvatarIssue23] GLBImporter: no usable lit shader found; skipping primitive.");
                    rejectedPrimitives++;
                    continue;
                }

                var unityMesh = BuildPrimitiveMesh(gltf, prim, binData, result, ct);
                if (unityMesh == null) { rejectedPrimitives++; continue; }

                Material mat = BuildMaterial(gltf, prim, shader, binData, result, out string matError);
                if (mat == null)
                {
                    Debug.LogError($"[AvatarIssue23] GLBImporter: primitive {p} material invalid: {matError}. Rejecting primitive.");
                    result.Meshes.Remove(unityMesh);
                    SafeDestroy(unityMesh);
                    rejectedPrimitives++;
                    continue;
                }
                result.Materials.Add(mat);

                var primitiveGo = new GameObject($"Primitive_{p}");
                primitiveGo.transform.SetParent(meshRootGo.transform, false);

                var meshFilter = primitiveGo.AddComponent<MeshFilter>();
                meshFilter.sharedMesh = unityMesh;

                var meshRenderer = primitiveGo.AddComponent<MeshRenderer>();
                meshRenderer.sharedMaterial = mat;

                validPrimitives++;
            }

            if (validPrimitives == 0)
            {
                Debug.LogError($"[AvatarIssue23] GLBImporter: mesh '{mesh.Name}' had 0 valid primitives (rejected {rejectedPrimitives}); rejecting mesh.");
                SafeDestroy(meshRootGo);
                return null;
            }

            if (rejectedPrimitives > 0)
            {
                Debug.LogWarning($"[AvatarIssue23] GLBImporter: mesh '{mesh.Name}' imported with {validPrimitives} valid and {rejectedPrimitives} rejected primitive(s). Partial import.");
            }

            return meshRootGo;
        }

        static Shader ResolveLitShader()
        {
            Shader s = Shader.Find("Universal Render Pipeline/Lit");
            if (s != null) return s;
            s = Shader.Find("Standard");
            return s;
        }

        static Mesh BuildPrimitiveMesh(GLTFRoot gltf, GLTFMeshPrimitive prim, byte[] binData, ImportResult result, CancellationToken ct)
        {
            if (prim?.Attributes == null) return null;

            int positionIdx = prim.Attributes.POSITION ?? -1;
            if (positionIdx < 0)
            {
                Debug.LogWarning("[AvatarIssue23] GLBImporter: primitive has no POSITION; skipping.");
                return null;
            }

            int mode = prim.Mode ?? 4;
            if (mode != 4)
            {
                Debug.LogError($"[AvatarIssue23] GLBImporter: primitive mode {mode} not supported; only TRIANGLES (4).");
                return null;
            }

            var mesh = new Mesh { indexFormat = IndexFormat.UInt32 };
            result.Meshes.Add(mesh);

            Vector3[] vertices = ReadAccessorVector3(
                gltf, positionIdx, binData, GLTFAccessorKind.Position, ct);
            if (vertices == null || vertices.Length == 0)
            {
                Debug.LogWarning("[AvatarIssue23] GLBImporter: POSITION accessor invalid or empty; skipping primitive.");
                result.Meshes.Remove(mesh);
                SafeDestroy(mesh);
                return null;
            }

            if (vertices.Length > MaxVertexCount)
            {
                Debug.LogError($"[AvatarIssue23] GLBImporter: vertex count {vertices.Length} exceeds the maximum allowed ({MaxVertexCount}); rejecting primitive.");
                result.Meshes.Remove(mesh);
                SafeDestroy(mesh);
                return null;
            }

            for (int i = 0; i < vertices.Length; i++)
            {
                if ((i & (CancellationCheckInterval - 1)) == 0)
                    ct.ThrowIfCancellationRequested();

                if (!IsFiniteVec3(vertices[i]))
                {
                    Debug.LogError($"[AvatarIssue23] GLBImporter: invalid vertex at index {i}; rejecting primitive.");
                    result.Meshes.Remove(mesh);
                    SafeDestroy(mesh);
                    return null;
                }
                vertices[i].z = -vertices[i].z;
            }
            mesh.vertices = vertices;

            int normalIdx = prim.Attributes.NORMAL ?? -1;
            if (normalIdx >= 0)
            {
                var normals = ReadAccessorVector3(
                    gltf, normalIdx, binData, GLTFAccessorKind.Normal, ct);
                if (normals == null || normals.Length != vertices.Length)
                {
                    Debug.LogError($"[AvatarIssue23] GLBImporter: NORMAL accessor {normalIdx} is invalid or mismatched; rejecting primitive.");
                    result.Meshes.Remove(mesh);
                    SafeDestroy(mesh);
                    return null;
                }
                for (int i = 0; i < normals.Length; i++)
                {
                    if ((i & (CancellationCheckInterval - 1)) == 0)
                        ct.ThrowIfCancellationRequested();

                    if (!IsFiniteVec3(normals[i]))
                    {
                        Debug.LogError($"[AvatarIssue23] GLBImporter: invalid normal at index {i}; rejecting primitive.");
                        result.Meshes.Remove(mesh);
                        SafeDestroy(mesh);
                        return null;
                    }
                    normals[i].z = -normals[i].z;
                }
                mesh.normals = normals;
            }

            int uvIdx = prim.Attributes.TEXCOORD_0 ?? -1;
            if (uvIdx >= 0)
            {
                var uvs = ReadAccessorVector2(
                    gltf, uvIdx, binData, GLTFAccessorKind.TexCoord, ct);
                if (uvs == null || uvs.Length != vertices.Length)
                {
                    Debug.LogWarning($"[AvatarIssue23] GLBImporter: TEXCOORD_0 accessor {uvIdx} is invalid; skipping UVs.");
                }
                else
                {
                    bool uvValid = true;
                    for (int i = 0; i < uvs.Length; i++)
                    {
                        if ((i & (CancellationCheckInterval - 1)) == 0)
                            ct.ThrowIfCancellationRequested();

                        if (!IsFiniteVec2(uvs[i])) { uvValid = false; break; }
                    }
                    if (uvValid) mesh.uv = uvs;
                    else Debug.LogWarning($"[AvatarIssue23] GLBImporter: invalid UV at some index; skipping UVs.");
                }
            }

            int tangentIdx = prim.Attributes.TANGENT ?? -1;
            if (tangentIdx >= 0)
            {
                var tangents = ReadAccessorVector4(
                    gltf, tangentIdx, binData, GLTFAccessorKind.Tangent, ct);
                if (tangents == null || tangents.Length != vertices.Length)
                {
                    Debug.LogError($"[AvatarIssue23] GLBImporter: TANGENT accessor {tangentIdx} is invalid or mismatched; rejecting primitive.");
                    result.Meshes.Remove(mesh);
                    SafeDestroy(mesh);
                    return null;
                }
                for (int i = 0; i < tangents.Length; i++)
                {
                    if ((i & (CancellationCheckInterval - 1)) == 0)
                        ct.ThrowIfCancellationRequested();

                    if (!IsFiniteVec4(tangents[i]))
                    {
                        Debug.LogError($"[AvatarIssue23] GLBImporter: invalid tangent at index {i}; rejecting primitive.");
                        result.Meshes.Remove(mesh);
                        SafeDestroy(mesh);
                        return null;
                    }
                    tangents[i].z = -tangents[i].z;
                    tangents[i].w = -tangents[i].w;
                }
                mesh.tangents = tangents;
            }

            int indicesIdx = prim.Indices ?? -1;
            if (indicesIdx >= 0)
            {
                int[] indices = ReadAccessorIndices(gltf, indicesIdx, binData, vertices.Length, ct);
                if (indices == null || indices.Length == 0)
                {
                    Debug.LogError($"[AvatarIssue23] GLBImporter: declared index accessor {indicesIdx} is invalid; rejecting primitive.");
                    result.Meshes.Remove(mesh);
                    SafeDestroy(mesh);
                    return null;
                }
                if (indices.Length % 3 != 0)
                {
                    Debug.LogError($"[AvatarIssue23] GLBImporter: index count {indices.Length} is not a multiple of 3; rejecting primitive.");
                    result.Meshes.Remove(mesh);
                    SafeDestroy(mesh);
                    return null;
                }
                if (indices.Length > MaxIndexCount)
                {
                    Debug.LogError($"[AvatarIssue23] GLBImporter: index count {indices.Length} exceeds the maximum allowed ({MaxIndexCount}); rejecting primitive.");
                    result.Meshes.Remove(mesh);
                    SafeDestroy(mesh);
                    return null;
                }
                FlipTriangleWinding(indices, ct);
                mesh.triangles = indices;
            }
            else
            {
                if (vertices.Length % 3 != 0)
                {
                    Debug.LogError($"[AvatarIssue23] GLBImporter: no indices and vertex count {vertices.Length} is not a multiple of 3; rejecting primitive.");
                    result.Meshes.Remove(mesh);
                    SafeDestroy(mesh);
                    return null;
                }
                if (vertices.Length > MaxIndexCount)
                {
                    Debug.LogError($"[AvatarIssue23] GLBImporter: implicit index count {vertices.Length} exceeds the maximum allowed ({MaxIndexCount}); rejecting primitive.");
                    result.Meshes.Remove(mesh);
                    SafeDestroy(mesh);
                    return null;
                }
                var implicitIndices = new int[vertices.Length];
                for (int i = 0; i < implicitIndices.Length; i++)
                {
                    if ((i & (CancellationCheckInterval - 1)) == 0)
                        ct.ThrowIfCancellationRequested();
                    implicitIndices[i] = i;
                }
                FlipTriangleWinding(implicitIndices, ct);
                mesh.triangles = implicitIndices;
            }

            if (normalIdx < 0)
            {
                mesh.RecalculateNormals();
            }

            mesh.RecalculateBounds();
            return mesh;
        }

        static void FlipTriangleWinding(int[] indices, CancellationToken ct)
        {
            if (indices == null) return;
            int triCount = indices.Length / 3;
            for (int t = 0; t < triCount; t++)
            {
                if ((t & (CancellationCheckInterval - 1)) == 0)
                    ct.ThrowIfCancellationRequested();

                int a = t * 3;
                int tmp = indices[a];
                indices[a] = indices[a + 1];
                indices[a + 1] = tmp;
            }
        }

        static Material BuildMaterial(GLTFRoot gltf, GLTFMeshPrimitive prim, Shader shader, byte[] binData, ImportResult result, out string error)
        {
            error = null;

            int materialIdx = prim.Material ?? -1;

            if (materialIdx == -1)
                return new Material(shader);

            if (gltf.Materials == null || materialIdx >= gltf.Materials.Count)
            {
                error = $"Primitive references material {materialIdx} outside [0,{gltf.Materials?.Count ?? 0}).";
                return null;
            }

            var matDef = gltf.Materials[materialIdx];
            if (matDef == null)
            {
                error = $"Material at index {materialIdx} is null.";
                return null;
            }

            float[] baseColor = null;
            if (matDef.PbrMetallicRoughness?.BaseColorFactor != null)
            {
                if (matDef.PbrMetallicRoughness.BaseColorFactor.Length != 4)
                {
                    error = $"Material '{matDef.Name}' baseColorFactor must have exactly 4 components.";
                    return null;
                }
                for (int i = 0; i < 4; i++)
                {
                    float v = matDef.PbrMetallicRoughness.BaseColorFactor[i];
                    if (!IsFiniteFloat(v) || v < 0f || v > 1f)
                    {
                        error = $"Material '{matDef.Name}' baseColorFactor must be in [0,1].";
                        return null;
                    }
                }
                baseColor = matDef.PbrMetallicRoughness.BaseColorFactor;
            }

            if (matDef.EmissiveFactor != null)
            {
                if (matDef.EmissiveFactor.Length != 3)
                {
                    error = $"Material '{matDef.Name}' emissiveFactor must have exactly 3 components.";
                    return null;
                }
                for (int i = 0; i < 3; i++)
                {
                    float v = matDef.EmissiveFactor[i];
                    if (!IsFiniteFloat(v) || v < 0f)
                    {
                        error = $"Material '{matDef.Name}' emissiveFactor must be non-negative.";
                        return null;
                    }
                }
            }

            float metallic = matDef.PbrMetallicRoughness?.MetallicFactor ?? 1f;
            if (!IsFiniteFloat(metallic) || metallic < 0f || metallic > 1f)
            {
                error = $"Material '{matDef.Name}' metallicFactor must be in [0,1].";
                return null;
            }

            float roughness = matDef.PbrMetallicRoughness?.RoughnessFactor ?? 1f;
            if (!IsFiniteFloat(roughness) || roughness < 0f || roughness > 1f)
            {
                error = $"Material '{matDef.Name}' roughnessFactor must be in [0,1].";
                return null;
            }

            float alphaCutoff = matDef.AlphaCutoff ?? 0.5f;
            if (!IsFiniteFloat(alphaCutoff) || alphaCutoff < 0f)
            {
                error = $"Material '{matDef.Name}' alphaCutoff must be non-negative.";
                return null;
            }

            string alphaMode = matDef.AlphaMode ?? "OPAQUE";
            if (alphaMode != "OPAQUE" && alphaMode != "MASK" && alphaMode != "BLEND")
            {
                error = $"Material '{matDef.Name}' has unsupported alphaMode '{alphaMode}'.";
                return null;
            }

            Material mat = null;
            try
            {
                mat = new Material(shader);
                if (!string.IsNullOrEmpty(matDef.Name)) mat.name = matDef.Name;

                if (baseColor != null)
                    mat.color = new Color(baseColor[0], baseColor[1], baseColor[2], baseColor[3]);

                if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", metallic);

                float smoothness = 1f - roughness;
                if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", smoothness);
                if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", smoothness);

                if (matDef.EmissiveFactor != null)
                {
                    var emission = new Color(
                        matDef.EmissiveFactor[0], matDef.EmissiveFactor[1], matDef.EmissiveFactor[2]);
                    mat.EnableKeyword("_EMISSION");
                    if (mat.HasProperty("_EmissionColor")) mat.SetColor("_EmissionColor", emission);
                }

                // ---- texture slots -------------------------------------------------------
                // sRGB for color maps (baseColor, emissive); linear for data maps
                // (metallicRoughness, normal, occlusion). Image cache is per-import and
                // shared across primitives/meshes through the ImportResult-context cache
                // created by the caller chain.
                var imageCache = result.ImageBytesCache ?? (result.ImageBytesCache = new Dictionary<int, byte[]>());
                var textureCache = result.TextureInstanceCache ?? (result.TextureInstanceCache = new Dictionary<int, Texture2D>());

                GLTFTextureInfo baseColorTexture =
                    matDef.PbrMetallicRoughness?.BaseColorTexture ?? matDef.BaseColorTexture;

                Texture2D baseColorTex = ResolveTextureForSlot(gltf, baseColorTexture, binData, imageCache, textureCache, linear: false, result);
                if (baseColorTex != null)
                {
                    if (mat.HasProperty("_BaseMap")) mat.SetTexture("_BaseMap", baseColorTex);
                    if (mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", baseColorTex);
                }

                Texture2D mrTexture = ResolveTextureForSlot(gltf, matDef.PbrMetallicRoughness?.MetallicRoughnessTexture, binData, imageCache, textureCache, linear: true, result);
                if (mrTexture != null)
                {
                    Texture2D swizzled = SwizzleMetallicRoughness(mrTexture, matDef.Name, result);
                    if (swizzled != null)
                    {
                        if (mat.HasProperty("_MetallicGlossMap")) mat.SetTexture("_MetallicGlossMap", swizzled);
                        if (mat.HasProperty("_SpecGlossMap")) mat.SetTexture("_SpecGlossMap", swizzled);
                        // Channels drive metallic/smoothness; keep factor values as multipliers.
                        if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", 1f);
                        if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", 1f);
                        if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", 1f);
                    }
                }

                Texture2D normalTexture = ResolveTextureForSlot(gltf, matDef.NormalTexture, binData, imageCache, textureCache, linear: true, result);
                if (normalTexture != null)
                {
                    if (mat.HasProperty("_BumpMap")) mat.SetTexture("_BumpMap", normalTexture);
                    mat.EnableKeyword("_NORMALMAP");
                    float bumpScale = Mathf.Clamp(matDef.NormalTextureScale, 0f, 4f);
                    if (mat.HasProperty("_BumpScale")) mat.SetFloat("_BumpScale", bumpScale);
                }

                Texture2D occlusionTexture = ResolveTextureForSlot(gltf, matDef.OcclusionTexture, binData, imageCache, textureCache, linear: true, result);
                if (occlusionTexture != null)
                {
                    if (mat.HasProperty("_OcclusionMap")) mat.SetTexture("_OcclusionMap", occlusionTexture);
                    if (mat.HasProperty("_OcclusionStrength")) mat.SetFloat("_OcclusionStrength", Mathf.Clamp01(1f - Mathf.Clamp01(matDef.OcclusionTextureScale)));
                }

                Texture2D emissiveTexture = ResolveTextureForSlot(gltf, matDef.EmissiveTexture, binData, imageCache, textureCache, linear: false, result);
                if (emissiveTexture != null)
                {
                    mat.EnableKeyword("_EMISSION");
                    if (mat.HasProperty("_EmissionMap")) mat.SetTexture("_EmissionMap", emissiveTexture);
                }

                if (shader.name.StartsWith("Universal Render Pipeline/", StringComparison.Ordinal))
                    ConfigureUrpMaterial(mat, alphaMode, alphaCutoff, matDef.DoubleSided == true);
                else
                    ConfigureStandardMaterial(mat, alphaMode, alphaCutoff, matDef.DoubleSided == true);

                return mat;
            }
            catch (Exception ex)
            {
                if (mat != null) SafeDestroy(mat);
                error = $"Material '{matDef.Name}' construction failed: {ex.Message}";
                return null;
            }
        }

        // -------------------------------------------------------------------------
        // Textures (baseColor / metallicRoughness / normal / occlusion / emissive)
        // -------------------------------------------------------------------------

        /// <summary>
        /// Resolves one texture slot to a decoded Texture2D. Returns null (with a warning)
        /// when the slot has no texture, the image cannot be loaded, or the image is an
        /// unsupported external reference. The created texture is registered in the
        /// ImportResult so the caller's ownership model covers it.
        /// </summary>
        static Texture2D ResolveTextureForSlot(
            GLTFRoot gltf,
            GLTFTextureInfo info,
            byte[] binData,
            Dictionary<int, byte[]> imageCache,
            Dictionary<int, Texture2D> textureCache,
            bool linear,
            ImportResult result)
        {
            if (info == null || info.Index < 0) return null;
            if (gltf.Textures == null || info.Index >= gltf.Textures.Count) return null;

            var texture = gltf.Textures[info.Index];
            if (texture == null || texture.Source < 0 ||
                gltf.Images == null || texture.Source >= gltf.Images.Count)
                return null;

            // Cache key: image index * 2 + linear flag (the same image may be needed in
            // both color spaces for different slots).
            int cacheKey = texture.Source * 2 + (linear ? 1 : 0);
            if (textureCache.TryGetValue(cacheKey, out Texture2D cached) && cached != null)
                return cached;

            byte[] imageBytes = GetImageBytes(gltf, texture.Source, binData, imageCache);
            if (imageBytes == null)
            {
                Debug.LogWarning($"[AvatarIssue23] GLBImporter: image {texture.Source} (texture {info.Index}) could not be loaded; the slot will be untextured.");
                return null;
            }

            var sampler = texture.Sampler >= 0 && gltf.Samplers != null && texture.Sampler < gltf.Samplers.Count
                ? gltf.Samplers[texture.Sampler]
                : null;

            bool mipChain = sampler?.MinFilter == null || sampler.MinFilter.Value >= 9984;
            var decoded = new Texture2D(2, 2, TextureFormat.RGBA32, mipChain, linear);
            result.Textures.Add(decoded);
            if (!decoded.LoadImage(imageBytes, markNonReadable: false))
            {
                result.Textures.Remove(decoded);
                SafeDestroy(decoded);
                Debug.LogWarning($"[AvatarIssue23] GLBImporter: image {texture.Source} bytes could not be decoded (LoadImage failed); the slot will be untextured.");
                return null;
            }

            ApplySampler(decoded, sampler);
            textureCache[cacheKey] = decoded;
            return decoded;
        }

        /// <summary>Extracts encoded image bytes from the BIN chunk bufferView or a data: URI.</summary>
        static byte[] GetImageBytes(GLTFRoot gltf, int imageIndex, byte[] binData, Dictionary<int, byte[]> imageCache)
        {
            if (imageIndex < 0 || gltf.Images == null || imageIndex >= gltf.Images.Count) return null;
            var image = gltf.Images[imageIndex];
            if (image == null) return null;

            if (imageCache.TryGetValue(imageIndex, out byte[] cached))
                return cached;

            byte[] bytes = null;
            if (image.BufferView >= 0)
            {
                if (gltf.BufferViews == null || image.BufferView >= gltf.BufferViews.Count)
                {
                    Debug.LogWarning($"[AvatarIssue23] GLBImporter: image {imageIndex} bufferView {image.BufferView} is out of range.");
                    return null;
                }

                var view = gltf.BufferViews[image.BufferView];
                if (view == null || view.Buffer == null || view.Buffer.Value != 0 ||
                    view.ByteOffset == null || view.ByteLength == null)
                {
                    Debug.LogWarning($"[AvatarIssue23] GLBImporter: image {imageIndex} bufferView is invalid (buffer {view?.Buffer}, offset {view?.ByteOffset}, length {view?.ByteLength}).");
                    return null;
                }

                int start = view.ByteOffset.Value;
                int length = view.ByteLength.Value;
                if (binData == null || start < 0 || length < 0 || start + length > binData.Length)
                {
                    Debug.LogWarning($"[AvatarIssue23] GLBImporter: image {imageIndex} bufferView range [{start},{start + length}) exceeds the BIN chunk ({binData?.Length ?? 0} bytes).");
                    return null;
                }

                bytes = new byte[length];
                Buffer.BlockCopy(binData, start, bytes, 0, length);
            }
            else if (!string.IsNullOrEmpty(image.Uri))
            {
                if (image.Uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                    bytes = TryDecodeDataUri(image.Uri, imageIndex);
                else
                    Debug.LogWarning($"[AvatarIssue23] GLBImporter: image {imageIndex} references external URI '{image.Uri}'; external images are not supported inside GLB (the slot will be untextured).");
            }

            if (bytes != null) imageCache[imageIndex] = bytes;
            return bytes;
        }

        static byte[] TryDecodeDataUri(string uri, int imageIndex)
        {
            // data:[<mediatype>][;base64],<data>
            int comma = uri.IndexOf(',');
            if (comma < 0)
            {
                Debug.LogWarning($"[AvatarIssue23] GLBImporter: image {imageIndex} data URI has no data section.");
                return null;
            }

            string header = uri.Substring(0, comma);
            string payload = uri.Substring(comma + 1);
            if (!header.Contains(";base64", StringComparison.OrdinalIgnoreCase))
            {
                Debug.LogWarning($"[AvatarIssue23] GLBImporter: image {imageIndex} data URI is not base64 (unsupported).");
                return null;
            }

            try
            {
                return Convert.FromBase64String(payload);
            }
            catch (FormatException ex)
            {
                Debug.LogWarning($"[AvatarIssue23] GLBImporter: image {imageIndex} data URI base64 decode failed: {ex.Message}");
                return null;
            }
        }

        static void ApplySampler(Texture2D texture, GLTFSampler sampler)
        {
            if (texture == null) return;
            if (sampler == null) return;

            texture.wrapModeU = MapWrapMode(sampler.WrapS);
            texture.wrapModeV = MapWrapMode(sampler.WrapT);
            texture.filterMode = MapFilterMode(sampler.MagFilter, sampler.MinFilter);
        }

        static TextureWrapMode MapWrapMode(int? wrap)
        {
            if (wrap == null) return TextureWrapMode.Repeat;
            switch (wrap.Value)
            {
                case 33071: return TextureWrapMode.Clamp;
                case 33648: return TextureWrapMode.Mirror;
                case 10497: return TextureWrapMode.Repeat;
                default:
                    Debug.LogWarning($"[AvatarIssue23] GLBImporter: unknown sampler wrap mode {wrap.Value}; using Repeat.");
                    return TextureWrapMode.Repeat;
            }
        }

        static FilterMode MapFilterMode(int? mag, int? min)
        {
            bool nearest =
                (mag == 9728) ||
                (min == 9728) ||
                (min == 9984) ||   // NEAREST_MIPMAP_NEAREST
                (min == 9986);     // LINEAR_MIPMAP_NEAREST
            return nearest ? FilterMode.Point : FilterMode.Bilinear;
        }

        /// <summary>
        /// glTF metallicRoughness textures store G=roughness, B=metallic (R often occlusion).
        /// Unity's metallic workflow expects R=metallic, A=smoothness (1 - roughness).
        /// The source texture is re-encoded in place (kept readable via markNonReadable:false).
        /// Large maps (over MaxSwizzleDimension) are skipped with an explicit warning: the
        /// material keeps its factor values instead of an incorrect channel mapping.
        /// </summary>
        const int MaxSwizzleDimension = 2048;

        static Texture2D SwizzleMetallicRoughness(Texture2D source, string materialName, ImportResult result)
        {
            if (source == null) return null;
            if (source.width > MaxSwizzleDimension || source.height > MaxSwizzleDimension)
            {
                Debug.LogWarning($"[AvatarIssue23] GLBImporter: material '{materialName}' metallicRoughness texture is {source.width}x{source.height} (cap {MaxSwizzleDimension} for channel swizzle); using factor-only metallic/smoothness.");
                return null;
            }

            try
            {
                Color[] pixels = source.GetPixels();
                for (int i = 0; i < pixels.Length; i++)
                {
                    Color c = pixels[i];
                    float metallic = c.b;
                    float smoothness = 1f - c.g;
                    pixels[i] = new Color(metallic, metallic, metallic, smoothness);
                }
                source.SetPixels(pixels);
                source.Apply(updateMipmaps: true, makeNoLongerReadable: false);
                return source;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[AvatarIssue23] GLBImporter: metallicRoughness swizzle failed for material '{materialName}': {ex.Message}; using factor-only metallic/smoothness.");
                return null;
            }
        }

        static void ConfigureUrpMaterial(Material mat, string alphaMode, float alphaCutoff, bool doubleSided)
        {
            if (alphaMode == "MASK")
            {
                mat.SetFloat("_Surface", 0f);
                mat.SetFloat("_AlphaClip", 1f);
                if (mat.HasProperty("_Cutoff")) mat.SetFloat("_Cutoff", alphaCutoff);
                mat.EnableKeyword("_ALPHATEST_ON");
                mat.SetOverrideTag("RenderType", "TransparentCutout");
                mat.renderQueue = (int)RenderQueue.AlphaTest;
            }
            else if (alphaMode == "BLEND")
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
            else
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

            if (doubleSided)
            {
                if (mat.HasProperty("_Cull")) mat.SetFloat("_Cull", (float)CullMode.Off);
            }
        }

        static void ConfigureStandardMaterial(Material mat, string alphaMode, float alphaCutoff, bool doubleSided)
        {
            if (alphaMode == "MASK")
            {
                mat.SetFloat("_Mode", 1f);
                mat.SetOverrideTag("RenderType", "TransparentCutout");
                mat.SetInt("_SrcBlend", (int)BlendMode.One);
                mat.SetInt("_DstBlend", (int)BlendMode.Zero);
                mat.SetInt("_ZWrite", 1);
                mat.EnableKeyword("_ALPHATEST_ON");
                mat.DisableKeyword("_ALPHABLEND_ON");
                mat.DisableKeyword("_ALPHAPREMULTIPLY_ON");
                if (mat.HasProperty("_Cutoff")) mat.SetFloat("_Cutoff", alphaCutoff);
                mat.renderQueue = (int)RenderQueue.AlphaTest;
            }
            else if (alphaMode == "BLEND")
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
            else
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

            if (doubleSided)
            {
                if (mat.HasProperty("_Cull")) mat.SetFloat("_Cull", (float)CullMode.Off);
            }
        }

        // -------------------------------------------------------------------------
        // Attribute type + component type validation
        // -------------------------------------------------------------------------

        enum GLTFAccessorKind { Position, Normal, TexCoord, Tangent, Indices }

        static bool IsTypeAllowed(GLTFAccessorKind kind, string type)
        {
            switch (kind)
            {
                case GLTFAccessorKind.Position: return type == "VEC3";
                case GLTFAccessorKind.Normal: return type == "VEC3";
                case GLTFAccessorKind.Tangent: return type == "VEC4";
                case GLTFAccessorKind.TexCoord: return type == "VEC2";
                case GLTFAccessorKind.Indices: return type == "SCALAR";
                default: return false;
            }
        }

        static bool IsComponentTypeAllowed(GLTFAccessorKind kind, int componentType, bool normalized)
        {
            switch (kind)
            {
                case GLTFAccessorKind.Position:
                    return componentType == 5126 && !normalized;

                case GLTFAccessorKind.Normal:
                case GLTFAccessorKind.Tangent:
                    if (componentType == 5126) return !normalized;
                    if (!normalized) return false;
                    return componentType == 5120 || componentType == 5122;

                case GLTFAccessorKind.TexCoord:
                    if (componentType == 5126) return !normalized;
                    if (!normalized) return false;
                    return componentType == 5121 || componentType == 5123;

                case GLTFAccessorKind.Indices:
                    if (normalized) return false;
                    return componentType == 5121 || componentType == 5123 || componentType == 5125;

                default:
                    return false;
            }
        }

        // -------------------------------------------------------------------------
        // Accessor readers
        // -------------------------------------------------------------------------

        static Vector3[] ReadAccessorVector3(GLTFRoot gltf, int accessorIndex, byte[] binData, GLTFAccessorKind kind, CancellationToken ct)
        {
            if (!TryResolveAccessor(gltf, accessorIndex, binData, kind, out GLTFAccessor accessor, out int baseOffset, out int stride))
                return null;

            int count = accessor.Count ?? 0;
            var result = new Vector3[count];
            int compType = accessor.ComponentType ?? 0;
            bool normalized = accessor.Normalized ?? false;

            for (int i = 0; i < count; i++)
            {
                if ((i & (CancellationCheckInterval - 1)) == 0)
                    ct.ThrowIfCancellationRequested();

                int pos = baseOffset + i * stride;
                switch (compType)
                {
                    case 5126:
                        result[i] = new Vector3(
                            BitConverter.ToSingle(binData, pos),
                            BitConverter.ToSingle(binData, pos + 4),
                            BitConverter.ToSingle(binData, pos + 8));
                        break;
                    case 5123:
                        result[i] = new Vector3(
                            DecodeUnsignedShort(binData, pos, normalized),
                            DecodeUnsignedShort(binData, pos + 2, normalized),
                            DecodeUnsignedShort(binData, pos + 4, normalized));
                        break;
                    case 5122:
                        result[i] = new Vector3(
                            DecodeSignedShort(binData, pos, normalized),
                            DecodeSignedShort(binData, pos + 2, normalized),
                            DecodeSignedShort(binData, pos + 4, normalized));
                        break;
                    case 5121:
                        result[i] = new Vector3(
                            DecodeUnsignedByte(binData[pos], normalized),
                            DecodeUnsignedByte(binData[pos + 1], normalized),
                            DecodeUnsignedByte(binData[pos + 2], normalized));
                        break;
                    case 5120:
                        result[i] = new Vector3(
                            DecodeSignedByte(binData[pos], normalized),
                            DecodeSignedByte(binData[pos + 1], normalized),
                            DecodeSignedByte(binData[pos + 2], normalized));
                        break;
                    default:
                        Debug.LogError($"[AvatarIssue23] GLBImporter: unsupported componentType {compType} for VEC3.");
                        return null;
                }
            }
            return result;
        }

        static Vector2[] ReadAccessorVector2(GLTFRoot gltf, int accessorIndex, byte[] binData, GLTFAccessorKind kind, CancellationToken ct)
        {
            if (!TryResolveAccessor(gltf, accessorIndex, binData, kind, out GLTFAccessor accessor, out int baseOffset, out int stride))
                return null;

            int count = accessor.Count ?? 0;
            var result = new Vector2[count];
            int compType = accessor.ComponentType ?? 0;
            bool normalized = accessor.Normalized ?? false;

            for (int i = 0; i < count; i++)
            {
                if ((i & (CancellationCheckInterval - 1)) == 0)
                    ct.ThrowIfCancellationRequested();

                int pos = baseOffset + i * stride;
                switch (compType)
                {
                    case 5126:
                        result[i] = new Vector2(
                            BitConverter.ToSingle(binData, pos),
                            BitConverter.ToSingle(binData, pos + 4));
                        break;
                    case 5123:
                        result[i] = new Vector2(
                            DecodeUnsignedShort(binData, pos, normalized),
                            DecodeUnsignedShort(binData, pos + 2, normalized));
                        break;
                    case 5122:
                        result[i] = new Vector2(
                            DecodeSignedShort(binData, pos, normalized),
                            DecodeSignedShort(binData, pos + 2, normalized));
                        break;
                    case 5121:
                        result[i] = new Vector2(
                            DecodeUnsignedByte(binData[pos], normalized),
                            DecodeUnsignedByte(binData[pos + 1], normalized));
                        break;
                    case 5120:
                        result[i] = new Vector2(
                            DecodeSignedByte(binData[pos], normalized),
                            DecodeSignedByte(binData[pos + 1], normalized));
                        break;
                    default:
                        Debug.LogError($"[AvatarIssue23] GLBImporter: unsupported componentType {compType} for VEC2.");
                        return null;
                }
            }
            return result;
        }

        static Vector4[] ReadAccessorVector4(GLTFRoot gltf, int accessorIndex, byte[] binData, GLTFAccessorKind kind, CancellationToken ct)
        {
            if (!TryResolveAccessor(gltf, accessorIndex, binData, kind, out GLTFAccessor accessor, out int baseOffset, out int stride))
                return null;

            int count = accessor.Count ?? 0;
            var result = new Vector4[count];
            int compType = accessor.ComponentType ?? 0;
            bool normalized = accessor.Normalized ?? false;

            for (int i = 0; i < count; i++)
            {
                if ((i & (CancellationCheckInterval - 1)) == 0)
                    ct.ThrowIfCancellationRequested();

                int pos = baseOffset + i * stride;
                switch (compType)
                {
                    case 5126:
                        result[i] = new Vector4(
                            BitConverter.ToSingle(binData, pos),
                            BitConverter.ToSingle(binData, pos + 4),
                            BitConverter.ToSingle(binData, pos + 8),
                            BitConverter.ToSingle(binData, pos + 12));
                        break;
                    case 5123:
                        result[i] = new Vector4(
                            DecodeUnsignedShort(binData, pos, normalized),
                            DecodeUnsignedShort(binData, pos + 2, normalized),
                            DecodeUnsignedShort(binData, pos + 4, normalized),
                            DecodeUnsignedShort(binData, pos + 6, normalized));
                        break;
                    case 5122:
                        result[i] = new Vector4(
                            DecodeSignedShort(binData, pos, normalized),
                            DecodeSignedShort(binData, pos + 2, normalized),
                            DecodeSignedShort(binData, pos + 4, normalized),
                            DecodeSignedShort(binData, pos + 6, normalized));
                        break;
                    case 5121:
                        result[i] = new Vector4(
                            DecodeUnsignedByte(binData[pos], normalized),
                            DecodeUnsignedByte(binData[pos + 1], normalized),
                            DecodeUnsignedByte(binData[pos + 2], normalized),
                            DecodeUnsignedByte(binData[pos + 3], normalized));
                        break;
                    case 5120:
                        result[i] = new Vector4(
                            DecodeSignedByte(binData[pos], normalized),
                            DecodeSignedByte(binData[pos + 1], normalized),
                            DecodeSignedByte(binData[pos + 2], normalized),
                            DecodeSignedByte(binData[pos + 3], normalized));
                        break;
                    default:
                        Debug.LogError($"[AvatarIssue23] GLBImporter: unsupported componentType {compType} for VEC4.");
                        return null;
                }
            }
            return result;
        }

        static int[] ReadAccessorIndices(GLTFRoot gltf, int accessorIndex, byte[] binData, int vertexCount, CancellationToken ct)
        {
            if (!TryResolveAccessor(gltf, accessorIndex, binData, GLTFAccessorKind.Indices, out GLTFAccessor accessor, out int baseOffset, out int stride))
                return null;

            int count = accessor.Count ?? 0;
            var result = new int[count];
            int compType = accessor.ComponentType ?? 0;

            for (int i = 0; i < count; i++)
            {
                if ((i & (CancellationCheckInterval - 1)) == 0)
                    ct.ThrowIfCancellationRequested();

                int pos = baseOffset + i * stride;
                int value;
                if (compType == 5125)
                {
                    uint raw = BitConverter.ToUInt32(binData, pos);
                    if (raw >= (uint)vertexCount)
                    {
                        Debug.LogError($"[AvatarIssue23] GLBImporter: uint32 index {raw} out of range [0,{vertexCount}); rejecting primitive.");
                        return null;
                    }
                    value = (int)raw;
                }
                else if (compType == 5123)
                {
                    int raw = BitConverter.ToUInt16(binData, pos);
                    if (raw >= vertexCount) { Debug.LogError($"[AvatarIssue23] GLBImporter: uint16 index {raw} out of range."); return null; }
                    value = raw;
                }
                else if (compType == 5121)
                {
                    int raw = binData[pos];
                    if (raw >= vertexCount) { Debug.LogError($"[AvatarIssue23] GLBImporter: uint8 index {raw} out of range."); return null; }
                    value = raw;
                }
                else
                {
                    Debug.LogError($"[AvatarIssue23] GLBImporter: unsupported componentType {compType} for indices.");
                    return null;
                }
                result[i] = value;
            }
            return result;
        }

        static float DecodeUnsignedByte(byte value, bool normalized)
            => normalized ? value / 255f : value;

        static float DecodeSignedByte(byte rawByte, bool normalized)
        {
            if (!normalized) return (sbyte)rawByte;
            float v = (sbyte)rawByte / 127f;
            return Mathf.Clamp(v, -1f, 1f);
        }

        static float DecodeUnsignedShort(byte[] data, int offset, bool normalized)
        {
            ushort v = BitConverter.ToUInt16(data, offset);
            return normalized ? v / 65535f : v;
        }

        static float DecodeSignedShort(byte[] data, int offset, bool normalized)
        {
            short v = BitConverter.ToInt16(data, offset);
            if (!normalized) return v;
            return Mathf.Clamp(v / 32767f, -1f, 1f);
        }

        // -------------------------------------------------------------------------
        // Accessor validation
        // -------------------------------------------------------------------------

        static bool TryResolveAccessor(
            GLTFRoot gltf,
            int accessorIndex,
            byte[] binData,
            GLTFAccessorKind kind,
            out GLTFAccessor accessor,
            out int baseOffset,
            out int stride)
        {
            accessor = null;
            baseOffset = 0;
            stride = 0;

            if (gltf.Accessors == null || accessorIndex < 0 || accessorIndex >= gltf.Accessors.Count)
                return false;

            accessor = gltf.Accessors[accessorIndex];
            if (accessor == null) return false;

            if (accessor.HasSparse)
            {
                Debug.LogError($"[AvatarIssue23] GLBImporter: accessor {accessorIndex} uses sparse; sparse accessors are not supported.");
                return false;
            }

            int bvIndex = accessor.BufferView ?? -1;
            if (bvIndex < 0)
            {
                Debug.LogError($"[AvatarIssue23] GLBImporter: accessor {accessorIndex} has no bufferView; constant-zero accessors are not supported.");
                return false;
            }
            int count = accessor.Count ?? 0;
            if (count <= 0) return false;

            // Cap vertex/index counts before any array allocation.
            int kindCap = (kind == GLTFAccessorKind.Indices) ? MaxIndexCount : MaxVertexCount;
            if (count > kindCap)
            {
                Debug.LogError($"[AvatarIssue23] GLBImporter: accessor {accessorIndex} count {count} exceeds the maximum allowed ({kindCap}) for {kind}.");
                return false;
            }

            int compType = accessor.ComponentType ?? 0;
            bool normalized = accessor.Normalized ?? false;
            string type = accessor.Type;

            if (!IsTypeAllowed(kind, type))
            {
                Debug.LogError($"[AvatarIssue23] GLBImporter: accessor {accessorIndex} type '{type}' not allowed for {kind}.");
                return false;
            }

            if (!IsComponentTypeAllowed(kind, compType, normalized))
            {
                Debug.LogError($"[AvatarIssue23] GLBImporter: accessor {accessorIndex} componentType {compType} (normalized={normalized}) not allowed for {kind}.");
                return false;
            }

            if (gltf.BufferViews == null || bvIndex >= gltf.BufferViews.Count) return false;
            var bv = gltf.BufferViews[bvIndex];
            if (bv == null) return false;

            int bvBuffer = bv.Buffer ?? -1;
            if (bvBuffer != 0) return false;

            int bvByteOffset = bv.ByteOffset ?? 0;
            int bvByteLength = bv.ByteLength ?? 0;
            int bvByteStride = bv.ByteStride ?? 0;

            if (bvByteStride < 0)
            {
                Debug.LogError($"[AvatarIssue23] GLBImporter: bufferView {bvIndex} has negative byteStride {bvByteStride}.");
                return false;
            }

            if (kind == GLTFAccessorKind.Indices && bvByteStride != 0)
            {
                Debug.LogError($"[AvatarIssue23] GLBImporter: index accessor {accessorIndex} must not have byteStride.");
                return false;
            }

            if (binData == null || bvByteOffset < 0 || bvByteLength < 0) return false;

            long bvStart = bvByteOffset;
            long bvEnd = bvStart + (long)bvByteLength;
            if (bvEnd > binData.Length) return false;

            int compSize = GetComponentSize(compType);
            int components = ComponentsPerType(type);
            if (compSize <= 0 || components <= 0) return false;

            long elementSize = (long)compSize * components;
            long effectiveStride = bvByteStride > 0 ? bvByteStride : elementSize;

            if (effectiveStride < elementSize) return false;
            if (effectiveStride % compSize != 0) return false;

            if (bvByteStride > 0 && kind != GLTFAccessorKind.Indices)
            {
                if (bvByteStride < 4 || bvByteStride > 252) return false;
                if (bvByteStride % 4 != 0) return false;
            }

            int accessorByteOffset = accessor.ByteOffset ?? 0;
            if (accessorByteOffset < 0) return false;
            if (accessorByteOffset % compSize != 0) return false;

            long absoluteFirstElement = bvStart + accessorByteOffset;
            if (absoluteFirstElement % compSize != 0)
            {
                Debug.LogError($"[AvatarIssue23] GLBImporter: accessor {accessorIndex} absolute offset {absoluteFirstElement} not aligned to component size {compSize}.");
                return false;
            }

            if (kind != GLTFAccessorKind.Indices && absoluteFirstElement % 4 != 0)
            {
                Debug.LogError($"[AvatarIssue23] GLBImporter: vertex attribute accessor {accessorIndex} is not 4-byte aligned (offset {absoluteFirstElement}).");
                return false;
            }

            if (accessorByteOffset + elementSize > bvByteLength) return false;

            if (absoluteFirstElement < 0 || absoluteFirstElement + elementSize > binData.Length)
                return false;

            long lastElementOffset = accessorByteOffset + (long)(count - 1) * effectiveStride;
            if (lastElementOffset + elementSize > bvByteLength) return false;
            if (bvStart + lastElementOffset + elementSize > binData.Length) return false;

            baseOffset = (int)absoluteFirstElement;
            stride = (int)effectiveStride;
            return true;
        }

        static int ComponentsPerType(string type)
        {
            switch (type)
            {
                case "SCALAR": return 1;
                case "VEC2": return 2;
                case "VEC3": return 3;
                case "VEC4": return 4;
                default: return 0;
            }
        }

        static int GetComponentSize(int componentType)
        {
            switch (componentType)
            {
                case 5120: return 1;
                case 5121: return 1;
                case 5122: return 2;
                case 5123: return 2;
                case 5125: return 4;
                case 5126: return 4;
                default: return 0;
            }
        }

        // -------------------------------------------------------------------------
        // Helpers
        // -------------------------------------------------------------------------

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
            catch (Exception ex) { Debug.LogWarning($"[AvatarIssue23] GlbImporter SafeDestroy failed: {ex.Message}"); }
        }
    }
}