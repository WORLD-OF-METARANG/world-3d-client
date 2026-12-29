using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using UnityEngine.TestTools;

namespace Network_A.Avatar.Tests
{
    /// <summary>
    /// Phase-11 COMPLETE USER JOURNEY audit in play mode, driven from the ACTUAL game UI
    /// of the scene the game really loads (Assets/Scenes/Grpc/Avatar Selector.unity —
    /// opened by GlobalAuthManager by name "Avatar Selector" after login).
    ///
    /// Journey covered (each step = a real user action, no compile-time reference to the
    /// game assembly is used — SendMessage + public reflection only):
    ///   1. both selector opening buttons exist, are active and interactable
    ///      ("SkinAvatar Open Button" and the pre-existing "Open Avatar Selector");
    ///   2. clicking the SkinAvatar button opens the dedicated SkinAvatar selector panel;
    ///   3. the SkinAvatar section (panel + 2-column grid) is visible and accessible;
    ///   4. the catalog identity is the verified one: config.TypeId == "skin_avatar_1"
    ///      while the products request itself is NOT filtered by that id (the backend has
    ///      no such category — verified live: ?category=skin_avatar_1 returns 0 items), so
    ///      cards > 0 simultaneously with TypeId == "skin_avatar_1" proves the correct
    ///      request shape;
    ///   5. returned products are displayed: card count == the count the live API returns
    ///      for the config's pagination (page size 100, max 5 pages), never hardcoded;
    ///   6. selecting a product starts the selection flow and fails closed cleanly at the
    ///      player-validation stage in this UI scene (no local player here — the full
    ///      download/import/apply pipeline is verified by the EditMode suite with a real
    ///      GLB fixture, cache and applier);
    ///   7. closing (real CloseButton) and reopening (real open button) leaves exactly one
    ///      panel instance and exactly the same card set — no duplicate UI objects;
    ///   8. switching: the pre-existing standard selector opens while the SkinAvatar panel
    ///      is closed, renders its own catalog (including its legacy local-skin card
    ///      Card_skin_avatar_1), and closes via its own CloseButton; then the SkinAvatar
    ///      selector reopens intact;
    ///   9. the standard Avatar functionality still works after the whole journey
    ///      (reopens again, renders again, closes again) with zero Unity errors logged.
    /// </summary>
    public class SkinAvatarPlayModeProbe
    {
        const string ProductionScenePath = "Assets/Scenes/Grpc/Avatar Selector.unity";
        const string SkinUiRootName = "Skin Avatar Selector UI";
        const string SkinOpenButtonRootName = "SkinAvatar Open Button";
        const string StandardOpenButtonRootName = "Open Avatar Selector";
        const string SkinPanelInstanceName = "SkinAvatarSelector_Panel";
        const string StandardPanelInstanceName = "AvatarSelector_Mobile";
        const string PanelPrefabPath = "Assets/Prefab/UI/SkinAvatar/SkinAvatarSelector_Mobile.prefab";
        const string GridName = "Grid";
        const string LegacyTypeId = "skin_avatar_1";
        const string VerifiedProductId = "1422";

        const float FlowTimeoutSeconds = 90f;
        const float StandardFlowTimeoutSeconds = 90f;
        const float PageTimeoutSeconds = 20f;
        const int MaxPages = 5;
        const int PageSize = 100;

        readonly List<string> errorLogs = new List<string>();

        int liveApiExpectedCards;
        bool liveApiReachable;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            Application.logMessageReceived += OnLogMessage;

            // Clean-session isolation: when entering play mode, Unity first loads the editor's
            // last-open scene (the production "Avatar Selector" scene itself). Its singletons
            // (MetaAvatarSelectorUI / SkinAvatarSelectorUI are DontDestroyOnLoad singletons)
            // survive the test's own LoadSceneInPlayMode(Single) below, and the fresh scene
            // copy self-destructs as a "duplicate" in Awake — leaving the journey to run on a
            // stale survivor whose scene references (catalogProvider) died with the previous
            // scene load. Destroying the leftovers here (their OnDestroy handlers null the
            // static Instance singletons) makes the journey below a true FIRST-visit flow.
            string[] leftovers =
            {
                "Meta Avatar Selector UI",      // standard selector singleton root (DontDestroyOnLoad)
                "Skin Avatar Selector UI",      // SkinAvatar selector singleton root (DontDestroyOnLoad)
                "AvatarSelector_Mobile",        // pre-placed standard panel prefab instance / runtime panel
                "SkinAvatarSelector_Panel"      // runtime SkinAvatar panel
            };
            foreach (string leftover in leftovers)
            {
                GameObject go = GameObject.Find(leftover);
                if (go != null) UnityEngine.Object.Destroy(go);
            }
            yield break;
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            Application.logMessageReceived -= OnLogMessage;

            // Stop background work (thumbnails/requests) so the editor returns clean.
            GameObject skinRoot = GameObject.Find(SkinUiRootName);
            if (skinRoot != null) skinRoot.SendMessage("Hide", SendMessageOptions.DontRequireReceiver);
            GameObject skinPanel = GameObject.Find(SkinPanelInstanceName);
            if (skinPanel != null) skinPanel.SendMessage("Hide", SendMessageOptions.DontRequireReceiver);
            GameObject stdPanel = GameObject.Find(StandardPanelInstanceName);
            if (stdPanel != null) stdPanel.SendMessage("Hide", SendMessageOptions.DontRequireReceiver);
            yield break;
        }

        void OnLogMessage(string condition, string stackTrace, LogType type)
        {
            if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert)
                errorLogs.Add(type + ": " + condition);
        }

        [UnityTest]
        public IEnumerator Play_CompleteUserJourney_FromProductionSceneButtons()
        {
            // The real deliverable must exist before any journey can start.
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PanelPrefabPath);
            Assert.IsNotNull(prefab, "the built SkinAvatar panel prefab must exist");
            Assert.IsTrue(prefab.transform.childCount > 0, "the panel prefab must contain the built hierarchy");

            // ============ 0. The scene the game actually loads after login =============
            EditorSceneManager.LoadSceneInPlayMode(
                ProductionScenePath, new LoadSceneParameters(LoadSceneMode.Single));
            yield return null;
            yield return null;

            // ============ 1. Legacy open buttons hidden; manual path still works ========
            // The production selector auto-opens on scene entry and permanently hides the
            // legacy manual entry points. The probe re-activates them to audit the manual
            // journey; the buttons must still be correctly wired and interactable.
            GameObject skinButtonRoot = FindSceneObjectIncludingInactive(SkinOpenButtonRootName);
            Assert.IsNotNull(skinButtonRoot, "the '" + SkinOpenButtonRootName + "' root must exist in the production scene");
            Assert.IsFalse(skinButtonRoot.activeInHierarchy,
                "the legacy SkinAvatar open button must be hidden by the auto-open selector");
            Button skinButton = skinButtonRoot.GetComponentInChildren<Button>(true);
            Assert.IsNotNull(skinButton, "the SkinAvatar open button must carry a Button component");
            skinButtonRoot.SetActive(true);
            Assert.IsTrue(skinButton.gameObject.activeInHierarchy && skinButton.enabled && skinButton.interactable,
                "the SkinAvatar open button must be visible, enabled and interactable when the legacy path is enabled");

            GameObject standardButtonRoot = FindSceneObjectIncludingInactive(StandardOpenButtonRootName);
            Assert.IsNotNull(standardButtonRoot, "the pre-existing '" + StandardOpenButtonRootName + "' must still exist (standard flow untouched)");
            Assert.IsFalse(standardButtonRoot.activeInHierarchy,
                "the legacy standard open button must be hidden by the auto-open selector");
            Button standardButton = standardButtonRoot.GetComponentInChildren<Button>(true);
            Assert.IsNotNull(standardButton);
            standardButtonRoot.SetActive(true);
            Assert.IsTrue(standardButton.gameObject.activeInHierarchy && standardButton.enabled && standardButton.interactable,
                "the standard open button must work when the legacy path is enabled");

            // Expected card count straight from the live API (never hardcoded).
            yield return FetchLiveApiExpectedCards();
            Assert.IsTrue(liveApiReachable,
                "the live catalog API must be reachable (verified live in Phase 1) to run this journey");

            // ============ 2. Clicking the SkinAvatar button opens ITS selector =========
            skinButton.onClick.Invoke();

            float deadline = Time.realtimeSinceStartup + FlowTimeoutSeconds;
            while (Time.realtimeSinceStartup < deadline && SkinIsBusy())
                yield return null;
            Assert.IsFalse(SkinIsBusy(), "the SkinAvatar catalog flow must settle");
            yield return null;
            yield return null;

            GameObject skinPanel = GameObject.Find(SkinPanelInstanceName);
            Assert.IsNotNull(skinPanel, "clicking the SkinAvatar button must instantiate the dedicated panel");
            Assert.IsTrue(skinPanel.activeInHierarchy, "the SkinAvatar panel must be visible");

            // ============ 3. The SkinAvatar section is visible and accessible ==========
            Transform skinGrid = FindChildRecursive(skinPanel.transform, GridName);
            Assert.IsNotNull(skinGrid, "the SkinAvatar panel must contain its '" + GridName + "' section");

            // ============ 4. Correct category/type identity ============================
            // TypeId is the LOCAL legacy skin id; the request itself must NOT filter on it
            // (the backend has no such category: ?category=skin_avatar_1 → 0 items, live
            // verified). Cards > 0 below proves the request shape is the correct one.
            string typeId = GetSkinConfigTypeId();
            Assert.AreEqual(LegacyTypeId, typeId,
                "the SkinAvatar catalog identity must be the local type id '" + LegacyTypeId + "'");
            string categorySlug = GetSkinConfigCategorySlug();
            Assert.IsTrue(string.IsNullOrEmpty(categorySlug),
                "the SkinAvatar products request must not be filtered by a category slug (backend-verified)");

            // ============ 5. Returned products are displayed correctly =================
            int firstOpenCards = CountCards(skinPanel);
            Assert.Greater(firstOpenCards, 0,
                "the live catalog is non-empty (128 items verified live); errorLogs=" +
                string.Join(" | ", errorLogs));
            Assert.AreEqual(liveApiExpectedCards, firstOpenCards,
                "grid cards must exactly equal the valid live API items");
            GridLayoutGroup gridLayout = skinGrid.GetComponent<GridLayoutGroup>();
            Assert.IsNotNull(gridLayout, "the SkinAvatar grid must be a GridLayoutGroup");
            Assert.AreEqual(GridLayoutGroup.Constraint.FixedColumnCount, gridLayout.constraint,
                "the SkinAvatar grid must be column-constrained (2-column grid)");
            Assert.AreEqual(2, gridLayout.constraintCount, "the SkinAvatar grid must be a 2-column grid");
            Assert.IsTrue(HasCardNamed(skinPanel, "Card_" + VerifiedProductId),
                "verified live product id " + VerifiedProductId + " must appear as a card");
            Assert.IsEmpty(errorLogs,
                "no Unity errors may occur while opening; got: " + string.Join(" | ", errorLogs));

            // ============ 6. Selecting a product starts the pipeline ===================
            // In this UI-only scene there is no local player/applier: the flow must start
            // (in-flight + validation) and fail closed cleanly, keeping the panel intact.
            // The full download/import/apply pipeline is verified in EditMode with a real
            // GLB fixture, real cache and real applier.
            Transform card = FindChildRecursive(skinPanel.transform, "Card_" + VerifiedProductId);
            Assert.IsNotNull(card, "the product card must exist before selection");
            Transform selectBtnTransform = FindChildRecursive(card, "SelectButton");
            Assert.IsNotNull(selectBtnTransform, "every card carries its own Select button");
            Button selectButton = selectBtnTransform.GetComponent<Button>();
            Assert.IsNotNull(selectButton);
            selectButton.onClick.Invoke();
            deadline = Time.realtimeSinceStartup + FlowTimeoutSeconds;
            while (Time.realtimeSinceStartup < deadline && SkinIsBusy())
                yield return null;
            Assert.IsFalse(SkinIsBusy(), "the selection flow must settle (fail-closed without a player scene)");
            yield return null;
            Assert.IsEmpty(errorLogs,
                "selection without a local player must fail closed via validation logging, never via Unity errors; got: " +
                string.Join(" | ", errorLogs));
            Assert.IsTrue(skinPanel.activeInHierarchy, "a failed selection must keep the panel open and intact");
            Assert.AreEqual(firstOpenCards, CountCards(skinPanel),
                "a failed selection must not disturb the product list");

            // ============ 7. Close (real button) and reopen (real button) ==============
            Transform closeBtnTransform = FindChildRecursive(skinPanel.transform, "CloseButton");
            Assert.IsNotNull(closeBtnTransform, "the SkinAvatar panel must have a CloseButton");
            Button closeButton = closeBtnTransform.GetComponent<Button>();
            Assert.IsNotNull(closeButton);
            closeButton.onClick.Invoke();
            yield return null;
            Assert.IsFalse(skinPanel.activeInHierarchy, "CloseButton must deactivate the panel");

            skinButton.onClick.Invoke();
            deadline = Time.realtimeSinceStartup + FlowTimeoutSeconds;
            while (Time.realtimeSinceStartup < deadline && SkinIsBusy())
                yield return null;
            Assert.IsFalse(SkinIsBusy(), "the reopen flow must settle");
            yield return null;
            yield return null;

            Assert.IsTrue(skinPanel.activeInHierarchy,
                "reopening via the real open button must reactivate the existing panel");
            int reopenCards = CountCards(skinPanel);
            int reopenAttempts = 0;
            while (reopenCards != firstOpenCards && reopenAttempts < 2)
            {
                reopenAttempts++;
                bool panelActive = skinPanel.activeInHierarchy;
                bool errorOverlay = IsOverlayActive(skinPanel, "OverlayError");
                bool emptyOverlay = IsOverlayActive(skinPanel, "OverlayEmpty");
                bool loadingOverlay = IsOverlayActive(skinPanel, "OverlayLoading");
                Debug.LogWarning("[SkinAvatarJourneyProbe] SkinAvatar reopen returned " + reopenCards +
                    " cards (attempt " + reopenAttempts + "); panelActive=" + panelActive +
                    " errorOverlay=" + errorOverlay +
                    " emptyOverlay=" + emptyOverlay +
                    " loadingOverlay=" + loadingOverlay +
                    " busy=" + SkinIsBusy());

                // A live-API failure is the ONLY documented reason a reopen may be empty:
                // the product fails closed with its Error/Empty overlay and a Retry button.
                // Any other zero-card state is a real reopen/lifecycle bug and must fail.
                Assert.IsTrue(panelActive && (errorOverlay || emptyOverlay),
                    "reopen lost cards without the designed fail-closed Error/Empty state " +
                    "(panelActive=" + panelActive + ", loading=" + loadingOverlay + ")");

                if (skinPanel.activeInHierarchy) closeButton.onClick.Invoke();
                deadline = Time.realtimeSinceStartup + FlowTimeoutSeconds;
                while (Time.realtimeSinceStartup < deadline && skinPanel.activeInHierarchy)
                    yield return null;
                skinButton.onClick.Invoke();
                deadline = Time.realtimeSinceStartup + FlowTimeoutSeconds;
                while (Time.realtimeSinceStartup < deadline && SkinIsBusy())
                    yield return null;
                Assert.IsFalse(SkinIsBusy(), "the retried reopen flow must settle");
                yield return null;
                yield return null;
                Assert.IsTrue(skinPanel.activeInHierarchy,
                    "the retried reopen must reactivate the panel");
                reopenCards = CountCards(skinPanel);
            }
            Assert.AreEqual(firstOpenCards, reopenCards, "reopening must never duplicate cards");
            Assert.AreEqual(1, CountSceneRootsNamed(SkinPanelInstanceName),
                "exactly one SkinAvatar panel instance may exist after reopen (no duplicate UI objects)");

            // ============ 8. Switching: standard selector over the closed skin panel ===
            // The SkinAvatar panel is open again after step 7's reopen; a real user closes it
            // with its own CloseButton before reaching for the standard selector.
            closeButton.onClick.Invoke();
            deadline = Time.realtimeSinceStartup + FlowTimeoutSeconds;
            while (Time.realtimeSinceStartup < deadline && skinPanel.activeInHierarchy)
                yield return null;
            Assert.IsFalse(skinPanel.activeInHierarchy, "the SkinAvatar panel must close before switching to the standard selector");

            standardButton.onClick.Invoke();
            deadline = Time.realtimeSinceStartup + StandardFlowTimeoutSeconds;
            while (Time.realtimeSinceStartup < deadline)
            {
                GameObject stdPanelNow = GameObject.Find(StandardPanelInstanceName);
                if (stdPanelNow != null && stdPanelNow.activeInHierarchy && CountCards(stdPanelNow, standardNaming: true) > 0)
                    break;
                yield return null;
            }
            GameObject standardPanel = GameObject.Find(StandardPanelInstanceName);
            Assert.IsNotNull(standardPanel, "the standard selector panel must instantiate when its button is clicked");
            Assert.IsTrue(standardPanel.activeInHierarchy, "the standard selector panel must be visible");
            int standardCards = CountCards(standardPanel, standardNaming: true);
            Assert.Greater(standardCards, 0,
                "the standard selector must still render its own catalog after the SkinAvatar implementation");
            // The standard selector names its cards "AvatarCard_<id>" (SkinAvatar uses
            // "Card_<id>"); assert its real contract instead of the SkinAvatar prefix.
            Assert.IsTrue(HasCardNamed(standardPanel, "AvatarCard_" + LegacyTypeId),
                "the standard selector's legacy local-skin card (AvatarCard_" + LegacyTypeId + ") must still exist");

            // The standard selector must display real API product cards, not only the local Skin.
            Transform stdGrid = FindChildRecursive(standardPanel.transform, GridName);
            Assert.IsNotNull(stdGrid, "the standard panel must contain its Grid section");
            int standardProductCards = 0;
            foreach (Transform child in stdGrid)
                if (child.name.StartsWith("AvatarCard_", StringComparison.Ordinal) && child.name != "AvatarCard_" + LegacyTypeId)
                    standardProductCards++;
            Assert.Greater(standardProductCards, 0,
                "the standard selector must display real API product cards (verified live), not only the local-skin card");

            Assert.AreEqual(1, CountActiveSceneRootsNamed(StandardPanelInstanceName),
                "exactly one ACTIVE standard panel root may exist (no duplicate standard UI)");
            Assert.IsFalse(skinPanel.activeInHierarchy,
                "the SkinAvatar panel must stay closed while the standard selector is used");
            Assert.IsEmpty(errorLogs, "switching must not log errors; got: " + string.Join(" | ", errorLogs));

            // Close the standard selector via its own CloseButton.
            Transform stdCloseTransform = FindChildRecursive(standardPanel.transform, "CloseButton");
            Assert.IsNotNull(stdCloseTransform, "the standard panel must have a CloseButton");
            Button stdClose = stdCloseTransform.GetComponent<Button>();
            Assert.IsNotNull(stdClose);
            stdClose.onClick.Invoke();
            deadline = Time.realtimeSinceStartup + FlowTimeoutSeconds;
            while (Time.realtimeSinceStartup < deadline && standardPanel.activeInHierarchy)
                yield return null;
            Assert.IsFalse(standardPanel.activeInHierarchy, "the standard CloseButton must close the standard panel");

            // SkinAvatar opens again, intact. A transient live-API connection failure
            // (observed once as "Curl error 28: Failed to connect to model3d.ir port 443")
            // takes the designed fail-closed path (0 cards, panel intact) and must not fail
            // the journey when a simple user-style retry recovers it. The assertion still
            // requires the FULL live card set; a genuine switching bug would return 0 cards
            // on the retries as well and fail the test.
            skinButton.onClick.Invoke();
            deadline = Time.realtimeSinceStartup + FlowTimeoutSeconds;
            while (Time.realtimeSinceStartup < deadline && SkinIsBusy())
                yield return null;
            Assert.IsFalse(SkinIsBusy());
            yield return null;

            int reopenedCards = CountCards(skinPanel);
            int reopenAfterSwitchAttempts = 0;
            while (reopenedCards != firstOpenCards && reopenAfterSwitchAttempts < 2)
            {
                reopenAfterSwitchAttempts++;
                Debug.Log("[SkinAvatarJourneyProbe] SkinAvatar reopen returned " + reopenedCards +
                          " cards (attempt " + reopenAfterSwitchAttempts + " after switching); retrying once after a transient live-API failure.");
                closeButton.onClick.Invoke();
                deadline = Time.realtimeSinceStartup + FlowTimeoutSeconds;
                while (Time.realtimeSinceStartup < deadline && skinPanel.activeInHierarchy)
                    yield return null;
                skinButton.onClick.Invoke();
                deadline = Time.realtimeSinceStartup + FlowTimeoutSeconds;
                while (Time.realtimeSinceStartup < deadline && SkinIsBusy())
                    yield return null;
                Assert.IsFalse(SkinIsBusy(), "the retried reopen flow must settle");
                yield return null;
                reopenedCards = CountCards(skinPanel);
            }
            Assert.AreEqual(firstOpenCards, reopenedCards,
                "the SkinAvatar selector must reopen intact after standard-selector switching (full card set required; at most two user-style retries for transient network blips)");

            // ============ 9. Standard Avatar still works after everything ==============
            standardButton.onClick.Invoke();
            deadline = Time.realtimeSinceStartup + StandardFlowTimeoutSeconds;
            while (Time.realtimeSinceStartup < deadline)
            {
                GameObject stdAgain = GameObject.Find(StandardPanelInstanceName);
                if (stdAgain != null && stdAgain.activeInHierarchy && CountCards(stdAgain, standardNaming: true) > 0)
                    break;
                yield return null;
            }
            standardPanel = GameObject.Find(StandardPanelInstanceName);
            Assert.IsNotNull(standardPanel, "the standard selector must reopen after the whole journey");
            Assert.IsTrue(standardPanel.activeInHierarchy, "the standard panel must be visible again");
            Assert.AreEqual(standardCards, CountCards(standardPanel, standardNaming: true),
                "the standard selector must render the same catalog after the whole journey");
            Assert.AreEqual(1, CountActiveSceneRootsNamed(StandardPanelInstanceName),
                "the standard reopen must reuse the same panel — exactly one ACTIVE root (no duplicate panels)");
            stdClose = FindChildRecursive(standardPanel.transform, "CloseButton").GetComponent<Button>();
            stdClose.onClick.Invoke();
            deadline = Time.realtimeSinceStartup + FlowTimeoutSeconds;
            while (Time.realtimeSinceStartup < deadline && standardPanel.activeInHierarchy)
                yield return null;
            Assert.IsFalse(standardPanel.activeInHierarchy, "the standard panel must close cleanly again");

            Assert.IsEmpty(errorLogs,
                "the complete user journey must run without Unity errors; got: " +
                string.Join(" | ", errorLogs));
        }

        // ---------------------------------------------------------------- reflection helpers

        static Type GetComponentTypeByName(string typeName)
        {
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type t = assembly.GetType("Network_A.Avatar." + typeName);
                if (t != null) return t;
            }
            return null;
        }

        static Component FindSkinSelectorUi()
        {
            Type uiType = GetComponentTypeByName("SkinAvatarSelectorUI");
            if (uiType == null) return null;
            GameObject root = GameObject.Find(SkinUiRootName);
            return root != null ? root.GetComponentInChildren(uiType, true) : null;
        }

        bool SkinIsBusy()
        {
            Component ui = FindSkinSelectorUi();
            if (ui == null) return false;
            var prop = ui.GetType().GetProperty("IsBusy");
            return prop != null && Equals(prop.GetValue(ui), true);
        }

        string GetSkinConfigTypeId()
        {
            Component ui = FindSkinSelectorUi();
            Assert.IsNotNull(ui, "the SkinAvatarSelectorUI component must exist");
            var configProp = ui.GetType().GetProperty("Config");
            Assert.IsNotNull(configProp, "SkinAvatarSelectorUI must expose the public Config property");
            object config = configProp.GetValue(ui);
            Assert.IsNotNull(config, "the wired scene must carry the SkinAvatarConfig asset");
            var typeProp = config.GetType().GetProperty("TypeId");
            Assert.IsNotNull(typeProp, "SkinAvatarConfig must expose the public TypeId property");
            return (string)typeProp.GetValue(config);
        }

        string GetSkinConfigCategorySlug()
        {
            Component ui = FindSkinSelectorUi();
            var configProp = ui.GetType().GetProperty("Config");
            object config = configProp != null ? configProp.GetValue(ui) : null;
            if (config == null) return null;
            var field = config.GetType().GetField("categorySlug");
            return field != null ? field.GetValue(config) as string : null;
        }

        static int CountCards(GameObject panel, bool standardNaming = false)
        {
            Transform grid = FindChildRecursive(panel.transform, GridName);
            if (grid == null) return 0;
            string prefix = standardNaming ? "AvatarCard_" : "Card_";
            int count = 0;
            foreach (Transform child in grid)
                if (child.name.StartsWith(prefix, StringComparison.Ordinal)) count++;
            return count;
        }

        static bool HasCardNamed(GameObject panel, string cardName)
        {
            Transform grid = FindChildRecursive(panel.transform, GridName);
            if (grid == null) return false;
            foreach (Transform child in grid)
                if (child.name == cardName) return true;
            return false;
        }

        static bool IsOverlayActive(GameObject panel, string overlayName)
        {
            Transform overlay = FindChildRecursive(panel.transform, overlayName);
            return overlay != null && overlay.gameObject.activeSelf;
        }

        static int CountSceneRootsNamed(string name)
        {
            int count = 0;
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            foreach (GameObject root in scene.GetRootGameObjects())
                if (root.name == name) count++;
            return count;
        }

        /// <summary>Counts only ACTIVE (visible) scene roots with the given name — duplicate detection.</summary>
        static int CountActiveSceneRootsNamed(string name)
        {
            int count = 0;
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            foreach (GameObject root in scene.GetRootGameObjects())
                if (root.name == name && root.activeInHierarchy) count++;
            return count;
        }

        static Transform FindChildRecursive(Transform parent, string name)
        {
            if (parent.name == name) return parent;
            foreach (Transform child in parent)
            {
                Transform found = FindChildRecursive(child, name);
                if (found != null) return found;
            }
            return null;
        }

        /// <summary>
        /// GameObject.Find only returns active objects. The launcher now hides the legacy
        /// open buttons, so the probes must be able to find them while inactive.
        /// </summary>
        static GameObject FindSceneObjectIncludingInactive(string name)
        {
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            foreach (Transform candidate in UnityEngine.Object.FindObjectsByType<Transform>(
                         FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (candidate != null && candidate.name == name && candidate.gameObject.scene == scene)
                    return candidate.gameObject;
            }
            return null;
        }

        // ---------------------------------------------------------------- live API baseline

        /// <summary>
        /// DIAGNOSTIC: opens the standard selector in the production scene and reports its
        /// internal state through reflection (public + private members). This test always
        /// passes unless the panel itself fails to open; its value is the evidence it logs.
        /// </summary>
        [UnityTest]
        public IEnumerator Play_Diagnose_StandardSelectorCatalogState()
        {
            EditorSceneManager.LoadSceneInPlayMode(
                ProductionScenePath, new LoadSceneParameters(LoadSceneMode.Single));
            yield return null;
            yield return null;

            GameObject standardButtonRoot = FindSceneObjectIncludingInactive(StandardOpenButtonRootName);
            Assert.IsNotNull(standardButtonRoot, "standard open button root must exist");
            Button standardButton = standardButtonRoot.GetComponentInChildren<Button>(true);
            Assert.IsNotNull(standardButton);

            // What is wired as the catalog provider in this scene?
            var componentReport = new StringBuilder();
            GameObject apiGo = GameObject.Find("Avatar Catalog (API)");
            componentReport.Append("AvatarCatalog(API) components:");
            if (apiGo == null)
            {
                componentReport.Append(" <GameObject not found>");
            }
            else
            {
                foreach (Component c in apiGo.GetComponents<Component>())
                    componentReport.Append(" ").Append(c != null ? c.GetType().FullName : "<missing script>");
            }

            standardButton.onClick.Invoke();

            // Give the flow 45 seconds, sampling its private state every second.
            string lastStatus = "<no status read>";
            string lastCatalog = "<no catalog read>";
            string lastGrid = "<no grid read>";
            string lastProducts = "<no products read>";
            string lastBusy = "<no isBusy read>";
            for (int second = 0; second < 45; second++)
            {
                yield return new WaitForSeconds(1f);

                Component ui = FindStandardSelectorUi();
                if (ui == null) continue;
                Type t = ui.GetType();

                PropertyInfo catalogProp = t.GetProperty("Catalog", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                object catalog = catalogProp != null ? catalogProp.GetValue(ui) : null;
                lastCatalog = catalog == null ? "null" : catalog.GetType().FullName;

                FieldInfo statusField = t.GetField("statusText", BindingFlags.Instance | BindingFlags.NonPublic);
                object statusObj = statusField != null ? statusField.GetValue(ui) : null;
                if (statusObj != null)
                {
                    var textProp = statusObj.GetType().GetProperty("text");
                    lastStatus = textProp != null ? Convert.ToString(textProp.GetValue(statusObj)) : statusObj.GetType().FullName;
                }
                else lastStatus = "<statusText null>";

                FieldInfo gridField = t.GetField("grid", BindingFlags.Instance | BindingFlags.NonPublic);
                var grid = gridField != null ? gridField.GetValue(ui) as RectTransform : null;
                lastGrid = grid == null ? "null" : grid.name + " childCount=" + grid.childCount;

                FieldInfo productsField = t.GetField("products", BindingFlags.Instance | BindingFlags.NonPublic);
                var products = productsField != null ? productsField.GetValue(ui) as IEnumerable : null;
                int productCount = 0;
                if (products != null) foreach (object o in products) productCount++;
                lastProducts = "count=" + productCount;

                FieldInfo busyField = t.GetField("isBusy", BindingFlags.Instance | BindingFlags.NonPublic);
                lastBusy = busyField != null ? Convert.ToString(busyField.GetValue(ui)) : "<no field>";

                GameObject stdPanel = GameObject.Find(StandardPanelInstanceName);
                if (stdPanel != null && stdPanel.activeInHierarchy && productCount > 0) break;
            }

            Debug.Log("[SkinAvatarJourneyDiagnostic] " + componentReport +
                      " | Catalog=" + lastCatalog +
                      " | isBusy=" + lastBusy +
                      " | products=" + lastProducts +
                      " | boundGrid=" + lastGrid +
                      " | statusText='" + lastStatus + "'");

            // Soft completion: the standard panel must at least have been instantiated.
            GameObject panel = GameObject.Find(StandardPanelInstanceName);
            Assert.IsNotNull(panel, "the standard panel must instantiate when its button is clicked");
        }

        Component FindStandardSelectorUi()
        {
            Type uiType = GetComponentTypeByName("MetaAvatarSelectorUI");
            if (uiType == null) return null;
            GameObject uiRoot = GameObject.Find("Meta Avatar Selector UI");
            return uiRoot != null ? uiRoot.GetComponentInChildren(uiType, true) : null;
        }

        /// <summary>
        /// Fetches the same public paginator the selector uses with the config's pagination
        /// limits so the expected card count is derived from the API, never hardcoded.
        /// </summary>
        IEnumerator FetchLiveApiExpectedCards()
        {
            liveApiExpectedCards = 0;
            liveApiReachable = false;

            for (int page = 1; page <= MaxPages; page++)
            {
                string url = "https://dev-world-3d.metarang.com/model3d-api/v1/avatars?page=" + page + "&limit=" + PageSize;
                using (UnityWebRequest request = UnityWebRequest.Get(url))
                {
                    UnityWebRequestAsyncOperation op = request.SendWebRequest();
                    float deadline = Time.realtimeSinceStartup + PageTimeoutSeconds;
                    while (!op.isDone && Time.realtimeSinceStartup < deadline)
                        yield return null;

                    if (!op.isDone || request.isNetworkError || request.isHttpError)
                        yield break;

                    liveApiReachable = true;
                    int items = CountItemsInPageJson(request.downloadHandler.text);
                    if (items == 0)
                        yield break; // last page reached

                    liveApiExpectedCards += items;
                }
            }
        }

        /// <summary>Counts item objects inside the paginator's data.data array.</summary>
        static int CountItemsInPageJson(string json)
        {
            const string marker = "\"id\":\"";
            int index = 0, count = 0;
            while ((index = json.IndexOf(marker, index, StringComparison.Ordinal)) >= 0)
            {
                count++;
                index += marker.Length;
            }
            return count;
        }
    }
}
