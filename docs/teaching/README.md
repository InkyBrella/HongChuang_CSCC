# 《鸿窗互联》操作系统综合教学实验平台

本目录基于 **鸿窗互联（HongChuang-Link）** 真实跨操作系统互联工程，提炼并设计了 **3 组面向本科高年级《操作系统》《计算机系统工程》与《操作系统安全》课程的可独立复现教学实验**。

> [!TIP]
> **零硬件门槛单机复现设计**：考虑到高校实验室未必为每位学生配备 HarmonyOS NEXT 实体手机，本工程内置了与真机 100% 协议兼容的 **`.NET 10` 虚拟手机参考客户端（`VirtualPhoneClient`）**、**确定性内存崩溃模拟文件系统（`CrashStateEnumerator`）** 与 **自动化基准套件（`HongChuangLink.Probe --run-benchmarks`）**。**全部三组实验的基础必做模块仅需单台安装 `.NET 10 SDK` 的电脑即可独立完成**；若配备 HarmonyOS NEXT 真机，可进一步选做真机硬件密钥（HUKS）、系统网络栈跨 CA 复用复现与 240fps 慢动作物理测延进阶模块。

---

## 1. 实验体系与操作系统知识点映射

| 实验编号与指导书 | 对应《操作系统》核心章节 | 核心观察现象与动手实践目标 | 建议学时 | 单机免真机可复现 |
| --- | --- | --- | :---: | :---: |
| **[实验一：页缓存、持久化屏障与断点续传崩溃状态枚举](lab1-durability-and-crash-consistency.md)** | 文件系统实现、内核页缓存（Page Cache）、崩溃一致性（Crash Consistency）、日志与原子重命名 | 区分“进程强杀”与“断电崩溃”；使用受 ALICE 启发的状态枚举器复现省去 `Flush(true)`、顺序反转与非原子覆写导致的数据损坏反例；量化刷盘间隔与吞吐率权衡 | 3 学时 | **是（100% 单机）** |
| **[实验二：跨系统信任建立、非对称持有证明与连接池隔离](lab2-trust-and-connection-pool.md)** | 操作系统安全机制、可信执行环境（TEE / TPM）、TLS 信道绑定、用户态网络栈连接池状态隔离 | 验证无公网 CA 下的 Commit-Reveal 6 位 SAS 与双向随机数挑战签名；通过服务端底层 TCP 计数器对比短连接与信任域会话池开销，剖析系统 HTTP 栈跨 CA 复用缺陷 | 3 学时 | **是（含真机选做）** |
| **[实验三：零冗余 I/O 账本、内核缓冲膨胀与接收端确认流控](lab3-bufferbloat-and-ack-flow-control.md)** | I/O 子系统与零冗余拷贝、无锁随机文件访问（`pread`）、套接字缓冲区膨胀（Bufferbloat）、跨流令牌桶调度 | 对比沙箱中转双写与同目录 `.part` 原子保存的磁盘读写放大倍数；在 2 Mbps 受限链路上复现无流控延迟雪崩，验证接收端 ACK 在途窗口与跨平面令牌桶对尾延迟的抑制 | 4 学时 | **是（含真机选做）** |

---

## 2. 实验环境快速准备（单台电脑 3 分钟就绪）

### 2.1 软件依赖
- 操作系统：Windows 11（22H2 及以上，支持全部 WinUI 3、Media Foundation、CNG/DPAPI 实验）或 Linux x64（如 Ubuntu 22.04/24.04，支持全部核心协议、崩溃枚举与虚拟手机流控实验）。
- 开发工具链：[`.NET SDK 10.0`](https://dotnet.microsoft.com/)。

### 2.2 编译与基线自检

在仓库根目录执行以下命令，确认工程零警告构建且 23 项自动化测试全部通过：

```powershell
# Windows PowerShell（编译全解决方案并运行全部 23 项 xUnit 测试）
dotnet build windows/HongChuangLink.slnx -c Release -warnaserror
dotnet test windows/HongChuangLink.Tests/HongChuangLink.Tests.csproj -c Release --no-build --logger "console;verbosity=normal"
```

若在无桌面环境的 Linux 实验机或容器中运行：

```bash
dotnet build windows/HongChuangLink.Tests/HongChuangLink.Tests.csproj -c Release -warnaserror
dotnet test windows/HongChuangLink.Tests/HongChuangLink.Tests.csproj -c Release --no-build --logger "console;verbosity=normal"
```

### 2.3 一键运行配套实验基准工具

```powershell
# 运行 5 轮完整实验基准并将原始 JSON 输出到临时实验目录
dotnet run --project windows/HongChuangLink.Probe/HongChuangLink.Probe.csproj -c Release -- --run-benchmarks --out ./lab-results --rounds 5
```

---

## 3. 建议评分量表（满分 100 分）

| 考核维度 | 分值 | 评分要点 |
| --- | :---: | --- |
| **实验复现与原始数据记录** | 35 分 | 独立跑通全部必做实验命令，如实提交命令行输出与生成的 `.json` 测量原始文件，记录本机软硬件环境参数 |
| **系统机制与源码对照分析** | 35 分 | 结合指导书指定的源码模块，准确解释操作系统底层调用（如 `FlushFileBuffers`、`MoveFileExW`、`RandomAccess.ReadAsync`、套接字发送缓冲）在实验对照组中产生差异的因果链条 |
| **参数调优与拓展探究任务** | 20 分 | 完成各实验末尾的代码微调验证（如自定义检查点间隔、调整在途帧窗口大小或跨平面令牌桶速率）并给出定量对比表 |
| **思考题作答严谨性** | 10 分 | 概念清晰，无混淆“进程崩溃”与“内核掉电”、“吞吐率”与“排队延迟”、“加密传输”与“端点身份认证”等常见误区 |

---

本教学实验资料采用 [CC BY-SA 4.0](../../LICENSE-docs) 许可协议开放共享，欢迎高校操作系统相关课程自由采用与改编。
