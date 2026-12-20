# AI 辅助工具使用声明

本项目在架构评审、代码重构、集成测试扩充、代码注释完善与文档整理过程中使用了 AI 辅助编程工具。本文件遵循诚实透明原则，如实披露所使用的工具、辅助环节以及团队人工设计与质量把关机制。

标“【待填】”的实名分工内容请团队成员对照赛事章程与实际成员姓名填写。

## 1. 使用的 AI 辅助工具清单

| 工具 / 模型 | 辅助使用的开发环节 | 产出物的审查与验证方式 |
| --- | --- | --- |
| Codex（OpenAI） | 前期 Windows Kestrel 宿主骨架、M0 界面原型与反向分享后端初稿 | 人工代码走查 + `.NET 10` Release 零警告编译 + 集成测试验证 |
| Gemini（Google） | 多轮迭代架构协调、前后端契约对齐审查、安全与并发缺陷整改实现、xUnit 测试套件与教学实验文档整理 | 逐批次审查 `git diff`、锁序与异常边界核查、26 项 `xUnit` 自动化测试与真机联调复核 |
| OpenCode + DeepSeek 模型 | 前期阶段按明确协议契约与限定文件范围辅助生成部分 Windows 端模块代码 | 模块负责人逐行审阅差异，经 `.NET 10` Release `-warnaserror` 零警告编译与全套测试通过后合入 |
| DevEco Code CLI + GLM-5.3 模型 | 按明确协议契约与限定文件范围辅助生成及维护 HarmonyOS 端 ArkTS / C++17 NAPI 代码与中文注释 | 逐行审阅差异，经 `hvigorw assembleHap` 编译与 `HUAWEI nova 14 Ultra` / `HUAWEI Mate 60 Pro`（HarmonyOS `7.0.0`，软件版本 `7.0.0.111(SP10C00E111R5P3patch22)`）实体真机安装验收通过后合入 |
| Claude（Anthropic） | **前期基础仓库（`InkyBrella/hongchuang-link`）**：经核验 `main` 分支（共 88 笔提交）中有 **7 笔**带 `Co-Authored-By: Claude Fable 5.2` 共同署名的缺陷修复提交（`2026-12-09 UTC` / `12-10 +08:00`：`53224d8`、`a9be6e2`、`794b605`、`f6fac97`、`b0cde82`、`14a5b24`、`7c618f7`，涵盖证书热续期、配对来源限频、重连重叠保活、单设备自撤销、不可读文件保留、免冗余写设备表、非 Windows 保护拷贝）。**本比赛仓库（`HongChuang_CSCC`）**：多视角静态代码与文档对抗评审（安全边界、并发竞态、基准方法学、文档代码一致性核对） | 前期提交均经构建与测试验证后随基础版本导入；评审意见由团队逐条回到源码、官方文档与实测脚本核验真伪，过滤误报并对确认问题实施修复与回归闭环 |
| GitHub Copilot 编程代理 | 针对 `HongChuang_CSCC` 的 Linux 锁序压力测试 CI 故障，曾先后发起 **PR #1、PR #2、PR #3**（分支 `copilot/fix-linux-core-and-protocol-tests*`） | **均已关闭、未合入主干**（未进入最终交付代码；远端残留空规划分支仅作历史记录） |

## 2. 团队开发与人工把关工作流

1. **契约先行与单向线性合入**：所有跨端功能均先在 `protocol/` 目录明确定义帧格式、状态转换、错误码与跨端共享测试向量（`protocol/test-vectors/auth-and-sas-v1.json`），前后端在隔离工作树中解耦开发，经独立构建验证后严格按单向线性历史变基合入 `main`。
2. **自动化编译与测试校验流**：每次推送与 PR 均触发 GitHub Actions `ubuntu-latest` + `windows-latest` 双平台自动化 CI（单作业设 15 分钟超时保护，并自动执行编码校验）；团队在提交前执行本地核查流，确保通过 `git diff --cached --check` 空白与编码校验（除 `windows/installer/HongChuangLink.iss` 因 Inno Setup 6 Unicode 脚本约定保留 UTF-8 BOM 外，其余全部受控文件零 UTF-8 BOM）、Windows 全解决方案（含 WinUI 3 与 Media Foundation）`.NET 10` Release `-warnaserror` 零警告构建、**标准 `xUnit` 自动化测试（`dotnet test`）**以及 HarmonyOS `hvigorw assembleHap` 编译验证（注：开发仓库未在 GitHub 远端开启服务端强制分支保护锁定，质量把关由本地预检脚本与 CI 构建报告人工复核落实）。
3. **真机与物理主机实测铁律**：涉及鸿蒙系统特性（TLS 1.3 握手、跨 CA 连接复用、`HUKS` TEE 硬件密钥、`AssetStoreKit`、`DocumentPickerMode.DOWNLOAD`、`PasteButton`、原生屏幕采集硬编与后台长时任务）以及 E1–E11 全部性能、崩溃枚举与延迟数据，100% 由实体手机（`MRT-AL10`）与 Windows 11 物理主机运行编译产物实测生成（可单机复现项均归档原始 JSON，真机 E9 实录与 E6 瞬时 HUD 读数亦如实标明测量口径）；**严禁使用 AI 工具生成或估算任何实验数据**。

## 3. 人工核心职责与模块负责人

【待填：请按团队成员实际分工填写成员真实姓名】

| 职责 / 模块 | 负责人 | 核心把关内容 |
| --- | --- | --- |
| 赛题立项、总体架构与安全威胁模型 | 【待填】 | 三平面协议栈划分、STRIDE 建模、带外配对安全窗口熔断与硬件信任根决策 |
| HarmonyOS 客户端（发现、配对认证、传输与系统集成） | 【待填】 | ArkTS 状态机、HUKS / Asset 安全存储、`TrustedDeviceSession` 隔离池、直写原子保存与统一多模式长时任务 |
| HarmonyOS 原生媒体模块（屏幕采集与硬件编码） | 【待填】 | C++17 NAPI、`AVScreenCapture → Surface → AVCodec` TSVC 硬编、横竖屏自适应与接收端 ACK 拥塞状态机 |
| Windows 宿主服务、存储崩溃一致性与流式解码桌面端 | 【待填】 | Kestrel TLS 1.3 宿主、单向锁序、`UploadStore` 写透屏障与崩溃状态枚举器、Media Foundation + SSE2 SIMD 解码呈现 |
| 实验测量、操作系统教学实验包与设计文档 | 【待填】 | E1–E11 5 轮基准采集、真机网络栈跨 CA 复用实证、3 份 OS 教学实验独立复现检验 |

## 4. 质量与可解释性承诺

- 仓库中所有代码均具备清晰的模块与接口注释（鸿蒙端与桌面应用层采用中文注释，部分 `.NET` 核心协议/媒体库沿用标准英文 XML 文档注释），遵循统一的编译、测试与安全审计标准。
- 上表所列各模块负责人均能完整、逐段讲解所负责模块的数据结构、锁序与状态机转换、操作系统调用语义及异常处理路径。
- 设计文档中的所有吞吐率、I/O 读写字节账本、崩溃状态枚举计数与拥塞流控延迟曲线均附带可复现命令、环境参数、测量口径说明与对应原始记录。

---

本文档采用 [CC BY-SA 4.0](../LICENSE-docs) 许可协议授权。
