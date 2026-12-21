# 实验三：零冗余 I/O 账本、排队缓冲膨胀（Bufferbloat）与接收端确认流控

- **建议学时**：4 学时
- **前置知识**：操作系统文件描述符与文件偏移指针、TCP 滑动窗口与排队延迟（Bufferbloat）、令牌桶（Token Bucket）流量整形、实时流媒体尾延迟
- **硬件要求**：
  - **基础必做模块（85 分）**：单台安装 `.NET 10 SDK` 的 Windows 11 或 Linux 计算机（使用内置 G7 虚拟手机参考客户端 + 独立全双工环回 TCP 瓶颈代理 `LoopbackBottleneckProxy` 复现四组缓冲膨胀消融曲线；Windows 平台同时包含 Media Foundation 解码基准 E7）；
  - **真机进阶选做模块（15 分）**：HarmonyOS NEXT 真机 + 任意支持 240fps 慢动作录像的手机（利用内置毫秒级电子秒表标定物理“玻璃到玻璃”延迟）。

---

## 1. 实验目的

1. **建立严谨的系统 I/O 读写放大账本（I/O Amplification Ledger）**：定量对比移动操作系统文件下载中“沙箱暂存 + 整文件重读校验 + 跨目录拷贝”与本项目“同目录隐藏 `.part` 直写 + 单遍内存增量哈希 + 同文件系统原子 `rename`”的真实物理读写字节数差异。
2. **理解无锁位置随机读取（`RandomAccess.ReadAsync` / `pread`）的并发伸缩性**：分析为什么传统的 `FileStream.Seek + Read` 需要互斥锁保护共享文件偏移指针，而基于引用计数 `SafeFileHandle` 与显式偏移量的 `RandomAccess.ReadAsync` 可实现真正的多线程无锁并发分块读取。
3. **亲手复现并攻克实时流媒体中的排队缓冲膨胀（Bufferbloat）**：经由独立于发送协程的全双工环回 TCP 瓶颈代理 `LoopbackBottleneckProxy`（`2000 kbps` 虚拟线路序列化时钟 + `15 ms` 单向传播延迟）推送实测约 `3.496 Mbps` 的 30fps 视频帧流，对比**无流控**（`withoutAckWindow`）、**仅本地队列丢帧**（`queueDropOnly`）、**纯 ACK 窗口无丢帧**（`ackWindowOnly`）与**开启接收端 ACK 窗口 + TSVC**（`withAckWindow`）四组消融实验，直接检验窗口背压与增强层主动减载各自的独立贡献及帧率代价。
4. **掌握多平面共享信道时的跨流调度**：验证当实时投屏（媒体平面）与大文件传输（数据平面）并发运行时，跨平面令牌桶（`TransferTrafficLimiter`）如何精准将批量吞吐整形至配置上限（实测约 `76.2 Mbps` 对应 `8 MiB/s` 配置下的突发与稳态约束），防止大文件突发占满真实无线空口。

---

## 2. 核心操作系统与网络流控原理

### 2.1 文件下载的 I/O 拷贝路径与无锁并发读取

在实施严格沙箱隔离的现代操作系统（如 HarmonyOS NEXT）中，若先将网络数据写入应用私有沙箱临时文件（**第 1 次写**），下载完重读一遍校验整文件 SHA-256（**第 1 次读**），再通过文件选择器跨挂载点读取沙箱文件并拷入用户公共下载目录（**第 2 次读 + 第 2 次写**），对 `1 GiB` 文件将产生至少 `2 GiB` 闪存写入与 `2~3 GiB` 读取。

而在 [DownloadTask.ets](../../harmonyos/entry/src/main/ets/download/DownloadTask.ets) 中，通过 `DocumentPickerMode.DOWNLOAD` 一次性获取公共下载目录下的专属持久化目录后：
1. **全新下载路径**：分块从网络到达内存时，同时喂给逐块 `SHA-256` 校验器与整文件流式 `IncrementalHash`，并直接写入同目录 `.part` 文件（**唯一 1 次写，0 次磁盘回读**；注：若中途发生异常中断后触发**断点续传**，`DownloadTask.ets` 会按需顺序回读已落盘前缀 `[0, draft.offset)` 一次以重建整文件增量哈希）；
2. `fsync` 刷盘且全文件摘要核对无误后，执行同目录 `rename(".foo.part", "foo")`——文件系统仅在元数据层原子更新目录项指向，**耗时与文件体积无关（$O(1)$）**，且断电或校验失败绝不会在用户可见文件名下留下残缺半成品。

### 2.2 为什么 TCP 上的实时视频会发生 Bufferbloat 延迟雪崩？（及单机解耦瓶颈代理模型）

当视频编码器以固定 `30 fps` 产出速率 $R_{\text{src}} \approx 3.5\text{ Mbps}$ 持续向 TLS/TCP 套接字写入，而无线局域网瞬时可用带宽跌至 $R_{\text{link}} = 2.0\text{ Mbps}$ 时：
- 在真实 Wi-Fi 链路上，如果应用层只管调用 `WebSocket.SendAsync` 而不等待接收端解码确认，多出来的 $1.5\text{ Mbps}$ 数据并不会消失，而是**全部堆积在操作系统内核 TCP 发送缓冲区（`SO_SNDBUF`）与无线网卡队列中**；
- 由于 TCP 保证可靠按序交付，已被塞进内核缓冲区的陈旧非关键视频帧**无法被应用层撤回或丢弃**；第 $k$ 帧必须排在前面所有积压帧完全传完之后才能到达电脑端，导致端到端延迟随时间呈线性发散：

$$D_{\text{queue}}(t) \approx \frac{(R_{\text{src}} - R_{\text{link}}) \cdot t}{R_{\text{link}}}$$

> [!NOTE]
> **单机解耦瓶颈代理模型说明**：为了使学生在无 root 权限、无额外路由器的单机 `127.0.0.1` 环回环境中零门槛、且不扭曲因果关系地复现上述排队动力学，基准工具通过独立的全双工 TCP 代理 [`LoopbackBottleneckProxy.cs`](../../windows/HongChuangLink.Probe/LoopbackBottleneckProxy.cs) 在真实 TLS 1.3 字节流之外施加 `2000 kbps` 虚拟线路序列化时钟与 `15 ms` 单向传播延迟（**发送协程 `senderTask` 自身不做任何人工睡眠**），并由无头 `ScreenMediaHub` 在收到二进制帧后回传 `screen.ack(decodeUs=0)`。正因瓶颈与发送协程彻底解耦，无 ACK 窗口时即便开启本地队列丢帧（`queueDropOnly`），帧也会瞬间冲入下游 TCP 代理形成 40 帧在途雪崩；只有开启 ACK 窗口才能把下游拥塞背压真实传回发送端。Linux 环境下具备 `root`/`CAP_NET_ADMIN` 权限的同学亦可在拓展任务中用 `tc qdisc` 对比内核级队列。

```mermaid
flowchart TD
    Enc["30fps H.264 编码帧产出 (KeyFrame / TSVC L0 / TSVC L1 Droppable)"] --> Gate{"在途未确认帧 inFlight < 窗口上限 (4)?"}
    Gate -- "是 (链路通畅)" --> Send["封装 32B 大端帧头立即发往 WSS 套接字"]
    Gate -- "否 (链路发生拥塞)" --> Queue["截留在用户态待发队列 (避免积压失控)"]
    Queue --> Policy{"拥塞卸载策略（虚拟手机简化模型 vs 鸿蒙真机四级状态机）"}
    Policy -- "轻度: inFlight >= 3 且为可丢弃增强帧" --> DropL1["无状态丢弃 TSVC L1 非参考帧 (解码不断流、不花屏)"]
    Policy -- "重度: 队列超限或最老帧超时（虚拟手机 300ms / 真机 450ms）" --> DropP["清空待发队列旧非关键帧（真机进一步触发 L3 降级并请求新 IDR）"]
    Send --> Receiver["Windows 接收（桌面端 MF 解码 + SSE2 NV12→BGRA / 无头基准直接确认）"]
    Receiver --> Ack["回传累计确认帧 screen.ack(seq)，释放发送端在途窗口配额"]
    Ack --> Gate
```

通过在应用层引入**接收端回传的 `screen.ack` 在途帧窗口**，当 `inFlight >= 4` 时暂停向套接字写入，使积压**留在应用层可控队列中**，从而能够果断丢弃尚未发出的过时非参考帧/非关键帧，将新鲜画面第一时间送入信道！

---

## 3. 关联源码导读

- [ShareStore.cs](../../windows/HongChuangLink.Host/ShareStore.cs)：引用计数 `SafeFileHandle` 租约、`RandomAccess.ReadAsync` 无锁并发偏移读与 `ArrayPool<byte>` 池化分块。
- [LoopbackBottleneckProxy.cs](../../windows/HongChuangLink.Probe/LoopbackBottleneckProxy.cs)：独立于发送端的全双工环回 TCP 瓶颈代理，对真实 TLS 1.3 密文字节流施加虚拟线路序列化延迟与单向传播延迟。
- [VirtualPhoneClient.Media.cs](../../windows/HongChuangLink.Probe/VirtualPhoneClient.Media.cs) 与 [ScreenCongestionController.ets](../../harmonyos/entry/src/main/ets/media/ScreenCongestionController.ets)：对比两者的工程定位——`VirtualPhoneClient.Media.cs` 为单机教学与四组消融回归基准实现的**简化两级流控模型**（`maxInFlight = 4`、`inFlight.Count >= effectiveMaxInFlight - 1` 时按 H.264 NALU `nal_ref_idc == 0` 语义卸载可丢弃帧、队列 > 2 或超时 `300 ms` 清非关键帧，并可独立开关 `ackWindowEnabled`、`queueDropEnabled` 与 `tsvcDropEnabled`）；`ScreenCongestionController.ets` 为鸿蒙真机生产实现的**完整 L0–L3 带回滞与防震荡退避拥塞状态机**（200ms/600ms/1500ms–12000ms 指数恢复窗、20 秒非拥塞基线 RTT 自适应门限、TSVC/码率/QP/帧率联动及队列溢出/发送失败参考帧检测 + 请求新 IDR）。
- [TransferTrafficLimiter.cs](../../windows/HongChuangLink.Host/TransferTrafficLimiter.cs)：锁外等待（并在取消时退还预扣令牌）的跨平面令牌桶限流器。
- [StreamingH264Decoder.cs](../../windows/HongChuangLink.Media/StreamingH264Decoder.cs)（第 457 行起 `Nv12ToBgraConverter` 类）：基于 `Sse2` 与 `Vector128<byte>` 向量指令（含无分配标量回退）的 `NV12 → BGRA` 色彩空间转换器。

---

## 4. 实验步骤

### 任务一（单机必做）：验证零冗余 I/O 字节账本与 4 路无锁并发读取吞吐

运行 5 轮完整实验基准：

```powershell
dotnet run --project windows/HongChuangLink.Probe/HongChuangLink.Probe.csproj -c Release -- --run-benchmarks --out ./lab3-bench --rounds 5
```

打开 `./lab3-bench/p5-e5-share-and-io-5rounds.json`，记录并分析：
1. 在 `downloadIoByteLedger`（由 `BenchmarkSuiteRunner` 使用 `CountingStorageFileSystem` 构建的受控读写字节对照脚本生成，用于量化全路径放大倍数）中，`legacySandboxStaging`（含额外整文件读校验的传统沙箱中转基线 `2.0×写 + 3.0×读`；注：若省略落地后二次重读，常见沙箱拷贝亦至少需 `2.0×写 + 2.0×读`）与 `directPartAtomicRename`（本项目同目录 `.part` 直写 + 原子重命名 `1.0×写 + 0.0×读`）的写入放大倍数（`writeAmplification`）与读取放大倍数（`readAmplification`）分别是多少？
2. 对比 `singleReaderThroughputMiBps` 与 `fourConcurrentReadersAggregateMiBps`：4 个并发读者同时读取同一分享文件时，是否发生了锁竞争退化？请结合 `ShareStore.ReadChunkPooledAsync` 源码指出加锁区域仅占哪几行代码。

### 任务二（单机必做）：2 Mbps 独立 TCP 瓶颈代理下的四组 Bufferbloat 消融对照

打开 `./lab3-bench/p5-e8-ack-congestion-5rounds.json`（由 `VirtualPhoneClient` + `LoopbackBottleneckProxy` 在 `fps = 30`、实测源码率 `3.496 Mbps`、瓶颈带宽 `2000 kbps + 15 ms` 单向传播延迟下连续 5 轮实测生成）：

1. 填写四组消融策略在 5 轮实验中的定量对比表：

| 消融对照组 | P50 延迟均值 ± 标准差 | P95 延迟均值 ± 标准差 | 峰值在途帧数 (`maxInFlightObservedPeak`) | 丢帧率 (`droppedPercent`) / 有效帧率 (`effectiveFps`) | 主动卸载帧数 (`tsvcDroppedFramesMean` / `queueDroppedFramesMean`) |
| --- | :---: | :---: | :---: | :---: | :---: |
| **无流控基线** (`withoutAckWindow`) | | | | | `0 / 0` |
| **仅本地队列丢帧** (`queueDropOnly`) | | | | | |
| **纯 ACK 窗口背压** (`ackWindowOnly`，不主动丢帧) | | | | | `0 / 0` |
| **开启 ACK 窗口 + TSVC** (`withAckWindow`) | | | | | |

2. 取出 JSON 中四组的 `sampleSeriesMs`（第一轮逐帧确认延迟时间序列），使用 Python / Excel / Markdown 绘制“帧序号 → 端到端确认延迟（ms）”四曲线对比图：
   - 对比 `withoutAckWindow` 与 `queueDropOnly`：为什么开启了本地队列丢帧策略、却没有开启 ACK 窗口时，两条曲线依然重合且 `droppedFramesMean == 0`、`maxInFlightObservedPeak ≈ 40`？请从发送端与下游 TCP 缓冲解耦的角度解释因果链条；
   - 对比 `ackWindowOnly`（不丢帧、仅限制在途窗口）与 `withAckWindow`（窗口 + TSVC 主动丢帧）：**低尾延迟究竟来自“窗口背压”还是来自“主动丢弃增强层帧”？** 结合 `droppedPercent` 与 `effectiveFps` 定量分析两者各自付出的代价。

### 任务三（单机必做 + 真机选做）：跨平面令牌桶调度、解码转换与真机毫秒秒表慢动作测延

1. **单机必做**：查看 `./lab3-bench/p5-e10-cross-plane-limiter-5rounds.json`（Windows 11 平台同时查看 `./lab3-bench/p5-e7-decode-simd-5rounds.json`；Linux 平台因不包含 Windows Media Foundation，基准套件会自动跳过 E7 且不生成该文件，仅分析 E10 即可完成必做项）：
   - **跨平台必做（E10）**：对比 `limiterDisabled` 与 `limiterEnabled` 下并发 `16 MiB` 数据传输被令牌桶精准整形到的实际速率（Mbps，受 2 MiB 突发桶容与 8 MiB/s 补充率共同决定；并思考为何本机 `127.0.0.1` 环回总带宽极高，关闭限流时环回本身也不会出现空口拥塞，从而理解“环回速率整形验证”与“真实 Wi-Fi 空口竞争改善”的方法学差异）；
   - **Windows 平台必做（E7）**：记录本机 Media Foundation H.264 单帧解码 P50/P95 微秒耗时，以及 `720×1280` 与 `1088×1920` 分辨率下 SSE2 SIMD `NV12→BGRA` 转换的单帧微秒耗时，验证解码与像素转换合计耗时远低于 `33.3 ms`（30fps 帧预算）。
2. **动手参数探究（拓展）**：
   - 无需改动源码，直接通过新增的 `--max-in-flight <W>` 命令行参数分别运行 `W = 1`、`W = 4` 与 `W = 12`（输出到独立临时目录以免覆盖归档基准；数据先行落盘后再做窗口告警，不会因 `W < 3` 触发异常中断）：
     ```powershell
     dotnet run --project windows/HongChuangLink.Probe/HongChuangLink.Probe.csproj -c Release -- --run-benchmarks --out ./lab3-w1 --rounds 1 --only e8 --max-in-flight 1
     dotnet run --project windows/HongChuangLink.Probe/HongChuangLink.Probe.csproj -c Release -- --run-benchmarks --out ./lab3-w4 --rounds 1 --only e8 --max-in-flight 4
     dotnet run --project windows/HongChuangLink.Probe/HongChuangLink.Probe.csproj -c Release -- --run-benchmarks --out ./lab3-w12 --rounds 1 --only e8 --max-in-flight 12
     ```
     定量绘制“窗口大小 `W` ↔ 峰值在途帧数 ↔ P95 延迟 ↔ 丢帧率 / 有效帧率”的权衡曲线（同时对照 `ackWindowOnly` 与 `withAckWindow`）。
   - **Linux 内核队列进阶选做（需 `root` / `CAP_NET_ADMIN`）**：可尝试在环回网卡临时挂载 `sudo tc qdisc add dev lo root tbf rate 2mbit burst 32kbit latency 400ms`（实验后务必执行 `sudo tc qdisc del dev lo root` 清理），在源码 `windows/HongChuangLink.Probe/BenchmarkSuiteRunner.cs`（`const int bottleneckKbps = 2000;`，非命令行参数）处将其临时改为 `0` 以旁路独立 TCP 瓶颈代理，从而直接观察真实 Linux 内核 TCP 队列膨胀。
3. **真机进阶选做（15 分）**：在配对完成的 HarmonyOS NEXT 真机上进入「共享屏幕」页，打开底部的「**毫秒级电子秒表**（供 240fps 慢动作玻璃到玻璃测延）」开关并发起投屏；用另一部手机开启 240fps 慢动作模式同框拍下手机屏幕秒表读数 $T_{\text{phone}}$ 与电脑投屏窗口秒表读数 $T_{\text{pc}}$。由于电脑端显示画面必然滞后于手机原生屏幕（$T_{\text{phone}} \ge T_{\text{pc}}$，且手机内置秒表按 `16 ms` 周期刷新并在 `100000 ms` 处回绕），连续随机抽帧 10 次计算物理端到端延迟：
   $$\Delta T = (T_{\text{phone}} - T_{\text{pc}} + 100000) \bmod 100000$$
   统计中位数与范围，并与桌面端 HUD（`Ctrl+Shift+D`）显示的分跳耗时之和进行对照分析。

---

## 5. 思考题

1. 为什么在局域网投屏场景中，本项目没有为了追求低延迟而直接采用无连接裸 UDP 发送 H.264 切片，而是选择了 **TLS 1.3 over TCP + 应用层接收端 ACK 在途窗口**？若改用裸 UDP，在密码学安全、NAT/防火墙穿透与 P 帧参考链丢包花屏三方面需要额外承担哪些复杂度？
2. 解释视频编码中的 **TSVC（Temporal Scalable Video Coding，时域分层编码）** 原理：为什么在轻度拥塞时丢弃奇数帧 `TemporalLayer = 1` 不会导致电脑端解码器后续画面花屏，而随意丢弃普通单层 H.264 的 P 帧会导致严重马赛克？
3. 在 `TransferTrafficLimiter.ConsumeAsync` 中，为什么当令牌不足需要 `Task.Delay` 等待补充时，**必须在 `lock (_gate)` 临界区之外执行 `await`**？如果在持有锁的状态下同步睡眠等待令牌，会对并发调用的其他协程与线程池造成什么后果？

---

本文档采用 [CC BY-SA 4.0](../../LICENSE-docs) 许可协议授权。
