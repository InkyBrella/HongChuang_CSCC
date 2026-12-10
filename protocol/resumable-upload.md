# HarmonyOS → Windows 可恢复分块上传契约

本规范定义手机向已配对 Windows 电脑传输文件的可恢复分块上传协议、服务端锁外流式 I/O 管线以及崩溃/掉电恢复行为。实现位于 `windows/HongChuangLink.Host/UploadStore.cs` 与 `harmonyos/entry/src/main/ets/upload/`。

---

## 1. 路由与请求规范

所有路由均运行在 TLS 1.3 之上，并要求请求头携带 `Authorization: Bearer <sessionToken>`。响应统一设置 `Cache-Control: no-store`。

| 方法与路径 | 请求体 | 成功状态码与语义 |
| --- | --- | --- |
| `POST /v1/uploads` | JSON 元数据（≤ 4 KiB） | `201 Created`（新建任务）或 `200 OK`（同一 `requestId` 且元数据一致的幂等重试） |
| `GET /v1/uploads/{uploadId}` | 无 | `200 OK`，返回当前已提交偏移与任务状态 |
| `PUT /v1/uploads/{uploadId}/chunks/{offset}` | `application/octet-stream` 单块原始字节 | `200 OK`，返回更新后的 `committedOffset` |
| `POST /v1/uploads/{uploadId}/complete` | 无 | `200 OK`，核验整文件 SHA-256 通过后原子移入 `inbox/` 并返回最终落盘文件名 |
| `DELETE /v1/uploads/{uploadId}` | 无 | `200 OK`，取消任务、关闭句柄并清理临时 `.part` 数据文件 |

### 1.1 创建上传请求体
```json
{
  "requestId": "<22 字符无填充 Base64URL，16 字节随机值>",
  "fileName": "report.pdf",
  "size": 10485760,
  "sha256": "<64 位小写十六进制整文件 SHA-256>"
}
```

- **文件名安全校验**：拒绝包含路径分隔符（`/`、`\`）、冒号、通配符、控制字符、尾随空格或句点，以及 Windows 保留设备名（`CON`、`PRN`、`AUX`、`NUL`、`COM1`–`COM9`、`LPT1`–`LPT9`）的名称，所有磁盘路径均由服务端随机生成的 `uploadId` 构造。
- **文件大小与自适应分块粒度**：单文件上限 `8 GiB`；服务端根据 `size` 动态协商 `chunkSize`：
  - `size <= 256 MiB`：`1 MiB`（`1,048,576` 字节）
  - `256 MiB < size <= 2 GiB`：`2 MiB`（`2,097,152` 字节）
  - `size > 2 GiB`：`4 MiB`（`4,194,304` 字节）

### 1.2 状态响应与错误码分类
状态响应 JSON：
```json
{
  "uploadId": "...",
  "state": "receiving | completed | cancelled | failed",
  "committedOffset": 1048576,
  "chunkSize": 1048576,
  "fileName": null
}
```
（仅当 `state == "completed"` 时 `fileName` 为实际落盘至 `inbox/` 的去重文件名，其余状态为 `null`。）

| HTTP 状态码 | 错误码 `code` | 触发条件 |
| --- | --- | --- |
| `400` | `invalid_json` / `invalid_request_id` / `invalid_filename` / `invalid_size` / `invalid_sha256` / `invalid_offset` | 元数据或偏移参数格式非法 |
| `401` | `unauthorized` | 会话令牌缺失、过期或设备已撤销 |
| `404` | `upload_not_found` | `uploadId` 不存在 |
| `409` | `upload_in_progress` / `upload_request_conflict` / `offset_conflict` / `upload_state_conflict` / `upload_incomplete` / `upload_completed` | 并发任务冲突、偏移不等于当前 `committedOffset`、块长度不符或状态不允许 |
| `422` | `integrity_check_failed` | 完成阶段整文件 SHA-256 与声明值不匹配（任务置为 `failed` 并删除临时数据） |
| `507` | `insufficient_storage` | **仅限真实磁盘空间不足**（建任务前可用空间检查不足，或写盘捕获 Windows `ERROR_DISK_FULL 0x70` / `ERROR_HANDLE_DISK_FULL 0x27` / POSIX `ENOSPC 28`） |
| `500` | `storage_write_failed` | 非磁盘满的其他底层文件系统 I/O 异常 |

---

## 2. 服务端 I/O 路径与崩溃/掉电恢复机制

1. **三阶段锁外流式读取**：`PutChunkAsync` 仅在阶段一持短锁校验任务状态与预期偏移，随即**释放互斥锁并在锁外将网络请求体读入 `ArrayPool<byte>` 租用缓冲区**，阶段三重新获锁复查状态与偏移后写入持久打开的 `ActiveStream` 并追加至流式 `IncrementalHash`。慢速或停滞的上传连接绝不会阻塞 `GET` 状态查询或 `DELETE` 取消操作。
2. **预写落盘顺序与可调检查点间隔**：
   - 默认每块提交（`commitIntervalChunks = 1`，可配置为 $1..64$ 以研究持久性与吞吐权衡）：先对数据流执行 `Flush(true)` 将内核页缓存刷入存储介质，再以 `FileOptions.WriteThrough` + `Flush(true)` 写出 `meta.json.tmp` 并原子重命名覆盖 `meta.json`。
   - 若刷盘或元数据重命名期间发生异常（含文件锁冲突 `UnauthorizedAccessException`），内存中的 `CommittedOffset` 立即回滚至本块写入前的值并重置运行时流句柄。
   - **操作系统边界如实说明**：Windows 用户态未暴露类似 POSIX 对父目录描述符单独调用 `fsync(dirfd)` 的接口，同卷目录项重命名的掉电原子性依赖 NTFS 日志保证；若配置了大于 1 的检查点间隔，掉电后重启最多回退一个检查点间隔内的未持久化块，客户端按服务端返回的 `committedOffset` 自动续传。
3. **启动恢复（`Recover()`）与防泄漏清理**：
   - 首先清理中断遗留的 `meta.json.tmp`；对目录名非法、`meta.json` 缺失或损坏、字段校验不通过的孤儿上传目录**直接递归清理**，杜绝异常崩溃永久泄漏数 GiB 磁盘空间。
   - 对存活的 `receiving` 任务，将 `data.part` 尾部超出持久化 `committedOffset` 的未提交字节截断。
   - 对已完成移入 `inbox/` 但状态尚未写回 `completed` 的断电窗口，同时核对目标文件存在、字节长度一致且**重新计算 SHA-256 与声明值完全匹配**后，才幂等恢复为 `completed`（同名同长度但内容不同的既有文件绝不会误判为已完成）。
4. **网络来源安全标记（MOTW）**：文件验证通过移入 Windows `inbox/` 后，自动写入 NTFS 备用数据流 `<file>:Zone.Identifier`（`[ZoneTransfer]\r\nZoneId=3`），使 Windows SmartScreen 等系统级安全防护正常生效。

---

## 3. HarmonyOS 客户端自动重试与快速断点续传

- **分块指数退避自动重试**：单块上传遭遇瞬时网络波动时，客户端自动先以 `GET /v1/uploads/{uploadId}` 对账服务端是否已落盘该块，未落盘则按 `300ms → 800ms → 1800ms` 退避重试，避免一次无线抖动即中断大文件传输。
- **文件读取权限持久化与边缘采样续传**：选定文件时在支持 `FolderAuthorization` 的设备上调用 `fileShare.persistPermission` 持久化只读授权，续传时自动激活；若进程重启后需用户重新点选原文件，客户端结合文件名、字节长度、`mtime` 与首尾各 64 KiB 的 `sampleSha256` 快速核验原文件一致性，免去对数 GiB 文件重复阻塞计算整文件哈希（采样不匹配时自动回退全量 SHA-256 核验）。

---

本文档采用 [CC BY-SA 4.0](../LICENSE-docs) 许可协议授权。
