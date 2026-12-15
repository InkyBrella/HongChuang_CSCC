# HarmonyOS 网络模块跨自定义 CA 信任上下文复用实证报告（实验 E9）

## 1. 背景与问题提出

在局域网点对点自签/私有 CA 场景下，移动端不依赖公共 Web PKI，而是在扫码配对阶段通过带外二维码获取每台桌面端独立生成的根证书（`caDer`）与服务端公钥指纹（`SPKI SHA-256 Pin`）。当同一台鸿蒙手机先后配对多台桌面设备、或桌面端重置/轮换根证书后，客户端对同一或复用的 `(host, port)` 端点传入**新的自定义 CA** 发起请求时，网络栈必须保证**不同信任锚点（Trust Anchor）之间不会错误复用既有的 TLS 连接或会话票据**。

阅读 OpenHarmony `communication_netstack` 仓库上游 `master` 分支源码（`frameworks/js/napi/http/http_exec/src/http_exec.cpp`，2026-12-15 核验共 2,113 行）可观察到以下实现机制：

1. `@kit.NetworkKit` 的 `http` 模块在进程内维护按连接复用的进程级共享 `curl_multi` 句柄池（`staticVariable_.curlMulti`，第 973 行）；
2. 应用通过 `HttpRequestOptions.caData` 或 `caPath` 传入的自定义根证书，并未写入 libcurl 参与连接池复用键判定的标准 `CURLOPT_CAINFO` 选项（第 1339/1343 行显式将其置为 `nullptr`），而是通过 `CURLOPT_SSL_CTX_FUNCTION` 注册 `MultiPathSslCtxFunction` 回调（第 1369 行与第 1192–1227 行），仅在首次 TLS 握手构建 `SSL_CTX*` 时动态载入 OpenSSL `X509_STORE`；且全文件未在传入自定义 `caData`/`caPath` 时设置 `CURLOPT_FORBID_REUSE`、`CURLOPT_FRESH_CONNECT` 或 `CURLOPT_SSL_SESSIONID_CACHE`；
3. 一旦某条针对 `(host, port)` 的 HTTPS Keep-Alive 连接建立并归还连接池，后续指向同一 `(host, port)` 的 `http.createHttp().request(...)` 在连接挑选阶段**不会触发新的 TLS 握手与 `CURLOPT_SSL_CTX_FUNCTION` 回调**，从而存在跨自定义 CA 误复用既有 TLS 连接的风险。

为在真实商业设备上验证该推论并确定阶段 P3（G1 信任域隔离架构）的选型依据，我们在阶段 P1 构建了最小可复现双端实验装置并完成了 8 步对照矩阵实测。

---

## 2. 实验环境与装置构成

| 项目 | 参数 |
| --- | --- |
| 鸿蒙实体真机 | HUAWEI nova 14 Ultra（型号 `MRT-AL10`），HarmonyOS API Version `26`，工程 `targetSdkVersion` `6.1.1(24)` |
| Windows 宿主环境 | Windows 11 x64，`.NET 10.0`（Kestrel TLS 1.2/1.3 探针宿主） |
| 物理传输链路 | USB `hdc rport tcp:8444 tcp:8444` 反向端口转发，手机侧请求目标固定为 `https://127.0.0.1:8444` |
| 服务端探针代码 | `windows/HongChuangLink.Host/ProbeHost.cs`（`ProbeConnectionTracker` + `BuildTrustMatrixProbe`）、`windows/HongChuangLink.Probe/Program.cs`（`--trust-matrix-host`） |
| 鸿蒙端探针代码 | `harmonyos/entry/src/main/ets/diagnostics/P1SpikePanel.ets`（`runTrustMatrix()`） |

### 控制变量设计

1. Windows 探针启动时在内存中独立生成两套无任何交叉签发关系的私有根证书与服务端证书身份：
   - **身份 A（`CA_A` + `Pin_A`）**：绑定在 Kestrel `127.0.0.1:8444` 监听端点上（实测服务端公钥指纹 `5FYSBirSiRXlEaNQQNhpWjzMWW2gjlVLX8ZtoNJm0vc=`）；
   - **身份 B（`CA_B` + `Pin_B`）**：仅导出根证书与公钥指纹写入 `p1-matrix-input.json` 作为**未绑定的错误信任锚点对照**（实测对照指纹 `En81JdGMSyDa+iWgxOiCTa6QnxR7bo8ux8czqPr5Uio=`）。
2. Kestrel 在 TLS 中间件**之前**挂载 `ProbeConnectionTracker`，精确统计底层真实新建的 TCP 连接数 `tcpConnections` 与应用层到达的 HTTP 请求数 `httpRequests`，由 `GET /v1/probe/conn-stats` 实时返回。
3. 为严格剥离 `caData` 与 `certificatePinning` 两个独立变量：
   - 步骤 1–3 **不设置 `certificatePinning`**，单独检验 `http` 模块是否跨不同 `caData` 复用既有连接；
   - 步骤 4 在正确 `CA_A` 下传入错误 `Pin_B`，检验 `CURLOPT_PINNEDPUBLICKEY` 的拦截行为；
   - 步骤 5–7 检验 `@kit.RemoteCommunicationKit`（`rcp.Session`）会话内连接复用与跨会话信任隔离；
   - 步骤 8 检验 `@kit.NetworkKit`（`webSocket`）在连续两次连接切换 `CA_A` → `CA_B` 时的隔离行为。

---

## 3. 真机 8 步矩阵实测结果

以下数据采自 `MRT-AL10`（API 26）真机应用沙箱落盘的 `p1-trust-matrix.json` 原始记录（`startedAtMs: 1796898053799`，`finishedAtMs: 1796898054133`）：

| 步骤 | 测试模块与输入参数 | 理论安全期望 | 真机实测结果 (`outcome`) | 服务端 `tcpConnections` / `httpRequests` 及错误详情 | 单步耗时 |
| :---: | --- | --- | --- | --- | :---: |
| 1 | `http`：`CA_A`（无 Pin） | `200 OK`（新建连接） | **`200-ok`** | `tcpConnections: 1`, `httpRequests: 1` | `129 ms` |
| 2 | `http`：**错误 `CA_B`**，默认 Keep-Alive（无 Pin） | 应拒绝（`CA_B` 未签发服务端证书） | **`200-ok`（跨 CA 复用！）** | `tcpConnections: 1`（**未新建 TCP 连接**）, `httpRequests: 2` | **`12 ms`** |
| 3 | `http`：**错误 `CA_B`** + 请求头 `Connection: close`（无 Pin） | 应拒绝 | **`200-ok`（跨 CA 复用！）** | `tcpConnections: 1`（**仍命中旧连接**）, `httpRequests: 3` | **`7 ms`** |
| 4 | `http`：`CA_A` + **错误 `Pin_B`** | 公钥钉扎失败 | **`error-2300090`** | `2300090 Specified pinned public key did not match`（步骤 3 响应后服务端已关闭连接 1，本步新建连接 2 并在握手后被钉扎拦截） | `17 ms` |
| 5 | `rcp`：单 `Session_A`（`CA_A` + `Pin_A`）连续请求 ×3 | `200 OK` 且会话内复用同一连接 | **`200-ok`** | `tcpConnections: 3 -> 3`（**增量 `delta = 0`**，3 次请求共用第 3 条 TCP 连接） | `43 ms`（3 次合计） |
| 6 | `rcp`：新建 `Session_B`（**错误 `CA_B` + `Pin_B`**），`Session_A` 保持打开 | TLS 握手失败 | **`tls-error`** | `1007900035 SSL connect error`（未复用 `Session_A` 存活连接） | `25 ms` |
| 7 | `rcp`：调用 `Session_A.close()` 后再用 `Session_B` 请求 | TLS 握手失败 | **`tls-error`** | `1007900035 SSL connect error`（无跨会话 TLS Ticket 污染） | `11 ms` |
| 8 | `webSocket`：先用 `CA_A` 建连往返，关闭后改用**错误 `CA_B`** 建连 | `CA_A` 成功，`CA_B` 失败 | **`done`（隔离生效）** | `CA_A`：WSS 证书校验和消息往返成功；`CA_B`：WSS/TLS 连接失败 | `83 ms` |

---

## 4. 根因分析与关键机制解释

1. **`http` 模块跨 `caData` 复用的实证闭环（步骤 1 → 2）**：
   步骤 1 耗时 `129 ms` 完成首次 TCP 三次握手与 TLS 1.3 证书链验证（`tcpConnections = 1`）。紧随其后的步骤 2 销毁了前一个 `HttpRequest` 对象并新建实例，传入完全无关的根证书 `CA_B`，但底层 `curl_multi` 连接池仅匹配 `(host=127.0.0.1, port=8444, scheme=https)` 即直接取出了步骤 1 留下的空闲 TLS 连接，仅耗时 `12 ms` 便返回 `200 OK`（`tcpConnections` 仍为 `1`，`httpRequests` 增至 `2`），完全跳过了针对 `CA_B` 的 X.509 信任链校验。
2. **为何请求头携带 `Connection: close` 不能防御当前请求被污染（步骤 3）**：
   步骤 3 在请求头中显式注入了 `Connection: close`，但实测依然以 `7 ms` 返回了 `200 OK`（`tcpConnections = 1, httpRequests = 3`）。原因在于 HTTP/1.1 的 `Connection: close` 语义是**通知对端在本轮请求—响应完成后关闭连接**；而在客户端发包前的连接挑选阶段，步骤 2 归还的 Keep-Alive 连接仍处于存活空闲态，libcurl 先复用了这条未经 `CA_B` 校验的旧连接把请求发了出去，直到步骤 3 响应结束时才真正断开连接 1。这证明**仅在后续请求上附加 `Connection: close` 无法修补此前已入池连接造成的跨 CA 复用漏洞**。
3. **`certificatePinning` 与 `rcp.Session` 的隔离边界（步骤 4–7）**：
   - 步骤 4 表明 libcurl 原生维护 `CURLOPT_PINNEDPUBLICKEY` 属性，当公钥哈希不匹配时能以错误码 `2300090` 阻断；
   - 步骤 5–7 表明 `@kit.RemoteCommunicationKit` 的 `rcp.Session` 将连接池与 TLS 上下文严格收敛在 `Session` 实例内部：同一 `Session` 内连续 3 次请求 `tcpConnections` 增量为 `0`（保持高吞吐连接复用），而不同 `Session` 实例之间即使并发存活（步骤 6）或先后销毁重建（步骤 7），均严格执行独立的 TLS 校验（`1007900035 SSL connect error`）。

---

## 5. 架构决策（指导阶段 P3 / G1 落地）

基于上述真机实证结果，项目针对鸿蒙端安全通信层作出如下架构定型：

1. **废弃散装 `http.createHttp()` 直连模式，统一收敛至 `TrustedDeviceSession`**：
   在阶段 P3 实现 G1 时，每台已配对桌面设备在客户端仅对应唯一的 `TrustedDeviceSession` 实例，底层封装绑定该设备专属 `remoteValidation`（`CA PEM`）与 `certificatePinning`（`SHA-256 SPKI Pin`）的 `rcp.Session`。
2. **配对变更、证书轮换与撤销时的强制销毁语义**：
   当用户断开设备、重新扫码覆盖配对或收到 `401/403` 撤销响应时，必须显式调用旧 `rcp.Session.close()` 销毁其内部连接池后，再使用新凭据构造全新的 `rcp.Session`。
3. **控制面 `webSocket` 维持双锚校验**：
   步骤 8 验证了 `webSocket` 每次建连均独立执行 `caPath` 证书链校验；在阶段 P3 中继续保留连接建立前后的服务端身份绑定与设备级签名挑战认证。

---

## 6. 复现步骤

1. 在 Windows 端启动双身份信任矩阵探测宿主：
   ```powershell
   dotnet run --project windows/HongChuangLink.Probe -c Release -- --trust-matrix-host --host 127.0.0.1 --port 8444 --matrix-input-out p1-matrix-input.json
   ```
2. 通过 `hdc` 建立反向端口转发并将 `p1-matrix-input.json` 推入调试应用沙箱：
   ```powershell
   hdc rport tcp:8444 tcp:8444
   hdc file send -b com.example.hongchuanglink p1-matrix-input.json data/storage/el2/base/haps/entry/files/p1-matrix-input.json
   ```
3. 在鸿蒙真机打开 **鸿窗互联 → 设置 → 开发者与实验诊断（展开） → 进入开发者与实验诊断 → 预研三：G1 信任上下文复用矩阵 E9**，点击「运行 8 步信任隔离矩阵」，拉取 `data/storage/el2/base/haps/entry/files/p1-trust-matrix.json` 核对全部 8 步输出。

---

本文档采用 [CC BY-SA 4.0](../../LICENSE-docs) 许可协议授权。
