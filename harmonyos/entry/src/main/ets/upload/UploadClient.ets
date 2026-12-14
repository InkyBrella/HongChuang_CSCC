/**
 * @file 上传客户端：与 Windows 端执行分块上传协议。
 * 按 1 MiB 粒度分块上传并携带 X-Chunk-Sha256 单块校验；分块失败时按退避序列
 * 重试并向远端对账已提交偏移，从断点继续；创建任务遇 409 孤儿冲突时自动清理
 * 远端滞留任务后重试；全程持有长时任务保活，退后台不中断传输。
 */
import { common } from '@kit.AbilityKit';
import { fileIo } from '@kit.CoreFileKit';
import { http } from '@kit.NetworkKit';
import { hilog } from '@kit.PerformanceAnalysisKit';
import { controlChannelManager } from '../discovery/ControlChannelManager';
import {
  beginTransferKeepAlive,
  endTransferKeepAlive,
  isAbilityInBackground,
  updateTransferKeepAliveProgress
} from '../services/BackgroundTransferService';
import { loadStoredPairing, StoredPairing } from '../pairing/PairingAsset';
import { PairedResponse, pairedTransferRequest as uploadRequest } from '../pairing/PairingConnection';
import { isUploadIdentifier, readUploadChunk, sha256ChunkHex, tryActivateReadPermission, UploadDraft, validTransferChunkSize } from './UploadFile';

const uploadsPath = '/v1/uploads';
const backoffDelays: number[] = [300, 800, 1800];

function delayMs(ms: number): Promise<void> {
  return new Promise<void>((resolve) => {
    setTimeout(() => {
      resolve();
    }, ms);
  });
}

interface UploadStatus {
  uploadId: string;
  state: string;
  committedOffset: number;
  chunkSize: number;
  fileName?: string;
}

interface UploadError {
  code?: string;
  activeUploadId?: string;
}

async function uploadConnection(deviceId: string): Promise<StoredPairing> {
  const pairing = await loadStoredPairing();
  if (pairing === undefined || pairing.deviceId !== deviceId) {
    throw new Error('配对已更换，请重新选择要上传的文件。');
  }
  return pairing;
}

function uploadErrorCode(response: PairedResponse): string {
  if (typeof response.result === 'string') {
    try {
      const body = JSON.parse(response.result) as UploadError | null;
      if (body !== null && typeof body.code === 'string') {
        return body.code;
      }
    } catch (_) {
      // A health-only server may return a plain-text response.
    }
  }
  return '';
}

function uploadActiveConflictId(response: PairedResponse): string {
  if (typeof response.result === 'string') {
    try {
      const body = JSON.parse(response.result) as UploadError | null;
      if (body !== null && typeof body.activeUploadId === 'string' && isUploadIdentifier(body.activeUploadId)) {
        return body.activeUploadId;
      }
    } catch (_) {
      // 健康检查服务器可能返回纯文本响应，此处忽略解析失败。
    }
  }
  return '';
}

function uploadErrorMessage(response: PairedResponse): string {
  switch (uploadErrorCode(response)) {
    case 'unauthorized': return '设备凭证已失效，请重新配对。';
    case 'upload_in_progress': return 'Windows 当前有一项上传任务。';
    case 'upload_busy': return 'Windows 正在校验该上传任务，请稍候重试。';
    case 'upload_not_found': return 'Windows 找不到该上传任务。';
    case 'integrity_check_failed': return '文件校验失败。请取消这项任务并重新选择文件。';
    case 'chunk_integrity_check_failed': return '分块传输校验不一致，请继续上传以自动重传该分块。';
    case 'invalid_chunk_sha256': return '分块校验摘要格式无效。';
    case 'insufficient_storage': return 'Windows 收件目录空间不足，释放空间后可以重试。';
    default: return `Windows 返回 HTTP ${response.responseCode}。请确认收件服务正在运行。`;
  }
}

function readUploadStatus(response: PairedResponse, draft: UploadDraft): UploadStatus {
  if (response.responseCode !== http.ResponseCode.OK && response.responseCode !== http.ResponseCode.CREATED) {
    throw new Error(uploadErrorMessage(response));
  }
  if (typeof response.result === 'string') {
    try {
      const result = JSON.parse(response.result) as UploadStatus | null;
      if (result !== null && isUploadIdentifier(result.uploadId) &&
        (draft.uploadId === '' || result.uploadId === draft.uploadId) && validTransferChunkSize(result.chunkSize) &&
        Number.isSafeInteger(result.committedOffset) && result.committedOffset >= 0 &&
        result.committedOffset <= draft.metadata.size &&
        (result.committedOffset === draft.metadata.size || result.committedOffset % result.chunkSize === 0) &&
        (result.state === 'receiving' || result.state === 'cancelled' || result.state === 'failed' ||
          (result.state === 'completed' && result.committedOffset === draft.metadata.size &&
            typeof result.fileName === 'string' && result.fileName.length > 0))) {
        return result;
      }
    } catch (_) {
      // Unparseable or invalid responses use the same protocol error.
    }
  }
  throw new Error('Windows 返回了无效的上传状态。');
}

async function openUpload(pairing: StoredPairing, draft: UploadDraft, remember?: () => Promise<void>): Promise<UploadStatus> {
  if (draft.uploadId !== '') {
    return readUploadStatus(await uploadRequest(pairing, http.RequestMethod.GET,
      `${uploadsPath}/${draft.uploadId}`), draft);
  }
  draft.createAttempted = true;
  if (remember !== undefined) {
    await remember();
  }
  let response = await uploadRequest(pairing, http.RequestMethod.POST, uploadsPath, JSON.stringify(draft.metadata));
  if (response.responseCode === 409 && uploadErrorCode(response) === 'upload_in_progress') {
    // 远端滞留旧活动上传时，尽力清理后自动重试一次创建。
    const conflictId = uploadActiveConflictId(response);
    if (conflictId.length > 0) {
      try {
        await uploadRequest(pairing, http.RequestMethod.DELETE, `${uploadsPath}/${conflictId}`);
      } catch (_) {
        // 清理失败时继续重试创建，由后续状态解析兜底。
      }
      response = await uploadRequest(pairing, http.RequestMethod.POST, uploadsPath, JSON.stringify(draft.metadata));
    }
  }
  if (response.responseCode >= 400 && response.responseCode < 500) {
    draft.createAttempted = false;
    if (remember !== undefined) {
      await remember();
    }
  }
  const status = readUploadStatus(response, draft);
  draft.uploadId = status.uploadId;
  if (remember !== undefined) {
    await remember();
  }
  return status;
}

/**
 * 执行完整上传流程：打开/创建远端任务 → 分块循环（单块校验、退避重试与状态对账）
 * → complete 落盘；期间通过长时任务保活并持续回报 Windows 已确认的偏移量。
 */
export async function sendUpload(draft: UploadDraft, progress: (committedOffset: number) => void,
  remember: () => Promise<void>, traceChunks: boolean, context?: common.Context): Promise<string> {
  controlChannelManager().beginActiveTransfer();
  if (context !== undefined) {
    await beginTransferKeepAlive(context, '正在上传文件到电脑', draft.metadata.fileName);
  }
  try {
    const pairing = await uploadConnection(draft.deviceId);
    let status = await openUpload(pairing, draft, remember);
    const path = `${uploadsPath}/${draft.uploadId}`;
    progress(status.committedOffset);
    if (context !== undefined && draft.metadata.size > 0) {
      const pct = Math.min(100, Math.floor((status.committedOffset * 100) / draft.metadata.size));
      updateTransferKeepAliveProgress('正在上传文件到电脑', draft.metadata.fileName + ' · ' + String(pct) + '%')
        .catch(() => {
        });
    }
    if (status.state === 'receiving' && status.committedOffset < draft.metadata.size) {
      let file: fileIo.File;
      await tryActivateReadPermission(draft.uri);
      try {
        file = await fileIo.open(draft.uri, fileIo.OpenMode.READ_ONLY);
      } catch (_) {
        throw new Error('应用无法读取原文件，请重新选择原文件后继续。');
      }
      try {
        const stat = await fileIo.stat(file.fd);
        if (stat.size !== draft.metadata.size || stat.mtime !== draft.modifiedAt) {
          throw new Error('所选文件已变化，请重新选择内容一致的原文件后继续。');
        }
        while (status.committedOffset < draft.metadata.size && status.state === 'receiving') {
          const offset = status.committedOffset;
          const length = Math.min(status.chunkSize, draft.metadata.size - offset);
          const chunk = await readUploadChunk(file.fd, offset, length);
          const chunkSha256 = await sha256ChunkHex(chunk);
          const chunkHeaders: Record<string, string> = { 'X-Chunk-Sha256': chunkSha256 };
          if (traceChunks) {
            hilog.info(0x0000, 'HclUpload', 'upload_chunk_attempt id=%{public}s offset=%{public}s bytes=%{public}d',
              draft.uploadId, offset.toString(), chunk.byteLength);
          }
          let attempt = 0;
          while (true) {
            let response: PairedResponse | undefined;
            try {
              response = await uploadRequest(pairing, http.RequestMethod.PUT, `${path}/chunks/${offset}`, chunk,
                15000, 0, chunkHeaders);
            } catch (_) {
              response = undefined;
            }
            if (response !== undefined && response.responseCode === http.ResponseCode.OK) {
              status = readUploadStatus(response, draft);
              break;
            }
            if (response !== undefined && response.responseCode === 422 &&
              uploadErrorCode(response) !== 'chunk_integrity_check_failed') {
              status = readUploadStatus(response, draft);
              break;
            }
            if (response !== undefined && (response.responseCode === 401 ||
              response.responseCode === 404 ||
              response.responseCode === 507)) {
              status = readUploadStatus(response, draft);
              break;
            }
            let probed: PairedResponse | undefined;
            try {
              probed = await uploadRequest(pairing, http.RequestMethod.GET, path);
            } catch (_) {
              probed = undefined;
            }
            if (probed !== undefined) {
              status = readUploadStatus(probed, draft);
              if (status.committedOffset > offset || status.state !== 'receiving') {
                break;
              }
            }
            if (attempt >= backoffDelays.length) {
              throw new Error('网络波动导致分块上传多次重试仍未确认。点「继续上传」可从断点恢复。');
            }
            await delayMs(backoffDelays[attempt]);
            attempt += 1;
          }
          progress(status.committedOffset);
          if (context !== undefined && draft.metadata.size > 0) {
            const pct = Math.min(100, Math.floor((status.committedOffset * 100) / draft.metadata.size));
            updateTransferKeepAliveProgress('正在上传文件到电脑', draft.metadata.fileName + ' · ' + String(pct) + '%')
              .catch(() => {
              });
          }
        }
      } finally {
        await fileIo.close(file);
      }
    }
    if (status.state === 'receiving') {
      status = readUploadStatus(await uploadRequest(pairing, http.RequestMethod.POST, `${path}/complete`,
        undefined, 120000), draft);
    }
    if (status.state === 'failed') {
      throw new Error('Windows 无法恢复该上传。请取消这项任务，再重新选择文件。');
    }
    if (status.state !== 'completed' || status.fileName === undefined) {
      throw new Error('该上传任务已停止。');
    }
    return status.fileName;
  } finally {
    controlChannelManager().endActiveTransfer();
    if (context !== undefined) {
      await endTransferKeepAlive(context);
    }
    if (isAbilityInBackground() && !controlChannelManager().hasActiveTransfer()) {
      controlChannelManager().suspendForBackground();
    }
  }
}

/** 取消远端上传任务，并要求 Windows 确认任务已进入 cancelled 状态。 */
export async function cancelUpload(draft: UploadDraft): Promise<void> {
  if (!draft.createAttempted) {
    return;
  }
  const pairing = await uploadConnection(draft.deviceId);
  const status = await openUpload(pairing, draft);
  if (status.state === 'completed') {
    throw new Error('Windows 已收到文件。点「继续上传」查看落盘结果。');
  }
  if (status.state === 'cancelled') {
    return;
  }
  const response = await uploadRequest(pairing, http.RequestMethod.DELETE, `${uploadsPath}/${draft.uploadId}`);
  if (readUploadStatus(response, draft).state !== 'cancelled') {
    throw new Error('Windows 未确认取消上传。');
  }
}
