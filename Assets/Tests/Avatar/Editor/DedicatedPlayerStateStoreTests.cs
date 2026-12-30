using System;
using System.Collections.Generic;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using Network_A.GameServer.Gameplay;
using Network_A.GameServer.Players;

namespace Network_A.Avatar.Tests
{
    public class DedicatedPlayerStateStoreTests
    {
        readonly List<GameObject> sceneObjects = new List<GameObject>();

        [SetUp]
        public void SetUp()
        {
            var go = new GameObject("TestStore");
            sceneObjects.Add(go);
            go.AddComponent<DedicatedPlayerStateStore>();
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var go in sceneObjects)
                if (go != null) UnityEngine.Object.DestroyImmediate(go);
            sceneObjects.Clear();
        }

        DedicatedPlayerStateStore Store => UnityEngine.Object.FindFirstObjectByType<DedicatedPlayerStateStore>();

        DedicatedPlayerSession MakeSession(string userId, string playerId, string roomId, string connectionId, long sequence = 1)
        {
            var session = new DedicatedPlayerSession
            {
                userId = userId,
                playerId = playerId,
                roomId = roomId,
                connectionId = connectionId,
                serverId = "server_1",
                sessionId = "session_1"
            };
            return session;
        }

        DedicatedPlayerStateMessageDto MakeMessage(long sequence, string avatarId = null, string avatarRev = null)
        {
            return new DedicatedPlayerStateMessageDto
            {
                type = "player_state",
                userId = "user_1",
                playerId = "player_1",
                roomId = "room_1",
                serverId = "server_1",
                sessionId = "session_1",
                sequence = sequence,
                timestampUnixMs = 1000,
                px = 0, py = 0, pz = 0,
                rx = 0, ry = 0, rz = 0, rw = 1,
                vx = 0, vy = 0, vz = 0,
                avatarId = avatarId,
                avatarRev = avatarRev
            };
        }

        [Test]
        public void UpdateState_StoresAvatarIdAndAvatarRev()
        {
            var store = Store;
            var session = MakeSession("u1", "p1", "r1", "c1", 1);
            var msg = MakeMessage(1, "prod_1422", "rev_7");

            var record = store.UpdateState(session, msg, 2000);

            Assert.IsNotNull(record);
            Assert.AreEqual("prod_1422", record.avatarId);
            Assert.AreEqual("rev_7", record.avatarRev);
        }

        [Test]
        public void UpdateState_MovementOnlyPreservesExistingAvatarFields()
        {
            var store = Store;
            var session = MakeSession("u1", "p1", "r1", "c1", 1);

            // First update with avatar
            var msgWithAvatar = MakeMessage(1, "prod_1422", "rev_7");
            store.UpdateState(session, msgWithAvatar, 2000);

            // Second update with movement only (no avatar fields)
            var msgMovementOnly = MakeMessage(2, null, null);
            var record = store.UpdateState(session, msgMovementOnly, 3000);

            Assert.IsNotNull(record);
            Assert.AreEqual("prod_1422", record.avatarId, "avatarId must be preserved on movement-only update");
            Assert.AreEqual("rev_7", record.avatarRev, "avatarRev must be preserved on movement-only update");
        }

        [Test]
        public void UpdateState_MovementOnlyWithEmptyStringsPreservesExistingAvatarFields()
        {
            var store = Store;
            var session = MakeSession("u1", "p1", "r1", "c1", 1);

            var msgWithAvatar = MakeMessage(1, "prod_1422", "rev_7");
            store.UpdateState(session, msgWithAvatar, 2000);

            var msgEmptyAvatar = MakeMessage(2, "", "");
            var record = store.UpdateState(session, msgEmptyAvatar, 3000);

            Assert.IsNotNull(record);
            Assert.AreEqual("prod_1422", record.avatarId, "avatarId must be preserved when empty strings sent");
            Assert.AreEqual("rev_7", record.avatarRev, "avatarRev must be preserved when empty strings sent");
        }

        [Test]
        public void UpdateState_RejectsStaleSequence()
        {
            var store = Store;
            var session = MakeSession("u1", "p1", "r1", "c1", 1);

            store.UpdateState(session, MakeMessage(5, "prod_a", "rev_a"), 2000);
            var record = store.UpdateState(session, MakeMessage(3, "prod_b", "rev_b"), 3000);

            Assert.IsNotNull(record);
            Assert.AreEqual("prod_a", record.avatarId, "stale sequence must not overwrite newer avatar");
            Assert.AreEqual("rev_a", record.avatarRev, "stale sequence must not overwrite newer revision");
            Assert.AreEqual("stale_or_duplicate_sequence", store.LastStateRejectReason);
        }

        [Test]
        public void UpdateState_AcceptsNewerSequence()
        {
            var store = Store;
            var session = MakeSession("u1", "p1", "r1", "c1", 1);

            store.UpdateState(session, MakeMessage(1, "prod_a", "rev_a"), 2000);
            var record = store.UpdateState(session, MakeMessage(5, "prod_b", "rev_b"), 3000);

            Assert.IsNotNull(record);
            Assert.AreEqual("prod_b", record.avatarId, "newer sequence must overwrite older avatar");
            Assert.AreEqual("rev_b", record.avatarRev, "newer sequence must overwrite older revision");
        }

        [Test]
        public void TryUpdateState_ReturnsFalseForStaleAndTrueForNewer()
        {
            var store = Store;
            var session = MakeSession("u1", "p1", "r1", "c1", 1);

            bool acceptedFirst = store.TryUpdateState(
                session, MakeMessage(5, "prod_a", "rev_a"), 2000, out var firstRecord);
            Assert.IsTrue(acceptedFirst);
            Assert.IsNotNull(firstRecord);

            bool acceptedStale = store.TryUpdateState(
                session, MakeMessage(3, "prod_b", "rev_b"), 3000, out var staleRecord);
            Assert.IsFalse(acceptedStale, "a stale sequence must not be accepted for broadcast");
            Assert.IsNotNull(staleRecord);
            Assert.AreEqual("prod_a", staleRecord.avatarId);

            bool acceptedNewer = store.TryUpdateState(
                session, MakeMessage(6, "prod_c", "rev_c"), 4000, out var newerRecord);
            Assert.IsTrue(acceptedNewer);
            Assert.IsNotNull(newerRecord);
            Assert.AreEqual("prod_c", newerRecord.avatarId);
        }

        [Test]
        public void PlayerStateDtos_JsonRoundTrip_PreservesAvatarFields()
        {
            var message = new DedicatedPlayerStateMessageDto
            {
                type = "player_state",
                sequence = 9,
                avatarId = "1424",
                avatarRev = "v9"
            };

            string messageJson = JsonUtility.ToJson(message);
            var parsedMessage = JsonUtility.FromJson<DedicatedPlayerStateMessageDto>(messageJson);
            Assert.AreEqual("1424", parsedMessage.avatarId);
            Assert.AreEqual("v9", parsedMessage.avatarRev);

            var record = new DedicatedPlayerStateRecord
            {
                sequence = 9,
                avatarId = "1424",
                avatarRev = "v9"
            };

            var broadcast = DedicatedPlayerStateBroadcastDto.FromRecord(record);
            string broadcastJson = JsonUtility.ToJson(broadcast);
            var parsedBroadcast = JsonUtility.FromJson<DedicatedPlayerStateBroadcastDto>(broadcastJson);
            Assert.AreEqual("1424", parsedBroadcast.avatarId);
            Assert.AreEqual("v9", parsedBroadcast.avatarRev);
        }

        [Test]
        public void GetByConnectionId_ReturnsStoredRecord()
        {
            var store = Store;
            var session = MakeSession("u1", "p1", "r1", "c1", 1);
            var msg = MakeMessage(1, "prod_1422", "rev_7");

            store.UpdateState(session, msg, 2000);

            var record = store.GetByConnectionId("c1");
            Assert.IsNotNull(record);
            Assert.AreEqual("prod_1422", record.avatarId);
            Assert.AreEqual("rev_7", record.avatarRev);
        }

        [Test]
        public void UpdateState_HandlesNullAvatarFieldsGracefully()
        {
            var store = Store;
            var session = MakeSession("u1", "p1", "r1", "c1", 1);

            var msg = MakeMessage(1, null, null);
            var record = store.UpdateState(session, msg, 2000);

            Assert.IsNotNull(record);
            Assert.AreEqual(string.Empty, record.avatarId);
            Assert.AreEqual(string.Empty, record.avatarRev);
        }

        [Test]
        public void RebindConnectionForUser_PreservesAvatarFields()
        {
            var store = Store;
            var session1 = MakeSession("u1", "p1", "r1", "c1", 1);
            store.UpdateState(session1, MakeMessage(1, "prod_1422", "rev_7"), 2000);

            var session2 = MakeSession("u1", "p1", "r1", "c2", 1);
            var result = store.RebindConnectionForUser(session2, "reconnect_rebind");

            Assert.IsTrue(result);
            var record = store.GetByConnectionId("c2");
            Assert.IsNotNull(record);
            Assert.AreEqual("prod_1422", record.avatarId, "avatarId must survive reconnect rebind");
            Assert.AreEqual("rev_7", record.avatarRev, "avatarRev must survive reconnect rebind");
        }
    }
}
