using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Network_A.Auth;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;
using Debug = UnityEngine.Debug;

namespace Network_A.Avatar.Editor
{
    /// <summary>
    /// MANUAL EXECUTION support for the production Avatar E2E phases that cannot be faked:
    ///   Phase 1 — real authenticated login → Avatar Selector transition (real token).
    ///   Phase 5 — selected avatar applied to the ACTUAL local player in the real Lobby scene.
    ///   Phase 6 — TWO independent authenticated clients (multiplayer identity sync).
    ///
    /// It is a pure OBSERVER: it never drives, mocks or bypasses the production flow.
    ///   • Evidence capture starts automatically on play-mode enter and records every log
    ///     line matching the avatar/auth/multiplayer keywords (plus ALL Unity errors) into
    ///     Library/AvatarManualE2E_evidence.txt with timestamps.
    ///   • "Dump Production Avatar State Now" writes a structured snapshot (auth state,
    ///     Meta3D token presence, selector singletons, SkinAvatarConfig, the local player's
    ///     applier/net-sync/persistence, missing scripts) into the same evidence file.
    ///   • "Write Two-Client Checklist" embeds the manual test matrix into the evidence
    ///     file so the executed run and its evidence live in one artifact.
    ///
    /// Invoke the runner: Unity -batchmode -projectPath ... -executeMethod
    /// Network_A.Avatar.Editor.AvatarProductionManualRunner.RunAllPrechecks -quit
    /// </summary>
    [InitializeOnLoad]
    public static class AvatarProductionManualRunner
    {
        const string EvidencePath = "Library/AvatarManualE2E_evidence.txt";

        static readonly string[] CaptureKeywords =
        {
            "GLOBAL_AUTH", "GlobalAuthManager", "LoginReady", "Login ",
            "Meta3dAvatarTokenProvider", "MetaAvatarAuthHook", "Meta3D token",
            "SkinAvatarSelector", "MetaAvatarSelector", "AvatarSelectFlow", "AvatarSelectManager",
            "SkinAvatarApplyFlow", "AvatarIssue23", "MetaAvatarApplier", "MetaAvatarNetSync",
            "SelectedProductId", "CommitSelectedProductId", "player_state", "PlayerState",
            "Applied runtime visual", "Applied avatarId", "Downloaded and validated",
            "[SkinAvatar]", "[Meta3d]", "[AvatarIssue23]", "SetAvatarId", "AvatarApplied"
        };

        static bool capturing;

        static AvatarProductionManualRunner()
        {
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
        }

        static void OnPlayModeStateChanged(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.EnteredPlayMode)
            {
                StartCapture();
            }
            else if (state == PlayModeStateChange.ExitingPlayMode)
            {
                Append("=== PLAY MODE EXITED ===");
                StopCapture();
            }
        }

        // ------------------------------------------------------------------ menu

        [MenuItem("Tools/Meta/Avatar/Production Manual Runner/Start Evidence Capture", false, 0)]
        public static void StartCapture()
        {
            if (capturing) return;
            Application.logMessageReceived += OnLogMessage;
            capturing = true;
            Append("=== EVIDENCE CAPTURE STARTED (" + DateTime.UtcNow.ToString("o") + ") ===");
            Debug.Log("[AvatarManualRunner] Evidence capture started → " + EvidencePath);
        }

        [MenuItem("Tools/Meta/Avatar/Production Manual Runner/Stop Evidence Capture", false, 1)]
        public static void StopCapture()
        {
            if (!capturing) return;
            Application.logMessageReceived -= OnLogMessage;
            capturing = false;
            Append("=== EVIDENCE CAPTURE STOPPED (" + DateTime.UtcNow.ToString("o") + ") ===");
        }

        [MenuItem("Tools/Meta/Avatar/Production Manual Runner/Dump Production Avatar State Now", false, 20)]
        public static void DumpStateNow()
        {
            string report = BuildStateDump();
            Append(report);
            Debug.Log(report);
        }

        [MenuItem("Tools/Meta/Avatar/Production Manual Runner/Write Two-Client Checklist To Evidence File", false, 21)]
        public static void WriteChecklist()
        {
            Append(TwoClientChecklist);
            Debug.Log("[AvatarManualRunner] Two-client checklist appended to " + EvidencePath);
        }

        [MenuItem("Tools/Meta/Avatar/Production Manual Runner/Open Evidence File", false, 50)]
        public static void OpenEvidence()
        {
            if (File.Exists(EvidencePath))
                System.Diagnostics.Process.Start("notepad.exe", Path.GetFullPath(EvidencePath));
            else
                Debug.LogWarning("[AvatarManualRunner] No evidence file yet: " + EvidencePath);
        }

        /// <summary>Batch entry point: state dump + missing-reference precheck, no play mode.</summary>
        public static void RunAllPrechecks()
        {
            string report = BuildStateDump();
            report += "\n" + TwoClientChecklist;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(EvidencePath)));
            File.AppendAllText(Path.GetFullPath(EvidencePath), report + Environment.NewLine);
            Debug.Log("[AvatarManualRunner] prechecks written to " + EvidencePath + "\n" + report);
        }

        // ------------------------------------------------------------------ capture

        static void OnLogMessage(string condition, string stackTrace, LogType type)
        {
            bool isError = type == LogType.Error || type == LogType.Exception || type == LogType.Assert;
            if (!isError)
            {
                bool match = false;
                for (int i = 0; i < CaptureKeywords.Length && !match; i++)
                    match = condition.IndexOf(CaptureKeywords[i], StringComparison.OrdinalIgnoreCase) >= 0;
                if (!match) return;
            }

            string prefix = type == LogType.Log ? "LOG" : type.ToString().ToUpperInvariant();
            Append(DateTime.UtcNow.ToString("HH:mm:ss.fff") + " [" + prefix + "] " + condition);
        }

        // ------------------------------------------------------------------ state dump

        static string BuildStateDump()
        {
            var sb = new StringBuilder();
            sb.AppendLine();
            sb.AppendLine("=== AVATAR PRODUCTION STATE DUMP (" + DateTime.UtcNow.ToString("o") + ") ===");

            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                Scene scene = SceneManager.GetSceneAt(i);
                sb.AppendLine("SCENE[" + i + "]: " + scene.name + " (" + scene.path + ") loaded=" + scene.isLoaded);
            }

            // ---- Phase 1: authentication -------------------------------------------
            sb.AppendLine("AUTH: state=" + GlobalAuthManager.CurrentAuthState);
            GlobalAuthManager manager = GlobalAuthManager.Instance;
            if (manager != null)
            {
                sb.AppendLine("AUTH: isLogin=" + manager.isLogin +
                              " | hasUser=" + (manager.CurrentUser != null));
                if (manager.CurrentUser != null)
                {
                    sb.AppendLine("AUTH: userId=" + TryMember(manager.CurrentUser, "id") +
                                  " | username=" + TryMember(manager.CurrentUser, "emailOrUsername"));
                }
            }
            else sb.AppendLine("AUTH: GlobalAuthManager.Instance NOT PRESENT");

            string access = SecureTokenStorage.GetAccessToken();
            string refresh = SecureTokenStorage.GetRefreshToken();
            sb.AppendLine("AUTH: accessTokenPresent=" + !string.IsNullOrEmpty(access) +
                          (string.IsNullOrEmpty(access) ? "" : " (len=" + access.Length + ")") +
                          " | refreshTokenPresent=" + !string.IsNullOrEmpty(refresh));

            // ---- Phase 1: Meta3D token handoff (known stub) --------------------------
            Meta3dAvatarTokenProvider provider = Meta3dAvatarTokenProvider.Instance;
            if (provider != null)
            {
                string token;
                bool tokenPresent = provider.TryGetToken(out token) && !string.IsNullOrEmpty(token);
                sb.AppendLine("META3D TOKEN: provider present | tokenPresent=" + tokenPresent +
                              (tokenPresent ? " (len=" + token.Length + ")" : "") +
                              "   ← token is optional; the Meta3D API is public and anonymous access is supported");
            }
            else sb.AppendLine("META3D TOKEN: provider NOT PRESENT in this scene");

            // ---- duplicate selector instances ----------------------------------------
            sb.AppendLine("SELECTORS: MetaAvatarSelectorUI roots=" + CountRootsContaining("Meta Avatar Selector UI") +
                          " | SkinAvatarSelectorUI roots=" + CountRootsContaining("Skin Avatar Selector UI") +
                          " | standard panel instances=" + CountRootsEqual("AvatarSelector_Mobile") +
                          " (active=" + CountActiveRootsEqual("AvatarSelector_Mobile") + ")" +
                          " | skin panel instances=" + CountRootsEqual("SkinAvatarSelector_Panel") +
                          " (active=" + CountActiveRootsEqual("SkinAvatarSelector_Panel") + ")");

            // ---- configuration ---------------------------------------------------------
            SkinAvatarConfig config = SkinAvatarConfig.Resolve();
            sb.AppendLine("CONFIG: typeId=" + config.TypeId +
                          " | baseUrl=" + config.baseUrl +
                          " | categorySlug='" + config.categorySlug + "'" +
                          " | pageSize=" + config.catalogPageSize +
                          " | maxPages=" + config.catalogMaxPages +
                          " | cacheFolder=" + config.CacheFolderName +
                          " | downloadTimeout=" + config.downloadTimeoutSeconds + "s");

            // ---- local player + applier + net sync (Phase 5) ----------------------------
            GameObject player = FindLocalPlayer();
            if (player == null)
            {
                sb.AppendLine("LOCAL PLAYER: none (players spawn at runtime — dump again after join)");
            }
            else
            {
                sb.AppendLine("LOCAL PLAYER: root='" + player.name + "'");
                MetaAvatarApplier applier = player.GetComponentInChildren<MetaAvatarApplier>(true);
                if (applier != null)
                {
                    sb.AppendLine("APPLIER: present | IsLocalPlayer=" + applier.IsLocalPlayer +
                                  " | CurrentAvatarId=" + applier.CurrentAvatarId);
                    Transform visualRoot = applier.VisualRoot != null ? applier.VisualRoot : player.transform.Find("Visual");
                    if (visualRoot != null)
                    {
                        for (int i = 0; i < visualRoot.childCount; i++)
                        {
                            Transform child = visualRoot.GetChild(i);
                            sb.AppendLine("APPLIER: Visual child '" + child.name + "' active=" + child.gameObject.activeSelf);
                        }
                    }
                }
                else sb.AppendLine("APPLIER: MISSING on local player");

                MetaAvatarNetSync netSync = player.GetComponentInChildren<MetaAvatarNetSync>(true);
                if (netSync != null)
                {
                    sb.AppendLine("NETSYNC: SelectedProductId='" + netSync.SelectedProductId +
                                  "' | SelectedProductRevision='" + netSync.SelectedProductRevision + "'");
                }
                else sb.AppendLine("NETSYNC: MISSING on local player");
            }
            sb.AppendLine("PERSISTENCE: Meta3d_LastAvatarId=" +
                          (PlayerPrefs.HasKey("Meta3d_LastAvatarId")
                              ? "'" + PlayerPrefs.GetString("Meta3d_LastAvatarId") + "'"
                              : "<missing>"));

            // ---- missing serialized references (missing scripts) ------------------------
            int missing = 0;
            var missingList = new StringBuilder();
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                Scene scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded) continue;
                foreach (GameObject root in scene.GetRootGameObjects())
                    ScanMissingScripts(root.transform, scene.name, missingList, ref missing);
            }
            sb.AppendLine("MISSING SCRIPTS in loaded scenes: " + missing);
            if (missing > 0) sb.AppendLine(missingList.ToString());

            sb.AppendLine("=== STATE DUMP END ===");
            return sb.ToString();
        }

        static void ScanMissingScripts(Transform node, string sceneName, StringBuilder list, ref int count)
        {
            foreach (Component component in node.GetComponents<Component>())
            {
                if (component == null)
                {
                    count++;
                    list.AppendLine("  MISSING SCRIPT: " + sceneName + "/" + node.name +
                                    " (parent chain: " + ParentChain(node) + ")");
                }
            }
            foreach (Transform child in node)
                ScanMissingScripts(child, sceneName, list, ref count);
        }

        static string ParentChain(Transform node)
        {
            var chain = new List<string>();
            Transform t = node;
            while (t != null && chain.Count < 6)
            {
                chain.Add(t.name);
                t = t.parent;
            }
            chain.Reverse();
            return string.Join("/", chain);
        }

        static string TryMember(object obj, string name)
        {
            if (obj == null) return "<null>";
            try
            {
                FieldInfo f = obj.GetType().GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (f != null) return Convert.ToString(f.GetValue(obj));
                PropertyInfo p = obj.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                return p != null ? Convert.ToString(p.GetValue(obj, null)) : "<no member>";
            }
            catch (Exception ex)
            {
                return "<error: " + ex.Message + ">";
            }
        }

        static GameObject FindLocalPlayer()
        {
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                Scene scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded) continue;
                foreach (GameObject root in scene.GetRootGameObjects())
                {
                    Transform dedicated = root.transform.Find("Dedicated_Players_Root");
                    if (dedicated != null)
                    {
                        for (int c = 0; c < dedicated.childCount; c++)
                        {
                            Transform candidate = dedicated.GetChild(c);
                            if (candidate.name.StartsWith("Local_Player_", StringComparison.Ordinal))
                                return candidate.gameObject;
                        }
                    }
                    if (root.name.StartsWith("Local_Player_", StringComparison.Ordinal))
                        return root;
                }
            }
            return null;
        }

        static int CountRootsContaining(string name)
        {
            return CountRoots(name, (root, target) => root.name.IndexOf(target, StringComparison.Ordinal) >= 0, false);
        }

        static int CountRootsEqual(string name)
        {
            return CountRoots(name, (root, target) => root.name == target, false);
        }

        static int CountActiveRootsEqual(string name)
        {
            return CountRoots(name, (root, target) => root.name == target, true);
        }

        static int CountRoots(string name, Func<GameObject, string, bool> match, bool requireActive)
        {
            int count = 0;
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                Scene scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded) continue;
                foreach (GameObject root in scene.GetRootGameObjects())
                    if (match(root, name) && (!requireActive || root.activeInHierarchy)) count++;
            }
            return count;
        }

        // ------------------------------------------------------------------ evidence file

        static void Append(string line)
        {
            try
            {
                string fullPath = Path.GetFullPath(EvidencePath);
                string dir = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.AppendAllText(fullPath, line + Environment.NewLine);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[AvatarManualRunner] evidence append failed: " + ex.Message);
            }
        }

        // ------------------------------------------------------------------ checklist

        const string TwoClientChecklist =
@"=== TWO-CLIENT MULTIPLAYER MANUAL MATRIX (Phase 6 — manual execution required) ===
Preconditions:
  C1 = the Unity Editor in play mode, C2 = an independent build (or a second editor instance
  launched with -projectPath on a COPY of the project to avoid the project lock).
  Both run the REAL production login (Grpc_Login → GlobalAuthManager) against the live server.
  Run Tools/Meta/Avatar/Production Manual Runner/Start Evidence Capture (auto-starts in play mode).
  Optional hygiene: clear cache via AvatarCacheService only if a fresh-download run is wanted.

Matrix (execute in order; after EACH step dump state on BOTH clients):
  M1  C1 selects a STANDARD avatar → download/apply; verify on C2:
      evidence: '[MetaAvatarApplier] Applied runtime visual for avatarId=<id>' on BOTH clients,
      '[AvatarIssue23] SelectedProductId committed (local)' on C1, player_state on the server,
      C2 shows the same model on the remote instance of C1's player, exactly ONE avatar per player.
  M2  C2 selects a SKINAVATAR product → download/apply; verify on C1 symmetrically.
  M3  C3-equivalent: a THIRD client joins AFTER both selections → must immediately receive both
      remote identities with correct models and no duplicates.
  M4  A client joins BEFORE any selection (fresh) → default/legacy visual until a selection is
      committed; then the committed selection must arrive and apply.
  M5  RECONNECT: C2 disconnects (kill network or alt-F4 then relaunch + login) and rejoins the
      same lobby → its own persisted selection must re-apply locally AND appear on C1.
  M6  SCENE RELOAD: both clients traverse the scene transition (Lobby → environment → back)
      → the avatar selection must survive (no silent reset to the default).
  M7  AVATAR CHANGE mid-session: C1 changes Standard→SkinAvatar while C2 watches → remote model
      must be replaced (previous destroyed), no duplicate hierarchies on either side.
  M8  DISCONNECT: kill C2 during C1's avatar change → no unhandled exception on C1; on rejoin
      M5 semantics apply.

For every step record in the evidence file: timestamp, both client names, the exact log lines,
and the state dump lines (NETSYNC SelectedProductId, APPLIER CurrentAvatarId, PERSISTENCE key).
NOT acceptable as evidence: checking only SetAvatarId/SendPlayerStateAsync return values, a
single client observing its own local apply, or screenshots without the matching log lines.";
    }
}
