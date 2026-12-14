import { BusinessError } from '@kit.BasicServicesKit';
import { http } from '@kit.NetworkKit';
import { rcp } from '@kit.RemoteCommunicationKit';
import { PairingInvitation, PairingPreview } from './PairingCode';
import { StoredPairing } from './PairingAsset';
import { AuthUnauthorizedError, acquireWsTicket, generateDeviceKeyPair, getValidSessionToken, WsTicketGrant } from './DeviceKeyAuth';
import type { DeviceKeyTier } from './DeviceKeyAuth';
import { closeAllTrustedSessions, fetchWithTrustedSession } from './TrustedDeviceSession';

interface PairingRequest {
  token: string;
  clientName?: string;
  clientInstanceId?: string;
  clientPublicKey?: string;
  clientKeyTier?: string;
}

export interface PairedResponse {
  responseCode: number;
  result: string | ArrayBuffer;
}

export interface RedeemedPairingResult {
  response: PairedResponse;
  privateKey: string;
  keyTier?: DeviceKeyTier;
}

export interface QrRedemptionPending {
  redemptionId: string;
  pollToken: string;
  deviceId: string;
  expiresInSeconds: number;
}

export interface QrRedemptionPollPayload {
  status: string;
  deviceId?: string;
  credential?: string | null;
}

interface QrRedemptionPendingPayload {
  status?: string;
  redemptionId?: string;
  pollToken?: string;
  deviceId?: string;
  expiresInSeconds?: number;
}

export function windowsConnectionMessage(code: number, https: boolean): string {
  switch (code) {
    case 2300007:
      return '无法连接 Windows。请检查服务是否启动，以及地址、端口和网络。';
    case 2300028:
      return '连接超时。请检查两端 Wi-Fi、Windows 防火墙和热点隔离。';
    case 2300047:
      return 'Windows 返回了重定向。请核对直接连接的地址和端口。';
    case 2300058:
    case 2300059:
    case 2300060:
    case 2300077:
      return 'HTTPS 身份校验失败。请核对 Windows 地址、CA 和公钥 PIN，或重新配对。';
    default:
      return https ? 'HTTPS 请求中断。请检查 Windows 服务、网络和配对信息。'
        : '请求中断。请检查 Windows 服务、地址和网络。';
  }
}

export function lanRequestOptions(method: http.RequestMethod): http.HttpRequestOptions {
  return {
    method: method,
    expectDataType: http.HttpDataType.STRING,
    usingCache: false,
    usingProxy: false,
    connectTimeout: 4000,
    readTimeout: 4000,
    maxLimit: 1024,
    maxRedirects: 0
  };
}

export function applyHttpsTrust(options: http.HttpRequestOptions, ca: string, pin: string): void {
  const lines = ca.match(/.{1,64}/g) ?? [];
  options.caData = `-----BEGIN CERTIFICATE-----\n${lines.join('\n')}\n-----END CERTIFICATE-----\n`;
  options.certificatePinning = { publicKeyHash: pin, hashAlgorithm: 'SHA-256' };
}

export async function redeemPairing(invitation: PairingInvitation, clientInstanceId?: string,
  clientName?: string): Promise<PairedResponse> {
  const body: PairingRequest = { token: invitation.token };
  if (clientInstanceId !== undefined && clientInstanceId.length > 0) {
    body.clientInstanceId = clientInstanceId;
  }
  if (clientName !== undefined && clientName.length > 0) {
    body.clientName = clientName;
  }
  return await secureRequest(invitation, 'POST', '/v1/pair', { 'Content-Type': 'application/json' },
    JSON.stringify(body), 4000, 0);
}

export async function redeemPairingWithKey(invitation: PairingInvitation, clientInstanceId?: string,
  clientName?: string): Promise<RedeemedPairingResult> {
  const keyPair = await generateDeviceKeyPair();
  const body: PairingRequest = {
    token: invitation.token,
    clientPublicKey: keyPair.publicKeySpkiBase64,
    clientKeyTier: keyPair.keyTier
  };
  if (clientInstanceId !== undefined && clientInstanceId.length > 0) {
    body.clientInstanceId = clientInstanceId;
  }
  if (clientName !== undefined && clientName.length > 0) {
    body.clientName = clientName;
  }
  const response = await secureRequest(invitation, 'POST', '/v1/pair', { 'Content-Type': 'application/json' },
    JSON.stringify(body), 4000, 0);
  return { response: response, privateKey: keyPair.privateKeyDerBase64, keyTier: keyPair.keyTier };
}

export function parseQrRedemptionPending(content: string): QrRedemptionPending | undefined {
  let payload: QrRedemptionPendingPayload | null = null;
  try {
    payload = JSON.parse(content) as QrRedemptionPendingPayload | null;
  } catch (_) {
    return undefined;
  }
  if (payload === null || payload.status !== 'pending' ||
    typeof payload.redemptionId !== 'string' || payload.redemptionId.length === 0 ||
    typeof payload.pollToken !== 'string' || payload.pollToken.length === 0 ||
    typeof payload.deviceId !== 'string' || payload.deviceId.length === 0) {
    return undefined;
  }
  return {
    redemptionId: payload.redemptionId,
    pollToken: payload.pollToken,
    deviceId: payload.deviceId,
    expiresInSeconds: typeof payload.expiresInSeconds === 'number' ? payload.expiresInSeconds : 60
  };
}

export async function pollQrRedemption(invitation: PairingPreview, redemptionId: string,
  pollToken: string): Promise<PairedResponse> {
  return await secureRequest(invitation, 'GET', '/v1/pair/redemptions/' + encodeURIComponent(redemptionId),
    { 'X-Pair-Token': pollToken }, undefined, 4000, 0);
}

export async function pairedTransferRequest(pairing: StoredPairing, method: http.RequestMethod, path: string,
  data?: string | ArrayBuffer, readTimeout: number = 15000, binaryLimit: number = 0,
  extraHeaders?: Record<string, string>): Promise<PairedResponse> {
  let token = '';
  try {
    token = await getValidSessionToken(pairing, false);
  } catch (error) {
    if (error instanceof AuthUnauthorizedError) {
      return { responseCode: 401, result: '{"code":"unauthorized"}' };
    }
    throw (error instanceof Error ? error : new Error('HTTPS 请求中断。请检查 Windows 服务、网络和配对信息。'));
  }
  const buildHeaders = (bearer: string): rcp.RequestHeaders => {
    const headers: rcp.RequestHeaders = { 'Authorization': 'Bearer ' + bearer };
    if (data !== undefined) {
      headers['Content-Type'] = typeof data === 'string' ? 'application/json' : 'application/octet-stream';
    }
    if (extraHeaders !== undefined) {
      const names: string[] = Object.keys(extraHeaders);
      for (let i = 0; i < names.length; i++) {
        headers[names[i]] = extraHeaders[names[i]];
      }
    }
    return headers;
  };
  let response = await secureRequest(pairing, method, path, buildHeaders(token), data, readTimeout, binaryLimit);
  if (response.responseCode === 401 && pairing.privateKey !== undefined && pairing.privateKey.length > 0) {
    let refreshedToken = '';
    try {
      refreshedToken = await getValidSessionToken(pairing, true);
    } catch (error) {
      if (error instanceof AuthUnauthorizedError) {
        return { responseCode: 401, result: '{"code":"unauthorized"}' };
      }
      throw (error instanceof Error ? error : new Error('HTTPS 请求中断。请检查 Windows 服务、网络和配对信息。'));
    }
    response = await secureRequest(pairing, method, path, buildHeaders(refreshedToken), data, readTimeout,
      binaryLimit);
  }
  return response;
}

export function closeAllPooledSessions(): void {
  closeAllTrustedSessions();
}

/**
 * 为投屏媒体通道等一次性 WSS 连接签发单次即焚 WebSocket 票据。
 * 票据仅可使用一次，服务端校验通过后立即作废。
 */
export async function issueSingleUseWsTicket(pairing: StoredPairing): Promise<WsTicketGrant> {
  return await acquireWsTicket(pairing);
}

async function secureRequest(pairing: PairingPreview, method: rcp.HttpMethod, path: string,
  headers: rcp.RequestHeaders, data: string | ArrayBuffer | undefined, timeout: number,
  binaryLimit: number): Promise<PairedResponse> {
  try {
    const fetched = await fetchWithTrustedSession(pairing, method, path, headers, data, timeout, binaryLimit);
    return { responseCode: fetched.statusCode, result: fetched.result };
  } catch (error) {
    if (error instanceof Error && error.message === 'RESPONSE_LIMIT_EXCEEDED') {
      throw new Error('Windows 返回的响应超出大小限制。');
    }
    const code = (error as BusinessError).code;
    if (code === 1007900035 || code === 1007900090) {
      throw new Error(windowsConnectionMessage(2300060, true));
    }
    throw new Error(windowsConnectionMessage(code >= 1007900000 && code < 1007900100 ?
      2300000 + (code - 1007900000) : 0, true));
  }
}
