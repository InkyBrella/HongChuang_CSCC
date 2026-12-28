# 基础版本与增量贡献说明

赛事技术方案要求：作品基于已有作品开发或重构演进时，须在仓库中明确标明基础版本，并在设计文档和答辩 PPT 中设独立章节说明本作品在其之上的增量贡献。本文件如实记录鸿窗互联（`HongChuang_CSCC`）的代码演进脉络与全新增量。

以下基础版本与演进信息依据前序仓库公开记录及参赛队成员确认信息如实填写。

## 1. 演进渊源与基础版本信息

本参赛仓库（`HongChuang_CSCC`）面向 2026 全国大学生计算机系统能力大赛操作系统设计赛（华东区域赛·鸿蒙操作系统专项赛）建立，其代码演进经历两个前置阶段：

1. **早期原型 `File-Transfer`**（基础起点）：提供最初的 HarmonyOS 单设备局域网文件上传/下载 ArkTS 业务雏形与旧版 Go 语言接收端原型（本仓库不含任何 Go 代码）。
2. **前序工程 `HongChuang_Link`**（前期迭代工作区）：构建了初始 Windows `.NET 10` + WinUI 3 双端骨架、基础局域网发现与配对传输流程。进入比赛化重构阶段后，团队将纯净代码剥离旧过程文档迁入 `HongChuang_CSCC`，围绕操作系统大赛技术要求完成了硬件信任根、安全审计整改、崩溃一致性枚举、原生无声投屏流控、第二独立参考客户端、实测基准与 OS 教学实验体系的系统级构建。

| 项目信息 | 基础版本（`File-Transfer`）信息 | 前序开发仓库（`HongChuang_Link`）信息 |
| --- | --- | --- |
| 标识 / 包名 | 旧包名 `com.example.HWtransfer` | 仓库 `InkyBrella/hongchuang-link`（迁移基线提交 `da4a7b8`） |
| 组成 | HarmonyOS ArkTS 文件传输客户端雏形 + Go 文件接收端 | HarmonyOS ArkTS 客户端 + Windows `.NET 10`（Kestrel 宿主 / WinUI 3 桌面端 / 初始测试套件） |
| 作者归属 | 本参赛队队长李春雨前期个人作品原项目 | 本参赛队成员（队长李春雨，队员罗钟杰、葛安邦；GitHub 主提交者 `InkyBrella` / Li ChunYu，另有 7 笔 AI 辅助共同署名提交见 [ai-usage.md](ai-usage.md)） |
| 开发情况 | 早于前序仓库 `InkyBrella/hongchuang-link` 建仓（该仓库建于 `2026-12-04`） | `2026-12-04`（GitHub 建仓与首笔提交）至 `2026-12-09 UTC` / `12-10 +08:00`（迁入基线 `da4a7b8`，共 88 笔提交），`2026-12-07`前由参赛队队长李春雨独立开发，`2026-12-08` 后由参赛队成员共同开发；进入比赛阶段后，原公开仓库 `InkyBrella/hongchuang-link` 亦同步合入了 `v0.2.0` 正式收口演进提交至 `7c681d1`（累计 `189` 笔），两仓代码同源互通，本参赛仓以干净线性提交与赛事文档/基准归档对齐 |
| 用途与参赛史 | 个人项目初始设想，前期开发过程中逐渐产生多功能性互联的目标，后重构为 `HongChuang_Link` ，未参加其他赛事 | 本项目比赛化重构前的个人开发仓库，剥离旧过程文档迁入 `HongChuang_CSCC` 进行比赛二次开发，未参加其他赛事 |
| 开源许可证 | 未公开发布，未附带独立开源许可证 | 原仓库无独立 `LICENSE` 文件（GitHub API 显示未指定许可证）；迁入 `HongChuang_CSCC` 后统一采用 Apache-2.0（源代码）/ CC BY-SA 4.0（文档）开源 |

## 2. 源自早期 `File-Transfer` 原型的代码范围及深度重写

以下模块最初源自早期 `File-Transfer` 的 ArkTS 传输雏形，并在后续迭代与 `HongChuang_CSCC` 阶段 P1–P5 中完成了深度架构重写：

| 目录 | 文件 | 初始迁入功能 | 本赛事重构后已完成的系统级升级 |
| --- | --- | --- | --- |
| `harmonyos/entry/src/main/ets/pairing/` | `PairingCode.ets`、`PairingAsset.ets`、`PairingConnection.ets` | 二维码解析、基础凭据存取、HTTPS 封装 | 升级为 `AssetStoreKit` `DEVICE_FIRST_UNLOCKED`（支持首次解锁后锁屏续传）与沙箱元数据分离；基于实验 E9 真机发现构建 `TrustedDeviceSession` 按 `address:port\|pin\|caDer` 四元组隔离的 LRU `rcp.Session` 池；支持 `401` 刷新与 `409 challenge_expired` 解耦 |
| `harmonyos/entry/src/main/ets/upload/` | `UploadFile.ets`、`UploadClient.ets`、`UploadDraftStore.ets`、`UploadPanel.ets` | 分块读取上传与单槽草稿 | 尽力尝试 `fileShare.persistPermission` 并平滑回退至首尾各 64 KiB 边缘采样快速续传、按 `deviceId` 分槽隔离草稿、单块 `X-Chunk-Sha256`、`409 activeUploadId` 孤儿冲突自动清理重试、支持上传中随时取消与页面重挂接及统一长时任务联动 |
| `harmonyos/entry/src/main/ets/download/` | `DownloadConnection.ets`、`DownloadTask.ets`、`DownloadPanel.ets` | 单文件分块下载与沙箱暂存 | 重构为 `DocumentPickerMode.DOWNLOAD` 直写公共下载目录同目录隐藏 `.part`、按设备分槽草稿与全局单写者防并发截断、内存单遍逐块加整文件双层 SHA-256 校验与同目录原子 `fileIo.rename`（实测达成 `1.0× 写 + 0.0× 额外读`） |

## 3. 本项目相对早期原型的全新构建与赛事增量贡献（阶段 P0–P5 全部落地）

以下模块均在早期 `File-Transfer` 原型中不存在，代表本团队在跨系统架构、系统安全、存储崩溃一致性、原生多媒体流控与教学实验化方面的核心增量贡献：

| 类别 | 模块与核心机制 | 代码位置 | 完成状态 |
| --- | --- | --- | --- |
| **双端硬件信任根与密钥自洁** | Windows TPM 2.0 PCP / DPAPI 持久根 CA、固定叶私钥 12h 热续期、`active-leaf-cng.txt` 崩溃孤儿 CNG 容器启动清扫、物理局域网网卡优先分类与公用网络风险检测；HarmonyOS HUKS TEE 硬件不可导出 ECDSA P-256 密钥对 | `windows/HongChuangLink.Core/ProbeIdentity.cs`、`windows/HongChuangLink.App/Services/`；`harmonyos/.../pairing/DeviceKeyAuth.ets` | **✅ 已完成** |
| **带外配对安全窗口与双向挑战认证** | 二维码操作员二次确认（批准自动关窗）、免扫码默认关闭 + 2 分钟人工安全窗口 + 单窗最多 3 次 `Ns` 硬上限与全路径 3 次异常自动熔断、Commit-Reveal 6 位 SAS、双向 P-256 挑战换取内存令牌与 30s 单次即焚 `wsTicket`、严格单向锁序防死锁 | `windows/HongChuangLink.Host/DeviceSessionAuth.cs`、`PairRequestStore.cs`、`PairingSession.cs`；`harmonyos/.../discovery/PairRequestClient.ets` | **✅ 已完成** |
| **生命周期控制平面与事件纪元分页** | 单子网 UDP 发现（手机会话随机 ID 零周期广播）、同 CA+PIN 换 IP 自愈、单调时钟 RTT 收敛降频、服务端 `serverEpoch` 纪元轮换 + 未送达消息启动重挂 + `128 KiB` UTF-8 字节预算分页与缺口锁定、统一多模式长时任务（`dataTransfer` 系统实况窗 + `audioRecording`） | `windows/HongChuangLink.Host/EventLogStore.cs`、`MessageStore.cs`、`ControlChannelHub.cs`；`harmonyos/.../discovery/ControlChannelManager.ets`、`services/BackgroundTransferService.ets` | **✅ 已完成** |
| **零权限双向幂等消息与系统分享** | 零 `READ_PASTEBOARD` 权限下 `PasteButton` 安全控件 + `ohos.want.action.sendData` 冷热启动桥接、64 KiB 幂等消息存储、模块级异步互斥待发队列（永不因 401 误删用户待发数据） | `windows/HongChuangLink.App/MainWindow.Messages.cs`；`harmonyos/.../messages/MessageClient.ets`、`services/SystemShareBridge.ets` | **✅ 已完成** |
| **写透屏障上传存储与崩溃快照检验** | 锁外网络流读取与锁外流式哈希（`IsBusy` 细粒度互斥）、8 MiB 检查点写透屏障、完成记录 `O(1)` 恢复、30 分钟孤儿接管与 7 天保留清理、外部装饰器注入的受 ALICE 启发持久化屏障崩溃快照检验器（`CrashStateEnumerator`，106 份快照 0 违例） | `windows/HongChuangLink.Host/UploadStore.cs`、`StorageFileSystem.cs`、`CrashStateEnumerator.cs`、`ShareStore.cs` | **✅ 已完成** |
| **原生无声投屏、流控与跨平面调度** | C++17 NAPI `AVScreenCapture → Surface → AVCodec` 硬件 TSVC H.264 编码、横竖屏自适应与居中黑边剥离、32 字节大端媒体帧头、接收端 `screen.ack` 0–3 级拥塞流控、隐私窗口毛玻璃遮罩、Windows 流式 Media Foundation 解码 + SSE2 SIMD `NV12→BGRA` 呈现、跨平面令牌桶 `TransferTrafficLimiter` | `harmonyos/entry/src/main/cpp/screen_stream_napi.cpp`、`ets/media/`；`windows/HongChuangLink.Media/`、`Host/ScreenMediaHub.cs`、`TransferTrafficLimiter.cs`、`App/ScreenShareWindow.xaml.cs` | **✅ 已完成** |
| **跨端测试向量、参考客户端、E1–E11 基准与 OS 教学包** | 跨端共享测试向量 `auth-and-sas-v1.json` 及双端自检、102 项标准 `xUnit` 测试套件（原 29 项 + V0.2.0 新增 73 项）、Linux + Windows 全解决方案双 CI 流水线（含超时保护）、G7 `.NET` 虚拟手机第二独立参考客户端、`--run-benchmarks` 5 轮实测引擎（含独立 TCP 瓶颈代理与 OS 子进程强杀）及 3 份可单机复现的 OS 教学实验指导书 | `protocol/test-vectors/`、`windows/HongChuangLink.Tests/`、`HongChuangLink.Probe/`、`harmonyos/.../ProtocolVectorSelfTest.ets`、`docs/benchmarks/`、`docs/teaching/` | **✅ 已完成** |
| **V0.2.0 电量同步、单向安全遥控与跨端生态集成** | 控制通道内联电量同步（`batteryInfo` / 纯内存快照）、默认关闭的单向无线触控板与 PPT/媒体遥控（严格白名单、限流、`left_up` 豁免、UIPI 拦截与 `pendingFramesBeforeAuth` 回放）、`SharePackageBuilder` 无压缩 ZIP 打包与 24h 孤儿包清理、Windows 第 7 工程 `HongChuangLink.ShellExt`（`HKCU` 右键扩展与命名管道 IPC）、纯 Win32 托盘与 `--minimized` 开机自启、双端版本号升至 `0.2.0`（HarmonyOS `versionCode 2000000`）、`ShellContextMenuService.IsAnyFileLocked` 清理前文件锁探测、Windows 窄窗弹性排版与 DPI 最小尺寸 `720×540`、双端去默认星号、`queueIndex`/`queueTotal` 队列序号与接收页自动连收、可选 `multiDeviceConnection` 后台待命与 `LEVEL_HIGH` 顶部横幅通知、HarmonyOS API 26 光感玻璃沉浸材质、多文件分享（50 个）、`cameraPicker` 免权限拍照直传、4 枚 `shortcut_*.png` 同款快捷图标、2×2 FormKit 四态万能卡片与 `HapticsService` 独立开关及 `14600101` 引导提示 | `windows/HongChuangLink.Host/RemoteInputProtocol.cs`、`SharePackageBuilder.cs`、`HongChuangLink.ShellExt/`、`App/Services/`；`harmonyos/.../RemoteControlView.ets`、`CameraShareService.ets`、`FormSyncService.ets`、`HapticsService.ets`、`ImmersiveGlass.ets` | **✅ 已完成** |

## 4. 历史遗留命名统一清理记录

迁入代码中残留的 10 处旧工程命名已于阶段 P0 全部统一为 `hongchuang-link` / `HongChuangLink`（开发调试包名保留 `com.example.hongchuanglink` 以匹配本地真机 `.p7b` 调试 Profile 绑定）：

| 位置 | 清理前旧值 | 清理后新值 |
| --- | --- | --- |
| `harmonyos/AppScope/app.json5` `bundleName` | `com.example.HWtransfer` | `com.example.hongchuanglink` |
| `harmonyos/oh-package.json5` `description` | `HarmonyOS LAN file transfer` | `HongChuang-Link HarmonyOS app` |
| `harmonyos/entry/oh-package.json5` `description` | `HarmonyOS LAN file transfer entry module` | `HongChuang-Link HarmonyOS entry module` |
| `PairingAsset.ets` 默认凭据别名 | `lan-file-transfer-windows-pairing-v1` | `hongchuang-link-windows-pairing-v1` |
| `PairingAsset.ets` 多设备凭据别名前缀 | `lan-file-transfer-win-dev-` | `hongchuang-link-win-dev-` |
| `DeviceSettingsStore.ets` 首选项名 | `lan-file-transfer-discovery` | `hongchuang-link-discovery` |
| `DownloadTask.ets` 首选项名 | `lan-file-transfer-download` | `hongchuang-link-download` |
| `UploadDraftStore.ets` 首选项名 | `lan-file-transfer-upload` | `hongchuang-link-upload` |
| `EntryAbility.ets` HiLog 日志标签 | `LanFileTransfer` | `HongChuangLink` |
| `UploadClient.ets` HiLog 日志标签 | `LanUpload` | `HclUpload` |

---

本文档采用 [CC BY-SA 4.0](../LICENSE-docs) 许可协议授权。
