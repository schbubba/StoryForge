import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import * as native from './native';
import { saveHostPairing } from './host';
import { resumeSavedHost } from './savedHost';

vi.mock('./native', () => ({
  nativePlatform: vi.fn(() => true),
  nativeProbe: vi.fn(),
  nativePinHost: vi.fn().mockResolvedValue(undefined),
  nativeClearPin: vi.fn().mockResolvedValue(undefined),
}));

const origin = 'https://host.test:5180';
const fingerprint = 'b'.repeat(64);
const networkInfo = {
  product: 'StoryForge',
  version: '1.0.0',
  securityMode: 'network',
  capabilities: ['runs'],
};

beforeEach(() => {
  vi.mocked(native.nativePlatform).mockReturnValue(true);
  vi.mocked(native.nativeProbe).mockReset();
  vi.mocked(native.nativePinHost).mockReset().mockResolvedValue(undefined);
  vi.mocked(native.nativeClearPin).mockReset().mockResolvedValue(undefined);
});

afterEach(() => {
  window.localStorage.removeItem('storivara.host');
  window.localStorage.removeItem('storivara.hostFingerprint');
});

describe('resumeSavedHost', () => {
  it('clears the saved pairing and explains recovery after a certificate mismatch', async () => {
    saveHostPairing(origin, fingerprint);
    vi.mocked(native.nativeProbe).mockRejectedValue({
      code: 'CERTIFICATE_PIN_MISMATCH',
      message: 'The host certificate does not match the confirmed fingerprint.',
    });

    const result = await resumeSavedHost(origin);

    expect(result.ok).toBe(false);
    if (!result.ok) {
      expect(result.reason).toMatch(/does not match the fingerprint saved for this device/i);
      expect(result.reason).toMatch(/pair this device again with a new QR code/i);
    }
    expect(native.nativePinHost).toHaveBeenCalledWith(origin, fingerprint);
    expect(native.nativeProbe).toHaveBeenCalledWith(`${origin}/api/info`, fingerprint);
    expect(native.nativeClearPin).toHaveBeenCalledOnce();
    expect(window.localStorage.getItem('storivara.host')).toBeNull();
    expect(window.localStorage.getItem('storivara.hostFingerprint')).toBeNull();
  });

  it('requires a new pairing when an HTTPS saved host has no valid pin', async () => {
    saveHostPairing(origin, null);

    const result = await resumeSavedHost(origin);

    expect(result).toEqual({
      ok: false,
      reason:
        'The saved host has no valid certificate fingerprint. Pair this device again with a new QR code.',
    });
    expect(native.nativeProbe).not.toHaveBeenCalled();
    expect(native.nativeClearPin).toHaveBeenCalledOnce();
    expect(window.localStorage.getItem('storivara.host')).toBeNull();
  });

  it('accepts a saved host whose pinned answer is StoryForge', async () => {
    saveHostPairing(origin, fingerprint);
    vi.mocked(native.nativeProbe).mockResolvedValue({
      status: 200,
      body: JSON.stringify(networkInfo),
      fingerprint,
    });

    await expect(resumeSavedHost(origin)).resolves.toEqual({ ok: true });
    expect(native.nativePinHost).toHaveBeenCalledWith(origin, fingerprint);
    expect(native.nativeClearPin).not.toHaveBeenCalled();
    expect(window.localStorage.getItem('storivara.host')).toBe(origin);
    expect(window.localStorage.getItem('storivara.hostFingerprint')).toBe(fingerprint);
  });

  it('clears a saved host that no longer answers', async () => {
    saveHostPairing(origin, fingerprint);
    vi.mocked(native.nativeProbe).mockRejectedValue(
      Object.assign(new Error('offline'), { code: 'CONNECT_FAILED' }),
    );

    const result = await resumeSavedHost(origin);

    expect(result.ok).toBe(false);
    if (!result.ok) {
      expect(result.reason).toMatch(/cannot reach the host/i);
      expect(result.reason).toMatch(/Check that it is running/i);
    }
    expect(native.nativeClearPin).toHaveBeenCalledOnce();
    expect(window.localStorage.getItem('storivara.host')).toBeNull();
  });
});

