# AI 辅助工具使用声明

本项目由参赛团队主导总体架构、协议契约、关键技术取舍、真机调试与质量验收；在代码初稿编写、重构实现、测试补充、注释与文档整理、图标素材生成及辅助审查等环节使用了 AI 工具。本文档如实说明团队分工、工程把关流程与 AI 辅助工具的使用边界。

## 1. 团队核心贡献与人工决策分工

| 职责 / 模块 | 负责人 | 核心决策与把关内容 |
| --- | --- | --- |
| 赛题立项、总体架构与安全威胁模型 | 罗钟杰 | 三平面协议栈划分、STRIDE 威胁建模、带外配对安全窗口熔断与硬件信任根方案 |
| HarmonyOS 客户端（发现、配对认证、传输与系统集成） | 李春雨、罗钟杰 | ArkTS 状态机、HUKS / Asset 安全存储、`TrustedDeviceSession` 隔离池、直写原子保存与统一多模式长时任务 |
| HarmonyOS 原生媒体模块（屏幕采集与硬件编码） | 李春雨 | C++17 NAPI、`AVScreenCapture → Surface → AVCodec` TSVC 硬编、横竖屏自适应与接收端 ACK 拥塞状态机 |
| Windows 宿主服务、存储崩溃一致性与流式解码桌面端 | 李春雨、罗钟杰 | Kestrel TLS 1.3 宿主、单向锁序、`UploadStore` 写透屏障与持久化屏障崩溃快照检验器（`CrashStateEnumerator`）、Media Foundation + SSE2 SIMD 解码呈现 |
| 实验测量、操作系统教学实验包与设计文档 | 葛安邦、罗钟杰、李春雨 | E1–E11 5 轮基准采集、真机网络栈跨 CA 复用实证与 3 份 OS 教学实验独立复现检验 |

以下核心工作由团队主导把关并最终拍板：

- **架构取舍与威胁建模**：三平面物理分流、硬件信任根与锁序约束、免扫码安全窗口与熔断阈值。
- **真机调试与故障定位**：`HUAWEI nova 14 Ultra`（`MRT-AL10`）与 `HUAWEI Mate 60 Pro` 真机联调，以及 AB-BA 反向锁序死锁、TPM 回退跨整秒边界、Schannel 孤儿 CNG 密钥、横屏黑边与 JSON UTF-8 膨胀等系统级问题排查。
- **安全问题发现与负责任披露**：实证定位 HarmonyOS 网络栈 `NetworkKit` 跨自定义 CA 连接复用问题，并按负责任披露流程提交至华为安全奖励计划（脱敏受理编号 `HWSA26-06201****`）。
- **实验设计与数据采集**：设计并运行 E1–E11 基准与对照实验，归档原始 JSON 与慢动作双屏秒表抽帧记录。
- **代码审查与合入验收**：逐批次审查差异、复核编译与测试结果，最终决定代码与文档是否合入。

## 2. 工程规范与人工把关流程

1. **契约先行与线性合入**：跨端功能均先在 `protocol/` 目录定义帧格式、状态转换、错误码与共享测试向量（`protocol/test-vectors/auth-and-sas-v1.json`），前后端在隔离工作树中解耦开发，经独立构建验证后按单向线性历史变基合入 `main`。
2. **双平台 CI 与本地预检**：每次推送与 PR 触发 GitHub Actions `ubuntu-latest` + `windows-latest` 双平台 CI（单作业 15 分钟超时保护，自动校验 UTF-8 BOM）；本地提交前执行 `git diff --cached --check` 空白与编码校验（除 `windows/installer/HongChuangLink.iss` 因 Inno Setup 6 Unicode 脚本约定保留 UTF-8 BOM 外，其余受控文件零 BOM）、Windows 全解决方案（含 WinUI 3 与 Media Foundation）`.NET 10` Release `-warnaserror` 零警告构建、**29 项标准 `xUnit` 自动化测试**（`dotnet test`）以及 HarmonyOS `hvigorw assembleHap` 编译验证。
3. **真机与物理主机实测口径**：涉及鸿蒙系统特性（TLS 1.3 握手、跨 CA 连接复用、`HUKS` TEE 硬件密钥、`AssetStoreKit`、`DocumentPickerMode.DOWNLOAD`、`PasteButton`、原生屏幕采集硬编与后台长时任务）以及 E1–E11 全部性能、崩溃快照检验与延迟数据，均由实体手机和 Windows 11 物理主机运行编译产物实测生成：其中 `HUAWEI nova 14 Ultra`（`MRT-AL10`，API 26）覆盖 E1 真机组、E6 硬编与 HUD 瞬时采样及 E9 对照矩阵，`HUAWEI Mate 60 Pro`（HarmonyOS `7.0.0`，软件版本 `7.0.0.111(SP10C00E111R5P3patch22)`）覆盖 E6 慢动作双屏秒表标定与视频演示验收。可单机复现项归档原始 JSON，真机 E9 脱敏记录与 E6 HUD/秒表读数均标明测量口径。**严禁使用 AI 工具生成或估算任何实验数据。**

## 3. AI 辅助工具使用清单

以下工具均在团队已定的协议契约、限定文件范围和架构取舍下提供辅助（代码初稿、重构实现、测试、注释、文档整理与审查参考），所有产出经人工审查与构建测试验证后方可合入。

| 工具 / 模型 | 辅助使用的开发环节 | 团队审查与验证方式 |
| --- | --- | --- |
| Codex（OpenAI） | 前期按团队确定的架构方案，辅助生成 Windows Kestrel 宿主骨架、M0 界面原型与反向分享后端初稿 | 人工代码走查 + `.NET 10` Release 零警告编译 + 集成测试验证 |
| Gemini（Google） | 在团队已定的协议契约与文件范围内，辅助前后端契约对齐核对、安全与并发缺陷整改实现、`xUnit` 测试用例与教学实验文档整理，以及应用图标素材生成 | 逐批次审查 `git diff`、核查锁序与异常边界，经 29 项 `xUnit` 自动化测试与真机联调复核后合入；应用图标由团队裁切导出适配双端规格 |
| OpenCode + DeepSeek 模型 | 前期在团队明确的协议契约与限定文件范围内，辅助生成部分 Windows 端模块代码初稿 | 模块负责人逐行审阅差异，经 `.NET 10` Release `-warnaserror` 零警告编译与全套测试通过后合入 |
| DevEco Code CLI + GLM-5.3 模型 | 在团队明确的协议契约与限定文件范围内，辅助编写及维护 HarmonyOS 端 ArkTS / C++17 NAPI 代码初稿与中文注释 | 逐行审阅差异，经 `hvigorw assembleHap` 编译与 `HUAWEI nova 14 Ultra`（`MRT-AL10`）/ `HUAWEI Mate 60 Pro`（HarmonyOS `7.0.0`，软件版本 `7.0.0.111(SP10C00E111R5P3patch22)`）实体真机安装验收后合入 |
| Claude（Anthropic） | 前期基础仓库（`InkyBrella/hongchuang-link`，共 88 笔提交）中有 7 笔 `Co-Authored-By: Claude Fable 5.2` 共同署名缺陷修复提交（可在该仓库历史中追溯）；本仓库阶段用于多视角代码与文档审查 | 前期提交经构建与测试验证后随基础版本导入；评审意见由团队逐条核验源码、官方文档与实测结果，过滤误报后决定是否采纳，并对确认问题完成修复与回归验证 |

## 4. 可解释性承诺

- 仓库代码具备清晰的模块与接口注释（鸿蒙端与桌面应用层采用中文注释，部分 `.NET` 核心协议/媒体库沿用标准英文 XML 文档注释），遵循统一的编译、测试与安全审查标准。
- §1 所列各模块负责人均能完整、逐段讲解所负责模块的数据结构、锁序与状态机转换、操作系统调用语义及异常处理路径。
- 设计文档中的所有吞吐率、I/O 读写字节账本、崩溃快照检验计数与拥塞流控延迟曲线均附带可复现命令、环境参数、测量口径说明与对应原始记录。

---

本文档采用 [CC BY-SA 4.0](../LICENSE-docs) 许可协议授权。
