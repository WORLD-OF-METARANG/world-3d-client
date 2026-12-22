<!-- METARANG-7LANG-HEADER-START -->
<!-- METARANG-DOC-REV: 2026-12-20T20:32:07Z | af60c7963bb9 -->
<div dir="ltr" lang="zh-CN" itemscope itemtype="https://schema.org/SoftwareSourceCode">
  <meta itemprop="name" content="WORLD-OF-METARANG / world-3d-client" />
  <meta itemprop="codeRepository" content="https://github.com/WORLD-OF-METARANG/world-3d-client" />
  <meta itemprop="programmingLanguage" content="C# (Unity 6000.2.6f2), URP 17.2.0, OpenXR 1.15.1, Native gRPC, WebGL JSlib, HLSL" />
  <meta itemprop="version" content="AUDIT-v2026.12.19-R3" />
  <meta itemprop="inLanguage" content="zh-CN" />

![Audit Version](https://raw.githubusercontent.com/WORLD-OF-METARANG/audit-engine/main/badges/org-audit-version.svg) ![40-Repo Readiness](https://raw.githubusercontent.com/WORLD-OF-METARANG/audit-engine/main/badges/org-stability.svg) ![8 Operational Flows](https://raw.githubusercontent.com/WORLD-OF-METARANG/audit-engine/main/badges/org-operational-flows.svg)

**官方语言 (7/7)：** [English](https://github.com/WORLD-OF-METARANG/world-3d-client/blob/main/README.md) · [فارسی](https://github.com/WORLD-OF-METARANG/world-3d-client/blob/main/docs/i18n/README.fa.md) · [العربية](https://github.com/WORLD-OF-METARANG/world-3d-client/blob/main/docs/i18n/README.ar.md) · [Русский](https://github.com/WORLD-OF-METARANG/world-3d-client/blob/main/docs/i18n/README.ru.md) · [简体中文](https://github.com/WORLD-OF-METARANG/world-3d-client/blob/main/docs/i18n/README.zh.md) · [Türkçe](https://github.com/WORLD-OF-METARANG/world-3d-client/blob/main/docs/i18n/README.tr.md) · [日本語](https://github.com/WORLD-OF-METARANG/world-3d-client/blob/main/docs/i18n/README.ja.md)
> **Governance Role (`3d-spatial-unity` · `REPO-028`):** 基于 **Unity 6（`6000.2.6f2`，URP `17.2.0`）** 构建的多平台 **梅塔朗元宇宙世界** 3D 客户端，全面覆盖 Windows 桌面端、Android/Quest 3 OpenXR（`1.15.1`、`androidxr-openxr 1.0.1`、`AR Foundation 6.2.0`、`XR Hands 1.6.1`）以及浏览器 WebGL。集成双传输栈（原生 gRPC 与双向流 `RealtimeStreamService.Open`、WebGL `.jslib` WebSocket 桥接与 Mirror 网络）、Addressables `2.7.6` 动态场景流式加载、Ready Player Me 虚拟化身、RTL TextMeshPro `3.4.5`、载具、小地图、昼夜循环与专用游戏服务器票据握手。
<!-- METARANG-7LANG-HEADER-END -->

# `WORLD-OF-METARANG / world-3d-client`（Unity 6 多平台 3D 与 OpenXR 元宇宙客户端）

基于 **Unity 6（`6000.2.6f2`，URP `17.2.0`）** 构建的多平台 **梅塔朗元宇宙世界** 3D 客户端，全面覆盖 Windows 桌面端、Android/Quest 3 OpenXR（`1.15.1`、`androidxr-openxr 1.0.1`、`AR Foundation 6.2.0`、`XR Hands 1.6.1`）以及浏览器 WebGL。集成双传输栈（原生 gRPC 与双向流 `RealtimeStreamService.Open`、WebGL `.jslib` WebSocket 桥接与 Mirror 网络）、Addressables `2.7.6` 动态场景流式加载、Ready Player Me 虚拟化身、RTL TextMeshPro `3.4.5`、载具、小地图、昼夜循环与专用游戏服务器票据握手。

> **安全与公开仓库声明：严禁向公开分支、Issue 或 Pull Request 提交生产环境凭据、JWT/RSA 签名私钥、TLS 私钥、`.env` 密钥或明文令牌。安全漏洞请严格依照 `SECURITY.md` 进行私密披露。**

---

## 1. 架构角色与四维治理分类法 (4D Taxonomy)

基于 **Unity 6（`6000.2.6f2`，URP `17.2.0`）** 构建的多平台 **梅塔朗元宇宙世界** 3D 客户端，全面覆盖 Windows 桌面端、Android/Quest 3 OpenXR（`1.15.1`、`androidxr-openxr 1.0.1`、`AR Foundation 6.2.0`、`XR Hands 1.6.1`）以及浏览器 WebGL。集成双传输栈（原生 gRPC 与双向流 `RealtimeStreamService.Open`、WebGL `.jslib` WebSocket 桥接与 Mirror 网络）、Addressables `2.7.6` 动态场景流式加载、Ready Player Me 虚拟化身、RTL TextMeshPro `3.4.5`、载具、小地图、昼夜循环与专用游戏服务器票据握手。

| 治理维度 | 源码实证基准值 | 权威参考 |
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

## 2. 跨仓库架构与执行拓扑

### 2.1 跨仓库依赖与影响半径流程图

```mermaid
flowchart LR
    U["Citizen Device (Windows / Quest 3 OpenXR / WebGL)"] --> C["world-3d-client (Unity 6000.2.6f2 + URP 17.2)"]
    C -->|"gRPC-Web :443 / Native gRPC :50052"| E["world-3d-server (Envoy 1.32.2 + Node.js 22)"]
    C -->|"WebSocket / Mirror Dedicated Room"| D["Linux Dedicated Game Server (world-3d-server)"]
    C -->|"Addressables 2.7.6 / GLB Assets"| A["assets-3d-models (MR-3D-EXEC-V5.0)"]
    E -->|"OAuth / Identity Bridge"| S["sso-core (accounts.irpsc.com)"]
    E -->|"7/7 Verified .proto Contracts"| SC["shared-contracts (proto/world3d)"]
```

### 2.2 空间运行时与协议交互时序图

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

## 3. 代码库解剖与完整导出符号矩阵 (AST)

### 3.1 经代码实证的仓库目录结构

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

### 3.2 导出符号与协议接口清单

Full `414`-symbol snapshot is archived in `WORLD-OF-METARANG/code-graph/snapshots/repos/world-3d-client.symbols.json`:

| 符号 / 服务 | 类型 | 源文件与行号 |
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

## 4. 跨仓库契约、协议与绑定核验矩阵

### 4.1 Protobuf、Webhook 与 3D 资产契约一致性核验

| 对等仓库 / 契约 | 协议 / 接口 | 审计核验状态 |
| :--- | :--- | :--- |
| `world-3d-server` | `metaverse.v1.AuthService`, `HealthService`, `RealtimeStreamService.Open` | Aligned (`dev-world-3d.metarang.com:443` gRPC-Web & `:50052` native TLS) |
| `world-3d-server` (Control Plane) | `GameServerTicketClient` / `DedicatedGameTicketClient` HTTP ticket API | Aligned (single-use join tickets + dedicated room allocation) |
| `assets-3d-models` | GLB/glTF 2.0 + KTX2/Basis Universal textures + RPM skeleton | DRIFT (`SEC-W3C-01`/`04`: broken `E:/` UnityGLTF path & missing `com.unity.cloud.ktx`) |
| `world-3d-server` (Voice V4–V8) | WebRTC `offer`/`answer`/`ice` + spatial audio (`Meta XR Audio`/`VME2`) | PARTIAL (signaling constants present; Meta XR Audio / VME2 package not installed) |

### 4.2 标准协议集成与调用示例

```csharp
// Assets/Scripts/Network_A/Core/GrpcNativeUnaryClient.cs & ServerConfig.cs
// Canonical TLS endpoint resolution for MetaRang 3D gRPC transport:
var endpoint = ServerConfig.DedicatedGrpcNativeEndpoint; // dev-world-3d.metarang.com:50052 (TLS)
ChannelCredentials creds = endpoint.UseTls ? new SslCredentials() : ChannelCredentials.Insecure;
var channel = new Channel(endpoint.Host, endpoint.Port, creds);
// Production hardening (MR-W3C-02-AUTH-TLS): enforce SslCredentials unconditionally outside UNITY_EDITOR.
```

---

## 5. 精确安装、同步、构建与本地验证命令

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

## 6. 环境配置、构建目标与运行时参数矩阵

| 配置键 / 构建目标 | 执行平面 | 运行职责与安全边界 |
| :--- | :--- | :--- |
| `ServerConfig.DedicatedGrpcWebEndpoint` | WebGL / Envoy Proxy | `dev-world-3d.metarang.com:443` (HTTPS TLS); used by Unity WebGL gRPC-Web client. |
| `ServerConfig.DedicatedGrpcNativeEndpoint` | Windows / Android / Quest 3 | `dev-world-3d.metarang.com:50052` (gRPC TLS); native `Grpc.Core` transport. |
| `RealtimeConfig.serverUrl` | Realtime Gameplay | Defaults to `ws://127.0.0.1:8080` locally (`wss://dev-world-3d.metarang.com/ws` in staging/prod). |
| `DedicatedGameTicketClient.controlBaseUrl` | Dedicated Server Allocation | `https://dev-world-3d.metarang.com` — exchanges Bearer accessToken for single-use room ticket. |
| `ProjectSettings.applicationIdentifier` | Build Targets | Android: `com.metargb.linkedworld`; Standalone/iOS/VisionOS still `com.Default-Company.VR-Template` (`SEC-W3C-04`). |

---

## 7. 零绕过四重门禁 (`ci-actions@v2`) 治理与活跃审计发现

### 7.1 四道强制性 Zero-Override CI/CD 硬门禁

| 强制门禁 | 可复用工作流 (`ci-actions@v2`) | 确定性强制检查范围 |
| :--- | :--- | :--- |
| 门禁 1：`governance` | `reusable-pr-governance.yml@v2` | 校验 Conventional Commit 标题、DCO 法律签名（`Signed-off-by`）、公民编号（`HM-\d{4,10}`）、`Task-UID` 及子 Issue 关联。 |
| 门禁 2：`auto-ci` + `domain-pr-gates` | `reusable-auto-ci.yml@v2` 与 `reusable-domain-pr-gates.yml@v2` | 执行技术栈检测、JSON/YAML/Schema 校验、原生单元/自测套件、3D v5 资产分析门禁（`gate-3d-v5-analysis`）与严格 LF 换行符校验。 |
| 门禁 3：`security-gate` | `reusable-security-gate.yml@v2` | 在零绕过策略下执行 Gitleaks 密钥扫描、Semgrep 静态分析、Trivy 依赖漏洞审计、40 位 Action SHA 固定及 AI 红队审查。 |
| 门禁 4：`ai-spec-gate` | `reusable-ai-spec-gate.yml@v2` | 逐行核验 PR 差异是否完全满足关联 `task-hub` 任务的强制规格及双语交接文档 `docs/tasks/<TASK-UID>/README.md`。 |

### 7.2 活跃安全与架构审计清单 (`AUDIT-v2026.12.19-R3`)

| 发现编号 | 严重级别 | 文件与行号锚点 | 代码级审计证据 |
| :--- | :---: | :--- | :--- |
| `SEC-W3C-01` | **CRITICAL** | `Packages/manifest.json:26` | **Hardcoded Windows absolute developer path for UnityGLTF breaks reproducible builds & CI** — `org.khronos.unitygltf` resolves to `file:E:/Meta RGB/Packages/UnityGLTF-release-2.15.0/UnityGLTF-release-2.15.0`, guaranteeing Unity Package Manager resolution failure on every Linux CI runner, macOS workstation, or external open-source contributor machine. |
| `SEC-W3C-02` | **CRITICAL** | `Assets/Script/Login/Runtime/Meta_LoginManager.cs:87-107` | **Plaintext password persistence in Unity PlayerPrefs** — `Meta_LoginManager.cs` reads and writes raw citizen passwords in plaintext via `PlayerPrefs.SetString("SavedPassword", PasswordInput.text)` (stored unencrypted in Windows Registry / macOS plist / Android XML / browser IndexedDB). |
| `SEC-W3C-03` | **HIGH** | `Assets/Scripts/Network_A/Core/GrpcNativeUnaryClient.cs:127; Assets/Scripts/Network_A/Realtime/Transport/GrpcStreaming/GrpcStreamingRealtimeTransport.cs:284-287; Assets/Scripts/Network_A/Auth/ServerConfig.cs:24,71,183; Assets/Scripts/Network_A/Realtime/Core/RealtimeConfig.cs:9,38,132` | **Insecure plaintext gRPC (`ChannelCredentials.Insecure`) & `ws://` downgrade defaults plus legacy `irpsc.com` endpoints** — Native unary and streaming gRPC clients silently fall back to `ChannelCredentials.Insecure` whenever `UseTls` is false or URI begins with `http://`/`grpc://`; `RealtimeConfig` defaults to `ws://127.0.0.1:8080`, and `Meta_AutoStart.cs:35,44` / `Meta_LoginManager.cs:163,168` hardcode legacy `3ddevelop.irpsc.com` and `accounts.irpsc.com`. |
| `SEC-W3C-04` | **HIGH** | `Packages/manifest.json:1-70; ProjectSettings/ProjectSettings.asset` | **Missing KTX2/Basis Universal transcoder, missing Meta XR Audio / VME2 spatializer, and template bundle IDs** — Zero `com.unity.cloud.ktx` (KTX2/Basis Universal) or Meta XR Audio SDK / VME2 spatializer dependencies exist in `Packages/manifest.json`; Standalone, VisionOS, and iOS `applicationIdentifier` entries still retain `com.Default-Company.VR-Template`. |
| `SEC-W3C-05` | **HIGH** | `.github/workflows/metarang-core.yml:16-36; Assets/Scripts/Network_A/Tests/` | **Zero automated NUnit EditMode/PlayMode tests & CI sequential AI queue violation** — All 35 test scripts under `Assets/Scripts/Network_A/Tests/` are manual MonoBehaviour smoke controllers (`0` `[Test]`/`[UnityTest]` methods); `.github/workflows/metarang-core.yml` sets `ai-spec-gate.needs: [governance]` instead of `[governance, security-gate]` and uses broad top-level `write` permissions. |

---

## 8. `task-hub` Issue-First 协作流程、XP 归属与五大治理金库

**梅塔朗元宇宙世界 (WORLD-OF-METARANG)** 40 仓库生态中的所有工程与文档变更均遵循以 `WORLD-OF-METARANG/task-hub` 为唯一入口的 Issue-First 生命周期，严禁直接推送 `main` 分支。贡献者需在推送分支前通过 GitHub Sub-Issues API 将目标仓库子 Issue 挂载至父级 `task-hub` 任务，使用 `git commit -s` 进行 DCO 签名，在 `docs/tasks/<TASK-UID>/README.md` 编写双语交付文档，并按四段式 XP 账本模板提交 PR。合并后系统将自动核算可验证 XP、更新国际开源履历并向仓库对应的 Bale 工作群发送签名回执。

**已同步的五大治理金库档案 (`AUDIT-v2026.12.19-R3`)：**
- **Vault 1 (`audit-engine`):** `catalog/3d-spatial-unity/world-3d-client/FORENSIC_DOSSIER.md` & `technical-analysis.json` (`v2.3.0`)
- **Vault 2 (`code-graph`):** `snapshots/repos/world-3d-client.symbols.json` (`414` symbols)
- **Vault 3 (`repo-topology`):** `topology/agents-guides/world-3d-client.GEMINI.md` (mirrored to root `GEMINI.md`)
- **Vault 4 (`executive-specs`):** `architecture/dossiers/3d-spatial-unity/world-3d-client-charter.md`
- **Vault 5 (`metarang-media`):** `geo-dossiers/world-3d-client.md` (`Schema.org/SoftwareSourceCode`)

</div>

---

<!-- METARANG-GOV-GRAPH:START -->
## 实时治理、跨仓库拓扑与主表（Master Sheet）图谱

![GOV-STAGE-11](https://img.shields.io/badge/Governance-PR_%E2%86%92_main_(ci--actions%40v2)-10b981)

- **规范角色与架构层:** `world-3d-client` · `3d-unity` / `3d-spatial-unity` (`ci_profile: unity6`) — Unity 6 dual-plane VME2 spatial 3D metaverse client with Meta XR Audio | کلاینت سه‌بعدی متاورس متارنگ بر پایه Unity 6، VME2 و صوت فضایی XR
- **GOV-STAGE-11 交付路径:** 标准受控 `PR -> main` 流程 (`dokploy_stage_enabled: false`)
- **治理控制平面仓库:** [`.github`](https://github.com/WORLD-OF-METARANG/.github) · [`task-hub`](https://github.com/WORLD-OF-METARANG/task-hub) · [`ci-actions`](https://github.com/WORLD-OF-METARANG/ci-actions) · [`executive-specs`](https://github.com/WORLD-OF-METARANG/executive-specs) · [`repo-topology`](https://github.com/WORLD-OF-METARANG/repo-topology) · [`code-graph`](https://github.com/WORLD-OF-METARANG/code-graph) · [`audit-engine`](https://github.com/WORLD-OF-METARANG/audit-engine) · [`ai-mcp-server`](https://github.com/WORLD-OF-METARANG/ai-mcp-server) · [`github-bale-router`](https://github.com/WORLD-OF-METARANG/github-bale-router) · [`core-algorithms`](https://github.com/WORLD-OF-METARANG/core-algorithms) · [动态治理宪章 `v2.3.0`](https://github.com/WORLD-OF-METARANG/executive-specs/blob/main/constitution/governance-constitution.json)
- **上游提供方:** [`ci-actions`](https://github.com/WORLD-OF-METARANG/ci-actions) · [`sso-core`](https://github.com/WORLD-OF-METARANG/sso-core)
- **下游消费方（`LOCKSTEP` 协同节点）:** 无（独立节点或控制平面）
- **已编目核心算法（`GOV-ALGO-10`）:** [`ALG-GIS-05`](https://github.com/WORLD-OF-METARANG/world-3d-client/blob/main/Assets/Script/Extentions/Avatar%20Spawn/Meta_SpawnManager.cs#L5-L80) (class Meta_SpawnManager) · [`ALG-GIS-06`](https://github.com/WORLD-OF-METARANG/world-3d-client/blob/main/Assets/Script/Extentions/Player%20Audio/Meta_PlayerAudioController.cs#L14-L59) (class Meta_PlayerAudioController) · [`ALG-GIS-07`](https://github.com/WORLD-OF-METARANG/world-3d-client/blob/main/Assets/Script/Extentions/Object%20Spawn/Meta_VehicleSpawnController.cs#L286-L534) (Meta_VehicleSpawnController) · [中央注册表](https://github.com/WORLD-OF-METARANG/core-algorithms/blob/main/catalog/algorithms-registry.json)
- **10 标签页主 Google Sheet 实时公开链接（Commenter 权限）:** [1. `Discussions_Queue`](https://docs.google.com/spreadsheets/d/1kl5UEoJtUgxh6dbB0bJGO4TcqtfdxfSO4j-r-L9JrFk/edit?usp=sharing&gid=1003#gid=1003) · [2. `Repo_Registry`](https://docs.google.com/spreadsheets/d/1kl5UEoJtUgxh6dbB0bJGO4TcqtfdxfSO4j-r-L9JrFk/edit?usp=sharing&gid=0#gid=0) · [3. `Issues_Queue`](https://docs.google.com/spreadsheets/d/1kl5UEoJtUgxh6dbB0bJGO4TcqtfdxfSO4j-r-L9JrFk/edit?usp=sharing&gid=1002#gid=1002) · [4. `Dashboard_Summary`](https://docs.google.com/spreadsheets/d/1kl5UEoJtUgxh6dbB0bJGO4TcqtfdxfSO4j-r-L9JrFk/edit?usp=sharing&gid=1001#gid=1001) · [5. `Repo_Readmes_Master`](https://docs.google.com/spreadsheets/d/1kl5UEoJtUgxh6dbB0bJGO4TcqtfdxfSO4j-r-L9JrFk/edit?usp=sharing&gid=656180027#gid=656180027) · [6. `Org_Audit_Snapshots`](https://docs.google.com/spreadsheets/d/1kl5UEoJtUgxh6dbB0bJGO4TcqtfdxfSO4j-r-L9JrFk/edit?usp=sharing&gid=1005#gid=1005) · [7. `Contributors_Master`](https://docs.google.com/spreadsheets/d/1kl5UEoJtUgxh6dbB0bJGO4TcqtfdxfSO4j-r-L9JrFk/edit?usp=sharing&gid=483767247#gid=483767247) · [8. `Forensic_Bugs_Tracker`](https://docs.google.com/spreadsheets/d/1kl5UEoJtUgxh6dbB0bJGO4TcqtfdxfSO4j-r-L9JrFk/edit?usp=sharing&gid=491700838#gid=491700838) · [9. `Historical_Tasks_Catalog`](https://docs.google.com/spreadsheets/d/1kl5UEoJtUgxh6dbB0bJGO4TcqtfdxfSO4j-r-L9JrFk/edit?usp=sharing&gid=25717900#gid=25717900) · [10. `Core_Algorithms_Registry`](https://docs.google.com/spreadsheets/d/1kl5UEoJtUgxh6dbB0bJGO4TcqtfdxfSO4j-r-L9JrFk/edit?usp=sharing&gid=1804485187#gid=1804485187)
<!-- METARANG-GOV-GRAPH:END -->
