using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace Network_A.Avatar
{
    /// <summary>
    /// Applies downloaded avatar models onto a player's MetaAvatarApplier.
    /// Uses existing MetaAvatarApplier + VisualRoot â€” does NOT modify player prefab.
    ///
    /// Concurrency model:
    ///   - One ApplyAsync per player at a time (per-player semaphore keyed by the player's
    ///     InstanceID captured at acquisition time, so lock release does NOT depend on the
    ///     player still being alive).
    ///   - A second concurrent call for the same player is rejected (returns false).
    ///
    /// Ownership model:
    ///   - Every Instantiate path returns a GameObject whose ownership is transferred to the
    ///     caller ONLY on successful return. On every failure / cancellation / exception path,
    ///     the instantiate method destroys any partial model it created.
    ///   - ApplyAsync destroys the model in its own finally if it never handed it over to
    ///     MetaAvatarApplier.ApplyRuntimeAvatar.
    ///   - AssetBundle handles are unloaded in finally regardless of cancellation/failure.
    /// </summary>
    public static class AvatarApplyService
    {
        public struct ApplyResult
        {
            public bool Success;
            public string Stage;
            public string Error;
        }

        // Per-player lock. Keyed by player InstanceID captured at acquisition time so release
        // does not depend on the (possibly destroyed) player GameObject reference.
        static readonly Dictionary<int, SemaphoreSlim> s_playerLocks = new Dictionary<int, SemaphoreSlim>();
        static readonly object s_playerLocksGate = new object();

        static SemaphoreSlim TryAcquirePlayerLock(GameObject playerRoot, out int playerId)
        {
            playerId = 0;
            if (playerRoot == null) return null;

            playerId = playerRoot.GetInstanceID();

            lock (s_playerLocksGate)
            {
                if (s_playerLocks.ContainsKey(playerId))
                    return null;

                var sem = new SemaphoreSlim(1, 1);
                sem.Wait(0);
                s_playerLocks[playerId] = sem;
                return sem;
            }
        }

        static void ReleasePlayerLock(int playerId, SemaphoreSlim sem)
        {
            if (sem == null) return;

            lock (s_playerLocksGate)
            {
                if (s_playerLocks.TryGetValue(playerId, out var existing) &&
                    ReferenceEquals(existing, sem))
                {
                    s_playerLocks.Remove(playerId);
                }
            }

            try { sem.Release(); }
            catch (ObjectDisposedException) { }
            sem.Dispose();
        }

        // Bounded wait for the current player target to appear via the resolver.
        static readonly TimeSpan PlayerRootWaitTimeout = TimeSpan.FromSeconds(30);

        static MetaAvatarApplier FindApplierOnTarget(GameObject playerRoot)
        {
            var applier = playerRoot.GetComponent<MetaAvatarApplier>();
            if (applier == null)
                applier = playerRoot.GetComponentInChildren<MetaAvatarApplier>(true);
            return applier;
        }

        // Polls the resolver until it returns a live target or the timeout elapses.
        static async Task<GameObject> WaitForPlayerRootAsync(Func<GameObject> resolvePlayerRoot, CancellationToken ct)
        {
            var deadline = DateTime.UtcNow + PlayerRootWaitTimeout;
            while (true)
            {
                GameObject t = resolvePlayerRoot();
                if (t != null) return t;
                ct.ThrowIfCancellationRequested();
                if (DateTime.UtcNow >= deadline) return null;
                await Task.Delay(250);
            }
        }

        // Re-resolves the player target when the current one was lost (for
        // example destroyed by a scene transition). Returns the current
        // target when it is still alive.
        static async Task<GameObject> ReResolvePlayerTargetAsync(GameObject current, Func<GameObject> resolvePlayerRoot, CancellationToken ct)
        {
            if (current != null) return current;
            if (resolvePlayerRoot == null) return null;
            return await WaitForPlayerRootAsync(resolvePlayerRoot, ct);
        }

        /// <summary>
        /// Returns true while an apply is in flight for the given player root
        /// (used to avoid duplicate applies for the same player).
        /// </summary>
        public static bool IsApplyInFlight(GameObject playerRoot)
        {
            if (playerRoot == null) return false;
            int playerId;
            try { playerId = playerRoot.GetInstanceID(); }
            catch { return false; }
            lock (s_playerLocksGate)
            {
                return s_playerLocks.ContainsKey(playerId);
            }
        }

        /// <summary>
        /// Applies an avatar model to a player's MetaAvatarApplier.
        /// The current avatar stays in place until the new model is fully ready and
        /// ApplyRuntimeAvatar succeeds; failure or cancellation destroys the new model
        /// and leaves the previous one intact (subject to MetaAvatarApplier's guarantees).
        /// </summary>
        public static async Task<bool> ApplyAsync(
            GameObject playerRoot,
            string productId,
            string version,
            string downloadUrl,
            string cacheFolderName,
            CancellationToken ct = default,
            IProgress<float> progress = null,
            Func<GameObject> resolvePlayerRoot = null)
        {
            ApplyResult result = await ApplyWithResultAsync(
                playerRoot, productId, version, downloadUrl, cacheFolderName, ct, progress, resolvePlayerRoot);
            return result.Success;
        }

        /// <summary>
        /// Applies an avatar and returns a user-displayable failure reason. The bool
        /// ApplyAsync API remains available for existing callers.
        /// </summary>
        public static async Task<ApplyResult> ApplyWithResultAsync(
            GameObject playerRoot,
            string productId,
            string version,
            string downloadUrl,
            string cacheFolderName,
            CancellationToken ct = default,
            IProgress<float> progress = null,
            Func<GameObject> resolvePlayerRoot = null)
        {
            if (playerRoot == null && resolvePlayerRoot != null)
            {
                // The player target may not be ready yet (for example the local
                // player spawns after a scene transition). Wait for the current
                // target instead of failing immediately.
                playerRoot = await WaitForPlayerRootAsync(resolvePlayerRoot, ct);
            }
            if (playerRoot == null)
            {
                Debug.LogWarning("[AvatarIssue23] ApplyAsync: playerRoot is null");
                return Failure("player", "The local player or preview host is unavailable.");
            }

            var applier = FindApplierOnTarget(playerRoot);
            if (applier == null)
            {
                Debug.LogWarning("[AvatarIssue23] ApplyAsync: no MetaAvatarApplier on player root or its children");
                return Failure("player", "MetaAvatarApplier is missing from the local player or preview host.");
            }

            SemaphoreSlim playerLock = TryAcquirePlayerLock(playerRoot, out int playerId);
            if (playerLock == null)
            {
                Debug.LogWarning($"[AvatarIssue23] ApplyAsync: another apply is already in progress for player id {playerId}; rejecting duplicate request.");
                return Failure("apply", "Another avatar apply is already running. Wait for it to finish, then retry.");
            }

            GameObject modelGo = null;
            bool ownershipTransferred = false;
            try
            {
                ct.ThrowIfCancellationRequested();

                if (applier.VisualRoot == null)
                {
                    Transform visual = playerRoot.transform.Find("Visual");
                    if (visual == null && applier.transform != playerRoot.transform)
                        visual = applier.transform.Find("Visual");
                    applier.VisualRoot = visual != null ? visual : applier.transform;
                }

                int downloadTimeoutSeconds = ResolveDownloadTimeoutSeconds(cacheFolderName);
                var result = await AvatarDownloadService.DownloadAsync(
                    downloadUrl, productId, version, cacheFolderName,
                    timeoutSeconds: downloadTimeoutSeconds, ct: ct, progress: progress);

                ct.ThrowIfCancellationRequested();

                if (playerRoot == null || applier == null)
                {
                    // The player target may have been destroyed by a scene
                    // transition. Re-resolve the current local player and
                    // re-locate the applier; only fail when no target appears.
                    GameObject target = await ReResolvePlayerTargetAsync(playerRoot, resolvePlayerRoot, ct);
                    if (target != null)
                    {
                        playerRoot = target;
                        applier = FindApplierOnTarget(target);
                        if (applier == null)
                        {
                            Debug.LogWarning("[AvatarIssue23] ApplyAsync: no MetaAvatarApplier on the re-resolved player root or its children");
                            return Failure("player", "MetaAvatarApplier is missing from the local player or preview host.");
                        }
                        if (applier.VisualRoot == null)
                        {
                            Transform visual = playerRoot.transform.Find("Visual");
                            if (visual == null && applier.transform != playerRoot.transform)
                                visual = applier.transform.Find("Visual");
                            applier.VisualRoot = visual != null ? visual : applier.transform;
                        }
                    }
                }
                if (playerRoot == null || applier == null)
                {
                    Debug.LogWarning("[AvatarIssue23] ApplyAsync: player was destroyed before the avatar finished downloading.");
                    return Failure("player", "The local player or preview host disappeared while downloading.");
                }

                if (!result.Success)
                {
                    string downloadContext = string.IsNullOrWhiteSpace(downloadUrl)
                        ? string.Empty
                        : $" (productId={productId}, url={downloadUrl})";
                    Debug.LogWarning($"[AvatarIssue23] Download failed: {result.Error}{downloadContext}");
                    return Failure("download", result.Error ?? "The avatar download failed without a server error message.");
                }

                // Instantiate* transfers ownership of the returned GameObject to us only on
                // successful return. On any failure/cancellation, the instantiate method
                // destroys its own partial assets.
                if (result.RawData != null)
                    modelGo = await InstantiateFromBytesAsync(result.RawData, result.Format, productId, ct);
                else if (!string.IsNullOrEmpty(result.LocalPath))
                    modelGo = await InstantiateFromPathAsync(result.LocalPath, result.Format, productId, ct,
                        version, cacheFolderName, fromCache: true);

                ct.ThrowIfCancellationRequested();

                if (modelGo == null)
                {
                    Debug.LogWarning($"[AvatarIssue23] Failed to instantiate model for {productId}");
                    AvatarCacheService.Invalidate(productId, version, cacheFolderName);
                    return Failure("import",
                        $"The downloaded '{result.Format}' avatar could not be imported. Its cache entry was cleared so Retry can download a fresh copy. Check the Unity Console for the [AvatarIssue23] importer diagnostic.");
                }

                if (playerRoot == null || applier == null)
                {
                    // The player target may have been destroyed by a scene
                    // transition. Re-resolve the current local player and
                    // re-locate the applier; only fail when no target appears.
                    GameObject target = await ReResolvePlayerTargetAsync(playerRoot, resolvePlayerRoot, ct);
                    if (target != null)
                    {
                        playerRoot = target;
                        applier = FindApplierOnTarget(target);
                        if (applier == null)
                        {
                            Debug.LogWarning("[AvatarIssue23] ApplyAsync: no MetaAvatarApplier on the re-resolved player root or its children");
                            return Failure("player", "MetaAvatarApplier is missing from the local player or preview host.");
                        }
                        if (applier.VisualRoot == null)
                        {
                            Transform visual = playerRoot.transform.Find("Visual");
                            if (visual == null && applier.transform != playerRoot.transform)
                                visual = applier.transform.Find("Visual");
                            applier.VisualRoot = visual != null ? visual : applier.transform;
                        }
                    }
                }
                if (playerRoot == null || applier == null)
                {
                    Debug.LogWarning("[AvatarIssue23] ApplyAsync: player was destroyed before the avatar was applied.");
                    return Failure("player", "The local player or preview host disappeared before the avatar could be applied.");
                }

                ct.ThrowIfCancellationRequested();

                if (!applier.ApplyRuntimeAvatar(productId, modelGo, savePersisted: true, version))
                {
                    SafeDestroy(modelGo);
                    modelGo = null;
                    return Failure("apply",
                        "MetaAvatarApplier rejected the imported model. Verify that the player has a valid VisualRoot and that this model is not already owned by it.");
                }

                ownershipTransferred = true;
                Debug.Log($"[AvatarIssue23] Applied avatar {productId} to {playerRoot.name}");
                return Success();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.LogError($"[AvatarIssue23] ApplyAsync: unexpected exception for productId={productId}: {ex}");
                return Failure("apply", "Unexpected avatar apply error: " + ex.Message);
            }
            finally
            {
                if (!ownershipTransferred && modelGo != null)
                {
                    SafeDestroy(modelGo);
                    modelGo = null;
                }
                ReleasePlayerLock(playerId, playerLock);
            }
        }

        static ApplyResult Success() =>
            new ApplyResult { Success = true, Stage = "complete", Error = string.Empty };

        static ApplyResult Failure(string stage, string error) =>
            new ApplyResult { Success = false, Stage = stage, Error = error };

        /// <summary>
        /// Resolves the configured model-download timeout for the cache folder in use.
        /// SkinAvatarCache is owned by SkinAvatarConfig; every other folder uses the
        /// standard Model3dAvatarConfig. Both default to 300 s. The value is an
        /// inactivity (stall) timeout, enforced by AvatarDownloadService.
        /// </summary>
        static int ResolveDownloadTimeoutSeconds(string cacheFolderName)
        {
            const int fallbackSeconds = 300;
            const int minSeconds = 5;
            const int maxSeconds = 1800;

            if (!string.IsNullOrWhiteSpace(cacheFolderName))
            {
                SkinAvatarConfig skinConfig = SkinAvatarConfig.Resolve();
                if (skinConfig != null &&
                    string.Equals(skinConfig.CacheFolderName, cacheFolderName, StringComparison.Ordinal))
                {
                    return Mathf.Clamp(skinConfig.downloadTimeoutSeconds, minSeconds, maxSeconds);
                }
            }

            Model3dAvatarConfig modelConfig = Model3dAvatarConfig.Resolve();
            int configured = modelConfig != null ? modelConfig.downloadTimeoutSeconds : fallbackSeconds;
            return Mathf.Clamp(configured, minSeconds, maxSeconds);
        }

        // ---------------------------------------------------------------------------------
        // Instantiate paths
        // ---------------------------------------------------------------------------------

        /// <summary>
        /// Public entry point (exact name used by validators/tests): imports a model from
        /// raw bytes and returns the instantiated root GameObject, or null with a logged,
        /// meaningful error. The format is resolved from the ACTUAL CONTENT SIGNATURE
        /// first (ZIP / GLB / Unity AssetBundle / binary FBX / JSON glTF / gzip); the
        /// metadata format is only consulted when the content cannot be identified.
        /// Ownership: the returned GameObject (plus its registered assets) is owned by the
        /// caller on success; every failure/cancellation path destroys partial objects.
        /// </summary>
        public static Task<GameObject> InstantiateFromBytes(byte[] data, string format, string productId, CancellationToken ct = default)
            => InstantiateFromBytesAsync(data, format, productId, ct);

        /// <summary>
        /// Public entry point (exact name used by validators/tests): imports a model from a
        /// file on disk (cached download). Same content-signature format resolution as
        /// InstantiateFromBytes. Never silently returns null: every failure logs the reason.
        /// </summary>
        public static Task<GameObject> InstantiateFromPath(string path, string format, string productId, CancellationToken ct = default)
            => InstantiateFromPathAsync(path, format, productId, ct);

        static async Task<GameObject> InstantiateFromBytesAsync(byte[] data, string format, string productId, CancellationToken ct)
        {
            if (data == null || data.Length == 0)
            {
                Debug.LogError($"[AvatarIssue23] InstantiateFromBytes: empty data for productId={productId}");
                return null;
            }

            // The real Meta3D products are ZIP archives even when product metadata claims
            // something else, so the content signature ALWAYS wins over metadata.
            string resolved = ResolveFormat(data, format, productId);
            if (resolved == null)
                return null; // meaningful error already logged

            switch (resolved)
            {
                case "zip":
                    return await InstantiateArchiveFromBytesAsync(data, productId, ct);
                case "glb":
                    return await InstantiateGlbFromBytesAsync(data, productId, ct);
                case "assetbundle":
                    return await InstantiateAssetBundleFromBytesAsync(data, productId, ct);
                case "fbx":
                    return await InstantiateFbxFromBytesAsync(data, productId, ct);
                case "gltf-json":
                    Debug.LogError($"[AvatarIssue23] InstantiateFromBytes: the file for productId={productId} is a plain .gltf JSON scene. " +
                        "JSON glTF references external buffers/textures and cannot be imported at runtime; use a GLB binary or a ZIP archive instead.");
                    return null;
                case "gzip":
                    Debug.LogError($"[AvatarIssue23] InstantiateFromBytes: the file for productId={productId} is gzip-compressed data. " +
                        "Gzip streams are not an avatar model; the expected formats are ZIP (FBX/textures or GLB), GLB, or a Unity AssetBundle.");
                    return null;
                default:
                    Debug.LogError($"[AvatarIssue23] InstantiateFromBytes: unresolved format '{resolved}' for productId={productId}");
                    return null;
            }
        }

        static async Task<GameObject> InstantiateFromPathAsync(string path, string format, string productId, CancellationToken ct,
            string version = null, string cacheFolderName = null, bool fromCache = false)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                Debug.LogError($"[AvatarIssue23] InstantiateFromPath: empty path for productId={productId}");
                return null;
            }

            if (!System.IO.File.Exists(path))
            {
                Debug.LogError($"[AvatarIssue23] InstantiateFromPath: file not found at '{path}' for productId={productId}");
                return null;
            }

            // Read only the head of the file for signature detection (products can be
            // 100+ MB; reading everything just to detect the format would be wasteful).
            byte[] head = ReadFileHead(path, 512, out string readError);
            if (head == null)
            {
                Debug.LogError($"[AvatarIssue23] InstantiateFromPath: {readError} (productId={productId}, path='{path}')");
                return null;
            }

            string resolved = ResolveFormat(head, format, productId);
            if (resolved == null)
                return null; // meaningful error already logged

            switch (resolved)
            {
                case "zip":
                    return await InstantiateArchiveFromPathAsync(path, productId, ct, version, cacheFolderName, fromCache);
                case "glb":
                    return await InstantiateGlbFromPathAsync(path, productId, ct);
                case "assetbundle":
                    return await InstantiateAssetBundleFromPathAsync(path, productId, ct);
                case "fbx":
                    return await InstantiateFbxFromPathAsync(path, productId, ct);
                case "gltf-json":
                    Debug.LogError($"[AvatarIssue23] InstantiateFromPath: '{path}' (productId={productId}) is a plain .gltf JSON scene. " +
                        "JSON glTF references external buffers/textures and cannot be imported at runtime; use a GLB binary or a ZIP archive instead.");
                    return null;
                case "gzip":
                    Debug.LogError($"[AvatarIssue23] InstantiateFromPath: '{path}' (productId={productId}) is gzip-compressed data. " +
                        "Gzip streams are not an avatar model; the expected formats are ZIP (FBX/textures or GLB), GLB, or a Unity AssetBundle.");
                    return null;
                default:
                    Debug.LogError($"[AvatarIssue23] InstantiateFromPath: unresolved format '{resolved}' for productId={productId}");
                    return null;
            }
        }

        // ---------------------------------------------------------------------------------
        // Content-signature format detection
        // ---------------------------------------------------------------------------------

        /// <summary>
        /// Detects the asset format from the actual file content (first bytes). Returns one
        /// of "zip", "glb", "assetbundle", "fbx", "gltf-json", "gzip", or null when the
        /// content is unrecognized. Content signatures win over any metadata: product
        /// metadata has been observed to claim GLB for ZIP+FBX products.
        /// "gltf-json" is only returned when the content is a structurally complete JSON
        /// object (optionally behind a UTF-8 BOM) that carries the glTF-required "asset"
        /// member with a "version" value; a lone '{', an empty object, or a truncated
        /// document is NOT glTF (Issue 23: insufficient evidence).
        /// </summary>
        public static string DetectContentFormat(byte[] head)
        {
            if (head == null || head.Length == 0) return null;

            // ZIP: local file header (PK\003\004), empty archive (PK\005\006), spanned (PK\007\008)
            if (head.Length >= 4 && head[0] == 0x50 && head[1] == 0x4B &&
                ((head[2] == 0x03 && head[3] == 0x04) ||
                 (head[2] == 0x05 && head[3] == 0x06) ||
                 (head[2] == 0x07 && head[3] == 0x08)))
                return "zip";

            // GLB binary: ASCII "glTF" at offset 0 (0x67 0x6C 0x54 0x46).
            if (head.Length >= 4 && head[0] == 0x67 && head[1] == 0x6C && head[2] == 0x54 && head[3] == 0x46)
                return "glb";

            // Unity AssetBundle ("UnityFS\0" / "UnityRaw\0" / "UnityWeb\0" signatures).
            if (StartsWithAscii(head, "UnityFS") || StartsWithAscii(head, "UnityRaw") || StartsWithAscii(head, "UnityWeb"))
                return "assetbundle";

            // Binary FBX: "Kaydara FBX Binary  " header (the real Meta3D product format).
            if (StartsWithAscii(head, "Kaydara FBX Binary  "))
                return "fbx";

            // gzip: detected so the failure message is meaningful (not an avatar model).
            if (head.Length >= 2 && head[0] == 0x1F && head[1] == 0x8B)
                return "gzip";

            // JSON glTF (optionally behind a UTF-8 BOM): only when the content is a
            // structurally complete JSON object that also carries the glTF-required
            // "asset" object with a "version" member. A lone '{', an empty object, or a
            // truncated document is NOT glTF (Issue 23).
            if (IsGltfJsonDocument(head))
                return "gltf-json";

            return null;
        }

        /// <summary>
        /// Resolves the format to dispatch on. Content signature has priority; metadata is
        /// only used as a last resort (with a warning) when the content is unrecognized.
        /// Returns null when nothing is usable (meaningful error already logged).
        /// </summary>
        static string ResolveFormat(byte[] head, string metadataFormat, string productId)
        {
            string content = DetectContentFormat(head);
            if (content != null)
            {
                string mf = metadataFormat?.Trim().ToLowerInvariant();
                if (!string.IsNullOrEmpty(mf) &&
                    !string.Equals(mf, content, StringComparison.Ordinal))
                {
                    Debug.LogWarning($"[AvatarIssue23] Format mismatch for productId={productId}: metadata says '{metadataFormat}' " +
                        $"but the file content is '{content}'. Using the content signature.");
                }
                return content;
            }

            string metadata = metadataFormat?.Trim().ToLowerInvariant();
            if (metadata == "zip" || metadata == "glb" || metadata == "gltf" ||
                metadata == "assetbundle" || metadata == "fbx")
            {
                Debug.LogWarning($"[AvatarIssue23] Content signature unrecognized for productId={productId} (first bytes: {DescribeHead(head)}); " +
                    $"trusting the metadata format '{metadata}'.");
                return metadata == "gltf" ? "gltf-json" : metadata;
            }

            Debug.LogError($"[AvatarIssue23] Unsupported or corrupted file for productId={productId}: content signature unrecognized " +
                $"(first bytes: {DescribeHead(head)})" +
                (string.IsNullOrEmpty(metadataFormat)
                    ? " and no usable format metadata."
                    : $" and metadata format '{metadataFormat}' is not supported."));
            return null;
        }

        static bool StartsWithAscii(byte[] head, string ascii)
        {
            if (head == null || head.Length < ascii.Length) return false;
            for (int i = 0; i < ascii.Length; i++)
            {
                if (head[i] != (byte)ascii[i]) return false;
            }
            return true;
        }

        // Upper bound for the structural JSON scan. Legitimate .gltf JSON documents are
        // far below this; anything larger cannot be verified here and is treated as
        // unrecognized (the metadata fallback still routes it correctly).
        const int MaxJsonScanBytes = 16 * 1024 * 1024;

        /// <summary>
        /// True only when the head contains a structurally complete JSON object
        /// (optionally behind a UTF-8 BOM, after optional leading whitespace) that also
        /// carries the glTF-required "asset" object with a "version" member. A lone '{',
        /// an empty object, a truncated document, or random binary data returns false.
        /// </summary>
        static bool IsGltfJsonDocument(byte[] head)
        {
            if (head == null || head.Length == 0) return false;

            int start = 0;
            // UTF-8 BOM
            if (head.Length >= 3 && head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF) start = 3;
            // Leading whitespace is legal before the document.
            while (start < head.Length && IsJsonWhitespace(head[start])) start++;

            if (start >= head.Length || head[start] != 0x7B) return false; // must begin '{'
            if (head.Length - start > MaxJsonScanBytes) return false;     // too large to verify
            if (!IsCompleteJsonObject(head, start)) return false;         // truncated/unbalanced
            return HasGltfAssetVersionMember(head, start);
        }

        static bool IsJsonWhitespace(byte b)
            => b == 0x20 || b == 0x09 || b == 0x0A || b == 0x0D;

        /// <summary>
        /// Bounded structural scan: true when the JSON object beginning at start closes
        /// with correctly nested brackets within the available bytes and nothing but
        /// whitespace follows. Strings, escapes, numbers and the true/false/null
        /// literals are recognized (values are not fully parsed — the glTF member check
        /// below supplies the remaining evidence). A mismatched bracket, a stray byte,
        /// or an input that ends before the document closes returns false.
        /// </summary>
        static bool IsCompleteJsonObject(byte[] head, int start)
        {
            var openBrackets = new List<byte>(16);
            bool inString = false;
            bool escape = false;

            for (int i = start; i < head.Length; i++)
            {
                byte b = head[i];

                if (inString)
                {
                    if (escape) escape = false;
                    else if (b == 0x5C) escape = true;    // '\'
                    else if (b == 0x22) inString = false; // '"'
                    continue;
                }

                switch (b)
                {
                    case 0x22: // '"' — string start
                        inString = true;
                        break;
                    case 0x7B: // '{'
                    case 0x5B: // '['
                        openBrackets.Add(b);
                        break;
                    case 0x7D: // '}'
                        if (openBrackets.Count == 0 || openBrackets[openBrackets.Count - 1] != 0x7B) return false;
                        openBrackets.RemoveAt(openBrackets.Count - 1);
                        if (openBrackets.Count == 0)
                        {
                            // The document closed: only trailing whitespace may follow.
                            for (int j = i + 1; j < head.Length; j++)
                                if (!IsJsonWhitespace(head[j])) return false;
                            return true;
                        }
                        break;
                    case 0x5D: // ']'
                        if (openBrackets.Count == 0 || openBrackets[openBrackets.Count - 1] != 0x5B) return false;
                        openBrackets.RemoveAt(openBrackets.Count - 1);
                        break;
                    default:
                        // Between tokens only JSON value/separator characters are
                        // expected; anything else (e.g. random binary) fails fast.
                        if (!IsJsonTokenChar(b)) return false;
                        break;
                }
            }

            return false; // input ended before the document closed (truncated)
        }

        static bool IsJsonTokenChar(byte b)
        {
            if (IsJsonWhitespace(b)) return true;
            if (b >= 0x30 && b <= 0x39) return true; // digits
            if (b >= 0x61 && b <= 0x7A) return true; // true/false/null letters
            return b == 0x2D || b == 0x2B || b == 0x2E || // - + .
                   b == 0x45 ||                          // E (exponent)
                   b == 0x2C || b == 0x3A;               // , :
        }

        /// <summary>
        /// True when the byte range beginning at start contains an "asset" object member
        /// carrying a "version" member (the one member the glTF 2.0 spec requires),
        /// e.g. {"asset":{"version":"2.0"},...}.
        /// </summary>
        static bool HasGltfAssetVersionMember(byte[] head, int start)
        {
            for (int i = start; i < head.Length; i++)
            {
                if (head[i] != 0x22) continue; // '"'
                if (!MatchesJsonKey(head, i, "asset")) continue;

                int p = SkipJsonWhitespace(head, i + 7); // past "asset"
                if (p >= head.Length || head[p] != 0x3A) continue; // ':'
                p = SkipJsonWhitespace(head, p + 1);
                if (p >= head.Length || head[p] != 0x7B) continue; // '{'

                // Walk the asset object: require a "version" member before it closes.
                int depth = 0;
                bool inString = false;
                bool escape = false;
                for (int j = p + 1; j < head.Length; j++)
                {
                    byte b = head[j];
                    if (inString)
                    {
                        if (escape) escape = false;
                        else if (b == 0x5C) escape = true;
                        else if (b == 0x22) inString = false;
                        continue;
                    }
                    if (b == 0x22)
                    {
                        inString = true;
                        if (MatchesJsonKey(head, j, "version"))
                        {
                            int q = SkipJsonWhitespace(head, j + 9); // past "version"
                            if (q < head.Length && head[q] == 0x3A) return true;
                        }
                        continue;
                    }
                    if (b == 0x7B || b == 0x5B) depth++;
                    else if (b == 0x7D || b == 0x5D)
                    {
                        if (depth == 0) break; // asset object closed without "version"
                        depth--;
                    }
                }
            }
            return false;
        }

        /// <summary>True when head[i] starts the exact quoted key `key` (ASCII, no escapes).</summary>
        static bool MatchesJsonKey(byte[] head, int i, string key)
        {
            if (i >= head.Length || head[i] != 0x22) return false; // '"'
            if (i + key.Length + 2 > head.Length || head[i + 1 + key.Length] != 0x22) return false;
            for (int k = 0; k < key.Length; k++)
            {
                if (head[i + 1 + k] != (byte)key[k]) return false;
            }
            return true;
        }

        static int SkipJsonWhitespace(byte[] head, int i)
        {
            while (i < head.Length && IsJsonWhitespace(head[i])) i++;
            return i;
        }

        static string DescribeHead(byte[] head)
        {
            if (head == null || head.Length == 0) return "<empty>";
            int count = Math.Min(8, head.Length);
            var sb = new System.Text.StringBuilder(count * 3);
            for (int i = 0; i < count; i++)
            {
                if (i > 0) sb.Append(' ');
                sb.Append(head[i].ToString("X2"));
            }
            if (head.Length > count) sb.Append(" ...");
            return sb.ToString();
        }

        /// <summary>Reads up to maxBytes from the start of a file (bounded; never the whole file).</summary>
        static byte[] ReadFileHead(string path, int maxBytes, out string error)
        {
            error = null;
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    int count = (int)Math.Min((long)maxBytes, fs.Length);
                    var head = new byte[count];
                    int read = 0;
                    while (read < count)
                    {
                        int n = fs.Read(head, read, count - read);
                        if (n <= 0) break;
                        read += n;
                    }
                    if (read < count) Array.Resize(ref head, read);
                    return head;
                }
            }
            catch (Exception ex)
            {
                error = "failed to read the file header: " + ex.Message;
                return null;
            }
        }

        // ---------------------------------------------------------------------------------
        // AssetBundle
        // ---------------------------------------------------------------------------------

        static async Task<GameObject> InstantiateAssetBundleFromBytesAsync(byte[] data, string productId, CancellationToken ct)
        {
            if (data == null || data.Length == 0)
            {
                Debug.LogError($"[AvatarIssue23] InstantiateAssetBundleFromBytesAsync: empty data for productId={productId}");
                return null;
            }

            AssetBundle bundle = null;
            try
            {
                Debug.Log($"[AvatarIssue23] InstantiateAssetBundleFromBytesAsync: loading AssetBundle from memory, size={data.Length} bytes, productId={productId}");

                var createRequest = AssetBundle.LoadFromMemoryAsync(data);
                await WaitForBundleRequestAsync(createRequest);

                bundle = createRequest.assetBundle;

                if (ct.IsCancellationRequested)
                    throw new OperationCanceledException(ct);

                if (bundle == null)
                {
                    Debug.LogError($"[AvatarIssue23] InstantiateAssetBundleFromBytesAsync: failed to load AssetBundle from memory for productId={productId}. Data may be corrupted or not a valid AssetBundle.");
                    return null;
                }

                // ExtractMainAssetFromBundle owns its partial model on failure.
                return ExtractMainAssetFromBundle(bundle, productId, ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.LogError($"[AvatarIssue23] InstantiateAssetBundleFromBytesAsync: exception while loading AssetBundle for productId={productId}: {ex.Message}");
                return null;
            }
            finally
            {
                if (bundle != null)
                {
                    try { bundle.Unload(false); }
                    catch (Exception ex) { Debug.LogWarning($"[AvatarIssue23] AssetBundle.Unload failed: {ex.Message}"); }
                }
            }
        }

        static async Task<GameObject> InstantiateAssetBundleFromPathAsync(string path, string productId, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                Debug.LogError($"[AvatarIssue23] InstantiateAssetBundleFromPathAsync: empty path for productId={productId}");
                return null;
            }

            if (!System.IO.File.Exists(path))
            {
                Debug.LogError($"[AvatarIssue23] InstantiateAssetBundleFromPathAsync: file not found at '{path}' for productId={productId}");
                return null;
            }

            AssetBundle bundle = null;
            try
            {
                Debug.Log($"[AvatarIssue23] InstantiateAssetBundleFromPathAsync: loading AssetBundle from file '{path}', productId={productId}");

                var createRequest = AssetBundle.LoadFromFileAsync(path);
                await WaitForBundleRequestAsync(createRequest);

                bundle = createRequest.assetBundle;

                if (ct.IsCancellationRequested)
                    throw new OperationCanceledException(ct);

                if (bundle == null)
                {
                    Debug.LogError($"[AvatarIssue23] InstantiateAssetBundleFromPathAsync: failed to load AssetBundle from file '{path}' for productId={productId}. File may be corrupted or not a valid AssetBundle.");
                    return null;
                }

                return ExtractMainAssetFromBundle(bundle, productId, ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.LogError($"[AvatarIssue23] InstantiateAssetBundleFromPathAsync: exception while loading AssetBundle for productId={productId}: {ex.Message}");
                return null;
            }
            finally
            {
                if (bundle != null)
                {
                    try { bundle.Unload(false); }
                    catch (Exception ex) { Debug.LogWarning($"[AvatarIssue23] AssetBundle.Unload failed: {ex.Message}"); }
                }
            }
        }

        /// <summary>
        /// Waits for an AssetBundleCreateRequest to complete. We do not abort the underlying
        /// Unity request (it cannot be cancelled safely). The caller re-checks ct after this
        /// returns and unloads the bundle in its finally block.
        /// </summary>
        static async Task WaitForBundleRequestAsync(AssetBundleCreateRequest request)
        {
            if (request == null) return;
            while (!request.isDone)
                await Task.Yield();
        }

        // ---------------------------------------------------------------------------------
        // GLB/GLTF
        // ---------------------------------------------------------------------------------

        static async Task<GameObject> InstantiateGlbFromBytesAsync(byte[] data, string productId, CancellationToken ct)
        {
            if (data == null || data.Length == 0)
            {
                Debug.LogError($"[AvatarIssue23] InstantiateGlbFromBytesAsync: empty data for productId={productId}");
                return null;
            }

            try
            {
                Debug.Log($"[AvatarIssue23] InstantiateGlbFromBytesAsync: loading GLB from memory, size={data.Length} bytes, productId={productId}");

                var glbResult = await GlbImporter.ImportFromBytesAsync(data, productId, ct);

                // This method owns glbResult.RootObject from this point until it either
                // returns it to the caller (ownership transfer) or destroys it.
                return TakeOwnershipOfGlbResult(glbResult, productId, ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.LogError($"[AvatarIssue23] InstantiateGlbFromBytesAsync: exception while loading GLB for productId={productId}: {ex.Message}");
                return null;
            }
        }

        static async Task<GameObject> InstantiateGlbFromPathAsync(string path, string productId, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                Debug.LogError($"[AvatarIssue23] InstantiateGlbFromPathAsync: empty path for productId={productId}");
                return null;
            }

            if (!System.IO.File.Exists(path))
            {
                Debug.LogError($"[AvatarIssue23] InstantiateGlbFromPathAsync: file not found at '{path}' for productId={productId}");
                return null;
            }

            try
            {
                Debug.Log($"[AvatarIssue23] InstantiateGlbFromPathAsync: loading GLB from file '{path}', productId={productId}");

                var glbResult = await GlbImporter.ImportFromPathAsync(path, productId, ct);
                return TakeOwnershipOfGlbResult(glbResult, productId, ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.LogError($"[AvatarIssue23] InstantiateGlbFromPathAsync: exception while loading GLB for productId={productId}: {ex.Message}");
                return null;
            }
        }

        // ---------------------------------------------------------------------------------
        // Raw binary FBX (detected by content: "Kaydara FBX Binary  " header)
        // ---------------------------------------------------------------------------------

        /// <summary>
        /// Imports a raw binary FBX from memory. External textures cannot be resolved from
        /// bare FBX bytes (they live outside the file), so the model renders untextured with
        /// an explicit warning; the ZIP path (InstantiateArchive*) resolves textures from the
        /// archive. Ownership: TakeOwnershipOfFbxResult contract.
        /// </summary>
        static async Task<GameObject> InstantiateFbxFromBytesAsync(byte[] data, string productId, CancellationToken ct)
        {
            try
            {
                Debug.Log($"[AvatarIssue23] InstantiateFbxFromBytes: importing raw binary FBX ({data.Length} bytes) for productId={productId}. " +
                    "Note: external FBX textures cannot be resolved from bare bytes; the model may render untextured (use a ZIP archive to include textures).");
                var fbxResult = await FbxImporter.ImportFromBytesAsync(data, null, productId, ct);
                return TakeOwnershipOfFbxResult(fbxResult, productId, ct);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                Debug.LogError($"[AvatarIssue23] InstantiateFbxFromBytes: exception for productId={productId}: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Imports a raw binary FBX from a file. Texture references inside the FBX are
        /// resolved against the file's own directory (and subdirectories).
        /// </summary>
        static async Task<GameObject> InstantiateFbxFromPathAsync(string path, string productId, CancellationToken ct)
        {
            try
            {
                string textureDir = null;
                try { textureDir = System.IO.Path.GetDirectoryName(path); }
                catch (Exception) { /* keep null; the importer warns about unresolved textures */ }

                Debug.Log($"[AvatarIssue23] InstantiateFbxFromPath: importing binary FBX '{path}' for productId={productId}");
                var fbxResult = await FbxImporter.ImportFromPathAsync(path, textureDir, productId, ct);
                return TakeOwnershipOfFbxResult(fbxResult, productId, ct);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                Debug.LogError($"[AvatarIssue23] InstantiateFbxFromPath: exception for productId={productId}: {ex.Message}");
                return null;
            }
        }

        // ---------------------------------------------------------------------------------
        // ZIP archive (real Meta3D products: ZIP containing binary FBX + textures, or a GLB)
        // ---------------------------------------------------------------------------------

        static async Task<GameObject> InstantiateArchiveFromBytesAsync(byte[] data, string productId, CancellationToken ct)
        {
            if (data == null || data.Length == 0)
            {
                Debug.LogError($"[AvatarIssue23] InstantiateArchiveFromBytesAsync: empty data for productId={productId}");
                return null;
            }

            // Archive extraction needs a file on disk; stage the bytes in a temp file.
            string tempZip = null;
            try
            {
                tempZip = Path.Combine(Application.temporaryCachePath, $"AvatarZip_{Guid.NewGuid():N}.zip");
                Directory.CreateDirectory(Path.GetDirectoryName(tempZip));
                // WebGL: async FileStream I/O is backed by ThreadPool and hangs the
                // browser (WriteAllBytesAsync never completes). Write synchronously.
                ct.ThrowIfCancellationRequested();
                File.WriteAllBytes(tempZip, data);
                ct.ThrowIfCancellationRequested();
                return await InstantiateArchiveFromPathAsync(tempZip, productId, ct);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                Debug.LogError($"[AvatarIssue23] InstantiateArchiveFromBytesAsync: exception for productId={productId}: {ex.Message}");
                return null;
            }
            finally
            {
                if (tempZip != null)
                {
                    try { if (File.Exists(tempZip)) File.Delete(tempZip); }
                    catch (Exception ex) { Debug.LogWarning($"[AvatarIssue23] Failed to delete temp zip: {ex.Message}"); }
                }
            }
        }

        static async Task<GameObject> InstantiateArchiveFromPathAsync(string path, string productId, CancellationToken ct,
            string version = null, string cacheFolderName = null, bool fromCache = false)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                Debug.LogError($"[AvatarIssue23] InstantiateArchiveFromPathAsync: empty path for productId={productId}");
                return null;
            }

            if (!System.IO.File.Exists(path))
            {
                Debug.LogError($"[AvatarIssue23] InstantiateArchiveFromPathAsync: file not found at '{path}' for productId={productId}");
                return null;
            }

            AvatarArchiveService.ArchiveInspection inspection = null;
            try
            {
                ct.ThrowIfCancellationRequested();

                inspection = await AvatarArchiveService.ExtractAsync(path, productId, ct);
                ct.ThrowIfCancellationRequested();

                if (!inspection.Success)
                {
                    Debug.LogError($"[AvatarIssue23] Archive extraction failed for productId={productId}: {inspection.Error}");
                    if (fromCache)
                    {
                        // The cached archive is unusable (corrupt/truncated/caps). Without
                        // invalidation the checksum-validated entry would be served on every
                        // future attempt and the avatar could never recover. Removing the
                        // entry makes the next attempt re-download from the source.
                        AvatarCacheService.Invalidate(productId, version, cacheFolderName);
                        Debug.LogWarning($"[AvatarIssue23] Failed archive for productId={productId} was cached; cache entry invalidated so the next attempt re-downloads.");
                    }
                    return null;
                }

                GameObject modelGo;
                if (!string.IsNullOrEmpty(inspection.GlbPath))
                {
                    Debug.Log($"[AvatarIssue23] InstantiateArchiveFromPathAsync: importing extracted GLB '{inspection.GlbPath}'");
                    var glbResult = await GlbImporter.ImportFromPathAsync(inspection.GlbPath, productId, ct);
                    modelGo = TakeOwnershipOfGlbResult(glbResult, productId, ct);
                }
                else if (!string.IsNullOrEmpty(inspection.FbxPath))
                {
                    Debug.Log($"[AvatarIssue23] InstantiateArchiveFromPathAsync: importing extracted FBX '{inspection.FbxPath}'");
                    var fbxResult = await FbxImporter.ImportFromPathAsync(inspection.FbxPath, inspection.ExtractDir, productId, ct);
                    modelGo = TakeOwnershipOfFbxResult(fbxResult, productId, ct);
                }
                else
                {
                    Debug.LogError($"[AvatarIssue23] InstantiateArchiveFromPathAsync: archive for productId={productId} has no importable model: {inspection.Error}");
                    return null;
                }

                if (modelGo == null)
                {
                    Debug.LogError($"[AvatarIssue23] InstantiateArchiveFromPathAsync: model import failed for productId={productId}");
                    return null;
                }

                if (ct.IsCancellationRequested)
                {
                    SafeDestroy(modelGo);
                    modelGo = null;
                    throw new OperationCanceledException(ct);
                }

                return modelGo;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                Debug.LogError($"[AvatarIssue23] InstantiateArchiveFromPathAsync: exception for productId={productId}: {ex.Message}");
                return null;
            }
            finally
            {
                // The extracted files are fully consumed (texture bytes were read during
                // import); the temp directory is never needed again.
                AvatarArchiveService.CleanUp(inspection);
            }
        }

        /// <summary>
        /// FBX twin of TakeOwnershipOfGlbResult: on success transfers RootObject (plus its
        /// registered Mesh/Material/Texture assets via AvatarOwnedAssets) to the caller; on
        /// any failure or cancellation destroys everything.
        /// </summary>
        static GameObject TakeOwnershipOfFbxResult(FbxImporter.ImportResult fbxResult, string productId, CancellationToken ct)
        {
            if (fbxResult == null)
            {
                Debug.LogError($"[AvatarIssue23] TakeOwnershipOfFbxResult: fbxResult is null for productId={productId}");
                return null;
            }

            GameObject root = fbxResult.RootObject;
            bool transferred = false;
            try
            {
                if (ct.IsCancellationRequested)
                {
                    if (root != null) SafeDestroy(root);
                    root = null;
                    throw new OperationCanceledException(ct);
                }

                if (!fbxResult.Success || root == null)
                {
                    Debug.LogError($"[AvatarIssue23] FBX import failed for productId={productId}: {fbxResult.Error}");
                    if (root != null) SafeDestroy(root);
                    root = null;
                    DestroyFbxImportedAssets(fbxResult);
                    return null;
                }

                FixShadersForURP(root);

                // Capture counts before RegisterFbxImportedAssets clears the
                // result lists (ownership transfer empties them).
                int readyTextures = fbxResult.Textures != null ? fbxResult.Textures.Count : 0;
                int readyMaterials = fbxResult.Materials != null ? fbxResult.Materials.Count : 0;
                RegisterFbxImportedAssets(root, fbxResult);

                Debug.Log($"[AvatarIssue23] FBX ownership ready for productId={productId} | textures={readyTextures} | assigned={fbxResult.TextureAssigned} | materials={readyMaterials}");

                transferred = true;
                return root;
            }
            catch (OperationCanceledException)
            {
                if (!transferred && root != null) SafeDestroy(root);
                DestroyFbxImportedAssets(fbxResult);
                throw;
            }
            catch (Exception ex)
            {
                Debug.LogError($"[AvatarIssue23] FBX post-processing failed for productId={productId}: {ex.Message}");
                if (!transferred && root != null) SafeDestroy(root);
                DestroyFbxImportedAssets(fbxResult);
                return null;
            }
        }

        static void RegisterFbxImportedAssets(GameObject root, FbxImporter.ImportResult fbxResult)
        {
            if (root == null || fbxResult == null) return;

            bool hasMaterials = fbxResult.Materials != null && fbxResult.Materials.Count > 0;
            bool hasTextures = fbxResult.Textures != null && fbxResult.Textures.Count > 0;
            bool hasMeshes = fbxResult.Meshes != null && fbxResult.Meshes.Count > 0;
            if (!hasMaterials && !hasTextures && !hasMeshes) return;

            AvatarOwnedAssets tracker = root.GetComponent<AvatarOwnedAssets>();
            if (tracker == null) tracker = root.AddComponent<AvatarOwnedAssets>();

            tracker.RegisterMaterials(fbxResult.Materials);
            tracker.RegisterTextures(fbxResult.Textures);
            tracker.RegisterMeshes(fbxResult.Meshes);

            // Transfer ownership: clear the importer's lists after transfer so they cannot
            // be destroyed again later (e.g., in error paths).
            if (fbxResult.Materials != null) fbxResult.Materials.Clear();
            if (fbxResult.Textures != null) fbxResult.Textures.Clear();
            if (fbxResult.Meshes != null) fbxResult.Meshes.Clear();
        }

        static void DestroyFbxImportedAssets(FbxImporter.ImportResult fbxResult)
        {
            if (fbxResult == null) return;

            if (fbxResult.Materials != null)
            {
                for (int i = 0; i < fbxResult.Materials.Count; i++) SafeDestroy(fbxResult.Materials[i]);
                fbxResult.Materials.Clear();
            }

            if (fbxResult.Textures != null)
            {
                for (int i = 0; i < fbxResult.Textures.Count; i++) SafeDestroy(fbxResult.Textures[i]);
                fbxResult.Textures.Clear();
            }

            if (fbxResult.Meshes != null)
            {
                for (int i = 0; i < fbxResult.Meshes.Count; i++) SafeDestroy(fbxResult.Meshes[i]);
                fbxResult.Meshes.Clear();
            }
        }

        /// <summary>
        /// Takes temporary ownership of the ImportResult.RootObject. On success, transfers it to
        /// the caller by returning it. On any failure path (cancellation, importer failure,
        /// shader fixup exception), destroys the object so nothing leaks.
        /// </summary>
        static GameObject TakeOwnershipOfGlbResult(GlbImporter.ImportResult glbResult, string productId, CancellationToken ct)
        {
            if (glbResult == null)
            {
                Debug.LogError($"[AvatarIssue23] TakeOwnershipOfGlbResult: glbResult is null for productId={productId}");
                return null;
            }
            
            GameObject root = glbResult.RootObject;
            bool transferred = false;
            try
            {
                if (ct.IsCancellationRequested)
                {
                    if (root != null) SafeDestroy(root);
                    root = null;
                    throw new OperationCanceledException(ct);
                }

                if (!glbResult.Success || root == null)
                {
                    Debug.LogError($"[AvatarIssue23] GLB import failed for productId={productId}: {glbResult.Error}");
                    if (root != null) SafeDestroy(root);
                    root = null;
                    DestroyImportedAssets(glbResult);
                    return null;
                }

                FixShadersForURP(root);
                RegisterImportedAssets(root, glbResult);

                transferred = true;
                return root;
            }
            catch (OperationCanceledException)
            {
                if (!transferred && root != null) SafeDestroy(root);
                DestroyImportedAssets(glbResult);
                throw;
            }
            catch (Exception ex)
            {
                Debug.LogError($"[AvatarIssue23] GLB post-processing failed for productId={productId}: {ex.Message}");
                if (!transferred && root != null) SafeDestroy(root);
                DestroyImportedAssets(glbResult);
                return null;
            }
        }

        /// <summary>
        /// Hands the importer-created Materials/Textures/Meshes to the model so they are
        /// destroyed with it. They are NOT children of the model and are not covered by
        /// Destroy(GameObject), so without this they leak on every avatar swap.
        ///
        /// Ownership contract:
        ///   - Before this call: DestroyImportedAssets owns the importer objects.
        ///   - After this call: AvatarOwnedAssets owns them, and destroying the model
        ///     releases them.
        ///   - The two sets never overlap: renderer.materials (called by FixShadersForURP)
        ///     returns fresh copies that are not present in ImportResult.Materials, so the
        ///     tracker and DestroyImportedAssets cannot release the same object twice.
        ///   - DestroyImportedAssets must clear its lists AFTER transferring ownership
        ///     to AvatarOwnedAssets, otherwise the same object could be destroyed twice.
        /// </summary>
        static void RegisterImportedAssets(GameObject root, GlbImporter.ImportResult glbResult)
        {
            if (root == null || glbResult == null) return;

            bool hasMaterials = glbResult.Materials != null && glbResult.Materials.Count > 0;
            bool hasTextures = glbResult.Textures != null && glbResult.Textures.Count > 0;
            bool hasMeshes = glbResult.Meshes != null && glbResult.Meshes.Count > 0;
            if (!hasMaterials && !hasTextures && !hasMeshes) return;

            AvatarOwnedAssets tracker = root.GetComponent<AvatarOwnedAssets>();
            if (tracker == null) tracker = root.AddComponent<AvatarOwnedAssets>();

            tracker.RegisterMaterials(glbResult.Materials);
            tracker.RegisterTextures(glbResult.Textures);
            tracker.RegisterMeshes(glbResult.Meshes);

            // Transfer ownership: clear the importer's lists after transfer
            // so they cannot be destroyed again later (e.g., in error paths)
            if (glbResult.Materials != null) glbResult.Materials.Clear();
            if (glbResult.Textures != null) glbResult.Textures.Clear();
            if (glbResult.Meshes != null) glbResult.Meshes.Clear();
        }

        static void DestroyImportedAssets(GlbImporter.ImportResult glbResult)
        {
            if (glbResult == null) return;

            if (glbResult.Materials != null)
            {
                for (int i = 0; i < glbResult.Materials.Count; i++) SafeDestroy(glbResult.Materials[i]);
                glbResult.Materials.Clear();
            }

            if (glbResult.Textures != null)
            {
                for (int i = 0; i < glbResult.Textures.Count; i++) SafeDestroy(glbResult.Textures[i]);
                glbResult.Textures.Clear();
            }

            if (glbResult.Meshes != null)
            {
                for (int i = 0; i < glbResult.Meshes.Count; i++) SafeDestroy(glbResult.Meshes[i]);
                glbResult.Meshes.Clear();
            }
        }

        // ---------------------------------------------------------------------------------
        // AssetBundle extraction
        // ---------------------------------------------------------------------------------

        /// <summary>
        /// Extracts the main GameObject asset from an AssetBundle and returns an instantiated
        /// clone. The returned clone is owned by the caller on success. On any failure after
        /// Instantiate (naming, shader fixup, ...), the clone is destroyed before returning null.
        ///
        /// Selection priority (higher first):
        ///   1. HasPriorityKeyword (avatar/player/character/skin)
        ///   2. IsRootLevel (no '/' in asset name)
        ///   3. MatchesProductId (name contains productId)
        ///   4. Shorter name
        ///
        /// Ambiguity: if the top two candidates tie on ALL criteria above (including name
        /// length), we refuse to guess and return null with a clear error. Extend the rule
        /// only after inspecting real bundles.
        /// </summary>
        static GameObject ExtractMainAssetFromBundle(AssetBundle bundle, string productId, CancellationToken ct)
        {
            if (bundle == null)
            {
                Debug.LogError($"[AvatarIssue23] ExtractMainAssetFromBundle: bundle is null for productId={productId}");
                return null;
            }

            string[] assetNames = bundle.GetAllAssetNames();
            if (assetNames == null || assetNames.Length == 0)
            {
                Debug.LogError($"[AvatarIssue23] ExtractMainAssetFromBundle: AssetBundle contains no assets for productId={productId}");
                return null;
            }

            Debug.Log($"[AvatarIssue23] ExtractMainAssetFromBundle: AssetBundle has {assetNames.Length} asset(s) for productId={productId}");

            var candidates = new List<AssetCandidate>();
            foreach (string name in assetNames)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var asset = bundle.LoadAsset(name);
                    if (asset is GameObject go)
                    {
                        candidates.Add(new AssetCandidate
                        {
                            Name = name,
                            Asset = go,
                            IsRootLevel = !name.Contains("/") && !name.Contains("\\"),
                            HasPriorityKeyword = ContainsPriorityKeyword(name),
                            MatchesProductId = !string.IsNullOrEmpty(productId) &&
                                               name.IndexOf(productId, StringComparison.OrdinalIgnoreCase) >= 0,
                        });
                    }
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[AvatarIssue23] ExtractMainAssetFromBundle: failed to load asset '{name}': {ex.Message}");
                }
            }

            if (candidates.Count == 0)
            {
                Debug.LogError($"[AvatarIssue23] ExtractMainAssetFromBundle: no GameObject assets found in AssetBundle for productId={productId}");
                return null;
            }

            candidates.Sort((a, b) =>
            {
                int cmp = b.HasPriorityKeyword.CompareTo(a.HasPriorityKeyword);
                if (cmp != 0) return cmp;
                cmp = b.IsRootLevel.CompareTo(a.IsRootLevel);
                if (cmp != 0) return cmp;
                cmp = b.MatchesProductId.CompareTo(a.MatchesProductId);
                if (cmp != 0) return cmp;
                return a.Name.Length.CompareTo(b.Name.Length);
            });

            var top = candidates[0];
            if (candidates.Count > 1)
            {
                var next = candidates[1];
                bool tie = top.HasPriorityKeyword == next.HasPriorityKeyword &&
                           top.IsRootLevel == next.IsRootLevel &&
                           top.MatchesProductId == next.MatchesProductId &&
                           top.Name.Length == next.Name.Length;
                if (tie)
                {
                    Debug.LogError($"[AvatarIssue23] ExtractMainAssetFromBundle: ambiguous asset selection for productId={productId}. Top candidates: '{top.Name}' vs '{next.Name}'.");
                    return null;
                }
            }

            GameObject prefab = top.Asset;
            GameObject instance = null;
            bool transferred = false;
            try
            {
                instance = UnityEngine.Object.Instantiate(prefab);
                if (instance == null)
                {
                    Debug.LogError($"[AvatarIssue23] ExtractMainAssetFromBundle: failed to instantiate prefab '{top.Name}' for productId={productId}");
                    return null;
                }

                instance.name = $"Avatar_{productId}";
                FixShadersForURP(instance);

                transferred = true;
                return instance;
            }
            catch (Exception ex)
            {
                Debug.LogError($"[AvatarIssue23] ExtractMainAssetFromBundle: exception while instantiating '{top.Name}' for productId={productId}: {ex.Message}");
                return null;
            }
            finally
            {
                // If we never transferred ownership, destroy the clone so it does not leak.
                if (!transferred && instance != null)
                    SafeDestroy(instance);
            }
        }

        // ---------------------------------------------------------------------------------
        // URP shader fixup
        // ---------------------------------------------------------------------------------

        static void FixShadersForURP(GameObject root)
        {
            if (root == null) return;

            AvatarOwnedAssets tracker = null;

            var renderers = root.GetComponentsInChildren<Renderer>(true);
            foreach (var renderer in renderers)
            {
                if (renderer == null) continue;

                // Start from sharedMaterials to avoid unnecessary material instancing.
                var shared = renderer.sharedMaterials;
                if (shared == null || shared.Length == 0) continue;

                bool instanced = false;
                Material[] working = shared;

                for (int i = 0; i < working.Length; i++)
                {
                    Material m = working[i];
                    if (m == null) continue;

                    var shader = m.shader;
                    if (shader == null) continue;

                    string shaderName = shader.name;
                    string urpShaderName = GetURPShaderEquivalent(shaderName);
                    if (string.IsNullOrEmpty(urpShaderName)) continue;

                    Shader urpShader = Shader.Find(urpShaderName);
                    if (urpShader == null) continue;

                    if (!instanced)
                    {
                        // renderer.materials creates per-renderer copies that are NOT
                        // destroyed with the GameObject. Register them immediately, before
                        // any further work can throw: a copy created here must never leak,
                        // even if a later iteration fails.
                        working = renderer.materials;
                        instanced = true;

                        if (tracker == null)
                        {
                            tracker = root.GetComponent<AvatarOwnedAssets>();
                            if (tracker == null) tracker = root.AddComponent<AvatarOwnedAssets>();
                        }
                        tracker.RegisterMaterials(working);
                    }

                    working[i].shader = urpShader;
                    Debug.Log($"[AvatarIssue23] FixShadersForURP: replaced incompatible shader '{shaderName}' with '{urpShaderName}' on {renderer.name}");
                }

                if (instanced)
                {
                    // Safe default for dynamic avatars: disable GPU instancing.
                    // The instances are owned by AvatarOwnedAssets on the avatar root and
                    // destroyed with the avatar; see AvatarOwnedAssets.
                    for (int i = 0; i < working.Length; i++)
                    {
                        if (working[i] != null) working[i].enableInstancing = false;
                    }
                }
            }
        }

        static string GetURPShaderEquivalent(string builtinShaderName)
        {
            if (string.IsNullOrEmpty(builtinShaderName)) return null;

            if (builtinShaderName.StartsWith("Universal Render Pipeline/", StringComparison.Ordinal) ||
                builtinShaderName.StartsWith("URP/", StringComparison.Ordinal) ||
                builtinShaderName.StartsWith("HDRP/", StringComparison.Ordinal))
            {
                return null;
            }

            if (builtinShaderName == "Standard" || builtinShaderName == "Standard (Specular setup)")
                return "Universal Render Pipeline/Lit";

            if (builtinShaderName == "Unlit/Texture" || builtinShaderName == "Unlit/Transparent" ||
                builtinShaderName == "Unlit/Color" || builtinShaderName.StartsWith("Unlit/", StringComparison.Ordinal))
                return "Universal Render Pipeline/Unlit";

            if (builtinShaderName.StartsWith("Legacy Shaders/", StringComparison.Ordinal))
                return "Universal Render Pipeline/Lit";

            if (builtinShaderName.StartsWith("Mobile/", StringComparison.Ordinal))
                return "Universal Render Pipeline/SimpleLit";

            if (builtinShaderName.StartsWith("Particles/", StringComparison.Ordinal))
                return "Universal Render Pipeline/Particles/Lit";

            if (builtinShaderName == "Sprites/Default" || builtinShaderName.StartsWith("Sprites/", StringComparison.Ordinal))
                return "Universal Render Pipeline/2D/Sprite-Lit-Default";

            if (builtinShaderName == "UI/Default" || builtinShaderName.StartsWith("UI/", StringComparison.Ordinal))
                return "Universal Render Pipeline/UI/Lit";

            return null;
        }

        // ---------------------------------------------------------------------------------
        // Helpers
        // ---------------------------------------------------------------------------------

        /// <summary>
        /// Lifecycle-aware destruction (Issue 23): EditMode (editor, not playing) uses
        /// DestroyImmediate because UnityEngine.Object.Destroy is deferred and rejected
        /// in the editor ("Destroy may not be called from edit mode!"); PlayMode keeps
        /// the deferred Destroy. Null and already-destroyed objects are ignored (Unity's
        /// overloaded == null covers "fake null" references, preventing double
        /// destruction) and persistent assets on disk are never destroyed.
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
            catch (Exception ex) { Debug.LogWarning($"[AvatarIssue23] SafeDestroy failed: {ex.Message}"); }
        }

        static bool ContainsPriorityKeyword(string name)
        {
            string lower = name.ToLowerInvariant();
            return lower.Contains("avatar") || lower.Contains("player") || lower.Contains("character") || lower.Contains("skin");
        }

        private class AssetCandidate
        {
            public string Name;
            public GameObject Asset;
            public bool IsRootLevel;
            public bool HasPriorityKeyword;
            public bool MatchesProductId;
        }
    }
}