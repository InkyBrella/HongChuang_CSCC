# 实验一：操作系统页缓存、持久化屏障与断点续传崩溃快照检验

- **建议学时**：3 学时
- **前置知识**：虚拟文件系统（VFS）、内核页缓存（Page Cache）与脏页回写、目录项（dentry / MFT）原子更新
- **硬件要求**：单台安装 `.NET 10 SDK` 的 Windows 11 或 Linux 计算机（无需实体手机即可 100% 独立完成）

---

## 1. 实验目的

1. **辨析两类截然不同的“崩溃”**：理解为什么“应用程序被 `kill -9` 强杀”时写入 `FileStream` 的数据通常不会丢失，而“操作系统内核崩溃或整机断电”时未显式刷盘的数据与元数据会发生乱序落盘与半截撕裂（Torn Write）。
2. **掌握断点续传存储引擎的持久化不变式**：通过剖析 `UploadStore` 源码，掌握“**写入 `data.part` 分块 → `Flush(flushToDisk: true)` 数据刷盘屏障 → 写透临时元数据 `.tmp` → 同卷写透原子替换 `meta.json`**”的严格顺序协议。
3. **体验系统级崩溃一致性枚举验证思想**：借鉴 OSDI'14 经典论文 *ALICE: Application-Level Intelligent Crash Explorer* 的核心思想，运行 `CrashStateEnumerator` 枚举断电瞬间未跨越持久化屏障的四类典型刷页重排与 4 KiB / 半截撕裂快照，亲手复现并定位三种典型文件系统持久化缺陷。
4. **量化持久化安全性与 I/O 吞吐率的工程权衡**：测量不同检查点刷盘间隔（`commitIntervalChunks = 1, 4, 8, 16`）下的系统调用次数与吞吐率变化。

---

## 2. 核心操作系统原理

在大文件断点续传协议中，服务端同时维护两份磁盘状态：
- **数据文件 `data.part`**：存放客户端已上传的文件字节流；
- **元数据文件 `meta.json`**：记录服务端向客户端承诺“已安全落盘、断电后无需重传”的字节偏移 `committedOffset`。

系统在任意时刻断电重启后，必须满足以下**崩溃一致性不变式（Crash-Consistency Invariants）**：

$$\forall \text{ crash state } S:\quad 0 \le \text{meta.committedOffset} \le \text{ValidDurablePrefix}(\text{data.part})$$

且一旦服务端在网络上向客户端返回 `200 OK (nextOffset = K)` 或 `complete` 成功，重启后恢复出的持久状态绝不允许回退到小于已确认检查点的位置，收件箱最终交付文件的 SHA-256 必须与源文件 100% 一致。

```mermaid
flowchart LR
    A["1. 锁外接收分块并校验 X-Chunk-Sha256"] --> B["2. 写入 data.part (进入 OS 页缓存)"]
    B --> C{"达到检查点间隔或文件末尾?"}
    C -- 否 --> D["仅推进内存偏移，减少高频磁盘同步"]
    C -- 是 --> E["3. 数据持久化屏障: ActiveStream.FlushToDiskAsync()"]
    E --> F["4. 写透临时文件: WriteThrough(meta.json.tmp)"]
    F --> G["5. 原子目录项替换: MoveFileExW(MOVEFILE_WRITE_THROUGH)"]
```

若开发者违反上述顺序，在真实操作系统存储栈中将引发三类经典灾难：
1. **省去数据刷盘（`OmitDataFlushBeforeMeta`）**：`data.part` 脏页仍滞留在内核页缓存，而体积很小的 `meta.json` 先被磁盘控制器刷入非易失介质。断电重启后，`meta.json` 声称前 `1 MiB` 已落盘，但 `data.part` 对应区间实为全零或旧垃圾数据，导致最终拼出的文件静默损坏！
2. **先写元数据后写数据（`PersistMetaBeforeDataWrite`）**：在数据尚未写完前提前持久化偏移，断电窗口内必然出现 `committedOffset > ValidData`。
3. **原地非原子覆写元数据（`InPlaceNonAtomicMetaWrite`）**：直接 `File.WriteAllText("meta.json")` 会先截断旧文件再覆写新内容；若在截断后或仅写出前半截字节（模拟器以 `bytes[..(bytes.Length / 2)]` 建模非原子截断撕裂）时断电，`meta.json` 变成残缺 JSON，导致此前已确认持久化的数 GiB 上传进度全部丢失！

---

## 3. 关联源码导读

实验前请阅读以下三个核心源码文件：
- [StorageFileSystem.cs](../../windows/HongChuangLink.Host/StorageFileSystem.cs)：定义 `IStorageFileSystem` 与 `IStorageWriteStream`，将常规缓冲写与跨越持久化屏障的物理落盘解耦。
- [UploadStore.cs](../../windows/HongChuangLink.Host/UploadStore.cs)：重点阅读 `PutChunkAsync` 中的检查点刷盘屏障、`Persist` 中的 `.tmp` + 原子替换、以及 `Recover()` 启动恢复状态机。
- [CrashStateEnumerator.cs](../../windows/HongChuangLink.Host/CrashStateEnumerator.cs)：重点阅读 `SimulatedCrashFileSystem` 如何按持久化屏障（Barrier）记录未刷盘写操作、基于四类典型刷页重排快照（含首 4 KiB 页头撕裂常量 `CrashHeadBytes = 4096` 与非原子对半截断）枚举潜在断电镜像，以及 `MutatingStorageFileSystem` 如何从外部注入三种违规反模式。

---

## 4. 实验步骤

### 任务一：运行崩溃快照检验器并对比三类反模式（必做）

在仓库根目录执行探针的 `--crash-enumerate` 模式：

```powershell
dotnet run --project windows/HongChuangLink.Probe/HongChuangLink.Probe.csproj -c Release -- --crash-enumerate --json ./lab1-crash.json
```

**观察与记录要求**：
1. 打开生成的 `lab1-crash.json`，填写下表：

| 存储实现模式 (`mutation`) | 提交间隔 1：检查状态数 / 违例数 | 提交间隔 2：检查状态数 / 违例数 | 首条违例原因摘要 (`sampleViolations[0]`) |
| --- | :---: | :---: | --- |
| `None`（生产标准实现） | | | |
| `OmitDataFlushBeforeMeta` | | | |
| `PersistMetaBeforeDataWrite` | | | |
| `InPlaceNonAtomicMetaWrite` | | | |

2. 对比 `OmitDataFlushBeforeMeta` 与 `InPlaceNonAtomicMetaWrite` 报出的 `sampleViolations` 文本，解释为什么前者表现为“元数据声明偏移超前于落盘数据”，而后者表现为“已持久确认的上传在崩溃后消失”。

### 任务二：量化刷盘检查点间隔（`commitIntervalChunks`）的吞吐权衡（必做）

每次调用 `FlushFileBuffers`（Windows）或 `fsync`（Linux）都会迫使操作系统阻塞等待 NVMe/SSD 控制器刷新易失性写缓存。运行全套基准命令采集不同检查点间隔在真实磁盘上的表现：

```powershell
dotnet run --project windows/HongChuangLink.Probe/HongChuangLink.Probe.csproj -c Release -- --run-benchmarks --out ./lab1-bench --rounds 5
```

打开 `./lab1-bench/p5-e2-commit-intervals-5rounds.json` 与 `./lab1-bench/p5-e11-powerloss-resume-5rounds.json`，分析：
1. 当 `commitIntervalChunks` 从 `1`（每 `1 MiB` 刷盘一次）增大到 `4`、`8`、`16` 时，单次 `16 MiB` 上传触发的 `dataStreamFlushesPerUpload` 和 `atomicMetaAndInboxMovesPerUpload` 分别下降了多少倍？平均吞吐率（`throughputMiBpsMean`）变化幅度如何？
2. 查看 `p5-e11-powerloss-resume-5rounds.json`（真实操作系统子进程强杀恢复实验，`crashInjectionMethod = os_process_kill_terminate_process_without_dispose`）：当独立子进程在 `commitIntervalChunks = 4` 下写完第 7 个 `1 MiB` 分块（`preRecoverPartBytesPerRound = 7,340,032 B`）、未到达第 8 块检查点即被父进程以 `Process.Kill` 强制终止时，重启后的 `Recover()` 将 `data.part` 截断并把续传偏移回退到了多少字节（`postRecoverPartBytesPerRound`）？这一回退是否违反崩溃一致性协议？最多需要重传多少数据？并说明为什么本实验验证的是**进程强杀后的未提交尾部回退**，而整机掉电刷页重排需要借助任务一的崩溃枚举器验证。

### 任务三：动手实验——修改代码制造缺陷并观察测试拦截（拓展 20 分）

1. 在本地工作区打开 [UploadStore.cs](../../windows/HongChuangLink.Host/UploadStore.cs)，找到 `PutChunkAsync` 中触发刷盘的 `await record.ActiveStream.FlushToDiskAsync(cancellationToken);` 一行，尝试将其临时注释掉。
2. 运行存储与崩溃枚举单元测试：
   ```powershell
   dotnet test windows/HongChuangLink.Tests/HongChuangLink.Tests.csproj -c Release --filter "FullyQualifiedName~P2StorageAndCrashTests"
   ```
3. 观察测试套件如何在毫秒级时间内无需真实拔电源即精准捕获该持久化漏洞！**实验记录完成后请务必使用 `git checkout -- windows/HongChuangLink.Host/UploadStore.cs` 恢复代码。**
4. **进阶编码选做（Linux / POSIX `dir_fd` 对比）**：查阅 [StorageFileSystem.cs](../../windows/HongChuangLink.Host/StorageFileSystem.cs) 中非 Windows 路径的 `File.Move(source, destination, overwrite: true)`，思考若在 `SimulatedCrashFileSystem` 中增加“未对父目录执行 `fsync(dir_fd)` 导致 `rename` 掉电回滚”的故障模式，应如何校验恢复不变式？

---

## 5. 思考题

1. 为什么在单台机器上用“任务管理器结束进程”或 `kill -9` 测试文件上传服务端时，即便代码中完全不写 `Flush(flushToDisk: true)`，重启服务端后往往也看不出文件损坏？这种测试方式漏掉了操作系统与硬件之间的哪一层状态？
2. 在 POSIX `ext4` / Linux 环境下，同目录 `rename("meta.json.tmp", "meta.json")` 保证了目录项指向切换的原子性，但如果重命名之后不对**父目录文件描述符**执行 `fsync(dir_fd)`，断电后可能发生什么？对比 Windows `MoveFileExW` 传入 `MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH` 标志的系统语义。
3. 在 [UploadStore.cs](../../windows/HongChuangLink.Host/UploadStore.cs) 中，`UploadStore.Recover()` 对已经处于 `completed` 状态的记录仅执行 `O(1)` 元数据检查（核验 `FinalName` 非空，零次读取收件箱目标文件），而不重读历史大文件重算 SHA-256。请解释这一设计在启动延迟与一致性语义之间的权衡：若收件箱内已交付的文件事后被用户手动移走或删除，仅校验 `FinalName` 非空会带来什么表现？
4. 若将 `commitIntervalChunks` 调大到 `64`（每 `64 MiB` 才持久化一次进度），在千兆有线局域网与 `20 Mbps` 弱网热点两种场景下分别会带来怎样的用户体验利弊？请设计一种基于“时间或字节双阈值”的自适应检查点策略。

---

本文档采用 [CC BY-SA 4.0](../../LICENSE-docs) 许可协议授权。
