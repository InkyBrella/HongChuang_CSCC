# 鸿窗互联（HongChuang-Link）

> **项目名称**：鸿窗互联（HongChuang-Link）
> **赛事与选题方向**：2026 全国大学生计算机系统能力大赛操作系统设计赛（华东区域赛）· **鸿蒙操作系统专项赛 — 方向（2）基于鸿蒙操作系统开发用户级应用程序**
> **题目内容与目标**：围绕非同源操作系统（HarmonyOS NEXT 手机 ↔ 任意 Windows 11 电脑）的纯局域网直连协同问题，在不依赖云端中转、厂商账号与开发者调试模式的前提下，设计并实现一套**协议自足、信任可验证、崩溃恢复可枚举、实时投屏延迟可度量**的跨系统互联应用及配套操作系统教学实验平台。
> **系统设计文档入口**：👉 **[《鸿窗互联系统设计与实现文档》（docs/design-document.md）](docs/design-document.md)**

---

## 1. 设计目标与架构概览

华为多屏协同受限于同品牌硬件与账号体系，主流开源跨平台局域网工具尚未提供 HarmonyOS NEXT 原生端，而基于 `hdc` 的投屏方案依赖开发者调试模式。**鸿窗互联**在非同源的操作系统边界上，利用标准传输协议与双端系统安全、存储及多媒体原语，构建控制、数据、媒体分离的对等三平面架构：

```text
         HarmonyOS NEXT（ArkTS + C++）                          Windows 11（.NET 10 + WinUI 3）
┌──────────────────────────────────────────┐          ┌──────────────────────────────────────────┐
│ 界面与系统接入：ArkUI Navigation、       │          │ 界面与系统接入：WinUI 3 主窗口/投屏窗、  │ ┐
│   ScanKit、PasteButton 安全控件、        │          │   系统文件选择器、NTFS 网络来源标记、    │ │ 横切：
│   DocumentViewPicker DOWNLOAD 模式       │          │   Windows NLA 公用网络防火墙风险检测     │ │ 可观测
├──────────────────────────────────────────┤          ├──────────────────────────────────────────┤ │ 与度量
│ 业务引擎：流式上传/直写原子下载、        │          │ 业务引擎：锁外流式上传存储、无锁并发     │ │ / 崩溃
│   幂等文本队列、无声采集硬编管线         │          │   反向分享存储、流式 MF+SIMD 解码呈现    │ │ 与故障
├──────────────────────────────────────────┤          ├──────────────────────────────────────────┤ │ 验证
│ 信任与隔离：非对称设备密钥签名挑战、     │          │ 信任与隔离：持久根 CA 与固定叶私钥续期、 │ │
│   HUKS/Asset 机密存储、信任域会话池      │          │   TPM/DPAPI 信任根、短期会话与单次票据   │ │
├──────────────────────────────────────────┤          ├──────────────────────────────────────────┤ │
│ 生命周期：前后台感知控制状态机、长时任务 │          │ 宿主：Kestrel TLS 1.3，仅绑定选定单播网卡│ ┘
└────────────────────┬─────────────────────┘          └────────────────────┬─────────────────────┘
                     │          控制平面  WSS    /v1/control               │
                     ├─────────────────────────────────────────────────────┤
                     │          数据平面  HTTPS  /v1/uploads  /v1/offers   │
                     ├─────────────────────────────────────────────────────┤
                     │          媒体平面  WSS    /v1/media/screen          │
                     └───────────────  同一局域网 · TLS 1.3  ──────────────┘
```

### 已落地的核心机制
- **带外认证配对与非对称持有证明**：同时支持**二维码邀请 + 电脑端操作员二次确认**与 **Commit-Reveal 6 位 SAS 免扫码数字比较配对**；手机端生成 ECDSA P-256 密钥对（阶段 P2 升级至 HUKS 硬件不可导出密钥），网络全程**零长期明文凭据传输**，每次会话通过双向随机数挑战签名换取短期内存令牌与 30 秒单次即焚 WebSocket 票据。
- **信任域隔离会话复用**：Kestrel 宿主强制 **TLS 1.3**；HarmonyOS 端以 `(address, port, pin, caDer)` 完整信任域为键池化 `rcp.Session`，并在 `/v1/control` 首帧校验服务端私钥签名 `serverProof`，彻底阻断跨信任域连接串用。
- **面向双端存储栈的零冗余 I/O 与掉电恢复**：
  - **HarmonyOS 下载端**：采用 `DocumentPickerMode.DOWNLOAD` 直写专属下载目录 `.part` 临时文件，结合逐块 `chunkSha256` 即时校验与流式全文件摘要，校验通过后**同目录原子 `rename`**，将 1 GiB 文件下载从“写 2 遍、读 3 遍”降为“写 1 遍、零额外重读”，且绝不在用户目录留下残缺文件。
  - **Windows 接收与分享端**：`UploadStore` 在锁外读取网络分块以防慢速连接阻塞控制操作，复用 `ArrayPool` 与长文件句柄，维护流式 `IncrementalHash` 与可调检查点刷盘间隔，支持三阶段掉电故障恢复、损坏孤儿目录自动清理、落盘 SHA-256 复核及 NTFS `:Zone.Identifier` 安全标记；`ShareStore` 基于引用计数 `SafeFileHandle` 与 `RandomAccess.ReadAsync` 实现无锁并发分块读取。
- **顺应鸿蒙资源管控的连接生命周期**：UDP 45876 局域网发现绑定单网卡子网（公用网络默认抑制广播），手机端采用会话临时随机发现 ID 且不周期广播以保护隐私；`/v1/control` 支持 45 秒空闲超时、1s..30s 指数退避加信标/网络唤醒，并在应用退后台且无活跃传输时主动挂起释放资源。

---

## 2. 仓库目录结构

| 路径 | 说明 |
| --- | --- |
| `harmonyos/` | HarmonyOS NEXT 原生客户端工程（ArkTS + C++ NAPI / Stage 模型，兼容 API 24，编译 SDK API 26；为匹配本地真机调试签名 Profile 绑定，开发包名保持 `com.example.hongchuanglink`） |
| `windows/HongChuangLink.Core/` | 跨平台核心库：持久根 CA（支持 TPM 2.0 PCP / DPAPI）与动态 IP SAN 叶证书签发续期、状态文件原子持久化 |
| `windows/HongChuangLink.Host/` | Kestrel TLS 1.3 服务端宿主：配对与挑战认证、设备信任表、UDP 发现、WSS 控制与媒体中枢、可恢复上传、无锁反向分享与跨平面令牌桶调度 |
| `windows/HongChuangLink.Media/` | 流式 Windows Media Foundation H.264 低延迟解码器、32 字节媒体帧头与 SSE2 SIMD `NV12→BGRA` 转换模块 |
| `windows/HongChuangLink.App/` | Windows 11 WinUI 3（Windows App SDK 1.8）桌面应用程序与独立实时投屏窗口 |
| `windows/HongChuangLink.Probe/` | 命令行诊断探针、TCP 吞吐基线工具与全协议兼容的虚拟手机（G7）第二独立参考客户端 |
| `windows/HongChuangLink.Tests/` | 自动化端到端集成测试套件（覆盖真实 Kestrel TLS 1.3、配对、挑战认证、崩溃状态枚举、流式硬编解码、虚拟手机端到端推流等 18 组测试） |
| `protocol/` | 跨操作系统通信协议规范集 |
| `docs/` | 赛事合规清单、基础版本与增量说明、AI 工具使用声明、预研与设计文档 |

---

## 3. 构建与自动化测试复现

### 3.1 Windows 端（.NET 10 SDK）

环境要求：Windows 11（22H2 及以上）、`.NET SDK 10.0`（跨平台核心库 `Core`、`Host` 与 `Tests` 亦可在 Linux `.NET 10` 环境下直接构建并运行测试）。

```powershell
# 1. 全解决方案 Release 构建（要求 0 警告、0 错误）
dotnet build windows/HongChuangLink.slnx -c Release

# 2. 运行全套 18 组端到端集成测试与流式 Media Foundation H.264 解码测试
dotnet run --project windows/HongChuangLink.Tests/HongChuangLink.Tests.csproj -c Release --no-build

# 3. 启动 Windows 11 WinUI 3 桌面端（或直接运行编译产物 HongChuangLink.App.exe）
dotnet run --project windows/HongChuangLink.App/HongChuangLink.App.csproj -c Release -p:Platform=x64
```

若仅在无桌面环境的 Linux CI 容器中验证核心协议与崩溃恢复测试：

```bash
dotnet run --project windows/HongChuangLink.Tests/HongChuangLink.Tests.csproj -c Release
```

### 3.2 HarmonyOS 端（DevEco Studio / Hvigor）

环境要求：DevEco Studio（含 HarmonyOS NEXT SDK API 26，工程 `compatibleSdkVersion` 为 API 24）。

1. **命令行无签名编译校验**（验证全量 ArkTS 类型检查与资源打包，产出 `entry-default-unsigned.hap`）：
   ```powershell
   cd harmonyos
   hvigorw assembleHap --no-daemon
   ```
2. **真机 / 模拟器签名安装**：在 DevEco Studio 中打开 `harmonyos/` 目录，进入 `File -> Project Structure -> Signing Configs` 勾选 `Automatically generate signature` 完成本机开发者自动签名（本地签名材料受 `.gitignore` 保护，请勿提交至版本库），随后点击运行安装至 HarmonyOS NEXT 设备。

---

## 4. 协议与文档导航

### 通信协议规范（`protocol/`）
- [协议总览与诊断探针](protocol/README.md)
- [带外设备配对与非对称挑战认证契约](protocol/pairing-and-auth.md)
- [局域网发现与生命周期控制通道契约](protocol/discovery-and-control.md)
- [HarmonyOS → Windows 可恢复分块上传契约](protocol/resumable-upload.md)
- [Windows → HarmonyOS 单文件反向分享契约](protocol/reverse-transfer.md)
- [双向幂等文本与链接消息契约](protocol/messages.md)
- [低延迟无声屏幕投射与在途帧拥塞控制契约](protocol/media.md)

### 系统设计文档与参赛合规披露（`docs/`）
| 文档 | 说明 |
| --- | --- |
| [**系统设计与实现文档**](docs/design-document.md) | 架构原理、信任模型、持久化与崩溃一致性、无声投屏流控、实测基准与工程权衡详细解释 |
| [真机发现：系统网络栈跨信任域连接复用分析](docs/findings/trust-context-reuse.md) | HarmonyOS 系统 HTTP 栈跨不同根 CA 复用 TLS 连接的真机复现证据与工程隔离方案 |
| [参赛合规清单](docs/compliance.md) | 队伍信息、华东区域赛技术方案逐条对照与功能界面外壳清零台账 |
| [基础版本与增量贡献](docs/base-version.md) | 早期原型演进脉络、迁入代码范围、本赛事全新增量模块与命名清理记录 |
| [AI 辅助工具使用声明](docs/ai-usage.md) | 使用的 AI 辅助工具清单、人工审查门禁与模块负责人分工 |
| [第三方组件清单](THIRD-PARTY-NOTICES.md) | 直接与传递 NuGet 依赖、合成测试码流及图片资源的来源与许可证 |

---

## 5. 作品解说与演示视频

- 百度网盘分享链接：【待填：功能封板录制完成后填入百度网盘链接与提取码，并在 `docs/design-document.md` 同步提供】

---

## 6. 开源许可证

- **源代码**：采用 [Apache License 2.0](LICENSE) 授权。
- **文档**（`docs/`、`protocol/` 及各级 `README.md`）：采用 [CC BY-SA 4.0](LICENSE-docs) 授权。
- **版权与第三方声明**：详见 [NOTICE](NOTICE) 与 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。
