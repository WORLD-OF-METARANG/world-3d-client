# README_AvatarApi — Issue #23: Meta 3D Avatar pipeline (api.model3d.ir)

Status: Phase 0 audit delivered. Implementation: see Assets/Scripts/Network_A/Avatar/.
Scope: login → Meta 3D token → list avatars → select → local apply → network sync → persist. Voice is OUT of scope (NoVoice).
This document replaces speculation with the actual audit of this repo.

## 1. Audit findings (PHASE 0)

| Area | Finding | File / Path |
|------|---------|-------------|
| Login / token storage | `AuthManager` (singleton, DontDestroyOnLoad). Access/refresh tokens encrypted in `PlayerPrefs` via `SecureTokenStorage` (keys `Network_A_AccessToken`, `Network_A_RefreshToken`). Login success → `AuthManager.Login_Init()` → `OnLoginReady` event. | Assets/Scripts/Network_A/Auth/AuthManager.cs:15, SecureTokenStorage.cs |
| Meta 3D token | NONE exists. No `api.model3d.ir` usage anywhere in repo. No `avatarId`/`avatarId` field in any DTO (only voice delta tests assert avatarId is NOT serialized). | grep "model3d\|api.model3d\|Meta3d" → 0 hits in Assets/Scripts |
| Auth API contract | gRPC-Web / native gRPC via `RequestManager` + `AuthProtoMapper` to the game server (`dev-world-3d.metarang.com` etc.). Not the Meta 3D system API. | Network_A/Auth/, Network_A/Core/ |
| Player prefab (local) | `Assets/Prefab/Grpc_Prefab/Player.prefab`: CharacterController + G7SimpleCylinderCharacterController + Animator + G7PlayerLocomotionAnimator (Local). Child `Visual` holds nested SkinAvatar prefab `3DModelAvatar1` (currently INACTIVE). No MainCamera on player. | Player.prefab:4, Visual at 7462714213415251347 |
| Remote prefab | `Assets/Prefab/Grpc_Prefab/Player_Remote.prefab`: CharacterController + G7SimpleCylinderCharacterController + MetaverseNetworkIdentity. NO visual, NO Animator, NO SkinAvatar. | Player_Remote.prefab |
| SkinAvatar source (archive, read-only) | `Assets/Before/MainAssets/sources/Prefabes/Avatares/SkinAvatar/SkinAvatar.prefab` — UI canvas prefab with a `Camera` tagged **MainCamera** (must NOT be ported) and `FRONT`/`BACK` meshes. | Before/.../SkinAvatar.prefab |
| SkinAvatar destination | `Assets/Prefab/Grpc_Prefab/Player/SkinAvatar/Avatar_1/Prefab/3DModelAvatar1.prefab` already copied (humanoid mixamorig skinned avatar, materials/textures locally re-bound). Migration documented in README_AvatarMigration.md (2026-10-26, verified in Unity 6000.2.6f2). | Grpc_Prefab/Player/SkinAvatar/ |
| Player state channel | `presence / player_state` (RealtimeChannels.Presence / RealtimeMessageTypes.PlayerState). Client sends via `GameServerClient.SendPlayerStateAsync`; server (`DedicatedGameMessageRouter.HandlePlayerStateAsync`) validates session, stores in `DedicatedPlayerStateStore`, broadcasts `DedicatedPlayerStateBroadcastDto` to the room. Untrusted client fields are NOT filtered server-side (pure JSON relay), but JsonUtility silently drops unknown fields → DTOs must be extended explicitly. | DedicatedGameMessageRouter.cs:712, DedicatedPlayerStateStore.cs:37 |
| Realtime DTOs (carry state) | `DedicatedPlayerStateMessageDto` (client→server) and `DedicatedPlayerStateBroadcastDto` (server→clients) carry px/py/pz/rx/ry/rz/rw/vx/vy/vz only. `RealtimeMovementSnapshot` + `RealtimeMovementPayloadJson` mirror these for the client-side integration path. | DedicatedGameMessageRouter.cs:1837, RealtimeMovementSnapshot.cs |
| Remote spawn path | `RealtimeGameplayRoomManager` binds `RealtimeRemotePlayerMovementRegistry`; registry instantiates `remotePlayerPrefab` (= Player_Remote.prefab in Grpc scenes) and applies `RealtimeMovementSnapshot` via `RealtimeRemotePlayerMovementView.ApplySnapshot`. | RealtimeGameplayRoomManager.cs:128, RealtimeRemotePlayerMovementRegistry.cs:236 |
| Local movement send | `RealtimePlayerMovementSender` (12 Hz, change-gated) calls `GameServerClient.SendPlayerStateAsync(playerId, position, rotation, velocity, sequence)` on `presence / player_state`. | RealtimePlayerMovementSender.cs:160 |
| Local gateway (NoVoice) | `D:\Metaverse-Rang-World-3D-Multiverse-gRPC\Metarang_Local_WebGL_Dev_Access_NoVoice` — Node http-proxy on 127.0.0.1:8787, health `GET /__metarang_local_proxy/health` → `{"success":true,...,"voiceEnabled":false,...}`, `/voice` → 404, game-ticket connection block rewritten, everything else proxied to upstream `https://dev-world-3d.metarang.com`. Does NOT proxy api.model3d.ir (CORS/proxy only if forced). | proxy-server.js:169 |
| Mirror | Present in Assets/Mirror but NOT used as primary transport (Network_A is gRPC-Web/WebSocket). No Mirror NetworkIdentity required for this feature; `MetaverseNetworkIdentity` is the project's own marker. | Assets/Mirror |
| Before compile risk | `Assets/Before` holds archive plugins (WebServer, Animated Flags, etc.). This task does not touch Before; no new before-usings added. | — |

## 2. Gap table

| # | Gap | Status |
|---|-----|--------|
| G1 | `IMeta3dAvatarTokenProvider` (TryGetToken / refresh-on-401) | Created (Phase 1) |
| G2 | Dedicated PlayerPrefs store for Meta 3D token (separate from game tokens) | Created (Phase 1) |
| G3 | `Meta3dAvatarApiClient`: UnityWebRequest, configurable base URL (default https://api.model3d.ir), Bearer token, timeout, error handling | Created (Phase 1) |
| G4 | Avatar DTOs (list + detail) | Created (Phase 1) |
| G5 | Editor test menu Tools/Meta/Avatar/Ping API | Created (Phase 1) |
| G6 | Wire login (`AuthManager.OnLoginReady`) → token acquisition hook point | Created (MetaAvatarAuthHook, stub - real endpoint plugs in) |
| G7 | Avatar selector UI: list / select / preview / confirm, empty/error/loading states | Created (Phase 2) |
| G8 | `avatarId` + `avatarRev` on `player_state` DTOs + server relay | Created (Phase 4) |
| G9 | Local apply: swap/activate avatar visual on `Player.prefab` Visual root without touching CharacterController/MainCamera | Created (Phase 3) |
| G10 | Remote apply: `RealtimeRemotePlayerMovementView` applies avatarId to remote visual | Created (Phase 4) |
| G11 | Late joiners: server snapshot (`DedicatedPlayerStateStore.CreateSnapshot` / `CreateRoomSnapshot`) already carries avatarId once DTO extended | Created (Phase 4) |
| G12 | Persist last avatarId per user (PlayerPrefs) + restore on next enter | Created (Phase 5) |
| G13 | SkinAvatar port complete (visual active on Player + Player_Remote) | Completed (Phase 3 - instance activated) |
| G14 | Real api.model3d.ir endpoints (list/detail/download) | UNKNOWN — client written against configurable paths with TODOs; no production secrets hardcoded |

## 3. Network field names (end-to-end on presence / player_state)

Client → server (`DedicatedPlayerStateMessageDto`, JSON payload of the `player_state` envelope):
- `avatarId` (string) — selected avatar id from Meta 3D API / local skin
- `avatarRev` (string, optional) — version / URL hash when the API provides it

Server → clients (`DedicatedPlayerStateBroadcastDto.FromRecord`, same envelope):
- `avatarId`, `avatarRev` — relayed unchanged from the stored record

Server store (`DedicatedPlayerStateRecord`):
- `avatarId`, `avatarRev` — updated by `DedicatedPlayerStateStore.UpdateState`, included in snapshots

Client-side snapshot (`RealtimeMovementSnapshot` + `RealtimeMovementPayloadJson`):
- `avatarId`, `avatarRev` — parsed/applied by remote views

Serialization note: `JsonUtility` drops unknown fields silently, so extending the DTOs above is sufficient; the Node / dedicated server relay does not need schema changes to forward the JSON (it relays the payload as-is), but the Unity server DTOs must carry the fields for the store/broadcast path.

## 4. How to test (local gateway + two clients)

1. Start local gateway (NoVoice):
   ```
   cd D:\Metaverse-Rang-World-3D-Multiverse-gRPC\Metarang_Local_WebGL_Dev_Access_NoVoice
   npm install   (once)
   npm start     (or start.bat) → http://127.0.0.1:8787
   ```
2. Health check (voiceEnabled must be false):
   ```
   curl http://127.0.0.1:8787/__metarang_local_proxy/health
   # expect 200: {"success":true,...,"voiceEnabled":false,"gameTicketRewrite":true}
   ```
   `/voice` returns 404 (NoVoice).
3. Editor QA: `Tools ▸ Meta ▸ Avatar ▸ Ping Meta3d API` — pings configurable base URL (default https://api.model3d.ir), logs OK/FAIL without crashing. Real endpoints are unknown; the menu documents where to plug them.
4. Local skin QA (no API needed): enter 3D mode → `Local_Player_Cylinder` spawns → `Visual/SkinAvatar` active → Idle/walk animation via `G7PlayerLocomotionAnimator` (Speed/IsGrounded). `MetaAvatarApplier` defaults to avatar id `skin_avatar_1` if nothing persisted.
5. Selector QA: open selector (ContextMenu on MetaAvatarSelectorUI or runtime show), pick an avatar → local visual swaps → id saved to PlayerPrefs (`Meta3d_LastAvatarId`) → player_state includes `avatarId` on next movement tick.
6. Two clients: same room via local gateway (WS 127.0.0.1:8787 rewritten from ticket connection block). Client A selects avatar → Client B's `RealtimeRemotePlayerMovementView` receives player_state with `avatarId` and applies matching visual. Late joiner receives current avatarId from server snapshot (`CreateRoomSnapshot`).
7. Token missing → API calls surface a clear error, no crash; selector shows error state.

## 5. Files added / changed

Added:
- Assets/Prefab/Grpc_Prefab/Player/README_AvatarApi.md (this file)
- Assets/Scripts/Network_A/Avatar/IMeta3dAvatarTokenProvider.cs
- Assets/Scripts/Network_A/Avatar/Meta3dAvatarTokenProvider.cs
- Assets/Scripts/Network_A/Avatar/Meta3dAvatarDtos.cs
- Assets/Scripts/Network_A/Avatar/Meta3dAvatarApiClient.cs
- Assets/Scripts/Network_A/Avatar/MetaAvatarAuthHook.cs
- Assets/Scripts/Network_A/Avatar/MetaAvatarApplier.cs
- Assets/Scripts/Network_A/Avatar/MetaAvatarNetSync.cs
- Assets/Scripts/Network_A/Avatar/MetaAvatarSelectorUI.cs
- Assets/Editor/Meta/Avatar/Meta3dAvatarPingMenu.cs

Changed:
- Assets/Scripts/Network_A/GameIntegration/Movement/RealtimeMovementSnapshot.cs — + avatarId / avatarRev
- Assets/Scripts/Network_A/GameIntegration/Movement/RealtimeMovementPayloadJson.cs — serialize/parse avatarId / avatarRev (removed the avatarId→playerId mis-fallback)
- Assets/Scripts/Network_A/GameServer/GameServerClient.cs — SendPlayerStateAsync overload(s) carry avatarId / avatarRev
- Assets/Scripts/Network_A/GameIntegration/Movement/RealtimePlayerMovementSender.cs — avatarId field; force-send on change
- Assets/Scripts/Network_A/GameServer/Gameplay/DedicatedPlayerStateStore.cs — DedicatedPlayerStateRecord + avatarId / avatarRev
- Assets/Scripts/Network_A/GameServer/Gameplay/DedicatedGameMessageRouter.cs — DTO fields + FromRecord mapping
- Assets/Scripts/Network_A/GameIntegration/Movement/RealtimeRemotePlayerMovementView.cs — applies avatarId to MetaAvatarApplier
- Assets/Prefab/Grpc_Prefab/Player.prefab — Visual/SkinAvatar instance set ACTIVE; + MetaAvatarApplier + MetaAvatarNetSync
- Assets/Prefab/Grpc_Prefab/Player_Remote.prefab — Visual child + SkinAvatar instance; + Animator + G7PlayerLocomotionAnimator(Remote) + MetaAvatarApplier + RealtimeRemotePlayerMovementView
- Assets/Prefab/UI/Avatar/AvatarSelector_Mobile.prefab — mobile-first portrait selector (built by MetaAvatarSelectorMobileBuilder)
- Assets/Editor/Meta/Avatar/MetaAvatarSelectorMobileBuilder.cs — deterministic prefab builder (menu item)

## 5b. Mobile Avatar Selector UI (issue #23 mockup)

The GitHub issue #23 includes a mobile design screenshot for avatar selection (WebGL + Android). The mockup image could not be retrieved from the issue attachment and no equivalent PNG exists in the repo outside `Assets/Before/MainAssets/sources/Sprites/choose-avatar.png` (legacy), so a clean mobile portrait selector was implemented per the issue requirements and documented here as a deviation.

Deliverable:
- Prefab: `Assets/Prefab/UI/Avatar/AvatarSelector_Mobile.prefab` — Canvas (Screen Space Overlay), CanvasScaler **Scale With Screen Size**, reference **1080×1920 portrait**, `matchWidthOrHeight = 0.5`.
- Builder: `Tools ▸ Meta ▸ Avatar ▸ Build Mobile Avatar Selector Prefab` (regenerates the prefab deterministically).
- Runtime controller: `MetaAvatarSelectorUI` instantiates the prefab and bridges list/select/preview/confirm to `MetaAvatarApplier` + `Meta3dAvatarApiClient`.
- Open hooks: `MetaAvatarSelectorUI.OpenSelector()` (call from game login/menu flow) and Editor menu `Tools ▸ Meta ▸ Avatar ▸ Show Avatar Selector` / `Open Mobile Selector After Login`.

Layout (matches mockup structure):
- Header: back button, centered title ("انتخاب آواتار"), close button.
- Status text + scrollable 2-column grid of avatar cards (thumbnail, name, selected check).
- Floating preview card (selected thumbnail + name + "Applied" badge).
- Bottom bar: secondary "لغو / Cancel" + primary "انتخاب / Select" CTA.
- Full-screen state overlays: Loading, Empty, Error (with Retry), Success.

Mobile requirements honored:
- Safe areas: `SafeAreaAdjuster` applies `Screen.safeArea` as padding (notch + bottom home indicator).
- Touch targets ≥ 44dp (buttons 64–80dp high; avatar cards 340dp).
- No mouse-hover dependency; all actions via `Button.onClick` (touch-safe).
- RTL-friendly: title/labels right-aligned where appropriate; Persian text supported via built-in font fallback.
- States: Loading, Empty list, Error (token/network), Selected highlight, Applying, Success (auto-close after 800 ms).
- Desktop/Editor: same prefab usable (Canvas Scaler scales it); design priority is mobile WebGL + Android.

Wiring to Issue #23 flow:
- `ShowAsync(apiClient)` lists avatars via `Meta3dAvatarApiClient.ListAvatarsAsync()` or falls back to the local SkinAvatar (`skin_avatar_1`).
- Select → `applier.PreviewAvatar(id)` (live preview on local player visual).
- Confirm → `applier.ApplyAvatar(id, savePersisted: true)` → persists `Meta3d_LastAvatarId` + `MetaAvatarNetSync` forces a `player_state` send so remote clients see the new `avatarId`.
- Error/token-missing → selector shows Error state with Retry; no crash.

Old/placeholder selector: the legacy `[Canvas] Avatar UI Holder.prefab` (desktop scroll view under `Assets/Prefab/UI/Avatar/`) remains in the project but is **not** referenced by the new flow; it should be disabled/removed from active scenes to avoid two selectors.

## 6. Known blockers

- `api.model3d.ir` contract is NOT documented in this repo (no list/detail/download paths found). `Meta3dAvatarApiClient` exposes `Endpoints.ListAvatarsPath` / `Endpoints.AvatarDetailPath` (settable, documented TODOs) so real paths plug in without rewriting the client or DTO mapping. Until the real paths are known, list requests hit a 404/undefined path and the selector shows the error state — the local SkinAvatar (`skin_avatar_1`) remains selectable/applicable offline.
- No two-client live test executed in this headless session (needs two Editor/instances); packet chain + probe fallback covers the contract per README_AvatarMigration.md phase D.

## 7. Gateway notes (NoVoice)

- Folder: `Metarang_Local_WebGL_Dev_Access_NoVoice` (outside -dev, preferred per master prompt).
- Health: `http://127.0.0.1:8787/__metarang_local_proxy/health` → `voiceEnabled: false`.
- The gateway proxies the game ticket flow unchanged (only `data.connection` rewritten). It also exposes a `/model3d/*` → `https://model3d.ir/*` route (path prefix stripped) for the Dev WebGL avatar API. Do not enable voice.
