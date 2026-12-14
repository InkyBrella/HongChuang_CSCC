/**
 * @file 可信设备 HTTPS 会话池模块。
 * 维护按完整信任域（端点 + CA 证书 + 公钥指纹）隔离的 rcp.Session LRU
 * 会话池，供可信请求复用长连接；不同信任域的会话严格隔离，防止跨根 CA
 * 的连接复用污染，池满后按最近最少使用策略淘汰。
 */
import { util } from '@kit.ArkTS';
import { rcp } from '@kit.RemoteCommunicationKit';
import { PairingPreview } from './PairingCode';

export interface TrustedFetchResult {
  statusCode: number;
  result: string | ArrayBuffer;
}

const MAX_POOLED_SESSIONS = 6;
const DEFAULT_MAX_TEXT_BYTES = 262144;

class PooledSessionEntry {
  readonly key: string;
  readonly session: rcp.Session;

  constructor(key: string, session: rcp.Session) {
    this.key = key;
    this.session = session;
  }
}

class TrustedSessionPool {
  private entries: PooledSessionEntry[] = [];

  get(key: string): rcp.Session | undefined {
    for (let i = 0; i < this.entries.length; i++) {
      if (this.entries[i].key === key) {
        const entry = this.entries.splice(i, 1)[0];
        this.entries.push(entry);
        return entry.session;
      }
    }
    return undefined;
  }

  put(key: string, session: rcp.Session): void {
    for (let i = 0; i < this.entries.length; i++) {
      if (this.entries[i].key === key) {
        const replaced = this.entries.splice(i, 1)[0];
        replaced.session.close();
        break;
      }
    }
    this.entries.push(new PooledSessionEntry(key, session));
    while (this.entries.length > MAX_POOLED_SESSIONS) {
      const evicted = this.entries.shift();
      if (evicted !== undefined) {
        evicted.session.close();
      }
    }
  }

  evict(key: string, session: rcp.Session): boolean {
    for (let i = 0; i < this.entries.length; i++) {
      if (this.entries[i].key === key && this.entries[i].session === session) {
        const removed = this.entries.splice(i, 1)[0];
        removed.session.close();
        return true;
      }
    }
    return false;
  }

  removeByKey(key: string): boolean {
    for (let i = 0; i < this.entries.length; i++) {
      if (this.entries[i].key === key) {
        const removed = this.entries.splice(i, 1)[0];
        removed.session.close();
        return true;
      }
    }
    return false;
  }

  removeByKeyPrefix(prefix: string): number {
    let removedCount = 0;
    for (let i = this.entries.length - 1; i >= 0; i--) {
      if (this.entries[i].key.startsWith(prefix)) {
        const removed = this.entries.splice(i, 1)[0];
        removed.session.close();
        removedCount++;
      }
    }
    return removedCount;
  }

  closeAll(): void {
    while (this.entries.length > 0) {
      const removed = this.entries.shift();
      if (removed !== undefined) {
        removed.session.close();
      }
    }
  }

  getSize(): number {
    return this.entries.length;
  }
}

let sessionReuseEnabled = true;
const sessionPool = new TrustedSessionPool();

/**
 * 设置是否允许复用池化会话。
 */
export function setSessionReuseEnabled(enabled: boolean): void {
  sessionReuseEnabled = enabled;
}

/**
 * 查询会话复用开关状态。
 */
export function isSessionReuseEnabled(): boolean {
  return sessionReuseEnabled;
}

/**
 * 驱逐指定配对信任域对应的池化会话。
 */
export function evictTrustedSession(pairing: PairingPreview): void {
  sessionPool.removeByKey(buildPoolKey(pairing));
}

/**
 * 驱逐指定端点下全部池化会话。
 */
export function evictTrustedSessionsByEndpoint(address: string, port: string): void {
  sessionPool.removeByKeyPrefix(address + ':' + port + '|');
}

/**
 * 关闭并清空整个会话池。
 */
export function closeAllTrustedSessions(): void {
  sessionPool.closeAll();
}

/**
 * 获取当前池内会话数量。
 */
export function getTrustedSessionPoolSize(): number {
  return sessionPool.getSize();
}

/**
 * 将 Base64 编码的 DER 证书转换为 PEM 文本。
 */
export function buildCaPemFromDerBase64(caDer: string): string {
  const normalized = caDer.replace(/\s/g, '');
  const lines = normalized.match(/.{1,64}/g) ?? [];
  return `-----BEGIN CERTIFICATE-----\n${lines.join('\n')}\n-----END CERTIFICATE-----\n`;
}

/**
 * 以信任域隔离方式发起 HTTPS 请求，按需复用或新建会话。
 */
export async function fetchWithTrustedSession(pairing: PairingPreview, method: rcp.HttpMethod, path: string,
  headers: rcp.RequestHeaders, data: string | ArrayBuffer | undefined, timeoutMs: number,
  binaryLimit: number, maxTextBytes: number = DEFAULT_MAX_TEXT_BYTES): Promise<TrustedFetchResult> {
  const url = 'https://' + pairing.address + ':' + pairing.port + path;
  const caPem = buildCaPemFromDerBase64(pairing.caDer);
  const isBinaryResponse = binaryLimit > 0;
  const capacity = isBinaryResponse ? binaryLimit : (maxTextBytes > 0 ? maxTextBytes : 0);
  const poolKey = buildPoolKey(pairing);
  const reuseEnabled = sessionReuseEnabled;
  let session: rcp.Session;
  if (reuseEnabled) {
    const pooled = sessionPool.get(poolKey);
    if (pooled !== undefined) {
      session = pooled;
    } else {
      session = createTrustedSession(pairing, timeoutMs, caPem);
      sessionPool.put(poolKey, session);
    }
  } else {
    session = createTrustedSession(pairing, timeoutMs, caPem);
  }
  const requestHeaders = reuseEnabled ? headers : copyHeadersWithConnectionClose(headers);
  const request = new rcp.Request(url, method, requestHeaders, data);
  request.configuration = buildTrustedConfiguration(pairing, timeoutMs, caPem);
  const receiveBuffer = new Uint8Array(capacity);
  let receivedSize = 0;
  let overflowed = false;
  const onDataReceive = (incomingData: ArrayBuffer): void => {
    if (overflowed) {
      return;
    }
    const chunk = new Uint8Array(incomingData);
    if (receivedSize + chunk.length > receiveBuffer.length) {
      overflowed = true;
      session.cancel(request);
      return;
    }
    receiveBuffer.set(chunk, receivedSize);
    receivedSize += chunk.length;
  };
  request.destination = onDataReceive;
  try {
    const response = await session.fetch(request);
    if (overflowed) {
      throw new Error('RESPONSE_LIMIT_EXCEEDED');
    }
    return buildFetchResult(response.statusCode, receiveBuffer, receivedSize, isBinaryResponse);
  } catch (error) {
    if (overflowed) {
      throw new Error('RESPONSE_LIMIT_EXCEEDED');
    }
    if (reuseEnabled) {
      sessionPool.evict(poolKey, session);
    }
    throw (error instanceof Error ? error : new Error('HTTPS 请求中断。请检查 Windows 服务、网络和配对信息。'));
  } finally {
    if (!reuseEnabled) {
      session.close();
    }
  }
}

function buildPoolKey(pairing: PairingPreview): string {
  return pairing.address + ':' + pairing.port + '|' + pairing.pin + '|' + pairing.caDer.replace(/\s/g, '');
}

function createTrustedSession(pairing: PairingPreview, timeoutMs: number, caPem: string): rcp.Session {
  const sessionConfiguration: rcp.SessionConfiguration = {
    requestConfiguration: buildTrustedConfiguration(pairing, timeoutMs, caPem)
  };
  return rcp.createSession(sessionConfiguration);
}

function buildTrustedConfiguration(pairing: PairingPreview, timeoutMs: number, caPem: string): rcp.Configuration {
  const timeout: rcp.Timeout = { connectMs: timeoutMs, transferMs: timeoutMs };
  const transfer: rcp.TransferConfiguration = { autoRedirect: false, timeout: timeout };
  const certificateAuthority: rcp.CertificateAuthority = { content: caPem };
  const certificatePinning: rcp.CertificatePinning = {
    kind: 'public-key',
    publicKeyHash: pairing.pin,
    hashAlgorithm: 'SHA-256'
  };
  const security: rcp.SecurityConfiguration = {
    remoteValidation: certificateAuthority,
    certificatePinning: certificatePinning
  };
  const configuration: rcp.Configuration = {
    transfer: transfer,
    proxy: 'no-proxy',
    security: security
  };
  return configuration;
}

function copyHeadersWithConnectionClose(headers: rcp.RequestHeaders): rcp.RequestHeaders {
  const copied: rcp.RequestHeaders = {};
  const names: string[] = Object.keys(headers);
  for (let i = 0; i < names.length; i++) {
    copied[names[i]] = headers[names[i]];
  }
  copied['Connection'] = 'close';
  return copied;
}

function buildFetchResult(statusCode: number, receiveBuffer: Uint8Array, receivedSize: number,
  isBinaryResponse: boolean): TrustedFetchResult {
  if (isBinaryResponse) {
    return { statusCode: statusCode, result: receiveBuffer.buffer.slice(0, receivedSize) };
  }
  const decoder = util.TextDecoder.create('utf-8');
  return { statusCode: statusCode, result: decoder.decodeToString(receiveBuffer.subarray(0, receivedSize)) };
}
