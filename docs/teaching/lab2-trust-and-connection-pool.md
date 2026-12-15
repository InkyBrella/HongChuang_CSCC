# 实验二：无公网 CA 跨系统信任建立、非对称持有证明与网络栈跨信任域连接复用陷阱

- **建议学时**：3 学时
- **前置知识**：公钥基础设施（PKI）与 X.509 证书、TLS 1.3 握手与会话恢复、可信执行环境（TEE / TPM）、HTTP Keep-Alive 连接池
- **硬件要求**：
  - **基础必做模块（80 分）**：单台安装 `.NET 10 SDK` 的 Windows 11 或 Linux 计算机即可独立完成；
  - **真机进阶选做模块（20 分）**：HarmonyOS NEXT 真机（API 24/26）+ USB 数据线或同一局域网。

---

## 1. 实验目的

1. **理解局域网点对点通信为何不能照搬公共 Web PKI**：剖析私有 IPv4 地址（`192.168.x.x` / `10.x.x.x`）无法签发公网受信任 TLS 证书的现实约束，掌握**带外信道（Out-of-Band）锚定专属根 CA + 叶公钥 SPKI 指纹钉扎**的工程模型。
2. **掌握防抢跑构造与离线穷举的 Commit-Reveal 6 位 SAS 协议**：理解在免扫码配对中，为何不能直接用双方明文随机数哈希生成 6 位短认证码（SAS），而必须先由手机提交 `Commit = SHA-256(Np)`、待电脑响应 `Ns` 后再揭示 `Np`。
3. **验证非对称持有证明（Proof-of-Possession）与信道绑定**：验证手机每次建立会话仅发送 ECDSA P-256 挑战签名而不发送任何长期明文密钥，且客户端签名转录中显式绑定服务端公钥指纹 `serverPin` 以阻断中间人中继攻击。
4. **剖析真实操作系统网络栈中的跨信任域连接复用漏洞**：分析为何共享 HTTP 连接池仅以 `(host, port, scheme)` 为键会导致更换自定义根证书 `caData` 时跳过 TLS 校验，并通过服务端底层 TCP 计数器定量测量**按完整信任域隔离的会话复用池**的性能与安全收益。

---

## 2. 核心系统安全原理

### 2.1 Commit-Reveal 短认证码与双向挑战转录

当两台设备没有摄像头扫码条件、仅靠人工比对屏幕上的 6 位十进制数字（熵仅约 $\log_2(10^6) \approx 19.93\text{ bits}$）防中间人攻击时：
- 若无承诺（Commit）阶段，局域网主动中间人可在截获第一方随机数后，利用 GPU 在数毫秒内离线暴力枚举 $10^6$ 次哈希找出碰撞相同 6 位数字的伪造随机数！
- 引入 **Commit-Reveal**（`SHA-256(Np)` 承诺先于 `Ns` 发出）加 **人工开启 2 分钟安全窗口 + 跨源单窗最多 3 次 $N_s$ 硬上限与全路径（含替换、`/cancel`、承诺不匹配与拒绝）3 次异常自动熔断**后，攻击者被迫在未知 `Ns` 前锁定 `Np` 且单窗最多尝试 3 次，单窗伪造成功率被硬性封顶在 $\le 3 \times 10^{-6}$。

```mermaid
sequenceDiagram
    participant Phone as HarmonyOS / 虚拟手机 (ECDSA P-256)
    participant PC as Windows Kestrel TLS 1.3 宿主
    Note over Phone,PC: 1. 免扫码配对 Commit-Reveal SAS 阶段
    Phone->>PC: POST /v1/pair/requests (clientPublicKey, Commit=SHA256(Np))
    PC-->>Phone: 201 Created (requestId, Ns, pollToken; 单窗上限 3 次 Ns)
    Phone->>PC: POST /v1/pair/requests/{id}/reveal (Np)
    Note over Phone,PC: 双方校验 SHA256(Np)==Commit，独立计算 6 位 SAS 并由用户双端核对确认 → POST .../ack 最终落盘
    Note over Phone,PC: 2. 日常会话双向非对称挑战认证阶段（零长期凭据过网）
    Phone->>PC: POST /v1/auth/challenge (deviceId, Nc)
    PC-->>Phone: challengeId, Ns, ServerSig(hcl-srv-auth-v1 || 0x00 || deviceId || 0x00 || Nc || Ns)
    Phone->>PC: POST /v1/auth/session (ClientSig(hcl-cli-auth-v1 || 0x00 || deviceId || 0x00 || Nc || Ns || ServerPin))
    PC-->>Phone: 短期内存 sessionToken (30m) + 单次即焚 wsTicket (30s)
```

### 2.2 网络栈连接池键与 TLS 信任锚生命周期失配

在许多应用层网络库（例如基于 `libcurl` `curl_multi` 构建的共享 HTTP 客户端）中，连接缓存键默认仅包含 `(host, port, scheme)`，而开发者传入的自定义根证书 `caData` 仅在首次新建 TLS 连接触发 `SSL_CTX` 回调时才被读取。一旦针对 `https://192.168.1.10:8443` 的 Keep-Alive 连接建立并留在全局池中，后续传入**完全不同根证书 `CA_B`** 的请求会直接命中池中空闲连接发送业务数据，导致自定义 CA 校验被静默绕过（详见真机实证报告 [docs/findings/trust-context-reuse.md](../findings/trust-context-reuse.md)）。

正确的系统级工程解法是：**将连接池的作用域收敛至显式绑定的完整信任域 `(address, port, spkiPin, caDer)`**（如 `TrustedDeviceSession.ets` 维护容量上限 `MAX_POOLED_SESSIONS = 6` 的 LRU 池，并为每条池化会话维护在途请求引用计数 `inFlight`），任何信任锚变更、主动断开、`401/403` 认证失效或 TLS 异常均立即将其移出池，待在途并发请求归零后关闭底层 `rcp.Session`。

---

## 3. 关联源码与测试向量导读

- [protocol/test-vectors/auth-and-sas-v1.json](../../protocol/test-vectors/auth-and-sas-v1.json)：跨端共享的 SAS 承诺揭示、双向挑战转录与 ECDSA P-256 ASN.1 DER 签名固定测试向量。
- [DeviceSessionAuth.cs](../../windows/HongChuangLink.Host/DeviceSessionAuth.cs)：双向挑战转录拼装、60s 挑战过期（`409 challenge_expired` 与 `401` 解耦）、30s 单次即焚 `wsTicket` 与单 IP 16 个未消费挑战限流。
- [ProbeIdentity.cs](../../windows/HongChuangLink.Core/ProbeIdentity.cs)：Windows 持久根 CA（TPM 2.0 PCP / DPAPI）、固定叶私钥续期与 `active-leaf-cng.txt` 启动孤儿密钥容器清扫。
- [TrustedDeviceSession.ets](../../harmonyos/entry/src/main/ets/pairing/TrustedDeviceSession.ets) 与 [ProtocolVectorSelfTest.ets](../../harmonyos/entry/src/main/ets/diagnostics/ProtocolVectorSelfTest.ets)：鸿蒙端按信任域隔离的 `rcp.Session` 连接池及跨端测试向量自检实现。

---

## 4. 实验步骤

### 任务一（单机必做）：跨平台密码学向量核验与挑战生命周期边界测试

1. 运行跨端固定测试向量与挑战/票据过期、重放及源 IP 限流测试套件：
   ```powershell
   dotnet test windows/HongChuangLink.Tests/HongChuangLink.Tests.csproj -c Release --filter "FullyQualifiedName~P5CrossPlatformVectorAndAuthExpiryTests" --logger "console;verbosity=normal"
   ```
2. 运行 TLS 错误 CA、错误 IP SAN 拒绝与安全边界测试：
   ```powershell
   dotnet test windows/HongChuangLink.Tests/HongChuangLink.Tests.csproj -c Release --filter "FullyQualifiedName~M0HealthTlsWssProbe|FullyQualifiedName~SecurityBoundariesTls13|FullyQualifiedName~P45ASecurityAndDeadlockTests" --logger "console;verbosity=normal"
   ```
3. 打开 [P5CrossPlatformVectorAndAuthExpiryTests.cs](../../windows/HongChuangLink.Tests/P5CrossPlatformVectorAndAuthExpiryTests.cs)，记录：
   - 为什么客户端挑战转录 `hcl-cli-auth-v1` 中必须把 `serverPinBytes`（32 字节服务端公钥 SHA-256）包含在待签名原文末尾？如果去掉这一字段，中间人可以如何构造中继攻击？
   - 当手机时钟正常但网络严重抖动导致挑战超过 60 秒才提交时，服务端为什么返回 `HTTP 409 challenge_expired` 而不是 `HTTP 401 unauthorized`？这两者在客户端状态机上触发的动作有何本质区别？

### 任务二（单机必做）：底层 TCP 握手计数器下的短连接 vs 信任域会话复用实测

1. 执行基准测试采集实验 E1 的 5 轮测量数据，并探测当前主机的持久化密钥存储层级：
   ```powershell
   dotnet run --project windows/HongChuangLink.Probe/HongChuangLink.Probe.csproj -c Release -- --key-tier
   dotnet run --project windows/HongChuangLink.Probe/HongChuangLink.Probe.csproj -c Release -- --run-benchmarks --out ./lab2-bench --rounds 5
   ```
   > [!NOTE]
   > **Linux 平台说明**：在 Windows 11 上 `--key-tier` 会报告真实的 `tpm2`（TPM 2.0 PCP 硬件根）或 `dpapi`（Windows DPAPI 用户级加密，`osEncryptedStorage: true`）；在 Linux 实验机上，为保证跨平台 CI 与单机教学协议一致，`keyStorageTier` 仍沿用 `dpapi` 持久化分支标识，但底层 [Dpapi.cs](../../windows/HongChuangLink.Core/Dpapi.cs) 为便携明文回退路径（`osEncryptedStorage: false`），不提供硬件或内核密钥封存。

2. 打开 `./lab2-bench/p5-e1-session-reuse-5rounds.json` 并对照真机 Wi-Fi 归档数据 [p2-e1-session-reuse.json](../benchmarks/data/p2-e1-session-reuse.json)，填写对比表：

| 实验环境与模式 | 20 次请求新建 TCP 连接增量 (`roundDetails[].v1TcpDelta` / `v2TcpDelta`) | 5 轮均值 (`roundMean`) | P50 延迟 (`p50`) | P95 延迟 (`p95`) |
| --- | :---: | :---: | :---: | :---: |
| 本机回环 V1（`shortLivedV1`，每次新建 TLS 1.3 短连接） | | | | |
| 本机回环 V2（`pooledReuseV2`，信任域会话池复用） | | | | |
| 鸿蒙真机 WLAN V1（每次新建短连接，参考值） | 21 | 116.55 ms | 110.00 ms | 174.00 ms |
| 鸿蒙真机 WLAN V2（`TrustedDeviceSession` 复用，参考值） | 0 | 38.50 ms | 33.00 ms | 62.00 ms |

### 任务三（真机进阶选做，20 分）：HarmonyOS 真机 HUKS 硬件密钥与跨 CA 复用矩阵复现

若实验室配有 HarmonyOS NEXT 真机：
1. 在 Windows 端启动双身份信任矩阵靶机：
   ```powershell
   dotnet run --project windows/HongChuangLink.Probe/HongChuangLink.Probe.csproj -c Release -- --trust-matrix-host --host 127.0.0.1 --port 8444 --matrix-input-out ./p1-matrix-input.json
   ```
2. 建立端口反向转发并将 `./p1-matrix-input.json` 推入应用私有沙箱：
   ```powershell
   hdc rport tcp:8444 tcp:8444
   hdc file send -b com.example.hongchuanglink ./p1-matrix-input.json data/storage/el2/base/haps/entry/files/p1-matrix-input.json
   ```
3. 在手机端进入「设置 → 开发者与实验诊断（展开） → 进入开发者与实验诊断」：
   - 点击「运行协议向量自检」，核验鸿蒙端 `cryptoFramework` 与 Windows `.NET` 在 5 项共享向量上 5/5 一致；
   - 点击「测试 HUKS P-256 硬件密钥签名」，验证 91 字节 SPKI 公钥与 TEE 内签名；
   - 在阶段 P1 探针面板点击「**运行 8 步信任隔离矩阵**」，观察步骤 2（传入错误 `CA_B` 却因连接池复用以 `~12 ms`、`tcpConnections` 零增量返回 `200 OK`）与步骤 6（`rcp.Session` 严格拦截返回 `1007900035 SSL connect error`）的鲜明对比。

---

## 5. 思考题

1. 为什么在 HTTP/1.1 请求头中附加 `Connection: close`（参见真机 8 步矩阵中的步骤 3）仍然不能阻止当前请求误用连接池中已存在的跨 CA 空闲连接？
2. 跨平台 ECDSA P-256 签名互通时，HarmonyOS `cryptoFramework`（`ECC256|SHA256`）与 `.NET` `ECDsa.SignData` 默认输出的字节格式有何不同？为什么同一消息和同一私钥每次签出的 ASN.1 DER 字节长度可能在 70–72 字节之间浮动？
3. 本项目中 Windows 端叶证书为何不能像根 CA 那样直接使用 `X509KeyStorageFlags.EphemeralKeySet` 加载进 Kestrel？请结合 Windows 11 `Schannel` TLS 1.3 运行在 `lsass.exe` 独立安全进程中的操作系统架构解释原因，并说明本项目如何防止进程异常崩溃后残留孤儿 CNG 密钥文件。

---

本文档采用 [CC BY-SA 4.0](../../LICENSE-docs) 许可协议授权。
