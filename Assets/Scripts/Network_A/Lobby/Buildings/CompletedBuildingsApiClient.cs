using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Network_A.Core;
using UnityEngine;
using UnityEngine.Networking;

namespace Network_A.Lobby.Buildings
{
    public sealed class CompletedBuildingsApiClient
    {
        private readonly string endpointUrl;
        private readonly int requestTimeoutMs;
        private readonly int maximumPages;
        public int LastStatusCode { get; private set; }
        private static readonly HashSet<string> loggedFailureKeys = new HashSet<string>(StringComparer.Ordinal);

        //* این تابع کلاینت دریافت ساختمان‌ها را با نشانی، مهلت درخواست و سقف صفحه‌های مجاز آماده می‌کند.
        public CompletedBuildingsApiClient(string endpointUrl, int requestTimeoutMs, int maximumPages)
        {
            this.endpointUrl = string.IsNullOrWhiteSpace(endpointUrl) ? string.Empty : endpointUrl.Trim();
            this.requestTimeoutMs = Mathf.Clamp(requestTimeoutMs, 1000, 60000);
            this.maximumPages = Mathf.Clamp(maximumPages, 1, 500);
        }

        //* این تابع همه صفحه‌های ساختمان‌های تکمیل‌شده را به ترتیب دریافت و بر اساس شناسه اصلی از تکرار جلوگیری می‌کند.
        public async Task<CompletedBuildingsLoadResult> GetAllAsync(CancellationToken cancellationToken = default(CancellationToken))
        {
            if (string.IsNullOrWhiteSpace(endpointUrl))
            {
                NetworkFileLogger.Error("COMPLETED_BUILDINGS_FAILURE", "reason=endpoint_url_empty | page=1 | url= | status=0 | details=Completed buildings endpoint is empty.");
                return CompletedBuildingsLoadResult.Failure("نشانی دریافت ساختمان‌ها تنظیم نشده است.", "Completed buildings endpoint is empty.", 0, false, 0);
            }

            LastStatusCode = 0;
            var buildings = new List<CompletedBuildingDto>();
            var featureIds = new HashSet<int>();
            int page = 1;
            int lastPage = 1;
            int loadedPages = 0;
            int totalExpectedItems = 0;

            while (page <= lastPage && page <= maximumPages)
            {
                cancellationToken.ThrowIfCancellationRequested();
                CompletedBuildingsPageResult pageResult = await GetPageAsync(page, cancellationToken);
                LastStatusCode = pageResult.StatusCode;

                if (!pageResult.IsSuccess)
                {
                    return CompletedBuildingsLoadResult.Failure(pageResult.ErrorMessage, pageResult.TechnicalDetails, pageResult.StatusCode, pageResult.IsNetworkError, loadedPages);
                }

                CompletedBuildingsResponseDto response = pageResult.Response;
                response.Normalize();
                loadedPages++;

                if (response.meta.last_page > 0) lastPage = response.meta.last_page;
                if (response.meta.total > 0) totalExpectedItems = response.meta.total;
                if (lastPage > maximumPages)
                {
                    string details = "lastPage=" + lastPage + " | maximumPages=" + maximumPages;
                    NetworkFileLogger.Error("COMPLETED_BUILDINGS_FAILURE", "reason=last_page_exceeds_maximum | page=" + page + " | url=" + endpointUrl + " | status=" + pageResult.StatusCode + " | loadedPages=" + loadedPages + " | details=" + details);
                    return CompletedBuildingsLoadResult.Failure("تعداد صفحه‌های پاسخ بیشتر از حد مجاز است.", details, pageResult.StatusCode, false, loadedPages);
                }

                for (int i = 0; i < response.data.Length; i++)
                {
                    CompletedBuildingDto building = response.data[i];
                    if (building == null || !building.HasValidFeatureId()) continue;
                    if (!featureIds.Add(building.feature_id)) continue;
                    buildings.Add(building);
                }

                NetworkFileLogger.Info("COMPLETED_BUILDINGS_PAGE", "page=" + page + " | lastPage=" + lastPage + " | pageItems=" + response.data.Length + " | uniqueItems=" + buildings.Count);
                page++;
            }

            if (page <= lastPage)
            {
                LastStatusCode = 0;
                string details = "nextPage=" + page + " | lastPage=" + lastPage + " | maximumPages=" + maximumPages;
                NetworkFileLogger.Error("COMPLETED_BUILDINGS_FAILURE", "reason=incomplete_pages | page=" + page + " | url=" + endpointUrl + " | status=0 | loadedPages=" + loadedPages + " | details=" + details);
                return CompletedBuildingsLoadResult.Failure("دریافت همه صفحه‌های ساختمان کامل نشد.", details, 0, false, loadedPages);
            }

            if (buildings.Count == 0)
            {
                NetworkFileLogger.Warning("COMPLETED_BUILDINGS_EMPTY", "reason=empty_completed_buildings_response | url=" + endpointUrl + " | status=" + LastStatusCode + " | items=0 | loadedPages=" + loadedPages + " | expectedItems=" + totalExpectedItems);
            }
            else
            {
                NetworkFileLogger.Info("COMPLETED_BUILDINGS_SUCCESS", "url=" + endpointUrl + " | status=" + LastStatusCode + " | items=" + buildings.Count + " | loadedPages=" + loadedPages + " | expectedItems=" + totalExpectedItems);
            }

            return CompletedBuildingsLoadResult.Success(buildings, loadedPages, totalExpectedItems);
        }

        //* این تابع یک صفحه مشخص از فهرست ساختمان‌ها را با درخواست امن دریافت و پاسخ آن را تبدیل می‌کند.
        private async Task<CompletedBuildingsPageResult> GetPageAsync(int page, CancellationToken cancellationToken)
        {
            string pageUrl = BuildPageUrl(page);

            using (CancellationTokenSource timeoutCts = new CancellationTokenSource(requestTimeoutMs))
            using (CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token))
            using (UnityWebRequest request = UnityWebRequest.Get(pageUrl))
            {
                request.downloadHandler = new DownloadHandlerBuffer();
                request.timeout = Mathf.Max(1, Mathf.CeilToInt(requestTimeoutMs / 1000f));
                request.SetRequestHeader("Accept", "application/json");

                NetworkFileLogger.Info("COMPLETED_BUILDINGS_REQUEST", "page=" + page + " | url=" + pageUrl + " | timeoutMs=" + requestTimeoutMs);

                try
                {
                    await UnityWebRequestAsync.SendAsync(request, linkedCts.Token);
                }
                catch (OperationCanceledException)
                {
                    request.Abort();
                    bool externalCancellation = cancellationToken.IsCancellationRequested;
                    string message = externalCancellation ? "دریافت ساختمان‌ها لغو شد." : "زمان دریافت ساختمان‌ها به پایان رسید.";
                    string details = externalCancellation ? "Request canceled by caller." : "Request timeout after " + requestTimeoutMs + "ms.";
                    return FailPage(page, pageUrl, externalCancellation ? "request_cancelled" : "request_timeout", message, details, 0, !externalCancellation);
                }
                catch (Exception ex)
                {
                    request.Abort();
                    return FailPage(page, pageUrl, "request_exception", "دریافت ساختمان‌ها با خطا روبه‌رو شد.", ex.ToString(), 0, true);
                }

                string body = request.downloadHandler != null ? request.downloadHandler.text ?? string.Empty : string.Empty;
                int statusCode = request.responseCode > int.MaxValue ? int.MaxValue : (int)request.responseCode;

                if (request.result != UnityWebRequest.Result.Success)
                {
                    bool networkError = request.responseCode <= 0 || request.result == UnityWebRequest.Result.ConnectionError || request.result == UnityWebRequest.Result.DataProcessingError;
                    string details = "page=" + page + " | status=" + request.responseCode + " | result=" + request.result + " | error=" + (request.error ?? string.Empty) + " | body=" + body;
                    return FailPage(page, pageUrl, "http_request_failed", "فهرست ساختمان‌ها دریافت نشد.", details, statusCode, networkError, body);
                }

                if (string.IsNullOrWhiteSpace(body)) return FailPage(page, pageUrl, "empty_response_body", "پاسخ ساختمان‌ها خالی است.", "page=" + page + " | status=" + request.responseCode, statusCode, false, body);

                try
                {
                    CompletedBuildingsResponseDto response = JsonUtility.FromJson<CompletedBuildingsResponseDto>(body);
                    if (response == null) return FailPage(page, pageUrl, "null_response_object", "پاسخ ساختمان‌ها قابل خواندن نیست.", "page=" + page + " | status=" + request.responseCode + " | body=" + body, statusCode, false, body);
                    response.Normalize();
                    return CompletedBuildingsPageResult.Success(response, statusCode);
                }
                catch (Exception ex)
                {
                    return FailPage(page, pageUrl, "response_parse_failed", "پاسخ ساختمان‌ها قابل خواندن نیست.", "page=" + page + " | status=" + request.responseCode + " | exception=" + ex + " | body=" + body, statusCode, false, body);
                }
            }
        }

        //* این تابع شکست یک صفحه را با نشانی کامل، کد وضعیت، متن خطا و پاسخ خام در لاگ ثبت می‌کند.
        private CompletedBuildingsPageResult FailPage(int page, string pageUrl, string reason, string errorMessage, string technicalDetails, int statusCode, bool isNetworkError, string body = null)
        {
            string safeBody = body ?? string.Empty;
            if (safeBody.Length > 2000) safeBody = safeBody.Substring(0, 2000) + "...<truncated>";

            string failureKey = reason + "|" + statusCode + "|" + pageUrl;
            if (!loggedFailureKeys.Add(failureKey))
                return CompletedBuildingsPageResult.Failure(errorMessage, technicalDetails, statusCode, isNetworkError);

            NetworkFileLogger.Error(
                "COMPLETED_BUILDINGS_FAILURE",
                "reason=" + reason
                + " | page=" + page
                + " | url=" + pageUrl
                + " | status=" + statusCode
                + " | items=0"
                + " | networkError=" + isNetworkError
                + " | error=" + (errorMessage ?? string.Empty)
                + " | details=" + (technicalDetails ?? string.Empty)
                + (string.IsNullOrEmpty(safeBody) ? string.Empty : " | body=" + safeBody)
            );

            return CompletedBuildingsPageResult.Failure(errorMessage, technicalDetails, statusCode, isNetworkError);
        }

        //* این تابع نشانی صفحه موردنظر را بدون تغییر نشانی اصلی آماده می‌کند.
        private string BuildPageUrl(int page)
        {
            string separator = endpointUrl.IndexOf("?", StringComparison.Ordinal) >= 0 ? "&" : "?";
            return endpointUrl + separator + "page=" + Mathf.Max(1, page);
        }

        private sealed class CompletedBuildingsPageResult
        {
            public bool IsSuccess;
            public CompletedBuildingsResponseDto Response;
            public string ErrorMessage = string.Empty;
            public string TechnicalDetails = string.Empty;
            public int StatusCode;
            public bool IsNetworkError;

            //* این تابع نتیجه موفق یک صفحه را می‌سازد.
            public static CompletedBuildingsPageResult Success(CompletedBuildingsResponseDto response, int statusCode)
            {
                return new CompletedBuildingsPageResult { IsSuccess = true, Response = response, StatusCode = statusCode };
            }

            //* این تابع نتیجه ناموفق یک صفحه را همراه با اطلاعات خطا می‌سازد.
            public static CompletedBuildingsPageResult Failure(string errorMessage, string technicalDetails, int statusCode, bool isNetworkError)
            {
                return new CompletedBuildingsPageResult
                {
                    IsSuccess = false,
                    ErrorMessage = errorMessage ?? string.Empty,
                    TechnicalDetails = technicalDetails ?? string.Empty,
                    StatusCode = statusCode,
                    IsNetworkError = isNetworkError
                };
            }
        }
    }
}
