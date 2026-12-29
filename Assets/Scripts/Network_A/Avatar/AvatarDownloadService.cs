using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace Network_A.Avatar
{
    public static class AvatarDownloadService
    {
        public struct DownloadResult
        {
            public bool Success;
            public string LocalPath;
            public string Error;
            public string Format;

            /// <summary>
            /// Reserved for potential future in-memory import paths.
            /// In the current implementation this is ALWAYS null: downloads stream to
            /// the cache and are returned via LocalPath. Callers must not rely on
            /// RawData being populated.
            /// </summary>
            public byte[] RawData;
        }

        sealed class SharedDownload
        {
            public Task<DownloadResult> Task;
            public float Progress;

            // Issue 23 cancellation contract:
            //   - Waiters counts the callers currently consuming this shared download.
            //   - A caller that cancels detaches. The underlying UnityWebRequest is
            //     aborted ONLY when the last waiter detaches, so a second/third caller
            //     on the same product still gets one real download (dedup preserved).
            //   - AbortRequested prevents a second abort/removal race.
            public int Waiters;
            public bool AbortRequested;
            public readonly CancellationTokenSource AbortSource = new CancellationTokenSource();
        }

        static readonly object DownloadLock = new object();
        static readonly Dictionary<string, SharedDownload> InFlight = new Dictionary<string, SharedDownload>();

        // Upper bound on a single downloaded file. Above this the download is aborted
        // to protect mobile memory/storage. The download streams to disk, so this is a
        // policy limit, not an in-memory buffer.
        const int DefaultMaxDownloadBytes = 100 * 1024 * 1024;

        // Issue 23: the timeout is an INACTIVITY (stall) budget, not a total-download
        // deadline. Real products are 4-22 MB ZIP archives; on slow links a healthy
        // download can legitimately take many minutes. The configured value is the
        // TOTAL tolerated silence across automatic HTTP Range reconnects (the downloader
        // reconnects after 30 s without bytes and resumes from the partial file).
        const int DefaultTimeoutSeconds = 300;
        const int MinTimeoutSeconds = 5;
        const int MaxTimeoutSeconds = 1800;

        // UnityWebRequest.timeout is a TOTAL deadline, not an inactivity timer.
        // Setting it to 0 does NOT disable the timeout in Unity 6000: the request
        // still aborts after Unity's internal default (~120 s) while large avatar
        // archives (20+ MB) are still streaming. The real inactivity (stall)
        // timeout is enforced separately in the progress loop, so this total
        // deadline is kept generous (1 hour) and only bounds pathological hangs.
        const int MaxTotalRequestTimeoutSeconds = 3600;

        static readonly string[] SupportedFormats = { "glb", "gltf", "zip", "assetbundle" };

        // IMPORTANT: This method must be called from the Unity main thread, because
        // UnityWebRequest cannot be driven from arbitrary background threads.
        public static async Task<DownloadResult> DownloadAsync(
            string downloadUrl,
            string productId,
            string version = null,
            string cacheFolderName = null,
            int timeoutSeconds = DefaultTimeoutSeconds,
            CancellationToken ct = default,
            IProgress<float> progress = null,
            int maxDownloadBytes = DefaultMaxDownloadBytes,
            string expectedFormat = null)
        {
            if (string.IsNullOrWhiteSpace(downloadUrl))
                return Fail("Download URL is empty");
            downloadUrl = Model3dStorageUrlResolver.Resolve(downloadUrl);
            if (string.IsNullOrWhiteSpace(productId))
                return Fail("Product ID is empty");
            if (maxDownloadBytes <= 0)
                return Fail("Maximum download size must be greater than zero.");
            if (!string.IsNullOrEmpty(expectedFormat) && !IsUsableFormat(expectedFormat))
                return Fail($"Expected format '{expectedFormat}' is not supported.");

            string cachePath = AvatarCacheService.GetCachePath(productId, version, cacheFolderName);

            // Cache hit: read the stored metadata (format, size) instead of re-deriving
            // the format from a URL that may have no recognizable extension.
            if (AvatarCacheService.IsCached(productId, version, cacheFolderName))
            {
                string cachedFormat = ResolveCachedFormat(productId, version, cacheFolderName, downloadUrl, cachePath);
                if (cachedFormat != "unknown")
                {
                    progress?.Report(1f);
                    return Ok(cachePath, cachedFormat);
                }

                // The entry exists but its format cannot be established. Serving it
                // would risk interpreting bytes with the wrong loader, so drop it.
                Debug.LogWarning($"[AvatarIssue23] Cache hit without a usable format; invalidating and re-downloading. CachedPath: {cachePath}");
                AvatarCacheService.Invalidate(productId, version, cacheFolderName);
            }

            // The in-flight key includes the URL hash so two different URLs for the
            // same product are not merged into one shared download.
            string inFlightKey = cachePath + "|" + HashUrl(downloadUrl);

            SharedDownload shared;
            lock (DownloadLock)
            {
                if (!InFlight.TryGetValue(inFlightKey, out shared))
                {
                    shared = new SharedDownload();
                    InFlight.Add(inFlightKey, shared);
                    // Shared download is not tied to any single caller's ct: while at
                    // least one caller is waiting it must continue (dedup). The abort
                    // token is cancelled only when the LAST waiter detaches.
                    shared.Task = DownloadToDiskAsync(
                        downloadUrl,
                        productId,
                        version,
                        cacheFolderName,
                        timeoutSeconds,
                        maxDownloadBytes,
                        shared,
                        expectedFormat,
                        shared.AbortSource.Token);
                    _ = RemoveWhenCompleteAsync(inFlightKey, shared);
                }

                shared.Waiters++;
            }

            bool detached = false;
            try
            {
                while (!shared.Task.IsCompleted)
                {
                    progress?.Report(shared.Progress);
                    if (ct.IsCancellationRequested)
                    {
                        // Issue 23: cancellation must actually stop in-flight work
                        // once this caller is the last consumer. The shared download
                        // stays alive when other callers are still waiting on it.
                        DetachWaiter(inFlightKey, shared, abortIfLast: true);
                        detached = true;
                        ct.ThrowIfCancellationRequested();
                    }
                    await Task.Yield();
                }

                DownloadResult final = await shared.Task;
                if (final.Success)
                    progress?.Report(1f);
                return final;
            }
            finally
            {
                if (!detached)
                    DetachWaiter(inFlightKey, shared, abortIfLast: false);
            }
        }

        /// <summary>
        /// Removes this caller from a shared download. The last departing caller aborts
        /// the underlying request and removes the in-flight entry immediately so a new
        /// selection starts a clean download instead of joining an aborted one.
        /// </summary>
        static void DetachWaiter(string inFlightKey, SharedDownload shared, bool abortIfLast)
        {
            bool abort = false;
            lock (DownloadLock)
            {
                if (shared.Waiters > 0) shared.Waiters--;

                if (abortIfLast && shared.Waiters == 0 && !shared.AbortRequested &&
                    shared.Task != null && !shared.Task.IsCompleted)
                {
                    shared.AbortRequested = true;
                    abort = true;

                    if (InFlight.TryGetValue(inFlightKey, out SharedDownload current) &&
                        ReferenceEquals(current, shared))
                        InFlight.Remove(inFlightKey);
                }
            }

            if (!abort) return;

            try { shared.AbortSource.Cancel(); }
            catch (Exception ex)
            {
                Debug.LogWarning("[AvatarIssue23] Failed to signal shared download abort: " + ex.Message);
            }
        }

        /// <summary>
        /// Resolves the format of an already-cached file. Prefers the stored metadata;
        /// falls back to the URL only when metadata is missing/stale, and repairs the
        /// metadata in that case so later cache hits are URL-independent.
        /// </summary>
        static string ResolveCachedFormat(
            string productId,
            string version,
            string cacheFolderName,
            string downloadUrl,
            string cachePath)
        {
            AvatarCacheService.CacheEntryMetadata metadata =
                AvatarCacheService.ReadMetadata(productId, version, cacheFolderName);

            if (metadata != null &&
                IsUsableFormat(metadata.Format) &&
                string.Equals(metadata.ProductId, productId, StringComparison.Ordinal) &&
                TryGetFileSize(cachePath, out long size) && size > 0 && metadata.FileSize == size)
            {
                return metadata.Format;
            }

            string fromUrl = DetectFormatFromUrl(downloadUrl);
            if (fromUrl == "unknown")
                return "unknown";

            // Write metadata only when we have a valid format (detected from URL or headers).
            // This repairs stale cache entries where a file exists but metadata is missing/corrupt.
            AvatarCacheService.WriteMetadata(productId, version, new AvatarCacheService.CacheEntryMetadata
            {
                ProductId = productId,
                Version = version ?? string.Empty,
                Format = fromUrl,
                FileSize = TryGetFileSize(cachePath, out long cachedSize) ? cachedSize : 0,
                SourceUrlHash = HashUrl(downloadUrl),
                DownloadedAtUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
            }, cacheFolderName);

            return fromUrl;
        }

        static async Task<DownloadResult> DownloadToDiskAsync(
            string downloadUrl,
            string productId,
            string version,
            string cacheFolderName,
            int timeoutSeconds,
            int maxDownloadBytes,
            SharedDownload shared,
            string expectedFormat,
            CancellationToken abortToken)
        {
            string cachePath = AvatarCacheService.GetCachePath(productId, version, cacheFolderName);
            string tempPath = null;

            // Issue 23 (resume): one TCP connection can go silent part-way through a
            // large ZIP. The avatar server supports byte ranges (Accept-Ranges: bytes),
            // so a silent connection is not a failed download: reconnect and resume from
            // the bytes already on disk. The configured timeout is the TOTAL tolerated
            // silence across attempts; each reconnect happens sooner so the user does not
            // stare at a frozen progress bar for minutes.
            const int MaxAttempts = 32;
            const int ReconnectAfterSilenceSeconds = 30;

            try
            {
                string cacheDir = Path.GetDirectoryName(cachePath);
                if (!string.IsNullOrEmpty(cacheDir))
                    Directory.CreateDirectory(cacheDir);

                // Temp file lives next to the final cache file so the commit is a
                // same-volume move. It is removed on success and on final failure.
                tempPath = cachePath + ".part_" + Guid.NewGuid().ToString("N");

                int silenceBudgetSeconds = Mathf.Clamp(timeoutSeconds, MinTimeoutSeconds, MaxTimeoutSeconds);
                var totalClock = Stopwatch.StartNew();
                var silenceClock = Stopwatch.StartNew();
                long resumeOffset = 0;
                long totalExpected = -1;
                string lastTransportError = null;
                string lastContentType = null;
                string lastContentDisposition = null;
                bool resumeSupported = true;
                bool resumedAtLeastOnce = false;

                for (int attempt = 1; attempt <= MaxAttempts; attempt++)
                {
                    if (abortToken.IsCancellationRequested)
                    {
                        string cancelled = "Download cancelled: no callers are waiting for this shared download.";
                        Debug.LogWarning(
                            $"[AvatarIssue23] {cancelled} | productId={productId} | url={downloadUrl} | received={resumeOffset} | elapsed={totalClock.Elapsed.TotalSeconds:F1}s | partialFile=discarded");
                        return Fail(cancelled);
                    }

                    if (resumeOffset > 0 && !File.Exists(tempPath))
                    {
                        Debug.LogWarning(
                            $"[AvatarIssue23] Partial download is missing; restarting from byte 0 | productId={productId} | offset={resumeOffset}");
                        resumeOffset = 0;
                    }

                    if (resumeOffset > 0 && totalExpected > 0 && resumeOffset > totalExpected)
                    {
                        Debug.LogWarning(
                            $"[AvatarIssue23] Partial download is larger than the expected file; restarting from byte 0 | productId={productId} | partial={resumeOffset} | expected={totalExpected}");
                        DeleteQuietly(tempPath);
                        resumeOffset = 0;
                    }

                    bool resuming = resumeOffset > 0;
                    long attemptStartOffset = resumeOffset;
                    long lastAttemptBytes = 0;
                    long receivedInAttempt = 0;
                    var attemptClock = Stopwatch.StartNew();

                    UnityWebRequest request = null;
                    bool abortedForSize = false;
                    bool abortedForStall = false;
                    bool abortedByCaller = false;
                    bool restartFromZero = false;
                    bool alreadyComplete = false;

                    try
                    {
                        request = UnityWebRequest.Get(downloadUrl);

                        // UnityWebRequest.timeout is a TOTAL deadline, not an inactivity
                        // timer. Keep it generous; the silence clock below is the real
                        // stall policy. 0 does not disable the timeout on Unity 6.
                        request.timeout = MaxTotalRequestTimeoutSeconds;

                        if (resuming)
                        {
                            request.SetRequestHeader(
                                "Range",
                                "bytes=" + resumeOffset.ToString(CultureInfo.InvariantCulture) + "-");
                        }

                        request.downloadHandler = CreateDownloadHandler(tempPath, resuming, out bool streamsToDisk);
                        UnityWebRequestAsyncOperation operation = request.SendWebRequest();

                        while (!operation.isDone)
                        {
                            if (abortToken.IsCancellationRequested)
                            {
                                abortedByCaller = true;
                                break;
                            }

                            receivedInAttempt = (long)request.downloadedBytes;
                            long overallReceived = attemptStartOffset + receivedInAttempt;

                            if (receivedInAttempt > lastAttemptBytes)
                            {
                                lastAttemptBytes = receivedInAttempt;
                                attemptClock.Restart();
                                silenceClock.Restart();
                            }

                            int status = (int)request.responseCode;
                            if (status != 0)
                            {
                                if (totalExpected < 0)
                                {
                                    long? resolvedTotal = TryGetResponseTotalLength(request, attemptStartOffset);
                                    if (resolvedTotal.HasValue && resolvedTotal.Value > 0)
                                        totalExpected = resolvedTotal.Value;
                                }

                                if (totalExpected > maxDownloadBytes)
                                {
                                    abortedForSize = true;
                                    break;
                                }

                                if (attemptStartOffset > 0)
                                {
                                    if (status == 200)
                                    {
                                        // The server ignored Range; appending would corrupt the file.
                                        restartFromZero = true;
                                        resumeSupported = false;
                                        break;
                                    }

                                    if (status == 416)
                                    {
                                        // A 416 response uses "Content-Range: bytes */N",
                                        // which has no range start; only the total matters.
                                        if (TryGetUnsatisfiedRangeTotal(request, out long unsatisfiedTotal) &&
                                            unsatisfiedTotal == attemptStartOffset)
                                        {
                                            alreadyComplete = true;
                                        }
                                        else
                                        {
                                            restartFromZero = true;
                                        }
                                        break;
                                    }

                                    if (status == 206)
                                    {
                                        if (!TryGetContentRange(request, out long rangeStart, out long? rangeTotal) ||
                                            rangeStart != attemptStartOffset)
                                        {
                                            Debug.LogWarning(
                                                "[AvatarIssue23] Server returned an unexpected Content-Range; restarting from byte 0 | productId=" +
                                                productId + " | requestedOffset=" + attemptStartOffset +
                                                " | header=" + (TryGetHeader(request, "Content-Range") ?? "<none>"));
                                            restartFromZero = true;
                                            break;
                                        }

                                        if (!rangeTotal.HasValue || rangeTotal.Value <= 0)
                                        {
                                            // Without the complete length a truncated range
                                            // cannot be validated; restart with a plain GET.
                                            Debug.LogWarning(
                                                "[AvatarIssue23] Server omitted the complete length in Content-Range; restarting from byte 0 | productId=" +
                                                productId + " | header=" +
                                                (TryGetHeader(request, "Content-Range") ?? "<none>"));
                                            restartFromZero = true;
                                            break;
                                        }

                                        if (totalExpected > 0 && totalExpected != rangeTotal.Value)
                                        {
                                            // The remote file changed between attempts.
                                            restartFromZero = true;
                                            break;
                                        }
                                        totalExpected = rangeTotal.Value;
                                    }
                                }
                            }

                            if (totalExpected > 0)
                                shared.Progress = Mathf.Clamp01((float)(overallReceived / (double)totalExpected));
                            else
                                shared.Progress = Mathf.Clamp01(request.downloadProgress);

                            if (overallReceived > maxDownloadBytes ||
                                (streamsToDisk && TryGetFileSize(tempPath, out long currentSize) &&
                                 currentSize > maxDownloadBytes))
                            {
                                abortedForSize = true;
                                break;
                            }

                            double remainingSilence = silenceBudgetSeconds - silenceClock.Elapsed.TotalSeconds;
                            double reconnectWindow = Math.Min(ReconnectAfterSilenceSeconds, remainingSilence);
                            if (reconnectWindow <= 0.0 || attemptClock.Elapsed.TotalSeconds >= reconnectWindow)
                            {
                                abortedForStall = true;
                                break;
                            }

                            await Task.Yield();
                        }

                        // Snapshot the response before disposing the request/handler.
                        int httpStatus = (int)request.responseCode;
                        bool requestSucceeded = request.result == UnityWebRequest.Result.Success;
                        string transportError = request.error;
                        lastTransportError = string.IsNullOrWhiteSpace(transportError)
                            ? null
                            : transportError.Trim();
                        lastContentType = TryGetHeader(request, "Content-Type");
                        lastContentDisposition = TryGetHeader(request, "Content-Disposition");
                        bool encoded = HasContentEncoding(request);

                        if (totalExpected < 0)
                        {
                            long? resolvedTotal = TryGetResponseTotalLength(request, attemptStartOffset);
                            if (resolvedTotal.HasValue && resolvedTotal.Value > 0)
                                totalExpected = resolvedTotal.Value;
                        }

                        // WebGL has no DownloadHandlerFile: the payload is buffered in
                        // memory and must be persisted once the request completes.
                        byte[] bufferedPayload = null;
                        if (!streamsToDisk && requestSucceeded && !abortedByCaller &&
                            !abortedForStall && !abortedForSize && !restartFromZero &&
                            !alreadyComplete)
                        {
                            bufferedPayload = request.downloadHandler != null
                                ? request.downloadHandler.data
                                : null;
                        }

                        // Close the handler before measuring the file so every buffered
                        // byte has been flushed to disk.
                        request.Dispose();
                        request = null;

                        if (bufferedPayload != null && bufferedPayload.Length > 0)
                        {
                            try { File.WriteAllBytes(tempPath, bufferedPayload); }
                            catch (Exception ex)
                            {
                                string reason = "Could not write the downloaded avatar to disk: " + ex.Message;
                                LogFinalFailure(productId, downloadUrl, attempt, httpStatus, 0,
                                    totalExpected, totalClock.Elapsed.TotalSeconds, lastTransportError, reason);
                                return Fail(reason);
                            }
                        }

                        long persistedBytes = TryGetFileSize(tempPath, out long measuredBytes)
                            ? measuredBytes
                            : 0;

                        // UnityWebRequest writes the response body to the file handler even
                        // for error statuses. An appended error page (500/404/416) would
                        // corrupt the partial, so drop it and keep only the bytes that were
                        // already verified before this request.
                        if (httpStatus >= 300 && !abortedForSize)
                        {
                            if (resuming)
                            {
                                bool trimmed = TryTruncateFile(tempPath, attemptStartOffset) &&
                                               TryGetFileSize(tempPath, out long trimmedBytes) &&
                                               trimmedBytes == attemptStartOffset;
                                if (trimmed)
                                {
                                    persistedBytes = attemptStartOffset;
                                }
                                else
                                {
                                    Debug.LogWarning(
                                        "[AvatarIssue23] Could not trim an error response from the partial file; restarting from byte 0 | productId=" +
                                        productId + " | HTTP=" + httpStatus +
                                        " | keepBytes=" + attemptStartOffset);
                                    DeleteQuietly(tempPath);
                                    persistedBytes = 0;
                                    if (alreadyComplete)
                                    {
                                        alreadyComplete = false;
                                        restartFromZero = true;
                                    }
                                }
                            }
                            else
                            {
                                DeleteQuietly(tempPath);
                                persistedBytes = 0;
                            }
                        }

                        if (abortedByCaller)
                        {
                            string cancelled = "Download cancelled: no callers are waiting for this shared download.";
                            Debug.LogWarning(
                                $"[AvatarIssue23] {cancelled} | productId={productId} | url={downloadUrl} | received={persistedBytes} | elapsed={totalClock.Elapsed.TotalSeconds:F1}s | partialFile=discarded");
                            return Fail(cancelled);
                        }

                        if (abortedForSize)
                        {
                            string reason = $"Download aborted: the file exceeds the configured limit ({maxDownloadBytes} bytes).";
                            LogFinalFailure(productId, downloadUrl, attempt, httpStatus, persistedBytes,
                                totalExpected, totalClock.Elapsed.TotalSeconds, lastTransportError, reason);
                            return Fail(reason);
                        }

                        if (abortedForStall)
                        {
                            resumeOffset = persistedBytes;

                            string progressText = DescribeProgress(resumeOffset, totalExpected);
                            if (!resumeSupported || encoded ||
                                attempt >= MaxAttempts ||
                                silenceClock.Elapsed.TotalSeconds >= silenceBudgetSeconds)
                            {
                                string reason = $"The connection went silent after {progressText}.";
                                LogFinalFailure(productId, downloadUrl, attempt, httpStatus, resumeOffset,
                                    totalExpected, totalClock.Elapsed.TotalSeconds, lastTransportError, reason);
                                return Fail(reason);
                            }

                            Debug.LogWarning(
                                "[AvatarIssue23] Download stalled; resuming from the partial file | productId=" + productId +
                                " | url=" + downloadUrl +
                                " | HTTP=" + httpStatus +
                                " | received=" + progressText +
                                " | noDataFor=" + attemptClock.Elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture) + "s" +
                                " | attempt=" + attempt + "/" + MaxAttempts +
                                " | elapsed=" + totalClock.Elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture) + "s" +
                                " | partialFile=keptForResume" +
                                " | resumingFromByte=" + resumeOffset);
                            resumedAtLeastOnce = true;
                            await DelayBeforeResumeAsync(attempt, abortToken);
                            continue;
                        }

                        if (restartFromZero)
                        {
                            Debug.LogWarning(
                                "[AvatarIssue23] Restarting download from byte 0 | productId=" + productId +
                                " | url=" + downloadUrl +
                                " | reason=range rejected or remote file changed" +
                                " | attempt=" + attempt + "/" + MaxAttempts);
                            DeleteQuietly(tempPath);
                            resumeOffset = 0;
                            totalExpected = -1;

                            if (attempt < MaxAttempts &&
                                silenceClock.Elapsed.TotalSeconds < silenceBudgetSeconds)
                            {
                                await DelayBeforeResumeAsync(attempt, abortToken);
                                continue;
                            }

                            string reason = $"The server interrupted the download at {DescribeProgress(persistedBytes, totalExpected)}.";
                            LogFinalFailure(productId, downloadUrl, attempt, httpStatus, 0, -1,
                                totalClock.Elapsed.TotalSeconds, lastTransportError, reason);
                            return Fail(reason);
                        }

                        if (!alreadyComplete && (!requestSucceeded || httpStatus >= 400))
                        {
                            string failure = DescribeHttpFailure(httpStatus, transportError);
                            bool retryable = IsRetryableHttpFailure(httpStatus, requestSucceeded);
                            bool canRetry = retryable &&
                                            attempt < MaxAttempts &&
                                            !encoded &&
                                            silenceClock.Elapsed.TotalSeconds < silenceBudgetSeconds;

                            if (canRetry)
                            {
                                if (persistedBytes > 0 && resumeSupported)
                                    resumeOffset = persistedBytes;

                                Debug.LogWarning(
                                    "[AvatarIssue23] Download attempt failed; retrying | productId=" + productId +
                                    " | url=" + downloadUrl +
                                    " | HTTP=" + httpStatus +
                                    " | result=" + (requestSucceeded ? "Success" : "Failure") +
                                    " | error=" + (string.IsNullOrWhiteSpace(transportError) ? "<none>" : transportError) +
                                    " | received=" + DescribeProgress(persistedBytes, totalExpected) +
                                    " | attempt=" + attempt + "/" + MaxAttempts +
                                    " | elapsed=" + totalClock.Elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture) + "s" +
                                    (resumeOffset > 0 ? " | resumingFromByte=" + resumeOffset : string.Empty));
                                if (resumeOffset > 0) resumedAtLeastOnce = true;
                                await DelayBeforeResumeAsync(attempt, abortToken);
                                continue;
                            }

                            string concise = httpStatus == 404 || httpStatus == 401 || httpStatus == 403
                                ? failure
                                : "The download failed after " + DescribeProgress(persistedBytes, totalExpected) +
                                  (httpStatus > 0 ? " (HTTP " + httpStatus + ")" : " (no server response)") +
                                  ".";
                            LogFinalFailure(productId, downloadUrl, attempt, httpStatus, persistedBytes,
                                totalExpected, totalClock.Elapsed.TotalSeconds, lastTransportError, concise);
                            return Fail(concise);
                        }

                        // A response can complete "successfully" yet be shorter than the
                        // declared entity (clean TCP close). Resume instead of discarding.
                        if (!encoded && totalExpected > 0 && persistedBytes < totalExpected)
                        {
                            bool canResume = resumeSupported &&
                                             attempt < MaxAttempts &&
                                             silenceClock.Elapsed.TotalSeconds < silenceBudgetSeconds;
                            if (canResume)
                            {
                                resumeOffset = persistedBytes;
                                resumedAtLeastOnce = true;
                                Debug.LogWarning(
                                    "[AvatarIssue23] Download ended early; resuming | productId=" + productId +
                                    " | url=" + downloadUrl +
                                    " | received=" + DescribeProgress(persistedBytes, totalExpected) +
                                    " | attempt=" + attempt + "/" + MaxAttempts +
                                    " | elapsed=" + totalClock.Elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture) + "s" +
                                    " | resumingFromByte=" + resumeOffset);
                                await DelayBeforeResumeAsync(attempt, abortToken);
                                continue;
                            }

                            string shortReason = $"The download ended early at {DescribeProgress(persistedBytes, totalExpected)}.";
                            LogFinalFailure(productId, downloadUrl, attempt, httpStatus, persistedBytes,
                                totalExpected, totalClock.Elapsed.TotalSeconds, lastTransportError, shortReason);
                            return Fail(shortReason);
                        }

                        if (totalExpected > 0 && persistedBytes > totalExpected)
                        {
                            string reason = "The downloaded file is larger than the size declared by the server. The partial file was discarded.";
                            LogFinalFailure(productId, downloadUrl, attempt, httpStatus, persistedBytes,
                                totalExpected, totalClock.Elapsed.TotalSeconds, lastTransportError, reason);
                            return Fail(reason);
                        }

                        if (persistedBytes <= 0)
                        {
                            string reason = "Downloaded file is empty or inaccessible.";
                            LogFinalFailure(productId, downloadUrl, attempt, httpStatus, persistedBytes,
                                totalExpected, totalClock.Elapsed.TotalSeconds, lastTransportError, reason);
                            return Fail(reason);
                        }

                        if (persistedBytes > maxDownloadBytes)
                        {
                            string reason = $"Downloaded file size ({persistedBytes} bytes) exceeds the configured limit ({maxDownloadBytes} bytes).";
                            LogFinalFailure(productId, downloadUrl, attempt, httpStatus, persistedBytes,
                                totalExpected, totalClock.Elapsed.TotalSeconds, lastTransportError, reason);
                            return Fail(reason);
                        }

                        // Format: headers first, then URL extension, then Content-Disposition,
                        // then magic bytes read from the file header (small, safe read).
                        string format = DetectFormatFromHeaders(
                            downloadUrl, lastContentType, lastContentDisposition);
                        if (format == "unknown")
                            format = DetectFormatFromFileMagic(tempPath);
                        if (format == "unknown" && IsUsableFormat(expectedFormat))
                            format = expectedFormat.ToLowerInvariant();
                        if (format == "unknown")
                        {
                            string reason = "Downloaded file format could not be identified (unknown). File was not cached. " +
                                            "The server should provide Content-Type, Content-Disposition filename, or a URL extension.";
                            LogFinalFailure(productId, downloadUrl, attempt, httpStatus, persistedBytes,
                                totalExpected, totalClock.Elapsed.TotalSeconds, lastTransportError, reason);
                            return Fail(reason);
                        }

                        var metadata = new AvatarCacheService.CacheEntryMetadata
                        {
                            ProductId = productId,
                            Version = version ?? string.Empty,
                            Format = format,
                            FileSize = persistedBytes,
                            SourceUrlHash = HashUrl(downloadUrl),
                            DownloadedAtUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                        };

                        if (!AvatarCacheService.CommitDownloadedFile(
                                productId, version, tempPath, metadata, cacheFolderName))
                        {
                            string reason = "Failed to write the downloaded avatar into the cache.";
                            LogFinalFailure(productId, downloadUrl, attempt, httpStatus, persistedBytes,
                                totalExpected, totalClock.Elapsed.TotalSeconds, lastTransportError, reason);
                            return Fail(reason);
                        }

                        if (!AvatarCacheService.IsCached(productId, version, cacheFolderName))
                        {
                            string reason = "Avatar cache integrity validation failed after download.";
                            LogFinalFailure(productId, downloadUrl, attempt, httpStatus, persistedBytes,
                                totalExpected, totalClock.Elapsed.TotalSeconds, lastTransportError, reason);
                            return Fail(reason);
                        }

                        shared.Progress = 1f;
                        Debug.Log(
                            "[AvatarIssue23] Downloaded and validated " + persistedBytes + " bytes to cache" +
                            ", format=" + format +
                            ", path=" + cachePath +
                            ", attempts=" + attempt +
                            ", resumed=" + resumedAtLeastOnce +
                            ", elapsed=" + totalClock.Elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture) + "s");
                        return Ok(cachePath, format);
                    }
                    finally
                    {
                        if (request != null)
                            request.Dispose();
                    }
                }

                // The loop always returns; this is a defensive fallback for compiler flow.
                return Fail("The avatar download did not complete.");
            }
            catch (Exception ex)
            {
                Debug.LogError("[AvatarIssue23] Download or cache write failed | productId=" + productId +
                               " | url=" + downloadUrl +
                               " | partialFile=discarded" +
                               " | exception=" + ex);
                return Fail("Download or cache write failed: " + ex.Message);
            }
            finally
            {
                // The temp file only survives if it never became the cache file.
                if (tempPath != null)
                    DeleteQuietly(tempPath);
            }
        }

        /// <summary>
        /// Diagnostic surface (Issue 23 production E2E): true while a download for the
        /// given cache slot is registered as in-flight. The key includes the cache path
        /// plus the source URL hash, so callers only need the product identity here.
        /// </summary>
        public static bool IsDownloadInFlight(string productId, string version = null, string cacheFolderName = null)
        {
            string prefix = AvatarCacheService.GetCachePath(productId, version, cacheFolderName) + "|";
            lock (DownloadLock)
            {
                foreach (string key in InFlight.Keys)
                    if (key.StartsWith(prefix, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        /// <summary>Latest reported progress (0..1) for the given cache slot, or -1 when idle.</summary>
        public static float GetDownloadProgress(string productId, string version = null, string cacheFolderName = null)
        {
            string prefix = AvatarCacheService.GetCachePath(productId, version, cacheFolderName) + "|";
            lock (DownloadLock)
            {
                foreach (KeyValuePair<string, SharedDownload> kvp in InFlight)
                    if (kvp.Key.StartsWith(prefix, StringComparison.Ordinal)) return kvp.Value.Progress;
            }
            return -1f;
        }

        static async Task RemoveWhenCompleteAsync(string key, SharedDownload shared)
        {
            try { await shared.Task; }
            catch (Exception ex) { Debug.LogWarning("[AvatarIssue23] Shared avatar download failed: " + ex.Message); }

            lock (DownloadLock)
            {
                if (InFlight.TryGetValue(key, out SharedDownload current) && ReferenceEquals(current, shared))
                    InFlight.Remove(key);
            }
        }

        static DownloadResult Ok(string localPath, string format) =>
            new DownloadResult { Success = true, LocalPath = localPath, Format = format, RawData = null };

        static DownloadResult Fail(string error) =>
            new DownloadResult { Success = false, Error = error, Format = "unknown" };

        // ---------------------------------------------------------------------------------
        // Format detection
        // ---------------------------------------------------------------------------------

        /// <summary>
        /// Detects the format from the URL, Content-Type, Content-Disposition and
        /// (optionally) the raw bytes. Returns "glb", "gltf", "zip", "assetbundle"
        /// or "unknown".
        /// </summary>
        public static string DetectFormat(
            string url,
            string contentType = null,
            byte[] data = null,
            string contentDisposition = null)
        {
            string format = DetectFormatFromHeaders(url, contentType, contentDisposition);
            if (format != "unknown") return format;
            return DetectFormatFromMagic(data);
        }

        /// <summary>
        /// Detects the format from raw bytes, URL and Content-Type. Returns "glb",
        /// "gltf", "zip", "assetbundle" or "unknown".
        /// </summary>
        public static string DetectFormat(byte[] data, string url, string contentType = null)
        {
            string format = DetectFormatFromHeaders(url, contentType, null);
            if (format != "unknown") return format;
            return DetectFormatFromMagic(data);
        }

        static string DetectFormatFromHeaders(
            string url,
            string contentType = null,
            string contentDisposition = null)
        {
            // 1. Content-Type
            if (!string.IsNullOrWhiteSpace(contentType))
            {
                string mediaType = contentType.Split(';')[0].Trim().ToLowerInvariant();
                if (mediaType == "model/gltf-binary" || mediaType == "application/vnd.gltf") return "glb";
                if (mediaType == "model/gltf+json" || mediaType == "application/gltf+json") return "gltf";
                if (mediaType == "application/zip" || mediaType == "application/x-zip-compressed") return "zip";
                // application/octet-stream and others are too generic; fall through.
            }

            // 2. URL path extension
            string fromUrl = DetectFormatFromUrl(url);
            if (fromUrl != "unknown") return fromUrl;

            // 3. Content-Disposition filename (server-provided)
            string filename = TryGetFilenameFromContentDisposition(contentDisposition);
            if (!string.IsNullOrEmpty(filename))
            {
                string fromFilename = DetectFormatFromExtension(filename);
                if (fromFilename != "unknown") return fromFilename;
            }

            return "unknown";
        }

        static string DetectFormatFromUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return "unknown";

            string path;
            if (Uri.TryCreate(url, UriKind.Absolute, out Uri uri))
                path = uri.AbsolutePath;
            else
            {
                path = url;
                int queryIndex = path.IndexOf('?');
                if (queryIndex >= 0) path = path.Substring(0, queryIndex);
            }

            return DetectFormatFromExtension(path);
        }

        static string DetectFormatFromExtension(string pathOrFilename)
        {
            if (string.IsNullOrEmpty(pathOrFilename)) return "unknown";

            string lower = pathOrFilename.ToLowerInvariant();
            if (lower.EndsWith(".glb", StringComparison.Ordinal)) return "glb";
            if (lower.EndsWith(".gltf", StringComparison.Ordinal)) return "gltf";
            if (lower.EndsWith(".zip", StringComparison.Ordinal)) return "zip";
            if (lower.EndsWith(".assetbundle", StringComparison.Ordinal) ||
                lower.EndsWith(".unity3d", StringComparison.Ordinal) ||
                lower.EndsWith(".bundle", StringComparison.Ordinal)) return "assetbundle";
            return "unknown";
        }

        static string DetectFormatFromMagic(byte[] data)
        {
            if (data == null || data.Length < 4) return "unknown";

            if (data[0] == (byte)'g' && data[1] == (byte)'l' && data[2] == (byte)'T' && data[3] == (byte)'F')
                return "glb";
            if (data[0] == (byte)'P' && data[1] == (byte)'K' && data[2] == 3 && data[3] == 4)
                return "zip";

            // AssetBundle magic is deliberately not guessed: it is not stable across
            // Unity versions and build targets.
            return "unknown";
        }

        /// <summary>
        /// Reads the first bytes of a file on disk to detect GLB or ZIP magic.
        /// </summary>
        static string DetectFormatFromFileMagic(string filePath)
        {
            try
            {
                if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return "unknown";

                byte[] header = new byte[4];
                using (var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    int read = 0;
                    while (read < header.Length)
                    {
                        int n = stream.Read(header, read, header.Length - read);
                        if (n <= 0) break;
                        read += n;
                    }

                    if (read < header.Length) return "unknown";
                }

                return DetectFormatFromMagic(header);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[AvatarIssue23] DetectFormatFromFileMagic failed: " + ex.Message);
                return "unknown";
            }
        }

        static string TryGetFilenameFromContentDisposition(string contentDisposition)
        {
            if (string.IsNullOrWhiteSpace(contentDisposition)) return null;

            int idx = contentDisposition.IndexOf("filename*=", StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                string rest = contentDisposition.Substring(idx + "filename*=".Length).Trim();
                int semi = rest.IndexOf(';');
                if (semi >= 0) rest = rest.Substring(0, semi);
                rest = rest.Trim().Trim('"');
                // RFC 5987: charset'lang'encoded
                int firstQuote = rest.IndexOf('\'');
                int secondQuote = firstQuote >= 0 ? rest.IndexOf('\'', firstQuote + 1) : -1;
                if (firstQuote >= 0 && secondQuote > firstQuote)
                {
                    try { rest = Uri.UnescapeDataString(rest.Substring(secondQuote + 1)); }
                    catch { /* malformed; keep raw */ }
                }
                return string.IsNullOrWhiteSpace(rest) ? null : rest;
            }

            idx = contentDisposition.IndexOf("filename=", StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                string rest = contentDisposition.Substring(idx + "filename=".Length).Trim();
                int semi = rest.IndexOf(';');
                if (semi >= 0) rest = rest.Substring(0, semi);
                rest = rest.Trim().Trim('"');
                return string.IsNullOrWhiteSpace(rest) ? null : rest;
            }

            return null;
        }

        // ---------------------------------------------------------------------------------
        // Helpers
        // ---------------------------------------------------------------------------------

        static bool IsUsableFormat(string format)
        {
            if (string.IsNullOrEmpty(format)) return false;

            for (int i = 0; i < SupportedFormats.Length; i++)
            {
                if (string.Equals(SupportedFormats[i], format, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Creates the platform-appropriate download handler. Everywhere except WebGL the
        /// payload streams directly to disk; WebGL falls back to an in-memory buffer that
        /// DownloadToDiskAsync persists once the request completes.
        /// </summary>
        static DownloadHandler CreateDownloadHandler(string tempPath, bool append, out bool streamsToDisk)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            streamsToDisk = false;
            return new DownloadHandlerBuffer();
#else
            streamsToDisk = true;
            var fileHandler = new DownloadHandlerFile(tempPath, append);
            // Partial bytes are intentionally kept on abort so the retry can resume
            // with an HTTP Range request; the download loop deletes the temp file after
            // the final failure or after a successful cache commit.
            fileHandler.removeFileOnAbort = false;
            return fileHandler;
#endif
        }

        /// <summary>
        /// Turns a UnityWebRequest failure into an actionable user-facing message. The
        /// full URL/HTTP/byte-count diagnostics are logged by LogFinalFailure; this text
        /// is deliberately short because it is shown in the selector overlay. HTTP 404
        /// is the common case for catalog products whose /download endpoint does not
        /// exist (verified live: products 1999/2001). HTTP 0 (no response) is the
        /// signature of a transport/CORS block.
        /// </summary>
        static string DescribeHttpFailure(UnityWebRequest request) =>
            DescribeHttpFailure((int)request.responseCode, request.error);

        static string DescribeHttpFailure(int code, string detail)
        {
            detail = string.IsNullOrWhiteSpace(detail)
                ? "No error detail was provided by the server."
                : detail.Trim();

            if (code <= 0)
            {
                return "The avatar server could not be reached (no response).";
            }

            switch (code)
            {
                case 404:
                    return "HTTP 404: this avatar has no downloadable model on the server.";
                case 401:
                case 403:
                    return $"HTTP {code}: access to this avatar download was denied. Sign in again. Server detail: {detail}";
                case 408:
                case 504:
                    return $"HTTP {code}: the server timed out while preparing this avatar. Server detail: {detail}";
                default:
                    return $"HTTP {code}: {detail}";
            }
        }

        static bool IsRetryableHttpFailure(int status, bool success)
        {
            if (success) return false;
            if (status <= 0) return true;
            // A transport error after the headers arrived (for example a dropped
            // connection while a 200/206 body was streaming) is resumable.
            if (status >= 200 && status < 300) return true;
            if (status == 408 || status == 425 || status == 429) return true;
            return status >= 500;
        }

        static string DescribeProgress(long received, long expected)
        {
            if (expected > 0)
                return FormatBytes(received) + " of " + FormatBytes(expected);
            return FormatBytes(received);
        }

        static string FormatBytes(long bytes)
        {
            if (bytes < 0) bytes = 0;

            const long Kilobyte = 1024;
            const long Megabyte = 1024 * 1024;
            if (bytes >= Megabyte)
                return (bytes / (double)Megabyte).ToString("0.0", CultureInfo.InvariantCulture) + " MB";
            if (bytes >= Kilobyte)
                return (bytes / (double)Kilobyte).ToString("0.0", CultureInfo.InvariantCulture) + " KB";
            return bytes.ToString(CultureInfo.InvariantCulture) + " B";
        }

        static void LogFinalFailure(
            string productId,
            string downloadUrl,
            int attempts,
            int httpStatus,
            long received,
            long expected,
            double elapsedSeconds,
            string transportError,
            string reason)
        {
            string size = expected > 0
                ? received.ToString(CultureInfo.InvariantCulture) + " of " +
                  expected.ToString(CultureInfo.InvariantCulture) + " bytes"
                : received.ToString(CultureInfo.InvariantCulture) + " bytes";

            Debug.LogError(
                "[AvatarIssue23] Download failed | productId=" + productId +
                " | url=" + downloadUrl +
                " | attempts=" + attempts +
                " | HTTP=" + httpStatus +
                " | contentLength=" + (expected > 0
                    ? expected.ToString(CultureInfo.InvariantCulture)
                    : "<unknown>") +
                " | received=" + size +
                " | elapsed=" + elapsedSeconds.ToString("F1", CultureInfo.InvariantCulture) + "s" +
                " | transportError=" + (string.IsNullOrWhiteSpace(transportError) ? "<none>" : transportError) +
                " | partialFile=discarded" +
                " | reason=" + reason);
        }

        static async Task DelayBeforeResumeAsync(int attempt, CancellationToken abortToken)
        {
            int shift = Math.Min(Math.Max(attempt - 1, 0), 3);
            int delayMs = Math.Min(8000, 1000 * (1 << shift));
            try { await Task.Delay(delayMs, abortToken); }
            catch (OperationCanceledException) { /* the loop re-checks the token */ }
        }

        static string TryGetHeader(UnityWebRequest request, string name)
        {
            try { return request.GetResponseHeader(name); }
            catch { return null; }
        }

        static long? TryGetContentLength(UnityWebRequest request)
        {
            string header = TryGetHeader(request, "Content-Length");
            if (string.IsNullOrWhiteSpace(header)) return null;

            if (long.TryParse(header, NumberStyles.Integer, CultureInfo.InvariantCulture, out long value) && value >= 0)
                return value;

            return null;
        }

        static bool HasContentEncoding(UnityWebRequest request)
        {
            string header = TryGetHeader(request, "Content-Encoding");
            if (string.IsNullOrWhiteSpace(header)) return false;

            string encoding = header.Split(',')[0].Trim();
            return !string.Equals(encoding, "identity", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Resolves the total entity size from a 200/206/416 response. For a 206 the
        /// Content-Length is only the size of this range, so the total must come from
        /// Content-Range; when that header is missing, offset + Content-Length is used.
        /// Content-Encoding is never trusted for byte sizes because the body may be
        /// transparently decompressed.
        /// </summary>
        static long? TryGetResponseTotalLength(UnityWebRequest request, long offset)
        {
            int status = (int)request.responseCode;
            long? contentLength = HasContentEncoding(request) ? null : TryGetContentLength(request);

            if (status == 416 &&
                TryGetUnsatisfiedRangeTotal(request, out long unsatisfiedTotal))
                return unsatisfiedTotal;

            if (status == 206 || status == 416)
            {
                if (TryGetContentRange(request, out _, out long? rangeTotal) &&
                    rangeTotal.HasValue && rangeTotal.Value > 0)
                    return rangeTotal;

                if (status == 206 && contentLength.HasValue)
                    return offset + contentLength.Value;

                return null;
            }

            return contentLength;
        }

        /// <summary>
        /// Parses an RFC 7233 Content-Range header: "bytes 100-199/2000" or
        /// "bytes * / 2000" (the latter has no start). Returns false when the start is
        /// absent or malformed.
        /// </summary>
        static bool TryGetContentRange(UnityWebRequest request, out long start, out long? total)
        {
            start = -1;
            total = null;

            string header = TryGetHeader(request, "Content-Range");
            if (string.IsNullOrWhiteSpace(header)) return false;

            string value = header.Trim();
            if (value.StartsWith("bytes", StringComparison.OrdinalIgnoreCase))
                value = value.Substring(5).Trim();

            int slash = value.IndexOf('/');
            if (slash >= 0)
            {
                string totalPart = value.Substring(slash + 1).Trim();
                if (long.TryParse(totalPart, NumberStyles.Integer, CultureInfo.InvariantCulture,
                        out long parsedTotal) && parsedTotal >= 0)
                    total = parsedTotal;
                value = value.Substring(0, slash).Trim();
            }

            if (value == "*") return false;

            int dash = value.IndexOf('-');
            if (dash <= 0) return false;

            string startPart = value.Substring(0, dash).Trim();
            if (!long.TryParse(startPart, NumberStyles.Integer, CultureInfo.InvariantCulture,
                    out long parsedStart) || parsedStart < 0)
                return false;

            start = parsedStart;
            return true;
        }

        /// <summary>
        /// Parses the total from a 416 response: "Content-Range: bytes * / 2000". A 416
        /// has no range start, so <see cref="TryGetContentRange"/> cannot parse it.
        /// </summary>
        static bool TryGetUnsatisfiedRangeTotal(UnityWebRequest request, out long total)
        {
            total = -1;

            string header = TryGetHeader(request, "Content-Range");
            if (string.IsNullOrWhiteSpace(header)) return false;

            string value = header.Trim();
            if (value.StartsWith("bytes", StringComparison.OrdinalIgnoreCase))
                value = value.Substring(5).Trim();

            if (!value.StartsWith("*", StringComparison.Ordinal)) return false;

            int slash = value.IndexOf('/');
            if (slash < 0) return false;

            string totalPart = value.Substring(slash + 1).Trim();
            return long.TryParse(totalPart, NumberStyles.Integer, CultureInfo.InvariantCulture,
                       out total) && total > 0;
        }

        /// <summary>
        /// Trims bytes appended by an error response while preserving a valid partial.
        /// Returns false when the file cannot be trimmed safely; the caller then restarts.
        /// </summary>
        static bool TryTruncateFile(string path, long length)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;

                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read))
                {
                    if (stream.Length > length) stream.SetLength(length);
                    stream.Flush();
                }

                return true;
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[AvatarIssue23] Failed to trim the partial file: " + ex.Message);
                return false;
            }
        }

        static bool TryGetFileSize(string path, out long size)
        {
            size = 0;
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
                size = new FileInfo(path).Length;
                return true;
            }
            catch { return false; }
        }

        static void DeleteQuietly(string path)
        {
            try { if (!string.IsNullOrEmpty(path) && File.Exists(path)) File.Delete(path); }
            catch (Exception ex) { Debug.LogWarning("[AvatarIssue23] Failed to delete temp file: " + ex.Message); }
        }

        static string HashUrl(string url)
        {
            if (string.IsNullOrEmpty(url)) return string.Empty;

            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(url));
                var sb = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash) sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }
    }
}
