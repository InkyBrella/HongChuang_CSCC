# 实验 E1–E11 全量实测基准与可复现验证报告

本报告汇总 **鸿窗互联（HongChuang-Link）** 在实体鸿蒙手机与 Windows 11 物理主机上的全部 11 组实验（E1–E11）实测数据。所有指标均由真实编译产物运行采集：可单机复现实验（E1、E2、E3、E4、E5、E7、E8、E10、E11）及真机采样（`p2-e1`/`p2-huks-probe`/`p2-key-tier`/`p2-trust-tier`）原始 JSON 归档于 [docs/benchmarks/data/](data/)，真机 E9 8 步矩阵脱敏对照摘要与负责任披露状态归档于 [docs/findings/trust-context-reuse.md](../findings/trust-context-reuse.md)，E6 含真机联调 HUD 瞬时采样读数与演示视频慢动作双屏秒表抽帧读数（`1080p · 239.76 fps`，`HUAWEI Mate 60 Pro`，`720×1280 @ 30fps` 档；`11` 点等间隔抽样 `P50 = 66 ms`、均值 `73.0 ms`、范围 `51–165 ms`，另有 `t ≈ 12.1 s` 短时抖动峰值 `198 ms`），**严禁任何手工杜撰或估算数字**。

---

## 1. 测试环境声明（严格区分物理主机与实体真机）

| 环境标识 | 硬件与操作系统配置 | 网络与测量通道 | 覆盖实验 |
| --- | --- | --- | --- |
| **环境 A**（实体手机 ↔ 物理电脑） | 手机 1：**HUAWEI nova 14 Ultra（`MRT-AL10`）**，HarmonyOS NEXT API 26（P1/P2/P5 实测时兼容 API 24，当前工程已升级至 API 26），`arm64-v8a`；手机 2：**HUAWEI Mate 60 Pro**，HarmonyOS `7.0.0`（`7.0.0.111`）；电脑：**Windows 11 家庭中文版 `10.0.22631`**，Intel Core i5-12500H（16 逻辑处理器），`.NET 10.0.16` | 同一 WLAN 局域网 TLS 1.3 直连（无代理）与受控对照实验环境 | **E1（真机组）、E6（真机硬编/投屏 HUD/后台保活与 240fps 慢动作双屏秒表标定）、E9（真机 8 步对照矩阵脱敏摘要）、硬件信任根（HUKS / TPM 2.0）** |
| **环境 B1（Windows 11 物理主机 · 基线批次）** | Windows 11 `10.0.22631` x64，Intel Core i5-12500H（16 逻辑处理器），NVMe SSD，`.NET 10.0.16`，真实 Kestrel TLS 1.3 宿主 + 协议全兼容 `VirtualPhoneClient` | 本机 TLS 1.3 环回与真实 NVMe 磁盘（**连续重复 5 轮**，报告均值、样本标准差与 P50/P95/P99 分位数） | **E1（5 轮方差组）、E2、E3、E5、E7、E10** |
| **环境 B2（Windows 11 物理主机 · 方法学重构批次）** | Windows 11 `10.0.26300` x64，32 逻辑处理器，NVMe SSD，`.NET 10.0.16`，真实 Kestrel TLS 1.3 宿主 + `LoopbackBottleneckProxy` + 独立子进程强杀 | 本机 TLS 1.3 环回、独立全双工 TCP 瓶颈代理与 OS `Process.Kill` 子进程终止（**连续重复 5 轮**） | **E4（动态校验计数）、E8（独立 TCP 瓶颈四组消融）、E11（真实子进程强杀恢复）** |

### 一键复现命令（环境 B 全自动 5 轮采集）

```powershell
dotnet build windows/HongChuangLink.slnx -c Release -warnaserror
dotnet run --project windows/HongChuangLink.Probe/HongChuangLink.Probe.csproj -c Release -- --run-benchmarks --out docs/benchmarks/data --rounds 5
```

---

## 2. 实验 E1：信任域隔离会话复用 vs 短连接开销

- **原始数据**：[p2-e1-session-reuse.json](data/p2-e1-session-reuse.json)（真机 WLAN）、[p5-e1-session-reuse-5rounds.json](data/p5-e1-session-reuse-5rounds.json)（5 轮 × 20 次 = 100 样本）
- **方法**：对比每次新建 TLS 1.3 连接（V1，`Connection: close`）与按 `(address, port, pin, caDer)` 四元组隔离池化复用（V2），由服务端 TLS 层前挂载的 `ProbeConnectionTracker` 精确统计底层真实 TCP 握手增量。

| 测试环境与模式 | 轮数 × 每轮请求 | 每轮新建 TCP 连接增量 | 跨轮均值 ± 标准差 | P50 延迟 | P95 延迟 | P99 延迟 |
| --- | :---: | :---: | :---: | :---: | :---: | :---: |
| **真机 WLAN · V1 短连接** | 1 × 20 | `21`（含读统计连接） | `116.55 ms` | `110.00 ms` | `174.00 ms` | `186.00 ms` (Max) |
| **真机 WLAN · V2 会话复用** | 1 × 20 | **`0`** | **`38.50 ms`** | **`33.00 ms`** | **`62.00 ms`** | `78.00 ms` (Max) |
| **物理主机 · V1 短连接** | 5 × 20 (`n=100`) | 每轮恒为 `20` | `11.973 ± 0.453 ms` | `11.587 ms` | `14.196 ms` | `17.014 ms` |
| **物理主机 · V2 会话复用** | 5 × 20 (`n=100`) | 每轮恒为 **`0`** | **`0.306 ± 0.050 ms`** | **`0.295 ms`** | **`0.462 ms`** | **`0.496 ms`** |

- **结论**：信任域会话池在完全消除跨 CA 连接污染（见 E9）的前提下，真机 WLAN 请求平均延迟下降 **67.0%**，本机剥离无线空口抖动后的纯协议栈开销从 `11.973 ms` 降至 `0.306 ms`（加速 **39.1 倍**），证明大文件 `1 MiB` 分块传输中消除了数百次冗余的椭圆曲线 ECDHE 与 X.509 链验证开销。

---

## 3. 实验 E2：上传检查点刷盘间隔（`commitIntervalChunks`）吞吐权衡

- **原始数据**：[p5-e2-commit-intervals-5rounds.json](data/p5-e2-commit-intervals-5rounds.json)
- **方法**：在 Windows 11 物理 NVMe 卷上通过 `UploadStore` 上传 `16 MiB`（16 × 1 MiB）载荷，使用 `CountingStorageFileSystem` 记录真实 `Flush(flushToDisk: true)` 次数与 `MoveFileExW(MOVEFILE_WRITE_THROUGH)` 原子替换次数，每档重复 5 轮。

| `commitIntervalChunks` | 单次上传数据流 `Flush(true)` 次数 | 原子元数据/收件箱重命名次数 | 耗时均值 ± 标准差 | 有效落盘吞吐均值 ± 标准差 | 折合比特率均值 |
| :---: | :---: | :---: | :---: | :---: | :---: |
| `1`（每 `1 MiB` 刷盘） | 17 | 20 | `162.277 ± 12.237 ms` | `99.053 ± 7.567 MiB/s` | `830.92 Mbps` |
| `4`（每 `4 MiB` 刷盘） | 5 | 8 | `112.941 ± 5.865 ms` | `141.967 ± 7.212 MiB/s` | `1190.90 Mbps` |
| **`8`（生产持久化宿主默认值）** | **3** | **6** | **`109.991 ± 11.558 ms`** | **`146.894 ± 17.043 MiB/s`** | **`1232.23 Mbps`** |
| `16`（每 `16 MiB` 刷盘） | 2 | 5 | `104.834 ± 6.773 ms` | `153.136 ± 9.939 MiB/s` | `1284.60 Mbps` |

- **结论**：将检查点间隔从 `1` 提升至生产默认值 `8`（`8 MiB`）可削减 **82.4%** 的强制磁盘缓存刷新屏障调用，吞吐率提升 **48.3%**（达 `1232 Mbps`，已超过千兆无线局域网物理上限，不再成为传输瓶颈），同时将已向客户端返回 `HTTP 200` 确认但尚未到达下一检查点的最大断电重传窗口严格限制在 `≤ 7 MiB`（计入第 8 个在途写入分块则为 `≤ 8 MiB`）。

---

## 4. 实验 E3：持久化屏障崩溃快照检验

- **原始数据**：[p5-e3-crash-enumerate.json](data/p5-e3-crash-enumerate.json)
- **方法**：在确定性崩溃模拟文件系统（`SimulatedCrashFileSystem`）上执行跨分块上传（`2,109,497` 字节），面向四类典型未刷盘刷页重排快照、4 KiB 页头撕裂（`CrashHeadBytes = 4096`）、非原子对半截断、取消路径与二次恢复掉电进行代表性快照检验；故障变异通过外部 `MutatingStorageFileSystem` 装饰器注入，生产 `UploadStore` 零内嵌变异分支。

| 存储实现模式 | `interval = 1`（状态数 / 违例数） | `interval = 2`（状态数 / 违例数） | `interval = 8`（状态数 / 违例数） | 检出典型违例特征 |
| --- | :---: | :---: | :---: | --- |
| **`None`（生产标准实现）** | `41` / **`0`** | `36` / **`0`** | `29` / **`0`** | **全部 106 个崩溃状态 0 违例** |
| `OmitDataFlushBeforeMeta` | `53` / **43** | `45` / **33** | `31` / **18** | `metadata claims committed offset 1048576 before matching data landed` |
| `PersistMetaBeforeDataWrite` | `39` / **12** | `34` / **11** | `27` / **8** | `metadata claims committed offset ... before matching data landed` |
| `InPlaceNonAtomicMetaWrite` | `35` / **4** | `31` / **3** | `25` / **2** | `durably acknowledged upload disappeared after crash` |

---

## 5. 实验 E4：模拟客户端针对真实宿主的故障注入及协议自愈耗时

- **原始数据**：[p5-e4-fault-recovery-5rounds.json](data/p5-e4-fault-recovery-5rounds.json)（环境 B2，5 轮 × 4 项 = `20/20` 动态实测通过率 **100%**；*口径说明：`scope = simulated_client_fault_injection_against_real_kestrel_host`，由基准脚本模拟故障触发真实本地 Kestrel 宿主协议自愈，区别于真实无线空口丢包*）

| 故障注入场景 | 协议拦截状态码与自愈动作 | 5 轮均值 ± 标准差 | P50 耗时 | P95 耗时 | 实测通过数 |
| --- | --- | :---: | :---: | :---: | :---: |
| 分块传输单字节比特翻转 | `HTTP 422 chunk_integrity_check_failed`，偏移零前移，重传正确块完成整文件校验 | `68.542 ± 16.609 ms` | `58.055 ms` | `90.682 ms` | **5/5 (100%)** |
| 反向分享期间源文件被外部篡改 | `HTTP 410 offer_gone` 即时退役句柄并拒绝脏读 | `2.116 ± 2.525 ms` | `1.090 ms` | `5.566 ms` | **5/5 (100%)** |
| 同设备遗留孤儿上传冲突 | `HTTP 409` 返回 `activeUploadId`，客户端自动 `DELETE` 并重试建单 | `38.113 ± 3.208 ms` | `38.909 ms` | `41.425 ms` | **5/5 (100%)** |
| 宿主重启轮换 `serverEpoch`（内存纪元补拉查询*） | `ListUndeliveredOutbound()` 重挂未达消息后，核验新 `EventLogStore.QueryAfter` 纪元错配检测与零丢失补拉 | `0.257 ± 0.562 ms` | `0.007 ms` | `1.012 ms` | **5/5 (100%)** |

> *测量口径说明*：第 4 行 `0.257 ms`（P50 `0.007 ms`）在 `BenchmarkSuiteRunner.cs` 中仅计时新实例 `EventLogStore.QueryAfter` 两次内存事件队列查询耗时（验证纪元变更检出与全量补拉逻辑本身开销），不包含 Kestrel 进程冷重启与 HTTPS 往返时间；前三行均包含完整本地 TLS 1.3 HTTPS 往返与恢复动作。

---

## 6. 实验 E5：反向分享无锁并发读取吞吐与下载零冗余 I/O 账本

- **原始数据**：[p5-e5-share-and-io-5rounds.json](data/p5-e5-share-and-io-5rounds.json)

### 6.1 `ShareStore` 引用计数租约 + `RandomAccess.ReadAsync` 并发吞吐（32 MiB 载荷，5 轮）
- **单路顺序分块读取**：均值 **`993.093 ± 79.689 MiB/s`**（P50 `992.956 MiB/s`）；
- **4 路并发无锁分块读取**：聚合均值 **`3057.862 ± 1020.748 MiB/s`**（P50 **`3334.983 MiB/s`**，峰值 `4076.978 MiB/s`，相对单路取得 **3.08× ~ 3.36×** 多核聚合加速；*口径注：32 MiB 载荷高频重读命中操作系统页缓存，该数据反映页缓存叠加无共享偏移互斥的 `RandomAccess.ReadAsync` 多核并行读能力*）。

### 6.2 下载保存路径物理读写字节账本实测（16 MiB 文件 = `16,777,216` 字节）

> *测量口径说明*：本节账本由 `BenchmarkSuiteRunner.cs` 使用 `CountingStorageFileSystem` 在 Windows 宿主机上以受控路径脚本精确计量，用于对比“传统沙箱暂存拷贝”与“同目录 `.part` 直写 + 原子 `rename`”两类存储架构的理论与实际磁盘读写放大倍数（其中常规沙箱拷贝若省略落地后二次校验重读仍至少需 `2.0×写 + 2.0×读`；鸿蒙真机 `DownloadTask.ets` 全新下载路径满足 `1.0×写 + 0.0×读`，断点续传路径会按需回读一次已落盘前缀重建整文件增量哈希）。

| 下载落盘架构 | 累计物理写入字节 | 累计物理读取字节 | 写入放大倍数 | 读取放大倍数 |
| --- | ---: | ---: | :---: | :---: |
| 传统沙箱暂存 → 重读校验 → 跨目录拷贝 → 目标重读 | `33,554,432 B` | `50,331,648 B` | `2.0×` | `3.0×` |
| **本项目同目录 `.part` 直写 + 内存单遍增量哈希 + 原子 `rename`** | **`16,777,216 B`** | **`0 B`** | **`1.0×`** | **`0.0×`** |

---

## 7. 实验 E6 & E7：真机无声投屏硬编保活、分跳耗时分解与流式解码 SIMD 基准

- **原始数据**：[docs/spikes/p1-harmonyos-native-and-bg.md](../spikes/p1-harmonyos-native-and-bg.md)（真机 `MRT-AL10`）、真机联调 HUD 实测记录、[p5-e7-decode-simd-5rounds.json](data/p5-e7-decode-simd-5rounds.json)

### 7.1 真机 `MRT-AL10`（HarmonyOS API 26）原生采集与硬编实测（E6）
- **硬件编码器探测**：`OMX.hisi.video.encoder.avc`，`hardware: true`，**原生支持硬件时域分层 `VIDEO_ENCODER_TEMPORAL_SCALABILITY`（`tsvcSupported: true`）**。
- **退后台 20s+ 连续录屏保活**：结合 `BackgroundMode.AUDIO_RECORDING` 长时任务（内录缓冲回调内即刻丢弃、麦克风显式禁用），退回桌面连续滑动 20 秒以上零中断，稳定编码输出 `1,525` 帧（`26` 个 IDR 关键帧，总计 `23,725,105` 字节），Windows Media Foundation 解码首帧与后续帧均清晰无黑屏、无跨度撕裂。
- 真机 ↔ Windows 11 WLAN 实时投屏分跳耗时（桌面端 HUD 联调瞬时采样）：
  - **`720 × 1280 @ 30 fps` 档位**：采集→编码 Surface 直通零 CPU 像素拷贝，Windows 端 Media Foundation 解码 **`1.28 ms`**，`NV12→BGRA` 转换 **`1.59 ms`**，WinUI 位图呈现 **`6.32 ms`**（桌面端单帧解码+转换+呈现合计仅 **`9.19 ms`**，远低于 `33.33 ms` 帧周期预算）；
  - **`1088 × 1920 @ 30 fps` 高清档位**：稳态接收 **`31.4 fps`** / 呈现 **`31.4 fps`**，手机降级等级 `L0 正常`，在途未确认帧 `0`，Windows 端解码 **`4.03 ms`**，`NV12→BGRA` 转换 **`2.92 ms`**，呈现 **`9.84 ms`**（合计 **`16.79 ms`**，稳态满帧 30 fps）。
  - *测量口径说明*：上述分跳耗时采自联调稳态时 `ScreenShareWindow` HUD 瞬时观测读数（未导出原始逐帧 JSON）；另已通过手机内置**毫秒级电子秒表**在演示视频中完成 `1080p · 239.76 fps`（约 `240fps`，帧间隔 `4.17 ms`）慢动作双屏同框物理“玻璃到玻璃”延迟标定（`HUAWEI Mate 60 Pro`，`720×1280 @ 30 fps`，未导出独立原始 JSON）：`0–20 s` **11 点等间隔抽样**测得 **`P50 = 66 ms`**、均值 **`73.0 ms`**、范围 **`51–165 ms`**（代表性样本帧 `t ≈ 6.2 s`：手机 `94037 ms` − 电脑 `93973 ms` = `64 ms`）；另于 `t ≈ 12.1 s` 如实记录到一次网络/渲染短时抖动峰值 **`198 ms`**（`t = 12.4 s` 恢复至 `65 ms`）。

### 7.2 Windows 11 主机流式解码与 SSE2 SIMD `NV12→BGRA` 5 轮微秒基准（E7）

| 管线算子 | 总样本数 | 5 轮均值 ± 标准差 | P50 耗时 | P95 耗时 | P99 耗时 |
| --- | :---: | :---: | :---: | :---: | :---: |
| Media Foundation `StreamingH264Decoder`（64×64 基准帧） | `1,500` 帧 | `112.481 ± 21.360 μs` | **`103.0 μs`** (`0.10 ms`) | `156.05 μs` | `209.01 μs` |
| SSE2 SIMD `Nv12ToBgraConverter`（**`720 × 1280`**） | `500` 帧 | `2286.076 ± 831.189 μs` | **`1889.5 μs`** (`1.89 ms`) | `3934.10 μs` | `4688.47 μs` |
| SSE2 SIMD `Nv12ToBgraConverter`（**`1088 × 1920`**） | `500` 帧 | `5165.716 ± 1839.949 μs` | **`4349.5 μs`** (`4.35 ms`) | `8773.10 μs` | `9963.64 μs` |

---

## 8. 实验 E8：2 Mbps 独立 TCP 瓶颈代理下四组消融（无流控 vs 仅队列丢帧 vs 纯 ACK 窗口无丢帧 vs ACK 窗口 + TSVC 卸载）

- **原始数据**：[p5-e8-ack-congestion-5rounds.json](data/p5-e8-ack-congestion-5rounds.json)（环境 B2，2026-12-20 复测）
- **方法与四组消融说明**：驱动 G7 `VirtualPhoneClient` 以 `30 fps` 推送 `90` 帧高码率 H.264 视频流（由实际线级平均帧长 `14,568.267 B` 动态实测源码率 **`3.496 Mbps`**），经由独立于发送协程的全双工环回 TCP 瓶颈代理 [`LoopbackBottleneckProxy.cs`](../../windows/HongChuangLink.Probe/LoopbackBottleneckProxy.cs) 施加 **`2000 kbps`（2.0 Mbps）虚拟线路序列化时钟 + `15 ms` 单向传播延迟**（发送端自身不做任何人工睡眠），接收端为无头 `ScreenMediaHub`（收到二进制帧即回传 `screen.ack(decodeUs=0)`）。连续重复 5 轮对比四组配置：① **`withoutAckWindow`**（无应用层流控）、② **`queueDropOnly`**（无 ACK 窗口，仅开启本地 `queue.Count > 2` 丢非关键帧）、③ **`ackWindowOnly`**（开启 `W = 4` ACK 在途窗口，但关闭 TSVC 与队列主动丢帧，用于**分离“纯窗口背压”与“主动减载丢帧”各自贡献**）、④ **`withAckWindow`**（开启 `W = 4` ACK 窗口 + TSVC L1 非参考层与队列卸载）。

| 消融对照组 | P50 延迟（5 轮均值 ± 标准差） | P95 延迟（5 轮均值 ± 标准差） | 汇总 P99 延迟 | 最大延迟均值 | 峰值在途帧数（峰值 / 均值） | 丢帧率 / 有效帧率 / 均丢帧 |
| --- | :---: | :---: | :---: | :---: | :---: | :---: |
| **无流控基线（`withoutAckWindow`）** | `1205.022 ± 8.307 ms` | **`2208.424 ± 6.865 ms`** | `2308.249 ms` | `2323.669 ms` | **`40` / `40.0`** | `0%` / `30.0 fps` / `0` 帧 |
| **仅本地队列丢帧（`queueDropOnly`，无 ACK 窗口）** | `1202.186 ± 2.927 ms` | **`2213.213 ± 4.895 ms`** | `2307.340 ms` | `2320.941 ms` | **`40` / `40.0`** | `0%` / `30.0 fps` / `0` 帧 |
| **纯 ACK 窗口（`ackWindowOnly`, `W = 4`, 无丢帧）** | `1204.592 ± 4.611 ms` | **`2209.889 ± 4.943 ms`** | `2307.668 ms` | `2319.642 ms` | **`4` / `4.0`** | `0%` / `30.0 fps` / `0` 帧 |
| **ACK 窗口 + TSVC 卸载（`withAckWindow`, `W = 4`）** | **`165.498 ± 7.147 ms`** (-86.3%) | **`189.259 ± 8.767 ms`** (**-91.4%**) | **`203.694 ms`** | **`199.216 ms`** | **`4` / `4.0`** | **`41.111%` / `17.667 fps` / `37.0` 帧**（全为 TSVC L1） |

![实验 E8：2 Mbps 独立 TCP 瓶颈代理下四组消融逐帧确认延迟轨迹（第 1 轮原始样本）](e8-bufferbloat-curve.svg)

- **诚实结论与代价剖析**：当源码率（`3.496 Mbps`）持续高于瓶颈带宽（`2.0 Mbps`）时，四组对照清晰揭示了两项独立机制缺一不可的物理规律：
  1. **`queueDropOnly` 失效**：缺少接收端 ACK 背压时，帧会瞬间排入下游 TCP 缓冲，本地队列无积压可丢（峰值在途 `40` 帧，丢弃 `0` 帧，P95 `2213.213 ms`）；
  2. **`ackWindowOnly` 仅搬移队列**：单纯限制网络在途 `W = 4` 成功将内核/代理侧在途帧压制在 **`4` 帧**，但不减载时多余帧只是从内核 TCP 缓冲区转移到用户态发送队列中排队，端到端确认延迟依然线性增长（P95 `2209.889 ms`）；
  3. **只有 `ACK 窗口背压 + TSVC 非参考层主动减载` 协同**（`withAckWindow`），才能把下游拥塞真实反馈给应用层并在入网前合法卸载 **`37.0 / 90` 帧（`41.111%`）** TSVC L1 增强层帧（有效发送率从 `3.496 Mbps` 降至 `2.059 Mbps`、有效帧率 **`17.667 fps`**，L0 参考链 100% 完整），从而将 5 轮平均 P95 确认延迟压降至 **`189.259 ms`**（较无流控削减 **91.4%**，第 1 轮 #53 末帧 `170.624 ms`、峰值 `201.522 ms`）。

---

## 9. 实验 E9：HarmonyOS 网络模块跨自定义 CA 连接复用防御与负责任披露

- **脱敏披露记录**：详见专项说明 [docs/findings/trust-context-reuse.md](../findings/trust-context-reuse.md)（已通过华为安全奖励计划负责任披露并获正式受理，脱敏编号 **`HWSA26-06201****`**，当前处于厂商确认阶段；按负责任披露原则已移除上游行号与可利用复现命令）。
- **核心发现摘要**：真机对照证实 `@kit.NetworkKit` 的 `http` 模块在切换无关根证书 `CA_B` 乃至附加 `Connection: close` 时仍可能命中既有连接池跳过对新证书的完整校验；项目生产路径已全面改用按 `(address, port, pin, caDer)` 完整信任域隔离的 `@kit.RemoteCommunicationKit` `rcp.Session`（`TrustedDeviceSession`），会话内保持连接复用且跨信任域切换 100% 触发 `1007900035 SSL connect error` 拦截。

---

## 10. 实验 E10：活跃投屏期间并发大文件传输的跨平面令牌桶调度

- **原始数据**：[p5-e10-cross-plane-limiter-5rounds.json](data/p5-e10-cross-plane-limiter-5rounds.json)
- **方法**：在 `VirtualPhoneClient` 持续进行 30fps 投屏会话（`/v1/media/screen`）的同时，数据平面并发拉取 `16 MiB` 反向分享文件（`/v1/offers/{id}/chunks/{offset}`），对比 `TransferTrafficLimiter` 关闭与开启（配置持续速率 `8 MiB/s ≈ 67.11 Mbps` + `2 MiB` 初始突发桶）5 轮表现。

| 跨平面限流器状态 | 并发数据面吞吐均值 ± 标准差 | 数据面 P50 速率 | 并发期间媒体帧确认 P95 延迟 |
| --- | :---: | :---: | :---: |
| 关闭跨平面限流（`enabled = false`） | `1735.400 ± 290.756 Mbps` | `1842.461 Mbps` | `16.797 ± 0.091 ms` |
| **开启跨平面令牌桶（`8 MiB/s` 自动激活）** | **`76.200 ± 0.310 Mbps`** | **`76.393 Mbps`** | **`16.730 ± 0.074 ms`** |

- **结论与测量口径说明**：一旦媒体中枢登记活跃投屏会话（`ActiveScreenSessions > 0`），`TransferTrafficLimiter` 自动将数据平面吞吐极其稳定地整形在 **`76.20 ± 0.31 Mbps`**（与 `2 MiB` 初始桶 + `8 MiB/s` 持续补充速率的理论值 `76.7 Mbps` 误差 `< 0.7%`），投屏会话结束后自动解除限速恢复全速传输。需要说明的是，由于 `127.0.0.1` 环回链路物理带宽远超 `1.7 Gbps`，关闭限流时环回本身并未产生空口拥塞（两组媒体帧 P95 `16.80 ms` vs `16.73 ms` 均反映 Windows 默认时钟滴答粒度下发送端帧周期异步调度与唤醒开销），因此本实验聚焦定量验证跨平面令牌桶的**自动联动与精准限速精度**，无线空口拥塞改善需在受限真实 Wi-Fi 环境下另行度量。

---

## 11. 实验 E11：上传中途真实操作系统子进程强杀（`Process.Kill`）恢复耗时与检查点续传对账

- **原始数据**：[p5-e11-powerloss-resume-5rounds.json](data/p5-e11-powerloss-resume-5rounds.json)（环境 B2，`crashInjectionMethod = os_process_kill_terminate_process_without_dispose`）
- **方法**：每轮派生真实独立子进程（`HongChuangLink.Probe --e11-crash-worker`），配置 `commitIntervalChunks = 4`，向 `12 MiB` 文件上传至第 7 个 `1 MiB` 分块（第 4 块已提交 `4,194,304 B` 检查点，第 5..7 块已写入 `data.part` 使其达到 `7,340,032 B` = `7 MiB` 但尚未到达第 8 块检查点）并在保持句柄打开、绝不执行 `Dispose()` 的状态下，由父进程直接调用操作系统 **`Process.Kill(entireProcessTree: true)`** 强杀子进程（5 轮被强杀子进程 PID 均记录入库）。父进程断言 `Recover()` 前 `data.part` 确为 `7,340,032 B`，随后启动新 `UploadStore` 测量 `Recover()` 耗时、验证 `data.part` 被精确截断回 `4,194,304 B`，并从 `4 MiB` 续传剩余 `8 MiB` 完成收件箱交付，重复 5 轮。*（方法学区分：E11 实测操作系统级进程强杀与未提交尾部截断恢复；整机突然断电导致的页缓存重排与写入撕裂由实验 E3 崩溃快照检验器独立覆盖。）*

| 测量指标 | 5 轮均值 ± 标准差 | P50 | P95 | 一致性校验结果 |
| --- | :---: | :---: | :---: | --- |
| 新宿主启动 `UploadStore.Recover()` 耗时 | **`5.171 ± 2.111 ms`** | `4.177 ms` | `8.085 ms` | 5/5 轮 `data.part` 由 `7,340,032 B`（7 MiB）精确截断回退至 `4,194,304 B`（4 MiB） |
| 续传剩余 `8 MiB` + 锁外前缀哈希重建 + 收件箱交付 | `59.702 ± 6.607 ms` | `55.885 ms` | `68.741 ms` | **5/5 轮收件箱整文件 SHA-256 与源文件 100% 字节级一致** |

---

本文档采用 [CC BY-SA 4.0](../../LICENSE-docs) 许可协议授权。
