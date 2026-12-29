using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace Network_A.Avatar
{
    /// <summary>
    /// Extracts and classifies downloaded avatar archives (ZIP).
    ///
    /// Real Meta3D products verified live (2026-11): the /v1/avatars/{id}/download endpoint
    /// returns ZIP archives containing a binary FBX model plus JPG/PNG textures
    /// (0 of 60 sampled products contained a GLB; GLB support is kept for future assets).
    ///
    /// Safety: entry-count, per-entry and total uncompressed-size caps; entry-name
    /// sanitization (no absolute paths, no "..", no drive letters, no NUL); extraction
    /// into a fresh temp directory owned by the caller (cleaned up by AvatarApplyService).
    /// </summary>
    public static class AvatarArchiveService
    {
        const int MaxEntries = 2048;
        const long MaxEntryUncompressed = 256 * 1024 * 1024; // 256 MB
        const long MaxTotalUncompressed = 512 * 1024 * 1024; // 512 MB

        public class ArchiveInspection
        {
            public bool Success;
            public string Error;
            public string ExtractDir;      // caller must clean up (AvatarArchiveService.CleanUp)
            public string GlbPath;         // extracted .glb (preferred import path when present)
            public string GltfPath;        // extracted .gltf (NOT importable: external resources; reported)
            public string FbxPath;         // extracted .fbx (smallest, or the only one)
            public int FbxCount;
            public int GlbCount;
            public int GltfCount;
            public int TextureCount;
            public List<string> ExtractedFiles = new List<string>();
        }

        public static async Task<ArchiveInspection> ExtractAsync(string zipPath, string productId, CancellationToken ct)
        {
            var inspection = new ArchiveInspection();

            if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath))
            {
                inspection.Error = $"Archive not found: {zipPath}";
                return inspection;
            }

            string extractDir = Path.Combine(Application.temporaryCachePath,
                $"AvatarArchive_{SanitizeId(productId)}_{Guid.NewGuid():N}");
            inspection.ExtractDir = extractDir;

            ZipArchive archive = null;
            FileStream sourceStream = null;
            try
            {
                Directory.CreateDirectory(extractDir);

                // The stream is created separately so a failed ZipArchive constructor
                // (e.g. garbage bytes) cannot leak the file handle: when the constructor
                // throws, `archive` stays null and the finally block disposes the stream.
                sourceStream = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                archive = new ZipArchive(sourceStream, ZipArchiveMode.Read, leaveOpen: false);
                sourceStream = null; // ownership transferred (leaveOpen: false)

                if (archive.Entries.Count > MaxEntries)
                {
                    inspection.Error = $"Archive contains {archive.Entries.Count} entries; exceeds the cap ({MaxEntries}).";
                    return inspection;
                }

                long totalUncompressed = 0;

                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    ct.ThrowIfCancellationRequested();

                    string relative = SanitizeEntryName(entry.FullName);
                    if (relative == null) continue; // directory entry or unsafe name: skip

                    if (entry.Length > MaxEntryUncompressed)
                    {
                        inspection.Error = $"Archive entry '{relative}' is {entry.Length} bytes; exceeds the per-entry cap ({MaxEntryUncompressed}).";
                        return inspection;
                    }

                    totalUncompressed += entry.Length;
                    if (totalUncompressed > MaxTotalUncompressed)
                    {
                        inspection.Error = $"Archive total uncompressed size exceeds the cap ({MaxTotalUncompressed} bytes).";
                        return inspection;
                    }

                    string targetPath = Path.Combine(extractDir, relative);
                    string targetDir = Path.GetDirectoryName(targetPath);
                    if (!string.IsNullOrEmpty(targetDir) && !Directory.Exists(targetDir))
                        Directory.CreateDirectory(targetDir);

                    ExtractEntry(entry, targetPath);
                    inspection.ExtractedFiles.Add(targetPath);

                    string lower = relative.ToLowerInvariant();
                    if (lower.EndsWith(".glb")) inspection.GlbCount++;
                    else if (lower.EndsWith(".gltf")) inspection.GltfCount++;
                    else if (lower.EndsWith(".fbx")) inspection.FbxCount++;
                    else if (lower.EndsWith(".jpg") || lower.EndsWith(".jpeg") || lower.EndsWith(".png") ||
                             lower.EndsWith(".tga") || lower.EndsWith(".bmp")) inspection.TextureCount++;
                }

                // Classification.
                inspection.GlbPath = inspection.ExtractedFiles
                    .Where(f => f.EndsWith(".glb", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(FileSizeOf)           // largest GLB wins (skip thumbnails)
                    .FirstOrDefault();
                inspection.GltfPath = inspection.ExtractedFiles
                    .Where(f => f.EndsWith(".gltf", StringComparison.OrdinalIgnoreCase))
                    .FirstOrDefault();
                inspection.FbxPath = inspection.ExtractedFiles
                    .Where(f => f.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(FileSizeOf)                     // smallest FBX wins (runtime budget)
                    .FirstOrDefault();

                if (inspection.GlbPath == null && inspection.FbxPath == null)
                {
                    inspection.Error = inspection.GltfCount > 0
                        ? "Archive contains only a .gltf with external resources (not importable at runtime); no .glb or .fbx found."
                        : "Archive contains no importable model (.glb or .fbx).";
                    return inspection;
                }

                inspection.Success = true;
                Debug.Log($"[AvatarIssue23] ArchiveService: extracted {inspection.ExtractedFiles.Count} file(s) " +
                          $"(glb={inspection.GlbCount}, fbx={inspection.FbxCount}, gltf={inspection.GltfCount}, textures={inspection.TextureCount}) " +
                          $"for productId={productId} into {extractDir}");
                return inspection;
            }
            catch (OperationCanceledException) { throw; }
            catch (InvalidDataException ex)
            {
                inspection.Error = "Archive is not a valid ZIP: " + ex.Message;
                return inspection;
            }
            catch (Exception ex)
            {
                inspection.Error = "Archive extraction failed: " + ex.Message;
                return inspection;
            }
            finally
            {
                if (archive != null) archive.Dispose();
                else sourceStream?.Dispose(); // constructor threw before taking ownership
            }
        }

        public static void CleanUp(ArchiveInspection inspection)
        {
            if (inspection == null || string.IsNullOrEmpty(inspection.ExtractDir)) return;
            try
            {
                if (Directory.Exists(inspection.ExtractDir))
                    Directory.Delete(inspection.ExtractDir, recursive: true);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[AvatarIssue23] ArchiveService: failed to delete extract dir '{inspection.ExtractDir}': {ex.Message}");
            }
        }

        static void ExtractEntry(ZipArchiveEntry entry, string targetPath)
        {
            using (Stream source = entry.Open())
            using (Stream target = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                byte[] buffer = new byte[65536];
                while (true)
                {
                    int read = source.Read(buffer, 0, buffer.Length);
                    if (read <= 0) break;
                    target.Write(buffer, 0, read);
                }
            }
        }

        /// <summary>Rejects unsafe entry names; returns a relative normalized path or null.</summary>
        static string SanitizeEntryName(string entryName)
        {
            if (string.IsNullOrEmpty(entryName)) return null;
            if (entryName.EndsWith("/", StringComparison.Ordinal) || entryName.EndsWith("\\", StringComparison.Ordinal))
                return null; // directory entry

            string normalized = entryName.Replace('\\', '/');
            if (normalized.Contains("\0")) return null;
            if (Path.IsPathRooted(normalized) || normalized.StartsWith("/", StringComparison.Ordinal)) return null;
            if (normalized.Contains(':')) return null; // drive letters (Windows)

            string[] parts = normalized.Split('/');
            foreach (string part in parts)
            {
                if (part.Length == 0) continue;
                if (part == "." || part == "..") return null;
            }

            return normalized;
        }

        static string SanitizeId(string productId)
        {
            if (string.IsNullOrEmpty(productId)) return "unknown";
            var sb = new System.Text.StringBuilder(productId.Length);
            foreach (char c in productId)
                sb.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_');
            string s = sb.ToString();
            return s.Length > 64 ? s.Substring(0, 64) : s;
        }

        static long FileSizeOf(string path)
        {
            try { return new FileInfo(path).Length; }
            catch { return 0; }
        }
    }
}
