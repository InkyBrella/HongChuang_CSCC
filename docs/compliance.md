# 参赛合规清单

依据《2026 全国大学生计算机系统能力大赛操作系统设计赛华东区域赛技术方案》。赛道：**鸿蒙操作系统专项赛 · 方向（2）基于鸿蒙操作系统开发用户级应用程序**。

状态一栏已对齐最新 `main` 代码、构建验收与文档基线；团队实名分工、基础版本归属、演示视频链接与应用图标来源均已填实。

## 1. 队伍与项目信息

技术方案四.1 要求官方 GitLab 项目名为“选题方向-自定义名称”，项目描述与 `README.md` 须包含下列信息：

| 项 | 内容 |
| --- | --- |
| 高校名称 | 中国海洋大学 |
| 队伍 ID | `T2026104239913926` |
| 队伍名 | 星布谷地队 |
| 所选赛题（官网发布的题目名称） | 2026年操作系统设计赛-华东区域赛-鸿蒙专项 |
| 选题方向 | 鸿蒙操作系统专项赛 · 方向（2）基于鸿蒙操作系统开发用户级应用程序 |
| 项目名称 | 鸿窗互联（HongChuang-Link） |
| 官方希冀 GitLab 仓库（仅限 HTTPS） | `https://gitlab.eduxiji.net/T2026104239913926/project3331748-429993.git` |

## 2. 技术方案条款逐条对照

| 条款 | 赛事要求 | 本仓库落实方式 | 当前状态 |
| --- | --- | --- | --- |
| 一.1 | 在官网发布的题目中选择赛题 | 已确认赛题 `2026年操作系统设计赛-华东区域赛-鸿蒙专项`，写入上表、[README.md](../README.md) 与 [docs/design-document.md](design-document.md) 首页 | **✅ 已完成** |
| 一.2 | 复制的非本队代码和文档在原位置标明来源，并在设计文档和 PPT 中总体说明 | 依赖与测试资源统一登记于 [THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md)（含应用图标来源说明）；设计文档第 13 章专设章节说明 | **✅ 已完成** |
| 一.3 | 基于已有作品的，首次提交标明基础版本，并在设计文档和答辩 PPT 单独章节说明增量 | [docs/base-version.md](base-version.md) 与设计文档第 12 章完整披露基础版本演进脉络与本赛事全新增量模块 | **✅ 已完成** |
| 一.4 | 源代码遵循开源协议；文档遵循 CC-BY-SA 4.0 | 根目录 [LICENSE](../LICENSE)（Apache-2.0）、[LICENSE-docs](../LICENSE-docs)（CC BY-SA 4.0）、[NOTICE](../NOTICE) | **✅ 已完成** |
| 三.3 | 完整工程文件：带注释的源代码、辅助编译和搭建环境的文件 | `harmonyos/` 与 `windows/` 双端全量模块均具备规范的架构与接口注释（鸿蒙端与应用层采用中文注释，部分 `.NET` 核心协议/媒体/存储模块采用标准英文 XML 文档注释）；[README.md](../README.md) 提供完整构建与复现命令 | **✅ 已完成** |
| 三.3 | 设计文档：设计框架和开发流程、实现重点与创新点、功能与性能测试 | [docs/design-document.md](design-document.md)（完整 14 章终稿，含诚实市场对比、STRIDE 分析、源码详解、E1–E11 实测表与图表），并在 `README.md` 顶部提供醒目链接 | **✅ 已完成** |
| 三.3 | 过程性资料：阶段文档、开发历史、线上仓库提交记录 | `.github/workflows/ci.yml`（Linux + Windows 全解决方案自动化双流水线）、`.gitlab-ci.yml`（供具备 Docker Runner 的 GitLab 环境复用；希冀平台未开启 Runner 时以 GitHub Actions 双平台流水线与本地实测为准）、`docs/spikes/`、`docs/findings/`、`docs/benchmarks/`、`docs/teaching/` 及线性阶段提交历史 | **✅ 已完成** |
| 三.3 | 演示视频上传至百度网盘，在设计文档和项目仓库 `README.md` 内双处做链接 | 已在 [README.md](../README.md)（顶部与第 5 节）和 [docs/design-document.md](design-document.md) 首页双处填入百度网盘链接与提取码（PR #7，已通过浏览器无痕窗口验证可正常访问） | **✅ 已完成** |
| 四.1 / 四.2 | 在赛事平台自动创建的 GitLab 项目内使用 HTTPS 推送，提交纯仓库地址 | 已绑定官方希冀 GitLab HTTPS 远端 `gitlab`（不使用 SSH，提交网址不带多余后缀） | **✅ 已绑定远端** |
| 补充规范 | AI 辅助工具使用声明 | [docs/ai-usage.md](ai-usage.md) 如实披露团队实名分工与人工职责边界、代表性人机交互与审查修正记录、本地预检与双平台 CI 校验及 AI 辅助工具链（含前期 `hongchuang-link` 7 笔 Claude 共同署名提交） | **✅ 已完成** |

## 3. 功能界面外壳清零台账（100% 清零）

仓库已移除所有演示占位开关及死分支，全部核心功能入口均为真实端到端实现：

| 位置 | 当前状态 | 完成阶段 |
| --- | --- | --- |
| HarmonyOS 发送确认页、系统分享桥接及 Windows 双向文本/链接消息页 | **✅ 已清零**：完整支持 `POST /v1/messages` 64 KiB 幂等投递、首选项离线待发队列、电脑→手机离线重挂与 `serverEpoch` 字节分页补拉、系统分享 `ohos.want.action.sendData` | 阶段 P3 & P4.5 |
| HarmonyOS 共享屏幕页及 Windows 独立实时投屏窗口 | **✅ 已清零**：完整支持 `libhcl_screen.so` 原生无声采集 + 硬件 TSVC H.264 编码、横竖屏自适应与黑边剥离、接收端 `screen.ack` 0–3 级拥塞流控、隐私窗口遮罩、Windows 流式 Media Foundation 解码 + SSE2 SIMD `NV12→BGRA` 呈现与毫秒电子秒表 | 阶段 P4 & P4.5 |
| 单向无线触控板 / PPT 翻页遥控与手机电量同步 | **✅ 已清零**：复用 `WSS /v1/control` 实现 `batteryInfo` 纯内存电量同步、严格白名单与限流（`left_up` 豁免）、`Win32RemoteInputInjector`（默认关闭、遵守 UIPI、急停与 `ReleaseHeldInputs()`）、柔红玻璃警示条及鸿蒙 `RemoteControlView` 触控板与 3D 滚轮 | V0.2.0 |
| 多文件/文件夹无压缩打包与跨端系统生态集成 | **✅ 已清零**：`SharePackageBuilder` 无压缩 ZIP 打包与 24h 孤儿包清理、Windows 第 7 工程 `HongChuangLink.ShellExt`（`HKCU` 免管理员右键菜单 + 仅当前用户命名管道）、纯 Win32 托盘与 `--minimized` 自启、HarmonyOS API 26 光感玻璃材质、系统多文件分享（`maxFileSupported: 50`）、`cameraPicker` 免权限拍照直传、4 枚 App 同款桌面快捷图标、2×2 FormKit 四态万能卡片与 `HapticsService` 独立开关触感；并完成双端 `0.2.0` 版本收口、右键扩展清理前文件锁探测、窄窗 DPI 最小尺寸 `720×540` 与去默认星号、多文件分别发送队列序号与自动连收、可选 `multiDeviceConnection` 后台待命与 `LEVEL_HIGH` 顶部横幅通知 | V0.2.0 |

## 4. 最终提交前人工核查清单

- [x] `docs/base-version.md`、`docs/ai-usage.md`、`THIRD-PARTY-NOTICES.md`、`README.md` 与 `docs/design-document.md` 中团队实名分工、基础版本归属、应用图标来源（Gemini 生成）及百度网盘视频链接已全部填实，全仓已无残留待填标记。
- [x] 双端源码版本均已统一升至 **`0.2.0`**（HarmonyOS `versionName 0.2.0` / `versionCode 2000000`，Windows `Version 0.2.0`）；全套 **102 项**标准 `xUnit` 测试（`dotnet test`；原 29 项 + 电量同步 4 项 + 遥控协议 60 项 + 无压缩打包 9 项）、Windows **7 工程**（含 `HongChuangLink.ShellExt`）Release `-warnaserror` 零警告编译及最新 HarmonyOS API 26 `hvigorw assembleHap` 编译均已通过；除 Inno Setup 6 脚本 `windows/installer/HongChuangLink.iss` 因工具 Unicode 约定保留 UTF-8 BOM 外，其余全部受控文件无 UTF-8 BOM。
- [x] 实验 E1、E2、E4、E5、E7、E8、E10、E11 多轮自动化原始 JSON、E3 确定性崩溃快照检验原始 JSON、真机采样 JSON（`p2-*`）与 E9 真机 8 步矩阵实录及 3 份可单机复现的操作系统教学实验指导书（含一键校验脚本 `verify-labs.ps1`）已完整归档；演示视频采用 `1080p · 239.76 fps`（约 `240fps`）录制并上传百度网盘，E6 慢动作双屏秒表抽帧读数已回填至基准报告与设计文档。
- [x] 已执行 `git push gitlab main`（使用 HTTPS 凭据）推送至希冀官方 GitLab，并已通过无痕窗口确认百度网盘演示视频链接可正常打开；提交平台仅填写纯仓库地址（勿加末尾斜杠或多余字符）。

---

本文档采用 [CC BY-SA 4.0](../LICENSE-docs) 许可协议授权。
