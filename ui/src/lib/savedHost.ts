import {
  certificateSavedMessage,
  isCertificateFailure,
  normalizeFingerprint,
} from './certificate';
import {
  connectFailureMessage,
  getJson,
  isHostInfo,
} from './connect';
import {
  clearHostPairing,
  savedHostFingerprint,
} from './host';
import {
  nativeClearPin,
  nativePinHost,
  nativePlatform,
} from './native';

export type SavedHostResult = { ok: true } | { ok: false; reason: string };

export async function resumeSavedHost(host: string): Promise<SavedHostResult> {
  const fingerprint = savedHostFingerprint();
  const isHttps = host.toLowerCase().startsWith('https:');
  const normalized = normalizeFingerprint(fingerprint);

  if (isHttps && (!normalized || normalized.length !== 64)) {
    clearHostPairing();
    await nativeClearPin().catch(() => {});
    return {
      ok: false,
      reason:
        'The saved host has no valid certificate fingerprint. Pair this device again with a new QR code.',
    };
  }

  let reason = 'The saved host did not answer.';
  let certificateFailure = false;
  try {
    if (nativePlatform()) {
      await nativePinHost(host, normalized);
    }
    const reply = await getJson(`${host}/api/info`, normalized);
    if (reply.status >= 200 && reply.status < 300 && isHostInfo(reply.body)) {
      return { ok: true };
    }
    reason =
      reply.status >= 200 && reply.status < 300
        ? 'The saved host is not a StoryForge host.'
        : `The saved host answered with status ${reply.status}.`;
  } catch (cause) {
    certificateFailure = isCertificateFailure(cause);
    reason = connectFailureMessage(cause, { saved: true });
  }

  clearHostPairing();
  await nativeClearPin().catch(() => {});
  return {
    ok: false,
    reason: certificateFailure
      ? reason || certificateSavedMessage
      : `${reason} Check that it is running, then connect again.`,
  };
}
