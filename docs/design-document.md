# 《鸿窗互联》（HongChuang-Link）系统架构与详细设计文档

> **赛事**：2026 全国大学生计算机系统能力大赛操作系统设计赛（华东区域赛）
> **赛道**：鸿蒙操作系统专项赛 · 方向（2）基于鸿蒙操作系统开发用户级应用程序
> **项目名称**：鸿窗互联（HongChuang-Link）—— 面向 HarmonyOS NEXT 与 Windows 11 的跨系统局域网直连协同与操作系统教学实验平台
> **赛题**：2026年操作系统设计赛-华东区域赛-鸿蒙专项
> **团队**：中国海洋大学 · 星布谷地队（`T2026104239913926`）
> **视频演示机型**：`HUAWEI Mate 60 Pro`（HarmonyOS 版本：`7.0.0`，软件版本：`7.0.0.111(SP10C00E111R5P3patch22)`）
> **作品解说与演示视频（百度网盘）**：[鸿窗互联-功能演示成片.mp4](https://pan.baidu.com/s/1OaKziMc6MChLVy8Arxuosg?pwd=qeh5)（提取码 `qeh5`）

---

## 1. 背景、问题定位与同类方案对比

### 1.1 非同源操作系统局域网直连的工程挑战

在高校科研、软件开发、课堂演示与日常办公场景中，**HarmonyOS NEXT（纯血鸿蒙）手机与非华为品牌通用 Windows 11 电脑**之间存在高频、低延迟、高隐私要求的近场协同需求：大文件（数百 MB 至数 GB 实验数据/视频）双向断点续传、剪贴板文本与网页链接即时互投、以及手机屏幕向电脑端的低延迟实时演示投射。

从操作系统工程视角审视，这一跨系统场景面临四项典型的底层挑战：
1. **无公共 PKI 信任根下的局域网安全建链**：私有局域网 IPv4 地址（如 `192.168.x.x`、`10.x.x.x`、`100.64.x.x`）无法申请受公网 CA 信任的 TLS 证书，且 DHCP 动态换 IP 频繁；如何在不引入中心化云账号服务器、不传输长期静态明文密钥的前提下，抵御同一公共/校园 Wi-Fi 下的主动中间人（MITM）攻击，并妥善隔离客户端网络栈连接池与不同自签根 CA 的信任上下文？
2. **异构文件系统沙箱与断电崩溃一致性**：HarmonyOS NEXT 实施严格的应用沙箱与公共目录受控访问（`CoreFileKit` / `DocumentViewPicker`），传统“先下进沙箱、校验后再拷入公共目录”会造成成倍的闪存读写放大；同时 Windows 接收端若混淆内核页缓存（Page Cache）写入与非易失介质刷盘（Persistence Barrier），在意外断电或系统崩溃后极易产生“元数据偏移超前于有效落盘数据”的静默文件损坏。
3. **移动操作系统严格后台生命周期管控**：HarmonyOS NEXT 对退入后台且未持有合规长时任务的应用实施秒级冻结与套接字回收；常驻心跳保活既违背系统能效规范又易触发系统强杀，控制与数据协议必须原生顺应“前台活跃 / 后台按需保活 / 静默挂起与事件纪元补拉”的生命周期模型。
4. **TLS/TCP 承载实时流媒体时的内核缓冲膨胀（Bufferbloat）**：无线空口带宽波动时，若编码端盲目向套接字推送视频帧，超出瓶颈带宽的字节会大量积压在操作系统内核 TCP 发送缓冲区中无法撤回，导致投屏端到端延迟在数秒内线性雪崩至数秒级。

### 1.2 同类产品与开源方案定性对比（检索核实基线：2026-12）

目前围绕 HarmonyOS NEXT 与 Windows 互联，市场上已存在官方同品牌方案、若干已上架华为应用市场的第三方跨端商业/闭源应用，以及主流跨平台开源工具。本文如实梳理各方案的能力边界与本项目的差异化定位：

| 方案类别与代表产品 | HarmonyOS NEXT ↔ 任意品牌 Windows 11 | 双向大文件断点续传与崩溃恢复对账 | 实时屏幕投射 | 纯局域网直连且免云账号登录 | 免开启开发者 USB/无线调试 | 开源可审计协议、独立参考客户端与 OS 教学实验支撑 |
| --- | --- | --- | --- | --- | --- | --- |
| **华为多屏协同 / 电脑管家** | 仅限华为 PC（受硬件与分布式软总线绑定限制） | 支持 | 支持（含反向键鼠控制） | 需登录同一华为账号 | 是 | 闭源系统级商业组件 |
| **第三方鸿蒙跨端互联应用**（如 **连接我的电脑 / HCW `com.hcw.mirror`**、**鸿联 `com.honglink.mobile`**、**极光妙传**） | **支持**（已上架华为应用市场，面向任意 Windows 电脑提供传输或投屏能力） | 部分支持文件互传（未公开底层持久化屏障与掉电恢复协议） | HCW 等支持镜像/协同；极光妙传侧重互传 | 视具体应用功能与会员策略而定 | 是 | **闭源或未公开双端源码**（未公开密码学线级协议与流控/崩溃验证基准） |
| **ToDesk / 向日葵（鸿蒙版）** | 支持 | 支持 | 支持远程桌面 | **否**（依赖账号体系与公网信令/中转服务器） | 是 | 闭源商业远程控制软件 |
| **LocalSend / KDE Connect** | 主流开源跨平台工具，**尚未官方覆盖 HarmonyOS NEXT 原生端投屏与硬件密钥架构** | 支持基础传输 | LocalSend 不支持投屏 | 是 | 是 | 开源（MIT / GPL），但 2025–2026 年仍暴露多项局域网信任、路径遍历与未认证解绑高危 CVE（见下表） |
| **基于 `hdc` 的投屏工具** | 支持任意电脑 | 仅调试命令拷文件 | 支持 | 是 | **否（强依赖开发者模式与调试授权，高权限攻击面大）** | 部分开源，无应用层带外配对与设备级鉴权 |
| **鸿窗互联（本项目）** | 原生支持（HarmonyOS NEXT API 26 与 Windows 11 双向互通，含单向安全触控板/PPT 遥控与跨端系统集成） | **支持（最大 8 GiB，写透屏障 + 崩溃快照检验 0 违例 + 无压缩 ZIP 打包 + 零冗余直写保存）** | **支持（原生 Surface 直通 H.264 TSVC 硬编 + 接收端 ACK 在途窗口流控）** | **是（100% 纯局域网自足，零云端依赖）** | **是（标准用户态应用 API）** | **Apache-2.0 全栈开源 + 6 册自足线级协议 + 真机网络栈缺陷实证 + `.NET` 第二参考客户端 + 3 门配套 OS 教学实验** |

> **说明 — 本项目的核心定位**：2025 年底华为 HarmonyOS 6「鸿蒙星河互联」打通了 iOS/macOS，但面向**非华为品牌 Windows 11 电脑**的官方全功能生态依然封锁（微软 Phone Link 亦不支持纯血鸿蒙）。本项目并非商业软件功能复刻，而是面向操作系统设计赛构建一套**全栈开源、协议自足、安全与持久化不变式可枚举检验、性能与尾延迟可复现度量**的跨异构操作系统协同参考实现，并将研发过程中发现的真实系统网络栈跨 CA 连接复用缺陷（实验 E9）、文件系统持久化屏障崩溃快照检验（实验 E3）与受限带宽排队缓冲膨胀流控（实验 E8）转化为可单机复现的高校操作系统教学实验平台。

#### 1.2.1 主流开源跨端工具 2025–2026 真实安全 CVE 与本系统架构对照

局域网直连并非天然安全。2025–2026 年间，开源标杆 **LocalSend** 与 **KDE Connect** 接连披露多项高危局域网安全漏洞，直接印证了本系统在信任建立、文件名过滤、连接池隔离与协议状态机上“拒绝走捷径”的必要性：

| 开源标杆 | 公开 CVE 编号 | 风险评级 | 评级来源 | 根因摘要（据官方公告） | 鸿窗互联的架构级防护对照 |
| --- | --- | :---: | --- | --- | --- |
| **LocalSend** | `CVE-2025-54792` | Critical (CVSS v4.0: 9.3；NVD v3.1: 6.8) | CNA / NVD | 局域网发现协议缺少身份校验（≤ 1.16.1），同 Wi-Fi 未认证攻击者可冒充合法设备静默 MITM 截获与篡改传输 | 发现层仅作候选线索；带外二维码二次确认 / 2 分钟窗口 Commit-Reveal SAS + 双锚钉扎（`caDer` + `spkiPin`） |
| **LocalSend** | `CVE-2025-27142` | High (CVSS 8.8) | NVD | 上传接口缺少文件名路径净化（≤ 1.16.1），配合 Quick Save 可零交互任意写盘甚至触发 RCE | `UploadStore.IsSafeFileName` 拦截分隔符/控制符/DOS 保留名 + 专属 `inbox/` 落盘 + `:Zone.Identifier` 标记 |
| **LocalSend** | `CVE-2026-25154` | Medium (CVSS 6.1) | NVD / OpenCVE | Web 共享页面未对文件名转义（≤ 1.17.0），可触发存储型 XSS | 纯原生 ArkUI / WinUI 3 渲染，无 Web 共享页面与未转义 HTML 拼接 |
| **KDE Connect** | `CVE-2025-66270` | Medium (CVSS 4.7) | NVD / KDE 公告 | Protocol v8 双包握手未校验前后 `deviceId` 一致性（桌面端 < 25.12 / Android < 1.34.4）导致身份认证绕过 | 双向 P-256 挑战转录原文显式绑定 `deviceId`、`Nc`、`Ns` 与 `serverPin`，无跨包身份掉包裂隙 |
| **KDE Connect** | `CVE-2025-32898` | Medium (CVSS 4.7) | NVD / KDE 公告 | 8 字符静态配对核验码熵不足（桌面端 < 25.04 / Android < 1.33.0），邻近网络攻击者可暴力碰撞建立未授权信任 | 2 分钟人工限时窗口 + Commit-Reveal 6 位 SAS + 单窗最多 3 次 `Ns` 硬上限与全路径 3 次异常自动熔断（单窗概率 ≤ 3 × 10⁻⁶） |
| **KDE Connect** | `CVE-2025-32899` | Medium (CVSS 4.3) | NVD / KDE 公告 | Android 客户端（< 1.33.0）收到局域网未认证 UDP 广播即可强制解除合法已配对设备的信任关系 | 协议**彻底废除未认证 `hcl_bye` 离线/解绑报文**，设备撤销仅允许经认证控制通道或本地操作触发 |
| **KDE Connect** | `CVE-2025-32900` / `32901` | Medium (CVSS 4.3) | NVD / KDE 公告 | 未认证 UDP 广播可篡改展示设备名（32900）/ Android 客户端（< 1.33.0）未校验设备 ID 引发崩溃 DoS（32901） | 发现表硬上限 32 条 + 单源 IP 配额 + 严格字段边界校验，绝不覆写已配对信任态 |
| **KDE Connect** | `CVE-2026-111426` / `111431` | Major | KDE 安全公告（2026-10-30，[kde.org/info/security](https://kde.org/info/security/)） | 畸形报文触发 D-Bus 信号泛洪拖垮桌面（111426，桌面端 < 26.08.3）/ 畸形报文引发资源耗尽或崩溃 DoS（111431，**仅 Android 客户端** < 1.37.0） | 控制通道帧 4 KiB / 媒体信令帧 16 KiB / 文本 64 KiB / 媒体帧 4 MiB 硬上限 + 严格扁平 JSON 解析与单 IP 挑战限流 |

### 1.3 与鸿蒙分布式架构的关系界定

HarmonyOS 分布式软总线在**同源操作系统设备**之间提供内核与系统服务级的自动发现、可信组网及流式传输。**鸿窗互联不是系统级软总线替代品**，而是在**非同源操作系统（HarmonyOS NEXT 与 Windows 11）的用户态应用边界**上，完全基于开放传输标准（UDP 子网受限信标、TLS 1.3、HTTPS 分块流、WSS 控制与二进制媒体帧）与双端原生安全、存储、多媒体系统原语（鸿蒙 `HUKS`、`AssetStoreKit`、`RemoteCommunicationKit`、`CoreFileKit`、`BackgroundTasksKit`、`AVScreenCapture` + `AVCodec`；Windows `CNG/TPM 2.0`、`DPAPI`、`Kestrel TLS 1.3`、`Media Foundation`、SSE2 SIMD），实现“发现 → 带外双向认证 → 控制/数据/媒体三平面隔离协同”的完整系统闭环。

---

## 2. 需求定义与明确的非目标边界

### 2.1 核心系统目标
1. **信任可验证（G1 / G2）**：在无公网 CA 的动态 IP 局域网中建立防主动中间人的双向设备信任；网络全程**零长期静态明文凭据传输**；解决客户端 HTTP 栈跨自定义 CA 连接复用隐患；支持跨电脑重启、跨 Wi-Fi 换 IP 免重新扫码自愈，以及任一端一键撤销即时生效。
2. **持久与 I/O 可验证（G3 / G5）**：支持最大 `8 GiB` 大文件双向分块断点续传；Windows 接收端严格执行“先刷数据盘、后写透原子替换元数据”的崩溃一致性协议并通过状态枚举检验；HarmonyOS 下载端消除沙箱双写与校验多遍重读，达成 `1.0× 写 + 0.0× 额外磁盘重读`。
3. **生命周期顺应与幂等消息（G6 / M2）**：零 `READ_PASTEBOARD` 隐私权限声明下通过 `PasteButton` 安全控件与系统分享 `ohos.want.action.sendData` 实现双向 64 KiB 幂等文本/链接与文件投递；后台无传输任务时主动挂起连接，回前台通过携带服务端纪元 `serverEpoch` 与字节预算分页的事件队列无损补拉。
4. **低延迟实时可度量（G4 / M3）**：每次共享均经系统录屏隐私弹窗显式授权，基于 C++ NAPI 实现无声屏幕采集与硬件 TSVC H.264 编码、横竖屏旋转黑边剥离、接收端解码 `screen.ack` 驱动的在途帧拥塞窗口以及跨平面令牌桶限流。

### 2.2 明确排除的非目标（Non-Goals）
- **不实现电脑端反向键鼠控制手机（但支持经授权的手机端单向安全遥控电脑）**：HarmonyOS NEXT 出于系统安全隔离，禁止普通第三方应用向其他应用或桌面注入全局触摸/键盘事件；借助 `hdc` 调试通道注入则违背“免开发者调试模式”的安全底线。与之区分的是，本系统支持**手机端单向作为无线触控板与 PPT/媒体翻页遥控器安全操控电脑**（默认关闭、严格白名单与限流、严格遵守 Windows UIPI 不提权，详见 §6.7 与 `protocol/discovery-and-control.md` §3.5）。
- **不采集与传输投屏音频**：聚焦课堂演示、代码/文档审阅与移动应用展示场景；按鸿蒙 `AVScreenCapture` 与后台录屏保活约束配置音频结构后，麦克风显式关闭（`SetMicrophoneEnabled(false)`），内录音频缓冲在原生回调内直接丢弃释放，绝不编码或发往网络。
- **不维持无长时任务支撑的后台常驻网络唤醒**：不接入第三方公网推送云，亦不采用违规后台保活黑科技。默认情况下，应用退至后台且无活跃文件传输或投屏时，主动断开控制 WebSocket 让应用自然接受系统挂起；`v0.2.0` 新增**默认关闭的用户可选「后台保持连接」待命模式**，仅在用户显式开启且仍存在可用配对电脑时依赖合规 `BackgroundTasksKit` 的 `multiDeviceConnection` 长时任务（系统托管常驻通知）与 UDP 发现应答器待命，并在实时收到文件/文本/撤销时通过 `NotificationKit` `LEVEL_HIGH` 槽位发布顶部横幅通知（关闭开关、撤销全部配对或系统触发 `continuousTaskCancel` 即刻释放回落挂起）。

---

## 3. 总体架构、线程并发模型与生命周期状态机

### 3.1 对等三平面协议栈架构

为防止大文件分块塞满单条 TCP 连接的内核发送缓冲区（造成数百毫秒的应用层队头阻塞），系统在传输层将控制信令、批量文件/消息数据与实时屏幕媒体物理拆分为三个独立的 TLS 1.3 承载平面：

```mermaid
flowchart TB
    subgraph HMOS["HarmonyOS NEXT 客户端 (ArkTS + C++17 NAPI, API 26)"]
        UI_H["ArkUI 界面与生态接入层: 光感玻璃底栏 / ScanKit / PasteButton / 多文件分享 / CameraShare / 4枚同款Shortcuts / 2x2四态卡片 / 独立开关Haptics"]
        ENG_H["业务与流控引擎层: UploadClient / DownloadTask / MessageClient / RemoteControlView / ScreenShareSession + libhcl_screen.so"]
        SEC_H["信任与会话隔离层: DeviceKeyAuth (HUKS P-256 / AssetStore) + TrustedDeviceSession (四元组隔离 rcp.Session 池)"]
        LIFE_H["生命周期与发现层: LanDiscoveryManager + ControlChannelManager (batteryInfo / 验签前暂存队列) + BackgroundTransferService (含可选multiDeviceConnection待命)"]
        UI_H --> ENG_H --> SEC_H --> LIFE_H
    end

    subgraph WIN["Windows 11 桌面与宿主端 (.NET 10 + WinUI 3 + 7 工程)"]
        UI_W["桌面交互与系统集成层: MainWindow / ScreenShareWindow / SystemTray / StartupReg / ShellExt (HKCU COM) + ShellSendIPC"]
        ENG_W["存储、消息与媒体引擎层: UploadStore / SharePackageBuilder + ShareStore / MessageStore + EventLogStore / Win32RemoteInputInjector / MF+SSE2"]
        SEC_W["密码学身份与鉴权层: ProbeIdentity (TPM 2.0 / DPAPI) + PairingSession + PairRequestStore + DeviceSessionAuth"]
        HOST_W["网络宿主与跨平面调度层: Kestrel TLS 1.3 + LanDiscoveryService + ControlChannelHub + ScreenMediaHub + TransferTrafficLimiter"]
        UI_W --> ENG_W --> SEC_W --> HOST_W
    end

    LIFE_H <-->|"控制平面: WSS /v1/control (含电量与单向遥控) + UDP 45876"| HOST_W
    SEC_H <-->|"数据平面: HTTPS /v1/uploads /v1/offers /v1/messages /v1/events"| HOST_W
    ENG_H ==>|"媒体平面: WSS /v1/media/screen (32B 帧头 + H.264 TSVC / screen.ack)"| HOST_W
```

### 3.2 双端线程模型与关键锁序不变式

| 端侧 | 线程 / 执行上下文 | 核心职责 | 并发控制与锁序约束 |
| --- | --- | --- | --- |
| **HarmonyOS** | ArkUI 主线程 | 页面渲染、控制通道状态机、配对交互与设置管理 | 严禁同步整文件哈希或阻塞式大缓冲读写；`DeviceSettingsStore`、`MessageClient` 采用模块级 Promise 异步互斥链串行化首选项读写；`ControlChannelManager` 对每台设备的入站帧通过 `inboundChainByDevice` 严格串行落盘后再发 `message.ack` |
| **HarmonyOS** | 异步 I/O 与加密协程 | `fileIo` 分块读写、`cryptoFramework` / `HUKS` 异步摘要与签名、`rcp.Session` 网络请求 | `UploadDraftStore` 按 `deviceId` 分槽隔离续传草稿；`BackgroundTransferService` 聚合计算当前所需的长时任务模式集合并监听系统 `continuousTaskCancel` 事件 |
| **HarmonyOS** | C++ `AVCodec` 原生编码回调线程 | `OnEncoderNewOutputBuffer` 提取硬件编码 H.264 Annex B 码流、按单调钟回推采集时间戳、封装 32B 大端头并写入原生有界帧队列（`MAX_QUEUED_FRAMES = 16`），由 ArkTS 侧 `6 ms` 帧泵轮询 `pollEncodedFrame()` 拉取发送 | **铁律**：回调线程内零睡眠、零网络 I/O，绝不在回调线程内直接调用 `OH_VideoEncoder_Stop/Destroy`（通过携带会话代际 `g_sessionGeneration` 校验的分离清理线程异步回收，防止死锁与快速重启误杀新会话），销毁时同步释放 `OH_NativeWindow_DestroyNativeWindow` |
| **Windows** | Kestrel 异步 I/O 线程池 | 并发处理三个平面的 HTTPS 请求与 WSS 帧 | **严格单向锁序**：涉及设备信任表与会话表联动时（如撤销设备或验签），一律先在 `DeviceStore` 锁外完成快照或严格遵循 `DeviceStore → DeviceSessionAuth` 单向调用，**严禁在持有 `DeviceSessionAuth._gate` 期间反向调用 `DeviceStore`**（根除交叉死锁） |
| **Windows** | 存储引擎异步状态机 | `UploadStore` 分块落盘与 `ShareStore` 分块读取 | `UploadStore._gate` 仅保护微秒级内存元数据转换；网络请求体读取、断点续传前缀哈希重建与 `CompleteAsync` 全文件复核均在释放 `_gate` 后于锁外流式执行，并由单记录 `IsBusy` 标志阻止同一上传并发重入；`ShareStore` 仅在入口短暂加锁递增读者引用计数，底层 `RandomAccess.ReadAsync` 全程无锁并发 |
| **Windows** | 专用后台 OS 解码线程与 WinUI UI 线程 | 独立 OS 线程（`HclScreenDecode`）按会话隔离有界通道消费 H.264 访问单元执行 MFT 解码与 SSE2 SIMD `NV12→BGRA` 转换，UI 线程单槽原子换帧渲染 | 解码全程绑定同一 OS 线程确保 Media Foundation / COM 套间 `CoInitializeEx` 与 `CoUninitialize` 严格同线程成对；遵循“**H.264 参考链解码不可跳、UI 位图呈现可跳最新帧**”原则；`DiagnosticsHostService` 停止宿主时采用局部变量快照释放，杜绝并发空引用 |

### 3.3 连接生命周期状态机

```mermaid
stateDiagram-v2
    [*] --> 未配对
    未配对 --> 待双端确认: 扫码兑付(202 Pending) / 免扫码窗口开启下提交 SAS Commit-Reveal
    待双端确认 --> 已配对离线: 电脑操作员允许 + 手机校验落盘(HUKS公钥 + Asset FIRST_UNLOCKED)
    待双端确认 --> 未配对: 拒绝 / 超时 / 连续3次异常触发配对窗口熔断
    已配对离线 --> 连接中: 自动重连策略 / 用户手动点击连接 / 同CA+PIN信标换IP自愈
    连接中 --> 前台在线: 双向P-256挑战换取单次wsTicket + hello.serverProof钉扎验签通过
    连接中 --> 挑战重试: HTTP 409 challenge_expired (时钟跳变/弱网超时，自动重新申请挑战)
    挑战重试 --> 连接中: 立即重发起新挑战
    连接中 --> 需重新配对: HTTP 401 unauthorized (仅标记needsRepairing，绝不清空用户待发消息队列)
    前台在线 --> 后台挂起: 默认且未开启后台保持连接、无活跃传输/投屏(主动关闭WSS释放资源)
    后台挂起 --> 连接中: 回到前台自动重连 + 校验serverEpoch分页补拉离线事件
    前台在线 --> 手动已断开: 用户点击断开连接(抑制自动重连与信标唤醒)
    手动已断开 --> 连接中: 用户点击连接
    前台在线 --> 需重新配对: 收到服务端 revoked 控制帧或 HTTP 401
    需重新配对 --> 未配对: 用户二次确认删除配对记录或重新扫码覆盖
```

---

## 4. 信任模型与 STRIDE 威胁分析

本系统的安全模型界定为“**带外认证的设备级双向信任与非对称持有证明（Out-of-Band Authenticated Mutual Device Trust with Asymmetric Proof-of-Possession）**”。

### 4.1 STRIDE 威胁建模与防护矩阵

| STRIDE 类别 | 局域网攻击者能力与攻击场景 | 本系统的纵深防御机制 |
| --- | --- | --- |
| **S — 身份伪造（Spoofing）** | ① 同一 Wi-Fi 下伪造电脑 UDP 信标诱导手机连入恶意服务端；<br/>② 冒充已配对手机访问上传/下载/消息接口；<br/>③ **旁人近距离偷拍电脑屏幕上的配对二维码并抢先发起扫码兑付** | ① 客户端仅信任配对锚定的专属 `caDer` + 服务端固定叶公钥 `spkiSha256` 双重钉扎，且 `/v1/control` 首帧必须通过服务端私钥签名 `serverProof` 校验；<br/>② 网络全程不传输长期静态凭据，每次会话由手机使用 ECDSA P-256 私钥签名绑定了 `serverPin` 的双向随机数挑战；<br/>③ **二维码邀请单次即焚且强制进入 `202 Accepted` 待人工二次确认态**，电脑弹窗显式展示请求手机名称与来源 IP，须电脑前本人点击「允许此设备配对」后方才签发信任（批准后二维码弹窗自动关闭） |
| **T — 数据篡改（Tampering）** | ① 局域网链路层篡改传输字节；<br/>② 反向分享期间本地源文件被意外或恶意改写导致手机拼出脏文件 | ① 全平面强制 **TLS 1.3**（AEAD 加密认证），拒绝 TLS 1.2 及明文回退；<br/>② 上传携带单块 `X-Chunk-Sha256`（不匹配返回 `422` 且偏移零前移）+ 整文件流式 SHA-256 落盘复核；反向分享预计算全块哈希清单，文件大小或最后修改时间一旦变动立即退役句柄返回 `410 offer_gone` |
| **R — 抵赖（Repudiation）** | 未经授权的配对尝试、设备撤销或异常爆破发生后缺乏本地可核查状态记录 | 电脑端对每次扫码审批（含请求设备名与远端 IP）、免扫码 SAS 审批、配对窗口异常熔断原因及设备授权撤销均在界面状态通知与持久化设备信任账本（`pairedAtUtc`、`lastSeenUtc`、`lastKnownIp`、`keyTier`）中留存确定性本地审计记录 |
| **I — 信息泄露（Information Disclosure）** | ① 被动嗅探局域网广播追踪手机长期身份；<br/>② 窃取应用普通沙箱文件提取设备凭证；<br/>③ 投屏期间手机切换到密码输入等敏感窗口导致画面外泄 | ① 手机端**不进行周期性 UDP 广播**，仅在用户主动扫描时使用内存级会话随机 `instanceId`；电脑端在 Windows NLA 识别为“公用网络”时默认抑制自动广播并发出防火墙风险提示；<br/>② 手机私钥优先存于 **HUKS 硬件 TEE**（不可导出），配对资产存入 `AssetStoreKit`（`DEVICE_FIRST_UNLOCKED`）；Windows 根 CA 优先存于 **TPM 2.0 PCP** 或 **DPAPI** 加密文件；普通界面隐藏原始 44 位 Base64 公钥指纹与内部设备 ID；<br/>③ 投屏监测系统隐私窗口状态，触发时实时下发 `screen.privacy` 启用桌面端毛玻璃遮罩，结束共享后立即清空帧缓冲不留残影 |
| **D — 拒绝服务（Denial of Service）** | ① 伪造未认证离线报文驱逐在线设备；<br/>② 洪泛免扫码配对请求、利用重发/取消碾压碰撞 6 位 SAS 或洪泛未消费认证挑战撑爆内存；<br/>③ 建立极慢速 HTTP 上传流占死全局存储锁 | ① 协议废除任何未认证离线通知，发现表设 32 条硬上限与单源 IP 配额；<br/>② **免扫码配对默认关闭**，需电脑端人工开启 **2 分钟限时安全窗口**，活动待审批请求硬限 `MaxPending = 8` 条（总保留记录上限 `MaxStoredEntries = 64` 条）、单窗跨全部源 IP 硬限最多签发 **`MaxWindowIssuances = 3` 次 `Ns`**，且**任意异常尝试（被拒 / 承诺不匹配 / 超时未揭示 / 主动 `/cancel` / 同源替换任意未终态请求）满 3 次立即自动熔断关闭窗口**，批准任一请求同步关窗并拒绝竞争挂起项；挑战接口限制单源 IP 最多 16 个未消费挑战（超出返回 `429`）；<br/>③ `UploadStore` 在全局锁外接收网络流与后台脱附重建大文件前缀哈希，控制广播单连接设 3 秒发送超时 |
| **E — 权限提升（Elevation of Privilege）** | ① 构造 `../../` 或 `CON/NUL` 恶意文件名穿越写入系统目录，或诱骗用户静默运行外来可执行文件；<br/>② 利用单向遥控指令向管理员提权窗口注入按键/任意键码或伪造卡死左键；<br/>③ 利用多文件 ZIP 打包触发符号链接逃逸或路径穿越；<br/>④ 本机其他低权限/他用户进程向右键菜单 IPC 管道注入恶意路径 | ① `UploadStore.IsSafeFileName` 拦截分隔符/控制符/DOS 保留名并写入 NTFS `:Zone.Identifier`（`ZoneId=3`）；<br/>② 遥控默认关闭，`RemoteInputProtocol`（`MaxDepth=4`）仅允许 5 类点击与 11 项安全动作白名单、按类滑动窗口限流（`left_up` 豁免防卡死），`Win32RemoteInputInjector` 遇提权窗口返回 `uipi_blocked` 绝不提权并在关闭/断连/撤销/急停自动 `ReleaseHeldInputs()`；<br/>③ `SharePackageBuilder` 跳过 `ReparsePoint`/符号链接、拒绝 `..`/盘符/DOS 保留名、强制 `8 GiB` 上限与引用计数延迟清理；<br/>④ `ShellSendIpcService` 采用 `PipeOptions.CurrentUserOnly` 且按当前用户 SID 隔离命名管道 `HongChuangLink.ShellSend.<CurrentUserSID>` 并白名单复核路径 |

### 4.2 诚实声明的安全边界与当前局限
1. **同用户会话本地特权边界**：Windows 同一登录用户会话内已获得同等用户权限的本地恶意进程（可直接调用当前用户 DPAPI 解密或读取进程内存）属于操作系统本地用户态隔离边界之外，不在应用层防护声明范围内。
2. **客户端密钥档位自报属性**：手机在配对请求中上报的 `clientKeyTier`（`huks_tee` 或 `software`）当前未附带硬件远程证书链证明（Key Attestation）。服务端将其作为诊断与界面诚实展示标签（WinUI 显式标注为 `手机上报：HUKS 硬件密钥`），**绝不将其作为放宽权限或绕过挑战验签的授权依据**。
3. **Windows 叶证书 CNG 容器生命周期**：因 Windows 11 `Schannel` TLS 1.3 运行在独立的 `lsass.exe` 系统进程中，Kestrel 服务端叶证书无法使用纯内存 `EphemeralKeySet`，因此采用 `UserKeySet` 命名容器并在证书轮换与宿主正常退出（`Dispose`）时显式调用 `CngKey.Delete()` 删除；针对进程掉电或被强杀的极端情况，`ProbeIdentity` 通过 `active-leaf-cng.txt` 持久账本在下次启动时自动清扫上次遗留的孤儿软件容器。

---

## 5. 跨系统通信协议规范体系

完整的线级报文结构、字段约束、状态码矩阵与跨端共享密码学测试向量定义于仓库 [`protocol/`](../protocol/) 目录：

1. **[协议总览与三平面架构（`protocol/README.md`）](../protocol/README.md)**：端口分配、TLS 1.3 密码套件约束与 M0 连通性探针。
2. **[设备配对与非对称挑战认证（`protocol/pairing-and-auth.md`）](../protocol/pairing-and-auth.md)**：二维码邀请（`version=1` JSON）人工审批流、2 分钟限时窗口下的 Commit-Reveal 6 位 SAS 免扫码配对、双向 P-256 挑战转录二进制布局、`409 challenge_expired` 与 `401` 解耦语义。
3. **[局域网发现与生命周期控制通道（`protocol/discovery-and-control.md`）](../protocol/discovery-and-control.md)**：UDP `45876` 单子网信标、同根 CA+PIN 换 IP 自愈、`/v1/control` 握手 `serverProof` 验签、内联电量同步、验签前暂存回放与单向安全遥控契约、单调时钟 RTT 测量收敛、`serverEpoch` 纪元与 `128 KiB` 分页（`hasMore`）。
4. **[可恢复分块上传与崩溃一致性（`protocol/resumable-upload.md`）](../protocol/resumable-upload.md)**：1 MiB 分块对齐、单块 `X-Chunk-Sha256`、`409 activeUploadId` 孤儿冲突自愈、30 分钟静默超时自动接管与掉电恢复不变式。
5. **[单文件直通与多文件/文件夹无压缩打包分享（`protocol/reverse-transfer.md`）](../protocol/reverse-transfer.md)**：单文件零拷贝直通、多对象 `NoCompression` 流式 ZIP 打包、安全过滤、引用计数清理、自适应分块（1–4 MiB）与客户端同目录 `.part` 原子保存契约。
6. **[双向幂等文本/链接消息与系统分享（`protocol/messages.md`）](../protocol/messages.md)**：64 KiB UTF-8 载荷上限、`(deviceId, requestId)` 幂等去重、离线待发队列与 `message.ack` 送达确认顺序。
7. **[低延迟无声屏幕投射与拥塞控制（`protocol/media.md`）](../protocol/media.md)**：32 字节大端二进制媒体帧头（魔数 `'H','L'`、微秒采集/编码时间戳、宽高、旋转角、TSVC 时域层号、降级等级）与 `screen.ack` 反馈流控协议。
8. **[跨端共享固定测试向量（`protocol/test-vectors/auth-and-sas-v1.json`）](../protocol/test-vectors/auth-and-sas-v1.json)**：由 Windows `xUnit` 测试套件与 HarmonyOS `ProtocolVectorSelfTest.ets` 双向逐字节核验，确保 SAS 计算、ECDSA P-256 DER 签名和 32 字节帧头编码跨语言零偏差。

---

## 6. 核心子系统实现详解与鸿蒙特性深度利用

### 6.1 信任域隔离会话池与真机网络栈缺陷规避（G1）

在阶段 P1 的真机预研（实验 E9，脱敏记录与负责任披露状态见 [`docs/findings/trust-context-reuse.md`](findings/trust-context-reuse.md)，华为安全奖励计划已获受理 **`HWSA26-06201****`**、待厂商确认）中，我们通过服务端 TLS 层前的连接计数对照观察到：HarmonyOS `@kit.NetworkKit` 的 `http` 模块在切换无关自定义根证书 `CA_B` 甚至附加 `Connection: close` 请求同一 `(host, port)` 时，仍可能命中既有连接池跳过对新信任锚点的完整 X.509 校验（按负责任披露原则，本文档不公开上游源码行号、内部函数名及一键复现命令）。

针对这一操作系统网络栈实证特性，[`TrustedDeviceSession.ets`](../harmonyos/entry/src/main/ets/pairing/TrustedDeviceSession.ets) 与 [`PairingConnection.ets`](../harmonyos/entry/src/main/ets/pairing/PairingConnection.ets) 实施了三层隔离设计：
1. **废弃散装 `http.createHttp()` 直连**，统一采用 `@kit.RemoteCommunicationKit` 的 `rcp.Session`，以完整信任域四元组 `address:port|pin|caDer`（去空白规范化 Base64 `caDer`）作为唯一池化键（LRU 容量上限 `MAX_POOLED_SESSIONS = 6`）；
2. **显式重申每请求安全配置**：规避 `rcp.Request.configuration` 整块替换会话级 `security` 配置的陷阱，在每次请求上显式绑定专属 `remoteValidation`（`CA PEM`）、`certificatePinning`（`SHA-256 SPKI Pin`）与 `proxy: 'no-proxy'`；
3. **带在途引用计数的变更即焚生命周期**：每条池化会话维护在途请求计数 `inFlight`；一旦配对覆盖、主动断开、收到 `401/403` 或发生任何 TLS 传输错误，立即将其移出会话池并标记退役，待并发在途请求归零后调用 `session.close()` 彻底释放底层连接池（避免连带打断同设备并发在途请求）。

### 6.2 双端硬件信任根与免扫码窗口熔断保护（G2）

```mermaid
sequenceDiagram
    autonumber
    participant User as 用户 (双端肉眼比对)
    participant HM as HarmonyOS (HUKS TEE + AssetStore)
    participant Win as Windows 11 (TPM 2.0 / DPAPI + WinUI 3)
    Win->>Win: 用户点击「开启 2 分钟免扫码配对窗口」(默认关闭)
    HM->>HM: HUKS TEE 内生成不可导出 ECDSA P-256 密钥对，生成随机 Np
    HM->>Win: POST /v1/pair/requests (clientInstanceId, SPKI公钥, Commit=SHA256(Np))
    Win-->>HM: 201 Created (requestId, Ns, pollToken；单窗跨源硬上限 3 次 Ns 发放)
    HM->>Win: POST /v1/pair/requests/{id}/reveal (揭示 Np)
    Win->>Win: 恒定时间核验 SHA256(Np)==Commit (不匹配/替换/取消/拒绝满3次立即熔断关窗)
    HM->>User: 独立计算并展示 6 位 SAS 码
    Win->>User: 独立计算并展示 6 位 SAS 码 + 请求设备名与 IP
    User->>Win: 核对一致后点击「允许配对」(立即关窗并拒绝竞争挂起请求)
    User->>HM: 点击「验证码一致，确认保存」→ POST .../ack (双端最终落盘)
    HM->>HM: 写入 AssetStore (DEVICE_FIRST_UNLOCKED，支持首次解锁后锁屏续传)
```

- **手机端（[`DeviceKeyAuth.ets`](../harmonyos/entry/src/main/ets/pairing/DeviceKeyAuth.ets)、[`PairingAsset.ets`](../harmonyos/entry/src/main/ets/pairing/PairingAsset.ets)）**：优先通过 `@kit.UniversalKeystoreKit` 在 HUKS 硬件 TEE 内生成不可导出的 ECDSA P-256 密钥对（`HUKS_ALG_ECC`、`HUKS_ECC_KEY_SIZE_256`、`HUKS_KEY_PURPOSE_SIGN | HUKS_KEY_PURPOSE_VERIFY`）；配对元数据与软件回退凭据设置 `asset.Accessibility.DEVICE_FIRST_UNLOCKED`，解决用户开启长时大文件上传后手机自动息屏锁屏导致无法续签会话令牌的问题。
- **电脑端（[`ProbeIdentity.cs`](../windows/HongChuangLink.Core/ProbeIdentity.cs)、[`PairRequestStore.cs`](../windows/HongChuangLink.Host/PairRequestStore.cs)）**：全新状态目录优先通过 `Microsoft Platform Crypto Provider` 在 TPM 2.0 硬件内生成不可导出根 CA 私钥（`tpm2`），无 TPM 环境自动回退至当前用户 DPAPI 保护的加密根证书（`dpapi`），并在回退跨整秒边界时自动刷新时间并夹取叶证书 `NotBefore >= issuer.NotBefore`；服务端固定叶证书公钥（SPKI PIN 恒定）并按 12 小时有效期提前 1 小时热续签，手机无需重新配对即可跨天无缝重连。

### 6.3 写透持久化屏障、锁外流式哈希与受 ALICE 启发的崩溃快照检验（G3）

在 [`UploadStore.cs`](../windows/HongChuangLink.Host/UploadStore.cs) 中，为同时兼顾高并发响应性、大文件低内存开销与掉电数据零损坏：
1. **锁外重 I/O 与 `IsBusy` 细粒度互斥**：全局异步锁 `_gate` 仅在校验偏移与切换内存状态时短暂持有；分块网络流读取（租用 `ArrayPool<byte>.Shared`）、单块 `X-Chunk-Sha256` 校验、跨重启断点续传时的历史前缀后台脱附流式哈希重建（`PrimingHashTask` 独立于单次 HTTP 请求取消令牌，避免慢盘大文件因单块超时反复重算）、以及 `CompleteAsync` 落盘文件复核**全部移出全局锁外执行**，仅通过当前记录的 `IsBusy` 布尔锁防止同一 `uploadId` 并发修改，从而保证单个慢速弱网上传或数 GiB 文件校验绝不阻塞其他控制与消息操作。
2. **检查点批处理写透屏障**：持久化宿主默认每 `8` 个分块（`8 MiB`）或到达文件末尾时执行一次强持久化屏障——先对 `data.part`（首块写入打开句柄时以 `PreallocationSize` 提供写提示，逻辑长度与恢复均不依赖持久化预分配）调用 `Flush(flushToDisk: true)`，再以 `FileOptions.WriteThrough` 写出 `meta.json.tmp` 并刷盘，最后通过 P/Invoke `MoveFileExW(..., MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH)` 同卷原子替换 `meta.json`。
3. **启动单目录异常隔离、`O(1)` 恢复与全周期垃圾回收**：`Recover()` 对每个上传子目录实行独立异常隔离（单个文件被外部程序短暂占用时静默隔离跳过该条目，不阻塞宿主启动亦不误删可恢复 `.part`），对已处于 `completed` 状态的记录仅做 `O(1)` 元数据核验（校验 `FinalName` 非空，跳过收件箱历史大文件整盘重读与哈希重算），对 `receiving` 记录截断或回退至安全持久偏移，对全状态超 `7` 天的历史上传目录自动物理清理，并对静默超 `30` 分钟的陈旧活动任务支持自动接管或通过 `409 activeUploadId` 引导客户端幂等清理重试。
4. **生产零污染的外部装饰器持久化屏障崩溃快照检验（[`CrashStateEnumerator.cs`](../windows/HongChuangLink.Host/CrashStateEnumerator.cs)）**：生产代码不含任何测试变异分支；检验器通过 `SimulatedCrashFileSystem` 记录持久化屏障间的底层写操作，面向四类典型未刷盘刷页重排快照与 **4 KiB 页头撕裂（`CrashHeadBytes = 4096`） / 非原子对半截断**模式进行代表性断电状态检验（涵盖取消路径与二次恢复崩溃），并通过外部 `MutatingStorageFileSystem` 注入三类违规反模式验证检出能力。

### 6.4 面向鸿蒙存储栈的零冗余下载与边缘采样续传（G5）

- **下载侧零冗余直写与单写者隔离（[`DownloadTask.ets`](../harmonyos/entry/src/main/ets/download/DownloadTask.ets)）**：调用 `DocumentPickerMode.DOWNLOAD` 获取公共下载目录下的应用专属持久化目录，全新下载路径下网络分块在内存中单遍完成 `chunkSha256` 校验与全文件流式 `SHA-256` 累加后直接写入同目录隐藏 `.part` 文件，`fsync` 后同目录原子 `fileIo.rename`，将全新下载的磁盘物理读写降至 **`1.0× 写 + 0.0× 额外读`**（注：若中途异常中断触发断点续传，重启后会按需顺序回读已落盘前缀 `[0, draft.offset)` 一次以重建整文件增量哈希）；下载草稿按 `deviceId` 分槽持久化（`active-download-v2-${deviceId}`）并通过全局活跃下载单写者注册表严格禁止对同一 `.part` 文件并发截断或错乱改名。
- **上传侧随时取消、持久化授权与边缘采样快速续传（[`UploadFile.ets`](../harmonyos/entry/src/main/ets/upload/UploadFile.ets)、[`UploadClient.ets`](../harmonyos/entry/src/main/ets/upload/UploadClient.ets)）**：自 HarmonyOS API 12 起 `ohos.permission.FILE_ACCESS_PERSIST` 已调整为 `normal`（`system_grant`）普通权限；客户端已在 `module.json5` 中声明该权限并对 `fileShare.persistPermission` / `activatePermission` 做日志化调用，当持久授权不可用或被系统撤销而需跨进程重启续传时平滑回退至用户重选原文件 + 首尾各 `64 KiB` 边缘采样 `sampleSha256` 毫秒级核验（免去重读数 GiB 整文件）；同时上传任务在应用级托管注册表中支持随时点击「**取消上传**」与离开页面再返回时的进度自动重挂接。

### 6.5 生命周期感知控制通道、事件纪元分页与双向无权限消息（G6 / M2）

- **统一多模式长时任务协调、系统实况窗与可选后台待命（[`BackgroundTransferService.ets`](../harmonyos/entry/src/main/ets/services/BackgroundTransferService.ets)）**：统一汇总当前活跃的文件传输（需 `dataTransfer`）、屏幕共享（需 `audioRecording`）与可选后台待命（需 `multiDeviceConnection`，`module.json5` 已声明）状态，调用支持 `bgModes: string[]` 数组的 API 12+ 接口动态申请或更新系统长时任务；活跃传输进度更新优先采用 HarmonyOS 系统实况窗模板（`NOTIFICATION_CONTENT_SYSTEM_LIVE_VIEW` + `typeCode: 8` + `SlotType.LIVE_VIEW` + `downloadTemplate`，受限环境平滑回退 `BASIC_TEXT`）。「后台保持连接」开关默认关闭，开启且存在可用配对电脑（`needsRepairing !== true`）或在线连接时，仅允许在前台状态启动 `multiDeviceConnection` 长时任务（系统托管常驻通知；退回后台前已启动时持续保持）与 UDP `45876` 发现应答器（`UploadClient`/`DownloadTask` 收尾均检查 `!isMultiDeviceKeepAliveRunning()` 防误挂起）；后台实时收到文件、文本或撤销授权时，分别经 `LEVEL_HIGH` 槽位（`SERVICE_INFORMATION` / `SOCIAL_COMMUNICATION`）与独立通知 ID（`2101`/`2102`/`2103`，不与长时任务通知 `2026` 冲突）发布 `NOTIFICATION_CONTENT_BASIC_TEXT` 系统顶部横幅通知并携带 `hcl_quick_action` `WantAgent` 直达对应页。订阅 `continuousTaskCancel` 事件——一旦系统取消或用户在通知栏终止保活，回调链路立即停止投屏采集与待命应答器、刷新 `2×2` 卡片状态，或以保留 `.part` 与续传草稿的方式安全暂停在途上传/下载。
- **事件纪元 `serverEpoch`、`128 KiB` UTF-8 字节预算分页与缺口保护（[`EventLogStore.cs`](../windows/HongChuangLink.Host/EventLogStore.cs)、[`MessageStore.cs`](../windows/HongChuangLink.Host/MessageStore.cs)）**：服务端每次启动生成随机 128-bit `serverEpoch`，并调用 `MessageStore.ListUndeliveredOutbound()` 将上次停机前尚未收到手机 `message.ack` 的离线消息自动重挂入新事件队列；手机回前台补拉 `/v1/events?after=<seq>` 时，若发现 `serverEpoch` 变化则自动将本地游标归零重拉，单页响应按累计 `128 KiB` UTF-8 字节预算截断并置 `hasMore = true`（客户端最多连续翻 32 页）；若中途补拉失败，客户端锁定缺口状态禁止后续实时事件越过缺口推进游标，确保跨宿主重启与弱网闪断零消息丢失。
- **单调时钟同步收敛与网络监听顺序合规**：控制通道严格遵循 HarmonyOS `NetConnection` 先 `on('netAvailable')` 再 `register()` 规范；采用 `systemDateTime.getUptime(STARTUP)` 单调运行时间计算微秒级四时间戳 RTT，彻底免疫系统壁钟 NTP 跳变，攒满 8 个有效样本收敛后自动从 `5s` 降频至 `60s` 低功耗巡检。

### 6.6 原生无声投屏、横竖屏黑边剥离与接收端 ACK 在途帧流控（G4 / M3）

- **采集—硬编 Surface 直通管线与 TSVC 单通路关键帧（[`screen_stream_napi.cpp`](../harmonyos/entry/src/main/cpp/screen_stream_napi.cpp)）**：C++17 NAPI 模块配置 `OH_VideoEncoder`（H.264/AVC，`AV_PIXEL_FORMAT_SURFACE_FORMAT`，优先开启硬件 `VIDEO_ENCODER_TEMPORAL_SCALABILITY` 时域分层），通过 `OH_VideoEncoder_GetSurface` 将生产者 `OHNativeWindow*` 直连 `OH_AVScreenCapture_StartScreenCaptureWithSurface`，**消除采集侧 CPU 像素拷贝**；硬件 TSVC 激活时，关键帧请求严格仅通过随帧 `OnNeedInputParameter` 回调通道注入（不再并行调用 `OH_VideoEncoder_SetParameter`），规避双 IDR 与参考层乱序；编码回调 `OnEncoderNewOutputBuffer` 封装 32 字节大端媒体帧头后写入原生有界队列（上限 16 帧，溢出优先淘汰 `FLAG_DROPPABLE`），由 ArkTS 侧 `6 ms` 帧泵轮询 `pollEncodedFrame()` 取出经 WSS 通道发送。
- **授权就绪信令、横竖屏自适应与信箱黑边剥离（[`ScreenShareSession.ets`](../harmonyos/entry/src/main/ets/media/ScreenShareSession.ets)、[`ScreenShareWindow.xaml.cs`](../windows/HongChuangLink.App/ScreenShareWindow.xaml.cs)）**：手机端仅在用户通过系统录屏隐私确认框、采集真正进入 `STARTED` 推流态后才发送 `screen.start`（避免授权前电脑端提前误报“已同意投屏”），同时在等待授权与静止画面阶段每 10 秒发送 `screen.keepalive` 刷新 30 秒空闲定时器；通过 `display.on('change')` 监听屏幕旋转并写入帧头 `rotation` 字段同步触发新 IDR；Windows 呈现层依据手机上报的物理屏长宽比 `_peerDisplayAspect` 几何推算黑边宽度，并在上下 letterbox 或左右 pillarbox 区域抽检 6 个固定像素点（`RGB <= 24`）确认纯黑后单帧精准裁切重建 `WriteableBitmap`，消除横屏切换时的四周黑框。
- **接收端 ACK 驱动在途窗口、防震荡退避与跨平面令牌桶（[`ScreenCongestionController.ets`](../harmonyos/entry/src/main/ets/media/ScreenCongestionController.ets)、[`ScreenMediaHub.cs`](../windows/HongChuangLink.Host/ScreenMediaHub.cs)、[`TransferTrafficLimiter.cs`](../windows/HongChuangLink.Host/TransferTrafficLimiter.cs)）**：电脑端每完成一帧 Media Foundation 解码即回传 `screen.ack(seq)`；手机端限制在途未确认帧上限（默认 4 帧），一旦无线带宽跌落导致在途打满，先在 L1 轻度拥塞下无状态丢弃 TSVC `TemporalLayer = 1` 非参考增强层帧（解码器不断参考链、零花屏），待发队列满时同样优先淘汰可丢弃帧、若被迫丢弃参考帧或发送失败则释放占位并请求新 IDR，持续积压进入 L2/L3 时清空待发旧 P 帧、动态下调编码码率与 QP；回滞恢复阶段采用**20 秒非拥塞空闲基线 RTT 自适应门限**与**指数加倍恢复观察窗（`1.5s → 3s → 6s → 12s`）**，有效抑制中等受限带宽下的频繁档位震荡；同时宿主 `TransferTrafficLimiter` 在投屏活跃期间自动将并发文件上传/下载平滑限制在 `8 MiB/s`，保护实时媒体流免受同机大流量抢占。

### 6.7 电量同步、单向安全遥控与跨端系统生态集成

1. **手机电量与充电状态实时同步**：HarmonyOS 端通过 `@kit.BasicServicesKit` `batteryInfo` 读取电量百分比（`0..100`）与充电状态，内联于 `hello` 与 `ping` 控制帧；Windows `ControlChannelHub` 纯内存维护并展示于设备卡片，不落盘，断连/替换/撤销即清除。
2. **单向无线触控板与 PPT/媒体安全遥控（[`RemoteControlView.ets`](../harmonyos/entry/src/main/ets/components/RemoteControlView.ets)、[`RemoteInputProtocol.cs`](../windows/HongChuangLink.Host/RemoteInputProtocol.cs)、[`Win32RemoteInputInjector.cs`](../windows/HongChuangLink.App/Services/Win32RemoteInputInjector.cs)）**：
   - 复用 `WSS /v1/control`（零新端口）；服务端校验 `MaxDepth = 4` 并限定 5 项点击、11 项 PPT/媒体动作白名单与 `move 120/s`、`scroll 60/s`、`click/key 20/s` 单调滑动窗口限流（`left_up` 豁免防卡键）；鸿蒙端以 `pendingFramesBeforeAuth`（上限 32）暂存验签前下发的状态帧并在验签通过后回放。
   - Windows 桌面端默认关闭，开启期间全页常驻半透明柔红玻璃警示条与「一键急停」按钮；遵循 Windows UIPI（遇提权窗口返回 `uipi_blocked`），关闭/断连/撤销/急停自动调用 `ReleaseHeldInputs()`。
   - 鸿蒙端提供 `1:1` 正方形触控板、按住与双击拖拽状态机、左右对称 3D 圆柱透视滚轮与 PPT 翻页遥控面板。
3. **无压缩多文件/文件夹打包与 Windows 系统集成**：
   - [`SharePackageBuilder.cs`](../windows/HongChuangLink.Host/SharePackageBuilder.cs) 实现单文件零拷贝直通、多文件/文件夹 `CompressionLevel.NoCompression` 流式 ZIP 打包（1 MiB 池化缓冲、跳过 `ReparsePoint`/符号链接、防穿越与 DOS 保留名、重名 `(1)/(2)` 去重、`8 GiB` 上限、引用计数延迟清理与启动时 24 小时孤儿包清理）。
   - 第 7 个 Windows 工程 `HongChuangLink.ShellExt`（零外部 NuGet 依赖，`EnableComHosting=true`）以免管理员 `HKCU` 注册并复制至 `%LocalAppData%\HongChuangLink\ShellExt\<sha256_16>\` 防 `explorer.exe` 文件锁；`ShellContextMenuService.TryCleanupUnusedDeployments` 在清理旧版扩展目录前先调用 `IsAnyFileLocked`（以 `FileShare.None` 逐文件探测）拦截正在被 `explorer.exe` 占用的目录，杜绝半删运行中版本。扩展提供按系统 DPI 自适应（`16–64 px`，100% DPI 下为 `16×16`）的 PARGB32 透明图标，支持单文件直发、文件夹打包 ZIP 及多纯文件顶层并列「打包为 ZIP 发送」与「分别发送到手机」队列发送（后者在 `ShareStore` / `offer_changed` 中附带可选 `queueIndex`/`queueTotal` 序号，供手机接收页 `DownloadPanel` 实时刷新并在 `saved_direct` 完成后自动衔接下一项）；通过仅当前用户命名管道 `HongChuangLink.ShellSend.<CurrentUserSID>`（`PipeOptions.CurrentUserOnly`）或冷启动 `pending-shell-send.json` + `--shell-send` 唤醒主实例。
   - `SystemTrayService` 提供纯 Win32 `Shell_NotifyIconW` 系统托盘常驻（监听 `TaskbarCreated` 重建），`StartupRegistrationService` 管理 `HKCU\...\Run` 免管理员 `--minimized` 开机自启，`DesktopPreferencesStore` 原子持久化关闭/托盘偏好。桌面端采用 `PaneDisplayMode="Auto"` 与弹性 `Grid` 消除窄窗口截断挤压，通过 `UpdateMinWindowSizeForCurrentDpi` 按显示器 DPI 动态约束最小逻辑窗口尺寸 `720×540`（并按工作区 `94% × 92%` 封顶），双端均移除默认设备徽章 `★` 星号。
4. **HarmonyOS NEXT API 26 原生生态与光感玻璃体验**：
   - `build-profile.json5` 升级至 **`targetSdkVersion` / `compatibleSdkVersion` `26.0.0`（API 26）**，启用 `ohos.arkui.UIMaterial.state` 光感玻璃沉浸材质与悬浮胶囊底栏。
   - 系统分享 `skills` 扩展至图片/视频/音频/文件/通用对象 **`maxFileSupported: 50`** 多文件直投与设备级串行接力上传队列；接入系统相机 `cameraPicker` 免申请 `CAMERA` 敏感权限拍照直传；提供 4 项桌面快捷方式（发送文件 / 拍照直传 / PPT 遥控 / 接收分享），`v0.2.0` 配套 4 枚与 App「传输」页风格一致的 `shortcut_*.png` 图标并在 `Index.ets` 的 `openRoute()` / `ensureRouteOnTop()` 中增加栈内去重；提供 `2*2` 桌面万能服务卡片（FormKit `EntryFormAbility` + `HongChuangCard` + `FormSyncService` 事件驱动更新，零后台轮询），`v0.2.0` 改为全宽电脑名称与两行全宽胶囊直达按钮，持久化 `keepAliveEnabled` 与 `needsRepairing` 按状态展示绿灯 `已连接` / 灰灯 `未连接` / 灰灯 `已配对 · 点按连接` / 红灯 `需重新配对`，并修复 `revoked` 帧落盘前触发通知的竞态；接入线性马达触感反馈 `HapticsService`（新增普通权限 `ohos.permission.VIBRATE`），新增 `isSupportEffectSync` 缓存、时长降级与默认开启的独立设置开关（系统「系统触感反馈」关闭返回 `14600101` 时每次启动首次轻提示引导开启）。

---

## 7. 测量方法学与实验 E1–E11 实测结果

### 7.1 测量规范与环境矩阵

所有性能、崩溃一致性与流控数据均在真实硬件上由编译产物实测生成，可单机复现实验（E1、E2、E3、E4、E5、E7、E8、E10、E11）及真机预研采样（`p2-e1`/`p2-huks-probe`/`p2-key-tier`/`p2-trust-tier`）原始 JSON 归档于 [`docs/benchmarks/data/`](benchmarks/data/)，真机 8 步矩阵脱敏对照摘要与负责任披露状态归档于 [`docs/findings/trust-context-reuse.md`](findings/trust-context-reuse.md)，详见 [`docs/benchmarks/e1-e11-full-report.md`](benchmarks/e1-e11-full-report.md)。本报告严格区分两类实测环境并如实声明各实验的测量边界：
- **真机无线环境 A**：HUAWEI nova 14 Ultra（`MRT-AL10`，HarmonyOS NEXT API 26） ↔ Windows 11 家庭中文版 `10.0.22631`（Intel Core i5-12500H，16 逻辑处理器，`.NET 10.0.16`），同一局域网 WLAN TLS 1.3 直连；
- **物理主机可复现环境 B1 / B2**：均基于真实 Kestrel TLS 1.3 持久化宿主 + 协议全兼容 G7 `VirtualPhoneClient`、**连续重复 5 轮**并报告跨轮均值 ± 样本标准差及 P50 / P95 / P99 分位数——其中 **B1**（Windows 11 `10.0.22631`，16 逻辑处理器，NVMe SSD）归档未变动基线实验 **E1、E2、E3、E5、E7、E10**；**B2**（Windows 11 `10.0.26300`，32 逻辑处理器，NVMe SSD，`.NET 10.0.16`）归档经方法学重构的 **E4（动态校验计数）、E8（独立 TCP 瓶颈代理四组消融）与 E11（真实操作系统子进程强杀 `Process.Kill` 恢复）**（单行全量复现命令：`dotnet run --project windows/HongChuangLink.Probe -c Release -- --run-benchmarks --out docs/benchmarks/data --rounds 5`）。

### 7.2 信任、连接池与网络栈实证结果（实验 E1、E9 及硬件信任根）

1. **双端硬件信任根实测**：
   - 鸿蒙真机 `MRT-AL10` 执行 HUKS 自检（[`p2-huks-probe.json`](benchmarks/data/p2-huks-probe.json)）：TEE 内成功生成 ECDSA P-256 硬件密钥（91 字节 SPKI DER，71 字节 ASN.1 DER 签名，`huks_service` `TEEC_InvokeCommand` 单次签名会话耗时 `9 ms`）；
   - Windows 11 主机执行 `--key-tier`（[`p2-key-tier.json`](benchmarks/data/p2-key-tier.json)）：全新状态目录成功启用 `Microsoft Platform Crypto Provider` 硬件根密钥（`keyStorageTier: "tpm2"`），已有安装保持 `dpapi` 平滑兼容以免破坏既有配对信任锚。
2. **实验 E1（信任域会话复用 vs 短连接开销）**：

| 测试环境与连接模式 | 样本规模 | 每轮新建 TCP 连接增量 | 均值 ± 标准差 | P50 延迟 | P95 延迟 | P99 / Max 延迟 |
| --- | :---: | :---: | :---: | :---: | :---: | :---: |
| **真机 WLAN · V1 短连接** | 20 次请求 | `21` | `116.55 ms` | `110.00 ms` | `174.00 ms` | `186.00 ms` (Max) |
| **真机 WLAN · V2 会话池复用** | 20 次请求 | **`0`** | **`38.50 ms`** (-67.0%) | **`33.00 ms`** | **`62.00 ms`** | `78.00 ms` (Max) |
| **物理主机 · V1 短连接** | 5 轮 × 20 (`n=100`) | 每轮恒为 `20` | `11.973 ± 0.453 ms` | `11.587 ms` | `14.196 ms` | `17.014 ms` (P99) |
| **物理主机 · V2 会话池复用** | 5 轮 × 20 (`n=100`) | 每轮恒为 **`0`** | **`0.306 ± 0.050 ms`** (39.1×) | **`0.295 ms`** | **`0.462 ms`** | **`0.496 ms`** (P99) |

3. **实验 E9（HarmonyOS 网络栈跨自定义 CA 连接复用对照与负责任披露）**：
   - `http` 模块在切换无关 `CA_B` 乃至附加 `Connection: close` 时仍命中既有连接（TCP 连接数零增量）；`rcp.Session` 单会话复用连接且跨信任域切换 100% 触发 `1007900035 SSL connect error` 阻断；
   - 已于 2026-12-16 通过华为安全奖励计划完成负责任披露并获正式受理（脱敏编号 `HWSA26-06201****`，当前处于厂商确认阶段；脱敏摘要见 [`docs/findings/trust-context-reuse.md`](findings/trust-context-reuse.md)）。

### 7.3 存储吞吐、崩溃快照检验与故障自愈结果（实验 E2、E3、E4、E5、E11）

1. **实验 E2（16 MiB 上传检查点刷盘间隔权衡，5 轮物理 NVMe 实测）**：

| `commitIntervalChunks` | 数据流 `Flush(true)` 次数 | 原子重命名次数 | 耗时均值 ± 标准差 | 有效落盘吞吐均值 ± 标准差 | 折合比特率 |
| :---: | :---: | :---: | :---: | :---: | :---: |
| `1`（每 `1 MiB`） | 17 | 20 | `162.277 ± 12.237 ms` | `99.053 ± 7.567 MiB/s` | `830.92 Mbps` |
| `4`（每 `4 MiB`） | 5 | 8 | `112.941 ± 5.865 ms` | `141.967 ± 7.212 MiB/s` | `1190.90 Mbps` |
| **`8`（生产默认 `8 MiB`）** | **3** (-82.4%) | **6** | **`109.991 ± 11.558 ms`** | **`146.894 ± 17.043 MiB/s`** (+48.3%) | **`1232.23 Mbps`** |
| `16`（每 `16 MiB`） | 2 | 5 | `104.834 ± 6.773 ms` | `153.136 ± 9.939 MiB/s` | `1284.60 Mbps` |

2. **实验 E3（受 ALICE 启发的持久化屏障崩溃快照检验，`2,109,497 B` 跨块负载）**：

| 实现与外部装饰器变异模式 | `interval=1` (状态/违例) | `interval=2` (状态/违例) | `interval=8` (状态/违例) | 枚举检验结论 |
| --- | :---: | :---: | :---: | --- |
| **`None`（生产标准写透屏障）** | `41` / **`0`** | `36` / **`0`** | `29` / **`0`** | **合计 106 个崩溃状态 0 违例** |
| `OmitDataFlushBeforeMeta`（省数据刷盘） | `53` / **43** | `45` / **33** | `31` / **18** | 100% 捕获元数据偏移超前于有效落盘数据 |
| `PersistMetaBeforeDataWrite`（顺序反转） | `39` / **12** | `34` / **11** | `27` / **8** | 100% 捕获未写先提交违例 |
| `InPlaceNonAtomicMetaWrite`（原地覆写撕裂） | `35` / **4** | `31` / **3** | `25` / **2** | 100% 捕获非原子半截撕裂导致已确认会话丢失 |

3. **实验 E4 & E11（模拟端故障注入协议自愈与真实操作系统子进程强杀恢复，各 5 轮，环境 B2）**：
   - **E4 模拟客户端对真实 Kestrel 宿主的故障注入协议自愈**（`20/20` 项检查动态实测通过率 `100%`；*口径说明：由 `BenchmarkSuiteRunner` 模拟客户端驱动真实本地 Kestrel 宿主执行故障注入，验证协议自愈闭环而非真实无线空口丢包*）：
     - 分块单字节翻转 → `422` 拦截并重传自愈：**`68.542 ± 16.609 ms`**（P50 `58.055 ms`，P95 `90.682 ms`）；
     - 反向分享源文件被改 → `410 offer_gone` 拦截：**`2.116 ± 2.525 ms`**（P50 `1.090 ms`，P95 `5.566 ms`）；
     - 活动上传孤儿冲突 → `409 activeUploadId` 自动 `DELETE` 接管：**`38.113 ± 3.208 ms`**（P50 `38.909 ms`，P95 `41.425 ms`）；
     - 宿主重启 `serverEpoch` 轮换 → 内存事件队列纪元变更检出与重挂事件 `QueryAfter` 补拉耗时：**`0.257 ± 0.562 ms`**（P50 `0.007 ms`，P95 `1.012 ms`，零消息丢失；*仅计时新实例 `EventLogStore.QueryAfter` 纪元错配检出与重拉查询，不含 Kestrel 进程重启与 HTTPS 网络往返*）；
   - **E11 真实操作系统子进程强杀恢复（`Process.Kill / TerminateProcess`）**：独立子进程（`--e11-crash-worker`）在 `interval=4` 下向 `12 MiB` 文件写完第 7 个分块（此时 `data.part` 实测已写入 `7,340,032 B` = `7 MiB`、句柄尚未 `Dispose()`）后，由父进程直接调用操作系统 **`Process.Kill(entireProcessTree: true)`** 强制终止；随后新 `UploadStore.Recover()` 耗时 **`5.171 ± 2.111 ms`**（P50 `4.177 ms`，P95 `8.085 ms`），5/5 轮将 `data.part` 精确截断回退至 `4,194,304 B`（`4 MiB` 持久检查点），续传剩余 `8 MiB` 并完成锁外前缀哈希重建与收件箱校验耗时 **`59.702 ± 6.607 ms`**（P50 `55.885 ms`，P95 `68.741 ms`），5/5 轮整文件 SHA-256 100% 一致（注：本实验验证操作系统进程强杀与未提交尾部截断恢复，整机断电刷页重排语义由实验 E3 崩溃枚举器独立验证）。

4. **实验 E5（无锁并发读取与下载零冗余 I/O 字节账本，5 轮）**：
   - `ShareStore` 32 MiB 分块读取：单路均值 **`993.093 ± 79.689 MiB/s`**，4 路无锁并发聚合均值 **`3057.862 ± 1020.748 MiB/s`**（P50 **`3334.983 MiB/s`**，峰值 `4076.98 MiB/s`）；
   - 16 MiB 文件下载落盘账本（*测量口径注：由 `BenchmarkSuiteRunner` 使用 `CountingStorageFileSystem` 在 Windows 端构造的受控路径读写字节对照脚本测得，量化两种架构的理论与实际读写放大倍数*）：传统沙箱中转方案（含落地后校验重读）物理写入 `33,554,432 B`（**`2.0×`**）、读取 `50,331,648 B`（**`3.0×`**，若省略拷贝后二次校验仍至少需 `2.0×写 + 2.0×读`）；本项目全新下载直写同目录 `.part` + 单遍内存增量哈希 + 原子 `rename` 物理写入 `16,777,216 B`（**`1.0×`**）、额外磁盘回读 **`0 B`（`0.0×`）**（注：断点续传场景需回读一次已落盘前缀重建增量哈希）。

### 7.4 无声投屏分跳耗时、Bufferbloat 拥塞流控与跨平面限流结果（实验 E6、E7、E8、E10）

1. **实验 E6 & E7（真机硬编与桌面端流式解码 + SIMD 转换耗时）**：
   - 真机 `MRT-AL10` 海思硬件编码器 `OMX.hisi.video.encoder.avc` 原生支持硬件 TSVC，退后台 20s+ 配合 `audioRecording` 保活连续输出 `1,525` 帧零断流；
   - 真机 ↔ Windows 11 WLAN 实时投屏桌面端 HUD 瞬时采样实测（*注：下列分跳耗时为联调稳态下 HUD 实时窗口读数，非多轮落盘 JSON；另已于演示视频中以 `1080p · 239.76 fps`（帧间隔 `4.17 ms`）慢动作双屏秒表抽帧补充 `HUAWEI Mate 60 Pro`（`720×1280 @ 30fps`）物理玻璃到玻璃实测：`0–20 s` 11 点等间隔抽样 `P50 = 66 ms`、均值 `73.0 ms`、范围 `51–165 ms`（`t ≈ 6.2 s` 样本帧 `64 ms`；`t ≈ 12.1 s` 短时抖动峰值 `198 ms`，`t = 12.4 s` 恢复至 `65 ms`）*）：**`720×1280 @ 30fps`** 桌面端解码 `1.28 ms` + SIMD `NV12→BGRA` `1.59 ms` + 位图呈现 `6.32 ms`（单帧桌面端总处理 **`9.19 ms`**）；**`1088×1920 @ 30fps`** 稳态接收/呈现 `31.4 fps`，桌面端解码 `4.03 ms` + SIMD `NV12→BGRA` `2.92 ms` + 呈现 `9.84 ms`（合计 **`16.79 ms`** `< 33.33 ms` 帧周期）；
   - 本机 5 轮微秒级算子基准（E7）：`720×1280` SSE2 SIMD `NV12→BGRA` P50 **`1.890 ms`**（`1889.5 μs`），`1088×1920` P50 **`4.350 ms`**（`4349.5 μs`）。

2. **实验 E8（`2 Mbps` 独立 TCP 瓶颈代理下四组消融对照，5 轮 × 90 帧 @ 30fps，实测源码率 `3.496 Mbps`，环境 B2，2026-12-20 复测）**：
   - *测量口径与四组消融设计*：通过独立全双工环回 TCP 瓶颈代理 [`LoopbackBottleneckProxy.cs`](../windows/HongChuangLink.Probe/LoopbackBottleneckProxy.cs) 施加 **`2000 kbps` 虚拟线路序列化时钟 + `15 ms` 单向传播延迟**（源码率 `3.496 Mbps` 由 90 帧线级字节均值 `14,568.267 B` 动态计算），并新增 **`ackWindowOnly`（开启 `W = 4` ACK 窗口但不主动丢帧）** 对照组，与 `queueDropOnly` 一起分离“背压可见性”与“TSVC 减载丢帧”各自贡献及吞吐代价。

| 消融对照组 | P50 延迟（5 轮均值 ± 标准差） | P95 延迟（5 轮均值 ± 标准差） | 汇总 P99 延迟 | 最大延迟均值 | 峰值在途帧数 | 丢帧率 / 有效帧率 |
| --- | :---: | :---: | :---: | :---: | :---: | :---: |
| **无流控基线（`withoutAckWindow`）** | `1205.022 ± 8.307 ms` | **`2208.424 ± 6.865 ms`** | `2308.249 ms` | `2323.669 ms` | **`40`** | `0%` / `30.0 fps` |
| **仅本地队列丢帧（`queueDropOnly`）** | `1202.186 ± 2.927 ms` | **`2213.213 ± 4.895 ms`** | `2307.340 ms` | `2320.941 ms` | **`40`** | `0%` / `30.0 fps` |
| **纯 ACK 窗口（`ackWindowOnly`, `W = 4`, 无丢帧）** | `1204.592 ± 4.611 ms` | **`2209.889 ± 4.943 ms`** | `2307.668 ms` | `2319.642 ms` | **`4`** | `0%` / `30.0 fps` |
| **ACK 窗口 + TSVC 卸载（`withAckWindow`, `W = 4`）** | **`165.498 ± 7.147 ms`** (-86.3%) | **`189.259 ± 8.767 ms`** (**-91.4%**) | **`203.694 ms`** | **`199.216 ms`** | **`4`** | **`41.111%` / `17.667 fps`**（37 帧 L1） |

![实验 E8：2 Mbps 独立 TCP 瓶颈代理下四组消融逐帧确认延迟轨迹（第 1 轮原始样本）](benchmarks/e8-bufferbloat-curve.svg)

> 上图直接由 [`p5-e8-ack-congestion-5rounds.json`](benchmarks/data/p5-e8-ack-congestion-5rounds.json) 第 1 轮原始样本绘制：前三组曲线几乎完全重合（末帧 `2325~2337 ms`），清晰证实——仅靠本地丢帧看不见下游 TCP 拥塞，仅靠 ACK 窗口不减载又只是把排队从内核移回用户态（在途锁死 `4` 帧但 P95 仍为 `2209.889 ms`）；唯有 **“ACK 窗口背压 + TSVC 非参考层主动减载（占全部 90 帧的 `41.111%`，即 45 帧 L1 增强层中的 `37` 帧 / `82.2%`，有效帧率 `17.667 fps`，L0 参考链 100% 完整）”协同工作**，才能将有效发送率降至 `2.059 Mbps` 并将 P95 确认延迟压降至 **`189.259 ms`**（削减 **91.4%**）。

3. **实验 E10（投屏期间并发 16 MiB `/v1/offers` 生产文件下载的跨平面令牌桶整形，5 轮）**：
   - 关闭限流器时，环回并发批量文件流突发飙升至 **`1735.400 ± 290.756 Mbps`**（媒体帧确认 P95 为 `16.797 ± 0.091 ms`）；
   - 开启 `TransferTrafficLimiter`（活跃投屏自动激活 `8 MiB/s` 持续速率 + `2 MiB` 突发容量）后，并发数据面速率被极其平稳地精准整形在 **`76.200 ± 0.310 Mbps`**（与理论预期 `76.7 Mbps` 误差 `< 0.7%`），媒体帧确认 P95 延迟保持在 **`16.730 ± 0.074 ms`**。*（测量口径注：因 `127.0.0.1` 环回总带宽远超 1.7 Gbps，关闭限流在环回下本身不产生空口拥塞，故两组媒体 P95 均反映发送泵唤醒粒度；本实验定量验证了跨平面令牌桶按活跃投屏状态自动启停及精确整形精度。）*

---

## 8. 关键架构取舍论证

1. **为何拆分为控制、数据、媒体三条独立连接而非单连接多路复用**：单条 TCP 连接上的 HTTP/2 或自定义帧多路复用虽然节省连接数，但仍共享同一个内核 TCP 拥塞窗口与发送缓冲区，一旦出现单个无线重传或大块写入，控制信令与实时视频帧仍遭受传输层队头阻塞（TCP-level Head-of-Line Blocking）；独立连接配合应用层 `TransferTrafficLimiter` 可实现真正的差异化优先级与零队头干扰。
2. **为何实时投屏承载于 TLS 1.3 over TCP + 应用层 ACK 窗口 + TSVC 卸载，而非自定义裸 UDP**：在校园/办公同一 Wi-Fi AP 下，导致投屏卡顿延迟的主因是无线速率瞬降引发的**缓冲区膨胀**而非随机高丢包；实验 E8 的独立 TCP 瓶颈代理四组消融证明，若无接收端 ACK 背压仅靠本地队列丢帧依然会产生 40 帧在途雪崩（P95 `2213.2 ms`），仅靠 ACK 窗口不减载也只是将排队迁回用户态（P95 `2209.9 ms`），而通过接收端 `screen.ack` 将在途限制在 4 帧并协同卸载占全部 90 帧 `41.1%`（45 帧 L1 增强层中的 `37` 帧 / `82.2%`）的 TSVC L1 非参考层帧（有效帧率 `17.7 fps`，L0 参考链完整），就能在复用标准 TLS 1.3 强加密与免额外防火墙开洞的前提下，将 2 Mbps 受限链路 P95 确认延迟压制在 **`189.3 ms`**（削减 **91.4%**），避免自行实现 DTLS/SRTP 密钥协商与 FEC 分片重组的巨大安全风险。
3. **为何视频编码选用 H.264（VBR + 硬件 TSVC）而非 HEVC/H.265**：Windows 11 默认全新装机环境不保证预装收费的 HEVC 视频扩展，而 Media Foundation `CLSID_CMSH264DecoderMFT` 在所有 Windows 10/11 主机上 100% 开箱内置；同时鸿蒙硬件 AVC 编码器原生支持 TSVC 时域分层，契合弱网无花屏丢帧需求。
4. **为何自建 `TrustedDeviceSession` 连接池而非使用系统后台 `request.agent` 托管上传下载**：系统托管任务不支持按动态配对的自签根 CA 与叶公钥 SPKI 指纹执行细粒度钉扎隔离，亦无法支持单块 `X-Chunk-Sha256` 即时返回 `422` 回退与跨平面实时令牌桶联动。

---

## 9. 系统局限与未来演进方向

1. **反向输入控制与 Windows UIPI 边界**：受 HarmonyOS NEXT 三方应用安全沙箱约束，不支持电脑端键鼠反向操控手机屏幕；手机端单向遥控电脑严格遵守 Windows UIPI，遇管理员/提权窗口时 `SendInput` 会被系统拦截并返回 `uipi_blocked`（绝不提权绕过）。
2. **Windows 11 经典右键菜单位置**：`HongChuangLink.ShellExt` 采用免管理员 `HKCU` 注册的经典 `IContextMenu` COM 扩展（无需 MSIX 身份包绑定），在 Windows 11 资源管理器中显示于「显示更多选项」（或 `Shift + 右键`）菜单中。
3. **后台静默唤醒边界**：默认未开启「后台保持连接」且无活跃长时任务时，退入后台后主动挂起局域网连接以节省电量，电脑端发来的文本或分享变更在手机切回前台时通过 `serverEpoch` 事件队列自动补齐；用户显式开启「后台保持连接（`multiDeviceConnection`）」待命模式后，退后台可由系统托管常驻通知维持在线/待命并在实时事件到达时弹出顶部横幅通知（若系统因空闲触发 `SYSTEM_CANCEL_NOT_USE_MULTI_DEVICE` 等取消回调，则自动释放应答器、回落挂起并刷新 `2×2` 卡片状态；长周期后台稳定性仍待进一步真机复测）。
4. **桌面端 GPU 零拷贝渲染演进**：当前 Windows 端采用 Media Foundation 低延迟解码配合 SSE2 SIMD `NV12→BGRA` 转换（1080p30 单帧解码+转换合计约 `7 ms`，CPU 余量充裕）；后续可进一步引入 D3D11VA 硬件纹理解码与 WinUI `SwapChainPanel` HLSL 着色器直渲，彻底消除桌面端 CPU 内存像素搬运。
5. **面向鸿蒙生态新能力的演进规划**：在保持跨异构纯开放协议栈不变的前提下，后续版本可对接 **HUKS 匿名硬件密钥证明（Key Attestation）** 将 `clientKeyTier` 从“自报标签”升级为服务端可验证的硬件证书链；探索在支持 **星闪（NearLink）** 硬件的设备上提供更低微秒级空口时延的物理承载备选；并在当前已实现的系统实况窗模板（`NOTIFICATION_CONTENT_SYSTEM_LIVE_VIEW` + `downloadTemplate`）基础上，上架申请正式能力后进一步适配自定义样式的 **LiveViewKit 实况窗胶囊**。
6. **开发调试包名说明**：为严格匹配团队本地 HarmonyOS NEXT 实体真机调试 `.p7b` Profile 绑定的固定 `bundleName`（非通配符证书），工程保留 `com.example.hongchuanglink` 包名以保障真机持续编译部署与实验复测；正式上架发行时仅需在 `AppScope/app.json5` 切换为正式域名包名并替换发行证书（`BackgroundTransferService.ets` 已改为运行时动态读取包名；历史过程文档 `docs/benchmarks/p2-e1-e3.md` 中的 `hdc` 示例命令仍保留当时调试包名作归档参考）。

---

## 10. 操作系统教学实验平台价值

围绕本工程的核心系统机制，我们在 [`docs/teaching/`](teaching/README.md) 中配套编写了 **3 份可直接用于高校《操作系统》课程的实验指导书**（依托内置 G7 `.NET` 虚拟手机参考客户端，**全部三门实验的基础必做部分在单台安装 `.NET 10 SDK` 的普通电脑上即可零手机独立完成**）：

1. **[实验一：操作系统页缓存、持久化屏障与断点续传崩溃快照检验](teaching/lab1-durability-and-crash-consistency.md)** —— 区分进程强杀与断电崩溃，动手运行受 ALICE 启发的快照检验器剖析三类文件系统持久化缺陷与检查点吞吐权衡。
2. **[实验二：跨系统信任建立、非对称持有证明与网络栈跨信任域连接复用陷阱](teaching/lab2-trust-and-connection-pool.md)** —— 验证 Commit-Reveal SAS、双向挑战信道绑定及 `http` vs `rcp.Session` 连接池信任隔离。
3. **[实验三：零冗余 I/O 账本、内核缓冲膨胀（Bufferbloat）与接收端确认流控](teaching/lab3-bufferbloat-and-ack-flow-control.md)** —— 定量核验 `1.0× 写 / 0.0× 额外读` 下载账本、无锁 `RandomAccess` 并发伸缩性与 2 Mbps 瓶颈链路下的延迟雪崩抑制曲线。

---

## 11. 典型系统级排错复盘

1. **高并发鉴权与设备撤销的反向锁序死锁根治**：代码审计发现早期 `DeviceSessionAuth.ExchangeSession` 在持有自身 `_gate` 锁期间回调 `DeviceStore.VerifyDeviceSignature`（获取 `DeviceStore._gate`），而 `DeviceStore.Revoke` 撤销设备时在持有 `DeviceStore._gate` 期间调用 `DeviceSessionAuth.RevokeDevice`（获取 `DeviceSessionAuth._gate`），构成经典的 AB-BA 哲学家死锁隐患。重构后将全部密码学重运算与跨模块回调移出 `DeviceSessionAuth._gate` 锁外，并在 `DeviceStore` 侧遵循“锁内移除持久化、锁外触发会话吊销通知”的严格单向锁序，经 6 线程高并发交叉压力测试（`P45ASecurityAndDeadlockTests`）验证零死锁。
2. **TPM 回退跨整秒边界引发的 X.509 证书有效期异常**：在无 TPM 权限环境回退至 DPAPI 生成根证书时，若操作恰好跨越系统时钟整秒边界，新签发根证书的 `NotBefore`（截断至秒级）可能比函数入口提前捕获的时间戳晚 1 秒，导致签发叶证书抛出 `notBefore earlier than issuerCertificate.NotBefore`。通过在回退分支刷新当前时钟并在 `IssueServerCertificate` 中增加 `notBefore < issuerNotBefore` 下界夹取彻底根治。
3. **Windows 11 `Schannel` `lsass.exe` 进程隔离与孤儿 CNG 密钥清扫**：Kestrel 在 Windows 上启用 TLS 1.3 时无法消费 `EphemeralKeySet` 纯内存叶私钥；改用命名 `UserKeySet` + 正常释放显式 `Delete()` + `active-leaf-cng.txt` 启动孤儿清扫账本后，同时兼顾了 TLS 1.3 握手兼容性与崩溃后密钥目录自洁。
4. **手机横屏切换黑边缩框与原生投屏生命周期竞态加固**：早期手机横竖屏切换时固定竖屏画布会产生上下 letterbox 黑边；通过手机侧 `display.on('change')` 同步写入帧头旋转角并请求新 IDR，桌面端 `ScreenShareWindow` 按物理长宽比几何推算边距并抽检 6 个纯黑采样点单帧裁切重建 `WriteableBitmap`，消除黑框缩屏；同时在 C++ NAPI 层引入会话代际 `g_sessionGeneration` 防护分离清理线程竞态、规范调用 `OH_NativeWindow_DestroyNativeWindow` 释放 Surface 句柄，并在 Windows 解码侧改用专用后台 OS 线程保证 Media Foundation COM 套间同线程成对初始化与释放。
5. **跨平台 ECDSA P-256 签名格式与 JSON UTF-8 编码对齐**：对齐鸿蒙 `cryptoFramework` ASN.1 DER 签名与 `.NET` `DSASignatureFormat.Rfc3279DerSequence`；修正 `MessageStore` 使用 `JavaScriptEncoder.UnsafeRelaxedJsonEscaping` 原生 UTF-8 落盘，消除中文文本转义 `\uXXXX` 造成的 6 倍磁盘与分页体积膨胀。

---

## 12. 开发流程、基础版本与本赛事增量贡献

- **参照基础版本**：本项目代码演进自队长前期个人原型 `File-Transfer`（旧包名 `com.example.HWtransfer`，仅含基础 ArkTS 文件传输入口与早期 Go 接收端，本仓不含任何 Go 代码）及前序开发仓库 `InkyBrella/hongchuang-link`（迁移基线提交 `da4a7b8`，含基础双端骨架），迁入 `HongChuang_CSCC` 后剥离旧过程文档并针对原有配对、上传、下载模块实施深度重写。
- **分阶段研发与验证流程**：项目按“契约先行 → 隔离实现 → 真机与自动化验证 → 审计加固”推进，依次完成 **P0**（命名清理与合规基线）→ **P1**（真机 TLS/录屏/保活预研与 E9 发现）→ **P2**（硬件信任根、会话池与持久化屏障崩溃快照检验）→ **P3**（生命周期控制通道、事件纪元分页与无权限双向消息）→ **P4/P4.5**（原生无声投屏 TSVC/ACK 流控、跨平面令牌桶与锁序/红队加固）→ **P5**（E1–E11 5 轮自动化基准与 3 门 OS 教学实验）→ **V0.2.0**（双端版本正式收口至 `0.2.0`：内联电量同步、单向安全遥控、多对象无压缩 ZIP 打包、第 7 工程 `HongChuangLink.ShellExt` 及旧版清理文件锁探测 / 托盘 / 开机自启、窄窗 DPI 最小尺寸 `720×540` 与去默认星号、多文件分别发送队列序号与自动连收、可选 `multiDeviceConnection` 后台待命与顶部横幅通知、HarmonyOS API 26 光感玻璃 / 多文件分享 / 拍照直传 / 4 枚同款快捷图标 / 2×2 四态卡片与线性马达触感独立开关）。
- **核心增量模块汇总**：涵盖持久硬件信任根、免扫码单窗硬上限与全路径熔断、双向非对称挑战、信任域隔离会话池、锁外流式上传与持久化屏障崩溃快照检验器（`CrashStateEnumerator`）、原生无声投屏与 ACK 流控、单向安全遥控与电量同步、多对象无压缩 ZIP 打包与 Windows 右键/托盘系统集成、HarmonyOS API 26 生态能力、`.NET` 虚拟手机参考客户端、102 项 `xUnit` 自动化测试套件（原 29 项 + 电量同步 4 项 + 遥控协议校验/限流 60 项 + 无压缩打包分享 9 项）及 3 门 OS 教学实验，逐项明细见独立披露文档 **[`docs/base-version.md`](base-version.md)**。

---

## 13. 第三方组件与开源许可证

- **源代码许可证**：本项目全部原创双端源代码采用 **[Apache License 2.0](../LICENSE)** 开源授权。
- **文档与教学实验许可证**：`docs/`、`protocol/`、`THIRD-PARTY-NOTICES.md` 及各级 `README.md` 采用 **[CC BY-SA 4.0](../LICENSE-docs)** 授权。
- **第三方依赖与测试资源来源**：直接与传递 NuGet 组件（`QRCoder`、`Vortice.MediaFoundation`、`xUnit` 等）、鸿蒙系统 SDK Kit 及合成 H.264 测试样本的许可证与用途逐项登记于根目录 **[`THIRD-PARTY-NOTICES.md`](../THIRD-PARTY-NOTICES.md)** 与 **[`NOTICE`](../NOTICE)**。

---

## 14. AI 辅助工具使用声明

团队成员模块负责人分工、人工代码审查与自动化测试门禁、AI 辅助工具清单与使用边界，以及代表性人机交互与审查修正记录详见独立披露文档 **[`docs/ai-usage.md`](ai-usage.md)**。所有实验与基准指标 100% 采自真实硬件运行输出，无任何 AI 生成或估算数据。

---

本文档采用 [CC BY-SA 4.0](../LICENSE-docs) 许可协议授权。
