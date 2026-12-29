# SERVER_Issue23_Avatar.md

Issue #23 — Avatar/skin code relay on Phase33A16B Dedicated Warm-Mode Server.
All changes are additive. Previous Phase33 limits preserved.

## 1. Field names (end-to-end on `presence / player_state`)

| Field | Type | Direction | Description |
|-------|------|-----------|-------------|
| `avatarCode` | string | client→server→clients | Skin avatar code "1".."4" (mock until api.model3d.ir) |
| `avatarRev` | string | client→server→clients | Optional revision / URL hash |

Both fields default to `string.Empty` when absent — old clients that omit them continue to work unchanged.

## 2. Example JSON (player_state broadcast)

```json
{
  "type": "player_state",
  "userId": "usr_123",
  "playerId": "plr_456",
  "userName": "player1",
  "connectionId": "conn_789",
  "roomId": "room_abc",
  "serverId": "srv_01",
  "sessionId": "sess_xyz",
  "sequence": 42,
  "clientTimestampUnixMs": 1730000000000,
  "serverTimestampUnixMs": 1730000001000,
  "px": 1.5, "py": 0.0, "pz": -3.2,
  "rx": 0, "ry": 0, "rz": 0, "rw": 1,
  "vx": 0, "vy": 0, "vz": 0,
  "avatarCode": "2",
  "avatarRev": "v1"
}
```

## 3. Server files touched (Phase33A16B_DedicatedWarmMode_Source)

### `Assets_Scripts_Network_A_GameServer_Gameplay_DedicatedPlayerStateStore.cs`

- `DedicatedPlayerStateRecord`: added `avatarCode` and `avatarRev` fields
- `UpdateState()`: copies `message.avatarCode` / `message.avatarRev` into the record

Marked with `// --- BEGIN Issue23 / SkinAvatar_Net (NEW) ---` / `// --- END ... ---`

### `Assets_Scripts_Network_A_GameServer_Gameplay_DedicatedGameMessageRouter.cs`

- `DedicatedPlayerStateMessageDto`: added `avatarCode` and `avatarRev` fields
- `DedicatedPlayerStateBroadcastDto`: added `avatarCode` and `avatarRev` fields
- `FromRecord()`: copies `record.avatarCode` / `record.avatarRev` into the broadcast DTO

Marked with `// --- BEGIN Issue23 / SkinAvatar_Net (NEW) ---` / `// --- END ... ---`

## 4. Compatibility

- `JsonUtility.FromJson` silently ignores missing JSON fields — old clients without `avatarCode`/`avatarRev` produce empty strings
- `JsonUtility.ToJson` writes the fields even when empty — new clients can parse them
- No existing message types were removed or modified except additive fields
- Warm-mode limits, auth, room join, ticket flows unchanged

## 5. How to run local dedicated warm-mode server

1. Open the Unity project `D:\Metaverse-Rang-World-3D-Multiverse-dev`
2. Ensure the Phase33A16B dedicated server scene is in the build settings
3. Run the dedicated server build (headless or with server-only scene)
4. Clients connect via WebSocket to the dedicated server
5. Client sends `player_state` with optional `avatarCode`/`avatarRev`
6. Server broadcasts `player_state` with avatar fields to room peers
7. Late joiners receive current `avatarCode` via room snapshot (`CreateRoomSnapshot`)

## 6. Client-side (Unity) — for reference

- Prefab: `Assets/Prefab/Grpc_Prefab/SkinAvatar_Net/SkinAvatar_Net.prefab`
- Editor: `Tools ▸ Meta ▸ Avatar ▸ Prepare SkinAvatar_Net Prefab` (strips Mirror/Invector, adds Network_A stack)
- Editor: `Tools ▸ Meta ▸ Avatar ▸ Wire Spawn to SkinAvatar_Net` (points G7ThreeDModeController spawn at SkinAvatar_Net)
- Runtime: `AvatarSelectManager.ApplyAvatarCodeFromServer(int code)` applies skin 1..4 on local player
- Network sync: `MetaAvatarNetSync` forces a `player_state` send on avatar change; `RealtimeRemotePlayerMovementView` applies avatar to remote players

## 7. Verification checklist

- [ ] Warm-mode server starts and accepts previous clients (no `avatarCode` required)
- [ ] Broadcast includes `avatarCode`/`avatarRev` when present
- [ ] Old clients without `avatarCode` field still move and connect
- [ ] New clients with `avatarCode` receive it in `player_state` broadcast
- [ ] Late joiners receive current `avatarCode` from room snapshot
- [ ] All new code wrapped in `// --- BEGIN Issue23 / SkinAvatar_Net (NEW) ---` markers
