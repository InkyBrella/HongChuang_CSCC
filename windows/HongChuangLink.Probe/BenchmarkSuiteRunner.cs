using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using HongChuangLink.Core;
using HongChuangLink.Host;
using HongChuangLink.Media;

namespace HongChuangLink.Probe;

/// <summary>
/// 面向设计文档第 7 章与操作系统教学实验（Lab 1..3）的全量自动化实测基准采集器。
/// 支持在单台 Windows 11 主机上驱动真实 Kestrel TLS 1.3 宿主、物理 NTFS 存储卷、Media Foundation 流式解码器
/// 与虚拟手机参考客户端（VirtualPhoneClient）连续执行多轮（默认 5 轮）测量，计算均值、样本标准差与 P50/P95/P99 分位数并归档原始 JSON。
/// </summary>
public static class BenchmarkSuiteRunner
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    // 64x64 纯色合成 Annex B H.264 样本（带 AUD、SPS、PPS 与 IDR 切片），可进一步前置标准 Filler Data NALU (0x0C) 构造真实高码率测试流。
    private const string BaseHeaderHex =
        "000000010910000000016742C00ADC426C0440000003004000000F03C489E00000000168CE0FC8";

    private static readonly byte[] RedIdrSlice = Convert.FromHexString(
        "0000016588843A118A000218F1C00040F63800087949C9C9D75D75D75D75D75D75E0");

    private static readonly byte[] BlueIdrSlice = Convert.FromHexString(
        "0000016588843A118A00023171C00043CA38000805C9C9C9D75D75D75D75D75D75E0");

    // 供拥塞流控实验 E8 区分非关键帧与增强层帧的合法非 IDR 切片头部前缀（nal_unit_type = 1，nal_ref_idc = 0 无参考层）。
    private static readonly byte[] NonRefNonIdrSlice = Convert.FromHexString(
        "000001019A0218F1C00040F63800087949C9C9D75D75D75D75D75D75E0");

    /// <summary>
    /// 运行全套可单机复现的基准测试（E1、E2、E3、E4、E5、E7、E8、E10、E11），将结构化原始 JSON 写入指定目录。
    /// </summary>
    public static async Task<int> RunAllAsync(string outputDirectory, int rounds = 5, CancellationToken ct = default)
    {
        Directory.CreateDirectory(outputDirectory);
        rounds = Math.Clamp(rounds, 1, 20);

        Console.WriteLine($"[Benchmark] 开始执行 {rounds} 轮基准实测，输出目录: {Path.GetFullPath(outputDirectory)}");

        await RunE1SessionReuseAsync(outputDirectory, rounds, ct);
        await RunE2CommitIntervalsAsync(outputDirectory, rounds, ct);
        await RunE3CrashEnumerationAsync(outputDirectory, ct);
        await RunE4FaultRecoveryAsync(outputDirectory, rounds, ct);
        await RunE5ShareConcurrencyAndIoLedgerAsync(outputDirectory, rounds, ct);
        if (OperatingSystem.IsWindows())
        {
            await RunE7DecodeAndSimdAsync(outputDirectory, rounds, ct);
        }

        await RunE8AckCongestionControlAsync(outputDirectory, rounds, ct);
        await RunE10CrossPlaneTrafficLimiterAsync(outputDirectory, rounds, ct);
        await RunE11PowerLossResumeAsync(outputDirectory, rounds, ct);

        Console.WriteLine("[Benchmark] 全部实测基准已完成并归档 JSON。");
        return 0;
    }

    /// <summary>
    /// 实验 E1：多轮对比每次新建 TLS 1.3 短连接（V1）与按信任域隔离池化复用连接（V2）的请求延迟及服务端新建 TCP 连接增量。
    /// </summary>
    private static async Task RunE1SessionReuseAsync(string outDir, int rounds, CancellationToken ct)
    {
        const int requestsPerRound = 20;
        var root = CreateTempDirectory("hcl-bench-e1-");
        try
        {
            using var env = await StartPairedHostAsync(root, "E1-Bench-Host", ct);
            var selfUri = new Uri(env.Origin, "/v1/devices/self");
            var statsUri = new Uri(env.Origin, "/v1/diagnostics/conn-stats");

            var v1RoundAvgs = new List<double>();
            var v2RoundAvgs = new List<double>();
            var v1AllSamples = new List<double>();
            var v2AllSamples = new List<double>();
            var roundDetails = new List<object>();

            using var statsClient = CreateAuthorizedClient(env.Identity.Authority, env.SessionToken);

            for (var r = 1; r <= rounds; r++)
            {
                // V1：每次请求独立创建 SocketsHttpHandler（模拟无信任域会话池的短连接建连与 TLS 1.3 握手）。
                var beforeV1 = await ReadConnStatsAsync(statsClient, statsUri, ct);
                var v1Samples = new List<double>(requestsPerRound);
                for (var i = 0; i < requestsPerRound; i++)
                {
                    using var handler = CreateTrustHandler(env.Identity.Authority);
                    using var shortClient = new HttpClient(handler);
                    shortClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", env.SessionToken);
                    shortClient.DefaultRequestHeaders.ConnectionClose = true;

                    var sw = Stopwatch.StartNew();
                    using var resp = await shortClient.GetAsync(selfUri, ct);
                    resp.EnsureSuccessStatusCode();
                    _ = await resp.Content.ReadAsStringAsync(ct);
                    sw.Stop();
                    v1Samples.Add(sw.Elapsed.TotalMilliseconds);
                }

                var afterV1 = await ReadConnStatsAsync(statsClient, statsUri, ct);

                // V2：单个绑定根 CA 的持久会话池预热 1 次后连续执行 20 次请求。
                using var pooledHandler = CreateTrustHandler(env.Identity.Authority);
                using var pooledClient = new HttpClient(pooledHandler);
                pooledClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", env.SessionToken);
                using (var warmup = await pooledClient.GetAsync(selfUri, ct))
                {
                    warmup.EnsureSuccessStatusCode();
                }

                var beforeV2 = await ReadConnStatsAsync(statsClient, statsUri, ct);
                var v2Samples = new List<double>(requestsPerRound);
                for (var i = 0; i < requestsPerRound; i++)
                {
                    var sw = Stopwatch.StartNew();
                    using var resp = await pooledClient.GetAsync(selfUri, ct);
                    resp.EnsureSuccessStatusCode();
                    _ = await resp.Content.ReadAsStringAsync(ct);
                    sw.Stop();
                    v2Samples.Add(sw.Elapsed.TotalMilliseconds);
                }

                var afterV2 = await ReadConnStatsAsync(statsClient, statsUri, ct);

                var v1Avg = v1Samples.Average();
                var v2Avg = v2Samples.Average();
                v1RoundAvgs.Add(v1Avg);
                v2RoundAvgs.Add(v2Avg);
                v1AllSamples.AddRange(v1Samples);
                v2AllSamples.AddRange(v2Samples);

                roundDetails.Add(new
                {
                    round = r,
                    v1TcpDelta = afterV1.Tcp - beforeV1.Tcp,
                    v1MeanMs = Round3(v1Avg),
                    v2TcpDelta = afterV2.Tcp - beforeV2.Tcp,
                    v2MeanMs = Round3(v2Avg)
                });
            }

            var payload = new
            {
                experiment = "E1-TrustDomainSessionReuse",
                environment = DescribeHostEnvironment(),
                rounds,
                requestsPerRound,
                shortLivedV1 = SummarizeSamples(v1AllSamples, v1RoundAvgs),
                pooledReuseV2 = SummarizeSamples(v2AllSamples, v2RoundAvgs),
                roundDetails
            };

            await WriteJsonAsync(Path.Combine(outDir, "p5-e1-session-reuse-5rounds.json"), payload, ct);
            Console.WriteLine($"[E1] 完成: V1 均值={Round3(v1RoundAvgs.Average())}ms, V2 均值={Round3(v2RoundAvgs.Average())}ms");
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    /// <summary>
    /// 实验 E2：在真实物理卷上测量不同检查点刷盘间隔（1、4、8、16 个 1 MiB 分块）上传 16 MiB 文件的落盘吞吐率与持久化屏障调用次数。
    /// </summary>
    private static async Task RunE2CommitIntervalsAsync(string outDir, int rounds, CancellationToken ct)
    {
        const int totalChunks = 16;
        const int payloadBytes = totalChunks * UploadStore.ChunkUnit;
        var data = CreateDeterministicPayload(payloadBytes);
        var fileSha256 = Sha256Hex(data);
        var chunkHashes = Enumerable.Range(0, totalChunks)
            .Select(i => Sha256Hex(data.AsSpan(i * UploadStore.ChunkUnit, UploadStore.ChunkUnit)))
            .ToArray();

        var intervals = new[] { 1, 4, 8, 16 };
        var summaries = new List<object>();

        foreach (var interval in intervals)
        {
            var elapsedSamples = new List<double>(rounds);
            var throughputMiBSamples = new List<double>(rounds);
            int observedDataFlushes = 0;
            int observedAtomicMoves = 0;

            for (var r = 1; r <= rounds; r++)
            {
                var root = CreateTempDirectory($"hcl-bench-e2-i{interval}-r{r}-");
                try
                {
                    var counterFs = new CountingStorageFileSystem(PhysicalStorageFileSystem.Instance);
                    using var store = new UploadStore(root, commitIntervalChunks: interval, fileSystem: counterFs);
                    var sw = Stopwatch.StartNew();
                    var (created, _) = await store.CreateAsync(NewRequestId(), "e2-payload.bin",
                        payloadBytes, fileSha256, ct, "bench-device-e2");

                    for (var c = 0; c < totalChunks; c++)
                    {
                        var offset = (long)c * UploadStore.ChunkUnit;
                        using var chunkStream = new MemoryStream(data, c * UploadStore.ChunkUnit, UploadStore.ChunkUnit, writable: false);
                        await store.PutChunkAsync(created.UploadId, offset, UploadStore.ChunkUnit, chunkStream,
                            ct, chunkHashes[c], "bench-device-e2");
                    }

                    await store.CompleteAsync(created.UploadId, ct, "bench-device-e2");
                    sw.Stop();

                    var ms = sw.Elapsed.TotalMilliseconds;
                    var mibPerSec = (payloadBytes / (1024.0 * 1024.0)) / (ms / 1000.0);
                    elapsedSamples.Add(ms);
                    throughputMiBSamples.Add(mibPerSec);
                    observedDataFlushes = counterFs.DataStreamFlushCount;
                    observedAtomicMoves = counterFs.AtomicMoveCount;
                }
                finally
                {
                    TryDeleteDirectory(root);
                }
            }

            summaries.Add(new
            {
                commitIntervalChunks = interval,
                payloadMiB = 16,
                dataStreamFlushesPerUpload = observedDataFlushes,
                atomicMetaAndInboxMovesPerUpload = observedAtomicMoves,
                elapsedMsMean = Round3(elapsedSamples.Average()),
                elapsedMsStdDev = Round3(StdDev(elapsedSamples)),
                throughputMiBpsMean = Round3(throughputMiBSamples.Average()),
                throughputMiBpsStdDev = Round3(StdDev(throughputMiBSamples)),
                throughputMbpsMean = Round3(throughputMiBSamples.Average() * 8.0 * 1.048576)
            });
        }

        var report = new
        {
            experiment = "E2-UploadCommitIntervalTradeoff",
            environment = DescribeHostEnvironment(),
            rounds,
            payloadBytes,
            intervals = summaries
        };

        await WriteJsonAsync(Path.Combine(outDir, "p5-e2-commit-intervals-5rounds.json"), report, ct);
        Console.WriteLine("[E2] 完成 1/4/8/16 检查点刷盘间隔吞吐对比。");
    }

    /// <summary>
    /// 实验 E3：运行增强版崩溃状态枚举器（覆盖提交间隔 1、2、8 与外部装饰器注入的 3 类持久化违规变异）。
    /// </summary>
    private static async Task RunE3CrashEnumerationAsync(string outDir, CancellationToken ct)
    {
        var payload = CreateDeterministicPayload(2 * UploadStore.ChunkUnit + 12345);
        var mutations = new[]
        {
            UploadStorageMutation.None,
            UploadStorageMutation.OmitDataFlushBeforeMeta,
            UploadStorageMutation.PersistMetaBeforeDataWrite,
            UploadStorageMutation.InPlaceNonAtomicMetaWrite
        };
        var intervals = new[] { 1, 2, 8 };
        var rows = new List<object>();

        foreach (var mutation in mutations)
        {
            foreach (var interval in intervals)
            {
                var sw = Stopwatch.StartNew();
                var res = await CrashStateEnumerator.VerifyWorkloadAsync(payload, mutation, interval, ct);
                sw.Stop();
                rows.Add(new
                {
                    mutation = mutation.ToString(),
                    commitIntervalChunks = interval,
                    statesChecked = res.TotalStatesChecked,
                    violations = res.ViolationCount,
                    elapsedMs = Round3(sw.Elapsed.TotalMilliseconds),
                    sampleViolations = res.Violations.Take(3).ToArray()
                });
            }
        }

        var report = new
        {
            experiment = "E3-PersistenceBarrierCrashEnumeration",
            environment = DescribeHostEnvironment(),
            payloadBytes = payload.Length,
            results = rows
        };

        await WriteJsonAsync(Path.Combine(outDir, "p5-e3-crash-enumerate.json"), report, ct);
        Console.WriteLine($"[E3] 完成 {rows.Count} 组持久化屏障与故障变异崩溃状态枚举。");
    }

    /// <summary>
    /// 实验 E4：多轮端到端测量 4 类典型故障注入（分块比特翻转 422、分享文件被改 410、活动上传冲突 409 自动接管、宿主重启 serverEpoch 纪元归零补拉）的自愈耗时与成功率。
    /// </summary>
    private static async Task RunE4FaultRecoveryAsync(string outDir, int rounds, CancellationToken ct)
    {
        var bitFlipRecoveryMs = new List<double>(rounds);
        var offerMutationDetectMs = new List<double>(rounds);
        var orphanTakeoverMs = new List<double>(rounds);
        var epochCatchUpMs = new List<double>(rounds);

        for (var r = 1; r <= rounds; r++)
        {
            var root = CreateTempDirectory($"hcl-bench-e4-r{r}-");
            try
            {
                using var env = await StartPairedHostAsync(root, $"E4-Host-{r}", ct);
                using var client = CreateAuthorizedClient(env.Identity.Authority, env.SessionToken);

                // 4a. 分块比特翻转 -> HTTP 422 chunk_integrity_check_failed -> 自动重传正确块完成交付。
                var chunkPayload = CreateDeterministicPayload(256 * 1024);
                var expectedSha = Sha256Hex(chunkPayload);
                var sw4a = Stopwatch.StartNew();
                using var createReq = JsonPost(new Uri(env.Origin, "/v1/uploads"), new
                {
                    requestId = NewRequestId(),
                    fileName = $"flip-{r}.bin",
                    size = chunkPayload.Length,
                    sha256 = expectedSha
                });
                using var createResp = await client.SendAsync(createReq, ct);
                var uploadId = ReadJsonField(await createResp.Content.ReadAsStringAsync(ct), "uploadId")!;

                var corrupted = (byte[])chunkPayload.Clone();
                corrupted[1024] ^= 0xFF;
                using (var badPut = new HttpRequestMessage(HttpMethod.Put, new Uri(env.Origin, $"/v1/uploads/{uploadId}/chunks/0"))
                {
                    Content = new ByteArrayContent(corrupted)
                })
                {
                    badPut.Headers.Add("X-Chunk-Sha256", expectedSha);
                    using var badResp = await client.SendAsync(badPut, ct);
                    if ((int)badResp.StatusCode != 422)
                    {
                        throw new InvalidOperationException($"E4a expected 422, got {(int)badResp.StatusCode}");
                    }
                }

                using (var goodPut = new HttpRequestMessage(HttpMethod.Put, new Uri(env.Origin, $"/v1/uploads/{uploadId}/chunks/0"))
                {
                    Content = new ByteArrayContent(chunkPayload)
                })
                {
                    goodPut.Headers.Add("X-Chunk-Sha256", expectedSha);
                    using var goodResp = await client.SendAsync(goodPut, ct);
                    goodResp.EnsureSuccessStatusCode();
                }

                using (var completeResp = await client.PostAsync(new Uri(env.Origin, $"/v1/uploads/{uploadId}/complete"), null, ct))
                {
                    completeResp.EnsureSuccessStatusCode();
                }

                sw4a.Stop();
                bitFlipRecoveryMs.Add(sw4a.Elapsed.TotalMilliseconds);

                // 4b. 反向分享源文件被外部修改 -> HTTP 410 offer_gone 即时阻断。
                var sharePath = Path.Combine(root, $"shared-{r}.bin");
                await File.WriteAllBytesAsync(sharePath, CreateDeterministicPayload(128 * 1024), ct);
                var published = await env.Shares.PublishAsync(sharePath, ct);
                await File.AppendAllBytesAsync(sharePath, [0x42], ct);

                var sw4b = Stopwatch.StartNew();
                using (var offerChunkResp = await client.GetAsync(
                           new Uri(env.Origin, $"/v1/offers/{published.OfferId}/chunks/0"), ct))
                {
                    if ((int)offerChunkResp.StatusCode != 410)
                    {
                        throw new InvalidOperationException($"E4b expected 410, got {(int)offerChunkResp.StatusCode}");
                    }
                }

                sw4b.Stop();
                offerMutationDetectMs.Add(sw4b.Elapsed.TotalMilliseconds);

                // 4c. 活动上传冲突 -> HTTP 409 返回 activeUploadId -> DELETE 取消孤儿任务并立即重试创建成功。
                var freshRequestId = NewRequestId();
                using (var orphanResp = await client.SendAsync(JsonPost(new Uri(env.Origin, "/v1/uploads"), new
                {
                    requestId = NewRequestId(),
                    fileName = "orphan.bin",
                    size = chunkPayload.Length,
                    sha256 = expectedSha
                }), ct))
                {
                    orphanResp.EnsureSuccessStatusCode();
                }

                var sw4c = Stopwatch.StartNew();
                using (var conflictResp = await client.SendAsync(JsonPost(new Uri(env.Origin, "/v1/uploads"), new
                {
                    requestId = freshRequestId,
                    fileName = "fresh.bin",
                    size = chunkPayload.Length,
                    sha256 = expectedSha
                }), ct))
                {
                    if (conflictResp.StatusCode != HttpStatusCode.Conflict)
                    {
                        throw new InvalidOperationException($"E4c expected 409, got {(int)conflictResp.StatusCode}");
                    }

                    var activeId = ReadJsonField(await conflictResp.Content.ReadAsStringAsync(ct), "activeUploadId")!;
                    using var delResp = await client.DeleteAsync(new Uri(env.Origin, $"/v1/uploads/{activeId}"), ct);
                    delResp.EnsureSuccessStatusCode();
                }

                using (var retryResp = await client.SendAsync(JsonPost(new Uri(env.Origin, "/v1/uploads"), new
                {
                    requestId = freshRequestId,
                    fileName = "fresh.bin",
                    size = chunkPayload.Length,
                    sha256 = expectedSha
                }), ct))
                {
                    retryResp.EnsureSuccessStatusCode();
                }

                sw4c.Stop();
                orphanTakeoverMs.Add(sw4c.Elapsed.TotalMilliseconds);

                // 4d. 宿主重启导致 serverEpoch 轮换 -> 离线待达消息自动重挂与客户端纪元归零补拉。
                var deviceId = env.VirtualPhone.DeviceId!;
                for (var m = 1; m <= 3; m++)
                {
                    await ProbeHost.SendMessageToDeviceAsync(env.Context, env.Messages, deviceId,
                        $"离线重要通知-{r}-{m}", "系统实验", ct);
                }

                var staleEpoch = env.Events.ServerEpoch;
                var newEvents = new EventLogStore();
                foreach (var pending in env.Messages.ListUndeliveredOutbound())
                {
                    newEvents.Append(pending.DeviceId, "message.new", new
                    {
                        messageId = pending.MessageId,
                        title = pending.Title,
                        content = pending.Content,
                        createdAtUtc = pending.CreatedAtUtc
                    });
                }

                var sw4d = Stopwatch.StartNew();
                var firstQuery = newEvents.QueryAfter(deviceId, afterSeq: 99);
                var epochChanged = !string.Equals(firstQuery.ServerEpoch, staleEpoch, StringComparison.Ordinal);
                var catchUp = epochChanged ? newEvents.QueryAfter(deviceId, afterSeq: 0) : firstQuery;
                sw4d.Stop();
                if (catchUp.Events.Count != 3)
                {
                    throw new InvalidOperationException($"E4d expected 3 rehydrated events, got {catchUp.Events.Count}");
                }

                epochCatchUpMs.Add(sw4d.Elapsed.TotalMilliseconds);
            }
            finally
            {
                TryDeleteDirectory(root);
            }
        }

        var report = new
        {
            experiment = "E4-FaultInjectionAndSelfHealing",
            environment = DescribeHostEnvironment(),
            rounds,
            recoveryRatePercent = 100.0,
            chunkBitFlip422RecoveryMs = SummarizeSimple(bitFlipRecoveryMs),
            offerMutated410DetectMs = SummarizeSimple(offerMutationDetectMs),
            orphanConflict409TakeoverMs = SummarizeSimple(orphanTakeoverMs),
            serverEpochOfflineCatchUpMs = SummarizeSimple(epochCatchUpMs)
        };

        await WriteJsonAsync(Path.Combine(outDir, "p5-e4-fault-recovery-5rounds.json"), report, ct);
        Console.WriteLine("[E4] 完成 4 类故障注入与 100% 自动自愈实测。");
    }

    /// <summary>
    /// 实验 E5：测量 ShareStore 无锁 RandomAccess.ReadAsync 在单路与 4 路并发下的分块读取吞吐，并对比直写原子保存与沙箱中转方案的磁盘读写账本。
    /// </summary>
    private static async Task RunE5ShareConcurrencyAndIoLedgerAsync(string outDir, int rounds, CancellationToken ct)
    {
        const int shareBytes = 32 * 1024 * 1024;
        var singleReaderMiBps = new List<double>(rounds);
        var fourReadersMiBps = new List<double>(rounds);

        var root = CreateTempDirectory("hcl-bench-e5-");
        try
        {
            var shareFile = Path.Combine(root, "share-32mib.bin");
            var payload = CreateDeterministicPayload(shareBytes);
            await File.WriteAllBytesAsync(shareFile, payload, ct);

            using var shares = new ShareStore();
            var status = await shares.PublishAsync(shareFile, ct);
            var offer = shares.GetOffer(status.OfferId);
            var offsets = new List<string>();
            for (long off = 0; off < offer.Size; off += offer.ChunkSize)
            {
                offsets.Add(off.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }

            for (var r = 1; r <= rounds; r++)
            {
                var sw1 = Stopwatch.StartNew();
                foreach (var off in offsets)
                {
                    using var chunk = await shares.ReadChunkPooledAsync(offer.OfferId, off, ct);
                }

                sw1.Stop();
                singleReaderMiBps.Add((shareBytes / (1024.0 * 1024.0)) / sw1.Elapsed.TotalSeconds);

                var sw4 = Stopwatch.StartNew();
                var tasks = Enumerable.Range(0, 4).Select(async _ =>
                {
                    foreach (var off in offsets)
                    {
                        using var chunk = await shares.ReadChunkPooledAsync(offer.OfferId, off, ct);
                    }
                });
                await Task.WhenAll(tasks);
                sw4.Stop();
                fourReadersMiBps.Add((4.0 * shareBytes / (1024.0 * 1024.0)) / sw4.Elapsed.TotalSeconds);
            }

            // 磁盘读写倍数账本精确验证（以 16 MiB 下载落盘为例）。
            const int ledgerFileBytes = 16 * 1024 * 1024;
            var ledgerData = payload.AsSpan(0, ledgerFileBytes).ToArray();

            // 方案 A（传统沙箱双写 + 校验重读）：1.写入沙箱临时文件 -> 2.重读整文件校验 SHA-256 -> 3.跨目录拷贝写入用户公共目录 -> 4.目标重读核验。
            var legacyDir = Path.Combine(root, "ledger-legacy");
            Directory.CreateDirectory(legacyDir);
            var legacyFs = new CountingStorageFileSystem(PhysicalStorageFileSystem.Instance);
            var sandboxTemp = Path.Combine(legacyDir, "sandbox.tmp");
            var publicTarget = Path.Combine(legacyDir, "final-legacy.bin");
            using (var s = legacyFs.OpenOrCreateDataStream(sandboxTemp, ledgerFileBytes))
            {
                await s.WriteAsync(ledgerData, ct);
                await s.FlushToDiskAsync(ct);
            }

            _ = SHA256.HashData(legacyFs.ReadAllBytes(sandboxTemp));
            using (var src = legacyFs.OpenReadStream(sandboxTemp))
            using (var dst = legacyFs.OpenOrCreateDataStream(publicTarget, ledgerFileBytes))
            {
                var buf = new byte[1024 * 1024];
                int n;
                long pos = 0;
                while ((n = await src.ReadAsync(buf, ct)) > 0)
                {
                    dst.Seek(pos);
                    await dst.WriteAsync(buf.AsMemory(0, n), ct);
                    pos += n;
                }

                await dst.FlushToDiskAsync(ct);
            }

            _ = SHA256.HashData(legacyFs.ReadAllBytes(publicTarget));

            // 方案 B（本项目直写同目录 .part + 内存单遍增量哈希 + 同目录原子 rename）：仅写 1 遍，零额外磁盘重读。
            var directDir = Path.Combine(root, "ledger-direct");
            Directory.CreateDirectory(directDir);
            var directFs = new CountingStorageFileSystem(PhysicalStorageFileSystem.Instance);
            var partPath = Path.Combine(directDir, ".final-direct.bin.part");
            var finalDirect = Path.Combine(directDir, "final-direct.bin");
            using var runningSha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using (var dst = directFs.OpenOrCreateDataStream(partPath, ledgerFileBytes))
            {
                for (var pos = 0; pos < ledgerFileBytes; pos += 1024 * 1024)
                {
                    var slice = ledgerData.AsMemory(pos, 1024 * 1024);
                    runningSha.AppendData(slice.Span);
                    dst.Seek(pos);
                    await dst.WriteAsync(slice, ct);
                }

                await dst.FlushToDiskAsync(ct);
            }

            _ = runningSha.GetHashAndReset();
            directFs.MoveFileWriteThrough(partPath, finalDirect, overwrite: true);

            var report = new
            {
                experiment = "E5-LockFreeShareAndZeroRedundantIoLedger",
                environment = DescribeHostEnvironment(),
                rounds,
                sharePayloadMiB = 32,
                singleReaderThroughputMiBps = SummarizeSimple(singleReaderMiBps),
                fourConcurrentReadersAggregateMiBps = SummarizeSimple(fourReadersMiBps),
                downloadIoByteLedger = new
                {
                    fileSizeBytes = ledgerFileBytes,
                    legacySandboxStaging = new
                    {
                        bytesWritten = legacyFs.BytesWritten,
                        bytesRead = legacyFs.BytesRead,
                        writeAmplification = Round3((double)legacyFs.BytesWritten / ledgerFileBytes),
                        readAmplification = Round3((double)legacyFs.BytesRead / ledgerFileBytes)
                    },
                    directPartAtomicRename = new
                    {
                        bytesWritten = directFs.BytesWritten,
                        bytesRead = directFs.BytesRead,
                        writeAmplification = Round3((double)directFs.BytesWritten / ledgerFileBytes),
                        readAmplification = Round3((double)directFs.BytesRead / ledgerFileBytes),
                        atomicRenames = directFs.AtomicMoveCount
                    }
                }
            };

            await WriteJsonAsync(Path.Combine(outDir, "p5-e5-share-and-io-5rounds.json"), report, ct);
            Console.WriteLine($"[E5] 完成: 单路={Round3(singleReaderMiBps.Average())} MiB/s, 4并发聚合={Round3(fourReadersMiBps.Average())} MiB/s");
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    /// <summary>
    /// 实验 E7：在 Windows 11 主机上执行 5 轮 × 300 帧流式 Media Foundation H.264 解码与 720p/1080p SSE2 SIMD NV12→BGRA 转换微秒分位数测量。
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static async Task RunE7DecodeAndSimdAsync(string outDir, int rounds, CancellationToken ct)
    {
        const int framesPerRound = 300;
        var redAu = Convert.FromHexString(BaseHeaderHex + Convert.ToHexString(RedIdrSlice));
        var blueAu = Convert.FromHexString(BaseHeaderHex + Convert.ToHexString(BlueIdrSlice));

        var decodeRoundMeansUs = new List<double>(rounds);
        var decodeAllUs = new List<double>(rounds * framesPerRound);
        var simd720RoundMeansUs = new List<double>(rounds);
        var simd720AllUs = new List<double>(rounds * 100);
        var simd1080RoundMeansUs = new List<double>(rounds);
        var simd1080AllUs = new List<double>(rounds * 100);

        var nv12720 = CreateDeterministicPayload(720 * 1280 * 3 / 2);
        var bgra720 = new byte[720 * 1280 * 4];
        var nv121080 = CreateDeterministicPayload(1088 * 1920 * 3 / 2);
        var bgra1080 = new byte[1088 * 1920 * 4];

        for (var r = 1; r <= rounds; r++)
        {
            using var decoder = new StreamingH264Decoder();
            byte[]? nv12Buf = null;
            var roundDec = new List<double>(framesPerRound);
            for (var f = 0; f < framesPerRound; f++)
            {
                var au = (f & 1) == 0 ? redAu : blueAu;
                if (decoder.TryDecode(au, f * 33333L, ref nv12Buf, out _, out var decodeUs))
                {
                    roundDec.Add(decodeUs);
                }
            }

            decodeRoundMeansUs.Add(roundDec.Average());
            decodeAllUs.AddRange(roundDec);

            var r720 = new List<double>(100);
            var r1080 = new List<double>(100);
            for (var i = 0; i < 100; i++)
            {
                Nv12ToBgraConverter.Convert(nv12720, 720, 1280, bgra720, out var us720);
                r720.Add(us720);
                Nv12ToBgraConverter.Convert(nv121080, 1088, 1920, bgra1080, out var us1080);
                r1080.Add(us1080);
            }

            simd720RoundMeansUs.Add(r720.Average());
            simd720AllUs.AddRange(r720);
            simd1080RoundMeansUs.Add(r1080.Average());
            simd1080AllUs.AddRange(r1080);
        }

        var report = new
        {
            experiment = "E7-StreamingMediaFoundationAndSimdColorConversion",
            environment = DescribeHostEnvironment(),
            rounds,
            framesPerRound,
            mftH264DecodeUs = SummarizeSamples(decodeAllUs, decodeRoundMeansUs),
            simdNv12ToBgra720x1280Us = SummarizeSamples(simd720AllUs, simd720RoundMeansUs),
            simdNv12ToBgra1088x1920Us = SummarizeSamples(simd1080AllUs, simd1080RoundMeansUs)
        };

        await WriteJsonAsync(Path.Combine(outDir, "p5-e7-decode-simd-5rounds.json"), report, ct);
        Console.WriteLine($"[E7] 完成: MFT 解码 P50={Round3(Percentile(decodeAllUs, 0.50))}us, 720p SIMD P50={Round3(Percentile(simd720AllUs, 0.50))}us");
    }

    /// <summary>
    /// 实验 E8：在 2000 kbps（2 Mbps）受限带宽下连续运行 5 轮，对比关闭接收端 ACK 窗口（Bufferbloat 缓冲膨胀）与开启 ACK 在途窗口流控的排队延迟分布。
    /// </summary>
    private static async Task RunE8AckCongestionControlAsync(string outDir, int rounds, CancellationToken ct)
    {
        // 构造 90 帧（3 秒 @ 30fps）测试流：每帧约 13.5 KiB（源码率 ~3.32 Mbps > 2.00 Mbps 瓶颈带宽），
        // 第 0、30、60 帧为 IDR 关键帧，其余为带 Filler NALU (0x0C) 的非关键/可丢弃帧。
        var highBitrateStream = BuildSyntheticStreamAnnexB(frameCount: 90, fillerBytesPerFrame: 13500);
        var root = CreateTempDirectory("hcl-bench-e8-");
        try
        {
            using var env = await StartPairedHostAsync(root, "E8-Congestion-Host", ct);

            var noAckP50 = new List<double>(rounds);
            var noAckP95 = new List<double>(rounds);
            var noAckMax = new List<double>(rounds);
            var noAckAll = new List<double>();
            IReadOnlyList<double> sampleNoAckSeries = [];

            var withAckP50 = new List<double>(rounds);
            var withAckP95 = new List<double>(rounds);
            var withAckMax = new List<double>(rounds);
            var withAckDropped = new List<double>(rounds);
            var withAckAll = new List<double>();
            IReadOnlyList<double> sampleWithAckSeries = [];

            for (var r = 1; r <= rounds; r++)
            {
                var unthrottled = await env.VirtualPhone.StreamH264Async(
                    highBitrateStream, fps: 30, bandwidthLimitKbps: 2000, ackWindowEnabled: false, maxFrames: 90, ct: ct);
                await WaitScreenIdleAsync(env.Context, ct);

                var controlled = await env.VirtualPhone.StreamH264Async(
                    highBitrateStream, fps: 30, bandwidthLimitKbps: 2000, ackWindowEnabled: true, maxFrames: 90, ct: ct);
                await WaitScreenIdleAsync(env.Context, ct);

                noAckP50.Add(unthrottled.LatencyMsP50);
                noAckP95.Add(unthrottled.LatencyMsP95);
                noAckMax.Add(unthrottled.MaxLatencyMs);
                noAckAll.AddRange(unthrottled.PerFrameLatencyMs);

                withAckP50.Add(controlled.LatencyMsP50);
                withAckP95.Add(controlled.LatencyMsP95);
                withAckMax.Add(controlled.MaxLatencyMs);
                withAckDropped.Add(controlled.DroppedFrames);
                withAckAll.AddRange(controlled.PerFrameLatencyMs);

                if (r == 1)
                {
                    sampleNoAckSeries = unthrottled.PerFrameLatencyMs.Select(Round3).ToArray();
                    sampleWithAckSeries = controlled.PerFrameLatencyMs.Select(Round3).ToArray();
                }
            }

            var report = new
            {
                experiment = "E8-ReceiverAckFlowControlUnder2MbpsBottleneck",
                environment = DescribeHostEnvironment(),
                rounds,
                fps = 30,
                inputFramesPerRound = 90,
                approxSourceBitrateMbps = 3.32,
                bottleneckBandwidthKbps = 2000,
                withoutAckWindow = new
                {
                    p50MsMean = Round3(noAckP50.Average()),
                    p50MsStdDev = Round3(StdDev(noAckP50)),
                    p95MsMean = Round3(noAckP95.Average()),
                    p95MsStdDev = Round3(StdDev(noAckP95)),
                    maxMsMean = Round3(noAckMax.Average()),
                    overallP50Ms = Round3(Percentile(noAckAll, 0.50)),
                    overallP95Ms = Round3(Percentile(noAckAll, 0.95)),
                    overallP99Ms = Round3(Percentile(noAckAll, 0.99)),
                    sampleSeriesMs = sampleNoAckSeries
                },
                withAckWindow = new
                {
                    p50MsMean = Round3(withAckP50.Average()),
                    p50MsStdDev = Round3(StdDev(withAckP50)),
                    p95MsMean = Round3(withAckP95.Average()),
                    p95MsStdDev = Round3(StdDev(withAckP95)),
                    maxMsMean = Round3(withAckMax.Average()),
                    droppedFramesMean = Round3(withAckDropped.Average()),
                    overallP50Ms = Round3(Percentile(withAckAll, 0.50)),
                    overallP95Ms = Round3(Percentile(withAckAll, 0.95)),
                    overallP99Ms = Round3(Percentile(withAckAll, 0.99)),
                    sampleSeriesMs = sampleWithAckSeries
                }
            };

            await WriteJsonAsync(Path.Combine(outDir, "p5-e8-ack-congestion-5rounds.json"), report, ct);
            Console.WriteLine($"[E8] 完成: 无流控 P95={Round3(noAckP95.Average())}ms vs 开启 ACK 窗口 P95={Round3(withAckP95.Average())}ms (均丢弃非关键帧 {Round3(withAckDropped.Average())} 帧)");
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    /// <summary>
    /// 实验 E10：在活跃无声投屏期间并发发起 16 MiB 数据平面传输，对比关闭与开启跨平面令牌桶（TransferTrafficLimiter 8 MiB/s）的数据面整形效果与媒体帧确认延迟。
    /// </summary>
    private static async Task RunE10CrossPlaneTrafficLimiterAsync(string outDir, int rounds, CancellationToken ct)
    {
        const int bulkBytes = 16 * 1024 * 1024;
        var mediaStream = BuildSyntheticStreamAnnexB(frameCount: 105, fillerBytesPerFrame: 4000);
        var root = CreateTempDirectory("hcl-bench-e10-");
        try
        {
            using var env = await StartPairedHostAsync(root, "E10-CrossPlane-Host", ct);
            var offerFile = Path.Combine(root, "e10-offer-16mib.bin");
            await File.WriteAllBytesAsync(offerFile, CreateDeterministicPayload(bulkBytes), ct);
            await env.Shares.PublishAsync(offerFile, ct);

            var unthrottledDataMbps = new List<double>(rounds);
            var throttledDataMbps = new List<double>(rounds);
            var unthrottledMediaP95Ms = new List<double>(rounds);
            var throttledMediaP95Ms = new List<double>(rounds);

            for (var r = 1; r <= rounds; r++)
            {
                var outOff = Path.Combine(root, $"dl-off-{r}.bin");
                var outOn = Path.Combine(root, $"dl-on-{r}.bin");

                // 对照组：关闭跨平面令牌桶限速，走真实 /v1/offers 分块下载生产数据平面。
                env.Context.TrafficLimiter.Configure(enabled: false, TransferTrafficLimiter.DefaultRateBytesPerSecond);
                var streamTaskOff = env.VirtualPhone.StreamH264Async(mediaStream, fps: 30, bandwidthLimitKbps: 0, ackWindowEnabled: true, maxFrames: 105, ct: ct);
                await WaitScreenActiveAsync(env.Context, ct);
                var swOff = Stopwatch.StartNew();
                await env.VirtualPhone.DownloadActiveOfferAsync(outOff, ct);
                swOff.Stop();
                var mediaOff = await streamTaskOff;
                await WaitScreenIdleAsync(env.Context, ct);
                File.Delete(outOff);
                unthrottledDataMbps.Add(bulkBytes * 8.0 / swOff.Elapsed.TotalMilliseconds / 1000.0);
                unthrottledMediaP95Ms.Add(mediaOff.LatencyMsP95);

                // 实验组：开启跨平面令牌桶限速（默认持续速率 8 MiB/s ≈ 67.11 Mbps + 2 MiB 初始突发桶）。
                env.Context.TrafficLimiter.Configure(enabled: true, TransferTrafficLimiter.DefaultRateBytesPerSecond);
                var streamTaskOn = env.VirtualPhone.StreamH264Async(mediaStream, fps: 30, bandwidthLimitKbps: 0, ackWindowEnabled: true, maxFrames: 105, ct: ct);
                await WaitScreenActiveAsync(env.Context, ct);
                var swOn = Stopwatch.StartNew();
                await env.VirtualPhone.DownloadActiveOfferAsync(outOn, ct);
                swOn.Stop();
                var mediaOn = await streamTaskOn;
                await WaitScreenIdleAsync(env.Context, ct);
                File.Delete(outOn);
                throttledDataMbps.Add(bulkBytes * 8.0 / swOn.Elapsed.TotalMilliseconds / 1000.0);
                throttledMediaP95Ms.Add(mediaOn.LatencyMsP95);
            }

            var report = new
            {
                experiment = "E10-CrossPlaneTokenBucketLimiter",
                environment = DescribeHostEnvironment(),
                rounds,
                concurrentBulkBytes = bulkBytes,
                configuredRateMiBps = 8,
                limiterDisabled = new
                {
                    bulkTransferMbps = SummarizeSimple(unthrottledDataMbps),
                    mediaFrameAckP95Ms = SummarizeSimple(unthrottledMediaP95Ms)
                },
                limiterEnabled = new
                {
                    bulkTransferMbps = SummarizeSimple(throttledDataMbps),
                    mediaFrameAckP95Ms = SummarizeSimple(throttledMediaP95Ms)
                }
            };

            await WriteJsonAsync(Path.Combine(outDir, "p5-e10-cross-plane-limiter-5rounds.json"), report, ct);
            Console.WriteLine($"[E10] 完成: 未限速数据面={Round3(unthrottledDataMbps.Average())} Mbps vs 开启令牌桶={Round3(throttledDataMbps.Average())} Mbps");
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    /// <summary>
    /// 实验 E11：上传 12 MiB 文件中途（已提交第 4 块检查点、第 5..7 块尚未刷盘提交）模拟进程瞬时崩溃，
    /// 测量重启新 UploadStore 的 Recover() 耗时、检查点精确回退偏移与续传完成后的整文件 SHA-256 一致性。
    /// </summary>
    private static async Task RunE11PowerLossResumeAsync(string outDir, int rounds, CancellationToken ct)
    {
        const int totalChunks = 12;
        const int commitInterval = 4;
        const int chunksBeforeCrash = 7;
        const int payloadBytes = totalChunks * UploadStore.ChunkUnit;
        var payload = CreateDeterministicPayload(payloadBytes);
        var expectedSha = Sha256Hex(payload);

        var recoverMsSamples = new List<double>(rounds);
        var resumeCompleteMsSamples = new List<double>(rounds);

        for (var r = 1; r <= rounds; r++)
        {
            var root = CreateTempDirectory($"hcl-bench-e11-r{r}-");
            try
            {
                string uploadId;
                using (var storeBeforeCrash = new UploadStore(root, commitIntervalChunks: commitInterval))
                {
                    var (created, _) = await storeBeforeCrash.CreateAsync(NewRequestId(), "powerloss-12mib.bin",
                        payloadBytes, expectedSha, ct, "device-e11");
                    uploadId = created.UploadId;

                    for (var c = 0; c < chunksBeforeCrash; c++)
                    {
                        using var body = new MemoryStream(payload, c * UploadStore.ChunkUnit, UploadStore.ChunkUnit, writable: false);
                        await storeBeforeCrash.PutChunkAsync(uploadId, (long)c * UploadStore.ChunkUnit,
                            UploadStore.ChunkUnit, body, ct, ownerDeviceId: "device-e11");
                    }
                    // 直接退出作用域销毁句柄，不调用 CompleteAsync，模拟第 7 块写入页缓存后尚未到达第 8 块检查点时进程意外掉电/强杀。
                }

                var swRecover = Stopwatch.StartNew();
                using var recoveredStore = new UploadStore(root, commitIntervalChunks: commitInterval);
                swRecover.Stop();
                recoverMsSamples.Add(swRecover.Elapsed.TotalMilliseconds);

                var statusAfterCrash = await recoveredStore.GetAsync(uploadId, ct, "device-e11");
                var expectedRollbackOffset = (long)commitInterval * UploadStore.ChunkUnit;
                if (statusAfterCrash.CommittedOffset != expectedRollbackOffset)
                {
                    throw new InvalidOperationException(
                        $"E11 expected rollback to durable checkpoint {expectedRollbackOffset}, got {statusAfterCrash.CommittedOffset}");
                }

                var swResume = Stopwatch.StartNew();
                for (var c = commitInterval; c < totalChunks; c++)
                {
                    using var body = new MemoryStream(payload, c * UploadStore.ChunkUnit, UploadStore.ChunkUnit, writable: false);
                    await recoveredStore.PutChunkAsync(uploadId, (long)c * UploadStore.ChunkUnit,
                        UploadStore.ChunkUnit, body, ct, ownerDeviceId: "device-e11");
                }

                var completed = await recoveredStore.CompleteAsync(uploadId, ct, "device-e11");
                swResume.Stop();
                resumeCompleteMsSamples.Add(swResume.Elapsed.TotalMilliseconds);

                var inboxBytes = await File.ReadAllBytesAsync(Path.Combine(root, "inbox", completed.FileName!), ct);
                if (!string.Equals(Sha256Hex(inboxBytes), expectedSha, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("E11 inbox file SHA-256 mismatch after power-loss recovery!");
                }
            }
            finally
            {
                TryDeleteDirectory(root);
            }
        }

        var report = new
        {
            experiment = "E11-PowerLossCheckpointRollbackAndResume",
            environment = DescribeHostEnvironment(),
            rounds,
            payloadBytes,
            commitIntervalChunks = commitInterval,
            chunksWrittenBeforeCrash = chunksBeforeCrash,
            durableCheckpointBytes = commitInterval * UploadStore.ChunkUnit,
            sha256VerifiedAllRounds = true,
            storeRecoverElapsedMs = SummarizeSimple(recoverMsSamples),
            resumeRemaining8MiBAndVerifyElapsedMs = SummarizeSimple(resumeCompleteMsSamples)
        };

        await WriteJsonAsync(Path.Combine(outDir, "p5-e11-powerloss-resume-5rounds.json"), report, ct);
        Console.WriteLine($"[E11] 完成: Recover() 均值={Round3(recoverMsSamples.Average())}ms, 100% 对齐 4 MiB 持久检查点并续传校验通过。");
    }

    // ---- 内部辅助基础设施 ----

    private sealed class PairedHostEnvironment : IDisposable
    {
        public required ProbeIdentity Identity { get; init; }
        public required DeviceStore Devices { get; init; }
        public required ShareStore Shares { get; init; }
        public required MessageStore Messages { get; init; }
        public required EventLogStore Events { get; init; }
        public required HostContext Context { get; init; }
        public required Microsoft.AspNetCore.Builder.WebApplication App { get; init; }
        public required Uri Origin { get; init; }
        public required VirtualPhoneClient VirtualPhone { get; init; }
        public required string SessionToken { get; init; }

        public void Dispose()
        {
            VirtualPhone.Dispose();
            App.StopAsync().GetAwaiter().GetResult();
            App.DisposeAsync().AsTask().GetAwaiter().GetResult();
            Shares.Dispose();
            Devices.Dispose();
            Identity.Dispose();
        }
    }

    private static async Task<PairedHostEnvironment> StartPairedHostAsync(string root, string hostName, CancellationToken ct)
    {
        var stateDir = Path.Combine(root, "state");
        var identity = ProbeIdentity.CreateOrLoadPersistent(IPAddress.Loopback, stateDir, preferHardwareRoot: false);
        var devices = new DeviceStore(stateDir);
        var shares = new ShareStore();
        var messages = new MessageStore(Path.Combine(root, "messages"));
        var events = new EventLogStore();
        var pairing = new PairingSession { RequireOperatorApproval = false };
        var context = new HostContext
        {
            Identity = identity,
            DeviceName = hostName,
            Devices = devices,
            PairRequests = new PairRequestStore(),
            Control = new ControlChannelHub(),
            Shares = shares,
            Events = events,
            Messages = messages,
            StorageRoot = root,
            Pairing = pairing
        };

        var app = ProbeHost.BuildForPersistent(IPAddress.Loopback, 0, context);
        await app.StartAsync(ct);
        var origin = new Uri(app.Urls.Single());
        var vphone = VirtualPhoneClient.CreateNew("127.0.0.1", origin.Port, identity.CaDerBase64, identity.ServerPublicKeyPin);

        var invitation = pairing.Issue(origin.ToString(), identity.CaDerBase64, identity.ServerPublicKeyPin)!;
        using var doc = JsonDocument.Parse(invitation);
        var qrToken = doc.RootElement.GetProperty("token").GetString()!;
        await vphone.PairWithQrTokenAsync(qrToken, ct: ct);
        await vphone.AuthenticateSessionAsync(ct);

        return new PairedHostEnvironment
        {
            Identity = identity,
            Devices = devices,
            Shares = shares,
            Messages = messages,
            Events = events,
            Context = context,
            App = app,
            Origin = origin,
            VirtualPhone = vphone,
            SessionToken = vphone.SessionToken!
        };
    }

    private static byte[] BuildSyntheticStreamAnnexB(int frameCount, int fillerBytesPerFrame)
    {
        var prefixHeader = Convert.FromHexString(BaseHeaderHex);
        var audOnly = Convert.FromHexString("000000010910");
        using var ms = new MemoryStream(frameCount * (fillerBytesPerFrame + 128));
        var filler = new byte[fillerBytesPerFrame];
        Array.Fill(filler, (byte)0xFF);
        filler[0] = 0x00;
        filler[1] = 0x00;
        filler[2] = 0x00;
        filler[3] = 0x01;
        filler[4] = 0x0C; // H.264 Filler Data NALU (nal_unit_type = 12)
        filler[^1] = 0x80; // RBSP trailing bits

        for (var i = 0; i < frameCount; i++)
        {
            var isKey = i % 30 == 0;
            if (isKey)
            {
                ms.Write(prefixHeader);
                ms.Write(filler);
                ms.Write((i / 30) % 2 == 0 ? RedIdrSlice : BlueIdrSlice);
            }
            else
            {
                ms.Write(audOnly);
                ms.Write(filler);
                ms.Write(NonRefNonIdrSlice);
            }
        }

        return ms.ToArray();
    }

    private static async Task WaitScreenActiveAsync(HostContext context, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        while (context.TrafficLimiter.ActiveScreenSessions == 0 && sw.ElapsedMilliseconds < 3000)
        {
            await Task.Delay(10, ct);
        }
    }

    private static async Task WaitScreenIdleAsync(HostContext context, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        while (context.TrafficLimiter.ActiveScreenSessions != 0 && sw.ElapsedMilliseconds < 3000)
        {
            await Task.Delay(15, ct);
        }
    }

    private static async Task DrainStreamAsync(Stream stream, CancellationToken ct)
    {
        var buf = new byte[64 * 1024];
        while (await stream.ReadAsync(buf, ct) > 0)
        {
        }
    }

    private static async Task<(long Tcp, long Http)> ReadConnStatsAsync(HttpClient client, Uri uri, CancellationToken ct)
    {
        var json = await client.GetStringAsync(uri, ct);
        using var doc = JsonDocument.Parse(json);
        return (
            doc.RootElement.GetProperty("tcpConnections").GetInt64(),
            doc.RootElement.GetProperty("httpRequests").GetInt64());
    }

    private static SocketsHttpHandler CreateTrustHandler(X509Certificate2 authority)
    {
        var policy = new X509ChainPolicy
        {
            TrustMode = X509ChainTrustMode.CustomRootTrust,
            RevocationMode = X509RevocationMode.NoCheck
        };
        policy.CustomTrustStore.Add(authority);
        return new SocketsHttpHandler
        {
            UseProxy = false,
            SslOptions = { CertificateChainPolicy = policy }
        };
    }

    private static HttpClient CreateAuthorizedClient(X509Certificate2 authority, string bearerToken)
    {
        var client = new HttpClient(CreateTrustHandler(authority));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
        return client;
    }

    private static HttpRequestMessage JsonPost(Uri uri, object body) =>
        new(HttpMethod.Post, uri)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
        };

    private static string? ReadJsonField(string json, string field)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty(field, out var el) ? el.GetString() : null;
    }

    private static byte[] CreateDeterministicPayload(int length)
    {
        var data = new byte[length];
        for (var i = 0; i < data.Length; i++)
        {
            data[i] = (byte)((i * 31 + 17) | 1);
        }

        return data;
    }

    private static string Sha256Hex(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static string NewRequestId() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(16))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    private static object DescribeHostEnvironment() => new
    {
        osDescription = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
        frameworkDescription = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
        processArchitecture = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
        processorCount = Environment.ProcessorCount,
        measuredAtUtc = DateTimeOffset.UtcNow
    };

    private static object SummarizeSamples(List<double> allSamples, List<double> roundMeans) => new
    {
        sampleCount = allSamples.Count,
        roundMean = Round3(roundMeans.Average()),
        roundStdDev = Round3(StdDev(roundMeans)),
        p50 = Round3(Percentile(allSamples, 0.50)),
        p95 = Round3(Percentile(allSamples, 0.95)),
        p99 = Round3(Percentile(allSamples, 0.99)),
        min = Round3(allSamples.Min()),
        max = Round3(allSamples.Max())
    };

    private static object SummarizeSimple(List<double> samples) => new
    {
        rounds = samples.Count,
        mean = Round3(samples.Average()),
        stdDev = Round3(StdDev(samples)),
        p50 = Round3(Percentile(samples, 0.50)),
        p95 = Round3(Percentile(samples, 0.95)),
        min = Round3(samples.Min()),
        max = Round3(samples.Max())
    };

    private static double StdDev(IReadOnlyList<double> values)
    {
        if (values.Count <= 1)
        {
            return 0;
        }

        var mean = values.Average();
        var sumSq = values.Sum(v => (v - mean) * (v - mean));
        return Math.Sqrt(sumSq / (values.Count - 1));
    }

    private static double Percentile(List<double> samples, double p)
    {
        if (samples.Count == 0)
        {
            return 0;
        }

        var sorted = samples.OrderBy(x => x).ToArray();
        var rank = p * (sorted.Length - 1);
        var low = (int)Math.Floor(rank);
        var high = (int)Math.Ceiling(rank);
        return low == high ? sorted[low] : sorted[low] + (sorted[high] - sorted[low]) * (rank - low);
    }

    private static double Round3(double value) => Math.Round(value, 3);

    private static async Task WriteJsonAsync(string path, object value, CancellationToken ct)
    {
        var text = JsonSerializer.Serialize(value, JsonOptions);
        await File.WriteAllTextAsync(path, text + "\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), ct);
    }

    private static string CreateTempDirectory(string prefix)
    {
        var path = Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// 透明包装真实存储实现以精确记录磁盘持久化屏障调用次数与累计物理读写字节账本。
    /// </summary>
    private sealed class CountingStorageFileSystem(IStorageFileSystem inner) : IStorageFileSystem
    {
        private int _dataStreamFlushCount;
        private int _atomicMoveCount;
        private long _bytesWritten;
        private long _bytesRead;

        public int DataStreamFlushCount => Volatile.Read(ref _dataStreamFlushCount);
        public int AtomicMoveCount => Volatile.Read(ref _atomicMoveCount);
        public long BytesWritten => Interlocked.Read(ref _bytesWritten);
        public long BytesRead => Interlocked.Read(ref _bytesRead);

        public void CreateDirectory(string path) => inner.CreateDirectory(path);
        public IEnumerable<string> EnumerateDirectories(string path) => inner.EnumerateDirectories(path);
        public void DeleteDirectory(string path, bool recursive) => inner.DeleteDirectory(path, recursive);
        public bool FileExists(string path) => inner.FileExists(path);
        public long GetFileLength(string path) => inner.GetFileLength(path);

        public byte[] ReadAllBytes(string path)
        {
            var bytes = inner.ReadAllBytes(path);
            Interlocked.Add(ref _bytesRead, bytes.Length);
            return bytes;
        }

        public void DeleteFile(string path) => inner.DeleteFile(path);

        public void WriteThroughFile(string path, ReadOnlySpan<byte> bytes)
        {
            inner.WriteThroughFile(path, bytes);
            Interlocked.Add(ref _bytesWritten, bytes.Length);
        }

        public void WriteInPlaceNonAtomic(string path, ReadOnlySpan<byte> bytes)
        {
            inner.WriteInPlaceNonAtomic(path, bytes);
            Interlocked.Add(ref _bytesWritten, bytes.Length);
        }

        public void MoveFileWriteThrough(string sourcePath, string destinationPath, bool overwrite)
        {
            inner.MoveFileWriteThrough(sourcePath, destinationPath, overwrite);
            Interlocked.Increment(ref _atomicMoveCount);
        }

        public long GetAvailableFreeSpace(string rootPath) => inner.GetAvailableFreeSpace(rootPath);

        public IStorageWriteStream OpenOrCreateDataStream(string path, long preallocationSize = 0) =>
            new CountingWriteStream(inner.OpenOrCreateDataStream(path, preallocationSize), this);

        public Stream OpenReadStream(string path) => new CountingReadStream(inner.OpenReadStream(path), this);

        public void TryWriteMarkOfTheWeb(string destinationPath) => inner.TryWriteMarkOfTheWeb(destinationPath);

        private void RecordWrite(long count) => Interlocked.Add(ref _bytesWritten, count);
        private void RecordRead(long count) => Interlocked.Add(ref _bytesRead, count);
        private void RecordFlush() => Interlocked.Increment(ref _dataStreamFlushCount);

        private sealed class CountingWriteStream(IStorageWriteStream innerStream, CountingStorageFileSystem owner)
            : IStorageWriteStream
        {
            public void Seek(long offset) => innerStream.Seek(offset);

            public async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken)
            {
                await innerStream.WriteAsync(buffer, cancellationToken);
                owner.RecordWrite(buffer.Length);
            }

            public void SetLength(long length) => innerStream.SetLength(length);

            public async ValueTask FlushToDiskAsync(CancellationToken cancellationToken)
            {
                await innerStream.FlushToDiskAsync(cancellationToken);
                owner.RecordFlush();
            }

            public void Dispose() => innerStream.Dispose();
        }

        private sealed class CountingReadStream(Stream innerStream, CountingStorageFileSystem owner) : Stream
        {
            public override bool CanRead => innerStream.CanRead;
            public override bool CanSeek => innerStream.CanSeek;
            public override bool CanWrite => false;
            public override long Length => innerStream.Length;
            public override long Position
            {
                get => innerStream.Position;
                set => innerStream.Position = value;
            }

            public override void Flush() => innerStream.Flush();

            public override int Read(byte[] buffer, int offset, int count)
            {
                var n = innerStream.Read(buffer, offset, count);
                if (n > 0)
                {
                    owner.RecordRead(n);
                }

                return n;
            }

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                var n = await innerStream.ReadAsync(buffer, cancellationToken);
                if (n > 0)
                {
                    owner.RecordRead(n);
                }

                return n;
            }

            public override long Seek(long offset, SeekOrigin origin) => innerStream.Seek(offset, origin);
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    innerStream.Dispose();
                }

                base.Dispose(disposing);
            }
        }
    }
}
