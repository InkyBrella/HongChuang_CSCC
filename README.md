# 鸿窗互联（HongChuang-Link）

> **项目名称**：鸿窗互联（HongChuang-Link）
> 
> **赛事与选题方向**：2026 全国大学生计算机系统能力大赛操作系统设计赛（华东区域赛）· **鸿蒙操作系统专项赛 — 方向（2）基于鸿蒙操作系统开发用户级应用程序**
> 
> **所选赛题**：2026年操作系统设计赛-华东区域赛-鸿蒙专项
> 
> **参赛团队**：中国海洋大学 · 星布谷地队（队伍 ID：`T2026104239913926`）
> 
> **题目内容与核心目标**：围绕非同源异构操作系统（HarmonyOS NEXT 手机 ↔ 任意品牌 Windows 11 电脑）的纯局域网直连协同问题，在不依赖云端中转、厂商账号与开发者调试模式的前提下，设计并实现一套全栈开源、协议自足、信任可验证、持久化屏障崩溃快照可检验、实时投屏尾延迟可度量的跨系统互联应用及配套高校操作系统教学实验平台。
> 
> **系统设计文档入口**：👉 **[《鸿窗互联系统架构与详细设计文档》（docs/design-document.md）](docs/design-document.md)**
> 
> **作品解说与演示视频**：👉 [鸿窗互联-功能演示成片.mp4](https://pan.baidu.com/s/1OaKziMc6MChLVy8Arxuosg?pwd=qeh5)（提取码 `qeh5`）

---

## 1. 设计定位与架构概览

华为多屏协同受限于同品牌 PC 硬件与云账号体系（2025 年底鸿蒙星河互联虽已支持 iOS/macOS，但面向非华为 Windows 11 的官方全功能生态依然封闭）；已上架应用市场的第三方跨端工具（如连接我的电脑 / HCW、鸿联 `com.honglink.mobile`、极光妙传、ToDesk 等）多为闭源或未公开双端源码的商业应用，未公开底层密码学与崩溃一致性机制；主流跨平台开源工具（如 LocalSend、KDE Connect）不仅尚未官方覆盖 HarmonyOS NEXT 原生投屏与硬件密钥架构，而且 2025–2026 年间仍披露多项高危局域网 MITM、路径遍历与未认证解绑 CVE（详见设计文档第 1.2.1 节），而基于 `hdc` 的投屏方案强依赖开发者调试权限。

**鸿窗互联**在非同源操作系统边界上构建全栈 Apache-2.0 开源、控制/数据/媒体物理分流的对等三平面协议栈，并将研发中实证发现的**系统网络栈跨 CA 连接复用缺陷**（E9）、**受 ALICE 启发的持久化屏障崩溃快照检验**（E3）与**内核缓冲膨胀（Bufferbloat）接收端 ACK 流控**（E8）沉淀为可单机复现的操作系统教学实验包：

| 架构层次 | HarmonyOS NEXT（ArkTS + C++17 NAPI） | Windows 11（.NET 10 + WinUI 3） |
| --- | --- | --- |
| **界面与系统接入** | ArkUI `Navigation` + API 26 光感玻璃材质与悬浮胶囊底栏、`ScanKit`、`PasteButton`、系统多文件分享（`maxFileSupported: 50`）、`cameraPicker` 拍照直传、4 枚 App 同款快捷图标、2×2 FormKit 四态万能卡片、`HapticsService` 独立开关触感 | WinUI 3 主窗（DPI 最小尺寸 `720×540` 与窄窗弹性排版）与独立投屏窗、资源管理器右键扩展 `HongChuangLink.ShellExt`（`HKCU` 免管理员、清理前文件锁探测）、纯 Win32 系统托盘与开机自启、NTFS `Zone.Identifier`、公用网络风险检测 |
| **业务与流控引擎** | 采样续传与串行多文件接力队列、直写 `.part` 原子下载、幂等文本队列、`batteryInfo` 电量同步、`RemoteControlView` 单向遥控、`Surface` 直通 TSVC 硬编 | 锁外流式上传存储、`SharePackageBuilder` 无压缩 ZIP 打包 + 无锁并发反向分享、UIPI 合规 `Win32RemoteInputInjector`、流式 MF + SSE2 解码呈现 |
| **信任与会话隔离** | HUKS P-256 硬件挑战签名、Asset `FIRST_UNLOCKED`、信任域隔离 `rcp.Session` 会话池 | TPM 2.0 / DPAPI 持久根 CA、固定叶私钥续期、孤儿 CNG 账本启动清扫 |
| **生命周期与宿主** | 前后台默认挂起治理、可选 `multiDeviceConnection` 待命与顶部横幅通知、统一多模式长时任务 | Kestrel TLS 1.3 宿主、跨平面令牌桶限流 |
| **横切可观测与验证** | 跨端固定密码学测试向量、投屏分跳实时指标与毫秒级电子秒表 | E1–E11 自动化基准与度量探针、受 ALICE 启发的 4 模式持久化屏障快照检验（106 份快照 0 违例） |

| 传输承载平面（同一局域网 · 强制 TLS 1.3） | 协议与核心端点 | 物理分流职责 |
| --- | --- | --- |
| **控制平面** | `WSS` `/v1/control`（辅以 UDP `45876` 子网发现） | 双向挑战绑定握手、设备在线感知与电量同步、授权单向安全遥控、投屏会话协调与离线事件纪元通知 |
| **数据平面** | `HTTPS` `/v1/uploads` · `/v1/offers` · `/v1/messages` · `/v1/events` | 可恢复分块上传、无锁并发反向分享与幂等消息同步，隔离大块数据流以消除跨面队头阻塞 |
| **媒体平面** | `WSS` `/v1/media/screen` | 32 字节大端帧头 + H.264 TSVC 码流传输与接收端 `screen.ack` 在途帧拥塞控制 |

### 已落地的核心系统机制
- **带外双向信任与非对称持有证明**：同时支持**二维码邀请 + 电脑端操作员二次确认**与 **2 分钟人工安全窗口（单窗最多 3 次 `Ns` 硬上限与全路径 3 次异常自动熔断）下的 Commit-Reveal 6 位 SAS 免扫码配对**；手机端优先在 **HUKS 硬件 TEE** 内生成不可导出 ECDSA P-256 密钥对，电脑端全新安装优先使用 **TPM 2.0 PCP** 保护根 CA 私钥；网络全程**零长期明文凭据传输**，每次会话通过绑定服务端公钥指纹的双向随机数挑战换取短期内存令牌与 30 秒单次即焚 `wsTicket`。
- **信任域隔离会话复用与负责任披露**：Kestrel 强制 **TLS 1.3**；HarmonyOS 端以 `(address, port, pin, caDer)` 完整信任域为键池化 `rcp.Session`，`HUAWEI nova 14 Ultra`（`MRT-AL10`，API 26）真机 WLAN 请求延迟降低 **67.0%**（本机协议栈开销降低 **39.1×**），在项目自身通信路径中彻底规避了系统 `http` 模块跨自定义 CA 连接复用风险（已通过华为安全奖励计划负责任披露并获受理，脱敏编号 **`HWSA26-06201****`**，待厂商确认阶段）。
- **零冗余 I/O 账本与持久化屏障崩溃快照检验**：
  - **HarmonyOS 下载端**：基于 `DocumentPickerMode.DOWNLOAD` 直写专属下载目录同目录固定短名 `.part` 文件，单遍内存同步完成逐块与全文件 SHA-256 校验后**同目录原子 `rename`**（含超长 UTF-8 文件名截断与分块指数退避重试），受控读写账本验证全新下载物理磁盘读写从传统沙箱方案（`2.0× 写 + 2.0~3.0× 读`）降至 **`1.0× 写 + 0.0× 额外读`**（断点续传按需回读一次已落盘前缀）。
  - **Windows 接收与分享端**：`UploadStore` 在全局锁外接收网络流与重建大文件前缀哈希，默认每 `8 MiB` 检查点执行“先刷数据盘 `Flush(true)`、后写透原子替换 `meta.json`”屏障，在外部装饰器的 4 类典型屏障重排/4 KiB 撕裂快照检验（`2.01 MiB` 样本，共计 **106 份代表性快照**）中 **0 违例**（3/3 类持久化反模式均被检出，注：`interval=8` 下未跨 8 块边界）；`ShareStore` 基于引用计数 `SafeFileHandle` 与 `RandomAccess.ReadAsync` 实现无锁并发读取（4 路并发聚合吞吐达 **`2.99 GiB/s`**，即 **`3057.9 MiB/s`**）。
- **低延迟无声投屏与接收端 ACK 窗口 + TSVC 协同流控**：C++17 NAPI 实现 `AVScreenCapture → OHNativeWindow Surface → AVCodec H.264` 硬件 TSVC 分层编码与桌面端横竖屏黑边裁切剥离；在 `2 Mbps` 独立 TCP 瓶颈代理四组消融实验中，无流控基线（P95 `2208.4 ms`）、单纯队列丢帧（P95 `2213.2 ms`）或纯 ACK 窗口不减载（P95 `2209.9 ms`，在途锁在 `4`）均无法消除尾延迟；唯有 **ACK 窗口（`W = 4`）+ TSVC L1 非参考层主动减载（占全部 90 帧的 `41.1%`，即 45 帧 L1 增强层中的 `37` 帧 / `82.2%`，有效帧率 `17.7 fps`，L0 参考链完整）** 协同，方将 P95 确认延迟压降至 **`189.3 ms`**（**削减 91.4%**），配合跨平面令牌桶 `TransferTrafficLimiter` 实现投屏期间数据面 `76.2 Mbps` 精准速率整形。
- **剪贴板前台确认协同、单向安全遥控与跨端系统集成（双端 `v0.2.0` 正式收口：HarmonyOS `0.1.0` / `versionCode 1000000` → `0.2.0` / `2000000`，Windows `0.1.0-beta.4` → `0.2.0`；当前公开 [Releases](https://github.com/InkyBrella/HongChuang_CSCC/releases) 历史包见 `v0.1.0-beta.2`）**：双端剪贴板自动协同默认关闭（鸿蒙端 `PasteButton` 前台确认 + `LOCALDEVICE` 禁漫游，Windows 禁漫游/历史）；复用 `WSS /v1/control` 支持内联电量同步与默认关闭的单向无线触控板/PPT 翻页遥控（白名单、滑动窗口限流、`left_up` 豁免与 UIPI 合规拦截）；支持多文件/文件夹无压缩 ZIP 流式打包（`SharePackageBuilder`）、多文件分别发送队列序号（`queueIndex`/`queueTotal`）与接收页自动连收；Windows 端提供免管理员 `HKCU` 右键扩展（`HongChuangLink.ShellExt` + 仅当前用户命名管道，清理旧目录前先探测文件锁防半删运行中版本）、窄窗口防截断与 DPI 动态最小尺寸（`720×540`）、纯 Win32 托盘常驻与 `--minimized` 开机自启；HarmonyOS 端升级至 **API 26**，默认退后台挂起并新增默认关闭的「后台保持连接（`multiDeviceConnection`）」待命模式与 `LEVEL_HIGH` 顶部横幅通知（独立通知 ID `2101`/`2102`/`2103`），接入光感玻璃沉浸材质、系统多文件分享（最多 50 个）、`cameraPicker` 免权限拍照直传、4 枚 App 同款快捷方式图标、`2×2` 四态万能服务卡片与线性马达触感独立开关（系统「系统触感反馈」关闭返回 `14600101` 时首次轻提示引导），双端均移除默认设备徽章 `★` 星号。提供 `package-release.ps1` 自包含打包脚本与 Inno Setup 安装器。

---

## 2. 仓库目录结构

| 路径 | 说明 |
| --- | --- |
| `harmonyos/` | HarmonyOS NEXT 原生客户端工程（ArkTS + C++17 NAPI / Stage 模型，工程 `targetSdkVersion` / `compatibleSdkVersion` 已升级至 `26.0.0`（API 26），`v0.2.0` 目标 `versionName` 为 `0.2.0`（`versionCode: 2000000`）；E1/E6/E9 基准实测机型为 `HUAWEI nova 14 Ultra`（`MRT-AL10`，API 26），视频演示与回归机型为 `HUAWEI Mate 60 Pro`（HarmonyOS `7.0.0`）；为匹配本地真机调试签名 `.p7b` Profile 固定绑定，保留开发包名 `com.example.hongchuanglink`） |
| `windows/HongChuangLink.Core/` | 跨平台核心库：持久根 CA（TPM 2.0 PCP / DPAPI）、固定叶私钥动态签发续期、孤儿 CNG 密钥启动清扫账本、原子加密状态文件 |
| `windows/HongChuangLink.Host/` | Kestrel TLS 1.3 服务端宿主：配对与挑战认证、反向锁序安全的设备信任表、UDP 子网发现、WSS 控制与媒体中枢（含 `ControlChannelHub` 内存态电量同步与 `RemoteInputProtocol` 单向安全遥控校验/限流）、写透可恢复上传、持久化屏障崩溃快照检验器（`CrashStateEnumerator`）、无锁反向分享与多对象无压缩打包（`SharePackageBuilder`）、事件纪元 `serverEpoch` 分页与跨平面令牌桶 |
| `windows/HongChuangLink.Media/` | 流式 Windows Media Foundation H.264 低延迟解码器、32 字节大端媒体帧头与 SSE2 SIMD `NV12→BGRA` 转换模块 |
| `windows/HongChuangLink.App/` | Windows 11 WinUI 3（Windows App SDK 1.8）单实例桌面应用、启动异常自愈引导、纯 Win32 系统托盘常驻（`SystemTrayService`）、`--minimized` 开机自启（`StartupRegistrationService`）、单向遥控注入（`Win32RemoteInputInjector`）、右键管道 IPC（`ShellSendIpcService`/`ShellContextMenuService`，清理旧扩展前探测文件锁）、按 DPI 动态约束最小尺寸（`720×540`）与独立实时投屏窗口（含分跳指标 HUD） |
| `windows/HongChuangLink.ShellExt/` | Windows 资源管理器右键菜单 COM 外壳扩展（第 7 个工程，零外部 NuGet 依赖，`EnableComHosting=true`；免管理员 `HKCU` 注册、透明图标、旧版清理前文件锁探测、仅当前用户命名管道 / `--shell-send` 冷启动唤醒主实例） |
| `windows/HongChuangLink.Probe/` | 命令行诊断探针、E1–E11 自动化多轮基准套件（`--run-benchmarks`）及协议全兼容的 G7 虚拟手机第二独立参考客户端 |
| `windows/HongChuangLink.Tests/` | 标准 **`xUnit`** 自动化测试套件（**102 项展开测试**：原 29 项 + 电量同步 4 项 + 遥控协议校验/限流 60 项 + 无压缩打包分享 9 项，覆盖跨端测试向量、TLS 1.3 握手、免扫码 SAS 500 轮碾压与锁序压力、崩溃快照检验、流式硬编解码与独立 TCP 瓶颈代理因果验证） |
| `windows/scripts/` · `windows/installer/` | 自包含发布打包脚本（`package-release.ps1`）与 Inno Setup 6 安装器脚本（`HongChuangLink.iss`，含防火墙限定放行与卸载数据清理提示） |
| `.github/workflows/` · `.gitlab-ci.yml` | GitHub Actions Linux + Windows 双平台 CI（含 UTF-8 BOM 门禁）、Windows 最小权限草稿发版流水线及 GitLab CI 配置 |
| `protocol/` | 跨操作系统线级通信协议规范分册与跨端共享密码学测试向量（`protocol/test-vectors/auth-and-sas-v1.json`） |
| `docs/` | **14 章系统设计文档**、**E1–E11 全量实测基准报告与原始 JSON**、**3 份操作系统教学实验指导书**、真机预研与参赛合规披露 |

---

## 3. 构建、自动化测试与基准复现

### 3.1 Windows 端（预编译包 / .NET 10 SDK）

- **直接体验预编译测试版（零依赖）**：前往 [GitHub Releases](https://github.com/InkyBrella/HongChuang_CSCC/releases) 下载 `HongChuangLink-Setup-*-win-x64.exe`（推荐，自动配置专用/域网络防火墙与系统通知）或解压 `HongChuangLink-Portable-*-win-x64.zip` 双击 `HongChuangLink.App.exe`（开源包未附加商业代码签名，若首次运行弹出 SmartScreen 提示请点“更多信息 → 仍要运行”）。
- **源码构建与测试环境要求**：Windows 11（22H2 及以上）、`.NET SDK 10.0`（跨平台核心库 `Core`、`Host`、`Probe` 与 `Tests` 亦可在 Linux `.NET 10` 容器中直接构建并通过全部跨平台 `xUnit` 测试，已接入 GitHub Actions `ubuntu-latest` + `windows-latest` 双流水线）。

```powershell
# 1. 全解决方案 Release 零警告构建（0 warnings, 0 errors）
dotnet build windows/HongChuangLink.slnx -c Release -warnaserror

# 2. 运行全套 102 项标准 xUnit 集成与跨端测试向量套件
dotnet test windows/HongChuangLink.Tests/HongChuangLink.Tests.csproj -c Release --no-build --logger "console;verbosity=normal"

# 3. 一键复现 5 轮 E1–E11 性能、崩溃快照检验与 2 Mbps 弱网流控基准
dotnet run --project windows/HongChuangLink.Probe/HongChuangLink.Probe.csproj -c Release -- --run-benchmarks --out ./bench-out --rounds 5

# 4. 启动 Windows 11 WinUI 3 桌面端
dotnet run --project windows/HongChuangLink.App/HongChuangLink.App.csproj -c Release -p:Platform=x64
```

### 3.2 HarmonyOS 端（DevEco Studio / Hvigor）

环境要求：DevEco Studio（工程配置 `targetSdkVersion` 与 `compatibleSdkVersion` 均为 `26.0.0`（API 26）；E1/E6/E9 基准实测于 `HUAWEI nova 14 Ultra`（`MRT-AL10`，API 26），视频演示与回归于 `HUAWEI Mate 60 Pro`（HarmonyOS `7.0.0`））。

1. **命令行无签名完整编译校验**（执行 CMake/Ninja C++17 原生编译、全量 ArkTS 类型检查与 HAP 打包）：
   ```powershell
   cd harmonyos
   hvigorw assembleHap --mode module -p product=default --no-daemon
   ```
2. **真机签名部署**：在 DevEco Studio 中打开 `harmonyos/` 目录，于 `File -> Project Structure -> Signing Configs` 配置本机开发者真机调试签名（本地签名材料受 `.gitignore` 保护，严禁提交入库），点击运行或通过 `hdc install` 安装至 HarmonyOS NEXT 真机。

---

## 4. 设计文档、教学实验与协议导航

### 系统设计、实测基准与操作系统教学包（`docs/`）
| 文档 | 说明 |
| --- | --- |
| [**系统架构与详细设计文档（14 章完整版）**](docs/design-document.md) | 问题定位、同类产品诚实对比、STRIDE 威胁模型、三平面架构与锁序、核心子系统源码详解、E1–E11 实测结果与排错复盘 |
| [**实验 E1–E11 全量实测基准与复现报告**](docs/benchmarks/e1-e11-full-report.md) | 区分真机 WLAN 与物理主机 5 轮重复测量的均值、标准差、P50/P95/P99 及 `docs/benchmarks/data/` 原始 JSON 索引 |
| [**操作系统综合教学实验指导书（总览 + Lab 1–3）**](docs/teaching/README.md) | 3 门可单机免手机独立复现的 OS 课程实验（附 [`verify-labs.ps1`](docs/teaching/verify-labs.ps1)）：[实验一（持久化屏障崩溃快照检验）](docs/teaching/lab1-durability-and-crash-consistency.md)、[实验二（跨系统信任与连接池隔离）](docs/teaching/lab2-trust-and-connection-pool.md)、[实验三（零冗余 I/O 与 Bufferbloat 流控）](docs/teaching/lab3-bufferbloat-and-ack-flow-control.md) |
| [真机发现：HarmonyOS 网络栈跨 CA 连接复用披露与防御说明](docs/findings/trust-context-reuse.md) | 华为安全奖励计划已受理（`HWSA26-06201****`）脱敏对照摘要与 `TrustedDeviceSession` 隔离方案 |
| [真机预研：原生无声录屏硬编与后台长时任务实测](docs/spikes/p1-harmonyos-native-and-bg.md) | 真机 `OMX.hisi.video.encoder.avc` TSVC 硬编探测与退后台 20s+ 连续采集保活验证 |
| [参赛合规清单](docs/compliance.md) · [基础版本与增量贡献](docs/base-version.md) · [AI 工具使用声明](docs/ai-usage.md) | 华东区域赛技术方案逐条核对、演进脉络与全新增量模块说明、AI 辅助边界与人工把关记录 |

### 跨系统线级协议规范（`protocol/`）
- [协议总览与诊断探针](protocol/README.md) · [共享固定测试向量](protocol/test-vectors/auth-and-sas-v1.json)
- [带外设备配对与非对称挑战认证契约](protocol/pairing-and-auth.md)
- [局域网发现与生命周期控制通道契约](protocol/discovery-and-control.md)
- [HarmonyOS → Windows 可恢复分块上传契约](protocol/resumable-upload.md)
- [Windows → HarmonyOS 单文件直通与多文件/文件夹无压缩打包分享契约](protocol/reverse-transfer.md)
- [双向幂等文本与链接消息契约](protocol/messages.md)
- [低延迟无声屏幕投射与在途帧拥塞控制契约](protocol/media.md)

---

## 5. 作品解说与演示视频

- **视频演示机型**：`HUAWEI Mate 60 Pro`（HarmonyOS 版本：`7.0.0`，软件版本：`7.0.0.111(SP10C00E111R5P3patch22)`）
- **百度网盘分享链接**：[鸿窗互联-功能演示成片.mp4](https://pan.baidu.com/s/1OaKziMc6MChLVy8Arxuosg?pwd=qeh5)（提取码 `qeh5`）

---

## 6. 开源许可证

- **源代码**：采用 [Apache License 2.0](LICENSE) 授权。
- **文档与教学实验资料**（`docs/`、`protocol/`、`THIRD-PARTY-NOTICES.md` 及各级 `README.md`）：采用 [CC BY-SA 4.0](LICENSE-docs) 授权。
- **版权与第三方组件声明**：详见 [NOTICE](NOTICE) 与 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。
