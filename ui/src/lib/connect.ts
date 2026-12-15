import { Capacitor, CapacitorHttp } from '@capacitor/core';
import type { HostInfo, Readiness } from '../api/client';

export interface JsonReply {
  status: number;
  body: unknown;
}

export interface HostProbe {
  info: HostInfo;
  readiness: Readiness | null;
  readinessNote: string | null;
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

export async function getJson(url: string): Promise<JsonReply> {
  if (Capacitor.isNativePlatform()) {
    const response = await CapacitorHttp.request({
      url,
      method: 'GET',
      headers: { Accept: 'application/json' },
      connectTimeout: 5000,
      readTimeout: 5000,
    });
    let body: unknown = response.data;
    if (typeof body === 'string') {
      try {
        body = JSON.parse(body);
      } catch {
        // Keep the raw body so the caller can reject a non-JSON answer.
      }
    }
    return { status: response.status, body };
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

function isReadiness(value: unknown): value is Readiness {
  if (typeof value !== 'object' || value === null) {
    return false;
  }
  const readiness = value as Partial<Readiness>;
  return typeof readiness.status === 'string' && Array.isArray(readiness.checks);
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

  const query = new URLSearchParams();
  if (pairingCode) {
    query.set('code', pairingCode);
    if (fingerprint) {
      query.set('fingerprint', fingerprint);
    }
  }

  return {
    origin: url.origin,
    pairingCode,
    fingerprint,
    target: pairingCode ? `${url.origin}/pair?${query.toString()}` : url.origin,
  };
}

export async function probeHost(origin: string): Promise<HostProbe> {
  const infoReply = await getJson(`${origin}/api/info`);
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

  let readiness: Readiness | null = null;
  let readinessNote: string | null = null;
  try {
    const readyReply = await getJson(`${origin}/api/health/ready`);
    if (readyReply.status === 401 || readyReply.status === 403) {
      readinessNote = 'Sign in to check readiness.';
    } else if (
      readyReply.status >= 200 &&
      readyReply.status < 300 &&
      isReadiness(readyReply.body)
    ) {
      readiness = readyReply.body;
    } else {
      readinessNote = `Readiness is unavailable (status ${readyReply.status}).`;
    }
  } catch {
    readinessNote = 'Readiness is unavailable.';
  }

  return { info: infoReply.body, readiness, readinessNote };
}

export function connectFailureMessage(cause: unknown): string {
  const message =
    cause instanceof Error ? cause.message : typeof cause === 'string' ? cause : '';
  if (/certificate|ssl|tls|trust|cert_/i.test(message)) {
    return 'The host certificate is not trusted. Install the host CA certificate or use a trusted certificate, then try again.';
  }
  return 'Cannot reach the host. Check the URL and that the host is running. If the host uses a self-signed certificate, install its CA certificate first, then try again.';
}
