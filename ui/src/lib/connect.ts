import type { HostInfo, ReadinessSummary } from '../api/client';
import {
  certificatePairingMessage,
  certificateSavedMessage,
  isCertificateFailure,
} from './certificate';
import { nativePlatform, nativeProbe } from './native';

export interface JsonReply {
  status: number;
  body: unknown;
  fingerprint?: string | null;
}

export interface HostProbe {
  info: HostInfo;
  readiness: ReadinessSummary | null;
  readinessNote: string | null;
  fingerprint: string | null;
}

export interface HostProbeOptions {
  fingerprint?: string | null;
}

export interface ConnectTarget {
  origin: string;
  pairingCode: string | null;
  fingerprint: string | null;
  target: string;
}

export interface ConnectHost extends ConnectTarget, HostProbe {
  pairing: boolean;
}

export class ConnectError extends Error {
  constructor(message: string) {
    super(message);
    this.name = 'ConnectError';
  }
}

export async function getJson(
  url: string,
  fingerprint: string | null = null,
): Promise<JsonReply> {
  if (nativePlatform()) {
    const response = await nativeProbe(url, fingerprint);
    let body: unknown = response.body;
    if (typeof body === 'string') {
      if (body) {
        try {
          body = JSON.parse(body);
        } catch {
          // Keep the raw body so the caller can reject a non-JSON answer.
        }
      } else {
        body = null;
      }
    }
    return {
      status: response.status,
      body,
      fingerprint: response.fingerprint ?? null,
    };
  }

  const controller = new AbortController();
  const timer = setTimeout(() => controller.abort(), 5000);
  try {
    const response = await fetch(url, {
      headers: { Accept: 'application/json' },
      signal: controller.signal,
    });
    const text = await response.text();
    let body: unknown = null;
    if (text) {
      try {
        body = JSON.parse(text);
      } catch {
        body = text;
      }
    }
    return { status: response.status, body };
  } finally {
    clearTimeout(timer);
  }
}

export function isHostInfo(value: unknown): value is HostInfo {
  if (typeof value !== 'object' || value === null) {
    return false;
  }
  const info = value as Partial<HostInfo>;
  return (
    info.product === 'StoryForge' &&
    typeof info.version === 'string' &&
    info.version.length > 0 &&
    (info.securityMode === 'local' || info.securityMode === 'network') &&
    Array.isArray(info.capabilities) &&
    info.capabilities.every((capability) => typeof capability === 'string')
  );
}

function isReadinessSummary(value: unknown): value is ReadinessSummary {
  if (typeof value !== 'object' || value === null) {
    return false;
  }
  const readiness = value as Partial<ReadinessSummary>;
  return readiness.status === 'ready' || readiness.status === 'degraded';
}

export function buildPairingTarget(
  origin: string,
  code: string,
  fingerprint: string | null,
): string {
  const query = new URLSearchParams();
  query.set('code', code);
  if (fingerprint) {
    query.set('fingerprint', fingerprint);
  }
  return `${origin}/pair?${query.toString()}`;
}

export function parseConnectTarget(
  value: string,
  manualCode: string,
  requireCode: boolean,
): ConnectTarget {
  let url: URL;
  try {
    url = new URL(value.trim());
  } catch {
    throw new ConnectError(
      'Enter a full host URL, for example https://192.168.1.20:5180, or paste the pairing link from the QR code.',
    );
  }

  if (url.protocol !== 'http:' && url.protocol !== 'https:') {
    throw new ConnectError('The host URL must start with http:// or https://.');
  }
  if (url.username || url.password) {
    throw new ConnectError('Do not include a user name or password in the host URL.');
  }

  const pairLink = url.pathname.replace(/\/+$/, '') === '/pair';
  const linkCode = pairLink ? url.searchParams.get('code')?.trim() || null : null;
  if (pairLink && !linkCode) {
    throw new ConnectError(
      'The pairing link has no one-time code. Ask the owner for a new code.',
    );
  }

  const fingerprint = pairLink
    ? url.searchParams.get('fingerprint')?.trim() || null
    : null;
  if (pairLink && !fingerprint) {
    throw new ConnectError(
      'The pairing link has no certificate fingerprint. Ask the owner for a new QR code.',
    );
  }
  const pairingCode = linkCode ?? (manualCode.trim() || null);
  if (requireCode && !pairingCode) {
    throw new ConnectError('Enter the one-time code from the host.');
  }

  return {
    origin: url.origin,
    pairingCode,
    fingerprint,
    target: pairingCode
      ? buildPairingTarget(url.origin, pairingCode, fingerprint)
      : url.origin,
  };
}

export async function probeHost(
  origin: string,
  options: HostProbeOptions = {},
): Promise<HostProbe> {
  const expectedFingerprint = options.fingerprint ?? null;
  const infoReply = await getJson(`${origin}/api/info`, expectedFingerprint);
  if (infoReply.status < 200 || infoReply.status >= 300) {
    throw new ConnectError(
      `The host answered with status ${infoReply.status}. Check that the URL points to the StoryForge host.`,
    );
  }
  if (!isHostInfo(infoReply.body)) {
    throw new ConnectError(
      'That address answered but is not a StoryForge host. Check the URL and try again.',
    );
  }

  const confirmedFingerprint = expectedFingerprint ?? infoReply.fingerprint ?? null;
  let readiness: ReadinessSummary | null = null;
  let readinessNote: string | null = null;
  try {
    const readyReply = await getJson(
      `${origin}/api/health/ready/summary`,
      confirmedFingerprint,
    );
    if (
      readyReply.status >= 200 &&
      readyReply.status < 300 &&
      isReadinessSummary(readyReply.body)
    ) {
      readiness = readyReply.body;
    } else if (readyReply.status >= 200 && readyReply.status < 300) {
      readinessNote = 'Readiness is unavailable.';
    } else {
      readinessNote = `Readiness is unavailable (status ${readyReply.status}).`;
    }
  } catch (cause) {
    if (isCertificateFailure(cause)) {
      throw cause;
    }
    readinessNote = 'Readiness is unavailable.';
  }

  return {
    info: infoReply.body,
    readiness,
    readinessNote,
    fingerprint: confirmedFingerprint,
  };
}

export function connectFailureMessage(
  cause: unknown,
  options: { saved?: boolean } = {},
): string {
  if (isCertificateFailure(cause)) {
    return options.saved ? certificateSavedMessage : certificatePairingMessage;
  }
  return 'Cannot reach the host. Check the URL and that the host is running, then try again. If this is a browser and the host uses a self-signed certificate, install its CA certificate first.';
}
