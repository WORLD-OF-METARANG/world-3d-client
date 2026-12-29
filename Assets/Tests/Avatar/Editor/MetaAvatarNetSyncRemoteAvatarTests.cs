using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Network_A.Avatar;
using Network_A.GameIntegration.Movement;

namespace Network_A.Avatar.Tests
{
    public class FakeLocalAvatarPublisher : MonoBehaviour, ILocalAvatarPublisher
    {
        public int PublishCount { get; private set; }
        public string LastAvatarId { get; private set; } = string.Empty;
        public string LastAvatarRevision { get; private set; } = string.Empty;

        public void PublishLocalAvatar(string avatarId, string avatarRevision)
        {
            PublishCount++;
            LastAvatarId = avatarId ?? string.Empty;
            LastAvatarRevision = avatarRevision ?? string.Empty;
        }
    }

    public class MetaAvatarNetSyncRemoteAvatarTests
    {
        readonly List<GameObject> sceneObjects = new List<GameObject>();

        [SetUp]
        public void SetUp()
        {
            var go = new GameObject("TestNetSync");
            sceneObjects.Add(go);
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var go in sceneObjects)
                if (go != null) UnityEngine.Object.DestroyImmediate(go);
            sceneObjects.Clear();
        }

        [Test]
        public void CommitSelectedProductId_PropagatesToMovementSender()
        {
            var player = new GameObject("Local_Player_Test");
            sceneObjects.Add(player);
            player.AddComponent<MetaAvatarApplier>();
            var netSync = player.AddComponent<MetaAvatarNetSync>();
            var sender = player.AddComponent<RealtimePlayerMovementSender>();

            netSync.MovementSender = sender;

            netSync.CommitSelectedProductId("1422", "7");

            Assert.AreEqual("1422", netSync.SelectedProductId);
            Assert.AreEqual("7", netSync.SelectedProductRevision);
            Assert.AreEqual("1422", sender.AvatarId);
            Assert.AreEqual("7", sender.AvatarRevision);
        }

        [Test]
        public void CommitSelectedProductId_EmptyId_IsHandledSafely()
        {
            var player = new GameObject("Local_Player_TestEmpty");
            sceneObjects.Add(player);
            player.AddComponent<MetaAvatarApplier>();
            var netSync = player.AddComponent<MetaAvatarNetSync>();
            var sender = player.AddComponent<RealtimePlayerMovementSender>();

            netSync.MovementSender = sender;

            netSync.CommitSelectedProductId(null, null);

            Assert.AreEqual(string.Empty, netSync.SelectedProductId);
            Assert.AreEqual(string.Empty, sender.AvatarId);
        }

        [Test]
        public void CommitSelectedProductId_WhitespaceId_IsTrimmed()
        {
            var player = new GameObject("Local_Player_TestTrim");
            sceneObjects.Add(player);
            player.AddComponent<MetaAvatarApplier>();
            var netSync = player.AddComponent<MetaAvatarNetSync>();
            var sender = player.AddComponent<RealtimePlayerMovementSender>();

            netSync.MovementSender = sender;

            netSync.CommitSelectedProductId("  1422  ", "  7  ");

            Assert.AreEqual("1422", netSync.SelectedProductId);
            Assert.AreEqual("7", netSync.SelectedProductRevision);
            Assert.AreEqual("1422", sender.AvatarId);
            Assert.AreEqual("7", sender.AvatarRevision);
        }

        [Test]
        public void SameProductIdAndRevision_DoesNotForceResend()
        {
            var player = new GameObject("Local_Player_TestDup");
            sceneObjects.Add(player);
            player.AddComponent<MetaAvatarApplier>();
            var netSync = player.AddComponent<MetaAvatarNetSync>();
            var sender = player.AddComponent<RealtimePlayerMovementSender>();

            netSync.MovementSender = sender;

            netSync.CommitSelectedProductId("1422", "7");
            var firstSenderId = sender.AvatarId;

            // Commit same values again - should not force a new send (deduplication)
            netSync.CommitSelectedProductId("1422", "7");

            Assert.AreEqual(firstSenderId, sender.AvatarId);
        }

        [Test]
        public void CommitSelectedProductId_PrefersBoundAuthoritativePublisher()
        {
            var player = new GameObject("Local_Player_TestPublisher");
            sceneObjects.Add(player);
            player.AddComponent<MetaAvatarApplier>();
            var netSync = player.AddComponent<MetaAvatarNetSync>();
            var sender = player.AddComponent<RealtimePlayerMovementSender>();
            var publisher = player.AddComponent<FakeLocalAvatarPublisher>();

            netSync.MovementSender = sender;
            netSync.BindLocalPublisher(publisher);

            netSync.CommitSelectedProductId("1424", "v9");

            Assert.AreEqual(1, publisher.PublishCount);
            Assert.AreEqual("1424", publisher.LastAvatarId);
            Assert.AreEqual("v9", publisher.LastAvatarRevision);
            Assert.AreEqual(string.Empty, sender.AvatarId,
                "the fallback sender must not be used when an authoritative publisher is bound");
        }

        [Test]
        public void CommitSelectedProductId_DuplicateSelection_PublishesOnlyOnce()
        {
            var player = new GameObject("Local_Player_TestPublisherDup");
            sceneObjects.Add(player);
            player.AddComponent<MetaAvatarApplier>();
            var netSync = player.AddComponent<MetaAvatarNetSync>();
            var publisher = player.AddComponent<FakeLocalAvatarPublisher>();

            netSync.BindLocalPublisher(publisher);

            netSync.CommitSelectedProductId("1424", "v9");
            netSync.CommitSelectedProductId("1424", "v9");

            Assert.AreEqual(1, publisher.PublishCount,
                "an unchanged selection must not publish a redundant snapshot");
        }

        [Test]
        public void CommitSelectedProductId_RemotePlayer_DoesNotPublish()
        {
            var root = new GameObject("Dedicated_Players_Root");
            sceneObjects.Add(root);

            var remote = new GameObject("Remote_Player_Test");
            remote.transform.SetParent(root.transform, false);
            sceneObjects.Add(remote);

            remote.AddComponent<MetaAvatarApplier>();
            var netSync = remote.AddComponent<MetaAvatarNetSync>();
            var publisher = remote.AddComponent<FakeLocalAvatarPublisher>();

            netSync.BindLocalPublisher(publisher);

            netSync.CommitSelectedProductId("1424", "v9");

            Assert.AreEqual(0, publisher.PublishCount,
                "remote players must never publish a local avatar selection");
            Assert.AreEqual(string.Empty, netSync.SelectedProductId);
        }

        [Test]
        public void ApplyRemoteAvatarSelection_OnLocalPlayer_IsRejected()
        {
            var player = new GameObject("Local_Player_RemoteReject");
            sceneObjects.Add(player);
            player.AddComponent<MetaAvatarApplier>();
            var netSync = player.AddComponent<MetaAvatarNetSync>();
            var publisher = player.AddComponent<FakeLocalAvatarPublisher>();
            netSync.BindLocalPublisher(publisher);

            LogAssert.Expect(LogType.Warning, new Regex(
                @"^\[AvatarIssue23\] Remote avatar selection ignored for local player '.+'\.$"));

            // A mis-wired remote view must not overwrite the local player's selection.
            netSync.ApplyRemoteAvatarSelection("1424", "v9");

            Assert.AreEqual(string.Empty, netSync.SelectedProductId,
                "remote selection must not commit state on the local player");
            Assert.AreEqual(0, publisher.PublishCount,
                "remote selection must never publish a local selection");
        }

        [Test]
        public void ApplyRemoteAvatarAsync_OnLocalPlayer_IsRejected()
        {
            var player = new GameObject("Local_Player_RemoteAsyncReject");
            sceneObjects.Add(player);
            player.AddComponent<MetaAvatarApplier>();
            var netSync = player.AddComponent<MetaAvatarNetSync>();
            var publisher = player.AddComponent<FakeLocalAvatarPublisher>();
            netSync.BindLocalPublisher(publisher);

            LogAssert.Expect(LogType.Warning, new Regex(
                @"^\[AvatarIssue23\] Remote avatar apply ignored for local player '.+'\.$"));

            // The ownership guard must run before any download starts, so this call
            // completes synchronously without touching the network.
            Task<bool> task = netSync.ApplyRemoteAvatarAsync(
                "1424", "http://127.0.0.1:9/never-downloaded.zip", "v9");

            Assert.IsTrue(task.IsCompleted, "the ownership guard must short-circuit before any await");
            Assert.IsFalse(task.Result, "a remote apply on the local player must return false");
            Assert.AreEqual(string.Empty, netSync.SelectedProductId);
            Assert.AreEqual(0, publisher.PublishCount);
        }

        [Test]
        public void ApplyRemoteAvatarSelection_DuplicateInFlightSelection_DoesNotInvalidateCurrentApply()
        {
            var root = new GameObject("Dedicated_Players_Root");
            sceneObjects.Add(root);
            var remote = new GameObject("Remote_Player_DuplicateInFlight");
            remote.transform.SetParent(root.transform, false);
            sceneObjects.Add(remote);

            var netSync = remote.AddComponent<MetaAvatarNetSync>();
            var pendingApply = new TaskCompletionSource<bool>();
            SetPrivate(netSync, "inFlightProductId", "1424");
            SetPrivate(netSync, "inFlightProductRevision", "v9");
            SetPrivate(netSync, "remoteApplyGeneration", 7);
            SetPrivate(netSync, "remoteApplyTask", pendingApply.Task);

            netSync.ApplyRemoteAvatarSelection(" 1424 ", " v9 ");

            Assert.AreEqual(7, GetPrivate<int>(netSync, "remoteApplyGeneration"),
                "A duplicate network snapshot must not supersede the in-flight apply.");
            Assert.AreEqual("1424", GetPrivate<string>(netSync, "inFlightProductId"));
            Assert.AreEqual("v9", GetPrivate<string>(netSync, "inFlightProductRevision"));

            pendingApply.SetResult(false);
        }

        [Test]
        public void SetSelectedProductId_AppliesSkinBeforePublishingSelection()
        {
            var player = new GameObject("Local_Player_TestSkin");
            sceneObjects.Add(player);
            var visual = new GameObject("Visual");
            visual.transform.SetParent(player.transform, false);
            var skin = new GameObject("SkinAvatar_Model");
            skin.transform.SetParent(visual.transform, false);

            var applier = player.AddComponent<MetaAvatarApplier>();
            SetPrivate(applier, "visualRoot", visual.transform);
            SetPrivate(applier, "entries", new[]
            {
                new MetaAvatarApplier.AvatarVisualEntry
                {
                    avatarId = MetaAvatarSelectorUI.LocalSkinId,
                    target = skin,
                    instantiatePrefab = false
                }
            });

            var netSync = player.AddComponent<MetaAvatarNetSync>();
            var publisher = player.AddComponent<FakeLocalAvatarPublisher>();
            netSync.BindLocalPublisher(publisher);

            netSync.SetSelectedProductId(MetaAvatarSelectorUI.LocalSkinId, string.Empty);

            Assert.AreEqual(MetaAvatarSelectorUI.LocalSkinId, applier.CurrentAvatarId);
            Assert.AreEqual(MetaAvatarSelectorUI.LocalSkinId, netSync.SelectedProductId);
            Assert.AreEqual(string.Empty, netSync.SelectedProductRevision,
                "Switching back to the local Skin must clear the prior product revision.");
            Assert.AreEqual(1, publisher.PublishCount);
            Assert.AreEqual(MetaAvatarSelectorUI.LocalSkinId, publisher.LastAvatarId);
        }

        [UnityTest]
        public IEnumerator ApplyRemoteAvatarSelection_RemotePlayerWithChildApplier_AppliesWithoutPublishing()
        {
            var root = new GameObject("Dedicated_Players_Root");
            sceneObjects.Add(root);

            var remote = new GameObject("Remote_Player_ChildApplier");
            remote.transform.SetParent(root.transform, false);
            sceneObjects.Add(remote);

            var visual = new GameObject("Visual");
            visual.transform.SetParent(remote.transform, false);
            var model = new GameObject("SkinAvatar_Model");
            model.transform.SetParent(visual.transform, false);

            // The applier lives on a child, as in Player_Remote.prefab. Its IsLocalPlayer
            // walk must still see Dedicated_Players_Root and classify this as a remote.
            var applier = visual.AddComponent<MetaAvatarApplier>();

            // EditMode does not run Awake for non-ExecuteInEditMode components. Configure
            // the same state Awake would: a VisualRoot at the child and the default entry.
            SetPrivate(applier, "visualRoot", visual.transform);
            SetPrivate(applier, "entries", new[]
            {
                new MetaAvatarApplier.AvatarVisualEntry
                {
                    avatarId = "skin_avatar_1",
                    target = model,
                    instantiatePrefab = false
                }
            });

            var netSync = remote.AddComponent<MetaAvatarNetSync>();
            var publisher = remote.AddComponent<FakeLocalAvatarPublisher>();
            netSync.BindLocalPublisher(publisher);

            netSync.ApplyRemoteAvatarSelection("skin_avatar_1", "1");
            yield return null;

            Assert.IsFalse(applier.IsLocalPlayer, "child applier under a remote player must be non-local");
            Assert.AreEqual("skin_avatar_1", applier.CurrentAvatarId,
                "the remote player's child applier must resolve and apply the visual");
            Assert.AreEqual("skin_avatar_1", netSync.SelectedProductId,
                "the remote player stores its own received selection");
            Assert.AreEqual(0, publisher.PublishCount,
                "a remote player must not publish the received selection back to the network");
        }

        static void SetPrivate(object target, string fieldName, object value)
        {
            FieldInfo field = target.GetType().GetField(
                fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, target.GetType().Name + "." + fieldName + " must exist");
            field.SetValue(target, value);
        }

        static T GetPrivate<T>(object target, string fieldName)
        {
            FieldInfo field = target.GetType().GetField(
                fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, target.GetType().Name + "." + fieldName + " must exist");
            return (T)field.GetValue(target);
        }
    }
}
