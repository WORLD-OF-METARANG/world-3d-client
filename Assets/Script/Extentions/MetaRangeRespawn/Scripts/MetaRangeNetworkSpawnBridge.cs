using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.Networking;

namespace MetaRange.Avatar
{
    /// <summary>
    /// دسترسی **اختیاری** به هوک‌های واقعی Network_A / Dedicated (برنچ gRPC) از راه Reflection.
    ///
    /// چرا Reflection و نه ارجاع مستقیم؟ چون `Network_A` فقط در برنج شبکه وجود دارد و
    /// این پکیج باید هم روی آن برنچ و هم بدون آن کامپایل شود. اگر کلاس‌های
    /// <c>MetaverseNetworkClient</c> / <c>MetaverseSpawnManager</c> / <c>MetaverseNetworkIdentity</c>
    /// در اسمبلی بارگذاری‌شده نباشند، همهٔ متدها <c>false</c> برمی‌گردانند و
    /// سیستم به حالت آفلاین قبلی برمی‌گردد (بدون هیچ خطایی).
    ///
    /// هوک‌های واقعی که استفاده می‌شوند (برنچ gRPC):
    ///   MetaverseNetworkClient.TryGetLocalPlayer(out MetaverseNetworkIdentity)  → «local player آماده است»
    ///   MetaverseNetworkClient.isReady / userId / playerId
    ///   MetaverseSpawnManager.Instance.GetSpawnedObjects()                      → fallback
    ///   MetaverseNetworkIdentity.IsLocalPlayer / IsLocalOwner / HasAuthority / NetId
    /// </summary>
    public static class MetaverseNetworkHooks
    {
        static bool typesResolved;
        static Type tNetworkClient;      // MetaverseNetworkClient (global namespace)
        static Type tSpawnManager;       // MetaverseSpawnManager
        static Type tIdentity;           // MetaverseNetworkIdentity
        static MethodInfo miTryGetLocalPlayer;
        static MethodInfo miGetSpawnedObjects;
        static PropertyInfo piSpawnManagerInstance;
        static FieldInfo fiSpawnManagerInstance;

        const string ClientTypeName = "MetaverseNetworkClient";
        const string ManagerTypeName = "MetaverseSpawnManager";
        const string IdentityTypeName = "MetaverseNetworkIdentity";

        static float lastResolveAttempt = -999f;

        // ── لایهٔ C: G7ThreeDModeController (آواتار local player صحنه‌های G7/gRPC) ──
        static Type tThreeDModeController;   // G7ThreeDModeController (global namespace, Network_A)
        static PropertyInfo piG7LocalPlayerInstance;
        static MethodInfo miG7GetLocalPlayerTransform;
        static FieldInfo fiG7LocalPlayerPrefab;
        static float lastG7ResolveAttempt = -999f;

        /// <summary>نام دقیق آواتار شبکه — بالاترین اولویت در fallback نامی</summary>
        public const string NetworkAvatarObjectName = "SkinAvatar_Net_Player";

        /// <summary>
        /// نام‌های رایج fallback (فقط وقتی شبکه در دسترس نیست یا بعد از ۵ ثانیه انتظار).
        /// SkinAvatar_Net_Player همیشه بالاترین اولویت نامی است؛ تگ Player جدا و قبل از
        /// «سایر نام‌ها» بررسی می‌شود. Local_Player_Cylinder نام Runtime همان نمونهٔ
        /// پریفب SkinAvatar_Net_Player است که G7ThreeDModeController هنگام Instantiate می‌گذارد.
        /// </summary>
        public static readonly string[] FallbackAvatarNames =
        {
            NetworkAvatarObjectName,
            "Local_Player_Cylinder",
            "Player",
            "MetaRangeAvatar",
            "Avatar",
            "LocalPlayer",
            "XR Origin",
            "XR Rig"
        };

        /// <summary>
        /// پیدا کردن انواع Network_A. عمداً «قفل دائمی» ندارد:
        /// اگر اسمبلی هنوز لود نشده باشد، هر ۱ ثانیه دوباره تلاش می‌کند.
        /// (نسخهٔ قبل با latch همیشگی، اولین فراخوانی زودهنگام مثل BeforeSceneLoad
        ///  باعث می‌شد شبکه تا ابد «پیدا نشده» گزارش شود.)
        /// </summary>
        static void ResolveTypes(bool force = false)
        {
            if (!force && tNetworkClient != null && tSpawnManager != null && tIdentity != null) return;

            float now = Time.realtimeSinceStartup;
            if (!force && now - lastResolveAttempt < 1f) return;
            lastResolveAttempt = now;

            foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (tNetworkClient == null) tNetworkClient = asm.GetType(ClientTypeName);
                if (tSpawnManager == null) tSpawnManager = asm.GetType(ManagerTypeName);
                if (tIdentity == null) tIdentity = asm.GetType(IdentityTypeName);
            }

            if (tNetworkClient != null && miTryGetLocalPlayer == null)
                miTryGetLocalPlayer = tNetworkClient.GetMethod("TryGetLocalPlayer",
                    BindingFlags.Public | BindingFlags.Static);
            if (tSpawnManager != null)
            {
                if (piSpawnManagerInstance == null)
                    piSpawnManagerInstance = tSpawnManager.GetProperty("Instance",
                        BindingFlags.Public | BindingFlags.Static);
                if (fiSpawnManagerInstance == null)
                    fiSpawnManagerInstance = tSpawnManager.GetField("Instance",
                        BindingFlags.Public | BindingFlags.Static);
                if (miGetSpawnedObjects == null)
                    miGetSpawnedObjects = tSpawnManager.GetMethod("GetSpawnedObjects",
                        BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
            }
        }

        /// <summary>آیا انواع Network_A واقعاً پیدا شده‌اند؟ (تشخیص)</summary>
        public static bool TypesResolved
        {
            get { ResolveTypes(true); return tNetworkClient != null && tIdentity != null; }
        }

        static object ReadManagerInstance()
        {
            ResolveTypes();
            if (tSpawnManager == null) return null;
            try
            {
                if (piSpawnManagerInstance != null) return piSpawnManagerInstance.GetValue(null);
                if (fiSpawnManagerInstance != null) return fiSpawnManagerInstance.GetValue(null);
            }
            catch { }
            return null;
        }

        /// <summary>آیا کد شبکه (Network_A) در پروژه موجود است؟</summary>
        public static bool Available
        {
            get { ResolveTypes(); return tNetworkClient != null || tSpawnManager != null; }
        }

        /// <summary>کلاینت به Dedicated وصل و احراز هویت شده است؟</summary>
        public static bool NetworkClientReady
        {
            get
            {
                ResolveTypes();
                if (tNetworkClient == null) return false;
                try
                {
                    PropertyInfo p = tNetworkClient.GetProperty("isReady", BindingFlags.Public | BindingFlags.Static);
                    return p != null && p.GetValue(null) is bool && (bool)p.GetValue(null);
                }
                catch { return false; }
            }
        }

        /// <summary>
        /// آیا این Transform یک آبجکت UI است (Canvas / RectTransform خالص / EventSystem)؟
        /// چنین چیزی **هرگز** نباید مرجع آواتار باشد — مختصاتش مختصات صفحه است، نه جهان.
        /// (Canvas معمولاً مختصاتی مثل 960/540 می‌دهد که دقیقاً نشانهٔ همین اشتباه است.)
        /// </summary>
        public static bool IsUiTransform(Transform t)
        {
            if (t == null) return false;

            string n = t.name.ToLowerInvariant();
            if (n.Contains("canvas") || n.Contains("eventsystem") || n.Contains("overlay") ||
                n.Contains("hud") || n.Contains("panel") || n.Contains("tooltip") ||
                n == "ui" || n == "gui" || n == "hudcanvas") return true;

            try
            {
                if (t.GetComponent<Canvas>() != null) return true;
                if (t.GetComponentInParent<Canvas>() != null) return true;   // هر فرزند Canvas هم UI است
                if (t.GetComponent<UnityEngine.UI.GraphicRaycaster>() != null) return true;
                // RectTransform خالص + Graphic ⇒ عنصر UI است، نه آواتار سه‌بعدی
                if (t is RectTransform && t.GetComponent<UnityEngine.UI.Graphic>() != null) return true;
            }
            catch { }

            return false;
        }

        /// <summary>
        /// لیست سیاه مرجع آواتار: هرگز Directional Light / هر Light / Camera / AudioListener /
        /// Canvas / EventSystem به‌عنوان local player قبول نمی‌شود — حتی اگر شبکه آن را برگرداند.
        /// توجه: پریفب SkinAvatar_Net_Player روی ریشه CharacterController + MetaverseNetworkIdentity دارد
        /// (AudioListener روی فرزند VoiceListenerAnchor است) ⇒ به‌درستی معتبر شناخته می‌شود.
        /// </summary>
        public static bool IsInvalidAvatar(Transform t)
        {
            if (t == null) return false;
            if (IsUiTransform(t)) return true;

            try
            {
                if (t.GetComponent<Light>() != null) return true;   // Directional Light و هر نوع دیگر
                if (t.GetComponent<UnityEngine.EventSystems.EventSystem>() != null) return true;

                // Camera / AudioListener فقط وقتی رد می‌شوند که هویت شبکه یا CharacterController نداشته باشند
                // (خود آواتار سه‌بعدی ممکن است آبجکت فرزند Camera داشته باشد، اما این چک فقط روی خودِ ترنسفرم است)
                bool hasIdentity = false, hasCharacter = false;
                try { ResolveTypes(); if (tIdentity != null) hasIdentity = t.GetComponent(tIdentity) != null; } catch { }
                try { hasCharacter = t.GetComponent<CharacterController>() != null; } catch { }
                if (!hasIdentity && !hasCharacter)
                {
                    if (t.GetComponent<Camera>() != null) return true;
                    if (t.GetComponent<AudioListener>() != null) return true;
                }
            }
            catch { }

            string n = t.name;
            if (n.IndexOf("directional light", System.StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (n.IndexOf("main camera", System.StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (n.IndexOf("event system", System.StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (n.IndexOf(" eventsystem", System.StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        /// <summary>آیا همین حالا local player شبکه وجود دارد؟</summary>
        public static bool LocalPlayerReady => TryGetLocalPlayer(out Transform _);

        /// <summary>تعداد identityهای فعال صحنه (تشخیص)</summary>
        public static int IdentityScanCount { get; private set; }

        /// <summary>
        /// لایهٔ B: اسکن مستقیم صحنه برای <c>MetaverseNetworkIdentity</c> و تست
        /// <c>IsLocalPlayer</c> / <c>IsLocalOwner</c>. مستقل از SpawnManager است،
        /// پس وقتی <c>MetaverseSpawnManager.Instance</c> تهی است هم کار می‌کند.
        /// </summary>
        public static bool TryFindLocalByIdentityScan(out Transform player)
        {
            player = null;
            ResolveTypes(true);
            if (tIdentity == null) return false;

            UnityEngine.Object[] all;
            try { all = Resources.FindObjectsOfTypeAll(tIdentity); }
            catch { return false; }
            if (all == null || all.Length == 0) return false;

            int live = 0;
            Transform firstIsLocal = null;
            for (int i = 0; i < all.Length; i++)
            {
                Component comp = all[i] as Component;
                if (comp == null) continue;
                if (!comp.gameObject.scene.IsValid()) continue;   // حذف prefab/asset
                if (IsInvalidAvatar(comp.transform)) continue;   // Light/Camera/Canvas/UI ⇒ آواتار نیست
                live++;

                if (firstIsLocal == null && IsLocalIdentity(comp)) firstIsLocal = comp.transform;
            }

            IdentityScanCount = live;
            if (firstIsLocal != null) { player = firstIsLocal; return true; }
            return false;
        }

        /// <summary>آیا این identity متعلق به کلاینت محلی است؟</summary>
        static bool IsLocalIdentity(Component identity)
        {
            Type t = identity.GetType();
            try
            {
                PropertyInfo p = t.GetProperty("IsLocalPlayer",
                    BindingFlags.Public | BindingFlags.Instance);
                if (p != null && p.GetValue(identity, null) is bool b && b) return true;
            }
            catch { }

            try
            {
                FieldInfo f = t.GetField("isLocalPlayer",
                    BindingFlags.Public | BindingFlags.Instance);
                if (f != null && f.GetValue(identity) is bool fb && fb) return true;
            }
            catch { }

            try
            {
                MethodInfo m = t.GetMethod("get_IsLocalPlayer",
                    BindingFlags.Public | BindingFlags.Instance);
                if (m != null && m.Invoke(identity, null) is bool mb && mb) return true;
            }
            catch { }

            // IsLocalOwner خود identity (property) — طبق قرارداد MetaverseNetworkIdentity
            try
            {
                PropertyInfo ownerProp = t.GetProperty("IsLocalOwner",
                    BindingFlags.Public | BindingFlags.Instance);
                if (ownerProp != null && ownerProp.GetValue(identity, null) is bool lb && lb) return true;
            }
            catch { }

            // IsLocalOwner روی کلاینت است با ورودی identity
            if (tNetworkClient != null)
            {
                try
                {
                    MethodInfo owner = tNetworkClient.GetMethod("IsLocalOwner",
                        BindingFlags.Public | BindingFlags.Static, null,
                        new[] { tIdentity }, null);
                    if (owner != null && owner.Invoke(null, new object[] { identity }) is bool ob && ob)
                        return true;
                }
                catch { }
            }
            return false;
        }

        /// <summary>
        /// resolve چندلایهٔ local player (اولویت ① آواتار شبکه). خروجی <paramref name="source"/> برای لاگ تشخیصی است.
        /// A) MetaverseNetworkClient.TryGetLocalPlayer (شامل IsLocalPlayer/IsLocalOwner)
        /// B) اسکن MetaverseNetworkIdentity برای IsLocalPlayer/IsLocalOwner
        /// C) G7ThreeDModeController.LocalPlayer (همان نمونهٔ Runtime پریفب SkinAvatar_Net_Player)
        /// </summary>
        public static bool TryGetLocalPlayerDeep(out Transform player, out string source)
        {
            player = null;
            source = "none";

            Transform t;
            if (TryGetLocalPlayer(out t) && t != null)
            {
                player = t; source = "A:TryGetLocalPlayer"; return true;
            }

            if (TryFindLocalByIdentityScan(out t) && t != null)
            {
                player = t; source = "B:IdentityScan"; return true;
            }

            if (TryGetG7LocalPlayer(out t) && t != null)
            {
                string prefabName = TryGetG7LocalPlayerPrefabName();
                player = t;
                source = "C:G7ThreeDModeController.LocalPlayer" +
                         (string.IsNullOrEmpty(prefabName) ? string.Empty : " (prefab:" + prefabName + ")");
                return true;
            }

            return false;
        }

        /// <summary>آیا این Transform همان local player شبکه است؟</summary>
        public static bool IsLocalPlayerTransform(Transform t)
        {
            if (t == null) return false;
            return TryGetLocalPlayerDeep(out Transform player, out string _) && player == t;
        }

        static void ResolveG7Types()
        {
            if (tThreeDModeController != null) return;

            float now = Time.realtimeSinceStartup;
            if (now - lastG7ResolveAttempt < 1f) return;
            lastG7ResolveAttempt = now;

            foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type candidate = asm.GetType("G7ThreeDModeController");
                if (candidate == null) continue;
                tThreeDModeController = candidate;
                break;
            }

            if (tThreeDModeController == null) return;
            try
            {
                piG7LocalPlayerInstance = tThreeDModeController.GetProperty("LocalPlayerInstance",
                    BindingFlags.Public | BindingFlags.Instance);
                miG7GetLocalPlayerTransform = tThreeDModeController.GetMethod("GetLocalPlayerTransform",
                    BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
                fiG7LocalPlayerPrefab = tThreeDModeController.GetField("localPlayerPrefab",
                    BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
            }
            catch { }
        }

        /// <summary>
        /// لایهٔ C: آواتار local player که G7ThreeDModeController از پریفب SkinAvatar_Net_Player
        /// می‌سازد (نام Runtime آن Local_Player_Cylinder است). فقط از راه Reflection — بدون تغییر Network_A.
        /// </summary>
        static bool TryGetG7LocalPlayer(out Transform player)
        {
            player = null;
            ResolveG7Types();
            if (tThreeDModeController == null) return false;

            UnityEngine.Object[] controllers;
            try { controllers = Resources.FindObjectsOfTypeAll(tThreeDModeController); }
            catch { return false; }
            if (controllers == null) return false;

            for (int i = 0; i < controllers.Length; i++)
            {
                Component controller = controllers[i] as Component;
                if (controller == null) continue;
                if (!controller.gameObject.scene.IsValid()) continue;   // حذف prefab/asset

                Transform candidate = null;
                try
                {
                    if (piG7LocalPlayerInstance != null)
                    {
                        object value = piG7LocalPlayerInstance.GetValue(controller, null);
                        GameObject go = value as GameObject;
                        if (go != null) candidate = go.transform;
                        else candidate = value as Transform;
                    }
                    if (candidate == null && miG7GetLocalPlayerTransform != null)
                        candidate = miG7GetLocalPlayerTransform.Invoke(controller, null) as Transform;
                }
                catch { candidate = null; }

                if (candidate == null) continue;
                if (IsInvalidAvatar(candidate)) continue;

                player = candidate;
                return true;
            }
            return false;
        }

        /// <summary>نام پریفب localPlayerPrefab روی G7ThreeDModeController صحنه (برای لاگ/تشخیص)</summary>
        public static string TryGetG7LocalPlayerPrefabName()
        {
            ResolveG7Types();
            if (tThreeDModeController == null || fiG7LocalPlayerPrefab == null) return string.Empty;

            UnityEngine.Object[] controllers;
            try { controllers = Resources.FindObjectsOfTypeAll(tThreeDModeController); }
            catch { return string.Empty; }

            for (int i = 0; controllers != null && i < controllers.Length; i++)
            {
                Component controller = controllers[i] as Component;
                if (controller == null) continue;
                if (!controller.gameObject.scene.IsValid()) continue;
                try
                {
                    GameObject prefab = fiG7LocalPlayerPrefab.GetValue(controller) as GameObject;
                    if (prefab != null) return prefab.name;
                }
                catch { }
            }
            return string.Empty;
        }

        /// <summary>
        /// resolve fallback آفلاین با اولویت قطعی:
        /// ① GameObject با نام دقیق SkinAvatar_Net_Player
        /// ② تگ Player
        /// ③ سایر نام‌های رایج (Local_Player_Cylinder، Player، MetaRangeAvatar، ...)
        /// Light/Camera/AudioListener/Canvas/EventSystem همیشه رد می‌شوند.
        /// </summary>
        public static bool TryFindFallbackAvatar(out Transform avatar, out string resolvedBy, out string detail)
        {
            avatar = null;
            resolvedBy = "none";
            detail = string.Empty;

            // ① نام دقیق SkinAvatar_Net_Player — بالاترین اولویت نامی
            GameObject exact = null;
            try { exact = GameObject.Find(NetworkAvatarObjectName); } catch { }
            if (exact != null && !IsInvalidAvatar(exact.transform))
            {
                avatar = exact.transform;
                resolvedBy = "by name";
                detail = "matched=name:" + NetworkAvatarObjectName;
                return true;
            }

            // ② تگ Player (همهٔ آبجکت‌های دارای تگ بررسی می‌شوند تا اگر اولی Light/Camera/UI بود، بعدی انتخاب شود)
            GameObject[] taggedObjects = null;
            try { taggedObjects = GameObject.FindGameObjectsWithTag("Player"); } catch { }
            if (taggedObjects != null)
            {
                for (int i = 0; i < taggedObjects.Length; i++)
                {
                    GameObject tagged = taggedObjects[i];
                    if (tagged == null) continue;
                    if (IsInvalidAvatar(tagged.transform)) continue;
                    avatar = tagged.transform;
                    resolvedBy = "by tag";
                    detail = "matched=tag:Player";
                    return true;
                }
            }

            // ③ سایر نام‌های رایج (index 0 همان SkinAvatar_Net_Player است که بالاتر بررسی شد)
            for (int i = 1; i < FallbackAvatarNames.Length; i++)
            {
                string candidateName = FallbackAvatarNames[i];
                GameObject candidate = null;
                try { candidate = GameObject.Find(candidateName); } catch { }
                if (candidate == null) continue;
                if (IsInvalidAvatar(candidate.transform)) continue;
                avatar = candidate.transform;
                resolvedBy = "by name";
                detail = "matched=name:" + candidateName;
                return true;
            }

            return false;
        }

        /// <summary>
        /// پیدا کردن local player شبکه. اول از API رسمی
        /// <c>MetaverseNetworkClient.TryGetLocalPlayer</c> استفاده می‌شود و اگر نبود،
        /// از <c>MetaverseSpawnManager.GetSpawnedObjects()</c> با تست IsLocalPlayer/IsLocalOwner.
        /// </summary>
        public static bool TryGetLocalPlayer(out Transform playerTransform)
        {
            playerTransform = null;
            object identity = TryGetLocalPlayerIdentity();
            if (identity == null) return false;

            Transform t = GetTransform(identity);
            if (t == null) return false;

            // Canvas/UI و Light/Camera هرگز آواتار نیست
            if (IsInvalidAvatar(t)) return false;

            playerTransform = t;
            return true;
        }

        /// <summary>شیء identity محلی (برای خواندن NetId / authority)</summary>
        public static object TryGetLocalPlayerIdentity()        {
            ResolveTypes();
            if (tNetworkClient == null) return null;

            // ① API رسمی
            if (miTryGetLocalPlayer != null)
            {
                try
                {
                    object[] args = { null };
                    object result = miTryGetLocalPlayer.Invoke(null, args);
                    if (result is bool && (bool)result && args[0] != null) return args[0];
                }
                catch { /* ادامه با fallback */ }
            }

            // ② fallback: پیمایش spawned objects
            return FindLocalInSpawnedObjects();
        }

        static object FindLocalInSpawnedObjects()
        {
            ResolveTypes();
            if (tSpawnManager == null || miGetSpawnedObjects == null) return null;

            object manager = ReadManagerInstance();
            if (manager == null) return null;

            object listObj = null;
            try { listObj = miGetSpawnedObjects.Invoke(manager, null); } catch { }
            if (!(listObj is System.Collections.IEnumerable)) return null;

            object firstOwned = null;
            foreach (object identity in (System.Collections.IEnumerable)listObj)
            {
                if (identity == null) continue;
                if (ReadBool(identity, "IsLocalPlayer")) return identity;
                if (firstOwned == null && ReadBool(identity, "IsLocalOwner")) firstOwned = identity;
            }
            return firstOwned;
        }

        static bool ReadBool(object target, string propertyName)
        {
            if (target == null) return false;
            try
            {
                PropertyInfo p = target.GetType().GetProperty(propertyName,
                    BindingFlags.Public | BindingFlags.Instance);
                if (p == null) return false;
                object v = p.GetValue(target, null);
                return v is bool && (bool)v;
            }
            catch { return false; }
        }

        static Transform GetTransform(object identity)
        {
            if (identity == null) return null;
            try
            {
                if (identity is Component c) return c != null ? c.transform : null;
                PropertyInfo p = identity.GetType().GetProperty("transform",
                    BindingFlags.Public | BindingFlags.Instance);
                return p != null ? p.GetValue(identity, null) as Transform : null;
            }
            catch { return null; }
        }

        /// <summary>توضیح وضعیت برای لاگ</summary>
public static string Describe()
            {
                ResolveTypes(true);
                string types = "client=" + (tNetworkClient != null) +
                               " manager=" + (tSpawnManager != null) +
                               " identity=" + (tIdentity != null);
                if (tNetworkClient == null)
                    return "Network_A (MetaverseNetworkClient) در اسمبلی‌های لودشده نیست | " + types;

                return "Network_A حاضر | isReady=" + NetworkClientReady +
                       " | TryGetLocalPlayer=" + TryGetLocalPlayer(out Transform _) +
                       " | identityScan=" + IdentityScanCount + " | " + types;
            }
    }

    /// <summary>
    /// بریج «متارنج ⇄ Network_A»:
    ///
    /// 1) پارامترهای <c>env</c>/<c>spawn</c> را از URL می‌گیرد (همان <see cref="SpawnFromURL"/>)
    /// 2) از سرور Node فقط **موقعیت و چرخش** را می‌خواند
    /// 3) صبر می‌کند تا local player شبکه (Network_A) ساخته شود
    /// 4) همان Transform موجود را جابه‌جا می‌کند — **هیچ آواتار دومی ساخته نمی‌شود**
    ///
    /// محدودیت مهم (صادقانه): روی برنج gRPC سرور برای حرکت **authority** دارد
    /// (<c>identity.transform.position += move * speed * dt</c> در
    /// <c>MetaverseNetworkPlayerMovementBridge.HandleServerOwnerInput</c>) و هر
    /// transform broadcast سرور، مقدار محلی را بازنویسی می‌کند
    /// (<c>MetaverseNetworkStateSyncBridge.ApplyNetworkTransform</c>). بنابراین این بریج
    /// جای‌گذاری را **به‌صورت best-effort** انجام می‌دهد و برای چند ثانیه (قابل تنظیم)
    /// پوز را در برابر snap-back دوباره assert می‌کند. جای‌گذاری **دائمی و سمت سرور**
    /// نیازمند تغییر سمت سرور در <c>MetaverseNetworkPlayerObjectServer.SpawnPlayerObject</c> است
    /// که خارج از محدودهٔ این پکیج است.
    /// </summary>
    [AddComponentMenu("MetaRange/Network Spawn Bridge")]
    public class MetaRangeNetworkSpawnBridge : MonoBehaviour
    {
        // آدرس سرور از تنظیم مرکزی: MetaRangeConfigSource
        [Tooltip("اگر سرور پاسخ نداد، اصلاً آواتار را جابه‌جا نکن (برای شبکه بهتر است)")]
        [SerializeField] private bool applyDefaultOnFailure = false;
        [SerializeField] private Vector3 defaultPosition = new Vector3(0f, 1f, 0f);
        [SerializeField] private Quaternion defaultRotation = Quaternion.identity;

        [Header("Network_A (gRPC)")]
        [Tooltip("فاصلهٔ بین بررسی‌های local player (ثانیه)")]
        [SerializeField] private float pollInterval = 0.25f;
        [Tooltip("حداکثر انتظار برای ساخته شدن local player (ثانیه)")]
        [SerializeField] private float waitTimeoutSeconds = 30f;
        [Tooltip("اگر شبکه موجود نبود، به تگ Player / نام‌های رایج هم اجازه بده (حالت آفلاین)")]
        [SerializeField] private bool allowOfflineFallback = true;

        [Header("Authority Guard")]
        [Tooltip("چند ثانیه پوز دوباره assert شود تا snap-back سرور خنثی شود؛ ۰ = فقط یک‌بار")]
        [SerializeField] private float reassertSeconds = 2.5f;
        [Tooltip("اگر بازیکن از این فاصله دور شد، یعنی خودش حرکت کرده ⇒ دست از assert بکش")]
        [SerializeField] private float giveUpDriftMeters = 5f;

        [Header("Bindings")]
        [SerializeField] private OwnerPanel ownerPanel;
        [SerializeField] private bool logVerbose = true;

        // ---------------- وضعیت ----------------
        static bool bridgeActive;   // در Awake ست می‌شود (قبل از Start همهٔ کامپوننت‌ها)
        Vector3 posePosition;
        Quaternion poseRotation;
        bool hasPose;
        bool applied;
        bool applyRoutineRunning;
        bool appliedOfflineFallback;
        Transform lastAppliedTarget;
        Transform lastOwnerPanelBoundTarget;
        float nextNetworkUpgradeCheckAt;
        string lastEnv = "";
        string lastSpawn = "";

        /// <summary>بریج شبکه در حال اجراست؟ (برای جلوگیری از تداخل با SpawnFromURL)</summary>
        public static bool IsActive => bridgeActive;

        public bool HasPose => hasPose;
        public bool IsApplied => applied;
        public bool IsApplyRoutineRunning => applyRoutineRunning;
        public Vector3 PosePosition => posePosition;
        public Quaternion PoseRotation => poseRotation;
        public string LastEnvironment => lastEnv;
        public string LastPositionId => lastSpawn;

        // ------------------------------------------------------------------
        // API برای سیستم‌های بالادستی (مثلاً بریج لابی گِرَپ‌سی)
        // پوز از بیرون می‌آید، ولی اعمال آن همچنان منتظر local player شبکه می‌ماند.
        // ------------------------------------------------------------------

        /// <summary>
        /// پوز را از بیرون ثبت می‌کند و همان انتظارِ «local player آماده شود» را اجرا می‌کند.
        /// اگر حلقهٔ اعمال از قبل در حال اجرا باشد، پوز جدید جایگزین می‌شود و همان حلقه ادامه می‌یابد.
        /// </summary>
        public Coroutine ApplyPoseWhenPlayerReady(Vector3 position, Quaternion rotation,
                                                   string environment = "", string positionId = "")
        {
            SetPose(position, rotation);

            if (!string.IsNullOrWhiteSpace(environment)) lastEnv = environment.Trim();
            if (!string.IsNullOrWhiteSpace(positionId)) lastSpawn = positionId.Trim();

            if (applyRoutineRunning)
            {
                Log("[MetaRangeNetworkSpawnBridge] پوز تازه ثبت شد و حلقهٔ اعمال قبلی ادامه می‌یابد | env=" +
                    lastEnv + " spawn=" + lastSpawn);
                return null;
            }

            applied = false;
            appliedOfflineFallback = false;
            return StartCoroutine(WaitForLocalPlayerAndApply());
        }

        /// <summary>
        /// یکپارچه‌سازی آواتار: به OwnerPanel های صحنه می‌گوید همین Transform شبکه
        /// تنها مرجع آواتار است (موقعیت زنده، ثبت موقعیت و کارت‌ها روی همین).
        /// هرگز آواتار دوم نمی‌سازد — فقط مرجع را هم‌راستا می‌کند.
        /// </summary>
        public void AdoptNetworkPlayer(string reason)
        {
            Transform t;
            string src;
            if (!MetaverseNetworkHooks.TryGetLocalPlayerDeep(out t, out src) || t == null)
            {
                Debug.LogWarning("[متارنج اسپان] هنوز local player شبکه آماده نیست (" + reason +
                                 ") — پنل‌ها خودکار منتظر می‌مانند.  |  hooks: " +
                                 MetaverseNetworkHooks.Describe());
                return;
            }

            OwnerPanel[] panels = FindObjectsByType<OwnerPanel>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            for (int i = 0; i < panels.Length; i++)
            {
                if (panels[i] == null) continue;
                panels[i].AdoptAvatar(t, reason);
            }

            // پنل مالک ممکن است هنوز ساخته نشده باشد؛ آن‌وقت خودمان می‌سازیم — بدون آواتار جدید
            if (panels.Length == 0)
            {
                OwnerPanel panel = FindAnyObjectByType<OwnerPanel>();
                if (panel == null)
                {
                    GameObject go = new GameObject("OwnerPanel");
                    panel = go.AddComponent<OwnerPanel>();
                    var f = typeof(OwnerPanel).GetField(
                        "ownerToggle",
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                    if (f != null && f.GetValue(panel) == null)
                    {
                        go.AddComponent<Canvas>();
                        var goToggle = new GameObject("OwnerToggle");
                        goToggle.transform.SetParent(go.transform, false);
                        UnityEngine.UI.Toggle tg = goToggle.AddComponent<UnityEngine.UI.Toggle>();
                        f.SetValue(panel, tg);
                    }
                    Debug.Log("[متارنج اسپان] OwnerPanel ساخته شد و روی آواتار شبکه نشست (" + reason + ").");
                }
                panel.AdoptAvatar(t, reason);
            }

            Debug.Log("[متارنج اسپان] آواتار شبکه به پنل‌ها اعلام شد (" + reason + "): " + t.name +
                      "  |  پنل‌های هماهنگ‌شده: " + panels.Length);
        }

        /// <summary>پوز را ثبت می‌کند و اگر local player همین حالا آماده است بی‌درنگ اعمالش می‌کند.</summary>
        public bool ApplyPoseNowIfPossible(Vector3 position, Quaternion rotation,
                                          string environment = "", string positionId = "")
        {
            ApplyPoseWhenPlayerReady(position, rotation, environment, positionId);

            if (applyRoutineRunning) return false;
            return ReapplyNow();
        }

        void Awake()
        {
            bridgeActive = true;
            if (ownerPanel == null) ownerPanel = FindAnyObjectByType<OwnerPanel>();
        }

        void OnDestroy()
        {
            if (bridgeActive) bridgeActive = false;
        }

        void Start()
        {
            Log("[MetaRangeNetworkSpawnBridge] شروع | " + MetaverseNetworkHooks.Describe());

            if (SpawnFromURL.TryGetUrlParams(out string env, out string spawn))
            {
                lastEnv = env;
                lastSpawn = spawn;
                StartCoroutine(ResolvePoseAndApply(env, spawn));
                return;
            }

            Log("[MetaRangeNetworkSpawnBridge] پارامتر env/spawn در URL نیست ⇒ پوزی اعمال نمی‌شود " +
                "(رفتار شبکهٔ قبلی دست‌نخورده می‌ماند)");
        }

        // ------------------------------------------------------------------
        // گام ۱: گرفتن پوز از Node (فقط مختصات — ساخت آواتار با شبکه است)
        // ------------------------------------------------------------------
        IEnumerator ResolvePoseAndApply(string env, string spawn)
        {
            bool fetched = false;
            yield return FetchPose(env, spawn, ok => fetched = ok);

            if (!fetched)
            {
                if (applyDefaultOnFailure)
                {
                    Log("[MetaRangeNetworkSpawnBridge] پوز ناموفق ⇒ پوز پیش‌فرض | " +
                        defaultPosition.ToString());
                    SetPose(defaultPosition, defaultRotation);
                }
                else
                {
                    Debug.LogWarning("[MetaRangeNetworkSpawnBridge] دریافت پوز ناموفق ⇒ " +
                                     "آواتار جابه‌جا نشد (applyDefaultOnFailure=false)");
                    yield break;
                }
            }

            yield return WaitForLocalPlayerAndApply();
        }

        IEnumerator FetchPose(string env, string spawn, Action<bool> onDone)
        {
            string path = "/api/get-position?env="
                          + UnityWebRequest.EscapeURL(env) + "&spawn="
                          + UnityWebRequest.EscapeURL(spawn);

            var reply = new MetarangeNet.Reply();
            yield return MetarangeNet.Get(MetaRangeConfig.ServerUrl, path, reply);

            bool ok = false;

            if (reply.ok)
            {
                try
                {
                    var entry = JsonUtility.FromJson<PositionEntry>(reply.body);
                    if (entry != null && entry.position != null)
                    {
                        SetPose(entry.position.ToVector3(),
                            entry.rotation != null ? entry.rotation.ToQuaternion() : Quaternion.identity);
                        Log("[MetaRangeNetworkSpawnBridge] پوز دریافت شد | env=" + env + " spawn=" + spawn +
                            " | pos=" + posePosition + " rot=" + poseRotation.eulerAngles);
                        ok = true;
                    }
                }
                catch (Exception e)
                {
                    Debug.LogError("[MetaRangeNetworkSpawnBridge] خطا در پارس پاسخ: " + e.Message);
                }
            }
            else
            {
                Debug.LogWarning("[MetaRangeNetworkSpawnBridge] خطای API — " + reply.Detail());
            }

            onDone(ok);
        }

        void SetPose(Vector3 pos, Quaternion rot)
        {
            posePosition = pos;
            poseRotation = rot;
            hasPose = true;
        }

        // ------------------------------------------------------------------
        // گام ۲: انتظار برای local player شبکه
        // ------------------------------------------------------------------
        const float OfflineFallbackWaitSeconds = 5f;

        IEnumerator WaitForLocalPlayerAndApply()
        {
            applyRoutineRunning = true;

            try
            {
                float waitStart = Time.realtimeSinceStartup;
                float deadline = waitStart + Mathf.Max(0.5f, waitTimeoutSeconds);
                int attempts = 0;
                bool loggedWait = false;

                while (true)
                {
                    attempts++;

                    if (TryApplyToLocalPlayer(waitStart, out Transform player, out string resolvedBy, out string detail))
                    {
                        Log("[MetaRangeNetworkSpawnBridge] Pose applied | player=" + player.name +
                            " | source=" + resolvedBy + " (" + detail + ")" +
                            " | attempts=" + attempts +
                            " | pos=" + posePosition + " rot=" + poseRotation.eulerAngles);
                        yield return ReassertPose(player, resolvedBy == "network local player");
                        yield break;
                    }

                    if (Time.realtimeSinceStartup >= deadline) break;

                    if (!loggedWait && MetaverseNetworkHooks.Available)
                    {
                        loggedWait = true;
                        Log("[MetaRangeNetworkSpawnBridge] منتظر local player شبکه… " +
                            "(fallback آفلاین فقط وقتی Network_A در دسترس نیست یا بعد از ۵ ثانیه) | " +
                            MetaverseNetworkHooks.Describe());
                    }

                    yield return new WaitForSeconds(Mathf.Max(0.05f, pollInterval));
                }

                Debug.LogWarning("[MetaRangeNetworkSpawnBridge] local player شبکه ظرف " +
                                 waitTimeoutSeconds + "s ساخته نشد ⇒ پوز اعمال نشد | hooks: " +
                                 MetaverseNetworkHooks.Describe());
            }
            finally
            {
                applyRoutineRunning = false;
            }
        }

        /// <summary>
        /// تلاش برای اعمال پوز:
        /// ① local player شبکه (TryGetLocalPlayerDeep: TryGetLocalPlayer + IsLocalPlayer/IsLocalOwner + IdentityScan + G7 LocalPlayer)
        /// ② fallback آفلاین فقط اگر Network_A در دسترس نباشد یا ۵ ثانیه از انتظار گذشته باشد:
        ///    نام دقیق SkinAvatar_Net_Player → تگ Player → سایر نام‌های رایج
        /// </summary>
        bool TryApplyToLocalPlayer(float waitStart, out Transform player, out string resolvedBy, out string detail)
        {
            player = null;
            resolvedBy = "none";
            detail = string.Empty;

            // ① local player شبکه — منبع حقیقت
            if (MetaverseNetworkHooks.TryGetLocalPlayerDeep(out Transform netPlayer, out string netSrc) && netPlayer != null)
            {
                if (!TryApplyPose(netPlayer, true)) return false;
                player = netPlayer;
                resolvedBy = "network local player";
                detail = "source=" + netSrc;
                LogResolution("PoseTarget", resolvedBy, netPlayer, detail);
                return true;
            }

            // ② fallback آفلاین — قفل زمانی ۵ ثانیه / نبود شبکه
            if (!allowOfflineFallback) return false;

            bool networkUnavailable = !MetaverseNetworkHooks.Available;
            float waited = Time.realtimeSinceStartup - waitStart;
            if (!networkUnavailable && waited < OfflineFallbackWaitSeconds) return false;

            Transform fallback = TryGetOfflineAvatar(out string fallbackBy, out string fallbackDetail);
            if (fallback == null) return false;

            if (!TryApplyPose(fallback, false)) return false;

            player = fallback;
            resolvedBy = fallbackBy;   // "by name" یا "by tag"
            detail = fallbackDetail +
                     (networkUnavailable
                         ? " | network unavailable"
                         : " | waited 5s for network local player");
            LogResolution("PoseTarget", resolvedBy, fallback, detail);
            return true;
        }

        /// <summary>
        /// fallback آفلاین با اولویت: ① نام دقیق SkinAvatar_Net_Player ② تگ Player ③ سایر نام‌های رایج
        /// (Light/Camera/UI همیشه رد می‌شوند)
        /// </summary>
        static Transform TryGetOfflineAvatar(out string resolvedBy, out string detail)
        {
            if (MetaverseNetworkHooks.TryFindFallbackAvatar(out Transform fallback, out resolvedBy, out detail) &&
                fallback != null)
                return fallback;
            resolvedBy = "none";
            detail = string.Empty;
            return null;
        }

        void LogResolution(string context, string resolvedBy, Transform target, string detail)
        {
            Debug.Log("[MetaRangeNetworkSpawnBridge] Avatar resolved = " + resolvedBy + " / " +
                      (target != null ? target.name : "null") +
                      " | " + detail + " | context=" + context);
        }

        /// <summary>
        /// اعمال پوز روی یک Transform موجود (بدون ساخت آواتار جدید)، مقاوم در برابر
        /// CharacterController/Rigidbody — همان الگوی <see cref="OwnerPanel.MoveAvatarTo"/>.
        /// </summary>
        public bool TryApplyPose(Transform target, bool isNetworkPlayer)
        {
            if (target == null || !hasPose) return false;

            // Light/Camera/AudioListener/Canvas/EventSystem هرگز هدف اعمال پوز نیستند
            if (MetaverseNetworkHooks.IsInvalidAvatar(target))
            {
                Debug.LogWarning("[MetaRangeNetworkSpawnBridge] TryApplyPose رد شد (Light/Camera/UI): " + target.name);
                return false;
            }

            CharacterController cc = target.GetComponent<CharacterController>();
            bool ccWasEnabled = cc != null && cc.enabled;
            if (cc != null && cc.enabled) cc.enabled = false;

            Rigidbody rb = target.GetComponent<Rigidbody>();
            if (rb != null)
            {
                rb.linearVelocity = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
                if (rb.isKinematic) rb.position = posePosition;
                else rb.MovePosition(posePosition);
            }

            target.SetPositionAndRotation(posePosition, poseRotation);

            if (cc != null && ccWasEnabled) cc.enabled = true;

            applied = true;
            appliedOfflineFallback = !isNetworkPlayer;
            lastAppliedTarget = target;

            // الزام: بعد از اعمال موفق پوز، OwnerPanel.SetAvatar روی همان Transform آواتار
            // (SkinAvatar_Net_Player / local player شبکه) صدا زده شود — هرگز آواتار دوم ساخته نمی‌شود.
            BindOwnerPanels(target);

            if (isNetworkPlayer)
                Log("[MetaRangeNetworkSpawnBridge] هشدار authority: سرور gRPC مالک حرکت است؛ " +
                    "این جای‌گذاری محلی است و ممکن است با اولین snapshot سرور بازنویسی شود.");
            return true;
        }

        /// <summary>
        /// فراخوانی OwnerPanel.SetAvatar روی همهٔ پنل‌های صحنه با همان Transform هدف پوز،
        /// تا «موقعیت زنده» و «ثبت موقعیت» دقیقاً روی همان آواتار شبکه قفل شوند.
        /// </summary>
        void BindOwnerPanels(Transform target)
        {
            if (target == null) return;

            bool changed = lastOwnerPanelBoundTarget != target;
            lastOwnerPanelBoundTarget = target;

            int bound = 0;
            OwnerPanel[] panels = FindObjectsByType<OwnerPanel>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            for (int i = 0; i < panels.Length; i++)
            {
                if (panels[i] == null) continue;
                panels[i].SetAvatar(target);
                bound++;
            }

            if (ownerPanel != null)
            {
                bool alreadyIncluded = false;
                for (int i = 0; i < panels.Length; i++)
                {
                    if (panels[i] == ownerPanel) { alreadyIncluded = true; break; }
                }
                if (!alreadyIncluded)
                {
                    ownerPanel.SetAvatar(target);
                    bound++;
                }
            }

            if (changed)
                Log("[MetaRangeNetworkSpawnBridge] OwnerPanel.SetAvatar => " + target.name + " | panels=" + bound);
        }

        // ------------------------------------------------------------------
        // گام ۳: دوباره assert کردن پوز برای خنثی کردن snap-back سرور
        // ------------------------------------------------------------------
        IEnumerator ReassertPose(Transform player, bool isNetworkPlayer)
        {
            if (reassertSeconds <= 0f || player == null) yield break;

            float until = Time.realtimeSinceStartup + reassertSeconds;
            int reasserts = 0;

            while (Time.realtimeSinceStartup < until && player != null)
            {
                yield return new WaitForSeconds(0.2f);
                if (player == null) yield break;

                float drift = Vector3.Distance(player.position, posePosition);
                if (drift > giveUpDriftMeters)
                {
                    Log("[MetaRangeNetworkSpawnBridge] بازیکن از پوز دور شد (drift=" +
                        drift.ToString("F1") + "m) ⇒ دست از assert برداشته شد (حرکت کاربر)");
                    yield break;
                }

                if (drift > 0.05f)
                {
                    TryApplyPose(player, isNetworkPlayer);
                    reasserts++;
                }
            }

            if (logVerbose)
                Log("[MetaRangeNetworkSpawnBridge] پایان پنجرهٔ assert | تعداد=" + reasserts);
        }

        void Update()
        {
            // اگر پوز روی fallback آفلاین اعمال شد و بعداً local player شبکه ظاهر شد،
            // همان پوز یک‌بار روی آواتار شبکه اعمال می‌شود (بدون ساخت آواتار دوم).
            if (!hasPose || !applied || !appliedOfflineFallback || applyRoutineRunning) return;
            if (Time.unscaledTime < nextNetworkUpgradeCheckAt) return;
            nextNetworkUpgradeCheckAt = Time.unscaledTime + 0.35f;

            if (!MetaverseNetworkHooks.TryGetLocalPlayerDeep(out Transform netPlayer, out string netSrc) ||
                netPlayer == null) return;

            if (netPlayer == lastAppliedTarget)
            {
                appliedOfflineFallback = false;
                Log("[MetaRangeNetworkSpawnBridge] Avatar resolved = network local player / " + netPlayer.name +
                    " | source=" + netSrc + " | context=OfflineToNetwork(sameTransform)");
                return;
            }

            if (TryApplyPose(netPlayer, true))
            {
                Log("[MetaRangeNetworkSpawnBridge] Pose applied | player=" + netPlayer.name +
                    " | source=network local player (source=" + netSrc + ")" +
                    " | note=upgraded-from-offline-fallback | pos=" + posePosition +
                    " rot=" + poseRotation.eulerAngles);
                StartCoroutine(ReassertPose(netPlayer, true));
            }
        }

        /// <summary>اعمال دستی دوبارهٔ پوز (مثلاً دکمهٔ «برو به نقطهٔ ثبت‌شده»)</summary>
        public bool ReapplyNow()
        {
            if (!hasPose) return false;

            if (MetaverseNetworkHooks.TryGetLocalPlayerDeep(out Transform t, out string src) && t != null)
            {
                if (!TryApplyPose(t, true)) return false;
                LogResolution("ReapplyNow", "network local player", t, "source=" + src);
                Log("[MetaRangeNetworkSpawnBridge] Pose applied | player=" + t.name +
                    " | source=network local player (" + src + ")");
                return true;
            }

            // fallback آفلاین فقط وقتی Network_A در دسترس نیست؛ وقتی شبکه هست، انتظار ۵ ثانیه‌ای
            // در ApplyPoseWhenPlayerReady/WaitForLocalPlayerAndApply اعمال می‌شود.
            if (allowOfflineFallback && !MetaverseNetworkHooks.Available)
            {
                Transform f = TryGetOfflineAvatar(out string by, out string detail);
                if (f == null) return false;
                if (!TryApplyPose(f, false)) return false;
                LogResolution("ReapplyNow", by, f, detail + " | network unavailable");
                Log("[MetaRangeNetworkSpawnBridge] Pose applied | player=" + f.name +
                    " | source=" + by + " (" + detail + ")");
                return true;
            }
            return false;
        }

        /// <summary>ثبت دستی پوز (وقتی مختصات از جای دیگری می‌آید، مثلاً سرور شبکه)</summary>
        public void SetPoseExternal(Vector3 position, Quaternion rotation)
        {
            SetPose(position, rotation);
        }

        void Log(string msg)
        {
            if (logVerbose) Debug.Log(msg);
        }
    }
}