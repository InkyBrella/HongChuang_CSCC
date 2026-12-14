using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Security;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using HongChuangLink.Media;

namespace HongChuangLink.Probe;

/// <summary>
/// H.264 投屏码流回放与流控实验统计报告，汇总输入访问单元总数、实际发出帧数、接收端累计确认帧数、
/// 发送端拥塞主动丢弃帧数，以及从帧封装到收到 screen.ack 的端到端延迟分位数（毫秒）。
/// </summary>
public sealed record StreamReplayReport(int TotalInputFrames, int SentFrames, int AckedFrames, int DroppedFrames,
    double LatencyMsP50, double LatencyMsP95, double LatencyMsP99, double MaxLatencyMs, IReadOnlyList<double> PerFrameLatencyMs);

public sealed partial class VirtualPhoneClient {
    /// <summary>
    /// 回放 Annex B H.264 裸流以复刻鸿蒙手机端实时屏幕镜像链路：
    /// 1. 申请单次即焚 wsTicket 升级至 WSS 媒体通道并发送 screen.start 控制信令；
    /// 2. 将切分后的 H.264 访问单元封装为 32 字节大端二进制媒体帧头（MediaFrameHeader + Annex B 负载）；
    /// 3. 支持通过 bandwidthLimitKbps 施加应用层令牌桶等效发送节流以在单机回环网络复现弱网缓冲膨胀（Bufferbloat），
    /// 并通过 ackWindowEnabled 对比启用或关闭基于接收端 screen.ack 在途帧流控窗口与非关键帧主动丢帧的延迟抑制效果。
    /// </summary>
    public async Task<StreamReplayReport> StreamH264Async(ReadOnlyMemory<byte> annexBData, int fps = 30, int bandwidthLimitKbps = 0,
        bool ackWindowEnabled = true, int maxFrames = 180, ushort width = 720, ushort height = 1280, CancellationToken ct = default) {
        var units = MediaFoundationH264.SplitAccessUnits(annexBData.Span);
        if (units.Count == 0) throw new ArgumentException("No H.264 access units found in annexBData.", nameof(annexBData));
        int frameCount = Math.Min(maxFrames, units.Count);

        var ticket = await IssueWsTicketAsync(ct);
        using var ws = new ClientWebSocket();
        ws.Options.RemoteCertificateValidationCallback = (_, cert, chain, _) =>
            ValidateServerCertificate(cert as X509Certificate2 ?? (cert is null ? null : new X509Certificate2(cert)), chain);
        await ws.ConnectAsync(new Uri($"wss://{_host}:{_port}/v1/media/screen?ticket={Uri.EscapeDataString(ticket)}"), ct);

        string startJson = JsonSerializer.Serialize(
            new { type = "screen.start", width = (int)width, height = (int)height, fps, bitrate = 4000000, tsvc = true });
        await ws.SendAsync(Encoding.UTF8.GetBytes(startJson), WebSocketMessageType.Text, true, ct);

        // 锁序与并发约定：inFlight 采用无锁并发字典记录在途帧生成时刻；queueLock 保护待发双端队列 queue 与 producerDone 标志；
        // latencyLock 独立保护延迟样本列表 latenciesMs，避免在持有 queueLock 时执行延迟统计。
        var inFlight = new ConcurrentDictionary<uint, long>();
        object latencyLock = new(); List<double> latenciesMs = new();
        uint lastAckSeq = 0; bool anyAck = false;
        var queue = new LinkedList<(uint Seq, MediaFrameFlags Flags, byte[] Packet, long GenTick)>();
        object queueLock = new(); bool producerDone = false; int dropped = 0, sentFrames = 0;

        // 独立接收协程：持续消费桌面端解码渲染后回传的 screen.ack 累计确认帧序号，回收在途窗口配额并记录端到端确认延迟。
        async Task ReceiveAcksAsync(CancellationToken token) {
            var buffer = new byte[8192];
            while (ws.State == WebSocketState.Open) {
                int total = 0; WebSocketReceiveResult result;
                try {
                    result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), token);
                    total = result.Count;
                    while (!result.EndOfMessage) {
                        result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer, total, buffer.Length - total), token);
                        total += result.Count;
                    }
                } catch (OperationCanceledException) { break; } catch (WebSocketException) { break; }
                if (result.MessageType == WebSocketMessageType.Close) break;
                if (result.MessageType != WebSocketMessageType.Text) continue;
                uint ackSeq;
                try {
                    using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(buffer, 0, total));
                    var root = doc.RootElement;
                    if (root.TryGetProperty("type", out var typeEl) && typeEl.GetString() == "screen.ack" &&
                        root.TryGetProperty("seq", out var seqEl)) ackSeq = seqEl.GetUInt32();
                    else continue;
                } catch (JsonException) { continue; }
                if (anyAck && ackSeq <= lastAckSeq) continue;
                anyAck = true; lastAckSeq = ackSeq;
                long nowTick = Stopwatch.GetTimestamp();
                foreach (uint key in inFlight.Keys)
                    if (key <= ackSeq && inFlight.TryRemove(key, out long genTick))
                        lock (latencyLock) latenciesMs.Add((nowTick - genTick) * 1000.0 / Stopwatch.Frequency);
            }
        }

        using var receiverCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var ackTask = Task.Run(() => ReceiveAcksAsync(receiverCts.Token), CancellationToken.None);

        // 发送协程：启用 ackWindowEnabled 时将在途未确认帧上限约束为 4 帧，防止发送速率超越瓶颈带宽导致底层套接字队列无限膨胀；
        // 若配置了 bandwidthLimitKbps，则按当前帧字节数折算传输耗时进行节流等待，从而在本地环回链路上可重复地模拟受限带宽信道。
        var senderTask = Task.Run(async () => {
            long stallStart = 0;
            while (true) {
                (uint Seq, MediaFrameFlags Flags, byte[] Packet, long GenTick) item = (0u, MediaFrameFlags.None, Array.Empty<byte>(), 0L); bool have = false;
                lock (queueLock) {
                    if (queue.Count > 0 && (!ackWindowEnabled || inFlight.Count < 4)) { item = queue.First!.Value; queue.RemoveFirst(); have = true; }
                }
                if (!have) {
                    lock (queueLock) { if (producerDone && queue.Count == 0) break; }
                    long now = Stopwatch.GetTimestamp();
                    if (stallStart == 0) stallStart = now;
                    else if ((now - stallStart) * 1000.0 / Stopwatch.Frequency > 3000) break;
                    await Task.Delay(5, ct);
                    continue;
                }
                stallStart = 0;
                inFlight[item.Seq] = item.GenTick;
                await ws.SendAsync(new ArraySegment<byte>(item.Packet), WebSocketMessageType.Binary, true, ct);
                sentFrames++;
                if (bandwidthLimitKbps > 0) {
                    double throttleSeconds = item.Packet.Length * 8.0 / (bandwidthLimitKbps * 1000.0);
                    if (throttleSeconds > 0) await Task.Delay(TimeSpan.FromSeconds(throttleSeconds), ct);
                }
            }
        }, CancellationToken.None);

        // 采集编码节拍模拟：按设定 fps 恒定间隔产出 32 字节大端头封装数据包。
        // 当开启流控窗口时执行两级拥塞卸载：(1) 在途帧满 3 帧时直接丢弃新产生的 TSVC 可丢弃增强层帧；
        // (2) 待发队列积压超过 2 帧或最早在途帧超时 300ms 时，剔除队列内所有尚未发出的非关键帧，优先保全 IDR 关键帧并排空排队延迟。
        long intervalTicks = (long)(Stopwatch.Frequency / Math.Max(1.0, fps));
        long producerStart = Stopwatch.GetTimestamp();
        for (int i = 0; i < frameCount; i++) {
            long target = producerStart + i * intervalTicks;
            long nowTs = Stopwatch.GetTimestamp();
            if (nowTs < target) await Task.Delay(TimeSpan.FromMilliseconds((target - nowTs) * 1000.0 / Stopwatch.Frequency), ct);
            byte[] au = units[i];
            MediaFrameFlags flags = ClassifyFrameFlags(au, i);
            bool droppable = flags.HasFlag(MediaFrameFlags.Droppable);
            long genTick = Stopwatch.GetTimestamp();
            long captureUs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1000L;
            byte[] packet = new MediaFrameHeader {
                Version = MediaFrameHeader.CurrentVersion, Flags = flags, Seq = (uint)i,
                CaptureTsUs = captureUs, EncodeDoneTsUs = captureUs + 2000,
                Width = width, Height = height, Rotation = 0,
                TemporalLayer = droppable ? (byte)1 : (byte)0, DegradationLevel = 0
            }.ToPacket(au);
            if (!ackWindowEnabled) { lock (queueLock) queue.AddLast(((uint)i, flags, packet, genTick)); continue; }
            lock (queueLock) {
                if (inFlight.Count >= 3 && droppable) { dropped++; continue; }
                bool agedOut = false;
                if (inFlight.Count > 0) {
                    long oldestGen = long.MaxValue;
                    foreach (long v in inFlight.Values) if (v < oldestGen) oldestGen = v;
                    agedOut = (Stopwatch.GetTimestamp() - oldestGen) * 1000.0 / Stopwatch.Frequency > 300;
                }
                if (queue.Count > 2 || agedOut) {
                    for (var node = queue.First; node != null; ) {
                        var next = node.Next;
                        if (!node.Value.Flags.HasFlag(MediaFrameFlags.KeyFrame)) { queue.Remove(node); dropped++; }
                        node = next;
                    }
                }
                queue.AddLast(((uint)i, flags, packet, genTick));
            }
        }
        lock (queueLock) producerDone = true;

        await senderTask;
        lock (queueLock) { dropped += queue.Count; queue.Clear(); }

        var ackDeadline = Stopwatch.StartNew();
        while (inFlight.Count > 0 && ackDeadline.ElapsedMilliseconds < 3000) await Task.Delay(20, ct);

        string stopJson = JsonSerializer.Serialize(new { type = "screen.stop", reason = "stream_completed" });
        try {
            if (ws.State == WebSocketState.Open)
                await ws.SendAsync(Encoding.UTF8.GetBytes(stopJson), WebSocketMessageType.Text, true, CancellationToken.None);
        } catch (WebSocketException) { }
        receiverCts.Cancel();
        await ackTask;
        try {
            if (ws.State == WebSocketState.Open)
                await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "stream_completed", CancellationToken.None);
        } catch (WebSocketException) { }

        double[] ordered;
        lock (latencyLock) { ordered = new double[latenciesMs.Count]; latenciesMs.CopyTo(ordered); }
        Array.Sort(ordered);
        return new StreamReplayReport(units.Count, sentFrames, ordered.Length, dropped,
            Percentile(ordered, 50), Percentile(ordered, 95), Percentile(ordered, 99),
            ordered.Length > 0 ? ordered[^1] : 0, latenciesMs);
    }

    private static double Percentile(double[] sorted, double percentile) {
        if (sorted.Length == 0) return 0;
        int index = (int)Math.Ceiling(percentile / 100.0 * sorted.Length) - 1;
        return sorted[Math.Clamp(index, 0, sorted.Length - 1)];
    }

    // 检查单字节 H.264 NALU 头部：低 5 位为 nal_unit_type（5=IDR 关键帧，7=SPS，8=PPS），第 5..6 位为 nal_ref_idc（0 表示非参考帧）。
    private static void InspectNalu(byte b, ref bool hasKey, ref bool hasConfig, ref bool allVclNonReference) {
        int type = b & 0x1F;
        if (type == 5) hasKey = true;
        if (type == 7 || type == 8) hasConfig = true;
        if (type >= 1 && type <= 5 && (b & 0x60) != 0) allVclNonReference = false;
    }

    // 扫描访问单元中的 Annex B 起始码以提取帧级语义标志：非关键帧若全部为无参考 VCL 单元或处于奇数时域增强层位置，则标记为拥塞可丢弃（Droppable）。
    private static MediaFrameFlags ClassifyFrameFlags(ReadOnlySpan<byte> au, int frameIndex) {
        bool hasKey = false, hasConfig = false, allVclNonReference = true;
        int i = 0;
        while (i + 3 < au.Length) {
            if (au[i] == 0 && au[i + 1] == 0 && au[i + 2] == 1) { InspectNalu(au[i + 3], ref hasKey, ref hasConfig, ref allVclNonReference); i += 4; }
            else if (i + 4 < au.Length && au[i] == 0 && au[i + 1] == 0 && au[i + 2] == 0 && au[i + 3] == 1) { InspectNalu(au[i + 4], ref hasKey, ref hasConfig, ref allVclNonReference); i += 5; }
            else i++;
        }
        MediaFrameFlags flags = 0;
        if (hasKey) flags |= MediaFrameFlags.KeyFrame;
        if (hasConfig) flags |= MediaFrameFlags.CodecConfig;
        bool oddNonFirst = frameIndex > 0 && frameIndex % 2 == 1;
        if (!hasKey && (allVclNonReference || oddNonFirst)) flags |= MediaFrameFlags.Droppable;
        return flags;
    }
}
