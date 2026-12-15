export const certificateSavedMessage =
  'The host certificate does not match the fingerprint saved for this device. If the host certificate was replaced, pair this device again with a new QR code. If this was unexpected, the connection may be intercepted.';

export const certificateApiMessage =
  `${certificateSavedMessage} Reopen the app to return to the connect screen.`;

export const certificatePairingMessage =
  'The host certificate does not match the fingerprint from the QR code. Get a new QR code from the host Settings page, then try again. If this was unexpected, the connection may be intercepted.';

const certificatePattern = /certificate|ssl|tls|trust|cert_|pin mismatch/i;

export function normalizeFingerprint(value: string | null | undefined): string | null {
  if (!value) {
    return null;
  }
  const normalized = value.replace(/[\s:]/g, '').toLowerCase();
  return normalized.length > 0 ? normalized : null;
}

export function isCertificateFailure(cause: unknown): boolean {
  if (typeof cause === 'string') {
    return certificatePattern.test(cause);
  }
  if (typeof cause !== 'object' || cause === null) {
    return false;
  }
  const candidate = cause as { code?: unknown; message?: unknown };
  if (
    typeof candidate.code === 'string' &&
    /CERTIFICATE|PIN_MISMATCH|SSLHandshake|NSURLErrorServerCertificate/i.test(candidate.code)
  ) {
    return true;
  }
  const message = typeof candidate.message === 'string' ? candidate.message : '';
  return certificatePattern.test(message);
}
