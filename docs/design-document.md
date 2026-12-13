# 《鸿窗互联》（HongChuang-Link）系统架构与详细设计文档

> **赛事**：2026 全国大学生计算机系统能力大赛操作系统设计赛（华东区域赛）
> **赛道**：鸿蒙操作系统专项赛 · 方向（2）基于鸿蒙操作系统开发用户级应用程序
> **赛题**：【待填：官网确认赛题名称】
> **团队**：【待填：高校名称 · 队伍名（队伍 ID）】
> **文档状态**：随阶段 P0–P5 同步演进版（第 1–5 章及第 6 章已落地机制已对齐当前代码基线；阶段 P1–P5 实验测量与新增模块随开发完结当天填入，所有性能指标严格以真机与物理主机实测为准）。

---

## 1. 背景、问题与同类方案定性对比

### 1.1 异构操作系统互联的真实痛点
在日常科研、办公与移动协同场景中，“**HarmonyOS NEXT 手机 ↔ 非同品牌 Windows 11 电脑**”之间的高频数据流转（大文件双向传输、剪贴板/链接跨端投递、手机屏幕实时演示）面临明显的生态断层：
- 同源分布式方案（如华为多屏协同）依托底层分布式软总线，但受限于同品牌 PC 硬件与统一云账号；
- 第三方远程协作软件依赖账号登录与公网中转服务器，在校园网、实验室隔离内网或隐私敏感场景下不适用；
- 基于调试桥（`hdc`）的投屏工具要求用户开启开发者模式与 USB/无线调试权限，既降低普通用户可用性，也扩大了系统攻击面。

### 1.2 同类方案定性对比（检索核实日期：2026-12-09）

由于主流开源局域网工具尚未发布 HarmonyOS NEXT 原生客户端，无法在同一台 HarmonyOS NEXT 终端上构造同变量性能对比，本文采用安全与系统能力维度的定性对比：

| 方案 | HarmonyOS NEXT ↔ 任意 Windows 11 | 双向大文件断点续传 | 屏幕投射 | 纯局域网免账号 | 免开发者调试模式 | 开源与可审计安全模型 |
| --- | --- | --- | --- | --- | --- | --- |
| 华为多屏协同 / 电脑管家 | 不支持非华为电脑 | 支持 | 支持 | 需同一华为账号 | 是 | 闭源商业软件 |
| LocalSend | 未检索到 HarmonyOS NEXT 原生端 | 支持（其他平台） | 不支持 | 是 | 是 | 开源（MIT，单向自签 TLS） |
| KDE Connect / 微软手机连接 | 不支持 HarmonyOS NEXT | 支持 | 部分 | 视方案而定 | 是 | KDE 开源 / 微软闭源 |
| ToDesk（鸿蒙版） | 支持 | 支持 | 远程控制 | 否（需账号与云端信令/中转） | 是 | 闭源商业软件 |
| 基于 `hdc` 的开源投屏工具 | 仅面向早期 OpenHarmony 或调试态 | 不支持 | 支持 | 是 | **否（强依赖开发者调试）** | 开源，无应用层配对鉴权 |
| **鸿窗互联（本项目）** | **原生支持** | **支持（含掉电恢复与逐块校验）** | **支持（阶段 P4 无声投屏）** | **是** | **是** | **Apache-2.0 开源 + 带外配对与非对称持有证明** |

### 1.3 与鸿蒙分布式理念的定位关系
鸿蒙分布式软总线解决了**同源操作系统设备**之间的自动发现、可信认证组网与分业务流传输。本项目**并非系统级软总线服务**，而是在**非同源异构操作系统（HarmonyOS NEXT 与 Windows 11）的应用层边界**上，使用标准开放协议（UDP 子网信标、TLS 1.3、HTTPS 分块流、WSS 控制与媒体流）结合双端原生安全与存储原语，实现“发现 → 带外认证 → 三平面分流传输”的同构工程闭环。

---

## 2. 需求定义与非目标边界

### 2.1 核心目标
1. **信任可验证**：无公网 CA 条件下建立防局域网中间人（MITM）的设备级双向信任，网络全程不传输任何长期可重放明文密钥，支持跨宿主重启与 IP 变更免重扫恢复，以及任一端即时撤销。
2. **可靠可验证**：最大 8 GiB 大文件双向分块断点续传，严格保证“先刷数据盘、后提交元数据”的崩溃一致性不变式，消除鸿蒙客户端沙箱双写与校验多遍重读。
3. **实时可度量**：在用户显式系统授权下实现低延迟无声屏幕投射（阶段 P4），构建接收端确认驱动的在途帧拥塞反馈回路，并以跨设备时钟同步加 240fps 慢动作实拍交叉标定各跳延迟。

### 2.2 明确排除的非目标（Non-Goals）
- **不做电脑反向控制手机**：HarmonyOS NEXT 对第三方应用向其他应用注入全局触摸/键盘事件实施严格沙箱隔离，强行依赖 `hdc` 注入违背免开发者模式原则。
- **不传输投屏音频**：聚焦演示与文档审阅场景；按 `AVScreenCapture` 接口约束配置内录参数后，音频缓冲在原生回调内直接释放，绝不编码或发往网络。
- **不做无长时任务支撑的后台常驻推送唤醒**：顺应 HarmonyOS NEXT 后台冻结策略，无活跃传输或投屏退入后台时主动挂起控制连接，回前台后拉取同步，不引入公网 Push 云服务。

---

## 3. 总体架构、线程模型与状态机

### 3.1 对等三平面协议栈
系统按延迟敏感度与带宽占用特征拆分为**控制平面**（`WSS /v1/control`）、**数据平面**（`HTTPS /v1/uploads`、`/v1/offers`、`/v1/messages`）和**媒体平面**（`WSS /v1/media/screen`），物理连接相互独立，防止大文件分块塞满内核 TCP 发送缓冲区拖慢控制信令与实时视频帧。

### 3.2 双端线程与并发模型

| 端侧 | 执行上下文 / 线程 | 核心职责与并发约束 |
| --- | --- | --- |
| **HarmonyOS** | ArkUI 主线程 | 页面导航、控制通道状态机、轻量元数据串行队列（`DeviceSettingsStore.runExclusive`）；禁止同步阻塞整文件读写 |
| **HarmonyOS** | 异步文件与网络 I/O（按需 `taskpool`） | `fileIo` 分块异步读写、`cryptoFramework` 流式增量哈希、`rcp.Session` 池化分块传输 |
| **HarmonyOS** | 原生编码回调线程（阶段 P4） | 从 `AVCodec` 取出压缩码流封装 32 字节帧头入队；严禁在回调线程内阻塞或调用 `Flush/Stop/Destroy` |
| **Windows** | Kestrel I/O 线程池 | 处理三个平面的 TLS 1.3 网络收发；`UploadStore` 在互斥锁外接收网络分块，`ShareStore` 通过引用计数租约无锁并发 `RandomAccess.ReadAsync` |
| **Windows** | 专用媒体解码线程（阶段 P4） | 从有界通道消费 H.264 帧执行低延迟流式解码与 SIMD NV12→BGRA 转换（解码不可跳、呈现可跳） |
| **Windows** | WinUI 3 UI 调度线程 | 设备审批弹窗、状态横幅节流刷新（500ms）、将最新解码帧提交至界面位图 |

### 3.3 核心生命周期状态机

```mermaid
stateDiagram-v2
    [*] --> 未配对
    未配对 --> 待双端确认: 扫码(202 Pending) / 免扫码(SAS Commit-Reveal)
    待双端确认 --> 已配对离线: 操作员允许 + 手机核对确认并落盘信任锚
    待双端确认 --> 未配对: 拒绝 / 60-120s 超时
    已配对离线 --> 连接中: 自动连接策略触发 / 手动连接 / 信标唤醒
    连接中 --> 前台在线: 单次 wsTicket 升级 + hello.serverProof 钉扎验签通过
    连接中 --> 需重新配对: HTTP 401(保留记录置 needsRepairing)
    前台在线 --> 后台挂起: 退至后台且无活跃文件传输/投屏(主动断连)
    后台挂起 --> 连接中: 回到前台自动恢复
    前台在线 --> 手动已断开: 用户点击断开(抑制自动重连与唤醒)
    手动已断开 --> 连接中: 用户点击手动连接
    前台在线 --> 需重新配对: 收到服务端 revoked 帧
    需重新配对 --> 未配对: 用户确认移除记录或重新配对覆盖
```

---

## 4. 信任模型与 STRIDE 威胁分析

本文将安全模型严格界定为**“带外认证的设备级双向信任与非对称持有证明”**（不使用不符合 NIST SP 800-207 定义的“零信任”或弱于带外核验的“TOFU”表述）。

| STRIDE 威胁类别 | 局域网攻击者能力假设 | 本系统防护机制 |
| --- | --- | --- |
| **S（身份伪造）** | 同一 Wi-Fi 下伪造电脑信标或冒充已配对手机 | TLS 1.3 专属根 CA + 叶公钥 `spkiSha256` 钉扎；免扫码配对经 Commit-Reveal 6 位 SAS 绑定双方公钥；手机每次会话以 ECDSA P-256 私钥签名双向随机数挑战 |
| **T（数据篡改）** | 篡改传输中的分块或伪造分享文件 | 全平面 TLS 1.3 加密认证；应用层分块 `chunkSha256` 逐块校验 + 整文件流式 SHA-256 端到端校验；源文件本地被改即时触发 `410 offer_gone` |
| **R（抵赖与抢配）** | 旁人偷拍电脑屏幕二维码在 2 分钟内抢先兑付 | 二维码邀请单次消费且默认进入 `202 Accepted` 待审批队列，WinUI 展示请求手机名称与 IP，须本机操作员点击允许后才写入信任表 |
| **I（信息泄露）** | 嗅探网络报文、扫描手机长期标识或窃取应用沙箱普通文件 | 网络零长期明文凭据；手机停止周期广播且仅用临时随机发现 ID；私钥与机密材料隔离存放于 HarmonyOS `AssetStoreKit`（阶段 P2 升级至 HUKS 硬件不可导出） |
| **D（拒绝服务）** | 伪造 `hcl_bye` 秒删设备、高频信标撑爆内存、慢速上传卡死服务 | 移除未认证 `hcl_bye`；发现表硬限 32 条与单 IP 配额；挑战与配对接口按 IP 限流；`UploadStore` 锁外读取网络流，控制广播设 3 秒单连接超时 |
| **E（权限提升与落盘执行）** | 投递含路径穿越的文件名或诱使 Windows 直接静默执行外来程序 | 严格过滤路径分隔符、控制字符与 `CON/AUX` 等保留设备名；落盘 `inbox/` 自动写入 `:Zone.Identifier`（`ZoneId=3`）激活 SmartScreen |

> **明确声明的信任边界外风险**：Windows 同一登录用户会话内已获得同等权限的本地恶意进程（可调用当前用户 DPAPI / 内存读取）不在应用层软件防护范围内。

---

## 5. 协议规范总览

完整线级报文格式、状态码与错误处理契约由 `protocol/` 目录下的自足分册定义：
- [protocol/README.md](../protocol/README.md)：三平面划分与 M0 诊断探针
- [protocol/pairing-and-auth.md](../protocol/pairing-and-auth.md)：二维码二次审批、Commit-Reveal SAS 与 ECDSA P-256 挑战认证
- [protocol/discovery-and-control.md](../protocol/discovery-and-control.md)：单子网发现、换地址自愈与生命周期控制通道
- [protocol/resumable-upload.md](../protocol/resumable-upload.md)：锁外流式可恢复上传与掉电恢复
- [protocol/reverse-transfer.md](../protocol/reverse-transfer.md)：无锁并发反向分享与鸿蒙 `DOWNLOAD` 模式直写原子保存
- [protocol/messages.md](../protocol/messages.md)：双向幂等文本/链接直传、有界离线待发队列与电脑→手机离线补拉

---

## 6. 关键系统设计与鸿蒙特性优化

### 6.1 信任域隔离会话池（G1）
- **问题背景**：前期联调记录表明，进程级共享连接池在动态切换自定义 `caData` 时存在跨信任配置复用风险（详见阶段 P1 专项复现报告 `docs/findings/trust-context-reuse.md`）；而早期“每分块新建并销毁 `rcp.Session`”的方式在 1 GiB 传输中引入 512–1024 次重复 TCP + TLS 1.3 握手。
- **实现机制**：`PairingConnection.ets` 以完整信任域 `address:port|pin|caDer` 为键构建容量上限为 4 的 LRU `rcp.Session` 连接池；由于 HarmonyOS `rcp.Request.configuration` 采用整块替换语义，每次请求在复用底层 TLS 1.3 连接的同时显式携带该信任域专属的 `remoteValidation` 与 `certificatePinning` 配置，发生任何传输/TLS 异常或切换配对时立即驱逐关闭对应会话。

### 6.2 双端硬件信任根与非对称持有证明（G2）
- **手机侧 HUKS 硬件不可导出密钥**：`DeviceKeyAuth.ets` 优先调用 `@kit.UniversalKeystoreKit`（HUKS）在 TEE 安全环境内生成不可导出的 ECDSA P-256 密钥对（`HUKS_STORAGE_ONLY_USED_IN_HUKS`），配对时提交 X.509 SPKI DER（91 字节）并纳入 SAS 摘要，每次会话在硬件安全环境内对双向随机数挑战执行 ASN.1 DER 签名换取 30 分钟内存令牌与 30 秒单次即焚 `wsTicket`（不支持 HUKS 的环境平滑降级至 `AssetStoreKit` 软件密钥，双端登记并展示 `clientKeyTier`）。
- **电脑侧 TPM 2.0 / DPAPI 根密钥分层**：`ProbeIdentity.cs` 在全新安装时优先通过 `Microsoft Platform Crypto Provider` 在 TPM 2.0 芯片内生成不可导出的 ECDSA P-256 根 CA 私钥（`serverKeyTier = tpm2`），不可用时自动回退至 DPAPI 加密持久化的用户密钥库（`dpapi`）；叶证书轮换与释放时显式清理 CNG 容器，实测 `%APPDATA%\Microsoft\Crypto\Keys` 零孤儿文件泄漏。

### 6.3 存储崩溃一致性与枚举验证（G3）
- **写透预写序列**：`UploadStore.cs` 实现“预分配 `PreallocationSize` → 锁外缓冲网络块与单遍 `X-Chunk-Sha256` 校验 → 写长句柄 `ActiveStream` → `Flush(true)` 刷数据盘 → `WriteThrough` 写 `meta.json.tmp` 并 `Flush(true)` → `MoveFileExW(MOVEFILE_WRITE_THROUGH)` 原子替换 `meta.json`”，支持可调检查点间隔 `commitIntervalChunks`、按 `deviceId` 隔离续传、7 天过期清理及 `inbox/` SHA-256 复核。
- **ALICE 风格崩溃状态枚举验证**：抽象 `IStorageFileSystem` 记录磁盘操作轨迹，`CrashStateEnumerator` 穷举掉电瞬间未落盘操作的全部合法重排子集；实测正常实现在 35/29 个崩溃状态下 **0 违例**，而“省去数据 `fsync`”“省去元数据 `fsync`”“非原子直接覆写元数据”三种错误变异均被 100% 检出违例反例（详见 [docs/benchmarks/p2-e1-e3.md](benchmarks/p2-e1-e3.md)）。

### 6.4 面向鸿蒙存储栈的零冗余下载与采样续传（G5）
- **实现机制**：`DownloadTask.ets` 利用 HarmonyOS `DocumentPickerMode.DOWNLOAD` 获取公共下载目录下的应用专属持久化目录，分块直写同目录隐藏 `.part` 文件，在内存中同步完成逐块 `chunkSha256` 校验与整文件流式 `SHA-256` 累加，`fsync` 后直接执行同文件系统原子 `fileIo.rename`。正常路径下将 1 GiB 下载的磁盘 I/O 从“2 GiB 写 + 3 GiB 读”降至“1 GiB 写 + 0 额外读”。

### 6.5 顺应鸿蒙后台管控的生命周期与双向幂等文本/系统分享（G6 & M2）
- **前后台连接管控与传输长时任务**：无活跃任务退至后台（`onBackground` / `onPageHide`）时主动挂起控制通道避免无效保活耗电；当存在活跃上传或下载时，`BackgroundTransferService.ets` 以引用计数持有 `BackgroundMode.DATA_TRANSFER` 长时任务并以 800ms 节流刷新系统进度通知，防止 2 秒后台冻结中断传输，任务归零若仍在后台则自动补执行挂起。
- **每设备事件队列补拉与微秒级时钟同步**：服务端 `EventLogStore` 为每台已配对设备维护独立单调递增 `seq` 的有界事件队列（256 条/设备），支持 `GET /v1/events?after=<seq>` 补拉后台挂起期间错过的 `offer_changed` 与 `message.new` 事件，配合双层 `eventId` 去重与服务端重启游标自愈；控制通道每 5s 执行微秒级四时间戳 `clock.sync` 交换，维护最近 8 个样本的最小 RTT 时钟偏移快照。
- **零剪贴板权限的双向幂等消息与系统分享**：保持 `module.json5` 零 `READ_PASTEBOARD` 权限声明，通过 `PasteButton` 安全控件与 `ohos.want.action.sendData` 系统分享 `skills`（同时覆盖冷启动 `onCreate` 与热启动 `onNewWant`）接收最大 64 KiB 的文本/链接或单文件；`POST /v1/messages` 按 `(deviceId, requestId)` 幂等落盘并弹出桌面与系统 Toast 通知，断网时自动转入首选项有界待发队列并在重连后自动幂等冲刷，电脑→手机发送亦支持实时横幅、离线补拉与 `message.ack` 送达回执。

### 6.6 低延迟无声投屏与接收端 ACK 驱动在途帧控制（G4，阶段 P1 预研 / P4 落地）
- 阶段 P1 完成真机 `AVScreenCapture` + `AVCodec` H.264 硬编与后台保活实测后，阶段 P4 落地 32 字节大端媒体帧头、接收端解码确认驱动的在途帧窗口（0–3 级降级）、跨平面令牌桶限速、Windows 流式解码渲染与实时指标 HUD。

---

## 7. 测量方法学与实验结果（随阶段 P1–P5 实测填入）

测量铁律：所有指标均在真实硬件上至少重复 5 次（报告均值与标准差；延迟报告 P50/P95/P99 及 240fps 慢动作“玻璃到玻璃”中位数与范围），原始数据与复现脚本归档于 `docs/benchmarks/`。

- **E1–E11 实验结果占位**：【待阶段 P1–P5 实测完成后按真实数据填入】

---

## 8. 关键设计取舍论证

1. **为何三个平面分离连接**：控制信令要求毫秒级响应，大文件传输会填满单条 TCP 发送缓冲造成数百毫秒队头阻塞，必须物理分流。
2. **为何媒体与传输承载于 TLS 1.3 over TCP 而非自定义 UDP**：局域网内制约实时投屏延迟的主因是套接字缓冲区积压（Bufferbloat）而非无线丢包；通过在应用层引入接收端 ACK 在途帧窗口将积压截留在应用待发队列主动丢帧，可在复用成熟 TLS 1.3 安全通道的同时消除缓冲膨胀。
3. **为何视频编码选用 H.264（VBR）而非 HEVC**：Windows 11 默认安装环境不保证预装 HEVC 视频扩展，选用 H.264 可确保任意目标电脑开箱即用 Media Foundation 解码；同时 HarmonyOS `AVCodec` 的 SQR 码控仅限 H.265，故 H.264 匹配 VBR 结合运行期动态量化参数（QP）/帧率调节。
4. **为何不使用系统托管 `request.agent` 上传下载**：本项目需强绑定专属自签根 CA、叶公钥 SPKI 钉扎、动态分块偏移对账及实时逐块哈希校验，自定义 `rcp.Session` 信任域连接池具备完整可观测与安全控制力。

---

## 9. 系统局限与未来工作

1. 不支持电脑端反向键鼠控制手机（受限于 HarmonyOS NEXT 三方应用输入注入安全边界）。
2. 无活跃长时任务退入后台时不维持局域网常驻连接唤醒，消息与分享变更在回到前台时同步补齐。
3. Windows 端当前采用 Media Foundation 低延迟软件解码与 SIMD 像素转换（720p30 CPU 开销可控），未来可扩展 D3D11 硬件纹理解码与 `SwapChainPanel` 着色器直渲以进一步削减桌面端像素域拷贝。

---

## 10. 操作系统教学价值（阶段 P5 定稿 `docs/teaching/`）

围绕本工程提炼三组可独立复现的操作系统实验（其中实验一、三仅需单台安装 `.NET 10 SDK` 的电脑即可完成）：
1. **实验一（文件系统持久性与崩溃一致性）**：对比内核页缓存（杀进程不丢数据）与掉电持久性（`Flush(true)` + 原子重命名），运行崩溃状态枚举器观察违例反例。
2. **实验二（跨系统信任建立与硬件密钥隔离）**：复现错误 IP SAN / 错误 CA 拒绝、挑战签名防重放及应用安全控件最小权限模型。
3. **实验三（I/O 拷贝账本与反馈拥塞控制）**：量化会话复用与直写原子保存的 I/O 收益，使用参考客户端限速回放观察在途帧窗口对延迟雪崩的抑制。

---

## 11. 开发过程与排错复盘

1. **Windows 11 Schannel TLS 1.3 与临时密钥容器泄漏治理**：Kestrel 叶证书直接使用 `EphemeralKeySet` 会因 Schannel 运行于 `lsass.exe` 进程隔离导致 TLS 1.3 握手 `EOF` 失败；改为根 CA 用 `EphemeralKeySet`、叶证书用 `UserKeySet` 并在轮换与 `Dispose()` 时显式调用 `ECDsaCng.Key.Delete()`，实测同时达成 TLS 1.3 稳定握手与 `Crypto\Keys` 零容器文件残留。
2. **跨平台 ECDSA P-256 签名编码互通**：HarmonyOS `cryptoFramework` `ECC256|SHA256` 默认输出 ASN.1 DER 序列，而 `.NET` `ECDsa` 默认按 IEEE P1363 定长拼接格式解析；服务端显式指定 `DSASignatureFormat.Rfc3279DerSequence` 与 `ImportSubjectPublicKeyInfo` 实现字节级互通。
3. **HarmonyOS `rcp.Request.configuration` 整块覆盖陷阱**：复用池化 `rcp.Session` 时，若单次请求为挂载 `tracing` 流式接收回调而设置了 `request.configuration`，会整体覆盖会话级 `security` 配置；必须在每次请求配置中显式重申 `caPem`、`certificatePinning` 与 `no-proxy`。
4. **Windows 同卷覆盖重命名的锁异常差异**：目标 `meta.json` 被并发句柄锁定时，Windows `File.Move(..., overwrite: true)` 可能抛出 `UnauthorizedAccessException` 而非 `IOException`；持久化异常捕获必须同时覆盖两类异常以回滚内存 `CommittedOffset`。

---

## 12. 基础版本与增量贡献

详见独立披露文档 [docs/base-version.md](base-version.md)。

## 13. 第三方组件与开源许可证

详见根目录 [THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md)、[LICENSE](../LICENSE)（Apache-2.0）与 [LICENSE-docs](../LICENSE-docs)（CC BY-SA 4.0）。

## 14. AI 辅助工具使用声明

详见独立披露文档 [docs/ai-usage.md](ai-usage.md)。

---

本文档采用 [CC BY-SA 4.0](../LICENSE-docs) 许可协议授权。
