using System;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Validation-only helper: when launched with -validationEditorServer, opens the dedicated server scene and enters Play Mode.
public static class ValidationPlayModeLauncher
{
    private const string ScenePath = "Assets/Scenes/Grpc/DedicatedGameServerScene.unity";
    private const string CommandLineFlag = "-validationEditorServer";
    private const string SessionKey = "ValidationPlayModeLauncher.Done";
    private static int phase;
    private static int settleTicks;

    [InitializeOnLoadMethod]
    private static void Init()
    {
        if (Array.IndexOf(Environment.GetCommandLineArgs(), CommandLineFlag) < 0) return;
        if (SessionState.GetBool(SessionKey, false)) return;
        if (EditorApplication.isPlayingOrWillChangePlaymode) return;

        phase = 0;
        settleTicks = 0;
        EditorApplication.update -= Tick;
        EditorApplication.update += Tick;
    }

    private static void Tick()
    {
        if (SessionState.GetBool(SessionKey, false))
        {
            EditorApplication.update -= Tick;
            return;
        }

        if (EditorApplication.isCompiling || EditorApplication.isUpdating || EditorApplication.isPlayingOrWillChangePlaymode) return;

        if (phase == 0)
        {
            settleTicks++;
            if (settleTicks < 20) return;

            EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
            Debug.Log("[ValidationPlayModeLauncher] Scene opened | scene=" + ScenePath);
            phase = 1;
            return;
        }

        if (phase == 1)
        {
            SessionState.SetBool(SessionKey, true);
            EditorApplication.update -= Tick;
            Debug.Log("[ValidationPlayModeLauncher] Entering Play Mode | scene=" + ScenePath);
            EditorApplication.EnterPlaymode();
        }
    }
}
