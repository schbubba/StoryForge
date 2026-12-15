import { Capacitor, registerPlugin } from '@capacitor/core';

export interface NativeProbeReply {
  status: number;
  body: string;
  fingerprint?: string | null;
}

export interface NativeProbeOptions {
  url: string;
  fingerprint?: string | null;
}

interface StoryForgeNativePlugin {
  probe(options: NativeProbeOptions): Promise<NativeProbeReply>;
  setPinnedHost(options: { origin: string; fingerprint?: string | null }): Promise<void>;
  clearPinnedHost(): Promise<void>;
}

const StoryForgeNative = registerPlugin<StoryForgeNativePlugin>('StoryForgeNative');

export class NativePinError extends Error {
  readonly code: string;

  constructor(message: string, code: string) {
    super(message);
    this.name = 'NativePinError';
    this.code = code;
  }
}

export class ScanCancelledError extends Error {
  constructor(message: string) {
    super(message);
    this.name = 'ScanCancelledError';
  }
}

export class CameraPermissionError extends Error {
  constructor(message: string) {
    super(message);
    this.name = 'CameraPermissionError';
  }
}

export const nativePlatform = () => Capacitor.isNativePlatform();

function errorCodeOf(cause: unknown): string | null {
  if (typeof cause !== 'object' || cause === null) {
    return null;
  }
  const code = (cause as { code?: unknown }).code;
  return typeof code === 'string' ? code : null;
}

export async function nativeProbe(
  url: string,
  fingerprint: string | null = null,
): Promise<NativeProbeReply> {
  try {
    return await StoryForgeNative.probe({
      url,
      fingerprint: fingerprint ?? undefined,
    });
  } catch (cause) {
    const code = errorCodeOf(cause) ?? 'NATIVE_PROBE_FAILED';
    const message =
      cause instanceof Error
        ? cause.message
        : typeof cause === 'string'
          ? cause
          : 'The native host check failed.';
    throw new NativePinError(message, code);
  }
}

export async function nativePinHost(
  origin: string,
  fingerprint: string | null,
): Promise<void> {
  if (!nativePlatform()) {
    return;
  }
  await StoryForgeNative.setPinnedHost({
    origin,
    fingerprint: fingerprint ?? undefined,
  });
}

export async function nativeClearPin(): Promise<void> {
  if (!nativePlatform()) {
    return;
  }
  await StoryForgeNative.clearPinnedHost();
}

export async function scanPairingQr(): Promise<string> {
  const { CapacitorBarcodeScanner, CapacitorBarcodeScannerTypeHint } =
    await import('@capacitor/barcode-scanner');
  let result;
  try {
    result = await CapacitorBarcodeScanner.scanBarcode({
      hint: CapacitorBarcodeScannerTypeHint.QR_CODE,
      scanInstructions: 'Scan the pairing QR code from the host Settings page.',
      scanText: 'Scan QR code',
      cancelButtonAccessibilityLabel: 'Cancel scanning',
      torchButtonOnAccessibilityLabel: 'Turn off flashlight',
      torchButtonOffAccessibilityLabel: 'Turn on flashlight',
    });
  } catch (cause) {
    const code = errorCodeOf(cause) ?? '';
    const message = cause instanceof Error ? cause.message : '';
    if (code.endsWith('0006') || /cancel/i.test(message)) {
      throw new ScanCancelledError('QR scanning was cancelled.');
    }
    if (
      code.endsWith('0007') ||
      /camera access|permission/i.test(code) ||
      /camera access|permission/i.test(message)
    ) {
      throw new CameraPermissionError('Camera access is denied.');
    }
    throw new Error('Cannot scan the QR code.');
  }
  const value = result?.ScanResult?.trim();
  if (!value) {
    throw new Error('The QR code did not contain a pairing link.');
  }
  return value;
}
