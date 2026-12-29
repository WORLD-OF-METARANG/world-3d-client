using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace Network_A.Avatar
{
    /// <summary>
    /// Dedicated SkinAvatar selection flow: the ONLY entry point that downloads/imports/applies
    /// a SkinAvatar model. Browsing (selector open, category/product retrieval, card generation,
    /// preview images, grid scrolling) never reaches this class — lazy loading by construction.
    ///
    /// Selection steps (verified pipeline, all reused — no parallel download/import system):
    ///   1. Validate the selected product id, download URL and player target.
    ///   2. Register a per-player+product in-flight claim (duplicate button events are rejected).
    ///   3. Check the cache (AvatarCacheService, product-based stable id + checksum sidecar):
    ///      a valid entry is REUSED (no download), an invalid entry is invalidated by the
    ///      cache service and re-downloaded.
    ///   4. Download ONLY the selected asset through AvatarDownloadService (shared in-flight
    ///      per URL, streamed to disk, size caps, magic-byte format detection).
    ///   5. Verify + extract the ZIP through AvatarArchiveService (integrity caps, safe paths).
    ///   6. Import the model (FBX/GLT) through AvatarApplyService and hand it to
    ///      MetaAvatarApplier.ApplyRuntimeAvatar — the previous visual stays in place until
    ///      the new model is ready; on failure it is preserved.
    ///   7. Log the SkinAvatar selection report (product id, download URL source without any
    ///      token/query, downloaded size, extraction result, model file, cache location,
    ///      failure reason).
    ///
    /// Network sync is NOT owned here: the caller commits the selection through
    /// MetaAvatarNetSync after this returns true (keeps authority handling in one place).
    /// </summary>
    public static class SkinAvatarApplyFlow
    {
        public const string LogPrefix = "[SkinAvatar]";

        /// <summary>Log sink used by the selector (defaults to Unity console).</summary>
        public static Action<string> LogSink = message => Debug.Log(message);

        /// <summary>Stage of the most recent failed selection ("download", "import", ...), or null.</summary>
        public static string LastFailureStage { get; private set; }

        /// <summary>Full user-displayable reason for the most recent failed selection, or null.</summary>
        public static string LastFailureMessage { get; private set; }

        // In-flight selection registry. Key: player instance id + "|" + productId + "|" + version.
        // Prevents duplicate button events from launching a second download/apply for the same
        // selection while one is already running.
        static readonly object flightGate = new object();
        static readonly HashSet<string> inFlightSelections = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>Number of selections currently in flight (test/diagnostic surface).</summary>
        public static int ActiveSelectionCount
        {
            get { lock (flightGate) return inFlightSelections.Count; }
        }

        /// <summary>
        /// True when a selection is currently in flight for the given player+product+version.
        /// </summary>
        public static bool IsInFlight(GameObject playerRoot, string productId, string version = null)
        {
            if (playerRoot == null) return false;
            lock (flightGate)
                return inFlightSelections.Contains(BuildKey(playerRoot, productId, version));
        }

        /// <summary>
        /// Claims the in-flight slot for player+product+version. Returns false when a
        /// selection for the same slot is already running (duplicate event protection).
        /// Public because the selector and tests use the same contract as SelectAndApplyAsync.
        /// </summary>
        public static bool TryBeginSelection(GameObject playerRoot, string productId, string version = null)
        {
            if (playerRoot == null || string.IsNullOrWhiteSpace(productId)) return false;

            string key = BuildKey(playerRoot, productId, version);
            lock (flightGate)
            {
                if (!inFlightSelections.Add(key)) return false;
            }
            return true;
        }

        /// <summary>Releases the in-flight slot claimed by TryBeginSelection.</summary>
        public static void EndSelection(GameObject playerRoot, string productId, string version = null)
        {
            if (playerRoot == null || string.IsNullOrWhiteSpace(productId)) return;

            string key = BuildKey(playerRoot, productId, version);
            lock (flightGate)
            {
                inFlightSelections.Remove(key);
            }
        }

        /// <summary>
        /// Full selection flow. Returns true only when the model is downloaded/extracted/
        /// imported AND applied to the player's MetaAvatarApplier. Every failure path logs a
        /// reason and leaves the previous avatar untouched.
        /// </summary>
        public static async Task<bool> SelectAndApplyAsync(
            GameObject playerRoot,
            string productId,
            string version,
            string downloadUrl,
            string cacheFolderName,
            CancellationToken ct,
            IProgress<float> progress = null)
        {
            // 1. Validation ------------------------------------------------------------
            if (playerRoot == null)
            {
                LogSelection("Select failed: no local player target was provided.");
                return false;
            }
            if (string.IsNullOrWhiteSpace(productId))
            {
                LogSelection("Select failed: the product id is empty.");
                return false;
            }
            if (string.IsNullOrWhiteSpace(downloadUrl))
            {
                LogSelection("Select failed: no download URL is available for product " + productId.Trim() + ".");
                return false;
            }

            downloadUrl = Model3dStorageUrlResolver.Resolve(downloadUrl);
            string safeProductId = productId.Trim();
            string safeVersion = version ?? string.Empty;

            // 2. Duplicate-event guard -------------------------------------------------
            if (!TryBeginSelection(playerRoot, safeProductId, safeVersion))
            {
                LogSelection("Select ignored: a selection for product " + safeProductId +
                             " is already in flight for this player.");
                return false;
            }

            try
            {
                ct.ThrowIfCancellationRequested();

                // 3. Cache check --------------------------------------------------------
                string cachePath = AvatarCacheService.GetCachePath(safeProductId, safeVersion, cacheFolderName);
                bool cacheHit = AvatarCacheService.IsCached(safeProductId, safeVersion, cacheFolderName);
                LogSelection("Selected product " + safeProductId +
                             " | download source: " + DescribeDownloadSource(downloadUrl) +
                             (cacheHit
                                 ? " | cache hit: reusing " + cachePath
                                 : " | cache miss: the model will be downloaded now (lazy, selected asset only)."));

                // 4-6. Download (selected asset only) -> extract -> import -> apply.
                // AvatarApplyService owns the per-player lock, shared download dedup,
                // ZIP verification/extraction, FBX/GLB import, URP fixup and the
                // ownership contract; failure keeps the previous visual.
                AvatarApplyService.ApplyResult applyResult = await AvatarApplyService.ApplyWithResultAsync(
                    playerRoot,
                    safeProductId,
                    safeVersion,
                    downloadUrl,
                    cacheFolderName,
                    ct,
                    progress);

                if (!applyResult.Success)
                {
                    string stage = string.IsNullOrWhiteSpace(applyResult.Stage)
                        ? "apply"
                        : applyResult.Stage.Trim();
                    string reason = string.IsNullOrWhiteSpace(applyResult.Error)
                        ? "No failure reason was provided."
                        : applyResult.Error.Trim();

                    LastFailureStage = stage;
                    LastFailureMessage = reason;
                    LogSelection("Apply failed for product " + safeProductId + " at stage '" + stage +
                                 "': " + reason + "; the previous avatar was kept.");
                    return false;
                }

                LastFailureStage = null;
                LastFailureMessage = null;

                // 7. Selection report ---------------------------------------------------
                AvatarCacheService.CacheEntryMetadata metadata =
                    AvatarCacheService.ReadMetadata(safeProductId, safeVersion, cacheFolderName);
                LogSelection("Applied SkinAvatar product " + safeProductId +
                             " | format=" + (metadata != null ? metadata.Format : "unknown") +
                             " | file size=" + (metadata != null ? metadata.FileSize : 0) + " bytes" +
                             " | cache location: " + cachePath);
                return true;
            }
            catch (OperationCanceledException)
            {
                LogSelection("Selection of product " + safeProductId + " was cancelled.");
                throw;
            }
            finally
            {
                EndSelection(playerRoot, safeProductId, safeVersion);
            }
        }

        static string BuildKey(GameObject playerRoot, string productId, string version)
        {
            return playerRoot.GetInstanceID() + "|" + productId + "|" + (version ?? string.Empty);
        }

        /// <summary>
        /// Download URL source for logs: scheme + host + path only. The query string is
        /// stripped so any token/signed parameter never lands in a log line.
        /// </summary>
        public static string DescribeDownloadSource(string downloadUrl)
        {
            if (string.IsNullOrWhiteSpace(downloadUrl)) return "<empty>";
            string withoutQuery = downloadUrl;
            int queryIndex = withoutQuery.IndexOf('?');
            if (queryIndex >= 0) withoutQuery = withoutQuery.Substring(0, queryIndex);
            int fragmentIndex = withoutQuery.IndexOf('#');
            if (fragmentIndex >= 0) withoutQuery = withoutQuery.Substring(0, fragmentIndex);
            return withoutQuery;
        }

        static void LogSelection(string message)
        {
            try
            {
                var sink = LogSink;
                if (sink != null) sink(LogPrefix + " " + message);
                else Debug.Log(LogPrefix + " " + message);
            }
            catch (Exception ex)
            {
                Debug.LogWarning(LogPrefix + " Log sink failed: " + ex.Message);
            }
        }
    }
}
