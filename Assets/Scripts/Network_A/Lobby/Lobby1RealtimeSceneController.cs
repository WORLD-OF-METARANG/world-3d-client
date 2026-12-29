using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Network_A.Auth;
using Network_A.Bootstrap;
using Network_A.Core;
using Network_A.Lobby.Buildings;
using Network_A.Realtime.Controllers;
using Network_A.UI;
using UnityEngine;

namespace Network_A.Lobby
{
    public sealed class Lobby1RealtimeSceneController : MonoBehaviour
    {
        private const string LobbySceneErrorMessageId = "LOBBY_1_REALTIME_SCENE_ERROR";

        // Scene-entry gate: Lobby -> gameplay scene loading is allowed only after the user
        // presses an existing environment/building button. Auto room join, auto dedicated
        // connect, OnEnable and Start flows never set this flag.
        public static bool UserEnvironmentEntryRequested { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetSceneEntryGateStatics()
        {
            UserEnvironmentEntryRequested = false;
        }

        [Header("Lobby Start")]
        [SerializeField] private bool enterLobbyAutomatically = true;

        [Header("Room List UI")]
        [SerializeField] private Transform roomListContent;
        [SerializeField] private CompletedBuildingRoomListItemView roomListItemPrefab;

        private readonly List<CompletedBuildingRoomListItemView> roomListItems = new List<CompletedBuildingRoomListItemView>();
        private CancellationTokenSource lifecycleCts;
        private bool startFlowRunning;
        private bool buildingEntryRunning;
        private bool hasRenderedRoomList;
        private string lastRenderedRoomListSignature = string.Empty;
        private string lastLoggedGateReason = string.Empty;

        public CompletedBuildingDto SelectedBuilding { get; private set; }
        public event Action<CompletedBuildingDto> OnBuildingSelected;

        //* این تابع منبع لغو مخصوص عمر همین صحنه را آماده و کامل‌بودن مراجع رابط فهرست روم را بررسی می‌کند.
        private void Awake()
        {
            // Fresh Lobby entry always starts locked until the user clicks an environment button.
            UserEnvironmentEntryRequested = false;
            lifecycleCts = new CancellationTokenSource();
            ValidateRoomListUiReferences();
        }

        //* این تابع رویدادهای مدیر سراسری را هنگام فعال‌شدن رابط همین صحنه دریافت می‌کند.
        private void OnEnable()
        {
            RealtimeRoomGameServerManager.OnBuildingsUpdated += HandleBuildingsUpdated;
            RealtimeRoomGameServerManager.OnStateChanged += HandleRealtimeStateChanged;
            StartupNetworkSceneRouter.OnNetworkStateChanged += HandleNetworkStateChanged;
        }

        //* این تابع ابتدا جریان ورود لابی را کامل می‌کند و سپس فقط در صورت نیاز فهرست نهایی را نمایش می‌دهد تا داده کش‌شده پیش از دریافت تازه چشمک نزند.
        private async void Start()
        {
            EnsureLocalPlayerOnLobbyEnterOnce();
            Task directBuildingsLoad = LoadBuildingsDirectlyIfNeededAsync();

            if (!enterLobbyAutomatically)
            {
                RenderCachedRoomListIfAvailable();
                return;
            }

            bool entered = await EnterLobbyAsync();

            // در حالت معمول رویداد OnBuildingsUpdated فهرست را نمایش می‌دهد.
            // این مسیر فقط برای حالتی است که ورود موفق بوده ولی رویداد تازه‌ای منتشر نشده است.
            if (!entered && !hasRenderedRoomList)
            {
                NetworkFileLogger.Warning(
                    "LOBBY_1_REALTIME",
                    "Lobby entry did not complete yet; waiting for auth/realtime/buildings events"
                    + " | reason=lobby_entry_returned_false"
                    + " | url=" + ServerConfig.CompletedBuildingsUrl
                    + " | " + BuildRoomSelectionGateDetails()
                );
            }

            if (entered && !hasRenderedRoomList) RenderCachedRoomListIfAvailable();
            else if (!hasRenderedRoomList) RefreshRoomListInteractability("lobby_entry_pending");

            if (!hasRenderedRoomList && directBuildingsLoad != null) await directBuildingsLoad;
        }

        //* این تابع رویدادهای مدیر سراسری را هنگام غیرفعال‌شدن رابط همین صحنه آزاد می‌کند.
        private void OnDisable()
        {
            RealtimeRoomGameServerManager.OnBuildingsUpdated -= HandleBuildingsUpdated;
            RealtimeRoomGameServerManager.OnStateChanged -= HandleRealtimeStateChanged;
            StartupNetworkSceneRouter.OnNetworkStateChanged -= HandleNetworkStateChanged;
        }

        //* این تابع هنگام خروج از صحنه فقط عملیات و آیتم‌های متعلق به رابط همین صحنه را آزاد می‌کند و مدیر سراسری را از بین نمی‌برد.
        private void OnDestroy()
        {
            if (lifecycleCts != null)
            {
                if (!lifecycleCts.IsCancellationRequested) lifecycleCts.Cancel();
                lifecycleCts.Dispose();
                lifecycleCts = null;
            }

            roomListItems.Clear();
            hasRenderedRoomList = false;
            lastRenderedRoomListSignature = string.Empty;
            lastLoggedGateReason = string.Empty;
            buildingEntryRunning = false;
            SelectedBuilding = null;
            OnBuildingSelected = null;
        }

        //* این تابع عمومی برای شروع یا تلاش دوباره ورود به لابی استفاده می‌شود.
        public async Task<bool> EnterLobbyAsync()
        {
            if (startFlowRunning) return false;
            startFlowRunning = true;

            try
            {
                RealtimeRoomGameServerManager manager = RealtimeRoomGameServerManager.Instance;

                if (manager == null)
                {
                    const string details = "RealtimeRoomGameServerManager is not available in Lobby 1.";
                    NetworkFileLogger.Error("LOBBY_1_REALTIME", details);
                    GlobalMessageManager.ShowError(LobbySceneErrorMessageId, "راه‌اندازی لابی", "مدیر اتصال Realtime در صحنه آماده نیست.", details, 0f, true, GlobalMessageManager.MessageSource.System);
                    return false;
                }

                GlobalMessageManager.Clear(LobbySceneErrorMessageId);
                CancellationToken token = lifecycleCts != null ? lifecycleCts.Token : CancellationToken.None;
                return await manager.EnterLobbyAsync(token);
            }
            catch (OperationCanceledException)
            {
                NetworkFileLogger.Warning("LOBBY_1_REALTIME", "جریان ورود به لابی با خروج از صحنه لغو شد.");
                return false;
            }
            catch (Exception ex)
            {
                NetworkFileLogger.Exception("LOBBY_1_REALTIME", ex);
                GlobalMessageManager.ShowError(LobbySceneErrorMessageId, "راه‌اندازی لابی", "ورود به لابی انجام نشد.", ex.ToString(), 0f, false, GlobalMessageManager.MessageSource.System, true, RetryEnterLobbyAsync);
                return false;
            }
            finally
            {
                startFlowRunning = false;
            }
        }

        //* این تابع دکمه تلاش دوباره احتمالی رابط لابی را به همان جریان اصلی متصل می‌کند.
        public async void RetryEnterLobby()
        {
            await EnterLobbyAsync();
        }

        //* این تابع فراخوان بازگشتی پیام سراسری را به جریان تلاش دوباره قابل انتظار تبدیل می‌کند.
        private async Task RetryEnterLobbyAsync()
        {
            await EnterLobbyAsync();
        }

        //* این تابع در ورود به صحنه لابی، فقط یک بار اسپاون پلیر لوکال را در صورت نیاز فعال می‌کند.
        private void EnsureLocalPlayerOnLobbyEnterOnce()
        {
            G7ThreeDModeController threeDModeController = FindObjectOfType<G7ThreeDModeController>(true);
            if (threeDModeController == null)
            {
                Debug.LogWarning("G7-3D lobby enter spawn skipped | G7ThreeDModeController not found in Lobby scene");
                return;
            }

            threeDModeController.EnsureLobbyLocalPlayerOnEnterOnce();
        }

        //* این تابع کامل‌بودن مراجع دستی Scroll و Prefab را بدون جست‌وجوی خودکار در صحنه بررسی می‌کند.
        private bool ValidateRoomListUiReferences()
        {
            bool valid = true;

            if (roomListContent == null)
            {
                valid = false;
                NetworkFileLogger.Error("LOBBY_1_ROOM_LIST_UI", "مرجع Content اسکرول روم‌ها در بازرس تنظیم نشده است. | reason=room_list_content_missing | url=" + ServerConfig.CompletedBuildingsUrl);
            }

            if (roomListItemPrefab == null)
            {
                valid = false;
                NetworkFileLogger.Error("LOBBY_1_ROOM_LIST_UI", "مرجع Prefab آیتم روم در بازرس تنظیم نشده است. | reason=room_list_item_prefab_missing | roomListContent=" + (roomListContent != null ? roomListContent.name : "<null>") + " | url=" + ServerConfig.CompletedBuildingsUrl);
            }

            return valid;
        }

        //* این تابع فهرست کامل ساختمان‌های دریافت‌شده را فقط هنگام تغییر واقعی داده‌ها بازسازی می‌کند.
        private void RenderRoomListButtons(IReadOnlyList<CompletedBuildingDto> buildings)
        {
            if (!ValidateRoomListUiReferences()) return;
            EnsureRoomListUiVisible();

            if (buildings == null || buildings.Count == 0)
            {
                NetworkFileLogger.Warning(
                    "LOBBY_1_ROOM_LIST_UI",
                    "No completed buildings data for environment buttons"
                    + " | reason=" + (buildings == null ? "null_completed_buildings_response" : "empty_completed_buildings_response")
                    + " | keptItems=" + roomListItems.Count
                    + " | url=" + ServerConfig.CompletedBuildingsUrl
                    + " | " + BuildRoomSelectionGateDetails()
                );
                return;
            }

            string nextSignature = BuildRoomListSignature(buildings);

            if (hasRenderedRoomList &&
                string.Equals(lastRenderedRoomListSignature, nextSignature, StringComparison.Ordinal))
            {
                RefreshExistingRoomListState();
                NetworkFileLogger.Info("LOBBY_1_ROOM_LIST_UI", "Room list rebuild skipped because data is unchanged | items=" + roomListItems.Count + " | responseItems=" + buildings.Count + " | url=" + ServerConfig.CompletedBuildingsUrl);
                return;
            }

            ClearRoomListButtons();

            int selectedFeatureId = SelectedBuilding != null ? SelectedBuilding.feature_id : 0;
            bool selectedBuildingStillExists = selectedFeatureId <= 0;
            bool interactable = CanSelectRoomItems(out string gateReason);

            for (int i = 0; i < buildings.Count; i++)
            {
                CompletedBuildingDto building = buildings[i];
                if (building == null || !building.HasValidFeatureId()) continue;

                building.Normalize();

                CompletedBuildingRoomListItemView item = Instantiate(roomListItemPrefab, roomListContent);
                item.gameObject.SetActive(true);
                item.Setup(building, HandleRoomListItemClicked);
                item.SetInteractable(interactable);

                bool selected = selectedFeatureId > 0 && building.feature_id == selectedFeatureId;
                item.SetSelected(selected);
                if (selected) selectedBuildingStillExists = true;

                roomListItems.Add(item);
            }

            if (!selectedBuildingStillExists) SelectedBuilding = null;

            hasRenderedRoomList = roomListItems.Count > 0;
            lastRenderedRoomListSignature = hasRenderedRoomList ? nextSignature : string.Empty;

            if (roomListItems.Count == 0)
            {
                NetworkFileLogger.Warning(
                    "LOBBY_1_ROOM_LIST_UI",
                    "Completed buildings response had no valid environment items"
                    + " | reason=no_valid_buildings_in_response"
                    + " | responseItems=" + buildings.Count
                    + " | url=" + ServerConfig.CompletedBuildingsUrl
                    + " | " + BuildRoomSelectionGateDetails()
                );
            }
            else
            {
                LogRoomSelectionGateIfChanged(interactable, gateReason, "room_list_rendered");
            }

            NetworkFileLogger.Info("LOBBY_1_ROOM_LIST_UI", "Room list rendered | items=" + roomListItems.Count + " | responseItems=" + buildings.Count + " | selectedFeatureId=" + (SelectedBuilding != null ? SelectedBuilding.feature_id : 0) + " | interactable=" + interactable + " | gateReason=" + gateReason + " | url=" + ServerConfig.CompletedBuildingsUrl);
        }

        //* این تابع فهرست کش‌شده مدیر را فقط وقتی هنوز هیچ فهرستی نمایش داده نشده است روی رابط قرار می‌دهد.
        // Ensures the room-list content, its parents, canvas and rect are active and visible in WebGL.
        private void EnsureRoomListUiVisible()
        {
            if (roomListContent == null) return;

            Transform current = roomListContent;
            while (current != null)
            {
                if (!current.gameObject.activeSelf)
                {
                    current.gameObject.SetActive(true);
                    NetworkFileLogger.Warning(
                        "LOBBY_1_ROOM_LIST_UI",
                        "Room list parent was inactive and has been activated"
                        + " | object=" + current.name
                        + " | url=" + ServerConfig.CompletedBuildingsUrl);
                }

                current = current.parent;
            }

            Canvas canvas = roomListContent.GetComponentInParent<Canvas>(true);
            if (canvas != null && !canvas.enabled)
            {
                canvas.enabled = true;
                NetworkFileLogger.Warning("LOBBY_1_ROOM_LIST_UI", "Room list canvas was disabled and has been enabled | canvas=" + canvas.name);
            }

            CanvasGroup canvasGroup = roomListContent.GetComponentInParent<CanvasGroup>(true);
            if (canvasGroup != null)
            {
                if (canvasGroup.alpha <= 0.001f)
                {
                    canvasGroup.alpha = 1f;
                    NetworkFileLogger.Warning("LOBBY_1_ROOM_LIST_UI", "Room list CanvasGroup alpha was zero and has been restored | object=" + canvasGroup.name);
                }

                if (!canvasGroup.interactable) canvasGroup.interactable = true;
                if (!canvasGroup.blocksRaycasts) canvasGroup.blocksRaycasts = true;
            }

            RectTransform rectTransform = roomListContent as RectTransform;
            if (rectTransform != null &&
                (Mathf.Approximately(rectTransform.localScale.x, 0f) ||
                 Mathf.Approximately(rectTransform.localScale.y, 0f) ||
                 Mathf.Approximately(rectTransform.localScale.z, 0f)))
            {
                rectTransform.localScale = Vector3.one;
                NetworkFileLogger.Warning("LOBBY_1_ROOM_LIST_UI", "Room list RectTransform scale was zero and has been restored | object=" + rectTransform.name);
            }
        }

        // Loads the same server list directly when the realtime buildings step did not run in this build.
        private async Task LoadBuildingsDirectlyIfNeededAsync()
        {
            RealtimeRoomGameServerManager manager = RealtimeRoomGameServerManager.Instance;
            if (manager != null && manager.CompletedBuildings != null && manager.CompletedBuildings.Count > 0)
            {
                RenderRoomListButtons(manager.CompletedBuildings);
                return;
            }

            try
            {
                CancellationToken token = lifecycleCts != null ? lifecycleCts.Token : CancellationToken.None;
                var apiClient = new CompletedBuildingsApiClient(ServerConfig.CompletedBuildingsUrl, 15000, 20);
                CompletedBuildingsLoadResult result = await apiClient.GetAllAsync(token);
                int statusCode = apiClient.LastStatusCode;
                int itemCount = result != null && result.Buildings != null ? result.Buildings.Count : 0;

                if (result == null || !result.IsSuccess || itemCount == 0)
                {
                    NetworkFileLogger.Warning(
                        "LOBBY_1_ROOM_LIST_UI",
                        "Direct environment list load failed"
                        + " | url=" + ServerConfig.CompletedBuildingsUrl
                        + " | status=" + statusCode
                        + " | items=" + itemCount
                        + " | reason=" + (result == null ? "null_result" : (!result.IsSuccess ? "request_failed" : "empty_result")));
                    return;
                }

                NetworkFileLogger.Info(
                    "LOBBY_1_ROOM_LIST_UI",
                    "Direct environment list load succeeded"
                    + " | url=" + ServerConfig.CompletedBuildingsUrl
                    + " | status=" + statusCode
                    + " | items=" + itemCount);

                RenderRoomListButtons(result.Buildings);
            }
            catch (OperationCanceledException)
            {
                NetworkFileLogger.Warning(
                    "LOBBY_1_ROOM_LIST_UI",
                    "Direct environment list load failed"
                    + " | url=" + ServerConfig.CompletedBuildingsUrl
                    + " | status=0"
                    + " | items=0"
                    + " | reason=canceled");
            }
            catch (Exception ex)
            {
                NetworkFileLogger.Warning(
                    "LOBBY_1_ROOM_LIST_UI",
                    "Direct environment list load failed"
                    + " | url=" + ServerConfig.CompletedBuildingsUrl
                    + " | status=0"
                    + " | items=0"
                    + " | reason=exception"
                    + " | error=" + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private void RenderCachedRoomListIfAvailable()
        {
            RealtimeRoomGameServerManager manager = RealtimeRoomGameServerManager.Instance;
            if (manager == null)
            {
                NetworkFileLogger.Warning("LOBBY_1_ROOM_LIST_UI", "No cached buildings available; manager missing | reason=manager_missing | url=" + ServerConfig.CompletedBuildingsUrl);
                return;
            }

            if (manager.CompletedBuildings == null || manager.CompletedBuildings.Count == 0)
            {
                NetworkFileLogger.Warning(
                    "LOBBY_1_ROOM_LIST_UI",
                    "No cached buildings available for environment buttons"
                    + " | reason=" + (manager.CompletedBuildings == null ? "completed_buildings_cache_missing" : "completed_buildings_cache_empty")
                    + " | url=" + ServerConfig.CompletedBuildingsUrl
                    + " | " + BuildRoomSelectionGateDetails()
                );
                return;
            }

            RenderRoomListButtons(manager.CompletedBuildings);
        }

        //* این تابع بدون ساخت دوباره آیتم‌ها فقط انتخاب و امکان کلیک فهرست موجود را تازه می‌کند.
        private void RefreshExistingRoomListState()
        {
            int selectedFeatureId = SelectedBuilding != null ? SelectedBuilding.feature_id : 0;
            bool selectedBuildingStillExists = selectedFeatureId <= 0;
            bool interactable = CanSelectRoomItems(out string gateReason);

            for (int i = 0; i < roomListItems.Count; i++)
            {
                CompletedBuildingRoomListItemView item = roomListItems[i];
                if (item == null) continue;

                bool selected = selectedFeatureId > 0 && item.MatchesFeatureId(selectedFeatureId);
                item.SetSelected(selected);
                item.SetInteractable(interactable);
                if (selected) selectedBuildingStillExists = true;
            }

            if (!selectedBuildingStillExists) SelectedBuilding = null;
            if (roomListItems.Count > 0) LogRoomSelectionGateIfChanged(interactable, gateReason, "room_list_refreshed");
        }

        //* این تابع از داده‌های مؤثر فهرست یک امضای پایدار می‌سازد تا رندر تکراری همان داده تشخیص داده شود.
        private static string BuildRoomListSignature(IReadOnlyList<CompletedBuildingDto> buildings)
        {
            if (buildings == null || buildings.Count == 0) return string.Empty;

            StringBuilder builder = new StringBuilder(buildings.Count * 48);

            for (int i = 0; i < buildings.Count; i++)
            {
                CompletedBuildingDto building = buildings[i];

                if (building == null)
                {
                    builder.Append("null;");
                    continue;
                }

                builder.Append(building.feature_id).Append('|');
                builder.Append(building.feature_properties_id ?? string.Empty).Append('|');
                builder.Append(building.width ?? string.Empty).Append('|');
                builder.Append(building.length ?? string.Empty).Append(';');
            }

            return builder.ToString();
        }

        //* این تابع همه آیتم‌های قبلی را همان لحظه غیرفعال و سپس نابود می‌کند تا نمونه‌های قدیمی و جدید در یک فریم روی هم دیده نشوند.
        private void ClearRoomListButtons()
        {
            for (int i = 0; i < roomListItems.Count; i++)
            {
                CompletedBuildingRoomListItemView item = roomListItems[i];
                if (item != null) item.gameObject.SetActive(false);
            }

            roomListItems.Clear();
            if (roomListContent == null) return;

            for (int i = roomListContent.childCount - 1; i >= 0; i--)
            {
                Transform child = roomListContent.GetChild(i);
                if (child == null) continue;

                child.gameObject.SetActive(false);
                Destroy(child.gameObject);
            }
        }

        //* این تابع امکان انتخاب همه آیتم‌های موجود را با وضعیت اتصال و شبکه هماهنگ می‌کند.
        private void SetRoomListInteractable(bool value)
        {
            for (int i = 0; i < roomListItems.Count; i++)
            {
                if (roomListItems[i] != null) roomListItems[i].SetInteractable(value);
            }
        }

        //* این تابع کلیک آیتم را بدون تبدیل فراخوان دکمه به تابع قابل انتظار، به جریان ورود روم و گیم سرور تحویل می‌دهد.
        private void HandleRoomListItemClicked(CompletedBuildingDto building)
        {
            _ = EnterSelectedBuildingAsync(building);
        }

        //* این تابع ساختمان کلیک‌شده را انتخاب می‌کند، ورود روم ریل‌تایم را آغاز می‌کند و اتصال گیم سرور را به Binder واگذار می‌کند.
        private async Task EnterSelectedBuildingAsync(CompletedBuildingDto building)
        {
            if (building == null || !building.HasValidFeatureId()) return;
            if (!CanSelectRoomItems(out string gateReason))
            {
                NetworkFileLogger.Warning(
                    "LOBBY_1_ROOM_SELECTED",
                    "انتخاب ساختمان نادیده گرفته شد چون لابی آماده نیست یا ورود قبلی هنوز ادامه دارد."
                    + " | reason=" + gateReason
                    + " | featureId=" + building.feature_id
                    + " | url=" + ServerConfig.CompletedBuildingsUrl
                    + " | " + BuildRoomSelectionGateDetails()
                );
                return;
            }

            // Existing environment/building button click: the only place that unlocks the
            // Lobby -> gameplay scene transition.
            UserEnvironmentEntryRequested = true;
            buildingEntryRunning = true;
            building.Normalize();
            SelectedBuilding = building;
            SetRoomListInteractable(false);

            for (int i = 0; i < roomListItems.Count; i++)
            {
                CompletedBuildingRoomListItemView item = roomListItems[i];
                if (item != null) item.SetSelected(item.MatchesFeatureId(building.feature_id));
            }

            NetworkFileLogger.Info("LOBBY_1_ROOM_SELECTED", "featureId=" + building.feature_id + " | buildingCode=" + building.feature_properties_id + " | width=" + building.width + " | length=" + building.length);
            NotifyBuildingSelected(building);

            try
            {
                RealtimeRoomGameServerManager manager = RealtimeRoomGameServerManager.Instance;
                if (manager == null)
                {
                    NetworkFileLogger.Error("LOBBY_1_ROOM_ENTRY", "RealtimeRoomGameServerManager is not available.");
                    return;
                }

                CancellationToken token = lifecycleCts != null ? lifecycleCts.Token : CancellationToken.None;
                bool joined = await manager.EnterBuildingRoomAsync(building, token);
                NetworkFileLogger.Info("LOBBY_1_ROOM_ENTRY", "joined=" + joined + " | buildingCode=" + building.feature_properties_id + " | roomId=" + manager.CurrentRoomId);
            }
            catch (OperationCanceledException)
            {
                NetworkFileLogger.Warning("LOBBY_1_ROOM_ENTRY", "ورود به روم با خروج از صحنه لغو شد.");
            }
            catch (Exception ex)
            {
                NetworkFileLogger.Exception("LOBBY_1_ROOM_ENTRY", ex);
            }
            finally
            {
                buildingEntryRunning = false;
                RefreshRoomListInteractability("building_entry_finished");
            }
        }

        //* این تابع رویداد انتخاب ساختمان را بدون متوقف‌کردن جریان ورود روم اجرا می‌کند.
        private void NotifyBuildingSelected(CompletedBuildingDto building)
        {
            Action<CompletedBuildingDto> handler = OnBuildingSelected;
            if (handler == null) return;

            try
            {
                handler(building);
            }
            catch (Exception ex)
            {
                NetworkFileLogger.Exception("LOBBY_1_ROOM_SELECTED_EVENT", ex);
            }
        }

        //* این تابع فهرست تازه ساختمان‌ها را از مدیر سراسری دریافت و در Scroll نمایش می‌دهد.
        private void HandleBuildingsUpdated(IReadOnlyList<CompletedBuildingDto> buildings)
        {
            RenderRoomListButtons(buildings);
        }

        //* این تابع هنگام تغییر وضعیت Realtime فقط امکان کلیک آیتم‌های موجود را تغییر می‌دهد و فهرست را بی‌دلیل پاک نمی‌کند.
        private void HandleRealtimeStateChanged(RealtimeRoomGameServerManager.FlowState state)
        {
            RefreshRoomListInteractability("realtime_state_changed:" + state);
        }

        //* این تابع هنگام تغییر وضعیت شبکه، امکان کلیک آیتم‌های موجود را دوباره با گیت واقعی هماهنگ می‌کند.
        private void HandleNetworkStateChanged(StartupNetworkSceneRouter.NetworkState state)
        {
            RefreshRoomListInteractability("network_state_changed:" + state);
        }

        //* این تابع وضعیت فعلی گیت را روی آیتم‌های موجود اعمال و تغییر آن را در لاگ ثبت می‌کند.
        private void RefreshRoomListInteractability(string trigger)
        {
            bool interactable = CanSelectRoomItems(out string gateReason);
            SetRoomListInteractable(interactable);
            LogRoomSelectionGateIfChanged(interactable, gateReason, trigger);
        }

        //* این تابع بررسی می‌کند شبکه، احراز هویت Realtime و داده‌های لابی برای انتخاب یک ساختمان آماده باشند.
        #region انتخاب ساختمان از لابی عمومی سه بعدی

        //* این تابع فقط پس از آماده شدن لابی عمومی سه بعدی اجازه انتخاب ساختمان را می دهد.
        private bool CanSelectRoomItems()
        {
            return CanSelectRoomItems(out _);
        }

        //* این تابع جدا از نتیجه انتخاب، دلیل دقیق آماده‌بودن یا مسدودبودن گیت انتخاب ساختمان را برمی‌گرداند.
        private bool CanSelectRoomItems(out string reason)
        {
            RealtimeRoomGameServerManager manager = RealtimeRoomGameServerManager.Instance;

            if (buildingEntryRunning)
            {
                reason = "building_entry_running";
                return false;
            }

            if (manager == null)
            {
                reason = "manager_missing";
                return false;
            }

            if (!manager.IsRealtimeReady)
            {
                reason = "realtime_not_ready";
                return false;
            }

            if (manager.IsSwitchingFromPublicLobbyToBuildingRoom)
            {
                reason = "switching_from_public_lobby";
                return false;
            }

            if (StartupNetworkSceneRouter.Instance == null)
            {
                reason = "network_router_missing";
                return false;
            }

            if (!StartupNetworkSceneRouter.IsOnline)
            {
                reason = "network_router_offline";
                return false;
            }

            bool publicLobbyReady =
                manager.IsInsidePublicLobbyRoom &&
                RealtimeRoomGameServerManager.CurrentState == RealtimeRoomGameServerManager.FlowState.RoomJoined;

            if (publicLobbyReady)
            {
                reason = "ready_public_lobby";
                return true;
            }

            bool legacyLobbyReady =
                !manager.IsJoinedRoom &&
                RealtimeRoomGameServerManager.CurrentState == RealtimeRoomGameServerManager.FlowState.LobbyReady;

            if (legacyLobbyReady)
            {
                reason = "ready_legacy_lobby";
                return true;
            }

            if (manager.IsJoinedRoom && !manager.IsInsidePublicLobbyRoom)
            {
                reason = "inside_building_room";
                return false;
            }

            reason = "lobby_not_ready";
            return false;
        }

        //* این تابع تغییر واقعی وضعیت گیت کلیک فهرست محیط‌ها را همراه نشانی API و وضعیت جاری در لاگ ثبت می‌کند.
        private void LogRoomSelectionGateIfChanged(bool interactable, string reason, string trigger)
        {
            string stateKey = (interactable ? "interactable:" : "blocked:") + reason;
            if (string.Equals(lastLoggedGateReason, stateKey, StringComparison.Ordinal)) return;

            lastLoggedGateReason = stateKey;
            string message =
                "Environment buttons status=" + (interactable ? "interactable" : "blocked")
                + " | reason=" + reason
                + " | trigger=" + trigger
                + " | url=" + ServerConfig.CompletedBuildingsUrl
                + " | " + BuildRoomSelectionGateDetails();

            if (interactable || string.Equals(reason, "inside_building_room", StringComparison.Ordinal)) NetworkFileLogger.Info("LOBBY_1_ROOM_LIST_UI", message);
            else NetworkFileLogger.Warning("LOBBY_1_ROOM_LIST_UI", message);
        }

        //* این تابع وضعیت لحظه‌ای احراز هویت، شبکه، مدیر Realtime و پاسخ ساختمان‌ها را برای عیب‌یابی یکجا توصیف می‌کند.
        private static string BuildRoomSelectionGateDetails()
        {
            RealtimeRoomGameServerManager manager = RealtimeRoomGameServerManager.Instance;
            string managerDetails = manager == null
                ? "managerState=<missing> | isRealtimeReady=False | isJoinedRoom=False | isInsidePublicLobbyRoom=False | isSwitchingFromPublicLobby=False | currentRoomId= | responseItems=0"
                : "managerState=" + RealtimeRoomGameServerManager.CurrentState
                    + " | isRealtimeReady=" + manager.IsRealtimeReady
                    + " | isJoinedRoom=" + manager.IsJoinedRoom
                    + " | isInsidePublicLobbyRoom=" + manager.IsInsidePublicLobbyRoom
                    + " | isSwitchingFromPublicLobby=" + manager.IsSwitchingFromPublicLobbyToBuildingRoom
                    + " | currentRoomId=" + (manager.CurrentRoomId ?? string.Empty)
                    + " | responseItems=" + (manager.CompletedBuildings != null ? manager.CompletedBuildings.Count : 0);

            string routerDetails = StartupNetworkSceneRouter.Instance == null
                ? "networkRouter=missing"
                : "networkRouter=" + StartupNetworkSceneRouter.CurrentState;

            return managerDetails
                + " | " + routerDetails
                + " | globalAuthState=" + GlobalAuthManager.CurrentAuthState;
        }

        #endregion
    }
}
