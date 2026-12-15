import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import * as native from '../lib/native';
import { ConnectPage } from './ConnectPage';

vi.mock('../lib/native', async (importOriginal) => {
  const actual = await importOriginal<typeof import('../lib/native')>();
  return {
    ...actual,
    nativePlatform: vi.fn(() => true),
    nativeProbe: vi.fn(),
    nativePinHost: vi.fn().mockResolvedValue(undefined),
    nativeClearPin: vi.fn().mockResolvedValue(undefined),
    scanPairingQr: vi.fn(),
  };
});

const fingerprint = 'a'.repeat(64);
const networkInfo = {
  product: 'StoryForge',
  version: '1.0.0',
  securityMode: 'network',
  capabilities: ['runs'],
};

function mockProbe(
  origin: string,
  options: { fingerprint?: string; readinessStatus?: number } = {},
) {
  vi.mocked(native.nativeProbe).mockImplementation(async (url, pin) => {
    if (url === `${origin}/api/info`) {
      return {
        status: 200,
        body: JSON.stringify(networkInfo),
        fingerprint: pin ?? options.fingerprint ?? fingerprint,
      };
    }
    if (url === `${origin}/api/health/ready`) {
      if (options.readinessStatus === 401) {
        return {
          status: 401,
          body: JSON.stringify({ error: 'Authentication required.' }),
          fingerprint: pin ?? fingerprint,
        };
      }
      return {
        status: 200,
        body: JSON.stringify({
          status: 'ready',
          checks: [{ name: 'host', status: 'ok', detail: null }],
        }),
        fingerprint: pin ?? fingerprint,
      };
    }
    throw new Error(`Unexpected probe: ${url}`);
  });
}

beforeEach(() => {
  vi.mocked(native.nativePlatform).mockReturnValue(true);
  vi.mocked(native.nativeProbe).mockReset();
  vi.mocked(native.nativePinHost).mockReset().mockResolvedValue(undefined);
  vi.mocked(native.nativeClearPin).mockReset().mockResolvedValue(undefined);
  vi.mocked(native.scanPairingQr).mockReset();
});

afterEach(() => {
  window.localStorage.removeItem('storivara.host');
  window.localStorage.removeItem('storivara.hostFingerprint');
});

describe('ConnectPage in the native shell', () => {
  it('pins an HTTPS host after showing its observed certificate fingerprint', async () => {
    const origin = 'https://host.test:5180';
    mockProbe(origin);
    const onConnect = vi.fn();

    render(<ConnectPage onConnect={onConnect} />);
    const input = screen.getByLabelText('Host URL');
    await userEvent.clear(input);
    await userEvent.type(input, origin);
    await userEvent.click(screen.getByRole('button', { name: 'Connect' }));

    expect(await screen.findByText(fingerprint)).toBeInTheDocument();
    expect(native.nativeProbe).toHaveBeenCalledWith(`${origin}/api/info`, null);
    const next = screen.getByRole('button', { name: 'Continue to host' });
    expect(next).toBeDisabled();

    await userEvent.click(
      screen.getByLabelText("I compared this fingerprint with the host's Settings page."),
    );
    await userEvent.click(next);

    await waitFor(() =>
      expect(native.nativePinHost).toHaveBeenCalledWith(origin, fingerprint),
    );
    expect(onConnect).toHaveBeenCalledWith(origin);
    expect(window.localStorage.getItem('storivara.host')).toBe(origin);
    expect(window.localStorage.getItem('storivara.hostFingerprint')).toBe(fingerprint);
  });

  it('shows certificate recovery when the QR fingerprint does not match the host', async () => {
    const origin = 'https://host.test:5180';
    vi.mocked(native.nativeProbe).mockRejectedValue(
      new native.NativePinError(
        'The host certificate does not match the confirmed fingerprint.',
        'CERTIFICATE_PIN_MISMATCH',
      ),
    );
    const onConnect = vi.fn();

    render(<ConnectPage onConnect={onConnect} />);
    const input = screen.getByLabelText('Host URL');
    await userEvent.clear(input);
    await userEvent.type(
      input,
      `${origin}/pair?code=ABCD2345&fingerprint=${fingerprint}`,
    );
    await userEvent.click(screen.getByRole('button', { name: 'Connect' }));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent(/does not match the fingerprint from the QR code/i);
    expect(alert).toHaveTextContent(/Get a new QR code/i);
    expect(native.nativePinHost).not.toHaveBeenCalled();
    expect(onConnect).not.toHaveBeenCalled();
    expect(window.localStorage.getItem('storivara.host')).toBeNull();
    expect(window.localStorage.getItem('storivara.hostFingerprint')).toBeNull();
  });

  it('fills the host field from the native QR camera scanner', async () => {
    const origin = 'https://host.test:5180';
    const link = `${origin}/pair?code=ABCD2345&fingerprint=${fingerprint}`;
    mockProbe(origin, { fingerprint });
    vi.mocked(native.scanPairingQr).mockResolvedValue(link);

    render(<ConnectPage onConnect={vi.fn()} />);
    await userEvent.click(screen.getByRole('button', { name: 'Scan QR code' }));

    const input = screen.getByLabelText('Host URL');
    await waitFor(() => expect(input).toHaveValue(link));
    expect(native.scanPairingQr).toHaveBeenCalledOnce();

    await userEvent.click(screen.getByRole('button', { name: 'Connect' }));
    expect(await screen.findByText(fingerprint)).toBeInTheDocument();
    expect(native.nativeProbe).toHaveBeenCalledWith(`${origin}/api/info`, fingerprint);
  });

  it('explains how to recover when camera access is denied', async () => {
    vi.mocked(native.scanPairingQr).mockRejectedValue(
      new native.CameraPermissionError('Camera access is denied.'),
    );

    render(<ConnectPage onConnect={vi.fn()} />);
    await userEvent.click(screen.getByRole('button', { name: 'Scan QR code' }));

    expect(await screen.findByRole('alert')).toHaveTextContent(
      /Camera access is denied/i,
    );
    expect(screen.getByLabelText('Host URL')).toHaveValue('http://127.0.0.1:5180');
  });

  it('rejects a scanned QR code that is not a pairing link', async () => {
    vi.mocked(native.scanPairingQr).mockResolvedValue('https://example.test/not-pairing');

    render(<ConnectPage onConnect={vi.fn()} />);
    await userEvent.click(screen.getByRole('button', { name: 'Scan QR code' }));

    expect(await screen.findByRole('alert')).toHaveTextContent(
      /not a StoryForge pairing link/i,
    );
    expect(screen.getByLabelText('Host URL')).toHaveValue('http://127.0.0.1:5180');
  });

  it('keeps the form quiet when the scanner is cancelled', async () => {
    vi.mocked(native.scanPairingQr).mockRejectedValue(
      new native.ScanCancelledError('QR scanning was cancelled.'),
    );

    render(<ConnectPage onConnect={vi.fn()} />);
    await userEvent.click(screen.getByRole('button', { name: 'Scan QR code' }));

    await waitFor(() => expect(native.scanPairingQr).toHaveBeenCalledOnce());
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it('includes the confirmed fingerprint in the manual-code pairing link', async () => {
    const origin = 'https://host.test:5180';
    mockProbe(origin, { readinessStatus: 401 });
    const onConnect = vi.fn();

    render(<ConnectPage onConnect={onConnect} />);
    await userEvent.click(screen.getByRole('button', { name: 'Pair with a one-time code' }));
    const input = screen.getByLabelText('Host URL');
    await userEvent.clear(input);
    await userEvent.type(input, origin);
    await userEvent.type(screen.getByLabelText('One-time code'), 'WXYZ7890');
    await userEvent.click(screen.getByRole('button', { name: 'Connect' }));

    expect(await screen.findByText(fingerprint)).toBeInTheDocument();
    await userEvent.click(
      screen.getByLabelText("I compared this fingerprint with the host's Settings page."),
    );
    await userEvent.click(screen.getByRole('button', { name: 'Continue to pairing' }));

    await waitFor(() =>
      expect(onConnect).toHaveBeenCalledWith(
        `${origin}/pair?code=WXYZ7890&fingerprint=${fingerprint}`,
      ),
    );
    expect(native.nativePinHost).toHaveBeenCalledWith(origin, fingerprint);
  });
});
