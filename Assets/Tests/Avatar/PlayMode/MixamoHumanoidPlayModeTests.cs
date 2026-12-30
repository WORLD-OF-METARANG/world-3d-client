// ---------------------------------------------------------------------------
// MixamoHumanoidPlayModeTests.cs
//
// PlayMode runtime evidence for a properly rigged Mixamo Humanoid FBX
// (X Bot, FBX 7.7 binary, mesh + skeleton) delivered through the REAL
// production avatar download/cache/archive-import/FBX-import/apply path:
//
//   AvatarApplyService.ApplyWithResultAsync(file:///.../X_Bot.zip)
//     -> AvatarDownloadService (real UnityWebRequest file:/// download + cache)
//     -> AvatarArchiveService (ZIP extraction)
//     -> FbxImporter (runtime FBX parser + SkinnedMeshRenderer/skin creation)
//     -> MetaAvatarApplier.ApplyRuntimeAvatar
//     -> G7PlayerLocomotionAnimator.EnableForAppliedAvatar
//     -> AvatarVisualInitializer.Initialize / grounding / finalization
//
// The test assembly (SkinAvatarPlayModeTests.asmdef) does not reference the
// game assemblies, so production types are reached through reflection exactly
// like AvatarProductionE2EProbe. No production file, prefab, config, backend
// API, production avatar record, or PlayerPrefs selection is modified.
//
// Tests:
//   1. MixamoXBot_PlayMode_ProductionPath_IdleAndWalkEvidence
//      Characterizes the CURRENT pipeline behavior: import succeeds and the
//      skinned rig is geometrically intact, but the applied Animator is left
//      disabled because the fallback bundled Humanoid Avatar cannot bind
//      HumanBodyBones.Hips to the runtime Mixamo hierarchy. Idle (stationary
//      frames) and Walk (real CharacterController.Move locomotion frames that
//      drive G7PlayerLocomotionAnimator) produce zero local bone motion.
//   2. BundledAvatar_PlayMode_Control_IdleAndWalkProduceBoneMotion
//      Harness control on the SAME production player prefab / applier /
//      SkinAvatar_Locomotion controller: the bundled humanoid rig binds and
//      measurably animates under Idle (Speed=0) and Walk (Speed=2), proving
//      the controller's clips and the motion measurement are functional.
// ---------------------------------------------------------------------------
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Debug = UnityEngine.Debug;

namespace Network_A.Avatar.Tests
{
    public class MixamoHumanoidPlayModeTests
    {
        const string PlayerPrefabPath =
            "Assets/Prefab/Grpc_Prefab/SkinAvatar_Net/SkinAvatar_Net_Player.prefab";
        const string BundledModelPrefabPath =
            "Assets/Prefab/Grpc_Prefab/Player/SkinAvatar/Avatar_1/Prefab/3DModelAvatar1.prefab";
        const string XBotZipRelativePath = "Tests/Avatar/Fixtures~/Mixamo/X_Bot.zip";
        const string TestCacheFolder = "AvatarCache_MixamoPlayModeTests";
        const string PersistIdKey = "Meta3d_LastAvatarId";
        const string PersistVersionKey = "Meta3d_LastAvatarVersion";
        const float ApplyTimeoutSeconds = 60f;

        readonly List<GameObject> createdObjects = new List<GameObject>();
        readonly List<string> errorLogs = new List<string>();
        bool hadPersistId;
        string originalPersistId;
        bool hadPersistVersion;
        string originalPersistVersion;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            Application.logMessageReceived += OnLogMessage;
            errorLogs.Clear();
            createdObjects.Clear();

            hadPersistId = PlayerPrefs.HasKey(PersistIdKey);
            originalPersistId = hadPersistId ? PlayerPrefs.GetString(PersistIdKey) : null;
            hadPersistVersion = PlayerPrefs.HasKey(PersistVersionKey);
            originalPersistVersion = hadPersistVersion ? PlayerPrefs.GetString(PersistVersionKey) : null;
            PlayerPrefs.DeleteKey(PersistIdKey);
            PlayerPrefs.DeleteKey(PersistVersionKey);
            PlayerPrefs.Save();
            yield break;
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            foreach (GameObject go in createdObjects)
            {
                if (go != null) UnityEngine.Object.Destroy(go);
            }
            createdObjects.Clear();

            if (hadPersistId) PlayerPrefs.SetString(PersistIdKey, originalPersistId);
            else PlayerPrefs.DeleteKey(PersistIdKey);
            if (hadPersistVersion) PlayerPrefs.SetString(PersistVersionKey, originalPersistVersion);
            else PlayerPrefs.DeleteKey(PersistVersionKey);
            PlayerPrefs.Save();

            Application.logMessageReceived -= OnLogMessage;
            // Allow deferred Destroy to settle before the next PlayMode test.
            yield return null;
        }

        void OnLogMessage(string condition, string stackTrace, LogType type)
        {
            if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert)
                errorLogs.Add(type + ": " + condition);
        }

        // ------------------------------------------------------------------ evidence test

        [UnityTest]
        public IEnumerator MixamoXBot_PlayMode_ProductionPath_IdleAndWalkEvidence()
        {
            string zipPath = Path.GetFullPath(Path.Combine(Application.dataPath, XBotZipRelativePath));
            Assert.IsTrue(File.Exists(zipPath), "Mixamo X Bot ZIP fixture must exist at " + zipPath);
            string fileUrl = "file:///" + zipPath.Replace('\\', '/');

            string productId = "mixamo_xbot_pm_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            string cachePath = (string)InvokeStatic(RequireGameType("AvatarCacheService"), "GetCachePath",
                productId, "v1", TestCacheFolder);
            bool hasHipsNode = false;
            bool hasBoundHips = false;

            try
            {
                GameObject player = CreateTestPlayer("Local_Player_MixamoPlayModeProbe",
                    new Vector3(0.5f, 1.05f, -0.25f), Quaternion.Euler(0f, 23f, 0f));
                yield return SettleOnGround(player);

                Type identityType = RequireGlobalType("MetaverseNetworkIdentity");
                Component identity = player.GetComponent(identityType);
                Type applierType = RequireGameType("MetaAvatarApplier");
                Component applier = player.GetComponent(applierType);
                Animator playerAnimator = player.GetComponent<Animator>();
                CharacterController controller = player.GetComponent<CharacterController>();
                Assert.IsNotNull(identity, "Production prefab must have MetaverseNetworkIdentity");
                Assert.IsNotNull(applier, "Production prefab must have MetaAvatarApplier");
                Assert.IsNotNull(playerAnimator, "Production prefab must have the source Animator");
                Assert.IsNotNull(controller, "Production prefab must have CharacterController");

                // Source Animator state before any avatar work.
                Debug.Log("[MixamoRigPlayMode] preApplyAnimator | playerAnimatorEnabled=" + playerAnimator.enabled +
                          " | playerAvatar=" + AnimatorName(playerAnimator) +
                          " | playerAvatarValid=" + AvatarUsable(playerAnimator) +
                          " | playerAvatarHuman=" + AvatarHuman(playerAnimator) +
                          " | controller=" + ControllerName(playerAnimator) +
                          " | hasHips=" + (playerAnimator.GetBoneTransform(HumanBodyBones.Hips) != null));

                // Capture everything apply must NOT change.
                Vector3 rootPosBefore = player.transform.position;
                Quaternion rootRotBefore = player.transform.rotation;
                Vector3 rootScaleBefore = player.transform.localScale;
                float ccHeightBefore = controller.height;
                float ccRadiusBefore = controller.radius;
                Vector3 ccCenterBefore = controller.center;
                bool ccEnabledBefore = controller.enabled;
                var identityFieldsBefore = CaptureIdentityFields(identity);

                // REAL download -> cache -> archive extract -> FBX import -> apply path.
                Type applyServiceType = RequireGameType("AvatarApplyService");
                Task applyTask = (Task)InvokeStatic(applyServiceType, "ApplyWithResultAsync",
                    player, productId, "v1", fileUrl, TestCacheFolder, CancellationToken.None, null, null);
                yield return WaitTask(applyTask, ApplyTimeoutSeconds, "ApplyWithResultAsync(Mixamo X Bot)");
                Assert.IsFalse(applyTask.IsFaulted, "ApplyWithResultAsync faulted: " + TaskError(applyTask));
                object result = TaskResult(applyTask);
                bool applySuccess = (bool)GetMemberValue(result, "Success");
                string applyStage = (string)GetMemberValue(result, "Stage");
                string applyError = (string)GetMemberValue(result, "Error");
                Debug.Log("[MixamoRigPlayMode] applyResult | productId=" + productId +
                          " | success=" + applySuccess +
                          " | stage=" + applyStage +
                          " | error=" + (applyError ?? string.Empty) +
                          " | url=" + fileUrl +
                          " | cacheFolder=" + TestCacheFolder);
                Assert.IsTrue(applySuccess, "Mixamo X Bot apply must succeed: [" + applyStage + "] " + applyError);
                Assert.AreEqual(productId, (string)GetMemberValue(applier, "CurrentAvatarId"),
                    "Applier must report the applied Mixamo product ID");

                // Cache evidence (real file:/// download through AvatarDownloadService).
                Assert.IsTrue(File.Exists(cachePath), "file:/// download must populate the test cache: " + cachePath);
                long cachedSize = new FileInfo(cachePath).Length;
                object metadata = InvokeStatic(RequireGameType("AvatarCacheService"), "ReadMetadata",
                    productId, "v1", TestCacheFolder);
                Assert.IsNotNull(metadata, "Cache metadata must exist after download");
                string cachedFormat = (string)GetMemberValue(metadata, "Format");
                long metadataSize = (long)GetMemberValue(metadata, "FileSize");
                Assert.AreEqual("zip", cachedFormat, "Cache metadata must record ZIP format");
                Assert.AreEqual(new FileInfo(zipPath).Length, cachedSize,
                    "Cached size must equal fixture ZIP size");
                Assert.AreEqual(cachedSize, metadataSize, "Metadata size must equal cached size");

                // Installed hierarchy.
                Transform visual = player.transform.Find("Visual");
                Assert.IsNotNull(visual, "Visual root must exist");
                Transform skinContainer = visual.Find("SkinAvatar");
                Assert.IsNotNull(skinContainer, "Visual/SkinAvatar container must exist");
                Transform installed = skinContainer.Find("Avatar_" + productId);
                Assert.IsNotNull(installed, "Applied model must live at Visual/SkinAvatar/Avatar_<productId>");
                GameObject model = installed.gameObject;
                Assert.IsTrue(model.activeSelf, "Applied Mixamo model must be active");
                // Production rule (MetaAvatarApplier.HideNonAppliedModelsUnderSkinAvatar):
                // the applied model must be the only active model that renders or animates.
                // The bundled default rig (Avatar_SkinAvatar) may stay activeSelf because it
                // owns the ModelAvatar gameplay component, but all of its renderers and
                // Animators must be disabled.
                var activeRenderingModels = new List<string>();
                var activeNonRenderingCarriers = new List<string>();
                for (int i = 0; i < skinContainer.childCount; i++)
                {
                    Transform child = skinContainer.GetChild(i);
                    if (!child.gameObject.activeSelf) continue;
                    if (child.gameObject == model)
                    {
                        activeRenderingModels.Add(child.name);
                        continue;
                    }
                    bool anyEnabledRenderer = child.GetComponentsInChildren<Renderer>(true)
                        .Any(r => r != null && r.enabled);
                    bool anyEnabledAnimator = child.GetComponentsInChildren<Animator>(true)
                        .Any(a => a != null && a.enabled);
                    if (anyEnabledRenderer || anyEnabledAnimator)
                        activeRenderingModels.Add(child.name + "(rendererOrAnimatorEnabled)");
                    else
                        activeNonRenderingCarriers.Add(child.name);
                }
                Debug.Log("[MixamoRigPlayMode] skinAvatarChildren | activeRendering=[" + string.Join(",", activeRenderingModels) +
                          "] | activeNonRenderingCarriers=[" + string.Join(",", activeNonRenderingCarriers) + "]");
                Assert.AreEqual(1, activeRenderingModels.Count,
                    "Applied model must be the only active rendering/animated model under SkinAvatar, got: " +
                    string.Join(",", activeRenderingModels));
                Assert.AreEqual(model.name, activeRenderingModels[0],
                    "The applied Mixamo model must be the sole active rendering model");

                // Root / CharacterController / network identity intact.
                Assert.AreEqual(rootPosBefore.x, player.transform.position.x, 0.0001f, "Player root X must be unchanged");
                Assert.AreEqual(rootPosBefore.y, player.transform.position.y, 0.0001f, "Player root Y must be unchanged");
                Assert.AreEqual(rootPosBefore.z, player.transform.position.z, 0.0001f, "Player root Z must be unchanged");
                Assert.Less(Quaternion.Angle(rootRotBefore, player.transform.rotation), 0.001f,
                    "Player root rotation must be unchanged");
                Assert.AreEqual(rootScaleBefore, player.transform.localScale, "Player root scale must be unchanged");
                Assert.AreEqual(ccEnabledBefore, controller.enabled, "CharacterController enabled must be unchanged");
                Assert.AreEqual(ccHeightBefore, controller.height, 0.0001f, "CharacterController height must be unchanged");
                Assert.AreEqual(ccRadiusBefore, controller.radius, 0.0001f, "CharacterController radius must be unchanged");
                Assert.AreEqual(ccCenterBefore, controller.center, "CharacterController center must be unchanged");
                var identityFieldsAfter = CaptureIdentityFields(identity);
                Assert.IsTrue(identityFieldsBefore.Count == identityFieldsAfter.Count &&
                              identityFieldsBefore.All(kv => identityFieldsAfter.TryGetValue(kv.Key, out string other) &&
                                                             other == kv.Value),
                    "Network identity fields must remain unchanged by avatar apply");
                Assert.IsTrue((bool)GetMemberValue(identity, "IsLocalPlayer"),
                    "Local player flag must remain set after apply");
                Debug.Log("[MixamoRigPlayMode] rootPreservation | pos=" + player.transform.position.ToString("0.###") +
                          " | rotEuler=" + player.transform.rotation.eulerAngles.ToString("0.##") +
                          " | localScale=" + player.transform.localScale.ToString("0.###") +
                          " | ccEnabled=" + controller.enabled +
                          " | ccHeight=" + controller.height.ToString("0.###") +
                          " | ccRadius=" + controller.radius.ToString("0.###") +
                          " | localPlayer=" + GetMemberValue(identity, "IsLocalPlayer") +
                          " | networkFieldsStable=" +
                          (identityFieldsBefore.Count == identityFieldsAfter.Count &&
                           identityFieldsBefore.All(kv => identityFieldsAfter.TryGetValue(kv.Key, out string other) &&
                                                          other == kv.Value)));

                // Skinned rig integrity in PlayMode.
                RigStats rig = InspectRig(model);
                Debug.Log("[MixamoRigPlayMode] rig | smrs=" + rig.SkinnedRenderers +
                          " | validSmrs=" + rig.ValidSkinnedRenderers +
                          " | meshRenderers=" + rig.MeshRenderers +
                          " | vertices=" + rig.Vertices +
                          " | triangles=" + rig.Triangles +
                          " | uniqueBones=" + rig.UniqueBones +
                          " | boneRefs=" + rig.BoneRefs +
                          " | allRootBonesInsideModel=" + rig.AllRootBonesInsideModel +
                          " | allWeightsValid=" + rig.AllWeightsValid +
                          " | boundsSize=" + rig.BoundsSize.ToString("0.###") +
                          " | modelLocalPos=" + model.transform.localPosition.ToString("0.####") +
                          " | modelLocalScale=" + model.transform.localScale.ToString("0.####") +
                          " | topLevelChildren=[" + rig.TopLevelChildren + "]");
                Assert.AreEqual(2, rig.SkinnedRenderers, "Mixamo X Bot must import 2 SkinnedMeshRenderers");
                Assert.AreEqual(rig.SkinnedRenderers, rig.ValidSkinnedRenderers,
                    "Every imported SMR must have mesh, bones, rootBone, bindposes and weights");
                Assert.IsTrue(rig.AllWeightsValid, "All imported skin weights must be valid");
                Assert.IsTrue(rig.AllRootBonesInsideModel, "Every SMR rootBone must be inside the imported model");
                Assert.Greater(rig.UniqueBones, 10, "Imported Mixamo skeleton must expose real bones");
                Assert.Greater(rig.Vertices, 1000, "Imported model must contain real geometry");
                Assert.Greater(rig.Triangles, 100, "Imported model must contain real triangles");
                Assert.Greater(rig.BoundsSize.y, 0.5f, "Imported skinned model must not be flattened");
                Assert.AreEqual(1.8f, rig.BoundsSize.y, 0.05f, "Imported character must be normalized to ~1.8 m height");

                // Animator / Humanoid binding state.
                Animator modelAnimator = model.GetComponent<Animator>();
                Assert.IsNotNull(modelAnimator,
                    "G7PlayerLocomotionAnimator must add an Animator to the applied model");
                Transform hipsNode = model.GetComponentsInChildren<Transform>(true)
                    .FirstOrDefault(t => string.Equals(t.name, "mixamorig:Hips", StringComparison.Ordinal));
                hasHipsNode = hipsNode != null;
                Transform boundHips = modelAnimator.GetBoneTransform(HumanBodyBones.Hips);
                hasBoundHips = boundHips != null && boundHips.IsChildOf(model.transform);

                Type g7Type = RequireGlobalType("G7PlayerLocomotionAnimator");
                Component g7 = player.GetComponent(g7Type);
                FieldInfo g7AnimatorField = g7Type.GetField("animator", BindingFlags.NonPublic | BindingFlags.Instance);
                Animator g7Target = g7 != null && g7AnimatorField != null
                    ? g7AnimatorField.GetValue(g7) as Animator
                    : null;

                Debug.Log("[MixamoRigPlayMode] animator | modelAnimatorEnabled=" + modelAnimator.enabled +
                          " | modelAvatar=" + AnimatorName(modelAnimator) +
                          " | modelAvatarValid=" + AvatarUsable(modelAnimator) +
                          " | modelAvatarHuman=" + AvatarHuman(modelAnimator) +
                          " | modelController=" + ControllerName(modelAnimator) +
                          " | modelHipsBound=" + hasBoundHips +
                          " | modelHipsBoundPath=" + (hasBoundHips ? RelativePath(boundHips, model.transform) : "<not-bound>") +
                          " | modelHasMixamoHipsNode=" + hasHipsNode +
                          " | playerAnimatorEnabled=" + playerAnimator.enabled +
                          " | g7Present=" + (g7 != null) +
                          " | g7AnimatorTarget=" + (g7Target != null ? g7Target.gameObject.name : "<null>") +
                          " | g7AnimatorTargetEnabled=" + (g7Target != null && g7Target.enabled));

                Assert.IsNotNull(modelAnimator.avatar, "Applied Animator must carry an Avatar reference");
                Assert.IsTrue(modelAnimator.avatar.isValid, "Applied Animator Avatar reference must be valid");
                Assert.IsTrue(modelAnimator.avatar.isHuman, "Applied Animator Avatar reference must be Humanoid");
                Assert.IsTrue(hasHipsNode, "Imported Mixamo hierarchy must contain mixamorig:Hips");
                Assert.IsFalse(modelAnimator.enabled,
                    "CURRENT LIMITATION: pipeline leaves applied Animator disabled because no Hips binds");
                Assert.IsFalse(hasBoundHips,
                    "CURRENT LIMITATION: fallback bundled Humanoid Avatar does not bind the runtime Mixamo Hips");
                Assert.IsFalse(playerAnimator.enabled, "Player-root Animator must stay disabled after failed binding");
                Assert.IsNotNull(g7, "G7PlayerLocomotionAnimator bridge must exist after apply");
                Assert.AreEqual(playerAnimator, g7Target,
                    "After binding failure G7 bridge must point back at the disabled player Animator");
                Assert.IsFalse(g7Target.enabled, "G7's active Animator target must be disabled");
                Assert.AreEqual("Avatar_1Avatar", AnimatorName(modelAnimator),
                    "Applied Animator uses the bundled Avatar_1Avatar fallback");
                Assert.AreEqual("SkinAvatar_Locomotion", ControllerName(modelAnimator),
                    "Applied Animator receives the production locomotion controller");
                Assert.AreEqual(0f, modelAnimator.GetFloat("Speed"), 0.0001f,
                    "Apply attempt must not leave a walking speed active when binding failed");

                // Baseline local pose after apply.
                Transform[] poseTransforms = model.GetComponentsInChildren<Transform>(true);
                Vector3[] baselinePos = poseTransforms.Select(t => t.localPosition).ToArray();
                Quaternion[] baselineRot = poseTransforms.Select(t => t.localRotation).ToArray();
                string stateHashBeforeIdle = modelAnimator.GetCurrentAnimatorStateInfo(0).fullPathHash.ToString();
                float normalizedTimeBeforeIdle = modelAnimator.GetCurrentAnimatorStateInfo(0).normalizedTime;

                // ---- Idle phase: production frame loop, stationary player (Speed=0) ----
                float idleMaxRotDeltaDeg = 0f;
                int idleFrames = 0;
                for (int i = 0; i < 30; i++)
                {
                    yield return null;
                    idleFrames++;
                    float posDelta, rotDelta;
                    MeasureLocalPoseDelta(poseTransforms, baselinePos, baselineRot, out posDelta, out rotDelta);
                    idleMaxRotDeltaDeg = Mathf.Max(idleMaxRotDeltaDeg, rotDelta);
                }
                float idleMaxPos = MeasureMaxPosDelta(poseTransforms, baselinePos);
                AnimatorStateInfo idleState = modelAnimator.GetCurrentAnimatorStateInfo(0);
                Debug.Log("[MixamoRigPlayMode] IDLE | frames=" + idleFrames +
                          " | playerStationary=" + (controller.velocity.magnitude < 0.01f) +
                          " | maxLocalPosDelta=" + idleMaxPos.ToString("0.######") +
                          " | maxLocalRotDeltaDeg=" + idleMaxRotDeltaDeg.ToString("0.######") +
                          " | stateHashBefore=" + stateHashBeforeIdle +
                          " | stateHashAfter=" + idleState.fullPathHash +
                          " | normalizedTimeBefore=" + normalizedTimeBeforeIdle.ToString("0.####") +
                          " | normalizedTimeAfter=" + idleState.normalizedTime.ToString("0.####") +
                          " | speedParam=" + modelAnimator.GetFloat("Speed").ToString("0.####") +
                          " | animatorEnabled=" + modelAnimator.enabled);

                // ---- Walk phase: real CharacterController locomotion, production frame loop ----
                // The frame loop runs after Update, so CharacterController.velocity is sampled
                // immediately after Move (what G7PlayerLocomotionAnimator.LateUpdate sees in
                // that same frame, before the next frame's G7SimpleCylinderCharacterController
                // idle Move overwrites it).
                Vector3 walkStartPos = player.transform.position;
                float walkStartTime = Time.time;
                const float walkSpeed = 3f;
                float maxControllerSpeed = 0f;
                float maxStepSpeed = 0f;
                float walkMaxRotDeltaDeg = 0f;
                int walkFrames = 0;
                for (int i = 0; i < 180; i++)
                {
                    float dt = Mathf.Max(Time.deltaTime, 0.001f);
                    Vector3 beforeMove = player.transform.position;
                    controller.Move(player.transform.forward * (walkSpeed * dt));
                    Vector3 afterMove = player.transform.position;
                    float stepDistance = Vector3.Distance(beforeMove, afterMove);
                    maxStepSpeed = Mathf.Max(maxStepSpeed, stepDistance / dt);
                    maxControllerSpeed = Mathf.Max(maxControllerSpeed, controller.velocity.magnitude);
                    yield return null;
                    walkFrames++;
                    float posDelta, rotDelta;
                    MeasureLocalPoseDelta(poseTransforms, baselinePos, baselineRot, out posDelta, out rotDelta);
                    walkMaxRotDeltaDeg = Mathf.Max(walkMaxRotDeltaDeg, rotDelta);
                }
                float walkMaxPos = MeasureMaxPosDelta(poseTransforms, baselinePos);
                float walkDisplacement = Vector3.Distance(walkStartPos, player.transform.position);
                float walkElapsed = Mathf.Max(Time.time - walkStartTime, 0.0001f);
                float walkAverageSpeed = walkDisplacement / walkElapsed;
                AnimatorStateInfo walkState = modelAnimator.GetCurrentAnimatorStateInfo(0);
                Debug.Log("[MixamoRigPlayMode] WALK | frames=" + walkFrames +
                          " | elapsed=" + walkElapsed.ToString("0.###") +
                          " | playerDisplacement=" + walkDisplacement.ToString("0.###") +
                          " | averageSpeed=" + walkAverageSpeed.ToString("0.###") +
                          " | maxStepSpeed=" + maxStepSpeed.ToString("0.###") +
                          " | maxCharacterControllerVelocity=" + maxControllerSpeed.ToString("0.###") +
                          " | maxLocalPosDelta=" + walkMaxPos.ToString("0.######") +
                          " | maxLocalRotDeltaDeg=" + walkMaxRotDeltaDeg.ToString("0.######") +
                          " | stateHashAfter=" + walkState.fullPathHash +
                          " | normalizedTimeAfter=" + walkState.normalizedTime.ToString("0.####") +
                          " | speedParam=" + modelAnimator.GetFloat("Speed").ToString("0.####") +
                          " | animatorEnabled=" + modelAnimator.enabled);

                Assert.Greater(walkFrames, 0, "Walk phase must execute frames");
                Assert.Greater(walkDisplacement, 0.5f,
                    "Walk phase must actually move the player root through CharacterController");
                Assert.Greater(walkAverageSpeed, 0.5f,
                    "Walk phase must move the player root at real walking speed");
                Assert.Greater(maxStepSpeed, 0.1f,
                    "Walk phase Move calls must produce real per-frame horizontal displacement");
                Assert.Greater(maxControllerSpeed, 0.1f,
                    "Walk phase must generate real CharacterController horizontal velocity");
                Assert.IsFalse(modelAnimator.enabled, "Applied Animator must remain disabled during Walk");
                Assert.Less(idleMaxPos, 1e-5f, "Idle phase must produce zero local bone position motion");
                Assert.Less(idleMaxRotDeltaDeg, 1e-4f, "Idle phase must produce zero local bone rotation motion");
                Assert.Less(walkMaxPos, 1e-5f, "Walk phase must produce zero local bone position motion");
                Assert.Less(walkMaxRotDeltaDeg, 1e-4f, "Walk phase must produce zero local bone rotation motion");
                Assert.AreEqual(0f, modelAnimator.GetFloat("Speed"), 0.0001f,
                    "Production G7 locomotion loop must never drive Speed while Animator target is disabled");
                Assert.IsEmpty(errorLogs, "PlayMode Mixamo apply must not log Unity errors: " + JoinErrors());
            }
            finally
            {
                InvalidateCache(productId, "v1", TestCacheFolder);
                DeleteFileWithRetry(cachePath);
            }
        }

        // ------------------------------------------------------------------ control test

        [UnityTest]
        public IEnumerator BundledAvatar_PlayMode_Control_IdleAndWalkProduceBoneMotion()
        {
            string productId = "bundled_control_pm_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            string cachePath = (string)InvokeStatic(RequireGameType("AvatarCacheService"), "GetCachePath",
                productId, "v1", TestCacheFolder);
            try
            {
                GameObject player = CreateTestPlayer("Local_Player_ControlPlayModeProbe",
                    new Vector3(0f, 1.05f, 0f), Quaternion.identity);
                yield return SettleOnGround(player);

                Type applierType = RequireGameType("MetaAvatarApplier");
                Component applier = player.GetComponent(applierType);
                Animator playerAnimator = player.GetComponent<Animator>();
                Assert.IsNotNull(applier, "Production prefab must carry MetaAvatarApplier");
                Assert.IsNotNull(playerAnimator, "Production prefab must carry source Animator");

                GameObject modelPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(BundledModelPrefabPath);
                Assert.IsNotNull(modelPrefab, "Bundled Avatar_1 model prefab must exist at " + BundledModelPrefabPath);
                GameObject controlModel = UnityEngine.Object.Instantiate(modelPrefab);
                controlModel.name = "ControlBundledAvatarInstance";
                createdObjects.Add(controlModel);

                Vector3 rootPosBefore = player.transform.position;
                Quaternion rootRotBefore = player.transform.rotation;
                object applied = InvokeInstance(applier, "ApplyRuntimeAvatar",
                    productId, controlModel, false, null);
                Assert.IsTrue((bool)applied,
                    "Production MetaAvatarApplier must accept the bundled humanoid control model");

                Assert.AreEqual(rootPosBefore.x, player.transform.position.x, 0.0001f, "Root X unchanged");
                Assert.AreEqual(rootPosBefore.y, player.transform.position.y, 0.0001f, "Root Y unchanged");
                Assert.AreEqual(rootPosBefore.z, player.transform.position.z, 0.0001f, "Root Z unchanged");
                Assert.Less(Quaternion.Angle(rootRotBefore, player.transform.rotation), 0.001f,
                    "Root rotation unchanged");

                Transform visual = player.transform.Find("Visual");
                Transform skinContainer = visual.Find("SkinAvatar");
                Assert.IsNotNull(skinContainer, "SkinAvatar container must exist");
                Transform installed = skinContainer.Find("Avatar_" + productId);
                Assert.IsNotNull(installed, "Control model must be installed at SkinAvatar/Avatar_<id>");
                controlModel = installed.gameObject;

                Animator modelAnimator = controlModel.GetComponent<Animator>();
                Assert.IsNotNull(modelAnimator, "Bundled control model must get Animator");
                Assert.IsTrue(modelAnimator.enabled, "Bundled control model Animator must be enabled");
                Assert.IsNotNull(modelAnimator.avatar, "Bundled control model must have an Avatar");
                Assert.IsTrue(modelAnimator.avatar.isValid && modelAnimator.avatar.isHuman,
                    "Bundled control model must bind a valid Humanoid Avatar");
                Assert.AreEqual("SkinAvatar_Locomotion", ControllerName(modelAnimator),
                    "Bundled control model must use the production locomotion controller");
                Transform hips = modelAnimator.GetBoneTransform(HumanBodyBones.Hips);
                Assert.IsNotNull(hips, "Bundled control model must bind HumanBodyBones.Hips");
                Assert.IsTrue(hips.IsChildOf(controlModel.transform),
                    "Bundled control Hips must be inside the applied model hierarchy");
                Assert.IsFalse(playerAnimator.enabled, "Player-root Animator should be disabled");

                Debug.Log("[MixamoRigPlayMode][CONTROL] rig | model=" + controlModel.name +
                          " | animatorEnabled=" + modelAnimator.enabled +
                          " | avatar=" + AnimatorName(modelAnimator) +
                          " | avatarValidHuman=" + (AvatarUsable(modelAnimator) && AvatarHuman(modelAnimator)) +
                          " | controller=" + ControllerName(modelAnimator) +
                          " | hipsBound=" + RelativePath(hips, controlModel.transform) +
                          " | modelLocalScale=" + controlModel.transform.localScale.ToString("0.####"));

                Transform[] poseTransforms = controlModel.GetComponentsInChildren<Transform>(true);
                Assert.IsTrue(poseTransforms.Length > 20, "Bundled control rig must expose real transforms");

                // ---- Control Idle (Speed=0, IsGrounded=true) ----
                modelAnimator.SetFloat("Speed", 0f);
                modelAnimator.SetBool("IsGrounded", true);
                for (int i = 0; i < 8; i++) modelAnimator.Update(1f / 30f);
                Vector3[] idleBasePos = poseTransforms.Select(t => t.localPosition).ToArray();
                Quaternion[] idleBaseRot = poseTransforms.Select(t => t.localRotation).ToArray();
                float idleMaxPos = 0f;
                float idleMaxRotDeg = 0f;
                float idleStateTimeStart = modelAnimator.GetCurrentAnimatorStateInfo(0).normalizedTime;
                for (int i = 0; i < 90; i++)
                {
                    modelAnimator.Update(1f / 30f);
                    float p, r;
                    MeasureLocalPoseDelta(poseTransforms, idleBasePos, idleBaseRot, out p, out r);
                    idleMaxPos = Mathf.Max(idleMaxPos, p);
                    idleMaxRotDeg = Mathf.Max(idleMaxRotDeg, r);
                }
                AnimatorStateInfo idleState = modelAnimator.GetCurrentAnimatorStateInfo(0);
                Vector3[] idleEndPos = poseTransforms.Select(t => t.localPosition).ToArray();
                Quaternion[] idleEndRot = poseTransforms.Select(t => t.localRotation).ToArray();
                Debug.Log("[MixamoRigPlayMode][CONTROL] IDLE | speedParam=" + modelAnimator.GetFloat("Speed").ToString("0.###") +
                          " | stateHash=" + idleState.fullPathHash +
                          " | normalizedTimeStart=" + idleStateTimeStart.ToString("0.####") +
                          " | normalizedTimeEnd=" + idleState.normalizedTime.ToString("0.####") +
                          " | maxLocalPosDelta=" + idleMaxPos.ToString("0.######") +
                          " | maxLocalRotDeltaDeg=" + idleMaxRotDeg.ToString("0.######"));

                Assert.Greater(idleMaxRotDeg, 0.01f,
                    "Control Idle clip must produce measurable local bone rotation motion");

                // ---- Control Walk (Speed=2 -> Walk child of SpeedBlend) ----
                modelAnimator.SetFloat("Speed", 2f);
                modelAnimator.SetBool("IsGrounded", true);
                for (int i = 0; i < 10; i++) modelAnimator.Update(1f / 30f);
                Vector3[] walkBasePos = poseTransforms.Select(t => t.localPosition).ToArray();
                Quaternion[] walkBaseRot = poseTransforms.Select(t => t.localRotation).ToArray();
                float walkMaxPos = 0f;
                float walkMaxRotDeg = 0f;
                float walkFromIdleMaxRotDeg = 0f;
                float walkStateTimeStart = modelAnimator.GetCurrentAnimatorStateInfo(0).normalizedTime;
                for (int i = 0; i < 60; i++)
                {
                    modelAnimator.Update(1f / 30f);
                    float p, r, pIdle, rIdle;
                    MeasureLocalPoseDelta(poseTransforms, walkBasePos, walkBaseRot, out p, out r);
                    MeasureLocalPoseDelta(poseTransforms, idleEndPos, idleEndRot, out pIdle, out rIdle);
                    walkMaxPos = Mathf.Max(walkMaxPos, p);
                    walkMaxRotDeg = Mathf.Max(walkMaxRotDeg, r);
                    walkFromIdleMaxRotDeg = Mathf.Max(walkFromIdleMaxRotDeg, rIdle);
                }
                AnimatorStateInfo walkState = modelAnimator.GetCurrentAnimatorStateInfo(0);
                Debug.Log("[MixamoRigPlayMode][CONTROL] WALK | speedParam=" + modelAnimator.GetFloat("Speed").ToString("0.###") +
                          " | stateHash=" + walkState.fullPathHash +
                          " | normalizedTimeStart=" + walkStateTimeStart.ToString("0.####") +
                          " | normalizedTimeEnd=" + walkState.normalizedTime.ToString("0.####") +
                          " | maxLocalPosDelta=" + walkMaxPos.ToString("0.######") +
                          " | maxLocalRotDeltaDeg=" + walkMaxRotDeg.ToString("0.######") +
                          " | maxLocalRotDeltaVsIdleEndDeg=" + walkFromIdleMaxRotDeg.ToString("0.####"));

                Assert.Greater(walkMaxRotDeg, 0.5f,
                    "Control Walk clip must produce substantial local bone rotation motion");
                Assert.Greater(walkMaxPos, 0.00005f,
                    "Control Walk clip must produce measurable Hips/root local position motion");
                Assert.Greater(walkFromIdleMaxRotDeg, 0.5f,
                    "Control Walk pose must differ clearly from the Idle pose");
                Assert.IsEmpty(errorLogs,
                    "Control playback must not log Unity errors: " + JoinErrors());
            }
            finally
            {
                InvalidateCache(productId, "v1", TestCacheFolder);
                DeleteFileWithRetry(cachePath);
            }
        }

        // ------------------------------------------------------------------ helpers

        GameObject CreateTestPlayer(string name, Vector3 position, Quaternion rotation)
        {
            var ground = new GameObject(name + "_TestGround");
            ground.transform.position = new Vector3(0f, -0.05f, 0f);
            BoxCollider box = ground.AddComponent<BoxCollider>();
            box.size = new Vector3(100f, 0.1f, 100f);
            createdObjects.Add(ground);

            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PlayerPrefabPath);
            Assert.IsNotNull(prefab, "Production player prefab must exist at " + PlayerPrefabPath);
            GameObject player = UnityEngine.Object.Instantiate(prefab);
            player.name = name;
            player.transform.position = position;
            player.transform.rotation = rotation;
            createdObjects.Add(player);

            Type identityType = RequireGlobalType("MetaverseNetworkIdentity");
            Component identity = player.GetComponent(identityType);
            Assert.IsNotNull(identity, "Production player prefab must carry MetaverseNetworkIdentity");
            InvokeInstance(identity, "SetLocalPlayer", true);
            Assert.IsTrue((bool)GetMemberValue(identity, "IsLocalPlayer"),
                "MetaverseNetworkIdentity.SetLocalPlayer(true) must mark the probe local");

            Type applierType = RequireGameType("MetaAvatarApplier");
            Component applier = player.GetComponent(applierType);
            Assert.IsNotNull(applier, "Production player prefab must carry MetaAvatarApplier");

            // Test isolation (same as the EditMode probe): prevent Start/OnEnable from
            // applying a persisted or bundled default avatar before our explicit apply.
            // The production downloader/importer/applier/G7/initializer path itself is
            // invoked unmodified.
            SetPrivateField(applier, "persistLocalSelection", false);
            SetPrivateField(applier, "initialized", true);
            return player;
        }

        static IEnumerator SettleOnGround(GameObject player)
        {
            CharacterController controller = player.GetComponent<CharacterController>();
            Assert.IsNotNull(controller, "SettleOnGround requires CharacterController");
            Physics.SyncTransforms();
            yield return null;

            Vector3 origin = player.transform.position + Vector3.up * 5f;
            RaycastHit[] hits = Physics.RaycastAll(origin, Vector3.down, 20f, ~0, QueryTriggerInteraction.Ignore);
            float groundY = float.NaN;
            float bestDistance = float.MaxValue;
            for (int i = 0; i < hits.Length; i++)
            {
                Collider collider = hits[i].collider;
                if (collider == null) continue;
                if (collider.transform == player.transform || collider.transform.IsChildOf(player.transform))
                    continue;
                if (hits[i].distance < bestDistance)
                {
                    bestDistance = hits[i].distance;
                    groundY = hits[i].point.y;
                }
            }
            Assert.IsFalse(float.IsNaN(groundY), "Test ground collider must exist beneath the player");
            float halfHeight = Mathf.Max(controller.height * 0.5f, controller.radius);
            player.transform.position = new Vector3(
                player.transform.position.x, groundY + halfHeight, player.transform.position.z);
            Physics.SyncTransforms();
            yield return null;
            yield return null;
        }

        sealed class RigStats
        {
            public int SkinnedRenderers;
            public int ValidSkinnedRenderers;
            public int MeshRenderers;
            public int Vertices;
            public int Triangles;
            public int UniqueBones;
            public int BoneRefs;
            public bool AllRootBonesInsideModel = true;
            public bool AllWeightsValid = true;
            public Vector3 BoundsSize;
            public string TopLevelChildren;
        }

        static RigStats InspectRig(GameObject model)
        {
            var stats = new RigStats();
            SkinnedMeshRenderer[] smrs = model.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            stats.SkinnedRenderers = smrs.Length;
            stats.MeshRenderers = model.GetComponentsInChildren<MeshRenderer>(true).Length;
            var uniqueBones = new HashSet<Transform>();
            Bounds? combined = null;
            foreach (SkinnedMeshRenderer smr in smrs)
            {
                Mesh mesh = smr != null ? smr.sharedMesh : null;
                Transform[] bones = smr != null ? smr.bones : null;
                int boneCount = bones != null ? bones.Length : 0;
                int vertexCount = mesh != null ? mesh.vertexCount : 0;
                int bindposeCount = mesh != null && mesh.bindposes != null ? mesh.bindposes.Length : 0;
                int weightCount = mesh != null && mesh.boneWeights != null ? mesh.boneWeights.Length : 0;
                bool valid = smr != null && mesh != null && vertexCount > 0 && boneCount > 0 &&
                             smr.rootBone != null && bindposeCount == boneCount && weightCount == vertexCount;
                if (smr != null && smr.rootBone != null && smr.rootBone.IsChildOf(model.transform))
                {
                    // valid location
                }
                else
                {
                    stats.AllRootBonesInsideModel = false;
                    valid = false;
                }
                if (bones != null)
                {
                    for (int b = 0; b < bones.Length; b++)
                    {
                        if (bones[b] == null || !bones[b].IsChildOf(model.transform))
                        {
                            valid = false;
                            stats.AllRootBonesInsideModel = false;
                            continue;
                        }
                        uniqueBones.Add(bones[b]);
                    }
                }
                if (mesh != null && mesh.boneWeights != null)
                {
                    foreach (BoneWeight w in mesh.boneWeights)
                    {
                        float sum = w.weight0 + w.weight1 + w.weight2 + w.weight3;
                        if (float.IsNaN(sum) || sum < 0.99f || sum > 1.01f)
                        {
                            stats.AllWeightsValid = false;
                            valid = false;
                            break;
                        }
                        if ((w.weight0 > 0f && (w.boneIndex0 < 0 || w.boneIndex0 >= boneCount)) ||
                            (w.weight1 > 0f && (w.boneIndex1 < 0 || w.boneIndex1 >= boneCount)) ||
                            (w.weight2 > 0f && (w.boneIndex2 < 0 || w.boneIndex2 >= boneCount)) ||
                            (w.weight3 > 0f && (w.boneIndex3 < 0 || w.boneIndex3 >= boneCount)))
                        {
                            stats.AllWeightsValid = false;
                            valid = false;
                            break;
                        }
                    }
                }
                else
                {
                    stats.AllWeightsValid = false;
                    valid = false;
                }
                if (valid) stats.ValidSkinnedRenderers++;
                stats.Vertices += vertexCount;
                stats.Triangles += mesh != null && mesh.triangles != null ? mesh.triangles.Length / 3 : 0;
                stats.BoneRefs += boneCount;
                if (smr != null && smr.enabled && smr.gameObject.activeInHierarchy)
                {
                    if (!combined.HasValue) combined = smr.bounds;
                    else
                    {
                        Bounds b = combined.Value;
                        b.Encapsulate(smr.bounds);
                        combined = b;
                    }
                }
            }
            stats.UniqueBones = uniqueBones.Count;
            stats.BoundsSize = combined.HasValue ? combined.Value.size : Vector3.zero;
            stats.TopLevelChildren = string.Join(", ",
                model.transform.Cast<Transform>().Select(t => t.name));
            return stats;
        }

        static Dictionary<string, string> CaptureIdentityFields(Component identity)
        {
            Type type = identity.GetType();
            string[] names =
            {
                "prefabId", "netId", "ownerConnectionId", "ownerConnectionIdText",
                "ownerUserId", "ownerPlayerId", "serverOwned", "localPlayer",
                "spawned", "isServer", "isClient", "hasAuthority"
            };
            var values = new Dictionary<string, string>();
            foreach (string name in names)
            {
                FieldInfo field = type.GetField(name, BindingFlags.NonPublic | BindingFlags.Instance);
                object value = field != null ? field.GetValue(identity) : null;
                values[name] = value != null ? value.ToString() : "<null>";
            }
            return values;
        }

        static void MeasureLocalPoseDelta(
            Transform[] transforms,
            Vector3[] basePos,
            Quaternion[] baseRot,
            out float maxPosDelta,
            out float maxRotDeltaDeg)
        {
            maxPosDelta = 0f;
            maxRotDeltaDeg = 0f;
            for (int i = 0; i < transforms.Length; i++)
            {
                Transform t = transforms[i];
                if (t == null) continue;
                float p = Vector3.Distance(t.localPosition, basePos[i]);
                float r = Quaternion.Angle(t.localRotation, baseRot[i]);
                if (p > maxPosDelta) maxPosDelta = p;
                if (r > maxRotDeltaDeg) maxRotDeltaDeg = r;
            }
        }

        static float MeasureMaxPosDelta(Transform[] transforms, Vector3[] basePos)
        {
            float max = 0f;
            for (int i = 0; i < transforms.Length; i++)
            {
                Transform t = transforms[i];
                if (t == null) continue;
                float p = Vector3.Distance(t.localPosition, basePos[i]);
                if (p > max) max = p;
            }
            return max;
        }

        static string RelativePath(Transform t, Transform root)
        {
            if (t == null) return "<null>";
            var parts = new List<string>();
            while (t != null)
            {
                parts.Add(t.name);
                if (t == root) break;
                t = t.parent;
            }
            if (t != root) return "<outside-model>:" + string.Join("/", parts.AsEnumerable().Reverse());
            parts.Reverse();
            return string.Join("/", parts);
        }

        static string AnimatorName(Animator animator) =>
            animator != null && animator.avatar != null ? animator.avatar.name : "<null>";

        static string ControllerName(Animator animator) =>
            animator != null && animator.runtimeAnimatorController != null
                ? animator.runtimeAnimatorController.name
                : "<null>";

        static bool AvatarUsable(Animator animator) =>
            animator != null && animator.avatar != null && animator.avatar.isValid;

        static bool AvatarHuman(Animator animator) =>
            animator != null && animator.avatar != null && animator.avatar.isHuman;

        static Type RequireGameType(string name)
        {
            Type type = GetGameType(name);
            Assert.IsNotNull(type, "Network_A.Avatar." + name + " runtime type must exist");
            return type;
        }

        static Type RequireGlobalType(string name)
        {
            Type type = GetGlobalType(name);
            Assert.IsNotNull(type, name + " runtime type must exist");
            return type;
        }

        static Type GetGameType(string name) => GetTypeFromAssemblies("Network_A.Avatar." + name);

        static Type GetGlobalType(string name) => GetTypeFromAssemblies(name);

        static Type GetTypeFromAssemblies(string fullName)
        {
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type t = assembly.GetType(fullName);
                if (t != null) return t;
            }
            return null;
        }

        static object InvokeStatic(Type type, string method, params object[] args)
        {
            MethodInfo chosen = FindMethod(type, method, args, BindingFlags.Public | BindingFlags.Static | BindingFlags.NonPublic);
            Assert.IsNotNull(chosen, "no compatible static method " + type.Name + "." + method +
                                     " with " + args.Length + " parameters");
            return chosen.Invoke(null, args);
        }

        static object InvokeInstance(object target, string method, params object[] args)
        {
            Assert.IsNotNull(target, "invoke target for " + method + " must not be null");
            Type type = target.GetType();
            MethodInfo chosen = FindMethod(type, method, args, BindingFlags.Public | BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(chosen, "no compatible instance method " + type.Name + "." + method +
                                     " with " + args.Length + " parameters");
            return chosen.Invoke(target, args);
        }

        static MethodInfo FindMethod(Type type, string method, object[] args, BindingFlags flags)
        {
            foreach (MethodInfo mi in type.GetMethods(flags))
            {
                if (mi.Name != method || mi.IsSpecialName) continue;
                ParameterInfo[] ps = mi.GetParameters();
                if (ps.Length != args.Length) continue;
                bool ok = true;
                for (int i = 0; i < ps.Length; i++)
                {
                    object a = args[i];
                    Type pt = ps[i].ParameterType;
                    if (a == null)
                    {
                        if (pt.IsValueType && Nullable.GetUnderlyingType(pt) == null)
                        {
                            ok = false;
                            break;
                        }
                    }
                    else if (!pt.IsInstanceOfType(a))
                    {
                        ok = false;
                        break;
                    }
                }
                if (ok) return mi;
            }
            return null;
        }

        static object GetMemberValue(object obj, string name)
        {
            if (obj == null) return null;
            Type t = obj.GetType();
            FieldInfo f = t.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (f != null) return f.GetValue(obj);
            PropertyInfo p = t.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            return p != null ? p.GetValue(obj, null) : null;
        }

        static void SetPrivateField(object target, string name, object value)
        {
            FieldInfo field = target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.IsNotNull(field, target.GetType().Name + "." + name + " field must exist for test isolation");
            field.SetValue(target, value);
        }

        static object TaskResult(Task task)
        {
            PropertyInfo result = task.GetType().GetProperty("Result");
            return result != null ? result.GetValue(task, null) : null;
        }

        static string TaskError(Task task)
        {
            if (task == null || task.Exception == null) return "<none>";
            return task.Exception.InnerException != null
                ? task.Exception.InnerException.Message
                : task.Exception.Message;
        }

        static IEnumerator WaitTask(Task task, float timeoutSeconds, string what)
        {
            float deadline = Time.realtimeSinceStartup + timeoutSeconds;
            while (!task.IsCompleted && Time.realtimeSinceStartup < deadline)
                yield return null;
            Assert.IsTrue(task.IsCompleted, what + " timed out after " + timeoutSeconds + "s");
        }

        static void InvalidateCache(string productId, string version, string folder)
        {
            Type type = GetGameType("AvatarCacheService");
            if (type == null) return;
            try
            {
                MethodInfo invalidate = FindMethod(type, "Invalidate",
                    new object[] { productId, version, folder },
                    BindingFlags.Public | BindingFlags.Static | BindingFlags.NonPublic);
                invalidate?.Invoke(null, new object[] { productId, version, folder });
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[MixamoRigPlayMode] cache invalidate failed: " + ex.Message);
            }
        }

        static void DeleteFileWithRetry(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try { File.Delete(path); return; }
                catch (IOException) { Thread.Sleep(100); }
                catch (UnauthorizedAccessException) { Thread.Sleep(100); }
            }
        }

        string JoinErrors() => string.Join(" | ", errorLogs);
    }
}
