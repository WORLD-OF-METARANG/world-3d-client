<!-- METARANG-7LANG-HEADER-START -->
<!-- METARANG-DOC-REV: 2026-12-20T20:32:07Z | af60c7963bb9 -->
<div itemscope itemtype="https://schema.org/SoftwareSourceCode">
  <meta itemprop="name" content="WORLD-OF-METARANG / world-3d-client" />
  <meta itemprop="codeRepository" content="https://github.com/WORLD-OF-METARANG/world-3d-client" />
  <meta itemprop="programmingLanguage" content="C# (Unity 6000.2.6f2), URP 17.2.0, OpenXR 1.15.1, Native gRPC, WebGL JSlib, HLSL" />
  <meta itemprop="version" content="AUDIT-v2026.12.19-R3" />
  <meta itemprop="inLanguage" content="en-US" />
</div>

![Audit Version](https://raw.githubusercontent.com/WORLD-OF-METARANG/audit-engine/main/badges/org-audit-version.svg) ![40-Repo Readiness](https://raw.githubusercontent.com/WORLD-OF-METARANG/audit-engine/main/badges/org-stability.svg) ![8 Operational Flows](https://raw.githubusercontent.com/WORLD-OF-METARANG/audit-engine/main/badges/org-operational-flows.svg)

**Official Languages (7/7):** [English](https://github.com/WORLD-OF-METARANG/world-3d-client/blob/main/README.md) · [فارسی](https://github.com/WORLD-OF-METARANG/world-3d-client/blob/main/docs/i18n/README.fa.md) · [العربية](https://github.com/WORLD-OF-METARANG/world-3d-client/blob/main/docs/i18n/README.ar.md) · [Русский](https://github.com/WORLD-OF-METARANG/world-3d-client/blob/main/docs/i18n/README.ru.md) · [简体中文](https://github.com/WORLD-OF-METARANG/world-3d-client/blob/main/docs/i18n/README.zh.md) · [Türkçe](https://github.com/WORLD-OF-METARANG/world-3d-client/blob/main/docs/i18n/README.tr.md) · [日本語](https://github.com/WORLD-OF-METARANG/world-3d-client/blob/main/docs/i18n/README.ja.md)

> **Architectural Role (`3d-spatial-unity` · `REPO-028`):** Modular server infrastructure and Unity 3D project for Metaverse Rang, featuring real-time gameplay, identity management, and dedicated server allocation.
<!-- METARANG-7LANG-HEADER-END -->

# `WORLD-OF-METARANG / world-3d-client` (Unity 6 Multi-Platform 3D & OpenXR Metaverse Client)

Multi-platform **Unity 6 (`6000.2.6f2`, URP `17.2.0`)** 3D Metaverse client serving Windows Standalone, Android/Quest 3 OpenXR (`1.15.1`, `androidxr-openxr 1.0.1`, `AR Foundation 6.2.0`, `XR Interaction Toolkit 3.2.1`, `XR Hands 1.6.1`), and Browser WebGL via dual transport stacks (Native gRPC + Bidirectional gRPC Streaming `RealtimeStreamService.Open`, WebGL `.jslib` WebSocket bridges, and Mirror Networking), Addressables `2.7.6` dynamic scene streaming, Ready Player Me avatars, RTL TextMeshPro `3.4.5`, vehicles, minimap, day-night cycle, and dedicated game server ticket handshakes.

> **Security & Public Repository Notice: Never commit production credentials, signing keys, TLS private keys, `.env` secrets, or unencrypted tokens to public branches, issues, or Pull Requests. Report vulnerabilities confidentially per `SECURITY.md`.**

---

## 1. Architectural Role & 4D Governance Taxonomy

Multi-platform **Unity 6 (`6000.2.6f2`, URP `17.2.0`)** 3D Metaverse client serving Windows Standalone, Android/Quest 3 OpenXR (`1.15.1`, `androidxr-openxr 1.0.1`, `AR Foundation 6.2.0`, `XR Interaction Toolkit 3.2.1`, `XR Hands 1.6.1`), and Browser WebGL via dual transport stacks (Native gRPC + Bidirectional gRPC Streaming `RealtimeStreamService.Open`, WebGL `.jslib` WebSocket bridges, and Mirror Networking), Addressables `2.7.6` dynamic scene streaming, Ready Player Me avatars, RTL TextMeshPro `3.4.5`, vehicles, minimap, day-night cycle, and dedicated game server ticket handshakes.

| Governance Dimension | Verified Ground-Truth Value | Canonical Reference |
| :--- | :--- | :--- |
| **Repository ID & Package** | `REPO-028` · `WORLD-OF-METARANG/world-3d-client` · Meta_Linked_World (`com.metargb.linkedworld`, Unity `6000.2.6f2`, v`0.1.0`) | `audit-engine/catalog/index-40-repos.json` |
| **Dimension 1 — Science Branch** | `3d-spatial-unity` (3D Spatial World, Unity 6 & 3D Asset Pipeline) | `audit-engine/catalog/index-40-repos.json` |
| **Dimension 2 — Execution Plane** | Spatial-Unity-GIS (`unity6-urp-openxr-webgl-client`) | `repo-topology/topology/repos.json` |
| **Dimension 3 — Criticality Tier** | `Tier-1-Mission-Critical` | `executive-specs/architecture/org-40-taxonomy.json` |
| **Dimension 4 — Audit Version & Readiness** | `AUDIT-v2026.12.19-R3` · **`83%`** | `audit-engine` Forensic Vault |
| **Baseline Commit SHA (`origin/main`)** | `0880bc19065ebca306704de673cd259ff618f58e` | `git rev-parse origin/main` |
| **Codebase Footprint** | **`5881`** tracked files · **`254`** non-test modules (`50,709` LOC) · **`35`** test/selftest files | Direct AST & Git scan of `origin/main` |
| **Exported Public Symbols** | **`414`** indexed AST / protocol / workflow symbols | `code-graph/snapshots/repos/world-3d-client.symbols.json` |
| **License & Ownership** | `AGPL-3.0-only` · CODEOWNER `@hosseinqadiri` | `LICENSE`, `.github/CODEOWNERS` |
| **Atomic-Lock Peers** | `world-3d-server`, `assets-3d-models`, `shared-contracts`, `sso-core`, `ci-actions` | Cross-repo dependency mesh |
| **Primary Domains & Bale Group** | `dev-world-3d.metarang.com`, `world.metarang.com`, `accounts.irpsc.com` · `repo:world-3d-client` (`team_chat_id: 4662887635`) | `github-bale-router/kv-seed.json` |

---

## 2. Cross-Repository Architecture & Execution Topology

### 2.1 Cross-Repository Dependency & Blast-Radius Flowchart

```mermaid
flowchart LR
    U["Citizen Device (Windows / Quest 3 OpenXR / WebGL)"] --> C["world-3d-client (Unity 6000.2.6f2 + URP 17.2)"]
    C -->|"gRPC-Web :443 / Native gRPC :50052"| E["world-3d-server (Envoy 1.32.2 + Node.js 22)"]
    C -->|"WebSocket / Mirror Dedicated Room"| D["Linux Dedicated Game Server (world-3d-server)"]
    C -->|"Addressables 2.7.6 / GLB Assets"| A["assets-3d-models (MR-3D-EXEC-V5.0)"]
    E -->|"OAuth / Identity Bridge"| S["sso-core (accounts.irpsc.com)"]
    E -->|"7/7 Verified .proto Contracts"| SC["shared-contracts (proto/world3d)"]
```

### 2.2 Spatial Runtime & Governance Interaction Sequence

```mermaid
sequenceDiagram
    participant Client as world-3d-client (Unity 6)
    participant Envoy as world-3d-server (Envoy/Node gRPC)
    participant Control as GameServerControl Allocator
    participant DGS as Linux Dedicated Game Server
    Client->>Envoy: AuthService.Login (gRPC-Web :443 or Native :50052)
    Envoy-->>Client: RS256 accessToken + refreshToken + User
    Client->>Control: POST /api/game-server/ticket (Bearer accessToken)
    Control-->>Client: Single-use join ticket + DGS room endpoint
    Client->>DGS: WebSocket / Mirror handshake (ticket)
    DGS-->>Client: Authoritative 3D world spawn + realtime state sync
```

---

## 3. Codebase Anatomy & Complete Exported Symbols Matrix

### 3.1 Verified Repository Directory Layout

```text
world-3d-client/
├── ProjectSettings/                 # Unity 6000.2.6f2 config, URP, OpenXR, AudioManager
├── Packages/
│   ├── manifest.json                # 56 UPM packages (URP 17.2, OpenXR 1.15.1, Addressables 2.7.6)
│   └── packages-lock.json
├── Assets/
│   ├── AddressableAssetsData/       # Packed/Fast/PlayMode Addressables builders & schemas
│   ├── Plugins/
│   │   ├── GrpcNative/              # Grpc.Core.dll + Windows x86_64 grpc_csharp_ext.dll
│   │   └── WebGL/                   # RealtimeWebGLWebSocket.jslib, WebSocketWebGL.jslib
│   ├── Script/                      # Core gameplay: Addressable, Login, Networking, Vehicles (42), Commands (11), Audio, Minimap, DayNight
│   ├── Scripts/Network_A/           # Auth (6), Core gRPC (11), Realtime (31), DedicatedGameServer (14), GameServer (20), MetaverseDedicatedServer (47), Tests (32)
│   ├── _Meta/UI/Script/             # Meta_UIAudioManager & UI controllers
│   ├── Mirror/                      # Mirror Networking runtime & spatial hashing
│   ├── Scenes/                      # Avatar Selector.unity, Grpc/DedicatedGameServerScene.unity, Grpc_01.unity, Grpc_Webgl.unity
│   └── Shaders/ & VRTemplateAssets/ # Auto Scroll.shader, FauxBlurURP.shader, Grid.shader, TexturedFresnelStandard.shader
└── .github/workflows/metarang-core.yml
```

### 3.2 Exported Symbols & Protocol Surface (AST Ground-Truth)

Full `414`-symbol snapshot is archived in `WORLD-OF-METARANG/code-graph/snapshots/repos/world-3d-client.symbols.json`:

| Symbol / Service | Kind | Source File & Line |
| :--- | :--- | :--- |
| `MetaRang Unified Governance & CI` | `workflow` | `.github/workflows/metarang-core.yml:5` |
| `Meta_LoadScene` | `class` | `Assets/Script/Addressable/Meta_LoadScene.cs:7` |
| `Meta_NetworkBootManager` | `class` | `Assets/Script/Addressable/Meta_NetworkBootManager.cs:15` |
| `Meta_SceneFlowManager` | `class` | `Assets/Script/Addressable/Meta_SceneFlowManager.cs:14` |
| `Meta_Authenticator` | `class` | `Assets/Script/Authentication/Meta_Authenticator.cs:11` |
| `AuthRequestMessage` | `struct` | `Assets/Script/Authentication/Meta_Authenticator.cs:15` |
| `AuthResponseMessage` | `struct` | `Assets/Script/Authentication/Meta_Authenticator.cs:17` |
| `Meta_CinemachineInput` | `class` | `Assets/Script/Cinemachine/Meta_CinemachineInput.cs:17` |
| `Meta_CursorAction` | `class` | `Assets/Script/Core/Runtime/Meta_CursorAction.cs:13` |
| `Meta_OnPlatformEnable` | `class` | `Assets/Script/Core/Runtime/Meta_OnPlatformEnable.cs:7` |
| `Meta_SceneManager` | `class` | `Assets/Script/Core/Runtime/Meta_SceneManager.cs:9` |
| `AutoSceneChange` | `class` | `Assets/Script/Core/Runtime/Meta_SceneManager.cs:38` |
| `Meta_SpawnManager` | `class` | `Assets/Script/Extentions/Avatar Spawn/Meta_SpawnManager.cs:5` |
| `CommandResultType` | `enum` | `Assets/Script/Extentions/Command/CommandContext.cs:3` |
| `CommandContext` | `class` | `Assets/Script/Extentions/Command/CommandContext.cs:10` |
| `CommandProcessor` | `class` | `Assets/Script/Extentions/Command/CommandProcessor.cs:3` |
| `DestroyCommand` | `class` | `Assets/Script/Extentions/Command/Commands/DestroyCommand.cs:6` |
| `FPSCommand` | `class` | `Assets/Script/Extentions/Command/Commands/FPSCommand.cs:4` |
| `MuteCommand` | `class` | `Assets/Script/Extentions/Command/Commands/MuteCommand.cs:5` |
| `TeleportCommand` | `class` | `Assets/Script/Extentions/Command/Commands/TeleportCommand.cs:5` |
| `UnstuckCommand` | `class` | `Assets/Script/Extentions/Command/Commands/UnstuckCommand.cs:6` |
| `ConsoleCommandSO` | `class` | `Assets/Script/Extentions/Command/ConsoleCommandSO.cs:2` |
| `ConsoleDatabase` | `class` | `Assets/Script/Extentions/Command/ConsoleDatabase.cs:3` |
| `ConsoleManager` | `class` | `Assets/Script/Extentions/Command/ConsoleManager.cs:8` |
| `NetworkCommandExecutor` | `class` | `Assets/Script/Extentions/Command/NetworkCommandExecutor.cs:5` |

---

## 4. Contracts, Protocols & Cross-Repo Bindings Verification

### 4.1 Cross-Repository Contract Verification Matrix

| Peer Repository / Contract | Protocol / Interface | Audit Verification Status |
| :--- | :--- | :--- |
| `world-3d-server` | `metaverse.v1.AuthService`, `HealthService`, `RealtimeStreamService.Open` | Aligned (`dev-world-3d.metarang.com:443` gRPC-Web & `:50052` native TLS) |
| `world-3d-server` (Control Plane) | `GameServerTicketClient` / `DedicatedGameTicketClient` HTTP ticket API | Aligned (single-use join tickets + dedicated room allocation) |
| `assets-3d-models` | GLB/glTF 2.0 + KTX2/Basis Universal textures + RPM skeleton | DRIFT (`SEC-W3C-01`/`04`: broken `E:/` UnityGLTF path & missing `com.unity.cloud.ktx`) |
| `world-3d-server` (Voice V4–V8) | WebRTC `offer`/`answer`/`ice` + spatial audio (`Meta XR Audio`/`VME2`) | PARTIAL (signaling constants present; Meta XR Audio / VME2 package not installed) |

### 4.2 Canonical Integration & Protocol Usage Snippet

```csharp
// Assets/Scripts/Network_A/Core/GrpcNativeUnaryClient.cs & ServerConfig.cs
// Canonical TLS endpoint resolution for MetaRang 3D gRPC transport:
var endpoint = ServerConfig.DedicatedGrpcNativeEndpoint; // dev-world-3d.metarang.com:50052 (TLS)
ChannelCredentials creds = endpoint.UseTls ? new SslCredentials() : ChannelCredentials.Insecure;
var channel = new Channel(endpoint.Host, endpoint.Port, creds);
// Production hardening (MR-W3C-02-AUTH-TLS): enforce SslCredentials unconditionally outside UNITY_EDITOR.
```

---

## 5. Exact Install, Sync, Build & Local Verification Commands

```bash
# 1. Verify exact Unity 6 editor version & UPM manifest JSON integrity
cat ProjectSettings/ProjectVersion.txt
python3 -m json.tool Packages/manifest.json > /dev/null

# 2. Check for broken local paths or plaintext credential anti-patterns (CI hygiene)
rg -n "file:E:/|SavedPassword|ChannelCredentials\.Insecure" Packages/manifest.json Assets/Script Assets/Scripts/Network_A

# 3. Headless Unity 6000.2.6f2 batch compilation & EditMode test execution (requires Unity 6 editor)
unity-editor -batchmode -nographics -projectPath . -runTests -testPlatform EditMode -testResults TestResults.xml -quit
```

---

## 6. Environment, Build Targets & Runtime Configuration Matrix

| Config Key / Target | Scope / Plane | Operational Role & Security Boundary |
| :--- | :--- | :--- |
| `ServerConfig.DedicatedGrpcWebEndpoint` | WebGL / Envoy Proxy | `dev-world-3d.metarang.com:443` (HTTPS TLS); used by Unity WebGL gRPC-Web client. |
| `ServerConfig.DedicatedGrpcNativeEndpoint` | Windows / Android / Quest 3 | `dev-world-3d.metarang.com:50052` (gRPC TLS); native `Grpc.Core` transport. |
| `RealtimeConfig.serverUrl` | Realtime Gameplay | Defaults to `ws://127.0.0.1:8080` locally (`wss://dev-world-3d.metarang.com/ws` in staging/prod). |
| `DedicatedGameTicketClient.controlBaseUrl` | Dedicated Server Allocation | `https://dev-world-3d.metarang.com` — exchanges Bearer accessToken for single-use room ticket. |
| `ProjectSettings.applicationIdentifier` | Build Targets | Android: `com.metargb.linkedworld`; Standalone/iOS/VisionOS still `com.Default-Company.VR-Template` (`SEC-W3C-04`). |

---

## 7. Zero-Override 4-Gate `ci-actions@v2` Governance & Active Audit Findings

### 7.1 Four Mandatory Zero-Override CI/CD Hard Gates

| Hard Gate | Reusable Workflow (`ci-actions@v2`) | Deterministic Enforcement Scope |
| :--- | :--- | :--- |
| Gate 1: `governance` | `reusable-pr-governance.yml@v2` | Validates Conventional Commit PR title, `Signed-off-by` DCO commit footer, `Citizen-ID` (`HM-\d{4,10}`), `Task-UID`, and `Closes WORLD-OF-METARANG/<repo>#<num>` linkage. |
| Gate 2: `auto-ci` + `domain-pr-gates` | `reusable-auto-ci.yml@v2` & `reusable-domain-pr-gates.yml@v2` | Runs stack detection, JSON/YAML/schema validation, native unit/selftest suites, and 3D v5 asset analysis gates (`gate-3d-v5-analysis`) with strict LF line endings. |
| Gate 3: `security-gate` | `reusable-security-gate.yml@v2` | Executes Gitleaks secret scanning, Semgrep SAST, Trivy dependency/CVE scanning, 40-char Action SHA pinning enforcement, and AI Red-Team review under Zero-Override policy. |
| Gate 4: `ai-spec-gate` | `reusable-ai-spec-gate.yml@v2` | Audits line-by-line PR diff compliance against the linked `task-hub` mandatory specification and bilingual `docs/tasks/<TASK-UID>/README.md` handoff deliverable. |

### 7.2 Active Security & Architecture Audit Watchlist (`AUDIT-v2026.12.19-R3`)

| Finding ID | Severity | File:Line Anchor | Verified Forensic Evidence |
| :--- | :---: | :--- | :--- |
| `SEC-W3C-01` | **CRITICAL** | `Packages/manifest.json:26` | **Hardcoded Windows absolute developer path for UnityGLTF breaks reproducible builds & CI** — `org.khronos.unitygltf` resolves to `file:E:/Meta RGB/Packages/UnityGLTF-release-2.15.0/UnityGLTF-release-2.15.0`, guaranteeing Unity Package Manager resolution failure on every Linux CI runner, macOS workstation, or external open-source contributor machine. |
| `SEC-W3C-02` | **CRITICAL** | `Assets/Script/Login/Runtime/Meta_LoginManager.cs:87-107` | **Plaintext password persistence in Unity PlayerPrefs** — `Meta_LoginManager.cs` reads and writes raw citizen passwords in plaintext via `PlayerPrefs.SetString("SavedPassword", PasswordInput.text)` (stored unencrypted in Windows Registry / macOS plist / Android XML / browser IndexedDB). |
| `SEC-W3C-03` | **HIGH** | `Assets/Scripts/Network_A/Core/GrpcNativeUnaryClient.cs:127; Assets/Scripts/Network_A/Realtime/Transport/GrpcStreaming/GrpcStreamingRealtimeTransport.cs:284-287; Assets/Scripts/Network_A/Auth/ServerConfig.cs:24,71,183; Assets/Scripts/Network_A/Realtime/Core/RealtimeConfig.cs:9,38,132` | **Insecure plaintext gRPC (`ChannelCredentials.Insecure`) & `ws://` downgrade defaults plus legacy `irpsc.com` endpoints** — Native unary and streaming gRPC clients silently fall back to `ChannelCredentials.Insecure` whenever `UseTls` is false or URI begins with `http://`/`grpc://`; `RealtimeConfig` defaults to `ws://127.0.0.1:8080`, and `Meta_AutoStart.cs:35,44` / `Meta_LoginManager.cs:163,168` hardcode legacy `3ddevelop.irpsc.com` and `accounts.irpsc.com`. |
| `SEC-W3C-04` | **HIGH** | `Packages/manifest.json:1-70; ProjectSettings/ProjectSettings.asset` | **Missing KTX2/Basis Universal transcoder, missing Meta XR Audio / VME2 spatializer, and template bundle IDs** — Zero `com.unity.cloud.ktx` (KTX2/Basis Universal) or Meta XR Audio SDK / VME2 spatializer dependencies exist in `Packages/manifest.json`; Standalone, VisionOS, and iOS `applicationIdentifier` entries still retain `com.Default-Company.VR-Template`. |
| `SEC-W3C-05` | **HIGH** | `.github/workflows/metarang-core.yml:16-36; Assets/Scripts/Network_A/Tests/` | **Zero automated NUnit EditMode/PlayMode tests & CI sequential AI queue violation** — All 35 test scripts under `Assets/Scripts/Network_A/Tests/` are manual MonoBehaviour smoke controllers (`0` `[Test]`/`[UnityTest]` methods); `.github/workflows/metarang-core.yml` sets `ai-spec-gate.needs: [governance]` instead of `[governance, security-gate]` and uses broad top-level `write` permissions. |

---

## 8. `task-hub` Issue-First Workflow, XP Attribution & 5 Governance Vaults

Every engineering or documentation change across the 40-repository **World of MetaRang** ecosystem follows a strict single-point-of-entry lifecycle governed by `WORLD-OF-METARANG/task-hub`. Direct pushes to `main` are forbidden. Contributors resolve an approved `Task-UID` under `task-hub`, attach the target repository sub-issue via GitHub's native Sub-Issues API before pushing any branch, sign every commit with DCO (`git commit -s`), document deliverables in bilingual `docs/tasks/<TASK-UID>/README.md`, and submit a Pull Request using the 4-section bilingual XP Ledger template. Upon squash-merge, `task-hub` automatically computes verified engineering XP, updates the contributor's international open-source resume, and broadcasts a signed 11-field receipt to the repository's Bale working group.

**Synchronized 5-Vault Governance Archive (`AUDIT-v2026.12.19-R3`):**
- **Vault 1 (`audit-engine`):** `catalog/3d-spatial-unity/world-3d-client/FORENSIC_DOSSIER.md` & `technical-analysis.json` (`v2.3.0`)
- **Vault 2 (`code-graph`):** `snapshots/repos/world-3d-client.symbols.json` (`414` symbols)
- **Vault 3 (`repo-topology`):** `topology/agents-guides/world-3d-client.GEMINI.md` (mirrored to root `GEMINI.md`)
- **Vault 4 (`executive-specs`):** `architecture/dossiers/3d-spatial-unity/world-3d-client-charter.md`
- **Vault 5 (`metarang-media`):** `geo-dossiers/world-3d-client.md` (`Schema.org/SoftwareSourceCode`)

---

<!-- METARANG-GOV-GRAPH:START -->
## Live Governance, Cross-Repo Topology & Master Sheet Graph

![GOV-STAGE-11](https://img.shields.io/badge/Governance-PR_%E2%86%92_main_(ci--actions%40v2)-10b981)

- **Canonical Role & Layer:** `world-3d-client` · `3d-unity` / `3d-spatial-unity` (`ci_profile: unity6`) — Unity 6 dual-plane VME2 spatial 3D metaverse client with Meta XR Audio | کلاینت سه‌بعدی متاورس متارنگ بر پایه Unity 6، VME2 و صوت فضایی XR
- **GOV-STAGE-11 Delivery Route:** Direct governance-gated `PR -> main` (`dokploy_stage_enabled: false`)
- **Governance Control Plane:** [`.github`](https://github.com/WORLD-OF-METARANG/.github) · [`task-hub`](https://github.com/WORLD-OF-METARANG/task-hub) · [`ci-actions`](https://github.com/WORLD-OF-METARANG/ci-actions) · [`executive-specs`](https://github.com/WORLD-OF-METARANG/executive-specs) · [`repo-topology`](https://github.com/WORLD-OF-METARANG/repo-topology) · [`code-graph`](https://github.com/WORLD-OF-METARANG/code-graph) · [`audit-engine`](https://github.com/WORLD-OF-METARANG/audit-engine) · [`ai-mcp-server`](https://github.com/WORLD-OF-METARANG/ai-mcp-server) · [`github-bale-router`](https://github.com/WORLD-OF-METARANG/github-bale-router) · [`core-algorithms`](https://github.com/WORLD-OF-METARANG/core-algorithms) · [Living Constitution `v2.3.0`](https://github.com/WORLD-OF-METARANG/executive-specs/blob/main/constitution/governance-constitution.json)
- **Upstream Providers:** [`ci-actions`](https://github.com/WORLD-OF-METARANG/ci-actions) · [`sso-core`](https://github.com/WORLD-OF-METARANG/sso-core)
- **Downstream Consumers (`LOCKSTEP` Peers):** None (independent leaf/control-plane node)
- **Cataloged Core Algorithms (`GOV-ALGO-10`):** [`ALG-GIS-05`](https://github.com/WORLD-OF-METARANG/world-3d-client/blob/main/Assets/Script/Extentions/Avatar%20Spawn/Meta_SpawnManager.cs#L5-L80) (class Meta_SpawnManager) · [`ALG-GIS-06`](https://github.com/WORLD-OF-METARANG/world-3d-client/blob/main/Assets/Script/Extentions/Player%20Audio/Meta_PlayerAudioController.cs#L14-L59) (class Meta_PlayerAudioController) · [`ALG-GIS-07`](https://github.com/WORLD-OF-METARANG/world-3d-client/blob/main/Assets/Script/Extentions/Object%20Spawn/Meta_VehicleSpawnController.cs#L286-L534) (Meta_VehicleSpawnController) · [Central Registry](https://github.com/WORLD-OF-METARANG/core-algorithms/blob/main/catalog/algorithms-registry.json)
- **Live 10-Tab Master Google Sheet (Public Commenter Deep-Links):** [1. `Discussions_Queue`](https://docs.google.com/spreadsheets/d/1kl5UEoJtUgxh6dbB0bJGO4TcqtfdxfSO4j-r-L9JrFk/edit?usp=sharing&gid=1003#gid=1003) · [2. `Repo_Registry`](https://docs.google.com/spreadsheets/d/1kl5UEoJtUgxh6dbB0bJGO4TcqtfdxfSO4j-r-L9JrFk/edit?usp=sharing&gid=0#gid=0) · [3. `Issues_Queue`](https://docs.google.com/spreadsheets/d/1kl5UEoJtUgxh6dbB0bJGO4TcqtfdxfSO4j-r-L9JrFk/edit?usp=sharing&gid=1002#gid=1002) · [4. `Dashboard_Summary`](https://docs.google.com/spreadsheets/d/1kl5UEoJtUgxh6dbB0bJGO4TcqtfdxfSO4j-r-L9JrFk/edit?usp=sharing&gid=1001#gid=1001) · [5. `Repo_Readmes_Master`](https://docs.google.com/spreadsheets/d/1kl5UEoJtUgxh6dbB0bJGO4TcqtfdxfSO4j-r-L9JrFk/edit?usp=sharing&gid=656180027#gid=656180027) · [6. `Org_Audit_Snapshots`](https://docs.google.com/spreadsheets/d/1kl5UEoJtUgxh6dbB0bJGO4TcqtfdxfSO4j-r-L9JrFk/edit?usp=sharing&gid=1005#gid=1005) · [7. `Contributors_Master`](https://docs.google.com/spreadsheets/d/1kl5UEoJtUgxh6dbB0bJGO4TcqtfdxfSO4j-r-L9JrFk/edit?usp=sharing&gid=483767247#gid=483767247) · [8. `Forensic_Bugs_Tracker`](https://docs.google.com/spreadsheets/d/1kl5UEoJtUgxh6dbB0bJGO4TcqtfdxfSO4j-r-L9JrFk/edit?usp=sharing&gid=491700838#gid=491700838) · [9. `Historical_Tasks_Catalog`](https://docs.google.com/spreadsheets/d/1kl5UEoJtUgxh6dbB0bJGO4TcqtfdxfSO4j-r-L9JrFk/edit?usp=sharing&gid=25717900#gid=25717900) · [10. `Core_Algorithms_Registry`](https://docs.google.com/spreadsheets/d/1kl5UEoJtUgxh6dbB0bJGO4TcqtfdxfSO4j-r-L9JrFk/edit?usp=sharing&gid=1804485187#gid=1804485187)
<!-- METARANG-GOV-GRAPH:END -->
