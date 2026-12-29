#if UNITY_EDITOR
using System;
using TMPro;
using RTLTMPro;   // package com.nosuchstudio.rtltmpro
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace MetaRange.Avatar.EditorLayer
{
    /// <summary>
    /// سیستم مدیریت موقعیت ریسپان آواتار — متارنگ v3.1
    /// Tools → متارنگ → راه‌اندازی سیستم ریسپان آواتار
    /// پنل UI فقط زیر Canvas ساخته می‌شود.
    /// </summary>
    public static class MetaRangeRespawnSetupTool
    {
        const string ProductName = "سیستم مدیریت موقعیت ریسپان آواتار — متارنگ v3.5";
        const string MenuPath = "Tools/متارنگ/راه‌اندازی سیستم ریسپان آواتار";
        const string PackageRoot = "Assets/Benyamin/MetaRangeRespawn";
        const string SystemRootName = "MetaRange_SpawnSystem";
        const string CreateCanvasName = "MetaRange_CreateEnvCanvas";       // Canvas مستقل ماژول (sortingOrder = 100)
        const string LegacyPanelName = "MetaRangeRootPanel";               // نام قدیمی پنل راست — فقط برای مهاجرت
        const string LegacyCreatePanelName = "MetaRange_LeftCreatePanel";  // نام قدیمی پنل چپ — فقط برای مهاجرت

        // ماژول کشویی واحد (راست‌وسط) — ساخته‌شده توسط Setup یا ابزار مهاجرت
        internal const string ModuleRootName = "MetaRange_Module";
        internal const string HeaderButtonName = "HeaderButton";
        internal const string HeaderLabelName = "Label";
        internal const string ContentPanelName = "ContentPanel";
        internal const string PanelContentName = "PanelContent";
        internal const string ScrollbarName = "PanelScrollbar";
        internal const string SectionEnvName = "Section_CreateEnvironment";
        internal const string EnvHeaderName = "CreateEnvHeader";
        internal const string EnvSectionTitle = "ساخت فایل محیط";
        internal const string ModuleHeaderTitle = "ریسپان متارنگ";
        internal const string VoiceSceneAssetPath = "Assets/Scenes/Grpc/WebGL_Enviroment_Voice.unity";
        internal const string DefaultClosedLabel = MetaRangeModuleToggle.DefaultClosedLabel;
        internal const string DefaultOpenLabel = MetaRangeModuleToggle.DefaultOpenLabel;
        const string PrefabPath = PackageRoot + "/Prefabs/PositionCard.prefab";
        const string ServerUrl = MetaRangeConfig.DefaultServerUrl;
        const string PlayBaseUrl = "https://dev-world-3d.metarang.com/game";

        // نام صحنه‌های قطعی پروژه (از DedicatedGameServerRealtimeRoomBinderWebGL استخراج شده:
        // WebGLLobbySceneName / WebGLGameplaySceneName). مبنای تشخیص و لاگ هستند.
        const string LobbySceneName = "Lobby 1 WebGL";
        const string GameplaySceneName = "WebGL_Enviroment";

        [MenuItem(MenuPath)]
        public static void Setup()
        {
            EnsureFolders();

            // آواتار فقط مرجع *اختیاری* ادیتور است (پیش‌نمایش). نبودش مانع Setup نیست،
            // چون منبع حقیقت در Runtime آواتار شبکه (local player) است.
            Transform avatar = ResolveAvatar();

            // ریشه منطقی (بدون UI)
            GameObject systemRoot = FindOrCreateSceneObject(SystemRootName);

            // =============================================================
            // تنظیم مرکزی — تنها جایی که آدرس سرور و لینک در آن ویرایش می‌شود
            // =============================================================
            MetaRangeConfigSource configSource = EnsureConfigSource(systemRoot);

            // =============================================================
            // ماژول کشویی واحد (راست‌وسط): هدر همیشه‌نمایان + محتوای بازشونده
            // شامل ساخت فایل محیط (EnvironmentCreator) و پنل مالک (OwnerPanel)
            // =============================================================
            Canvas canvas = EnsureCreateCanvas();
            EnsureEventSystem();

            // پاک‌سازی نسخهٔ قبلی (ماژول جدید یا دو پنل قدیمی چپ/راست)
            DestroyAllByName(ModuleRootName);
            DestroyAllByName(LegacyPanelName);
            DestroyAllByName(LegacyCreatePanelName);

            // اسکلت ماژول: ریشه + دکمهٔ هدر + پنل محتوا (اسکرول‌شونده)
            GameObject module = CreateModuleRoot(canvas.transform);
            Button headerBtn = CreateHeaderButton(module.transform, out RTLTextMeshPro headerLabel);
            GameObject contentPanel = CreateContentPanel(module.transform, out Transform panelContent);

            // ۰) عنوان ماژول
            RTLTextMeshPro header = CreateRtlTmp(panelContent, "HeaderTitle", ModuleHeaderTitle, FontSizeHeader, TextAlignmentOptions.MidlineRight);
            header.color = HeaderColor;
            header.fontStyle = FontStyles.Bold;

            // ۱) ساخت فایل محیط (EnvironmentCreator) — اولین سکشن تا در همان نمای اولیه دیده شود
            GameObject secEnv = CreateEnvironmentSection(panelContent, out TMP_InputField envInput, out Button createBtn, out RTLTextMeshPro createResult, out EnvironmentCreator envCreator);

            // ۲) مالک: تیک، موقعیت زنده، نام یونیک، دکمه ثبت — فرزند مستقیم این سکشن
            GameObject secOwner = CreateSection(panelContent, "Section_Owner", "۱) پنل مالک", SectionMinHeight);
            Toggle ownerToggle = CreateToggle(secOwner.transform, "OwnerToggle", "مالک هستم");
            RTLTextMeshPro livePos = CreateRtlTmp(secOwner.transform, "LivePositionText", "موقعیت زنده:  X: 0   Y: 0   Z: 0", FontSizeBody, TextAlignmentOptions.MidlineRight);
            SetFixedHeight(livePos, LivePosHeight);   // سه خط متن زنده نباید بریده شود
            TMP_InputField posNameInput = CreateTmpInput(secOwner.transform, "PositionNameInput", "نام موقعیت (یونیک — خالی = خودکار)");
            Button registerBtn = CreateButton(secOwner.transform, "RegisterPositionButton", "ثبت موقعیت", new Color(0.18f, 0.68f, 0.38f));
            RTLTextMeshPro registerStatus = CreateRtlTmp(secOwner.transform, "RegisterStatusText", "", FontSizeBody, TextAlignmentOptions.MidlineRight);
            SetFixedHeight(registerStatus, StatusHeight);   // پیام‌های وضعیت ممکن است دو خط شوند

            // ۳) نتیجه ثبت — فرزند مستقیم پنل (قبل از لیست)؛ تا فعال نشده، لیست جا باز نمی‌کند
            GameObject secResult = CreateSection(panelContent, "Section_Result", "لینک و QR", 0f);
            RTLTextMeshPro linkText = CreateRtlTmp(secResult.transform, "LinkText", "", FontSizeBody, TextAlignmentOptions.MidlineRight);
            SetFixedHeight(linkText, LinkTextHeight);       // لینک کامل چند خطی؛ نباید Ellipsis آن را حذف کند

            // QR در ردیف ثابت (بدون LayoutGroup) تا مربع بماند و کشیده نشود
            GameObject qrRow = CreateUi("QrRow", secResult.transform);
            LayoutElement qrRowLe = qrRow.AddComponent<LayoutElement>();
            qrRowLe.minHeight = QrSize + 16f;
            qrRowLe.preferredHeight = QrSize + 16f;
            RawImage qrImage = CreateQrImage(qrRow.transform, "QrRawImage", QrSize);

            // دکمه‌های کنترل لینک/QR (کپی + دانلود متنی + دانلود تصویر)
            GameObject linkBtns = CreateUi("LinkButtons", secResult.transform);
            HorizontalLayoutGroup lbg = linkBtns.AddComponent<HorizontalLayoutGroup>();
            lbg.spacing = 6;
            lbg.childAlignment = TextAnchor.UpperCenter;
            lbg.childControlWidth = true;
            lbg.childControlHeight = true;
            lbg.childForceExpandWidth = true;
            lbg.childForceExpandHeight = true;
            LayoutElement lbgLe = linkBtns.AddComponent<LayoutElement>();
            lbgLe.minHeight = ButtonHeight;
            lbgLe.preferredHeight = ButtonHeight;

            Button copyLinkBtn = CreateButton(linkBtns.transform, "CopyLinkButton", "کپی لینک", new Color(0.20f, 0.50f, 0.75f));
            Button downloadLinkBtn = CreateButton(linkBtns.transform, "DownloadLinkButton", "دانلود لینک", new Color(0.25f, 0.45f, 0.60f));
            Button downloadQr = CreateButton(linkBtns.transform, "DownloadQrButton", "دانلود QR", new Color(0.35f, 0.35f, 0.40f));

            RTLTextMeshPro linkStatus = CreateRtlTmp(secResult.transform, "LinkStatusText", "", FontSizeBody, TextAlignmentOptions.MidlineRight);
            SetFixedHeight(linkStatus, StatusHeight);

            // ۴) لیست موقعیت‌ها — Scroll فقط و فقط اینجاست، بعد از دکمه ثبت
            GameObject secList = CreateSection(panelContent, "Section_PositionList", "۲) موقعیت‌های ذخیره‌شده", SectionMinHeight);
            RTLTextMeshPro emptyList = CreateRtlTmp(secList.transform, "EmptyListText", "هنوز موقعیتی ثبت نشده", FontSizeBody, TextAlignmentOptions.MidlineRight);
            RectTransform cardContainer = CreateScrollContent(secList.transform, "PositionsScroll");

            // ارتفاع واقعی هر سکشن محاسبه می‌شود تا overlap نداشته باشیم
            FinalizeEnvironmentSection(secEnv);
            FinalizeSection(secOwner);
            FinalizeSection(secResult);   // هنوز فعال است
            FinalizeSection(secList);
            secResult.SetActive(false);   // مخفی تا ثبت موفق

            // چیدمان نهایی پس از تثبیت ارتفاع‌ها تا صحنه با اندازه‌های درست ذخیره شود
            LayoutRebuilder.MarkLayoutForRebuild(panelContent as RectTransform);
            LayoutRebuilder.ForceRebuildLayoutImmediate(panelContent as RectTransform);

            GameObject cardPrefab = EnsureCardPrefab();

            var ownerPanel = contentPanel.GetComponent<OwnerPanel>() ?? Undo.AddComponent<OwnerPanel>(contentPanel);
            BindOwnerPanel(
                ownerPanel,
                ownerToggle, avatar, livePos, posNameInput, registerBtn, registerStatus,
                secResult, linkText, qrImage, downloadQr, copyLinkBtn, downloadLinkBtn, linkStatus,
                secList, emptyList, cardContainer, cardPrefab);

            // حالت پیش‌فرض: بسته (فقط دکمهٔ هدر دیده می‌شود) + کنترلر باز/بسته‌شدن
            ConfigureModuleToggle(module, headerBtn, headerLabel, contentPanel, contentPanel.GetComponent<CanvasGroup>());

            var spawn = systemRoot.GetComponent<SpawnFromURL>() ?? Undo.AddComponent<SpawnFromURL>(systemRoot);
            BindSpawnFromURL(spawn, avatar);

            // بریج ادغام با Network_A (برنچ gRPC) — اختیاری و بدون وابستگی سخت
            System.Type bridgeType = FindBridgeType();
            if (bridgeType != null)
            {
                Component bridge = systemRoot.GetComponent(bridgeType) ?? Undo.AddComponent(systemRoot, bridgeType);
                var bso = new SerializedObject(bridge);
                SetRef(bso, "ownerPanel", ownerPanel);
                    bso.ApplyModifiedPropertiesWithoutUndo();
                LogNulls(bso, "MetaRangeNetworkSpawnBridge");
                Debug.Log("[متارنج] بریج شبکه (Network_A) به MetaRange_SpawnSystem اضافه شد.");

                // بریج دکمهٔ محیط لابی (Lobby 1 WebGL) → نام اتاق به‌عنوان env متارنج.
                // این کامپوننت خودش DontDestroyOnLoad می‌شود تا با لود صحنهٔ گیم‌پلی از بین نرود،
                // پس فقط bind لازم دارد و می‌تواند روی همان ریشهٔ سیستم بنشیند.
                System.Type lobbyBridgeType = FindLobbyBridgeType();
                if (lobbyBridgeType != null)
                {
                    Component lobbyBridge = systemRoot.GetComponent(lobbyBridgeType) ?? Undo.AddComponent(systemRoot, lobbyBridgeType);
                    var lso = new SerializedObject(lobbyBridge);
                    SetRef(lso, "networkSpawnBridge", bridge);
                            lso.ApplyModifiedPropertiesWithoutUndo();
                    LogNulls(lso, "MetaRangeLobbyEnvironmentBridge");
                    Debug.Log("[متارنج] بریج لابی (دکمهٔ محیط) به MetaRange_SpawnSystem اضافه شد.");
                }
            }

            Selection.activeGameObject = module;
            EditorGUIUtility.PingObject(module);
            EditorSceneManager.MarkSceneDirty(SceneManager.GetActiveScene());

            Debug.Log("[متارنگ] راه‌اندازی کامل شد — " + ProductName + "\n" +
                      "صحنهٔ فعال: " + SceneManager.GetActiveScene().name +
                      "   |   لابی: " + LobbySceneName +
                      "   |   محیط: " + GameplaySceneName + "\n" +
                      "ماژول کشویی: " + ModuleRootName + " → " + HeaderButtonName + " + " + ContentPanelName +
                      " (OwnerPanel + " + SectionEnvName + " / EnvironmentCreator)\n" +
                      "بریج لابی (create-env + Context.env): " +
                          (FindLobbyBridgeType() != null ? "نصب‌شده" : "★ موجود نیست") +
                          "   |   تنظیم مرکزی: " + MetaRangeConfig.Describe() +
                          "   |   Context.env فعلی: " +
                          (string.IsNullOrEmpty(EnvironmentCreator.StoredEnvironmentName)
                              ? "(قفل نشده — از دکمهٔ لابی پر می‌شود)"
                              : EnvironmentCreator.StoredEnvironmentName) + "\n" +
                      "آواتار ادیتور: " + (avatar == null ? "ندارد (Reference خالی گذاشته شد)" : avatar.name) +
                      "   |   مرجع Runtime: local player شبکه (SkinAvatar_Net_Player)" +
                      "   |   سرور: " + ServerUrl);
        }

        // =====================================================================
        // وضعیت Context مشترک محیط (برای بازرسی سریع)
        // =====================================================================

        [MenuItem("Tools/متارنج/نمایش Context محیط فعلی")]
        public static void ShowEnvironmentContext()
        {
            Debug.Log(
                "[متارنج] Context محیط" +
                " | StoredEnvironmentName = " +
                (string.IsNullOrEmpty(EnvironmentCreator.StoredEnvironmentName)
                    ? "(خالی)" : EnvironmentCreator.StoredEnvironmentName) +
                " | صحنهٔ فعال = " + SceneManager.GetActiveScene().name +
                " | لابی = " + LobbySceneName +
                " | محیط = " + GameplaySceneName);
        }

        // =====================================================================
        // Bind
        // =====================================================================

        static void BindEnvironmentCreator(EnvironmentCreator c, TMP_InputField input, Button btn, RTLTextMeshPro result)
        {
            var so = new SerializedObject(c);
            SetRef(so, "nameInput", input);
            SetRef(so, "createButton", btn);
            SetRef(so, "resultText", result);
            so.ApplyModifiedPropertiesWithoutUndo();
            LogNulls(so, "EnvironmentCreator");
        }

static void BindOwnerPanel(
              OwnerPanel c,
            Toggle toggle, Transform avatar, RTLTextMeshPro livePos,
            TMP_InputField posNameInput, Button register, RTLTextMeshPro registerStatus,
            GameObject sectionResult, RTLTextMeshPro linkText, RawImage qr, Button downloadQr,
            Button copyLink, Button downloadLink, RTLTextMeshPro linkStatus,
            GameObject sectionList, RTLTextMeshPro emptyList, RectTransform content, GameObject cardPrefab)
        {
            var so = new SerializedObject(c);
            SetRef(so, "ownerToggle", toggle);
            SetRef(so, "avatar", avatar);
            SetRef(so, "livePosText", livePos);
            SetRef(so, "positionNameInput", posNameInput);
            SetRef(so, "registerButton", register);
            SetRef(so, "registerStatusText", registerStatus);
            SetRef(so, "sectionResult", sectionResult);
            SetRef(so, "linkText", linkText);
            SetRef(so, "qrImage", qr);
            SetRef(so, "downloadQrButton", downloadQr);
            SetRef(so, "copyLinkButton", copyLink);
            SetRef(so, "downloadLinkButton", downloadLink);
            SetRef(so, "linkStatusText", linkStatus);
            SetRef(so, "sectionPositionList", sectionList);
            SetRef(so, "emptyListText", emptyList);
            SetRef(so, "cardContainer", content);
            SetRef(so, "cardPrefab", cardPrefab);
            so.ApplyModifiedPropertiesWithoutUndo();
            LogNulls(so, "OwnerPanel");
        }

        static void BindSpawnFromURL(SpawnFromURL c, Transform avatar)
        {
            var so = new SerializedObject(c);
            SetRef(so, "avatarTransform", avatar);
            SetRef(so, "avatar", avatar);
            so.ApplyModifiedPropertiesWithoutUndo();
            LogNulls(so, "SpawnFromURL");
        }

        static void SetRef(SerializedObject so, string prop, UnityEngine.Object value)
        {
            SerializedProperty p = so.FindProperty(prop);
            if (p != null)
                p.objectReferenceValue = value;
        }

        static void SetString(SerializedObject so, string prop, string value)
        {
            SerializedProperty p = so.FindProperty(prop);
            if (p != null)
                p.stringValue = value;
        }

        static void SetBool(SerializedObject so, string prop, bool value)
        {
            SerializedProperty p = so.FindProperty(prop);
            if (p != null)
                p.boolValue = value;
        }

        static void LogNulls(SerializedObject so, string label)
        {
            so.Update();
            SerializedProperty it = so.GetIterator();
            bool enterChildren = true;
            while (it.NextVisible(enterChildren))
            {
                enterChildren = false;
                if (it.propertyType == SerializedPropertyType.ObjectReference && it.objectReferenceValue == null)
                    Debug.LogWarning("[MetaRange] " + label + " فیلد خالی: " + it.name);
            }
        }

        // =====================================================================
        // نگهبان قرارداد دکمهٔ محیط لابی (Lobby 1 WebGL)
        // =====================================================================

        [MenuItem("Tools/متارنج/بررسی اتصال لابی (Lobby 1 WebGL)")]
        public static void VerifyLobbyContract()
        {
            const string managerTypeName = "Network_A.Realtime.Controllers.RealtimeRoomGameServerManager";
            const string clientTypeName = "MetaverseNetworkClient";

            System.Text.StringBuilder report = new System.Text.StringBuilder();
            report.AppendLine("=== اتصال دکمهٔ محیط لابی ⇒ متارنج ===");

            System.Type managerType = FindTypeByName(managerTypeName);
            System.Type clientType = FindTypeByName(clientTypeName);
            System.Type lobbyControllerType = FindTypeByName("Network_A.Lobby.Lobby1RealtimeSceneController");
            System.Type itemViewType = FindTypeByName("Network_A.Lobby.CompletedBuildingRoomListItemView");

            report.AppendLine(MemberRow("RealtimeRoomGameServerManager", managerType == null, "کلاس مدیر ریل‌تایم"));
            report.AppendLine(MemberRow("Lobby1RealtimeSceneController", lobbyControllerType == null, "کنترلر صحنهٔ لابی (سازندهٔ دکمه‌ها)"));
            report.AppendLine(MemberRow("CompletedBuildingRoomListItemView", itemViewType == null, "ویوی آیتم روم (کلیک دکمه)"));

            if (managerType != null)
            {
                System.Reflection.EventInfo joined = managerType.GetEvent("OnRoomJoinedFor3D",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
                System.Reflection.EventInfo left = managerType.GetEvent("OnRoomLeftFor3D",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
                System.Reflection.PropertyInfo roomName = managerType.GetProperty("CurrentRoomName",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);

                report.AppendLine(MemberRow("OnRoomJoinedFor3D (static event)", joined == null, "رویداد ورود به محیط"));
                report.AppendLine(MemberRow("OnRoomLeftFor3D (static event)", left == null, "رویداد خروج از محیط"));
                report.AppendLine(MemberRow("CurrentRoomName", roomName == null, "کد ساختمان = نام محیط متارنج"));
            }

            if (clientType != null)
            {
                System.Reflection.PropertyInfo userId = clientType.GetProperty("userId",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
                report.AppendLine(MemberRow("MetaverseNetworkClient.userId", userId == null, "انتخاب نقطهٔ اسپان بین بازیکنان"));
            }

            System.Type bridgeType = FindTypeByName("MetaRange.Avatar.MetaRangeLobbyEnvironmentBridge");
            MonoBehaviour instanceInScene = bridgeType == null
                ? null
                : UnityEngine.Object.FindAnyObjectByType(bridgeType) as MonoBehaviour;

            report.AppendLine(MemberRow("MetaRangeLobbyEnvironmentBridge (کلاس)", bridgeType == null, "بریج لابی"));
            report.AppendLine(MemberRow("MetaRangeLobbyEnvironmentBridge (نمونه در صحنه)", instanceInScene == null,
                "اگر نبود، خودش هنگام اجرا ساخته می‌شود"));

            report.AppendLine();
            report.AppendLine(LobbyNetworkHooks.Describe());
            report.AppendLine("نگاشت: env = کد ساختمان (CurrentRoomName)  |  spawn = یکی از نقاط /api/list-positions?env=<کد ساختمان>");
            report.AppendLine("جریان: OnRoomJoinedFor3D ⇒ create-env (idempotent) ⇒ Context.env قفل ⇒ list-positions ⇒ get-position ⇒ TryApplyPose روی local player شبکه");
            report.AppendLine();

            report.AppendLine("— صحنه‌ها —");
            report.AppendLine("  لابی      : " + LobbySceneName + "   موجود در Build Settings: " + SceneInBuildSettings(LobbySceneName));
            report.AppendLine("  محیط      : " + GameplaySceneName + "   موجود در Build Settings: " + SceneInBuildSettings(GameplaySceneName));
            report.AppendLine("  صحنهٔ فعال: " + SceneManager.GetActiveScene().name);
            report.AppendLine("  LoadMode  : Single  ⇒  ریشهٔ متارنج باید DontDestroyOnLoad باشد (AutoBootstrap)");

            report.AppendLine();
            report.AppendLine("— Context مشترک محیط —");
            report.AppendLine("  EnvironmentCreator.StoredEnvironmentName = " +
                (string.IsNullOrEmpty(EnvironmentCreator.StoredEnvironmentName)
                    ? "(خالی — با کلیک روی دکمهٔ محیط قفل می‌شود)"
                    : EnvironmentCreator.StoredEnvironmentName));

            report.AppendLine();
            report.AppendLine("— سرور لوکال متارنج —");
            report.AppendLine("  تنظیم مرکزی (تنها جای ویرایش): " + MetaRangeConfig.Describe());

            report.AppendLine();
            report.AppendLine("— منبع آواتار —");
            report.AppendLine("  منبع آواتار Runtime = Network local player | Editor selection فقط اختیاری است");
            report.AppendLine("  اولویت: ① local player شبکه (TryGetLocalPlayer + IsLocalPlayer/IsLocalOwner + G7ThreeDModeController.LocalPlayer)");
            report.AppendLine("          ② نام دقیق SkinAvatar_Net_Player  ③ تگ Player  ④ سایر نام‌های رایج");
            report.AppendLine("  fallback آفلاین (②..④) فقط وقتی Network_A در دسترس نیست یا بعد از ۵ ثانیه انتظار local player.");
            report.AppendLine("  Light/Camera/AudioListener/Canvas/EventSystem هرگز مرجع آواتار نمی‌شوند. Setup بدون آبجکت Player هم کامل می‌شود.");
            report.AppendLine("  ⇒ پس از Join، OwnerPanel و MetaRangeNetworkSpawnBridge خودکار روی آواتار شبکه SkinAvatar_Net_Player می‌نشینند.");

            Debug.Log(report.ToString());
        }

        static bool SceneInBuildSettings(string sceneName)
        {
            EditorBuildSettingsScene[] scenes = EditorBuildSettings.scenes;
            for (int i = 0; i < scenes.Length; i++)
            {
                if (scenes[i] != null &&
                    string.Equals(System.IO.Path.GetFileNameWithoutExtension(scenes[i].path), sceneName, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        static string MemberRow(string member, bool missing, string role)
        {
            return "  " + (missing ? "MISS" : "OK  ") + "  " + member + "  ← " + role;
        }

        static System.Type FindTypeByName(string fullName)
        {
            foreach (System.Reflection.Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                System.Type t = asm.GetType(fullName);
                if (t != null) return t;
            }
            return null;
        }

        // =====================================================================
        // Canvas / EventSystem / Folders
        // =====================================================================

        static void EnsureFolders()
        {
            if (!AssetDatabase.IsValidFolder("Assets/Benyamin"))
                AssetDatabase.CreateFolder("Assets", "Benyamin");
            if (!AssetDatabase.IsValidFolder(PackageRoot))
                AssetDatabase.CreateFolder("Assets/Benyamin", "MetaRangeRespawn");
            if (!AssetDatabase.IsValidFolder(PackageRoot + "/Prefabs"))
                AssetDatabase.CreateFolder(PackageRoot, "Prefabs");
            if (!AssetDatabase.IsValidFolder(PackageRoot + "/Scripts"))
                AssetDatabase.CreateFolder(PackageRoot, "Scripts");
            if (!AssetDatabase.IsValidFolder(PackageRoot + "/Editor"))
                AssetDatabase.CreateFolder(PackageRoot, "Editor");
            if (!AssetDatabase.IsValidFolder(PackageRoot + "/Docs"))
                AssetDatabase.CreateFolder(PackageRoot, "Docs");
        }

        static void EnsureEventSystem()
        {
            if (UnityEngine.Object.FindAnyObjectByType<EventSystem>() != null) return;
            GameObject go = new GameObject("EventSystem", typeof(EventSystem), typeof(StandaloneInputModule));
            Undo.RegisterCreatedObjectUndo(go, "Create EventSystem");
        }

        static GameObject FindOrCreateSceneObject(string name)
        {
            GameObject existing = GameObject.Find(name);
            if (existing != null) return existing;
            GameObject go = new GameObject(name);
            Undo.RegisterCreatedObjectUndo(go, "Create " + name);
            return go;
        }

        /// <summary>
        /// تنظیم مرکزی متارنج را روی ریشهٔ دائمی می‌سازد/به‌روز می‌کند.
        /// همهٔ اسکریپت‌ها آدرس سرور و لینک را از همین می‌خوانند، پس
        /// «Tools ▸ متارنج ▸ راه‌اندازی» تنها جایی است که آدرس تعیین می‌شود.
        /// </summary>
        static MetaRangeConfigSource EnsureConfigSource(GameObject systemRoot)
        {
            // صحنه‌های قدیمی ممکن است یک کامپوننت ConfigSource با اسکریپت گم‌شده داشته باشند
            // (وقتی کلاس MonoBehaviour در فایل هم‌نام نبود). قبل از افزودن نمونهٔ سالم، آن را بردار.
            int missingOnRoot = GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(systemRoot);
            if (missingOnRoot > 0)
            {
                Undo.RegisterCompleteObjectUndo(systemRoot, "Remove missing MetaRange scripts");
                int removed = GameObjectUtility.RemoveMonoBehavioursWithMissingScript(systemRoot);
                Debug.LogWarning("[متارنج] " + removed + " کامپوننت Missing Script روی «" + systemRoot.name +
                                 "» پیدا و حذف شد (ConfigSource دوباره سالم ساخته می‌شود).");
            }

            MetaRangeConfigSource src = systemRoot.GetComponent<MetaRangeConfigSource>();
            if (src == null)
            {
                // اگر جای دیگری در صحنه هست، همان را بردار (تک‌نمونه)
                src = UnityEngine.Object.FindAnyObjectByType<MetaRangeConfigSource>();
                if (src == null)
                {
                    src = Undo.AddComponent<MetaRangeConfigSource>(systemRoot);
                }
            }

            var so = new SerializedObject(src);
            // مقدار موجود کاربر حفظ می‌شود؛ فقط فیلدِ خالی با پیش‌فرض پر می‌شود
            string currentServer = so.FindProperty("serverUrl") != null ? so.FindProperty("serverUrl").stringValue : "";
            string currentPlay = so.FindProperty("playBaseUrl") != null ? so.FindProperty("playBaseUrl").stringValue : "";
            if (string.IsNullOrWhiteSpace(currentServer)) SetString(so, "serverUrl", ServerUrl);
            if (string.IsNullOrWhiteSpace(currentPlay)) SetString(so, "playBaseUrl", PlayBaseUrl);
            so.ApplyModifiedPropertiesWithoutUndo();

            EditorUtility.SetDirty(src);
            return src;
        }

        static void DestroyAllByName(string name)
        {
            // همه نمونه‌های هم‌نام در صحنه (حتی غیرفعال)
            Transform[] all = Resources.FindObjectsOfTypeAll<Transform>();
            for (int i = 0; i < all.Length; i++)
            {
                Transform t = all[i];
                if (t == null || t.name != name) continue;
                if (string.IsNullOrEmpty(t.gameObject.scene.name)) continue; // prefab asset نه
                Undo.DestroyObjectImmediate(t.gameObject);
            }
        }

        // =====================================================================
        // UI builders
        // =====================================================================

        // رنگ‌های مشترک پنل (کنتراست بالا روی زمینهٔ تیره)
        static readonly Color PanelBg = new Color(0.08f, 0.09f, 0.12f, 0.96f);
        static readonly Color SectionBg = new Color(1f, 1f, 1f, 0.07f);
        static readonly Color HeaderColor = new Color(1f, 1f, 1f, 1f);
        static readonly Color SectionTitleColor = new Color(0.85f, 0.90f, 1f, 1f);
        static readonly Color BodyTextColor = new Color(0.93f, 0.93f, 0.96f, 1f);

// ───────────── اندازه‌های خوانا (درشت، مناسب موبایل / Game View) ─────────────
// layout دست‌نخورده است؛ فقط فونت‌ها و ارتفاع‌های متن بزرگ شده‌اند.
static readonly int FontSizeHeader = 30;     // عنوان پنل
static readonly int FontSizeTitle = 34;      // عنوان بخش
static readonly int FontSizeBody = 26;       // متن بدنه / وضعیت / مختصات زنده
static readonly int FontSizeButton = 28;     // برچسب دکمه‌ها
static readonly int FontSizeInput = 24;      // ورودی متن
static readonly int FontSizeFieldLabel = 22; // برچسب فیلدهای کارت (X/Y/Z)
static readonly int FontSizeCard = 24;       // متن کارت
static readonly int FontSizeCardSmall = 20;  // متن ریز کارت

// ارتفاع‌ها — ارتفاع متن‌های Ellipsis از روی line-height همان فونت محاسبه می‌شود
// (اگر کادر از line-height کوتاه‌تر باشد، TMP با overflowMode=Ellipsis کل متن را بی‌نشان می‌کند)
static readonly float ButtonHeight = 64f;    // دکمه‌ها
static readonly float ToggleHeight = 48f;    // تیک «مالک هستم»
static readonly float FieldRowHeight = 58f;  // ردیف فیلدهای کارت
static readonly float LivePosHeight = 140f;  // سه خط مختصات زنده
static float StatusHeight => RtlTmpMultiLineHeight(FontSizeBody, 2);    // متن وضعیت (دو خط)
static float LinkTextHeight => RtlTmpMultiLineHeight(FontSizeBody, 3);  // لینک کامل (تا سه خط)
static readonly float SectionMinHeight = 330f;
static readonly float ScrollMinHeight = 260f;
static readonly float ScrollPreferredHeight = 340f;
static readonly float QrSize = 156f;
static readonly float CardWidth = 420f;
static readonly float CardHeight = 250f;   // نام + مختصات + چرخش (۳ خط) + دکمه
static readonly float PanelWidth = 520f;       // عرض ماژول کشویی
// چیدمان راست‌وسط: نوار آزاد بین ویس‌پنل بالا/Consent (پایین‌ترین لبه y≈714) و
// کنترل‌های پایین‌راست/DaysNight HUD (بالاترین لبه y≈210) در رفرنس 1920×1080.
static readonly float ModuleRightMargin = 16f;
static readonly float ModuleTopOffset = 376f;    // لبهٔ بالا = 704 (۱۰px زیر Consent)
static readonly float ModuleBottomOffset = 222f; // لبهٔ پایین = 222 (۱۲px بالای DayNight HUD)
static readonly float HeaderWidth = 268f;
static readonly float HeaderHeight = MetaRangeModuleToggle.DefaultHeaderHeight;
static readonly float HeaderContentGap = MetaRangeModuleToggle.HeaderContentGap;
static readonly int HeaderFontSize = 21;
static readonly Color HeaderBgColor = new Color(0.14f, 0.34f, 0.58f, 0.98f);

        /// <summary>Canvas مستقل ماژول (ScreenSpaceOverlay، sortingOrder=100، رفرنس 1920×1080)</summary>
        static Canvas EnsureCreateCanvas()
        {
            GameObject existing = GameObject.Find(CreateCanvasName);
            if (existing != null && existing.GetComponent<Canvas>() != null)
                return ConfigureCreateCanvas(existing);

            GameObject go = new GameObject(CreateCanvasName, typeof(RectTransform));
            Undo.RegisterCreatedObjectUndo(go, "Create " + CreateCanvasName);
            go.AddComponent<Canvas>();
            go.AddComponent<GraphicRaycaster>();
            go.AddComponent<CanvasScaler>();
            return ConfigureCreateCanvas(go);
        }

        /// <summary>
        /// Canvas ماژول را طوری تنظیم می‌کند که مستقل از Canvas اصلی (0) و زیر منوی MODULES (500) رندر شود.
        /// برای صحنه‌های ازقبل‌ساخته (مهاجرت) هم بدون ساختن Canvas تکراری قابل استفاده است.
        /// </summary>
        internal static Canvas ConfigureCreateCanvas(GameObject canvasGo)
        {
            if (canvasGo == null) return null;

            Canvas found = canvasGo.GetComponent<Canvas>();
            if (found == null) found = Undo.AddComponent<Canvas>(canvasGo);
            found.renderMode = RenderMode.ScreenSpaceOverlay;
            found.sortingOrder = 100;      // روی Canvas اصلی (0) و زیر منوی MODULES (500)

            EnsureRaycaster(canvasGo);
            CanvasScaler scaler = canvasGo.GetComponent<CanvasScaler>();
            if (scaler == null) scaler = Undo.AddComponent<CanvasScaler>(canvasGo);
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;

            int uiLayer = LayerMask.NameToLayer("UI");
            if (uiLayer >= 0) canvasGo.layer = uiLayer;
            return found;
        }

        static void EnsureRaycaster(GameObject canvasGo)
        {
            if (canvasGo.GetComponent<GraphicRaycaster>() == null)
                Undo.AddComponent<GraphicRaycaster>(canvasGo);
            if (canvasGo.GetComponent<CanvasScaler>() == null)
                Undo.AddComponent<CanvasScaler>(canvasGo);
        }

        // =====================================================================
        // ماژول کشویی واحد (MetaRange_Module) — سازنده‌ها و چیدمان مشترک با ابزار مهاجرت
        // =====================================================================

        /// <summary>ریشهٔ ماژول: راست‌چین، عمودی کشیده بین ModuleTopOffset و ModuleBottomOffset.</summary>
        internal static GameObject CreateModuleRoot(Transform canvasTransform)
        {
            GameObject module = CreateUi(ModuleRootName, canvasTransform);
            return ApplyModuleRootLayout(module);
        }

        internal static GameObject ApplyModuleRootLayout(GameObject module)
        {
            RectTransform rt = module.GetComponent<RectTransform>();
            if (rt == null) rt = module.AddComponent<RectTransform>();
            rt.anchorMin = new Vector2(1f, 0f);
            rt.anchorMax = new Vector2(1f, 1f);
            rt.pivot = new Vector2(1f, 0.5f);
            rt.anchoredPosition = new Vector2(-ModuleRightMargin, (ModuleBottomOffset - ModuleTopOffset) * 0.5f);
            rt.sizeDelta = new Vector2(PanelWidth, -(ModuleTopOffset + ModuleBottomOffset));
            rt.localScale = Vector3.one;
            rt.localRotation = Quaternion.identity;
            return module;
        }

        /// <summary>دکمهٔ هدر همیشه‌نمایان در گوشهٔ بالا-راست ماژول.</summary>
        internal static Button CreateHeaderButton(Transform moduleTransform, out RTLTextMeshPro label)
        {
            GameObject go = CreateUi(HeaderButtonName, moduleTransform);
            return ApplyHeaderButtonLayout(go, out label);
        }

        internal static Button ApplyHeaderButtonLayout(GameObject headerGo, out RTLTextMeshPro label)
        {
            RectTransform rt = headerGo.GetComponent<RectTransform>();
            if (rt == null) rt = headerGo.AddComponent<RectTransform>();
            rt.anchorMin = new Vector2(1f, 1f);
            rt.anchorMax = new Vector2(1f, 1f);
            rt.pivot = new Vector2(1f, 1f);
            rt.anchoredPosition = Vector2.zero;
            rt.sizeDelta = new Vector2(HeaderWidth, HeaderHeight);
            rt.localScale = Vector3.one;
            rt.localRotation = Quaternion.identity;

            Image img = headerGo.GetComponent<Image>();
            if (img == null) img = Undo.AddComponent<Image>(headerGo);
            img.color = HeaderBgColor;
            img.raycastTarget = true;

            Button btn = headerGo.GetComponent<Button>();
            if (btn == null) btn = Undo.AddComponent<Button>(headerGo);
            btn.targetGraphic = img;
            ColorBlock cb = btn.colors;
            cb.normalColor = Color.white;
            cb.highlightedColor = new Color(0.90f, 0.95f, 1f, 1f);
            cb.pressedColor = new Color(0.75f, 0.82f, 0.90f, 1f);
            cb.selectedColor = Color.white;
            cb.disabledColor = new Color(0.5f, 0.5f, 0.5f, 0.5f);
            cb.colorMultiplier = 1f;
            cb.fadeDuration = 0.08f;
            btn.colors = cb;

            Transform labelTf = headerGo.transform.Find(HeaderLabelName);
            RTLTextMeshPro tmp;
            if (labelTf != null)
            {
                tmp = labelTf.GetComponent<RTLTextMeshPro>();
                if (tmp == null) tmp = labelTf.gameObject.AddComponent<RTLTextMeshPro>();
            }
            else
            {
                tmp = CreateRtlTmp(headerGo.transform, HeaderLabelName, DefaultClosedLabel, HeaderFontSize, TextAlignmentOptions.Center);
                labelTf = tmp.transform;
            }

            label = tmp;
            label.text = DefaultClosedLabel;
            label.fontSize = HeaderFontSize;
            label.fontSizeMin = 14f;
            label.fontSizeMax = HeaderFontSize;
            label.enableAutoSizing = true;              // برچسب هدر همیشه در یک خط جا می‌شود
            label.fontStyle = FontStyles.Bold;
            label.color = Color.white;
            label.alignment = TextAlignmentOptions.Center;
            label.textWrappingMode = TextWrappingModes.NoWrap;
            label.overflowMode = TextOverflowModes.Overflow;
            label.raycastTarget = false;

            // برچسب هدر لاتین است («MetaRange Respawn  v/^») ⇒ شکل‌دهی/RTL متن فارسی خاموش
            // تا RTLTextMeshPro ترتیب حروف لاتین را برعکس نکند.
            label.Farsi = false;
            label.PreserveNumbers = false;
            label.ForceFix = false;
            label.FixTags = false;

            SetStretch(label.rectTransform, 4f);
            label.rectTransform.offsetMin = new Vector2(10f, 4f);
            label.rectTransform.offsetMax = new Vector2(-10f, -4f);

            LayoutElement labelLe = label.GetComponent<LayoutElement>();
            if (labelLe != null) Undo.DestroyObjectImmediate(labelLe);

            if (headerGo.transform.GetSiblingIndex() != 0)
                headerGo.transform.SetAsFirstSibling();

            return btn;
        }

        /// <summary>پنل محتوای کشویی (اسکرول‌شونده) — زیر دکمهٔ هدر، هم‌عرض ماژول و با ارتفاع بازِ قابل تنظیم.</summary>
        internal static GameObject CreateContentPanel(Transform moduleTransform, out Transform content)
        {
            GameObject panel = CreateUi(ContentPanelName, moduleTransform);
            return ApplyContentPanelLayout(panel, out content);
        }

        internal static GameObject ApplyContentPanelLayout(GameObject panel)
        {
            Transform content;
            return ApplyContentPanelLayout(panel, out content);
        }

        static GameObject ApplyContentPanelLayout(GameObject panel, out Transform content)
        {
            RectTransform rt = panel.GetComponent<RectTransform>();
            if (rt == null) rt = panel.AddComponent<RectTransform>();

            float gap = HeaderHeight + HeaderContentGap;
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(1f, 1f);
            rt.pivot = new Vector2(0.5f, 1f);
            rt.anchoredPosition = new Vector2(0f, -gap);            // لبهٔ بالا ۸px زیر هدر ثابت
            rt.sizeDelta = new Vector2(0f, MetaRangeModuleToggle.DefaultContentHeight); // ارتفاع باز (قابل تنظیم روی MetaRange_Module)
            rt.localScale = Vector3.one;
            rt.localRotation = Quaternion.identity;

            Image img = panel.GetComponent<Image>();
            if (img == null) img = Undo.AddComponent<Image>(panel);
            img.color = PanelBg;
            img.raycastTarget = true;

            // ⛔ RectMask2D (نه Mask): کلیپ مستطیلی بدون گرافیک اضافه و بدون خراب‌کردن کلیک
            RectMask2D rectMask = panel.GetComponent<RectMask2D>();
            if (rectMask == null) rectMask = Undo.AddComponent<RectMask2D>(panel);
            rectMask.padding = Vector4.zero;

            CanvasGroup canvasGroup = panel.GetComponent<CanvasGroup>();
            if (canvasGroup == null) canvasGroup = Undo.AddComponent<CanvasGroup>(panel);
            canvasGroup.alpha = 1f;
            canvasGroup.interactable = true;
            canvasGroup.blocksRaycasts = true;
            canvasGroup.ignoreParentGroups = false;

            Transform contentTf = panel.transform.Find(PanelContentName);
            if (contentTf == null)
            {
                GameObject contentGo = CreateUi(PanelContentName, panel.transform);
                ConfigurePanelContent(contentGo);
                contentTf = contentGo.transform;
            }
            else
            {
                ConfigurePanelContent(contentTf.gameObject);
            }
            content = contentTf;

            ScrollRect scroll = panel.GetComponent<ScrollRect>();
            if (scroll == null) scroll = Undo.AddComponent<ScrollRect>(panel);
            scroll.horizontal = false;
            scroll.vertical = true;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.elasticity = 0.02f;
            scroll.scrollSensitivity = 40f;
            scroll.inertia = true;
            scroll.viewport = rt;
            scroll.content = contentTf as RectTransform;

            Transform barTf = panel.transform.Find(ScrollbarName);
            Scrollbar bar = barTf != null ? barTf.GetComponent<Scrollbar>() : null;
            if (bar == null)
            {
                if (barTf != null) Undo.DestroyObjectImmediate(barTf.gameObject);
                CreatePanelScrollbar(panel.transform, scroll);
            }
            else
            {
                scroll.verticalScrollbar = bar;
                scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
            }

            // ترتیب: محتوا اول، نوار اسکرول بعد (نوار روی لبهٔ چپ محتوا)
            if (contentTf.GetSiblingIndex() != 0) contentTf.SetAsFirstSibling();
            Transform barCheck = panel.transform.Find(ScrollbarName);
            if (barCheck != null) barCheck.SetAsLastSibling();

            return panel;
        }

        static void ConfigurePanelContent(GameObject contentGo)
        {
            RectTransform contentRt = contentGo.GetComponent<RectTransform>();
            if (contentRt == null) contentRt = contentGo.AddComponent<RectTransform>();
            contentRt.anchorMin = new Vector2(0f, 1f);
            contentRt.anchorMax = new Vector2(1f, 1f);
            contentRt.pivot = new Vector2(0.5f, 1f);
            contentRt.anchoredPosition = Vector2.zero;
            contentRt.sizeDelta = new Vector2(0f, 0f);
            contentRt.localScale = Vector3.one;

            VerticalLayoutGroup vlg = contentGo.GetComponent<VerticalLayoutGroup>();
            if (vlg == null) vlg = Undo.AddComponent<VerticalLayoutGroup>(contentGo);
            vlg.padding = new RectOffset(16, 16, 16, 16);
            vlg.spacing = 14;
            vlg.childAlignment = TextAnchor.UpperCenter;
            vlg.childControlWidth = true;
            vlg.childControlHeight = false;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;
            vlg.childScaleWidth = false;
            vlg.childScaleHeight = false;

            ContentSizeFitter fitter = contentGo.GetComponent<ContentSizeFitter>();
            if (fitter == null) fitter = Undo.AddComponent<ContentSizeFitter>(contentGo);
            fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;   // ← رشد با محتوا
        }

        /// <summary>سکشن ساخت محیط داخل PanelContent (EnvironmentCreator + ورودی/دکمه/نتیجه).</summary>
        internal static GameObject CreateEnvironmentSection(
            Transform panelContent,
            out TMP_InputField input,
            out Button createBtn,
            out RTLTextMeshPro result,
            out EnvironmentCreator envCreator)
        {
            GameObject sec = CreateSection(panelContent, SectionEnvName, string.Empty, 0f);
            ApplyEnvironmentSectionStyle(sec);

            input = CreateTmpInput(sec.transform, "EnvNameInput", "نام محیط (خالی = خودکار)");
            createBtn = CreateButton(sec.transform, "CreateEnvButton", "ساخت فایل محیط", new Color(0.20f, 0.45f, 0.85f));
            result = CreateRtlTmp(sec.transform, "CreateEnvResult", "", FontSizeBody, TextAlignmentOptions.MidlineRight);
            SetFixedHeight(result, StatusHeight);

            envCreator = sec.GetComponent<EnvironmentCreator>();
            if (envCreator == null) envCreator = Undo.AddComponent<EnvironmentCreator>(sec);
            BindEnvironmentCreator(envCreator, input, createBtn, result);
            return sec;
        }

        /// <summary>ظاهر سکشن ساخت محیط را با سایر سکشن‌های PanelContent یکدست می‌کند (بدون ContentSizeFitter).</summary>
        internal static void ApplyEnvironmentSectionStyle(GameObject envSection)
        {
            // RectTransform را دست نمی‌زنیم: این سکشن فرزند VerticalLayoutGroup پنل است و
            // اندازه/جایگاهش را همان LayoutGroup (در Editor و Runtime) تعیین می‌کند؛
            // فقط ارتفاعش را FinalizeEnvironmentSection در sizeDelta.y می‌نویسد.
            if (envSection.GetComponent<RectTransform>() == null)
                envSection.AddComponent<RectTransform>();

            Image img = envSection.GetComponent<Image>();
            if (img == null) img = Undo.AddComponent<Image>(envSection);
            img.color = SectionBg;
            img.raycastTarget = true;

            VerticalLayoutGroup vlg = envSection.GetComponent<VerticalLayoutGroup>();
            if (vlg == null) vlg = Undo.AddComponent<VerticalLayoutGroup>(envSection);
            vlg.padding = new RectOffset(6, 6, 10, 10);
            vlg.spacing = 8;
            vlg.childAlignment = TextAnchor.UpperCenter;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;
            vlg.childScaleWidth = false;
            vlg.childScaleHeight = false;

            // ارتفاع این سکشن صریح است (مثل Section_Owner) ⇒ Fitter لازم نیست
            ContentSizeFitter fitter = envSection.GetComponent<ContentSizeFitter>();
            if (fitter != null) Undo.DestroyObjectImmediate(fitter);

            LayoutElement le = envSection.GetComponent<LayoutElement>();
            if (le == null) le = Undo.AddComponent<LayoutElement>(envSection);
            le.minHeight = 0f;
            le.preferredHeight = -1f;
            le.flexibleHeight = 0f;

            Transform headerTf = envSection.transform.Find(EnvHeaderName);
            RTLTextMeshPro header;
            if (headerTf == null)
            {
                header = CreateRtlTmp(envSection.transform, EnvHeaderName, EnvSectionTitle, FontSizeTitle, TextAlignmentOptions.MidlineRight);
                headerTf = header.transform;
                headerTf.SetAsFirstSibling();
            }
            else
            {
                header = headerTf.GetComponent<RTLTextMeshPro>();
                if (header == null) header = headerTf.gameObject.AddComponent<RTLTextMeshPro>();
            }

            header.text = EnvSectionTitle;
            header.fontSize = FontSizeTitle;
            header.fontStyle = FontStyles.Bold;
            header.color = SectionTitleColor;
            header.alignment = TextAlignmentOptions.MidlineRight;
            header.enableAutoSizing = false;
            header.raycastTarget = false;

            LayoutElement hle = header.GetComponent<LayoutElement>();
            if (hle == null) hle = Undo.AddComponent<LayoutElement>(header.gameObject);
            float titleHeight = RtlTmpSingleLineHeight(FontSizeTitle);
            hle.minHeight = titleHeight;
            hle.preferredHeight = titleHeight;
            hle.flexibleHeight = 0f;
            header.rectTransform.sizeDelta = new Vector2(header.rectTransform.sizeDelta.x, titleHeight);

            if (headerTf.GetSiblingIndex() != 0)
                headerTf.SetAsFirstSibling();
        }

        /// <summary>ارتفاع واقعی سکشن ساخت محیط را محاسبه و در sizeDelta.y می‌نویسد.</summary>
        internal static float FinalizeEnvironmentSection(GameObject envSection)
        {
            ApplyEnvironmentSectionStyle(envSection);
            FinalizeSection(envSection);

            RectTransform rt = envSection.GetComponent<RectTransform>();
            LayoutElement le = envSection.GetComponent<LayoutElement>();
            if (le != null && rt != null)
            {
                le.minHeight = rt.sizeDelta.y;
                le.preferredHeight = rt.sizeDelta.y;
                le.flexibleHeight = 0f;
            }
            return rt != null ? rt.sizeDelta.y : 0f;
        }

        /// <summary>اتصال کنترلر باز/بسته‌شدن + ارتفاع باز ContentPanel + حالت پیش‌فرض بسته (فقط هدر دیده می‌شود).</summary>
        internal static MetaRangeModuleToggle ConfigureModuleToggle(
            GameObject module,
            Button headerButton,
            RTLTextMeshPro headerLabel,
            GameObject contentPanel,
            CanvasGroup canvasGroup)
        {
            MetaRangeModuleToggle toggle = module.GetComponent<MetaRangeModuleToggle>();
            bool toggleCreated = false;
            if (toggle == null)
            {
                toggle = Undo.AddComponent<MetaRangeModuleToggle>(module);
                toggleCreated = true;
            }

            SerializedObject so = new SerializedObject(toggle);
            SetRef(so, "headerButton", headerButton);
            SetRef(so, "headerLabel", headerLabel);
            SetRef(so, "contentPanel", contentPanel != null ? contentPanel.GetComponent<RectTransform>() : null);
            SetRef(so, "contentCanvasGroup", canvasGroup);
            SetBool(so, "startOpen", false);
            SetString(so, "closedLabel", DefaultClosedLabel);
            SetString(so, "openLabel", DefaultOpenLabel);
            SetBool(so, "animate", true);
            SerializedProperty duration = so.FindProperty("animationDuration");
            if (duration != null) duration.floatValue = 0.18f;
            SerializedProperty slide = so.FindProperty("slideDistance");
            if (slide != null) slide.floatValue = 10f;

            // ارتفاع باز: در ساخت جدید مقدار پیش‌فرض؛ در اجرای دوبارهٔ مهاجرت مقدار سفارشی اینسپکتور حفظ می‌شود.
            SerializedProperty height = so.FindProperty("contentHeight");
            if (height != null &&
                (toggleCreated || float.IsNaN(height.floatValue) ||
                 height.floatValue < MetaRangeModuleToggle.MinimumContentHeight))
            {
                height.floatValue = MetaRangeModuleToggle.DefaultContentHeight;
            }
            so.ApplyModifiedPropertiesWithoutUndo();
            so.Update();

            // اعمال ارتفاع نهایی (از جمله مقدار سفارشیِ حفظ‌شده در مهاجرت) روی ContentPanel
            toggle.ApplyContentHeight();

            if (headerLabel != null) headerLabel.text = DefaultClosedLabel;
            if (canvasGroup != null)
            {
                canvasGroup.alpha = 1f;
                canvasGroup.interactable = true;
                canvasGroup.blocksRaycasts = true;
            }
            if (contentPanel != null && contentPanel.activeSelf)
                contentPanel.SetActive(false);

            EditorUtility.SetDirty(toggle);
            EditorUtility.SetDirty(module);
            if (contentPanel != null) EditorUtility.SetDirty(contentPanel);
            return toggle;
        }

        // =====================================================================
        // مهاجرت صحنهٔ موجود (دو پنل قدیمی چپ/راست) به ماژول کشویی واحد
        // =====================================================================

        /// <summary>
        /// منوی ویرایشگر: صحنهٔ فعال را بدون جابه‌جایی منطق موجود به ماژول کشویی تبدیل می‌کند (قابل Undo).
        /// قبل از اجرا صحنه را ذخیره کنید؛ سپس Ctrl+S.
        /// </summary>
        [MenuItem("Tools/متارنگ/تبدیل پنل‌های ریسپان به ماژول کشویی (صحنهٔ فعال)")]
        public static void MigrateActiveSceneToModuleMenu()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                Debug.LogWarning("[متارنگ][مهاجرت] در حالت Play اجرا نمی‌شود. ابتدا Play را متوقف کنید.");
                return;
            }

            Scene scene = SceneManager.GetActiveScene();
            if (!MigrateSceneToModule(scene))
                return;

            EditorSceneManager.MarkSceneDirty(scene);
            GameObject module = FindInSceneIncludingInactive(scene, ModuleRootName);
            if (module != null)
            {
                Selection.activeGameObject = module;
                EditorGUIUtility.PingObject(module);
            }
            Debug.Log("[متارنگ][مهاجرت] صحنهٔ «" + scene.name +
                      "» به ماژول کشویی تبدیل شد. تغییرات با Ctrl+S ذخیره می‌شوند.");
        }

        /// <summary>
        /// ورودی Batchmode برای صحنهٔ WebGL_Enviroment_Voice:
        /// Unity.exe -batchmode -projectPath &lt;repo&gt; -executeMethod
        ///   MetaRange.Avatar.EditorLayer.MetaRangeRespawnSetupTool.MigrateVoiceSceneToModuleBatch -quit
        /// </summary>
        public static void MigrateVoiceSceneToModuleBatch()
        {
            bool ok = false;
            try
            {
                if (!System.IO.File.Exists(VoiceSceneAssetPath))
                {
                    Debug.LogError("[متارنگ][مهاجرت] فایل صحنه پیدا نشد: " + VoiceSceneAssetPath);
                }
                else
                {
                    Scene scene = EditorSceneManager.OpenScene(VoiceSceneAssetPath, OpenSceneMode.Single);
                    ok = MigrateSceneToModule(scene);
                    if (ok)
                    {
                        EditorSceneManager.MarkSceneDirty(scene);
                        ok = EditorSceneManager.SaveScene(scene);
                        AssetDatabase.SaveAssets();
                        Debug.Log("[متارنگ][مهاجرت] ذخیرهٔ صحنه: " + (ok ? "موفق" : "ناموفق") +
                                  " | " + VoiceSceneAssetPath);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogError("[متارنگ][مهاجرت] خطای غیرمنتظره: " + ex);
            }

            if (Application.isBatchMode)
                EditorApplication.Exit(ok ? 0 : 1);
        }

        /// <summary>
        /// بررسی خودکار صحنهٔ WebGL_Enviroment_Voice در Batchmode/CI:
        ///   Unity.exe -batchmode -nographics -projectPath &lt;repo&gt; -executeMethod
        ///   MetaRange.Avatar.EditorLayer.MetaRangeRespawnSetupTool.VerifyConfigSourceBatch -quit
        /// کد خروج 0 یعنی ConfigSource سالم لود می‌شود، روی ریشه Missing Script نیست و URLها تولیدی‌اند.
        /// </summary>
        public static void VerifyConfigSourceBatch()
        {
            bool ok = true;
            try
            {
                if (!System.IO.File.Exists(VoiceSceneAssetPath))
                {
                    Debug.LogError("[MetaRangeVerify] scene missing: " + VoiceSceneAssetPath);
                    ok = false;
                }
                else
                {
                    Scene scene = EditorSceneManager.OpenScene(VoiceSceneAssetPath, OpenSceneMode.Single);
                    GameObject root = FindInSceneIncludingInactive(scene, SystemRootName);
                    if (root == null)
                    {
                        Debug.LogError("[MetaRangeVerify] " + SystemRootName + " not found in scene");
                        ok = false;
                    }
                    else
                    {
                        int missingScripts = GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(root);
                        if (missingScripts != 0)
                        {
                            Debug.LogError("[MetaRangeVerify] missing scripts on " + SystemRootName + " = " + missingScripts);
                            ok = false;
                        }

                        MetaRangeConfigSource src = root.GetComponent<MetaRangeConfigSource>();
                        if (src == null)
                        {
                            Debug.LogError("[MetaRangeVerify] MetaRangeConfigSource component does not resolve on " + SystemRootName);
                            ok = false;
                        }
                        else
                        {
                            MonoScript script = MonoScript.FromMonoBehaviour(src);
                            string scriptPath = script != null ? AssetDatabase.GetAssetPath(script) : "";
                            if (string.IsNullOrEmpty(scriptPath) ||
                                !scriptPath.EndsWith("/MetaRangeConfigSource.cs", StringComparison.Ordinal))
                            {
                                Debug.LogError("[MetaRangeVerify] ConfigSource MonoScript path invalid: '" + scriptPath + "'");
                                ok = false;
                            }

                            var so = new SerializedObject(src);
                            SerializedProperty serverProp = so.FindProperty("serverUrl");
                            SerializedProperty playProp = so.FindProperty("playBaseUrl");
                            string sUrl = serverProp != null ? serverProp.stringValue : "";
                            string pUrl = playProp != null ? playProp.stringValue : "";
                            if (sUrl != MetaRangeConfig.ProductionServerUrl)
                            {
                                Debug.LogError("[MetaRangeVerify] serverUrl mismatch: '" + sUrl +
                                               "' expected '" + MetaRangeConfig.ProductionServerUrl + "'");
                                ok = false;
                            }
                            if (pUrl != PlayBaseUrl)
                            {
                                Debug.LogError("[MetaRangeVerify] playBaseUrl mismatch: '" + pUrl +
                                               "' expected '" + PlayBaseUrl + "'");
                                ok = false;
                            }

                            Debug.Log("[MetaRangeVerify] root=" + SystemRootName +
                                      " missingScripts=" + missingScripts +
                                      " script=" + scriptPath +
                                      " serverUrl=" + sUrl +
                                      " playBaseUrl=" + pUrl);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogError("[MetaRangeVerify] exception: " + ex);
                ok = false;
            }

            Debug.Log("[MetaRangeVerify] RESULT: " + (ok ? "PASS" : "FAIL"));
            if (Application.isBatchMode)
                EditorApplication.Exit(ok ? 0 : 1);
        }

        /// <summary>
        /// صحنه را به ماژول کشویی واحد تبدیل می‌کند (idempotent — اجرای دوباره بی‌خطر است):
        ///   • پنل راست قدیمی (MetaRangeRootPanel با OwnerPanel) → ContentPanel زیر MetaRange_Module
        ///   • پنل چپ قدیمی (MetaRange_LeftCreatePanel با EnvironmentCreator) → Section_CreateEnvironment داخل PanelContent
        ///   • دکمهٔ هدر همیشه‌نمایان + MetaRangeModuleToggle اضافه/به‌روز می‌شود و ماژول بسته ذخیره می‌شود.
        /// منطق OwnerPanel / EnvironmentCreator / بریج‌ها دست‌نخورده می‌ماند و فقط جایگاه UI عوض می‌شود.
        /// اگر صحنه از قبل با Setup جدید ساخته شده باشد، فقط چیدمان و اتصال‌ها دوباره اعمال می‌شوند.
        /// </summary>
        internal static bool MigrateSceneToModule(Scene scene)
        {
            if (!scene.IsValid() || !scene.isLoaded)
            {
                Debug.LogError("[متارنگ][مهاجرت] صحنهٔ معتبری باز نیست.");
                return false;
            }

            GameObject canvasGo = FindInSceneIncludingInactive(scene, CreateCanvasName);
            if (canvasGo == null)
            {
                Debug.LogError("[متارنگ][مهاجرت] «" + CreateCanvasName + "» در صحنهٔ «" + scene.name +
                               "» پیدا نشد. ابتدا Tools ▸ متارنگ ▸ راه‌اندازی سیستم ریسپان آواتار را اجرا کنید.");
                return false;
            }

            if (!canvasGo.activeSelf) canvasGo.SetActive(true);
            Canvas canvas = ConfigureCreateCanvas(canvasGo);
            if (canvas == null)
            {
                Debug.LogError("[متارنگ][مهاجرت] Canvas روی «" + canvasGo.name + "» آماده نشد.");
                return false;
            }
            EnsureEventSystem();

            Transform canvasTf = canvasGo.transform;
            Transform moduleTf = canvasTf.Find(ModuleRootName);
            Transform legacyRight = canvasTf.Find(LegacyPanelName);
            Transform legacyLeft = canvasTf.Find(LegacyCreatePanelName);

            // ── ریشهٔ ماژول ────────────────────────────────────────────────
            bool moduleCreated = false;
            GameObject module;
            if (moduleTf == null)
            {
                module = CreateModuleRoot(canvasTf);
                moduleTf = module.transform;
                moduleCreated = true;
            }
            else
            {
                module = moduleTf.gameObject;
            }
            ApplyModuleRootLayout(module);

            // ── دکمهٔ هدر همیشه‌نمایان ──────────────────────────────────────
            Transform headerTf = moduleTf.Find(HeaderButtonName);
            Button headerBtn;
            RTLTextMeshPro headerLabel;
            if (headerTf != null && headerTf.GetComponent<Button>() != null)
            {
                headerBtn = ApplyHeaderButtonLayout(headerTf.gameObject, out headerLabel);
            }
            else
            {
                if (headerTf != null) Undo.DestroyObjectImmediate(headerTf.gameObject);
                headerBtn = CreateHeaderButton(moduleTf, out headerLabel);
            }

            // ── ContentPanel: پنل راست قدیمی را دوباره استفاده می‌کنیم ─────────
            Transform contentTf = moduleTf.Find(ContentPanelName);
            if (contentTf == null)
            {
                if (legacyRight == null)
                {
                    Debug.LogError("[متارنگ][مهاجرت] نه «" + ContentPanelName + "» در ماژول هست و نه پنل قدیمی «" +
                                   LegacyPanelName + "» در «" + canvasGo.name +
                                   "». مهاجرت ممکن نیست؛ «راه‌اندازی سیستم ریسپان آواتار» را اجرا کنید.");
                    if (moduleCreated) Undo.DestroyObjectImmediate(module);
                    return false;
                }

                Undo.RecordObject(legacyRight.gameObject, "Rename legacy MetaRange panel");
                legacyRight.name = ContentPanelName;
                Undo.SetTransformParent(legacyRight, moduleTf, false, "Move MetaRange panel into module");
                contentTf = legacyRight;
                legacyRight = null;
            }
            else if (legacyRight != null)
            {
                // نسخهٔ قدیمیِ تکراری (اگر ماژول قبلاً ساخته شده) → حذف
                Undo.DestroyObjectImmediate(legacyRight.gameObject);
                legacyRight = null;
            }

            GameObject contentPanelGo = contentTf.gameObject;
            if (!contentPanelGo.activeSelf)
                contentPanelGo.SetActive(true);   // برای محاسبهٔ layout در ویرایشگر

            ApplyContentPanelLayout(contentPanelGo);
            Transform panelContent = contentPanelGo.transform.Find(PanelContentName);
            if (panelContent == null)
            {
                Debug.LogError("[متارنگ][مهاجرت] «" + PanelContentName + "» داخل «" + ContentPanelName + "» ساخته نشد.");
                return false;
            }

            // ── سکشن ساخت محیط: پنل چپ قدیمی → Section_CreateEnvironment ──────
            Transform envTf = panelContent.Find(SectionEnvName);
            if (envTf == null && legacyLeft != null)
            {
                envTf = legacyLeft;
                Undo.RecordObject(envTf.gameObject, "Rename legacy environment panel");
                envTf.name = SectionEnvName;
                Undo.SetTransformParent(envTf, panelContent, false, "Move environment panel into module content");
            }
            else if (legacyLeft != null && legacyLeft != envTf)
            {
                Undo.DestroyObjectImmediate(legacyLeft.gameObject);
            }

            GameObject envSection;
            if (envTf == null)
            {
                envSection = CreateEnvironmentSection(panelContent, out _, out _, out _, out _);
                Debug.LogWarning("[متارنگ][مهاجرت] سکشن ساخت محیط پیدا نشد ⇒ از نو ساخته شد.");
            }
            else
            {
                envSection = envTf.gameObject;
                EnsureEnvironmentSection(envSection);
            }

            // ── عنوان ماژول (نسخهٔ کوتاه‌تر برای عرض ۵۲۰) ─────────────────────
            Transform headerTitleTf = panelContent.Find("HeaderTitle");
            if (headerTitleTf == null)
            {
                RTLTextMeshPro created = CreateRtlTmp(panelContent, "HeaderTitle", ModuleHeaderTitle, FontSizeHeader, TextAlignmentOptions.MidlineRight);
                created.color = HeaderColor;
                created.fontStyle = FontStyles.Bold;
                headerTitleTf = created.transform;
            }
            else
            {
                RTLTextMeshPro headerTitle = headerTitleTf.GetComponent<RTLTextMeshPro>();
                if (headerTitle == null) headerTitle = headerTitleTf.gameObject.AddComponent<RTLTextMeshPro>();
                Undo.RecordObject(headerTitle, "Update module header title");
                headerTitle.text = ModuleHeaderTitle;
                headerTitle.fontSize = FontSizeHeader;
                headerTitle.fontStyle = FontStyles.Bold;
                headerTitle.color = HeaderColor;
                headerTitle.alignment = TextAlignmentOptions.MidlineRight;
                headerTitle.enableAutoSizing = false;
                SetFixedHeight(headerTitle, RtlTmpSingleLineHeight(FontSizeHeader));
            }

            // ── ترتیب: عنوان، ساخت محیط، مالک، نتیجه/QR، لیست موقعیت‌ها ─────────
            headerTitleTf.SetSiblingIndex(0);
            envSection.transform.SetSiblingIndex(1);
            Transform secOwner = panelContent.Find("Section_Owner");
            Transform secResult = panelContent.Find("Section_Result");
            Transform secList = panelContent.Find("Section_PositionList");
            int nextSibling = 2;
            if (secOwner != null) secOwner.SetSiblingIndex(nextSibling++);
            if (secResult != null) secResult.SetSiblingIndex(nextSibling++);
            if (secList != null) secList.SetSiblingIndex(nextSibling++);

            // ── اصلاح ارتفاع متن‌های Ellipsis (صحنه‌های قدیمی ارتفاع size+14 داشتند و TMP متن را حذف می‌کرد) ──
            ApplyMigratedTextHeights(panelContent);

            // ── بازمحاسبهٔ ارتفاع سکشن‌ها (عنوان/سکشن محیط تغییر کرده) ──────────
            RectTransform contentPanelRt = contentPanelGo.GetComponent<RectTransform>();
            if (contentPanelRt != null) LayoutRebuilder.ForceRebuildLayoutImmediate(contentPanelRt);

            FinalizeEnvironmentSection(envSection);
            if (secOwner != null) FinalizeSection(secOwner.gameObject);
            if (secResult != null)
            {
                bool resultWasActive = secResult.gameObject.activeSelf;
                if (!resultWasActive) secResult.gameObject.SetActive(true);
                FinalizeSection(secResult.gameObject);
                if (!resultWasActive) secResult.gameObject.SetActive(false);
            }
            if (secList != null) FinalizeSection(secList.gameObject);

            // چیدمان نهایی پس از تثبیت ارتفاع/استایل سکشن‌ها تا صحنه با اندازه‌های درست ذخیره شود
            if (contentPanelRt != null)
            {
                LayoutRebuilder.MarkLayoutForRebuild(contentPanelRt);
                LayoutRebuilder.ForceRebuildLayoutImmediate(contentPanelRt);
            }

            // ── کنترلر باز/بسته + حالت پیش‌فرض بسته (فقط هدر دیده می‌شود) ────────
            MetaRangeModuleToggle toggle = ConfigureModuleToggle(
                module,
                headerBtn,
                headerLabel,
                contentPanelGo,
                contentPanelGo.GetComponent<CanvasGroup>());

            EditorUtility.SetDirty(module);
            EditorUtility.SetDirty(contentPanelGo);
            EditorUtility.SetDirty(envSection);
            if (toggle != null) EditorUtility.SetDirty(toggle);

            Debug.Log("[متارنگ][مهاجرت] ماژول کشویی آماده شد | ریشه=" + ModuleRootName +
                      " | هدر=" + HeaderButtonName + " | محتوا=" + ContentPanelName +
                      " | سکشن محیط=" + envSection.name +
                      " | فرزندان PanelContent=" + panelContent.childCount +
                      " | وضعیت=" + (contentPanelGo.activeSelf ? "باز" : "بسته"));
            return true;
        }

        /// <summary>
        /// ارتفاع متن‌های Ellipsis ماژول را در صحنه‌های قدیمی (که با size+14 ساخته شده‌اند) اصلاح می‌کند
        /// تا TMP متن را به‌خاطر کوتاه‌بودن کادر نسبت به line-height فونت حذف نکند.
        /// </summary>
        static void ApplyMigratedTextHeights(Transform panelContent)
        {
            if (panelContent == null) return;
            float headerH = RtlTmpSingleLineHeight(FontSizeHeader);
            float titleH = RtlTmpSingleLineHeight(FontSizeTitle);
            float bodyH = RtlTmpSingleLineHeight(FontSizeBody);
            float statusH = StatusHeight;
            float linkH = LinkTextHeight;

            foreach (RTLTextMeshPro tmp in panelContent.GetComponentsInChildren<RTLTextMeshPro>(true))
            {
                if (tmp == null) continue;
                string n = tmp.name;
                if (n == "HeaderTitle" && tmp.transform.parent == panelContent) SetFixedHeight(tmp, headerH);
                else if (n == "Title") SetFixedHeight(tmp, titleH);
                else if (n == "CreateEnvHeader") SetFixedHeight(tmp, titleH);
                else if (n == "LinkText") SetFixedHeight(tmp, linkH);
                else if (n == "LinkStatusText") SetFixedHeight(tmp, statusH);
                else if (n == "RegisterStatusText") SetFixedHeight(tmp, statusH);
                else if (n == "CreateEnvResult") SetFixedHeight(tmp, statusH);
                else if (n == "EmptyListText") SetFixedHeight(tmp, bodyH);
            }
        }

        /// <summary>EnvironmentCreator و مراجع ورودی/دکمه/نتیجه را روی سکشن محیط تضمین می‌کند (فقط فیلدهای خالی).</summary>
        static void EnsureEnvironmentSection(GameObject envSection)
        {
            EnvironmentCreator ec = envSection.GetComponent<EnvironmentCreator>();
            if (ec == null) ec = Undo.AddComponent<EnvironmentCreator>(envSection);

            TMP_InputField input = FindChildComponent<TMP_InputField>(envSection.transform, "EnvNameInput");
            Button btn = FindChildComponent<Button>(envSection.transform, "CreateEnvButton");
            RTLTextMeshPro result = FindChildComponent<RTLTextMeshPro>(envSection.transform, "CreateEnvResult");

            var so = new SerializedObject(ec);
            so.Update();
            if (input != null && so.FindProperty("nameInput") != null && so.FindProperty("nameInput").objectReferenceValue == null)
                SetRef(so, "nameInput", input);
            if (btn != null && so.FindProperty("createButton") != null && so.FindProperty("createButton").objectReferenceValue == null)
                SetRef(so, "createButton", btn);
            if (result != null && so.FindProperty("resultText") != null && so.FindProperty("resultText").objectReferenceValue == null)
                SetRef(so, "resultText", result);
            so.ApplyModifiedPropertiesWithoutUndo();
            LogNulls(so, "EnvironmentCreator (" + envSection.name + ")");
        }

        static GameObject FindInSceneIncludingInactive(Scene scene, string name)
        {
            if (!scene.IsValid() || string.IsNullOrEmpty(name)) return null;
            GameObject[] roots = scene.GetRootGameObjects();
            for (int i = 0; i < roots.Length; i++)
            {
                if (roots[i] == null) continue;
                Transform found = FindDeep(roots[i].transform, name);
                if (found != null) return found.gameObject;
            }
            return null;
        }

        static Transform FindDeep(Transform root, string targetName)
        {
            if (root == null || string.IsNullOrEmpty(targetName)) return null;
            if (root.name == targetName) return root;
            for (int i = 0; i < root.childCount; i++)
            {
                Transform found = FindDeep(root.GetChild(i), targetName);
                if (found != null) return found;
            }
            return null;
        }

        static T FindChildComponent<T>(Transform root, string childName) where T : Component
        {
            if (root == null || string.IsNullOrEmpty(childName)) return null;
            Transform child = root.Find(childName);
            if (child == null) child = FindDeep(root, childName);
            return child != null ? child.GetComponent<T>() : null;
        }

        /// <summary>نوار اسکرول عمودی باریک در لبهٔ چپ پنل (برای کشف‌پذیری در موبایل)</summary>
        static void CreatePanelScrollbar(Transform panel, ScrollRect scroll)
        {
            GameObject barGo = CreateUi(ScrollbarName, panel);
            Image barBg = barGo.AddComponent<Image>();
            barBg.color = new Color(1f, 1f, 1f, 0.08f);
            barBg.raycastTarget = true;

            RectTransform barRt = barGo.GetComponent<RectTransform>();
            barRt.anchorMin = new Vector2(0f, 0f);
            barRt.anchorMax = new Vector2(0f, 1f);
            barRt.pivot = new Vector2(0f, 0.5f);
            barRt.sizeDelta = new Vector2(12f, -8f);
            barRt.anchoredPosition = new Vector2(2f, 0f);

            GameObject slideGo = CreateUi("SlidingArea", barGo.transform);
            RectTransform slideRt = slideGo.GetComponent<RectTransform>();
            slideRt.anchorMin = Vector2.zero;
            slideRt.anchorMax = Vector2.one;
            slideRt.offsetMin = new Vector2(2f, 2f);
            slideRt.offsetMax = new Vector2(-2f, -2f);

            GameObject handleGo = CreateUi("Handle", slideGo.transform);
            Image handleImg = handleGo.AddComponent<Image>();
            handleImg.color = new Color(1f, 1f, 1f, 0.35f);
            RectTransform handleRt = handleGo.GetComponent<RectTransform>();
            handleRt.anchorMin = new Vector2(0f, 1f);
            handleRt.anchorMax = new Vector2(1f, 1f);
            handleRt.pivot = new Vector2(0.5f, 1f);
            handleRt.sizeDelta = new Vector2(0f, 60f);
            handleRt.anchoredPosition = Vector2.zero;

            Scrollbar bar = barGo.AddComponent<Scrollbar>();
            bar.handleRect = handleRt;
            bar.targetGraphic = handleImg;
            bar.direction = Scrollbar.Direction.BottomToTop;
            bar.size = 0.25f;

            scroll.verticalScrollbar = bar;
            scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
        }

        static GameObject CreateSection(Transform parent, string name, string title, float minHeight)
        {
            GameObject sec = CreateUi(name, parent);

            LayoutElement le = sec.AddComponent<LayoutElement>();
            le.minHeight = minHeight;
            le.flexibleHeight = 0f;

            VerticalLayoutGroup vlg = sec.AddComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(6, 6, 10, 10);
            vlg.spacing = 8;
            vlg.childAlignment = TextAnchor.UpperCenter;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;    // ارتفاع فرزندان از LayoutElement/TMP محاسبه شود
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            Image bg = sec.AddComponent<Image>();
            bg.color = SectionBg;

            if (!string.IsNullOrEmpty(title))
            {
                RTLTextMeshPro t = CreateRtlTmp(sec.transform, "Title", title, FontSizeTitle, TextAlignmentOptions.MidlineRight);
                t.color = SectionTitleColor;
                t.fontStyle = FontStyles.Bold;
            }

            return sec;
        }

        static GameObject CreateUi(string name, Transform parent)
        {
            GameObject go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            Undo.RegisterCreatedObjectUndo(go, "Create " + name);
            return go;
        }

        // ───────────── ارتفاع امن متن‌های TMP (بر اساس line-height فونت) ─────────────
        // TextMeshProUGUI وقتی overflowMode=Ellipsis است و ارتفاع کادر از line-height فونت
        // کمتر باشد، متن را کاملاً حذف می‌کند (bounds check در TextMeshProUGUI.cs).
        // فونت Digi Lalezar نسبت line-height ≈ 1.64×fontSize دارد؛ پس ارتفاع‌ها باید از روی
        // line-height فونت محاسبه شوند، نه با فرمول تقریبی size+14.
        const float RtlTmpMinLineHeightRatio = 1.65f;
        const float RtlTmpHeightSafety = 4f;

        static float RtlTmpLineHeight(int fontSize, TMP_FontAsset font = null)
        {
            if (font == null) font = GetFont();
            float ratio = RtlTmpMinLineHeightRatio;
            if (font != null)
            {
                var fi = font.faceInfo;
                if (fi.pointSize > 0f && fi.lineHeight > 0f)
                    ratio = Mathf.Max(ratio, fi.lineHeight / fi.pointSize);
            }
            return Mathf.Ceil(fontSize * ratio);
        }

        static float RtlTmpSingleLineHeight(int fontSize, TMP_FontAsset font = null)
        {
            return RtlTmpLineHeight(fontSize, font) + RtlTmpHeightSafety;
        }

        static float RtlTmpMultiLineHeight(int fontSize, int lines, TMP_FontAsset font = null)
        {
            return RtlTmpLineHeight(fontSize, font) * Mathf.Max(1, lines) + RtlTmpHeightSafety;
        }

        static RTLTextMeshPro CreateRtlTmp(Transform parent, string name, string text, int size, TextAlignmentOptions align)
        {
            GameObject go = CreateUi(name, parent);
            RTLTextMeshPro tmp = go.AddComponent<RTLTextMeshPro>();

            tmp.text = text;                 // متن فارسی
            tmp.fontSize = size;
            tmp.alignment = align;
            tmp.color = BodyTextColor;       // کنتراست بالا روی زمینهٔ تیره
            tmp.enableAutoSizing = false;    // سایز ثابت و قابل پیش‌بینی

            // تنظیمات مهم فارسی
            tmp.Farsi = true;                 // شکل‌دهی حروف فارسی/عربی
            tmp.PreserveNumbers = true;       // اعداد لاتین نشکند
            tmp.ForceFix = true;              // اصلاح شکل حروف
            tmp.FixTags = true;               // اصلاح تگ‌های رنگی
            tmp.textWrappingMode = TextWrappingModes.Normal;
            tmp.overflowMode = TextOverflowModes.Ellipsis;

            TMP_FontAsset font = GetFont();
            if (font != null) tmp.font = font;

            // ارتفاع یک‌خطی امن بر اساس line-height همان فونت (وگرنه Ellipsis کل متن را پنهان می‌کند)
            float singleLineHeight = RtlTmpSingleLineHeight(size, font);
            LayoutElement le = go.AddComponent<LayoutElement>();
            le.minHeight = singleLineHeight;
            le.preferredHeight = singleLineHeight;

            // برای فرزندان مستقیم پنل (childControlHeight=false) ارتفاع باید صریح باشد
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.sizeDelta = new Vector2(rt.sizeDelta.x, singleLineHeight);

            return tmp;
        }

        // نام قدیمی نگه داشته شد تا همه call-siteها بدون تغییر کار کنند
        static TextMeshProUGUI CreateTmp(Transform parent, string name, string text, int size, TextAlignmentOptions align)
        {
            return CreateRtlTmp(parent, name, text, size, align);
        }

        static TMP_FontAsset GetFont()
        {
            string[] candidates = {
                "Vazir SDF", "Vazirmatn SDF", "Vazir", "Vazirmatn",
                "IRANSansX SDF", "IRANSans SDF", "IRANSans", "IRANYekan SDF",
                "Yekan SDF", "Estedad SDF", "Sahel SDF", "Shabnam SDF",
                "Noto Naskh Arabic", "Noto Sans Arabic"
            };
            for (int i = 0; i < candidates.Length; i++)
            {
                TMP_FontAsset f = Resources.Load<TMP_FontAsset>("Fonts/" + candidates[i]);
                if (f != null) return f;
            }

            // جست‌وجوی خودکار بین همه Font Assetهای پروژه
            string[] guids = AssetDatabase.FindAssets("t:TMP_FontAsset");
            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                if (path.IndexOf("Packages/", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                TMP_FontAsset f = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(path);
                if (f != null) return f;
            }

            try
            {
                TMP_FontAsset def = TMP_Settings.defaultFontAsset;
                if (def != null && !warnedAboutFont)
                {
                    warnedAboutFont = true;
                    Debug.LogWarning("[MetaRange] هیچ Font Asset فارسی در پروژه پیدا نشد؛ از فونت پیش‌فرض TMP (" +
                                     def.name + ") استفاده شد. برای نمایش درست حروف فارسی، با Font Asset Creator یک فونت Vazir/IRANSans بسازید.");
                }
                return def;
            }
            catch { }
            return null;
        }

        static bool warnedAboutFont;

        /// <summary>
        /// ارتفاع ثابت برای متن‌های چندخطی (تا با LayoutGroup بریده نشوند).
        /// هم LayoutElement و هم خود RectTransform به‌روزرسانی می‌شوند.
        /// </summary>
        static void SetFixedHeight(Component graphic, float height)
        {
            if (graphic == null) return;

            var le = graphic.GetComponent<LayoutElement>();
            if (le == null) le = graphic.gameObject.AddComponent<LayoutElement>();
            le.minHeight = height;
            le.preferredHeight = height;
            le.flexibleHeight = 0f;

            var rt = graphic.GetComponent<RectTransform>();
            if (rt != null)
                rt.sizeDelta = new Vector2(rt.sizeDelta.x, height);
        }

        /// <summary>
        /// ردیف «لیبل + فیلد» برای حالت ویرایش کارت.
        /// لیبل سمت راست (RTL) با عرض ثابت و فیلد انعطاف‌پذیر در باقی‌ماندهٔ عرض.
        /// </summary>
        static TMP_InputField CreateLabeledField(Transform parent, string rowName, string labelText,
                                                  string fieldName, string placeholder)
        {
            GameObject row = CreateUi(rowName, parent);

            HorizontalLayoutGroup h = row.AddComponent<HorizontalLayoutGroup>();
            h.spacing = 8;
            h.childAlignment = TextAnchor.MiddleRight;
            h.childControlWidth = true;
            h.childControlHeight = true;
            h.childForceExpandWidth = false;
            h.childForceExpandHeight = true;

            // لیبل
            RTLTextMeshPro label = CreateRtlTmp(row.transform, rowName + "Label", labelText, FontSizeFieldLabel, TextAlignmentOptions.MidlineRight);
            label.fontStyle = FontStyles.Bold;
            label.color = SectionTitleColor;
            LayoutElement labelLe = label.GetComponent<LayoutElement>();
            labelLe.minWidth = 52f;
            labelLe.preferredWidth = 52f;
            labelLe.flexibleWidth = 0f;
            labelLe.minHeight = FieldRowHeight;
            labelLe.preferredHeight = FieldRowHeight;

            // فیلد ورودی
            TMP_InputField field = CreateTmpInput(row.transform, fieldName, placeholder);
            LayoutElement fieldLe = field.GetComponent<LayoutElement>();
            fieldLe.minHeight = FieldRowHeight;
            fieldLe.preferredHeight = FieldRowHeight;
            fieldLe.flexibleWidth = 1f;   // فضای باقی‌ماندهٔ ردیف

            return field;
        }

        static TMP_InputField CreateTmpInput(Transform parent, string name, string placeholder)
        {
            GameObject go = CreateUi(name, parent);
            Image img = go.AddComponent<Image>();
            img.color = new Color(1f, 1f, 1f, 0.95f);

            LayoutElement le = go.AddComponent<LayoutElement>();
            le.minHeight = FieldRowHeight;
            le.preferredHeight = FieldRowHeight;

            GameObject textGo = CreateUi("Text", go.transform);
            RTLTextMeshPro text = textGo.AddComponent<RTLTextMeshPro>();
            text.fontSize = FontSizeInput;
            text.color = Color.black;
            text.alignment = TextAlignmentOptions.MidlineRight;
            text.Farsi = true;
            text.PreserveNumbers = true;
            text.ForceFix = true;
            text.FixTags = true;
            text.enableAutoSizing = false;
            SetStretch(textGo.GetComponent<RectTransform>(), 8f);

            GameObject phGo = CreateUi("Placeholder", go.transform);
            RTLTextMeshPro ph = phGo.AddComponent<RTLTextMeshPro>();
            ph.text = placeholder;
            ph.fontSize = FontSizeInput;
            ph.fontStyle = FontStyles.Italic;
            ph.color = new Color(0.35f, 0.35f, 0.35f, 0.85f);
            ph.alignment = TextAlignmentOptions.MidlineRight;
            ph.Farsi = true;
            ph.PreserveNumbers = true;
            ph.ForceFix = true;
            ph.FixTags = true;
            ph.enableAutoSizing = false;
            SetStretch(phGo.GetComponent<RectTransform>(), 8f);

            TMP_FontAsset font = GetFont();
            if (font != null) { text.font = font; ph.font = font; }

            TMP_InputField input = go.AddComponent<TMP_InputField>();
            input.textComponent = text;   // RTLTextMeshPro از TextMeshProUGUI ارث می‌برد
            input.placeholder = ph;
            input.lineType = TMP_InputField.LineType.SingleLine;
            return input;
        }

        static Button CreateButton(Transform parent, string name, string label, Color color)
        {
            GameObject go = CreateUi(name, parent);
            Image img = go.AddComponent<Image>();
            img.color = color;
            img.raycastTarget = true;   // دکمه باید کلیک‌پذیر باشد

            LayoutElement le = go.AddComponent<LayoutElement>();
            le.minHeight = ButtonHeight;
            le.preferredHeight = ButtonHeight;

            Button btn = go.AddComponent<Button>();
            btn.targetGraphic = img;
            ColorBlock cb = btn.colors;
            cb.highlightedColor = color * 1.15f;
            cb.pressedColor = color * 0.82f;
            btn.colors = cb;

            TextMeshProUGUI tmp = CreateTmp(go.transform, "Label", label, FontSizeButton, TextAlignmentOptions.Center);
            tmp.color = Color.white;
            SetStretch(tmp.rectTransform, 4f);   // برچسب کل دکمه را بپوشاند
            return btn;
        }

        static Toggle CreateToggle(Transform parent, string name, string label)
        {
            GameObject go = CreateUi(name, parent);
            LayoutElement le = go.AddComponent<LayoutElement>();
            le.minHeight = ToggleHeight;
            le.preferredHeight = ToggleHeight;

            Toggle toggle = go.AddComponent<Toggle>();

            GameObject bg = CreateUi("Background", go.transform);
            Image bgImg = bg.AddComponent<Image>();
            bgImg.color = new Color(0.35f, 0.35f, 0.42f, 1f);
            RectTransform bgRt = bg.GetComponent<RectTransform>();
            bgRt.anchorMin = new Vector2(1f, 0.5f);
            bgRt.anchorMax = new Vector2(1f, 0.5f);
            bgRt.pivot = new Vector2(1f, 0.5f);
            bgRt.sizeDelta = new Vector2(30f, 30f);
            bgRt.anchoredPosition = Vector2.zero;

            GameObject check = CreateUi("Checkmark", bg.transform);
            Image checkImg = check.AddComponent<Image>();
            checkImg.color = new Color(0.25f, 0.85f, 0.40f, 1f);
            SetStretch(check.GetComponent<RectTransform>(), 3f);

            toggle.targetGraphic = bgImg;
            toggle.graphic = checkImg;

            TextMeshProUGUI labelText = CreateTmp(go.transform, "Label", label, FontSizeButton, TextAlignmentOptions.MidlineRight);
            RectTransform labelRt = labelText.rectTransform;
            labelRt.anchorMin = Vector2.zero;
            labelRt.anchorMax = Vector2.one;
            labelRt.offsetMin = new Vector2(4f, 0f);
            labelRt.offsetMax = new Vector2(-34f, 0f);   // جا برای چک‌باکس سمت راست
            labelRt.localScale = Vector3.one;
            return toggle;
        }

        static RectTransform CreateScrollContent(Transform parent, string scrollName)
        {
            GameObject scrollGo = CreateUi(scrollName, parent);
            LayoutElement scrollLe = scrollGo.AddComponent<LayoutElement>();
            scrollLe.minHeight = ScrollMinHeight;
            scrollLe.preferredHeight = ScrollPreferredHeight;

            Image scrollBg = scrollGo.AddComponent<Image>();
            scrollBg.color = new Color(0f, 0f, 0f, 0.30f);

            ScrollRect scroll = scrollGo.AddComponent<ScrollRect>();
            scroll.horizontal = false;
            scroll.vertical = true;
            scroll.movementType = ScrollRect.MovementType.Clamped;

            GameObject viewport = CreateUi("Viewport", scrollGo.transform);
            Image vpImg = viewport.AddComponent<Image>();
            vpImg.color = new Color(0f, 0f, 0f, 0f);      // کاملاً شفاف؛ فقط برای raycast نیست
            vpImg.raycastTarget = true;
            RectMask2D rectMask = viewport.AddComponent<RectMask2D>();   // ← نه Mask
            SetStretch(viewport.GetComponent<RectTransform>(), 2f);

            GameObject contentGo = CreateUi("Content", viewport.transform);
            RectTransform content = contentGo.GetComponent<RectTransform>();
            content.anchorMin = new Vector2(0f, 1f);
            content.anchorMax = new Vector2(1f, 1f);
            content.pivot = new Vector2(0.5f, 1f);
            content.anchoredPosition = Vector2.zero;
            content.sizeDelta = new Vector2(0f, 0f);

            VerticalLayoutGroup vlg = contentGo.AddComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(4, 4, 4, 4);
            vlg.spacing = 6;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;    // کارت‌ها ارتفاع محتوای خودشان را بگیرند
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            ContentSizeFitter fitter = contentGo.AddComponent<ContentSizeFitter>();
            fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            scroll.viewport = viewport.GetComponent<RectTransform>();
            scroll.content = content;
            return content;
        }

        static void SetStretch(RectTransform rt, float pad)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = new Vector2(pad, pad);
            rt.offsetMax = new Vector2(-pad, -pad);
            rt.localScale = Vector3.one;
        }

        /// <summary>
        /// ارتفاع واقعی سکشن را محاسبه و در sizeDelta.y می‌نویسد.
        /// پنل VLG با childControlHeight=false کار می‌کند (طبق spec)؛ پس ارتفاع
        /// هر سکشن باید صریح باشد تا سکشن بعدی روی قبلی نیفتد.
        /// </summary>
        static void FinalizeSection(GameObject section)
        {
            RectTransform rt = section.GetComponent<RectTransform>();
            bool wasActive = section.activeSelf;
            if (!wasActive) section.SetActive(true);   // تا layout قابل محاسبه باشد

            LayoutRebuilder.ForceRebuildLayoutImmediate(rt);

            VerticalLayoutGroup vlg = section.GetComponent<VerticalLayoutGroup>();
            float sum = 0f;
            int activeCount = 0;
            foreach (Transform child in rt)
            {
                if (!child.gameObject.activeSelf) continue;
                RectTransform crt = child as RectTransform;
                if (crt == null) continue;
                sum += crt.rect.height;
                activeCount++;
            }

            float h = sum;
            if (vlg != null)
            {
                if (activeCount > 1) h += vlg.spacing * (activeCount - 1);
                if (vlg.padding != null) h += vlg.padding.top + vlg.padding.bottom;
            }

            LayoutElement le = section.GetComponent<LayoutElement>();
            if (le != null) h = Mathf.Max(h, le.minHeight);

            rt.sizeDelta = new Vector2(rt.sizeDelta.x, Mathf.Ceil(h));

            if (!wasActive) section.SetActive(false);
        }

        /// <summary>QR مربعی ۱۲۰px — داخل QrRow (بدون LayoutGroup) تا کشیده نشود.</summary>
        static RawImage CreateQrImage(Transform parent, string name, float size)
        {
            GameObject go = CreateUi(name, parent);
            RawImage raw = go.AddComponent<RawImage>();
            raw.color = Color.white;
            raw.raycastTarget = false;

            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(size, size);
            rt.anchoredPosition = Vector2.zero;
            rt.localScale = Vector3.one;
            return raw;
        }

        // =====================================================================
        // Avatar
        // =====================================================================

        /// <summary>
        /// اولویت آواتار (هم‌راستا با Runtime):
        /// ① local player شبکه (TryGetLocalPlayer + IsLocalPlayer/IsLocalOwner + G7)
        /// ② نام دقیق SkinAvatar_Net_Player ③ تگ Player ④ سایر نام‌های رایج
        /// ⑤ انتخاب کاربر در Hierarchy — فقط اگر شبیه آواتار باشد.
        /// Light/Camera/AudioListener/Canvas/EventSystem هرگز bind نمی‌شوند.
        /// هیچ آبجکتی خودکار ساخته نمی‌شود؛ اگر پیدا نشد به کاربر اطلاع می‌دهیم.
        /// </summary>
        static Transform ResolveAvatar()
        {
            // ① local player شبکه (فقط با Reflection؛ در Edit Mode معمولاً وجود ندارد)
            if (MetaverseNetworkHooks.TryGetLocalPlayerDeep(out Transform netPlayer, out string netSrc) &&
                netPlayer != null && netPlayer.gameObject.scene.IsValid() &&
                !MetaverseNetworkHooks.IsInvalidAvatar(netPlayer))
            {
                TrySetPlayerTag(netPlayer.gameObject);
                Debug.Log("[متارنگ] Avatar resolved = network local player / " + netPlayer.name +
                          " | source=" + netSrc + " | context=SetupTool");
                return netPlayer;
            }

            // ② نام دقیق SkinAvatar_Net_Player ← ③ تگ Player ← ④ سایر نام‌های رایج
            // (FallbackAvatarNames: SkinAvatar_Net_Player, Local_Player_Cylinder, Player, MetaRangeAvatar, ...)
            if (MetaverseNetworkHooks.TryFindFallbackAvatar(out Transform fallback, out string resolvedBy, out string detail) &&
                fallback != null)
            {
                TrySetPlayerTag(fallback.gameObject);
                Debug.Log("[متارنگ] Avatar resolved = " + resolvedBy + " / " + fallback.name +
                          " | " + detail + " | context=SetupTool");
                return fallback;
            }

            // ⑤ انتخاب فعلی کاربر در ادیتور — فقط اگر واقعاً شبیه آواتار باشد (نه Controller/Canvas/...)
            GameObject selected = Selection.activeGameObject;
            if (selected != null && selected.scene.IsValid())
            {
                if (MetaverseNetworkHooks.IsInvalidAvatar(selected.transform))
                {
                    Debug.LogWarning("[متارنگ] انتخاب شما (" + selected.name +
                        ") آواتار نیست (Light/Camera/UI) ⇒ به‌عنوان آواتار bind نشد.");
                }
                else if (LooksLikeAvatar(selected))
                {
                    TrySetPlayerTag(selected);
                    Debug.Log("[متارنگ] Avatar resolved = editor selection / " + selected.name +
                              " | context=SetupTool");
                    return selected.transform;
                }
                else
                {
                    Debug.LogWarning("[متارنگ] انتخاب شما (" + selected.name +
                        ") شبیه آواتار نیست (نه CharacterController/Identity و نه نام Player/Avatar) ⇒ bind نشد.");
                }
            }

            // ⑥ هیچ آواتاری در صحنه نبود ⇒ Tool کامل ادامه می‌یابد.
            // آواتار در Runtime از local player شبکه گرفته می‌شود (TryGetLocalPlayer + G7ThreeDModeController)،
            // پس نبودِ نمونهٔ SkinAvatar_Net_Player در ادیتور مانع هیچ‌چیز نیست.
            string g7PrefabName = MetaverseNetworkHooks.TryGetG7LocalPlayerPrefabName();
            Debug.LogWarning(
                "[متارنگ] آواتاری در صحنه پیدا نشد ⇒ Setup کامل اجرا شد بدون آبجکت آواتار.\n" +
                "  · پنل‌ها، MetaRange_SpawnSystem و هر دو بریج ساخته و bind شدند.\n" +
                "  · OwnerPanel و اعمال پوز در Runtime خودکار روی local player شبکه " +
                "(MetaverseNetworkClient.TryGetLocalPlayer / IsLocalPlayer / IsLocalOwner" +
                (string.IsNullOrEmpty(g7PrefabName)
                    ? " / G7ThreeDModeController.LocalPlayer"
                    : " / G7ThreeDModeController.localPlayerPrefab=" + g7PrefabName) +
                ") قفل می‌شوند.\n" +
                "  · اگر Network_A در دسترس نباشد یا بعد از ۵ ثانیه local player ساخته نشود، " +
                "fallback آفلاین به‌ترتیب: نام دقیق SkinAvatar_Net_Player ← تگ Player ← سایر نام‌های رایج.\n" +
                "  · برای پیش‌نمایش فوری در ادیتور می‌توانید یک آواتار انتخاب کنید و دوباره Tool را بزنید.");
            return null;
        }

        /// <summary>آیا این آبجکت ادیتور شبیه آواتار است (برای fallback انتخاب کاربر)؟</summary>
        static bool LooksLikeAvatar(GameObject go)
        {
            if (go == null || !go.scene.IsValid()) return false;
            if (MetaverseNetworkHooks.IsInvalidAvatar(go.transform)) return false;
            try
            {
                if (go.GetComponent<CharacterController>() != null) return true;
            }
            catch { }

            string n = go.name.ToLowerInvariant();
            if (n.Contains("avatar") || n.Contains("player")) return true;

            try
            {
                System.Type identityType = FindTypeByName("MetaverseNetworkIdentity");
                if (identityType != null && go.GetComponent(identityType) != null) return true;
            }
            catch { }
            return false;
        }

        static void TrySetPlayerTag(GameObject go)
        {
            try
            {
                go.tag = "Player";
                return;
            }
            catch { }

            UnityEngine.Object[] assets = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/TagManager.asset");
            if (assets == null || assets.Length == 0) return;

            SerializedObject tagSo = new SerializedObject(assets[0]);
            SerializedProperty tags = tagSo.FindProperty("tags");
            bool exists = false;
            for (int i = 0; i < tags.arraySize; i++)
            {
                if (tags.GetArrayElementAtIndex(i).stringValue == "Player")
                {
                    exists = true;
                    break;
                }
            }
            if (!exists)
            {
                tags.InsertArrayElementAtIndex(tags.arraySize);
                tags.GetArrayElementAtIndex(tags.arraySize - 1).stringValue = "Player";
                tagSo.ApplyModifiedProperties();
            }

            try { go.tag = "Player"; }
            catch { /* ignore */ }
        }

        // =====================================================================
        // PositionCard Prefab
        // =====================================================================

        static GameObject EnsureCardPrefab()
        {
            // ⚠ کارت همیشه از نو ساخته می‌شود.
            // دلیل: اگر پریفبِ روی دیسک کهنه باشد (ارتفاع/فونت/رنگ قدیمی)،
            // شرط CardPrefabIsBound آن را «سالم» می‌داند و اصلاح‌ها اعمال نمی‌شود
            // ⇒ کارت در Play Mode فقط تاریخ و دکمهٔ ویرایش نشان می‌داد.
            // ساخت قطعی یعنی یک‌بار اجرای Tools = کارت درست.
            EnsureFolders();

            GameObject card = new GameObject("PositionCard", typeof(RectTransform));
            Image img = card.AddComponent<Image>();
            img.color = new Color(0.18f, 0.20f, 0.25f, 0.95f);

            RectTransform rt = card.GetComponent<RectTransform>();
            rt.sizeDelta = new Vector2(CardWidth, CardHeight);

            VerticalLayoutGroup vlg = card.AddComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(8, 8, 8, 8);
            vlg.spacing = 4;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;    // کارت با محتوا رشد کند (حالت ویرایش)
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            RTLTextMeshPro idLabel = CreateRtlTmp(card.transform, "IdLabel", "pos_xxxxxx", FontSizeCard + 2, TextAlignmentOptions.MidlineRight);
            idLabel.color = Color.white;              // کنتراست بالا روی زمینهٔ کارت
            idLabel.fontStyle = FontStyles.Bold;
            SetFixedHeight(idLabel, RtlTmpSingleLineHeight(FontSizeCard + 2));

            RTLTextMeshPro posLabel = CreateRtlTmp(card.transform, "PosLabel", "موقعیت:  X: 0.00   Y: 0.00   Z: 0.00\nچرخش:  Rx: 0.0   Ry: 0.0   Rz: 0.0", FontSizeCard, TextAlignmentOptions.TopRight);
            posLabel.color = Color.white;
            SetFixedHeight(posLabel, 88f);            // دو خط: مختصات + چرخش

            RTLTextMeshPro dateLabel = CreateRtlTmp(card.transform, "DateLabel", "", FontSizeCardSmall, TextAlignmentOptions.MidlineRight);
            dateLabel.color = new Color(0.72f, 0.75f, 0.82f, 1f);
            SetFixedHeight(dateLabel, RtlTmpSingleLineHeight(FontSizeCardSmall));

            Button editBtn = CreateButton(card.transform, "EditButton", "ویرایش", new Color(0.25f, 0.45f, 0.75f));
            Button confirm = CreateButton(card.transform, "ConfirmButton", "تأیید", new Color(0.20f, 0.65f, 0.35f));
            confirm.gameObject.SetActive(false);
            Button cancel = CreateButton(card.transform, "CancelButton", "انصراف", new Color(0.50f, 0.30f, 0.30f));
            cancel.gameObject.SetActive(false);

            GameObject editRow = CreateUi("EditRow", card.transform);
            editRow.SetActive(false);
            VerticalLayoutGroup ev = editRow.AddComponent<VerticalLayoutGroup>();
            ev.padding = new RectOffset(0, 0, 0, 0);
            ev.spacing = 6;
            ev.childAlignment = TextAnchor.UpperCenter;
            ev.childControlWidth = true;
            ev.childControlHeight = true;
            ev.childForceExpandWidth = true;
            ev.childForceExpandHeight = false;

            // هر فیلد با لیبل خودش: «نام»، «X»، «Y»، «Z» و چرخش «Rx»، «Ry»، «Rz»
            TMP_InputField nameField = CreateLabeledField(editRow.transform, "NameRow", "نام", "NameField", "نام موقعیت");
            TMP_InputField xField = CreateLabeledField(editRow.transform, "XRow", "X", "XField", "0");
            TMP_InputField yField = CreateLabeledField(editRow.transform, "YRow", "Y", "YField", "0");
            TMP_InputField zField = CreateLabeledField(editRow.transform, "ZRow", "Z", "ZField", "0");
            TMP_InputField rxField = CreateLabeledField(editRow.transform, "RxRow", "Rx", "RxField", "0");
            TMP_InputField ryField = CreateLabeledField(editRow.transform, "RyRow", "Ry", "RyField", "0");
            TMP_InputField rzField = CreateLabeledField(editRow.transform, "RzRow", "Rz", "RzField", "0");

            System.Type cardType = FindCardType();
            if (cardType == null)
            {
                UnityEngine.Object.DestroyImmediate(card);
                Debug.LogError("[MetaRange] PositionCardUI پیدا نشد — اول پروژه را کامپایل کنید.");
                return AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
            }

            Component comp = card.AddComponent(cardType);
            var so = new SerializedObject(comp);
            SetRef(so, "idLabel", idLabel);
            SetRef(so, "posLabel", posLabel);
            SetRef(so, "dateLabel", dateLabel);
            SetRef(so, "editButton", editBtn);
            SetRef(so, "editRow", editRow);
            SetRef(so, "nameField", nameField);
            SetRef(so, "xField", xField);
            SetRef(so, "yField", yField);
            SetRef(so, "zField", zField);
            SetRef(so, "rxField", rxField);
            SetRef(so, "ryField", ryField);
            SetRef(so, "rzField", rzField);
            SetRef(so, "confirmButton", confirm);
            SetRef(so, "cancelButton", cancel);
            SetBool(so, "moveAvatarOnConfirm", true);   // بعد از ویرایش، آواتار جابه‌جا شود
            so.ApplyModifiedPropertiesWithoutUndo();
            LogNulls(so, "PositionCardUI");

            // روی همان مسیر overwrite می‌شود ⇒ GUID پریفب ثابت می‌ماند و
            // رفرنس کارت در صحنه (cardPrefab) نمی‌شکند.
            // (حذف asset با DeleteAsset باعث GUID جدید و از‌کارافتادن رفرنس صحنه می‌شد)
            GameObject prefab = PrefabUtility.SaveAsPrefabAsset(card, PrefabPath);
            UnityEngine.Object.DestroyImmediate(card);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            // گزارش شفاف: اگر بعد از ساخت چیزی bind نشده باشد، لوگ می‌شود
            GameObject built = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
            if (built != null && !CardPrefabIsBound(built))
                Debug.LogWarning("[متارنج] پریفب کارت ساخته شد ولی برخی رفرنس‌ها کامل bind نشدند — " +
                                 "کارت ممکن است ناقص دیده شود. یک‌بار صحنه را باز و دوباره Tool را اجرا کنید.");

            return prefab;
        }

        static System.Type FindCardType()
        {
            foreach (System.Reflection.Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                System.Type t = asm.GetType("MetaRange.Avatar.PositionCardUI");
                if (t != null) return t;
            }
            return null;
        }

        /// <summary>نوع بریج ادغام با Network_A (اختیاری)</summary>
        static System.Type FindBridgeType()
        {
            foreach (System.Reflection.Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                System.Type t = asm.GetType("MetaRange.Avatar.MetaRangeNetworkSpawnBridge");
                if (t != null) return t;
            }
            return null;
        }

        /// <summary>نوع بریج دکمهٔ محیط لابی (اختیاری)</summary>
        static System.Type FindLobbyBridgeType()
        {
            foreach (System.Reflection.Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                System.Type t = asm.GetType("MetaRange.Avatar.MetaRangeLobbyEnvironmentBridge");
                if (t != null) return t;
            }
            return null;
        }

        // =====================================================================
        // نگهبان قرارداد Network_A — اگر تیم شبکه امضایی را عوض کرد، لوگراهگی نشود
        // =====================================================================

        [MenuItem("Tools/متارنگ/بررسی قرارداد Network_A (gRPC)")]
        public static void VerifyNetworkContract()
        {
            // (نوع، نام عضو، پارامترها، باید استاتیک باشد؟)
            var required = new System.Collections.Generic.List<object[]>
            {
                new object[] { "MetaverseNetworkClient",      "TryGetLocalPlayer",       new string[]{"MetaverseNetworkIdentity&"}, true },
                new object[] { "MetaverseNetworkClient",      "isReady",                 new string[0],                  true },
                new object[] { "MetaverseNetworkClient",      "userId",                  new string[0],                  true },
                new object[] { "MetaverseNetworkClient",      "playerId",                new string[0],                  true },
                new object[] { "MetaverseSpawnManager",       "GetSpawnedObjects",       new string[0],                  false },
                new object[] { "MetaverseNetworkIdentity",    "get_IsLocalPlayer",       new string[0],                  false },
                new object[] { "MetaverseNetworkIdentity",    "get_IsLocalOwner",        new string[0],                  false },
                new object[] { "MetaverseNetworkIdentity",    "get_HasAuthority",        new string[0],                  false },
                new object[] { "MetaverseNetworkIdentity",    "get_NetId",               new string[0],                  false },
            };

            int ok = 0, missing = 0;
            var report = new System.Text.StringBuilder();
            report.AppendLine("=== قرارداد MetaRange ⇄ Network_A ===");

            // پیدا کردن کلاس‌ها در اسمبلی‌های بارگذاری‌شده یا در سورس پروژه
            foreach (object[] row in required)
            {
                string typeName = (string)row[0];
                string member = (string)row[1];
                string[] paramTypes = (string[])row[2];
                bool wantStatic = (bool)row[3];

                string detail;
                if (FindTypeOrSource(typeName, member, paramTypes, wantStatic, out detail))
                {
                    ok++;
                    report.AppendLine("  OK    " + typeName + "." + member + "  " + detail);
                }
                else
                {
                    missing++;
                    report.AppendLine("  MISS  " + typeName + "." + member + "  ← " + detail);
                }
            }

            report.AppendLine("نتیجه: " + ok + " OK / " + missing + " MISS");
            if (missing == 0)
                report.AppendLine("✓ بریج می‌تواند local player شبکه را پیدا کند.");
            else
                report.AppendLine("✗ قرارداد ناسازگار است — MetaRange به حالت fallback می‌رود. " +
                                   "نسخهٔ Network_A را با برنج gRPC هم‌تراز کنید.");
            report.AppendLine(MetaverseNetworkHooks.Describe());

            Debug.Log(report.ToString());
        }

        /// <summary>عضو موردنیاز را در اسمبلی‌ها یا (در صورت کامپایل نشدن) در سورس پروژه پیدا می‌کند</summary>
        static bool FindTypeOrSource(string typeName, string member, string[] paramTypes,
                                     bool wantStatic, out string detail)
        {
            System.Type t = null;
            foreach (System.Reflection.Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                t = asm.GetType(typeName);
                if (t != null) break;
            }

            if (t != null)
            {
                const System.Reflection.BindingFlags flags =
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static |
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.FlattenHierarchy;

                if (member.StartsWith("get_"))
                {
                    System.Reflection.PropertyInfo pi = t.GetProperty(member.Substring(4), flags);
                    detail = "property (کلاس کامپایل‌شده)";
                    if (pi == null) { detail = "property یافت نشد در کلاس کامپایل‌شده"; return false; }
                    return true;
                }

                System.Reflection.MethodInfo[] all = t.GetMethods(flags);
                for (int i = 0; i < all.Length; i++)
                {
                    if (all[i].Name != member) continue;
                    if (wantStatic && !all[i].IsStatic) continue;
                    detail = all[i].ReturnType.Name + "(" + all[i].GetParameters().Length + " پارامتر)";
                    return true;
                }
                detail = "متد یافت نشد در کلاس کامپایل‌شده";
                return false;
            }

            // کلاس کامپایل نشده ⇒ جست‌وجوی متنی در سورس پروژه (حالت Editor که Network_A هنوز کامپایل نشده)
            string[] roots = { "Assets/Scripts/Network_A", "Assets/Scripts" };
            foreach (string root in roots)
            {
                if (!AssetDatabase.IsValidFolder(root)) continue;
                string[] guids = AssetDatabase.FindAssets("t:TextAsset", new string[] { root });
                for (int i = 0; i < guids.Length; i++)
                {
                    string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                    if (!path.EndsWith(".cs")) continue;
                    string text = System.IO.File.ReadAllText(path);
                    if (text.IndexOf("class " + typeName, StringComparison.Ordinal) < 0 &&
                        text.IndexOf(typeName, StringComparison.Ordinal) < 0) continue;
                    if (text.IndexOf(member, StringComparison.Ordinal) < 0) continue;
                    detail = "در سورس یافت شد: " + path;
                    return true;
                }
            }

            detail = "کلاس/عضو یافت نشد (نه در اسمبلی، نه در سورس)";
            return false;
        }

        static bool CardPrefabIsBound(GameObject prefab)
        {
            System.Type cardType = FindCardType();
            if (cardType == null) return false;

            // اگر فونت کارت قدیمی است ⇒ پریفب باید دوباره ساخته شود،
            // وگرنه یک‌بار اجرای Tool فونت جدید را اعمال نمی‌کند.
            RTLTextMeshPro cardId = prefab.transform.Find("IdLabel")?.GetComponent<RTLTextMeshPro>();
            if (cardId == null || cardId.fontSize != FontSizeCard) return false;

            Component comp = prefab.GetComponent(cardType);
            if (comp == null) return false;

            var so = new SerializedObject(comp);
            string[] required = {
                "idLabel", "posLabel", "dateLabel", "editButton", "editRow",
                "nameField", "xField", "yField", "zField", "rxField", "ryField", "rzField",
                "confirmButton", "cancelButton"
            };
            for (int i = 0; i < required.Length; i++)
            {
                SerializedProperty p = so.FindProperty(required[i]);
                if (p == null || p.objectReferenceValue == null) return false;
            }

            // پریفب‌های قدیمی (childControlHeight=false) بازسازی شوند تا چیدمان جدید اعمال شود
            VerticalLayoutGroup vlg = prefab.GetComponent<VerticalLayoutGroup>();
            if (vlg == null || !vlg.childControlHeight) return false;

            // پریفب‌هایی که لیبل فیلدها را ندارند بازسازی شوند
            if (!CardHasFieldLabels(prefab)) return false;

            // پریفب‌هایی که «انتقال آواتار» خاموش دارند بازسازی شوند (تا ویرایش، آواتار را جابه‌جا کند)
            SerializedProperty moveProp = so.FindProperty("moveAvatarOnConfirm");
            if (moveProp != null && !moveProp.boolValue) return false;

            return true;
        }

        /// <summary>بررسی وجود لیبل‌های نام/X/Y/Z و چرخش Rx/Ry/Rz در کارت (برای تشخیص پریفب قدیمی)</summary>
        static bool CardHasFieldLabels(GameObject prefab)
        {
            string[] required = {
                "NameRowLabel", "XRowLabel", "YRowLabel", "ZRowLabel",
                "RxRowLabel", "RyRowLabel", "RzRowLabel"
            };
            var all = prefab.GetComponentsInChildren<Transform>(true);

            for (int i = 0; i < required.Length; i++)
            {
                bool found = false;
                for (int j = 0; j < all.Length; j++)
                {
                    if (all[j].name == required[i]) { found = true; break; }
                }
                if (!found) return false;
            }
            return true;
        }
    }
}
#endif
