# 基础版本与增量贡献说明

赛事技术方案要求：作品基于已有作品开发或重构演进时，须在仓库中明确标明基础版本，并在设计文档和答辩 PPT 中设独立章节说明本作品在其之上的增量贡献。本文件如实记录鸿窗互联（`HongChuang_CSCC`）的代码演进脉络。

标“【待填】”的条目需团队成员按真实开发背景核实填写后删除标记。

## 1. 演进渊源与基础版本信息

本参赛仓库（`HongChuang_CSCC`）面向全国大学生计算机系统能力大赛操作系统设计赛（华东区域赛·鸿蒙操作系统专项赛）建立，其代码演进经历两个前置阶段：

1. **早期原型 `File-Transfer`**（基础起点）：提供最初的 HarmonyOS 单设备局域网文件上传/下载 ArkTS 业务雏形与旧版 Go 语言接收端原型（本仓库不含任何 Go 代码）。
2. **前序工程 `HongChuang_Link`**（前期迭代工作区）：在团队前期开发中构建了 Windows `.NET 10` + WinUI 3 双端工程、局域网自动发现、Commit-Reveal 6 位 SAS 免扫码配对、ECDSA P-256 非对称挑战-应答认证、持久控制通道及流式分块传输加固。进入比赛重构阶段后，团队将纯净程序部分剥离旧过程文档迁入 `HongChuang_CSCC`，按赛事规范重构架构与文档体系。

| 项 | 基础版本（`File-Transfer`）信息 | 前序开发仓库（`HongChuang_Link`）信息 |
| --- | --- | --- |
| 标识 / 包名 | 旧包名 `com.example.HWtransfer` | 仓库 `InkyBrella/hongchuang-link`（迁移基线提交 `da4a7b8`） |
| 组成 | HarmonyOS ArkTS 文件传输客户端雏形 + Go 文件接收端 | HarmonyOS ArkTS 客户端 + Windows `.NET 10`（Kestrel 宿主 / Media Foundation 解码 / WinUI 3 桌面端 / 集成测试套件） |
| 作者归属 | 【待填：是否为本参赛队成员本人前期作品，写明作者姓名】 | 本参赛队成员【待填：核对成员署名】 |
| 开发时间 | 【待填】 | 2026 年 12 月 |
| 用途与参赛史 | 【待填：个人项目 / 课程练习 / 是否参加过其他赛事及结果】 | 本项目比赛化重构前的开发仓库，未参加其他赛事【待确认】 |
| 原许可证 | 【待填】 | 迁入 `HongChuang_CSCC` 后统一以 Apache-2.0（代码）/ CC BY-SA 4.0（文档）开源 |

## 2. 源自早期 `File-Transfer` 原型的代码范围

以下模块最初由早期 `File-Transfer` 的 ArkTS 业务雏形迁入，并在后续迭代中完成了 API 24/26 适配、信任域隔离会话池、非对称密钥认证与直写原子保存等深度重写：

| 目录 | 文件 | 初始迁入功能 | 重构后已完成的升级 |
| --- | --- | --- | --- |
| `harmonyos/entry/src/main/ets/pairing/` | `PairingCode.ets`、`PairingAsset.ets`、`PairingConnection.ets` | 配对二维码解析、Asset 凭据存储、HTTPS 请求封装 | 升级为 `AssetStoreKit` 紧凑私钥存储（~260B）与沙箱元数据分离；新增按 `address:port\|pin\|caDer` 四元组隔离的 `rcp.Session` 复用池与 401 自动令牌刷新 |
| `harmonyos/entry/src/main/ets/upload/` | `UploadFile.ets`、`UploadClient.ets`、`UploadDraftStore.ets`、`UploadPanel.ets` | 分块读取上传与草稿持久化 | 新增 `fileShare.persistPermission` 持久化授权尝试、首尾 64 KiB 采样免整文件重算续传、分块指数退避自动重试与活跃传输防后台断连保护 |
| `harmonyos/entry/src/main/ets/download/` | `DownloadConnection.ets`、`DownloadTask.ets`、`DownloadPanel.ets` | 单文件分块下载与沙箱暂存 | 重构为 `DocumentPickerMode.DOWNLOAD` 直写公共下载目录 `.part`、逐块 `chunkSha256` 即时校验、流式全文件哈希与同目录原子 `fileIo.rename`（将 1 GiB 下载从“写 2 遍读 3 遍”降为“写 1 遍零额外读”） |

## 3. 本项目相对早期原型的全新构建与比赛增量贡献

以下模块均在早期 `File-Transfer` 原型中不存在，属于本项目自主设计与实现的增量（并随比赛冲刺阶段 P1–P5 持续扩充）：

| 类别 | 模块与核心机制 | 代码位置 | 当前状态 |
| --- | --- | --- | --- |
| **Windows 全栈宿主与安全身份** | 持久根 CA 与固定叶私钥动态签发续期、TLS 1.3 强制、零 CNG 孤儿密钥容器、Windows NLA 公用网络防火墙风险检测 | `windows/HongChuangLink.Core/`、`windows/HongChuangLink.Host/ProbeHost.cs`、`windows/HongChuangLink.App/Services/NetworkCategoryDetector.cs` | 已完成（P2 继续升级 TPM 2.0 / CNG 硬件信任根档位） |
| **带外配对与非对称持有证明** | 二维码本机操作员二次审批（`202 Accepted`）、Commit-Reveal 6 位 SAS 免扫码配对、ECDSA P-256 双向随机数挑战签名换取短期内存令牌与单次即焚 WS 票据（零长期明文密钥过网） | `windows/HongChuangLink.Host/DeviceSessionAuth.cs`、`PairRequestStore.cs`、`PairingSession.cs`；`harmonyos/.../pairing/DeviceKeyAuth.ets`、`discovery/PairRequestClient.ets` | 已完成（P2 手机侧升级接入 HUKS 硬件安全环境） |
| **局域网发现与生命周期控制平面** | 单网卡子网绑定 UDP 发现（30s 窗口、32 条上限、手机临时随机发现 ID）、CA+PIN 验证换 IP 自愈、45s 空闲超时与前后台感知 `/v1/control` WSS 通道 | `windows/HongChuangLink.Host/LanDiscoveryService.cs`、`ControlChannelHub.cs`；`harmonyos/.../discovery/` | 已完成（P3 增加递增 `seq` 离线事件存储转发、`BackgroundTasksKit` 长时任务与四时间戳时钟同步） |
| **可恢复传输存储与崩溃一致性验证** | 锁外网络分块读取、`ArrayPool` 与长文件句柄复用、流式 `IncrementalHash`、可调检查点刷盘间隔、孤儿目录清理、落盘 SHA-256 核对、`507`/`500` 精确分类、NTFS `:Zone.Identifier` 标记 | `windows/HongChuangLink.Host/UploadStore.cs`、`ShareStore.cs` | 已完成基础加固（P2 抽象存储接口并新增 ALICE 风格崩溃状态枚举器） |
| **双端桌面与移动产品界面** | WinUI 3 四栏工作区与二维码审批弹窗、HarmonyOS ArkUI `Navigation` 双标签页与 `PasteButton` 安全控件发送页 | `windows/HongChuangLink.App/`；`harmonyos/entry/src/main/ets/components/`、`pages/Index.ets` | 已完成主体（P3 接入 M2 文本/系统分享，P4 接入 M3 投屏与 HUD） |
| **流式媒体管线与低延迟无声投屏** | HarmonyOS C++ NAPI `AVScreenCapture` → `AVCodec` H.264 硬编、接收端 ACK 驱动在途帧拥塞控制、Windows Media Foundation 流式解码渲染与实时指标 HUD | `harmonyos/entry/src/main/cpp/`（待建）、`windows/HongChuangLink.Media/` | 已完成 Windows MF H.264 基础解码校验；P1 预研后在 P4 端到端落地 |
| **自动化验证、参考客户端与 OS 教学包** | 13 组端到端集成测试套件（2,458 行）、`.NET` 虚拟手机参考客户端、3 个操作系统教学实验与 11 组实测基准 | `windows/HongChuangLink.Tests/`、`HongChuangLink.Probe/`、`docs/teaching/` | 13 组测试已全绿；虚拟手机、xUnit 迁移与教学包在 P4–P5 完成 |

## 4. 历史遗留命名统一清理记录

迁入代码中残留的 10 处旧工程命名已在 `HongChuang_CSCC` 阶段 P0 中一次性统一为 `hongchuang-link` / `HongChuangLink` 命名空间：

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
