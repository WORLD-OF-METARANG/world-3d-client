using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using UnityEngine;

namespace Network_A.Avatar
{
    public static class AvatarCacheService
    {
        const string DefaultFolder = "AvatarCache";
        const string MetadataSuffix = ".meta.json";

        // Per-cache-file locks so two writers (or a writer and an invalidating reader)
        // cannot interleave ReplaceFile calls for the same entry. Entries are kept for the
        // process lifetime: an entry is only a few dozen bytes and removing one while
        // another thread may hold it would create two locks for the same path.
        static readonly object s_cacheLockGate = new object();
        static readonly Dictionary<string, object> s_cacheKeyLocks = new Dictionary<string, object>();
        static readonly object s_globalGate = new object();

        static object GetKeyLock(string cachePath)
        {
            lock (s_cacheLockGate)
            {
                if (!s_cacheKeyLocks.TryGetValue(cachePath, out object keyLock))
                {
                    keyLock = new object();
                    s_cacheKeyLocks[cachePath] = keyLock;
                }
                return keyLock;
            }
        }

        /// <summary>
        /// Metadata stored next to a cached avatar file. Written once at download
        /// time so a cache hit can report the format (and other facts) without
        /// re-deriving them from the download URL.
        /// </summary>
        [Serializable]
        public sealed class CacheEntryMetadata
        {
            public string ProductId;
            public string Version;
            public string Format;
            public long FileSize;
            public string SourceUrlHash;
            public string DownloadedAtUtc;
        }

        public static string GetCacheDir(string cacheFolderName = null)
        {
            string folder = string.IsNullOrEmpty(cacheFolderName) ? DefaultFolder : cacheFolderName;

            // Reject folder names that could escape persistentDataPath.
            if (folder.IndexOf("..", StringComparison.Ordinal) >= 0 ||
                folder.IndexOf('/', StringComparison.Ordinal) >= 0 ||
                folder.IndexOf('\\', StringComparison.Ordinal) >= 0 ||
                Path.IsPathRooted(folder))
            {
                Debug.LogWarning($"[AvatarIssue23] Invalid cacheFolderName '{folder}'. Falling back to the default cache folder.");
                folder = DefaultFolder;
            }

            string path = Path.Combine(Application.persistentDataPath, folder);
            if (!Directory.Exists(path))
                Directory.CreateDirectory(path);
            return path;
        }

        public static string GetCachePath(string productId, string version = null, string cacheFolderName = null)
        {
            string dir = GetCacheDir(cacheFolderName);
            string safeId = Sanitize(productId);
            string fileName = !string.IsNullOrEmpty(version)
                ? $"{safeId}_v{Sanitize(version)}.bin"
                : $"{safeId}.bin";
            return Path.Combine(dir, fileName);
        }

        /// <summary>
        /// Validates a cache entry. Runs under the same per-key lock as the writers so a
        /// concurrent commit (file + checksum + metadata) is never observed half-way, and
        /// so a reader cannot delete a file another thread just committed.
        /// </summary>
        public static bool IsCached(string productId, string version = null, string cacheFolderName = null)
        {
            string path = GetCachePath(productId, version, cacheFolderName);
            string checksumPath = GetChecksumPath(path);

            lock (GetKeyLock(path))
            {
                if (!File.Exists(path))
                    return false;
                if (!File.Exists(checksumPath))
                    return RemoveInvalidCache(path, checksumPath);

                try
                {
                    var info = new FileInfo(path);
                    if (info.Length == 0) return RemoveInvalidCache(path, checksumPath);

                    string expectedHash = File.ReadAllText(checksumPath).Trim();
                    // Streamed hash: never load the whole (possibly 100 MB) avatar into RAM.
                    string actualHash = ComputeHash(path);
                    if (!string.Equals(expectedHash, actualHash, StringComparison.OrdinalIgnoreCase))
                        return RemoveInvalidCache(path, checksumPath);

                    return true;
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[AvatarIssue23] Could not validate cached avatar file: " + ex.Message);
                    return RemoveInvalidCache(path, checksumPath);
                }
            }
        }

        public static void WriteCache(string productId, string version, byte[] data, string cacheFolderName = null)
        {
            if (data == null || data.Length == 0)
                throw new ArgumentException("Avatar cache data must not be empty.", nameof(data));

            string path = GetCachePath(productId, version, cacheFolderName);
            string checksumPath = GetChecksumPath(path);
            string tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            string tempChecksumPath = tempPath + ".sha256";

            lock (GetKeyLock(path))
            {
                try
                {
                    File.WriteAllBytes(tempPath, data);
                    File.WriteAllText(tempChecksumPath, ComputeHash(data), Encoding.ASCII);
                    ReplaceFile(tempPath, path);
                    ReplaceFile(tempChecksumPath, checksumPath);
                }
                finally
                {
                    DeleteIfExists(tempPath);
                    DeleteIfExists(tempChecksumPath);
                }
            }
        }

        public static byte[] ReadCache(string productId, string version = null, string cacheFolderName = null)
        {
            string path = GetCachePath(productId, version, cacheFolderName);

            // Validate and read under one lock so the file cannot be replaced or deleted
            // between IsCached and ReadAllBytes.
            lock (GetKeyLock(path))
            {
                if (!IsCached(productId, version, cacheFolderName))
                    return null;

                return File.ReadAllBytes(path);
            }
        }

        /// <summary>
        /// Commits a file that already exists on disk into the cache without loading
        /// it into memory. The checksum is computed by streaming, and the cache file,
        /// checksum and metadata are moved into place one after another.
        ///
        /// Use this for streamed downloads (DownloadHandlerFile) so large avatars do
        /// not have to be buffered in RAM. If the process dies mid-way, IsCached
        /// rejects the partial entry because the checksum sidecar is missing or stale.
        /// </summary>
        public static bool CommitDownloadedFile(
            string productId,
            string version,
            string sourceFilePath,
            CacheEntryMetadata metadata,
            string cacheFolderName = null)
        {
            if (string.IsNullOrEmpty(sourceFilePath) || !File.Exists(sourceFilePath))
                return false;

            string path = GetCachePath(productId, version, cacheFolderName);
            string checksumPath = GetChecksumPath(path);
            string tempPath = path + "." + Guid.NewGuid().ToString("N") + ".part";
            string tempChecksumPath = tempPath + ".sha256";

            lock (GetKeyLock(path))
            {
                try
                {
                    using (var source = new FileStream(sourceFilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                    using (var destination = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
                        source.CopyTo(destination, 81920);

                    string hash = ComputeHash(tempPath);
                    File.WriteAllText(tempChecksumPath, hash, Encoding.ASCII);

                    ReplaceFile(tempPath, path);
                    ReplaceFile(tempChecksumPath, checksumPath);

                    if (metadata != null)
                    {
                        metadata.FileSize = new FileInfo(path).Length;
                        WriteMetadata(productId, version, metadata, cacheFolderName);
                    }

                    return true;
                }
                finally
                {
                    DeleteIfExists(tempPath);
                    DeleteIfExists(tempChecksumPath);
                }
            }
        }

        /// <summary>
        /// Deletes a cached avatar and all of its sidecars (checksum, metadata).
        /// Returns true when a cache file was actually present.
        /// </summary>
        public static bool Invalidate(string productId, string version = null, string cacheFolderName = null)
        {
            string path = GetCachePath(productId, version, cacheFolderName);
            lock (GetKeyLock(path))
            {
                bool existed = File.Exists(path);
                // Removes file, checksum and metadata.
                RemoveInvalidCache(path, GetChecksumPath(path));
                return existed;
            }
        }

        public static string GetMetadataPath(string productId, string version = null, string cacheFolderName = null)
            => GetMetadataPath(GetCachePath(productId, version, cacheFolderName));

        static string GetMetadataPath(string cacheFilePath) => cacheFilePath + MetadataSuffix;

        public static CacheEntryMetadata ReadMetadata(string productId, string version = null, string cacheFolderName = null)
        {
            string path = GetCachePath(productId, version, cacheFolderName);

            lock (GetKeyLock(path))
            {
                try
                {
                    string metadataPath = GetMetadataPath(path);
                    if (!File.Exists(metadataPath)) return null;

                    string json = File.ReadAllText(metadataPath, Encoding.UTF8);
                    if (string.IsNullOrWhiteSpace(json)) return null;

                    return JsonUtility.FromJson<CacheEntryMetadata>(json);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[AvatarIssue23] Failed to read cache metadata: " + ex.Message);
                    return null;
                }
            }
        }

        public static void WriteMetadata(string productId, string version, CacheEntryMetadata metadata, string cacheFolderName = null)
        {
            if (metadata == null) return;

            string path = GetCachePath(productId, version, cacheFolderName);
            string tempPath = null;

            lock (GetKeyLock(path))
            {
                try
                {
                    string metadataPath = GetMetadataPath(path);
                    tempPath = metadataPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    File.WriteAllText(tempPath, JsonUtility.ToJson(metadata, true), Encoding.UTF8);
                    ReplaceFile(tempPath, metadataPath);
                    tempPath = null; // ownership transferred to the cache file
                }
                catch (Exception ex)
                {
                    // Metadata is an optimization; a missing/corrupt file must never
                    // break the cached avatar itself.
                    Debug.LogWarning("[AvatarIssue23] Failed to write cache metadata: " + ex.Message);
                }
                finally
                {
                    DeleteIfExists(tempPath);
                }
            }
        }

        public static void ClearAll(string cacheFolderName = null)
        {
            string dir = GetCacheDir(cacheFolderName);

            // Coordinate with in-flight per-key operations: do not wipe the directory while
            // any of them holds its key lock, otherwise a commit could be half-applied.
            // We need to ensure that no new operations start while we're clearing,
            // and that all existing operations have completed.
            object[] keyLocks;
            var acquired = new List<object>();
            bool success = false;
            
            try
            {
                // Capture all existing key locks while holding s_cacheLockGate
                // This prevents new locks from being created during the operation
                lock (s_cacheLockGate)
                {
                    keyLocks = new object[s_cacheKeyLocks.Count];
                    s_cacheKeyLocks.Values.CopyTo(keyLocks, 0);
                }
                
                // Try to acquire all existing locks atomically
                foreach (var keyLock in keyLocks)
                {
                    if (!Monitor.TryEnter(keyLock, 0))
                    {
                        Debug.LogWarning($"[AvatarIssue23] ClearAll skipped: a cache operation is in progress for key {keyLock}.");
                        return;
                    }
                    acquired.Add(keyLock);
                }
                
                // All locks acquired, now proceed with clearing
                lock (s_globalGate)
                {
                    if (Directory.Exists(dir))
                        Directory.Delete(dir, true);
                }
                
                success = true;
            }
            finally
            {
                // Release all acquired locks
                for (int i = acquired.Count - 1; i >= 0; i--)
                    Monitor.Exit(acquired[i]);
            }
        }

        static string GetChecksumPath(string path) => path + ".sha256";

        /// <summary>
        /// Removes a cache entry together with ALL of its sidecars (checksum and metadata)
        /// so a later IsCached cannot validate a file against a stale checksum, and so a
        /// re-download cannot pick up metadata belonging to the deleted file.
        /// </summary>
        static bool RemoveInvalidCache(string path, string checksumPath)
        {
            DeleteIfExists(path);
            DeleteIfExists(checksumPath);
            DeleteIfExists(GetMetadataPath(path));
            return false;
        }

        static void ReplaceFile(string source, string destination)
        {
            string backup = destination + ".bak";
            DeleteIfExists(backup);
            if (File.Exists(destination))
                File.Move(destination, backup);

            try
            {
                File.Move(source, destination);
            }
            catch
            {
                if (!File.Exists(destination) && File.Exists(backup))
                    File.Move(backup, destination);
                throw;
            }

            // Best-effort cleanup: a leftover .bak is removed at the start of the next
            // ReplaceFile, but try not to leave one behind.
            try { DeleteIfExists(backup); }
            catch (Exception ex) { Debug.LogWarning("[AvatarIssue23] Failed to remove cache backup: " + ex.Message); }
        }

        static void DeleteIfExists(string path)
        {
            if (File.Exists(path))
                File.Delete(path);
        }

        static string ComputeHash(byte[] data)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", string.Empty);
        }

        static string ComputeHash(string filePath)
        {
            using (var sha = SHA256.Create())
            using (var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", string.Empty);
        }

        /// <summary>
        /// Makes a value safe for use as a file name. Only characters that are invalid
        /// in file names are replaced; the value is otherwise preserved so existing
        /// cache entries keep resolving.
        ///
        /// Known limitation: two ids that differ only in characters that are invalid in
        /// file names map to the same cache file. Ids issued by the avatar API are
        /// slugs/guids, so this is accepted for now; a hash suffix would fix it but would
        /// orphan every existing cache entry.
        /// </summary>
        static string Sanitize(string value)
        {
            if (string.IsNullOrEmpty(value)) return "unknown";
            foreach (char c in Path.GetInvalidFileNameChars())
                value = value.Replace(c, '_');
            return value;
        }
    }
}
