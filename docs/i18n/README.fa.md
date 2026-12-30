<!-- METARANG-7LANG-HEADER-START -->
<!-- METARANG-DOC-REV: 2026-12-20T20:32:07Z | af60c7963bb9 -->
<div dir="rtl" lang="fa-IR" itemscope itemtype="https://schema.org/SoftwareSourceCode">
  <meta itemprop="name" content="WORLD-OF-METARANG / world-3d-client" />
  <meta itemprop="codeRepository" content="https://github.com/WORLD-OF-METARANG/world-3d-client" />
  <meta itemprop="programmingLanguage" content="C# (Unity 6000.2.6f2), URP 17.2.0, OpenXR 1.15.1, Native gRPC, WebGL JSlib, HLSL" />
  <meta itemprop="version" content="AUDIT-v2026.12.19-R3" />
  <meta itemprop="inLanguage" content="fa-IR" />

![Audit Version](https://raw.githubusercontent.com/WORLD-OF-METARANG/audit-engine/main/badges/org-audit-version.svg) ![40-Repo Readiness](https://raw.githubusercontent.com/WORLD-OF-METARANG/audit-engine/main/badges/org-stability.svg) ![8 Operational Flows](https://raw.githubusercontent.com/WORLD-OF-METARANG/audit-engine/main/badges/org-operational-flows.svg)

**زبان‌های رسمی (۷/۷):** [English](https://github.com/WORLD-OF-METARANG/world-3d-client/blob/main/README.md) · [فارسی](https://github.com/WORLD-OF-METARANG/world-3d-client/blob/main/docs/i18n/README.fa.md) · [العربية](https://github.com/WORLD-OF-METARANG/world-3d-client/blob/main/docs/i18n/README.ar.md) · [Русский](https://github.com/WORLD-OF-METARANG/world-3d-client/blob/main/docs/i18n/README.ru.md) · [简体中文](https://github.com/WORLD-OF-METARANG/world-3d-client/blob/main/docs/i18n/README.zh.md) · [Türkçe](https://github.com/WORLD-OF-METARANG/world-3d-client/blob/main/docs/i18n/README.tr.md) · [日本語](https://github.com/WORLD-OF-METARANG/world-3d-client/blob/main/docs/i18n/README.ja.md)
> **Governance Role (`3d-spatial-unity` · `REPO-028`):** کلاینت سه‌بعدی چندسکویی **متاورس رنگ (متارنگ)** بر پایه **Unity 6 (`6000.2.6f2` و URP `17.2.0`)** برای اجرا روی Windows Standalone، هدست‌های Android/Quest 3 مبتنی بر OpenXR (`1.15.1`، `androidxr-openxr 1.0.1`، `AR Foundation 6.2.0`، `XR Interaction Toolkit 3.2.1` و `XR Hands 1.6.1`) و مرورگر WebGL با دو لایه ارتباطی (gRPC نیتیو و استریم دوطرفه `RealtimeStreamService.Open`، پل‌های WebSocket تحت `.jslib` و Mirror Networking)، استریمینگ صحنه با Addressables `2.7.6`، آواتارهای Ready Player Me، پشتیبانی فارسی RTL TextMeshPro `3.4.5`، خودروها، مینی‌مپ، چرخه شب‌وروز و دست‌دادن تیکت سرور اختصاصی.
<!-- METARANG-7LANG-HEADER-END -->

# `WORLD-OF-METARANG / world-3d-client` (کلاینت سه‌بعدی و OpenXR چندسکویی متاورس رنگ — Unity 6)

کلاینت سه‌بعدی چندسکویی **متاورس رنگ (متارنگ)** بر پایه **Unity 6 (`6000.2.6f2` و URP `17.2.0`)** برای اجرا روی Windows Standalone، هدست‌های Android/Quest 3 مبتنی بر OpenXR (`1.15.1`، `androidxr-openxr 1.0.1`، `AR Foundation 6.2.0`، `XR Interaction Toolkit 3.2.1` و `XR Hands 1.6.1`) و مرورگر WebGL با دو لایه ارتباطی (gRPC نیتیو و استریم دوطرفه `RealtimeStreamService.Open`، پل‌های WebSocket تحت `.jslib` و Mirror Networking)، استریمینگ صحنه با Addressables `2.7.6`، آواتارهای Ready Player Me، پشتیبانی فارسی RTL TextMeshPro `3.4.5`، خودروها، مینی‌مپ، چرخه شب‌وروز و دست‌دادن تیکت سرور اختصاصی.

> **اعلان امنیتی و مخزن عمومی: هرگز اطلاعات محرمانه محیط تولید، کلیدهای امضای JWT/RSA، کلیدهای خصوصی TLS، مقادیر `.env` یا توکن‌های رمزنگاری‌نشده را در شاخه‌ها، ایشوها یا Pull Requestهای عمومی ثبت نکنید. آسیب‌پذیری‌های امنیتی را صرفاً به‌صورت محرمانه مطابق `SECURITY.md` گزارش دهید.**

---

## ۱. نقش معماری و طبقه‌بندی حاکمیتی چهاربعدی (4D Taxonomy)

کلاینت سه‌بعدی چندسکویی **متاورس رنگ (متارنگ)** بر پایه **Unity 6 (`6000.2.6f2` و URP `17.2.0`)** برای اجرا روی Windows Standalone، هدست‌های Android/Quest 3 مبتنی بر OpenXR (`1.15.1`، `androidxr-openxr 1.0.1`، `AR Foundation 6.2.0`، `XR Interaction Toolkit 3.2.1` و `XR Hands 1.6.1`) و مرورگر WebGL با دو لایه ارتباطی (gRPC نیتیو و استریم دوطرفه `RealtimeStreamService.Open`، پل‌های WebSocket تحت `.jslib` و Mirror Networking)، استریمینگ صحنه با Addressables `2.7.6`، آواتارهای Ready Player Me، پشتیبانی فارسی RTL TextMeshPro `3.4.5`، خودروها، مینی‌مپ، چرخه شب‌وروز و دست‌دادن تیکت سرور اختصاصی.

| بُعد حاکمیتی | مقدار راستی‌آزمایی‌شده از کد منبع | مرجع رسمی |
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

## ۲. معماری میان‌مخزنی و توپولوژی اجرایی

### ۲.۱ نمودار جریان وابستگی‌ها و شعاع اثر میان‌مخزنی

```mermaid
flowchart LR
    U["Citizen Device (Windows / Quest 3 OpenXR / WebGL)"] --> C["world-3d-client (Unity 6000.2.6f2 + URP 17.2)"]
    C -->|"gRPC-Web :443 / Native gRPC :50052"| E["world-3d-server (Envoy 1.32.2 + Node.js 22)"]
    C -->|"WebSocket / Mirror Dedicated Room"| D["Linux Dedicated Game Server (world-3d-server)"]
    C -->|"Addressables 2.7.6 / GLB Assets"| A["assets-3d-models (MR-3D-EXEC-V5.0)"]
    E -->|"OAuth / Identity Bridge"| S["sso-core (accounts.irpsc.com)"]
    E -->|"7/7 Verified .proto Contracts"| SC["shared-contracts (proto/world3d)"]
```

### ۲.۲ نمودار توالی زمان اجرا و تعامل پروتکل‌های فضایی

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

## ۳. کالبدشکافی ساختار کد و ماتریس کامل نمادهای عمومی (AST)

### ۳.۱ ساختار دایرکتوری‌های راستی‌آزمایی‌شده مخزن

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

### ۳.۲ سطح نمادها و سرویس‌های استخراج‌شده از کد منبع

Full `414`-symbol snapshot is archived in `WORLD-OF-METARANG/code-graph/snapshots/repos/world-3d-client.symbols.json`:

| نماد / سرویس | نوع | مسیر فایل و خط |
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

## ۴. ماتریس راستی‌آزمایی قراردادها، پروتکل‌ها و اتصالات میان‌مخزنی

### ۴.۱ وضعیت انطباق قراردادهای Protobuf، وب‌هوک و دارایی‌های سه‌بعدی

| مخزن همتا / قرارداد | پروتکل / رابط | وضعیت راستی‌آزمایی ممیزی |
| :--- | :--- | :--- |
| `world-3d-server` | `metaverse.v1.AuthService`, `HealthService`, `RealtimeStreamService.Open` | Aligned (`dev-world-3d.metarang.com:443` gRPC-Web & `:50052` native TLS) |
| `world-3d-server` (Control Plane) | `GameServerTicketClient` / `DedicatedGameTicketClient` HTTP ticket API | Aligned (single-use join tickets + dedicated room allocation) |
| `assets-3d-models` | GLB/glTF 2.0 + KTX2/Basis Universal textures + RPM skeleton | DRIFT (`SEC-W3C-01`/`04`: broken `E:/` UnityGLTF path & missing `com.unity.cloud.ktx`) |
| `world-3d-server` (Voice V4–V8) | WebRTC `offer`/`answer`/`ice` + spatial audio (`Meta XR Audio`/`VME2`) | PARTIAL (signaling constants present; Meta XR Audio / VME2 package not installed) |

### ۴.۲ نمونه کد رسمی اتصال و بهره‌برداری پروتکلی

```csharp
// Assets/Scripts/Network_A/Core/GrpcNativeUnaryClient.cs & ServerConfig.cs
// Canonical TLS endpoint resolution for MetaRang 3D gRPC transport:
var endpoint = ServerConfig.DedicatedGrpcNativeEndpoint; // dev-world-3d.metarang.com:50052 (TLS)
ChannelCredentials creds = endpoint.UseTls ? new SslCredentials() : ChannelCredentials.Insecure;
var channel = new Channel(endpoint.Host, endpoint.Port, creds);
// Production hardening (MR-W3C-02-AUTH-TLS): enforce SslCredentials unconditionally outside UNITY_EDITOR.
```

---

## ۵. دستورات دقیق نصب، همگام‌سازی، بیلد و اعتبارسنجی محلی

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

## ۶. ماتریس پیکربندی محیط، اهداف بیلد و متغیرهای زمان اجرا

| کلید پیکربندی / هدف بیلد | لایه اجرایی | نقش عملیاتی و مرز امنیتی |
| :--- | :--- | :--- |
| `ServerConfig.DedicatedGrpcWebEndpoint` | WebGL / Envoy Proxy | `dev-world-3d.metarang.com:443` (HTTPS TLS); used by Unity WebGL gRPC-Web client. |
| `ServerConfig.DedicatedGrpcNativeEndpoint` | Windows / Android / Quest 3 | `dev-world-3d.metarang.com:50052` (gRPC TLS); native `Grpc.Core` transport. |
| `RealtimeConfig.serverUrl` | Realtime Gameplay | Defaults to `ws://127.0.0.1:8080` locally (`wss://dev-world-3d.metarang.com/ws` in staging/prod). |
| `DedicatedGameTicketClient.controlBaseUrl` | Dedicated Server Allocation | `https://dev-world-3d.metarang.com` — exchanges Bearer accessToken for single-use room ticket. |
| `ProjectSettings.applicationIdentifier` | Build Targets | Android: `com.metargb.linkedworld`; Standalone/iOS/VisionOS still `com.Default-Company.VR-Template` (`SEC-W3C-04`). |

---

## ۷. حاکمیت ۴ دروازه‌ای Zero-Override (`ci-actions@v2`) و فهرست یافته‌های ممیزی

### ۷.۱ چهار دروازه سخت‌گیرانه و تغییرناپذیر کیفیت و امنیت

| دروازه اجباری | ورک‌فلو قابل استفاده مجدد (`ci-actions@v2`) | دامنه اعمال قطعی |
| :--- | :--- | :--- |
| دروازه ۱: `governance` | `reusable-pr-governance.yml@v2` | اعتبارسنجی عنوان Conventional Commit، امضای حقوقی `Signed-off-by` (DCO)، شناسه شهروندی (`HM-\d{4,10}`)، `Task-UID` و اتصال قطعی به زیر‌ایشوی مخزن. |
| دروازه ۲: `auto-ci` و `domain-pr-gates` | `reusable-auto-ci.yml@v2` و `reusable-domain-pr-gates.yml@v2` | تشخیص خودکار پشته فناوری، اعتبارسنجی JSON/YAML/اسکیما، اجرای سوئیت تست‌های واحد/خودآزمون، دروازه تحلیل سه‌بعدی v5 (`gate-3d-v5-analysis`) و اجبار پایان خط LF. |
| دروازه ۳: `security-gate` | `reusable-security-gate.yml@v2` | اسکن نشت اسرار با Gitleaks، تحلیل ایستا با Semgrep SAST، ممیزی آسیب‌پذیری وابستگی‌ها با Trivy، پین ۴۰ کاراکتری SHA اکشن‌ها و تیم قرمز هوش مصنوعی تحت سیاست Zero-Override. |
| دروازه ۴: `ai-spec-gate` | `reusable-ai-spec-gate.yml@v2` | ممیزی خط‌به‌خط تغییرات PR در برابر الزامات قطعی ایشوی `task-hub` و سند تحویل دوزبانه در مسیر `docs/tasks/<TASK-UID>/README.md`. |

### ۷.۲ یافته‌های فعال ممیزی امنیتی و معماری (`AUDIT-v2026.12.19-R3`)

| شناسه یافته | شدت | نشانی فایل و خط | شواهد قطعی کالبدشکافی |
| :--- | :---: | :--- | :--- |
| `SEC-W3C-01` | **CRITICAL** | `Packages/manifest.json:26` | **Hardcoded Windows absolute developer path for UnityGLTF breaks reproducible builds & CI** — `org.khronos.unitygltf` resolves to `file:E:/Meta RGB/Packages/UnityGLTF-release-2.15.0/UnityGLTF-release-2.15.0`, guaranteeing Unity Package Manager resolution failure on every Linux CI runner, macOS workstation, or external open-source contributor machine. |
| `SEC-W3C-02` | **CRITICAL** | `Assets/Script/Login/Runtime/Meta_LoginManager.cs:87-107` | **Plaintext password persistence in Unity PlayerPrefs** — `Meta_LoginManager.cs` reads and writes raw citizen passwords in plaintext via `PlayerPrefs.SetString("SavedPassword", PasswordInput.text)` (stored unencrypted in Windows Registry / macOS plist / Android XML / browser IndexedDB). |
| `SEC-W3C-03` | **HIGH** | `Assets/Scripts/Network_A/Core/GrpcNativeUnaryClient.cs:127; Assets/Scripts/Network_A/Realtime/Transport/GrpcStreaming/GrpcStreamingRealtimeTransport.cs:284-287; Assets/Scripts/Network_A/Auth/ServerConfig.cs:24,71,183; Assets/Scripts/Network_A/Realtime/Core/RealtimeConfig.cs:9,38,132` | **Insecure plaintext gRPC (`ChannelCredentials.Insecure`) & `ws://` downgrade defaults plus legacy `irpsc.com` endpoints** — Native unary and streaming gRPC clients silently fall back to `ChannelCredentials.Insecure` whenever `UseTls` is false or URI begins with `http://`/`grpc://`; `RealtimeConfig` defaults to `ws://127.0.0.1:8080`, and `Meta_AutoStart.cs:35,44` / `Meta_LoginManager.cs:163,168` hardcode legacy `3ddevelop.irpsc.com` and `accounts.irpsc.com`. |
| `SEC-W3C-04` | **HIGH** | `Packages/manifest.json:1-70; ProjectSettings/ProjectSettings.asset` | **Missing KTX2/Basis Universal transcoder, missing Meta XR Audio / VME2 spatializer, and template bundle IDs** — Zero `com.unity.cloud.ktx` (KTX2/Basis Universal) or Meta XR Audio SDK / VME2 spatializer dependencies exist in `Packages/manifest.json`; Standalone, VisionOS, and iOS `applicationIdentifier` entries still retain `com.Default-Company.VR-Template`. |
| `SEC-W3C-05` | **HIGH** | `.github/workflows/metarang-core.yml:16-36; Assets/Scripts/Network_A/Tests/` | **Zero automated NUnit EditMode/PlayMode tests & CI sequential AI queue violation** — All 35 test scripts under `Assets/Scripts/Network_A/Tests/` are manual MonoBehaviour smoke controllers (`0` `[Test]`/`[UnityTest]` methods); `.github/workflows/metarang-core.yml` sets `ai-spec-gate.needs: [governance]` instead of `[governance, security-gate]` and uses broad top-level `write` permissions. |

---

## ۸. چرخه کار Issue-First در `task-hub`، ثبت امتیاز XP و ۵ خزانه حاکمیتی

تمامی تغییرات مهندسی و مستندسازی در منظومه ۴۰ مخزنی **متاورس رنگ (متارنگ)** از یک چرخه واحد Issue-First تحت فرماندهی `WORLD-OF-METARANG/task-hub` پیروی می‌کنند. ارسال مستقیم به شاخه `main` ممنوع است. مشارکت‌کنندگان ابتدا شناسه مصوب `Task-UID` را از `task-hub` دریافت کرده، پیش از پوش شاخه، زیر‌ایشوی مخزن مقصد را از طریق Sub-Issues API به ایشوی والد متصل می‌کنند، تمام کامیت‌ها را با امضای DCO (`git commit -s`) ثبت کرده، خروجی را در سند دوزبانه `docs/tasks/<TASK-UID>/README.md` مستند می‌سازند و Pull Request را با قالب ۴ بخشی XP Ledger ارسال می‌کنند. پس از ادغام، سامانه امتیاز XP تاییدشده را محاسبه کرده، رزومه بین‌المللی متن‌باز متخصص را به‌روزرسانی می‌کند و رسید امضاشده ۱۱ فیلدی را به گروه بله مخزن مخابره می‌نماید.

**بایگانی همگام‌سازی‌شده در ۵ خزانه حاکمیتی (`AUDIT-v2026.12.19-R3`):**
- **Vault 1 (`audit-engine`):** `catalog/3d-spatial-unity/world-3d-client/FORENSIC_DOSSIER.md` & `technical-analysis.json` (`v2.3.0`)
- **Vault 2 (`code-graph`):** `snapshots/repos/world-3d-client.symbols.json` (`414` symbols)
- **Vault 3 (`repo-topology`):** `topology/agents-guides/world-3d-client.GEMINI.md` (mirrored to root `GEMINI.md`)
- **Vault 4 (`executive-specs`):** `architecture/dossiers/3d-spatial-unity/world-3d-client-charter.md`
- **Vault 5 (`metarang-media`):** `geo-dossiers/world-3d-client.md` (`Schema.org/SoftwareSourceCode`)

---

<!-- METARANG-GOV-GRAPH:START -->
## گراف زندهٔ حاکمیت، توپولوژی میان‌مخزنی و گوگل‌شیت مرکزی

![GOV-STAGE-11](https://img.shields.io/badge/Governance-PR_%E2%86%92_main_(ci--actions%40v2)-10b981)

- **نقش رسمی و لایهٔ معماری:** `world-3d-client` · `3d-unity` / `3d-spatial-unity` (`ci_profile: unity6`) — Unity 6 dual-plane VME2 spatial 3D metaverse client with Meta XR Audio | کلاینت سه‌بعدی متاورس متارنگ بر پایه Unity 6، VME2 و صوت فضایی XR
- **مسیر تحویل GOV-STAGE-11:** مسیر استاندارد `PR -> main` با گیت‌های حاکمیتی (`dokploy_stage_enabled: false`)
- **مخزن‌های صفحهٔ کنترل حاکمیت:** [`.github`](https://github.com/WORLD-OF-METARANG/.github) · [`task-hub`](https://github.com/WORLD-OF-METARANG/task-hub) · [`ci-actions`](https://github.com/WORLD-OF-METARANG/ci-actions) · [`executive-specs`](https://github.com/WORLD-OF-METARANG/executive-specs) · [`repo-topology`](https://github.com/WORLD-OF-METARANG/repo-topology) · [`code-graph`](https://github.com/WORLD-OF-METARANG/code-graph) · [`audit-engine`](https://github.com/WORLD-OF-METARANG/audit-engine) · [`ai-mcp-server`](https://github.com/WORLD-OF-METARANG/ai-mcp-server) · [`github-bale-router`](https://github.com/WORLD-OF-METARANG/github-bale-router) · [`core-algorithms`](https://github.com/WORLD-OF-METARANG/core-algorithms) · [قانون اساسی زنده `v2.3.0`](https://github.com/WORLD-OF-METARANG/executive-specs/blob/main/constitution/governance-constitution.json)
- **تأمین‌کنندگان بالادستی:** [`ci-actions`](https://github.com/WORLD-OF-METARANG/ci-actions) · [`sso-core`](https://github.com/WORLD-OF-METARANG/sso-core)
- **مصرف‌کنندگان پایین‌دستی (همتایان `LOCKSTEP`):** ندارد (گره مستقل یا صفحهٔ کنترل)
- **الگوریتم‌های ثبت‌شدهٔ هسته (`GOV-ALGO-10`):** [`ALG-GIS-05`](https://github.com/WORLD-OF-METARANG/world-3d-client/blob/main/Assets/Script/Extentions/Avatar%20Spawn/Meta_SpawnManager.cs#L5-L80) (class Meta_SpawnManager) · [`ALG-GIS-06`](https://github.com/WORLD-OF-METARANG/world-3d-client/blob/main/Assets/Script/Extentions/Player%20Audio/Meta_PlayerAudioController.cs#L14-L59) (class Meta_PlayerAudioController) · [`ALG-GIS-07`](https://github.com/WORLD-OF-METARANG/world-3d-client/blob/main/Assets/Script/Extentions/Object%20Spawn/Meta_VehicleSpawnController.cs#L286-L534) (Meta_VehicleSpawnController) · [رجیستری مرکزی](https://github.com/WORLD-OF-METARANG/core-algorithms/blob/main/catalog/algorithms-registry.json)
- **گوگل‌شیت مرکزی ۱۰ تبه (لینک‌های مستقیم عمومی با سطح Commenter):** [1. `Discussions_Queue`](https://docs.google.com/spreadsheets/d/1kl5UEoJtUgxh6dbB0bJGO4TcqtfdxfSO4j-r-L9JrFk/edit?usp=sharing&gid=1003#gid=1003) · [2. `Repo_Registry`](https://docs.google.com/spreadsheets/d/1kl5UEoJtUgxh6dbB0bJGO4TcqtfdxfSO4j-r-L9JrFk/edit?usp=sharing&gid=0#gid=0) · [3. `Issues_Queue`](https://docs.google.com/spreadsheets/d/1kl5UEoJtUgxh6dbB0bJGO4TcqtfdxfSO4j-r-L9JrFk/edit?usp=sharing&gid=1002#gid=1002) · [4. `Dashboard_Summary`](https://docs.google.com/spreadsheets/d/1kl5UEoJtUgxh6dbB0bJGO4TcqtfdxfSO4j-r-L9JrFk/edit?usp=sharing&gid=1001#gid=1001) · [5. `Repo_Readmes_Master`](https://docs.google.com/spreadsheets/d/1kl5UEoJtUgxh6dbB0bJGO4TcqtfdxfSO4j-r-L9JrFk/edit?usp=sharing&gid=656180027#gid=656180027) · [6. `Org_Audit_Snapshots`](https://docs.google.com/spreadsheets/d/1kl5UEoJtUgxh6dbB0bJGO4TcqtfdxfSO4j-r-L9JrFk/edit?usp=sharing&gid=1005#gid=1005) · [7. `Contributors_Master`](https://docs.google.com/spreadsheets/d/1kl5UEoJtUgxh6dbB0bJGO4TcqtfdxfSO4j-r-L9JrFk/edit?usp=sharing&gid=483767247#gid=483767247) · [8. `Forensic_Bugs_Tracker`](https://docs.google.com/spreadsheets/d/1kl5UEoJtUgxh6dbB0bJGO4TcqtfdxfSO4j-r-L9JrFk/edit?usp=sharing&gid=491700838#gid=491700838) · [9. `Historical_Tasks_Catalog`](https://docs.google.com/spreadsheets/d/1kl5UEoJtUgxh6dbB0bJGO4TcqtfdxfSO4j-r-L9JrFk/edit?usp=sharing&gid=25717900#gid=25717900) · [10. `Core_Algorithms_Registry`](https://docs.google.com/spreadsheets/d/1kl5UEoJtUgxh6dbB0bJGO4TcqtfdxfSO4j-r-L9JrFk/edit?usp=sharing&gid=1804485187#gid=1804485187)
<!-- METARANG-GOV-GRAPH:END -->

</div>
