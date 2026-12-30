using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Network_A.Avatar;
using Network_A.DedicatedGameServer.Client;

namespace Network_A.Avatar.Tests
{
    public class DedicatedRemotePlayerAvatarSyncTests
    {
        readonly List<GameObject> sceneObjects = new List<GameObject>();
        GameObject playersRoot;
        G7ThreeDModeController threeD;
        DedicatedRemotePlayerViewController controller;
        DedicatedRemotePlayerStateReceiver receiver;

        [SetUp]
        public void SetUp()
        {
            playersRoot = new GameObject("Dedicated_Players_Root");
            sceneObjects.Add(playersRoot);

            var controllerGo = new GameObject("DedicatedRemotePlayerViewController_Test");
            sceneObjects.Add(controllerGo);

            threeD = controllerGo.AddComponent<G7ThreeDModeController>();
            SetField(threeD, "playersRoot", playersRoot.transform);
            SetField(threeD, "showPlayerNameTexts", false);
            SetField(threeD, "isThreeDModeActive", true);

            receiver = controllerGo.AddComponent<DedicatedRemotePlayerStateReceiver>();
            SetField(receiver, "logRemotePlayerState", false);
            SetField(receiver, "logPlayerJoined", false);
            SetField(receiver, "logPlayerLeft", false);
            SetField(receiver, "logMessageFormat", false);

            controller = controllerGo.AddComponent<DedicatedRemotePlayerViewController>();
            SetField(controller, "threeDModeController", threeD);
            SetField(controller, "remoteStateReceiver", receiver);
            SetField(controller, "verboseLogs", false);
            SetField(controller, "emitJoinedFromFirstDedicatedState", false);
            SetField(controller, "emitDedicatedPresenceUiEvents", false);
        }

        [TearDown]
        public void TearDown()
        {
            for (int i = 0; i < sceneObjects.Count; i++)
            {
                if (sceneObjects[i] != null) UnityEngine.Object.DestroyImmediate(sceneObjects[i]);
            }

            sceneObjects.Clear();
        }

        [Test]
        public void LocalCommit_PublishesNewRevision_ButDropsUnchangedDuplicate()
        {
            var player = new GameObject("Local_Player_LocalCommitTest");
            sceneObjects.Add(player);
            player.AddComponent<MetaAvatarApplier>();
            var netSync = player.AddComponent<MetaAvatarNetSync>();
            var publisher = player.AddComponent<FakeLocalAvatarPublisher>();
            netSync.BindLocalPublisher(publisher);

            netSync.CommitSelectedProductId("1424", "v1");
            netSync.CommitSelectedProductId("1424", "v1");

            Assert.AreEqual(1, publisher.PublishCount,
                "identical local selections must publish only once");
            Assert.AreEqual("1424", publisher.LastAvatarId);
            Assert.AreEqual("v1", publisher.LastAvatarRevision);

            netSync.CommitSelectedProductId("1424", "v2");

            Assert.AreEqual(2, publisher.PublishCount,
                "a revision change for the same product must publish again");
            Assert.AreEqual("1424", netSync.SelectedProductId);
            Assert.AreEqual("v2", netSync.SelectedProductRevision);
            Assert.AreEqual("v2", publisher.LastAvatarRevision);
        }

        [Test]
        public void ReceiverAndLateJoinSnapshot_PreserveAndApplyRemoteAvatar_Once()
        {
            var remote = CreateRemote("remote_late", new[] { "skin_avatar_1" });
            var applier = remote.GetComponent<MetaAvatarApplier>();
            var netSync = remote.GetComponent<MetaAvatarNetSync>();

            InvokePrivate(receiver, "HandlePlayerState", BuildStateJson(
                "remote_late", sequence: 1, avatarId: "skin_avatar_1", avatarRev: "3"));

            var stored = receiver.GetRemoteState("remote_late");
            Assert.IsNotNull(stored);
            Assert.AreEqual("skin_avatar_1", stored.avatarId);
            Assert.AreEqual("3", stored.avatarRev);

            InvokePrivate(receiver, "HandlePlayerState", BuildStateJson(
                "remote_late", sequence: 2, avatarId: null, avatarRev: null, px: 5f));

            stored = receiver.GetRemoteState("remote_late");
            Assert.IsNotNull(stored);
            Assert.AreEqual("skin_avatar_1", stored.avatarId,
                "movement-only state updates must preserve the cached avatar id");
            Assert.AreEqual("3", stored.avatarRev,
                "movement-only state updates must preserve the cached avatar revision");
            Assert.AreEqual(5f, stored.px);

            int applyCount = 0;
            applier.OnAvatarApplied += _ => applyCount++;

            // This is the same snapshot path used after dedicated auth/reconnect.
            InvokePrivate(controller, "ApplyReceiverSnapshot");
            InvokePrivate(controller, "ApplyReceiverSnapshot");

            Assert.AreEqual("skin_avatar_1", applier.CurrentAvatarId,
                "the late-join snapshot must apply the avatar visual on the remote player");
            Assert.AreEqual("skin_avatar_1", netSync.SelectedProductId);
            Assert.AreEqual("3", netSync.SelectedProductRevision);
            Assert.AreEqual(1, applyCount,
                "replaying the same snapshot must not reapply the remote avatar");
            AssertDictionaryContains("dict_remoteAvatarIdByPlayerId", "remote_late");
            AssertDictionaryContains("dict_remoteAvatarRevByPlayerId", "remote_late");
            AssertDictionaryContains("dict_appliedRemoteAvatarKeyByPlayerId", "remote_late");
        }

        [Test]
        public void RemoteApplyFailure_DoesNotPoisonCache_AndRetriesOnNextState()
        {
            var remote = CreateRemote("remote_retry", Array.Empty<string>());
            var applier = remote.GetComponent<MetaAvatarApplier>();
            var netSync = remote.GetComponent<MetaAvatarNetSync>();

            // Hold the production per-player apply lock so the Meta3D apply fails
            // deterministically before any download/network activity starts.
            int heldPlayerId = 0;
            SemaphoreSlim heldLock = AcquireAvatarApplyLock(remote, out heldPlayerId);
            try
            {
                InvokePrivate(controller, "HandleRemotePlayerStateReceived", MakeState(
                    "remote_retry", "1422", "rev1", sequence: 1));
            }
            finally
            {
                ReleaseAvatarApplyLock(heldPlayerId, heldLock);
            }

            Assert.IsTrue(string.IsNullOrEmpty(applier.CurrentAvatarId),
                "a failed apply must leave the previous visual state untouched");
            Assert.IsTrue(string.IsNullOrEmpty(netSync.SelectedProductId));
            Assert.IsFalse(GetDictionary("dict_appliedRemoteAvatarKeyByPlayerId").Contains("remote_retry"),
                "a failed apply must not be recorded as an applied selection");

            var visual = remote.transform.Find("Visual");
            Assert.IsNotNull(visual);
            var model = new GameObject("Model_1422");
            model.transform.SetParent(visual, false);
            SetField(applier, "entries", new[]
            {
                new MetaAvatarApplier.AvatarVisualEntry
                {
                    avatarId = "1422",
                    target = model,
                    instantiatePrefab = false
                }
            });

            InvokePrivate(controller, "HandleRemotePlayerStateReceived", MakeState(
                "remote_retry", "1422", "rev1", sequence: 2));

            Assert.AreEqual("1422", applier.CurrentAvatarId,
                "the next state update must retry and apply the now-available visual");
            Assert.AreEqual("1422", netSync.SelectedProductId);
            Assert.AreEqual("rev1", netSync.SelectedProductRevision);
            AssertDictionaryContains("dict_appliedRemoteAvatarKeyByPlayerId", "remote_retry");

            int applyCount = 0;
            applier.OnAvatarApplied += _ => applyCount++;
            InvokePrivate(controller, "HandleRemotePlayerStateReceived", MakeState(
                "remote_retry", "1422", "rev1", sequence: 3));

            Assert.AreEqual(0, applyCount,
                "once confirmed applied, the same selected avatar/rev must be deduplicated");
        }

        [Test]
        public void RemoteRemoval_ClearsAvatarCaches_AndRejoinDoesNotReuseStaleAvatar()
        {
            var oldRemote = CreateRemote("remote_leave", new[] { "skin_avatar_a", "skin_avatar_b" });
            InvokePrivate(controller, "HandleRemotePlayerStateReceived", MakeState(
                "remote_leave", "skin_avatar_a", "1", sequence: 1));

            Assert.AreEqual("skin_avatar_a", oldRemote.GetComponent<MetaAvatarApplier>().CurrentAvatarId);
            AssertDictionaryContains("dict_remoteAvatarIdByPlayerId", "remote_leave");
            AssertDictionaryContains("dict_remoteAvatarRevByPlayerId", "remote_leave");
            AssertDictionaryContains("dict_lastLoggedRemoteAvatarIdByPlayerId", "remote_leave");
            AssertDictionaryContains("dict_appliedRemoteAvatarKeyByPlayerId", "remote_leave");

            // G7ThreeDModeController uses Object.Destroy, which is valid only at runtime.
            LogAssert.Expect(LogType.Error, new Regex("Destroy may not be called from edit mode"));
            InvokePrivate(controller, "RemoveRemotePlayerFromDedicatedView", "remote_leave", "test_leave");

            AssertDictionaryDoesNotContain("dict_remoteAvatarIdByPlayerId", "remote_leave");
            AssertDictionaryDoesNotContain("dict_remoteAvatarRevByPlayerId", "remote_leave");
            AssertDictionaryDoesNotContain("dict_lastLoggedRemoteAvatarIdByPlayerId", "remote_leave");
            AssertDictionaryDoesNotContain("dict_appliedRemoteAvatarKeyByPlayerId", "remote_leave");

            var newRemote = CreateRemote("remote_leave", new[] { "skin_avatar_a", "skin_avatar_b" });
            InvokePrivate(controller, "HandleRemotePlayerStateReceived", MakeState(
                "remote_leave", null, null, sequence: 2));

            Assert.IsTrue(string.IsNullOrEmpty(newRemote.GetComponent<MetaAvatarApplier>().CurrentAvatarId),
                "a fresh join with no avatar in state must not reapply the removed player's old avatar");

            InvokePrivate(controller, "HandleRemotePlayerStateReceived", MakeState(
                "remote_leave", "skin_avatar_b", "2", sequence: 3));

            Assert.AreEqual("skin_avatar_b", newRemote.GetComponent<MetaAvatarApplier>().CurrentAvatarId,
                "a rejoining player must be able to apply a new avatar");
            Assert.AreEqual("skin_avatar_b", newRemote.GetComponent<MetaAvatarNetSync>().SelectedProductId);
            Assert.AreEqual("2", newRemote.GetComponent<MetaAvatarNetSync>().SelectedProductRevision);
        }

        [Test]
        public void ForceClear_WithSceneClearDisabled_StillClearsAvatarCaches()
        {
            CreateRemote("remote_clear_disabled", new[] { "skin_avatar_a" });
            InvokePrivate(controller, "HandleRemotePlayerStateReceived", MakeState(
                "remote_clear_disabled", "skin_avatar_a", "1", sequence: 1));

            InvokePrivate(controller, "ForceClearRemotePlayersAfterDedicatedDisconnect",
                "test_reason", false, "test_source");

            AssertAllAvatarCachesEmpty(
                "force clear must clear avatar caches even when scene remote clearing is disabled");
            Assert.IsTrue(threeD.TryGetRemotePlayerObject("remote_clear_disabled", out GameObject preservedRemote) &&
                          preservedRemote != null,
                "the scene remote is intentionally left intact when shouldClearSceneRemotes is false");
        }

        [Test]
        public void ForceClear_WithSceneClearEnabled_ClearsAvatarCachesAndRemoteMap()
        {
            CreateRemote("remote_clear_enabled", new[] { "skin_avatar_b" });
            InvokePrivate(controller, "HandleRemotePlayerStateReceived", MakeState(
                "remote_clear_enabled", "skin_avatar_b", "1", sequence: 1));

            // G7 removal destroys the mapped player, and the fallback scene sweep destroys its view.
            LogAssert.Expect(LogType.Error, new Regex("Destroy may not be called from edit mode"));
            LogAssert.Expect(LogType.Error, new Regex("Destroy may not be called from edit mode"));
            InvokePrivate(controller, "ForceClearRemotePlayersAfterDedicatedDisconnect",
                "test_reason", true, "test_source");

            AssertAllAvatarCachesEmpty("force clear with scene removal must clear all avatar caches");
            Assert.IsFalse(threeD.TryGetRemotePlayerObject("remote_clear_enabled", out _),
                "the remote player must be removed from the 3D controller map");
        }

        [Test]
        public void PermanentReconnectFailure_ClearsAllAvatarCachesAndRemoteMap()
        {
            CreateRemote("remote_clear_permanent", new[] { "skin_avatar_c" });
            InvokePrivate(controller, "HandleRemotePlayerStateReceived", MakeState(
                "remote_clear_permanent", "skin_avatar_c", "1", sequence: 1));

            LogAssert.Expect(LogType.Error, new Regex("Destroy may not be called from edit mode"));
            InvokePrivate(controller, "HandleRealtimeReconnectFailedPermanently",
                "test_permanent_reconnect_failure");

            AssertAllAvatarCachesEmpty(
                "permanent reconnect failure cleanup must clear all avatar caches");
            Assert.IsFalse(threeD.TryGetRemotePlayerObject("remote_clear_permanent", out _),
                "the remote player must be removed from the 3D controller map");
        }

        static SemaphoreSlim AcquireAvatarApplyLock(GameObject player, out int playerId)
        {
            MethodInfo method = typeof(AvatarApplyService).GetMethod(
                "TryAcquirePlayerLock", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.IsNotNull(method, "AvatarApplyService.TryAcquirePlayerLock must exist");
            object[] args = { player, 0 };
            SemaphoreSlim held = method.Invoke(null, args) as SemaphoreSlim;
            playerId = (int)args[1];
            Assert.IsNotNull(held, "the test must own the per-player avatar apply lock");
            return held;
        }

        static void ReleaseAvatarApplyLock(int playerId, SemaphoreSlim held)
        {
            if (held == null) return;
            MethodInfo method = typeof(AvatarApplyService).GetMethod(
                "ReleasePlayerLock", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.IsNotNull(method, "AvatarApplyService.ReleasePlayerLock must exist");
            method.Invoke(null, new object[] { playerId, held });
        }

        GameObject CreateRemote(string playerId, string[] avatarIds)
        {
            var remote = new GameObject("Remote_Player_" + playerId);
            remote.transform.SetParent(playersRoot.transform, false);
            sceneObjects.Add(remote);

            var visual = new GameObject("Visual");
            visual.transform.SetParent(remote.transform, false);

            var entries = new MetaAvatarApplier.AvatarVisualEntry[avatarIds != null ? avatarIds.Length : 0];
            for (int i = 0; i < entries.Length; i++)
            {
                var model = new GameObject("Model_" + avatarIds[i]);
                model.transform.SetParent(visual.transform, false);
                entries[i] = new MetaAvatarApplier.AvatarVisualEntry
                {
                    avatarId = avatarIds[i],
                    target = model,
                    instantiatePrefab = false
                };
            }

            var applier = remote.AddComponent<MetaAvatarApplier>();
            SetField(applier, "visualRoot", visual.transform);
            SetField(applier, "entries", entries);

            remote.AddComponent<MetaAvatarNetSync>();

            IDictionary remoteMap = GetPrivateDictionary(threeD, "dict_RemotePlayersByUserId");
            remoteMap[playerId] = remote;
            return remote;
        }

        DedicatedRemotePlayerState MakeState(
            string playerId,
            string avatarId,
            string avatarRev,
            long sequence)
        {
            return new DedicatedRemotePlayerState
            {
                type = "player_state",
                playerId = playerId,
                userId = playerId,
                roomId = "room_1",
                sequence = sequence,
                rw = 1f,
                avatarId = avatarId,
                avatarRev = avatarRev
            };
        }

        static string BuildStateJson(
            string playerId,
            long sequence,
            string avatarId,
            string avatarRev,
            float px = 0f)
        {
            var state = new DedicatedRemotePlayerState
            {
                type = "player_state",
                playerId = playerId,
                userId = playerId,
                roomId = "room_1",
                sequence = sequence,
                px = px,
                rw = 1f,
                avatarId = avatarId,
                avatarRev = avatarRev
            };
            return JsonUtility.ToJson(state);
        }

        void AssertAllAvatarCachesEmpty(string message)
        {
            Assert.AreEqual(0, GetDictionary("dict_remoteAvatarIdByPlayerId").Count, message);
            Assert.AreEqual(0, GetDictionary("dict_remoteAvatarRevByPlayerId").Count, message);
            Assert.AreEqual(0, GetDictionary("dict_lastLoggedRemoteAvatarIdByPlayerId").Count, message);
            Assert.AreEqual(0, GetDictionary("dict_appliedRemoteAvatarKeyByPlayerId").Count, message);
        }

        void AssertDictionaryContains(string fieldName, string key, string message = null)
        {
            Assert.IsTrue(GetDictionary(fieldName).Contains(key), message ?? fieldName + " must contain " + key);
        }

        void AssertDictionaryDoesNotContain(string fieldName, string key)
        {
            Assert.IsFalse(GetDictionary(fieldName).Contains(key), fieldName + " must not contain " + key);
        }

        IDictionary GetDictionary(string fieldName)
        {
            return GetPrivateDictionary(controller, fieldName);
        }

        static IDictionary GetPrivateDictionary(object target, string fieldName)
        {
            object value = GetPrivateField(target, fieldName);
            var dictionary = value as IDictionary;
            Assert.IsNotNull(dictionary, target.GetType().Name + "." + fieldName + " must be a dictionary");
            return dictionary;
        }

        static object InvokePrivate(object target, string methodName, params object[] args)
        {
            Type type = target.GetType();
            MethodInfo method = null;
            MethodInfo[] methods = type.GetMethods(BindingFlags.Instance | BindingFlags.NonPublic);
            for (int i = 0; i < methods.Length; i++)
            {
                if (methods[i].Name == methodName && methods[i].GetParameters().Length == args.Length)
                {
                    method = methods[i];
                    break;
                }
            }

            Assert.IsNotNull(method, type.Name + "." + methodName + " must exist");
            try
            {
                return method.Invoke(target, args);
            }
            catch (TargetInvocationException ex)
            {
                throw ex.InnerException ?? ex;
            }
        }

        static void SetField(object target, string fieldName, object value)
        {
            FieldInfo field = target.GetType().GetField(
                fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, target.GetType().Name + "." + fieldName + " must exist");
            field.SetValue(target, value);
        }

        static object GetPrivateField(object target, string fieldName)
        {
            FieldInfo field = target.GetType().GetField(
                fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, target.GetType().Name + "." + fieldName + " must exist");
            return field.GetValue(target);
        }
    }
}
