# 实验三：零冗余 I/O 账本、内核缓冲膨胀（Bufferbloat）与接收端确认流控

- **建议学时**：4 学时
- **前置知识**：操作系统文件描述符与文件偏移指针、TCP 滑动窗口与内核套接字发送缓冲区、令牌桶（Token Bucket）流量整形、实时流媒体尾延迟
- **硬件要求**：
  - **基础必做模块（85 分）**：单台安装 `.NET 10 SDK` 的 Windows 11 或 Linux 计算机（使用内置 G7 虚拟手机参考客户端复现全部弱网缓冲膨胀与流控曲线）；
  - **真机进阶选做模块（15 分）**：HarmonyOS NEXT 真机 + 任意支持 240fps 慢动作录像的手机（利用内置毫秒级电子秒表标定物理“玻璃到玻璃”延迟）。

---

## 1. 实验目的

1. **建立严谨的系统 I/O 读写放大账本（I/O Amplification Ledger）**：定量对比移动操作系统文件下载中“沙箱暂存 + 整文件重读校验 + 跨目录拷贝”与本项目“同目录隐藏 `.part` 直写 + 单遍内存增量哈希 + 同文件系统原子 `rename`”的真实物理读写字节数差异。
2. **理解无锁位置随机读取（`RandomAccess.ReadAsync` / `pread`）的并发伸缩性**：分析为什么传统的 `FileStream.Seek + Read` 需要互斥锁保护共享文件偏移指针，而基于引用计数 `SafeFileHandle` 与显式偏移量的 `RandomAccess.ReadAsync` 可实现真正的多线程无锁并发分块读取。
3. **亲手复现并攻克实时流媒体中的内核缓冲膨胀（Bufferbloat）**：在 `2 Mbps` 受限链路上推送约 `3.3 Mbps` 的 30fps 视频帧流，直观观察**关闭应用层确认窗口时**排队延迟从几十毫秒一路飙升至上千毫秒的“延迟雪崩”现象，验证**接收端 `screen.ack` 驱动的在途帧窗口 + TSVC 非参考帧主动卸载**如何将稳态尾延迟压制在低水平。
4. **掌握多平面共享无线空口时的跨流调度**：验证当实时投屏（媒体平面）与大文件传输（数据平面）并发运行时，跨平面令牌桶（`TransferTrafficLimiter`）如何约束批量吞吐突发以保护实时媒体流延迟。

---

## 2. 核心操作系统与网络流控原理

### 2.1 文件下载的 I/O 拷贝路径与无锁并发读取

在实施严格沙箱隔离的现代操作系统（如 HarmonyOS NEXT）中，若先将网络数据写入应用私有沙箱临时文件（**第 1 次写**），下载完重读一遍校验整文件 SHA-256（**第 1 次读**），再通过文件选择器跨挂载点读取沙箱文件并拷入用户公共下载目录（**第 2 次读 + 第 2 次写**），对 `1 GiB` 文件将产生至少 `2 GiB` 闪存写入与 `2~3 GiB` 读取。

而在 [DownloadTask.ets](../../harmonyos/entry/src/main/ets/download/DownloadTask.ets) 中，通过 `DocumentPickerMode.DOWNLOAD` 一次性获取公共下载目录下的专属持久化目录后：
1. 分块从网络到达内存时，同时喂给逐块 `SHA-256` 校验器与整文件流式 `IncrementalHash`，并直接写入同目录 `.part` 文件（**唯一 1 次写，0 次磁盘回读**）；
2. `fsync` 刷盘且全文件摘要核对无误后，执行同目录 `rename(".foo.part", "foo")`——文件系统仅在元数据层原子更新目录项指向，**耗时与文件体积无关（$O(1)$）**，且断电或校验失败绝不会在用户可见文件名下留下残缺半成品。

### 2.2 为什么 TCP 上的实时视频会发生 Bufferbloat 延迟雪崩？

当视频编码器以固定 `30 fps` 产出速率 $R_{\text{src}} \approx 3.3\text{ Mbps}$ 持续向 TLS/TCP 套接字写入，而无线局域网瞬时可用带宽跌至 $R_{\text{link}} = 2.0\text{ Mbps}$ 时：
- 如果应用层只管调用 `WebSocket.SendAsync` 而不等待接收端解码确认，多出来的 $1.3\text{ Mbps}$ 数据并不会消失，而是**全部堆积在操作系统内核 TCP 发送缓冲区与网卡队列中**！
- 由于 TCP 保证可靠按序交付，已被塞进内核缓冲区的陈旧非关键视频帧**无法被应用层撤回或丢弃**；第 $k$ 帧必须排在前面所有积压帧完全传完之后才能到达电脑端，导致端到端延迟随时间呈线性发散：

$$D_{\text{queue}}(t) \approx \frac{(R_{\text{src}} - R_{\text{link}}) \cdot t}{R_{\text{link}}}$$

```mermaid
flowchart TD
    Enc["30fps H.264 编码帧产出 (KeyFrame / TSVC L0 / TSVC L1 Droppable)"] --> Gate{"在途未确认帧 inFlight < 窗口上限 (4)?"}
    Gate -- "是 (链路通畅)" --> Send["封装 32B 大端帧头立即发往 WSS 套接字"]
    Gate -- "否 (链路发生拥塞)" --> Queue["截留在用户态待发队列 (绝不盲目塞入内核 TCP 缓冲)"]
    Queue --> Policy{"拥塞卸载分级策略"}
    Policy -- "L1 轻度: inFlight >= 3 且为奇数层增强帧" --> DropL1["无状态丢弃 TSVC L1 非参考帧 (解码不断流、不花屏)"]
    Policy -- "L2/L3 重度: 待发积压超阈值或最老帧超时 300ms" --> DropP["清空待发队列中未发出的旧非关键帧 + 请求新 IDR 关键帧"]
    Send --> Receiver["Windows Media Foundation 解码 + SIMD NV12→BGRA"]
    Receiver --> Ack["回传累计确认帧 screen.ack(seq)，释放发送端在途窗口配额"]
    Ack --> Gate
```

通过在应用层引入**接收端解码后回传的 `screen.ack` 在途帧窗口**，当 `inFlight >= 4` 时暂停向内核套接字写入，使积压**留在应用层可控队列中**，从而能够果断丢弃尚未发出的过时非参考帧/非关键帧，将新鲜画面第一时间送入信道！

---

## 3. 关联源码导读

- [ShareStore.cs](../../windows/HongChuangLink.Host/ShareStore.cs)：引用计数 `SafeFileHandle` 租约、`RandomAccess.ReadAsync` 无锁并发偏移读与 `ArrayPool<byte>` 池化分块。
- [VirtualPhoneClient.Media.cs](../../windows/HongChuangLink.Probe/VirtualPhoneClient.Media.cs) 与 [ScreenCongestionController.ets](../../harmonyos/entry/src/main/ets/media/ScreenCongestionController.ets)：虚拟手机与鸿蒙真机同构的接收端 ACK 在途帧窗口及 L0–L3 拥塞卸载状态机。
- [TransferTrafficLimiter.cs](../../windows/HongChuangLink.Host/TransferTrafficLimiter.cs)：无锁等待的跨平面令牌桶限流器。
- [Nv12ToBgraConverter.cs](../../windows/HongChuangLink.Media/Nv12ToBgraConverter.cs)：基于 `Sse2` / `Ssse3` 向量指令的 `NV12 → BGRA` 色彩空间转换器。

---

## 4. 实验步骤

### 任务一（单机必做）：验证零冗余 I/O 字节账本与 4 路无锁并发读取吞吐

运行 5 轮完整实验基准：

```powershell
dotnet run --project windows/HongChuangLink.Probe/HongChuangLink.Probe.csproj -c Release -- --run-benchmarks --out ./lab3-bench --rounds 5
```

打开 `./lab3-bench/p5-e5-share-and-io-5rounds.json`，记录并分析：
1. 在 `downloadIoByteLedger` 中，`legacySandboxStaging`（传统沙箱中转）与 `directPartAtomicRename`（本项目同目录 `.part` 直写 + 原子重命名）的写入放大倍数（`writeAmplification`）与读取放大倍数（`readAmplification`）分别是多少？
2. 对比 `singleReaderThroughputMiBps` 与 `fourConcurrentReadersAggregateMiBps`：4 个并发读者同时读取同一分享文件时，是否发生了锁竞争退化？请结合 `ShareStore.ReadChunkPooledAsync` 源码指出加锁区域仅占哪几行代码。

### 任务二（单机必做）：2 Mbps 受限带宽下的 Bufferbloat 延迟雪崩 vs ACK 窗口流控对照

打开 `./lab3-bench/p5-e8-ack-congestion-5rounds.json`（由 `VirtualPhoneClient` 在 `fps = 30`、源码率 `~3.32 Mbps`、瓶颈带宽 `2000 kbps` 下连续 5 轮实测生成）：

1. 填写两组策略在 5 轮实验中的定量对比表：

| 流控策略 | P50 延迟均值 ± 标准差 | P95 延迟均值 ± 标准差 | 最大排队延迟均值 (`maxMsMean`) | 平均主动丢弃非关键帧数 (`droppedFramesMean`) |
| --- | :---: | :---: | :---: | :---: |
| **关闭 ACK 窗口** (`ackWindow = false`) | | | | 0（全部硬塞进发送队列） |
| **开启 ACK 窗口** (`ackWindow = true`) | | | | |

2. 取出 JSON 中的 `withoutAckWindow.sampleSeriesMs` 与 `withAckWindow.sampleSeriesMs`（第一轮逐帧确认延迟时间序列），使用 Python / Excel / Markdown 绘制“帧序号 → 端到端确认延迟（ms）”对比曲线图：
   - 观察 `withoutAckWindow` 曲线是否呈现典型的**单调斜坡上升（线性积压雪崩）**？计算斜率与理论公式 $\frac{R_{\text{src}} - R_{\text{link}}}{R_{\text{link}}}$ 是否吻合？
   - 观察 `withAckWindow` 曲线为何能始终保持有界振荡而不随投屏时长无限增长？

### 任务三（单机必做 + 真机选做）：跨平面令牌桶调度与真机毫秒秒表慢动作测延

1. **单机必做**：查看 `./lab3-bench/p5-e10-cross-plane-limiter-5rounds.json` 与 `./lab3-bench/p5-e7-decode-simd-5rounds.json`：
   - 记录本机 Media Foundation H.264 单帧解码 P50/P95 微秒耗时，以及 `720×1280` 与 `1088×1920` 分辨率下 SSE2 SIMD `NV12→BGRA` 转换的单帧微秒耗时，验证解码与像素转换合计耗时远低于 `33.3 ms`（30fps 帧预算）；
   - 对比 `limiterDisabled` 与 `limiterEnabled` 下并发 `16 MiB` 数据传输被整形到的实际速率（Mbps，理论设定值 `8 MiB/s ≈ 67.1 Mbps`）。
2. **动手参数探究（拓展）**：修改 [VirtualPhoneClient.Media.cs](../../windows/HongChuangLink.Probe/VirtualPhoneClient.Media.cs) 中的在途帧窗口上限（将 `inFlight.Count < 4` 分别改为 `1` 和 `12`），重跑一次基准，分析窗口过小（`W=1`，吞吐受限于单帧往返时间 $BDP$）与窗口过大（`W=12`，排队延迟抬升）的权衡。测试后恢复原值。
3. **真机进阶选做（15 分）**：在配对完成的 HarmonyOS NEXT 真机上进入「共享屏幕」页，打开底部的**「毫秒级电子秒表（供 240fps 慢动作玻璃到玻璃测延）」**开关并发起投屏；用另一部手机开启 240fps 慢动作模式同框拍下手机屏幕秒表读数 $T_{\text{phone}}$ 与电脑投屏窗口秒表读数 $T_{\text{pc}}$，连续随机抽帧 10 次计算物理端到端延迟 $\Delta T = T_{\text{pc}} - T_{\text{phone}}$ 的中位数与范围，并与桌面端 HUD（`Ctrl+Shift+D`）显示的分跳耗时之和进行对照分析。

---

## 5. 思考题

1. 为什么在局域网投屏场景中，本项目没有为了追求低延迟而直接采用无连接裸 UDP 发送 H.264 切片，而是选择了 **TLS 1.3 over TCP + 应用层接收端 ACK 在途窗口**？若改用裸 UDP，在密码学安全、NAT/防火墙穿透与 P 帧参考链丢包花屏三方面需要额外承担哪些复杂度？
2. 解释视频编码中的 **TSVC（Temporal Scalable Video Coding，时域分层编码）** 原理：为什么在轻度拥塞时丢弃奇数帧 `TemporalLayer = 1` 不会导致电脑端解码器后续画面花屏，而随意丢弃普通单层 H.264 的 P 帧会导致严重马赛克？
3. 在 `TransferTrafficLimiter.ConsumeAsync` 中，为什么当令牌不足需要 `Task.Delay` 等待补充时，**必须在 `lock (_gate)` 临界区之外执行 `await`**？如果在持有锁的状态下同步睡眠等待令牌，会对并发调用的其他协程与线程池造成什么后果？

---

本文档采用 [CC BY-SA 4.0](../../LICENSE-docs) 许可协议授权。
