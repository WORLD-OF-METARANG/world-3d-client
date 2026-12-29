using System;
using System.Text;
using UnityEditor;
using UnityEditor.Events;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using Network_A.Avatar;

namespace Network_A.Avatar.Editor
{
    /// <summary>
    /// Repairs PRE-EXISTING wiring corruption in the standard Meta avatar selector as placed
    /// in the production scene Assets/Scenes/Grpc/Avatar Selector.unity. Found by the
    /// SkinAvatar Phase-11 user-journey audit (2026-11-16); both defects exist in the scene
    /// data independently of the SkinAvatar feature (which is wired additively and never
    /// touches these objects):
    ///
    ///   1. The "Open Avatar Selector" Button's persistent onClick call is serialized dead:
    ///      m_TargetAssemblyTypeName is EMPTY and m_CallState is 0 (Off). The intended target
    ///     (MetaAvatarSelectorLauncher.OpenSelector — the launcher's documented binding,
    ///      "Bound from the scene: Button.onClick -> MetaAvatarSelectorLauncher.OpenSelector")
    ///      never fires at runtime, so the standard selector cannot be opened by the user.
    ///      Proof of intent: the SkinAvatar button in the SAME scene serializes correctly
    ///      (type name set, m_CallState: 2), and a healthy UnityEvent call state for a
    ///      runtime button is RuntimeOnly (2).
    ///   2. The standard panel prefab (Assets/Prefab/UI/Avatar/AvatarSelector_Mobile.prefab,
    ///      root m_IsActive: 1) is PRE-PLACED ACTIVE at the scene root as a PrefabInstance
    ///      named "AvatarSelector_Mobile". Nothing binds or drives it — BindChildren only
    ///      runs on panels instantiated by MetaAvatarSelectorUI.EnsureInstance — so it sits
    ///      on screen as a dead empty/loading overlay from scene load, and opening the
    ///      selector would instantiate a SECOND panel over it. The legacy scene
    ///      Assets/Scenes/Avatar Selector.unity has no pre-placed panel, and the
    ///      MetaAvatarSelectorUI design (Issue #23) states "the panel starts DISABLED".
    ///
    /// The repair is surgical, idempotent and logged:
    ///   - deactivates the pre-placed panel root (never deletes it),
    ///   - rewrites the broken persistent call into a proper RuntimeOnly call onto the
    ///     scene's MetaAvatarSelectorLauncher.OpenSelector — only when the serialized call is
    ///     actually broken (empty type name or call state != RuntimeOnly); a healthy call is
    ///     left untouched,
    ///   - saves the scene only when something changed.
    /// </summary>
    public static class SkinAvatarStandardSelectorRepair
    {
        const string StandardButtonName = "Open Avatar Selector";
        const string PrePlacedPanelName = "AvatarSelector_Mobile";
        const int RuntimeOnlyCallState = 2;

        [MenuItem("Tools/Meta/SkinAvatar/Repair Standard Selector Wiring (Grpc scene)", false, 37)]
        public static void RepairGrpcScene()
        {
            string report = RepairScene(SkinAvatarSelectorSetup.GrpcScenePath);
            Debug.Log("[SkinAvatarStandardSelectorRepair] " + report);
        }

        /// <summary>
        /// Repairs the standard selector wiring inside the given scene (edit mode only).
        /// Returns "PASS <details>" or "FAIL <details>".
        /// </summary>
        public static string RepairScene(string scenePath)
        {
            if (Application.isPlaying)
            {
                Debug.LogError("[SkinAvatarStandardSelectorRepair] Disabled in Play Mode to protect scene state.");
                return "FAIL refused (play mode)";
            }

            var log = new StringBuilder();
            bool changed = false;

            try
            {
                Scene scene = OpenScene(scenePath);

                // ---------- Repair 1: pre-placed, never-driven standard panel root ----------
                GameObject prePlacedPanel = FindObjectInScene(scene, PrePlacedPanelName);
                if (prePlacedPanel != null)
                {
                    if (prePlacedPanel.activeSelf)
                    {
                        prePlacedPanel.SetActive(false);
                        changed = true;
                        log.Append(" panel-deactivated(").Append(PrePlacedPanelName).Append(')');
                    }
                    else
                    {
                        log.Append(" panel-already-inactive");
                    }
                }
                else
                {
                    log.Append(" no-pre-placed-panel");
                }

                // ---------- Repair 2: dead persistent call on the open button ----------
                GameObject buttonRoot = FindObjectInScene(scene, StandardButtonName);
                if (buttonRoot == null)
                {
                    log.Append(" no-open-button(nothing to repair)");
                    return Finish(scene, changed, log, scenePath);
                }

                Button openButton = buttonRoot.GetComponent<Button>();
                if (openButton == null) openButton = buttonRoot.GetComponentInChildren<Button>(true);
                if (openButton == null)
                {
                    log.Append(" FAIL no-Button-on-open-button-root");
                    return "FAIL" + log;
                }

                MetaAvatarSelectorLauncher launcher =
                    UnityEngine.Object.FindFirstObjectByType<MetaAvatarSelectorLauncher>(FindObjectsInactive.Include);
                if (launcher == null)
                {
                    log.Append(" FAIL no-MetaAvatarSelectorLauncher-in-scene");
                    return "FAIL" + log;
                }

                bool callBroken = IsPersistentCallBroken(openButton);
                if (callBroken)
                {
                    RewritePersistentCall(openButton, launcher);
                    changed = true;
                    log.Append(" open-button-call-rewritten(")
                       .Append(StandardButtonName).Append(" -> MetaAvatarSelectorLauncher.OpenSelector, RuntimeOnly)");
                }
                else
                {
                    log.Append(" open-button-call-already-healthy");
                }

                string finish = Finish(scene, changed, log, scenePath);
                return finish;
            }
            catch (Exception ex)
            {
                return "FAIL " + ex.GetType().Name + ": " + ex.Message + log;
            }
        }

        static string Finish(Scene scene, bool changed, StringBuilder log, string scenePath)
        {
            // Post-conditions (verified on the SAVED scene state):
            bool ok = true;
            var problems = new StringBuilder();

            GameObject panel = FindObjectInScene(scene, PrePlacedPanelName);
            if (panel != null && panel.activeSelf)
            {
                ok = false;
                problems.Append(" pre-placed-panel-still-active");
            }

            GameObject buttonRoot = FindObjectInScene(scene, StandardButtonName);
            if (buttonRoot != null)
            {
                Button b = buttonRoot.GetComponent<Button>() ?? buttonRoot.GetComponentInChildren<Button>(true);
                if (b != null && IsPersistentCallBroken(b))
                {
                    ok = false;
                    problems.Append(" open-button-call-still-broken");
                }
            }
            else
            {
                problems.Append(" open-button-not-found(checked-ok: scene may not carry the standard flow)");
            }

            if (changed)
            {
                EditorSceneManager.MarkSceneDirty(scene);
                if (!EditorSceneManager.SaveScene(scene))
                {
                    ok = false;
                    problems.Append(" scene-save-failed");
                }
                else
                {
                    log.Append(" scene-saved");
                }
            }
            else
            {
                log.Append(" no-changes");
            }

            return (ok ? "PASS" : "FAIL") + log.ToString() + problems.ToString() + "  scene=" + scenePath;
        }

        /// <summary>True when any persistent call has an empty target type name or a non-RuntimeOnly call state.</summary>
        static bool IsPersistentCallBroken(Button button)
        {
            SerializedObject so = new SerializedObject(button);
            SerializedProperty calls = so.FindProperty("m_OnClick.m_PersistentCalls.m_Calls");
            if (calls == null || !calls.isArray) return false;

            if (calls.arraySize == 0)
            {
                // The button is supposed to open the selector; zero persistent calls means
                // the documented binding is missing entirely.
                return true;
            }

            for (int i = 0; i < calls.arraySize; i++)
            {
                SerializedProperty call = calls.GetArrayElementAtIndex(i);
                SerializedProperty typeName = call.FindPropertyRelative("m_TargetAssemblyTypeName");
                SerializedProperty callState = call.FindPropertyRelative("m_CallState");
                SerializedProperty methodName = call.FindPropertyRelative("m_MethodName");

                bool dead = typeName == null || string.IsNullOrEmpty(typeName.stringValue) ||
                            callState == null || callState.intValue != RuntimeOnlyCallState ||
                            methodName == null || methodName.stringValue != "OpenSelector";
                if (dead) return true;
            }
            return false;
        }

        /// <summary>Removes every persistent call on the button and adds exactly one proper RuntimeOnly call.</summary>
        static void RewritePersistentCall(Button button, MetaAvatarSelectorLauncher launcher)
        {
            // Clear through the serialized object so edit-mode state is authoritative.
            SerializedObject so = new SerializedObject(button);
            SerializedProperty calls = so.FindProperty("m_OnClick.m_PersistentCalls.m_Calls");
            if (calls != null && calls.isArray)
            {
                calls.ClearArray();
                so.ApplyModifiedProperties();
            }

            // UnityEventTools serializes a fully-resolved RuntimeOnly persistent call.
            UnityEventTools.AddVoidPersistentListener(button.onClick, new UnityAction(launcher.OpenSelector));
            EditorUtility.SetDirty(button);
        }

        static Scene OpenScene(string scenePath)
        {
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                Scene open = SceneManager.GetSceneAt(i);
                if (string.Equals(open.path, scenePath, StringComparison.OrdinalIgnoreCase))
                    return open;
            }
            return EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
        }

        /// <summary>Depth-first search for an ACTIVE-or-inactive GameObject by exact name inside the scene.</summary>
        static GameObject FindObjectInScene(Scene scene, string name)
        {
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                if (root.name == name) return root;
                Transform found = FindChildRecursive(root.transform, name);
                if (found != null) return found.gameObject;
            }
            return null;
        }

        static Transform FindChildRecursive(Transform parent, string name)
        {
            foreach (Transform child in parent)
            {
                if (child.name == name) return child;
                Transform found = FindChildRecursive(child, name);
                if (found != null) return found;
            }
            return null;
        }
    }
}
