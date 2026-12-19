import { useState } from 'react';
import { BrandHeading } from '../components/BrandMark';
import { BusyButton, ErrorNotice } from '../components/Feedback';
import { ConnectHost } from '../components/ConnectHost';
import { normalizeFingerprint } from '../lib/certificate';
import { saveHostPairing } from '../lib/host';
import {
  CameraPermissionError,
  ScanCancelledError,
  nativePinHost,
  nativePlatform,
  scanPairingQr,
} from '../lib/native';
import {
  ConnectError,
  buildPairingTarget,
  connectFailureMessage,
  parseConnectTarget,
  probeHost,
  type ConnectHost as ConnectHostInfo,
} from '../lib/connect';

interface ConnectPageProps {
  onConnect: (host: string) => void;
  initialHost?: string;
  initialError?: string | null;
}

export function ConnectPage({
  onConnect,
  initialHost,
  initialError = null,
}: ConnectPageProps) {
  const [value, setValue] = useState(initialHost ?? 'http://127.0.0.1:5180');
  const [showCode, setShowCode] = useState(false);
  const [code, setCode] = useState('');
  const [error, setError] = useState<string | null>(initialError);
  const [busy, setBusy] = useState(false);
  const [scanning, setScanning] = useState(false);
  const [confirming, setConfirming] = useState(false);
  const [pending, setPending] = useState<ConnectHostInfo | null>(null);
  const [confirmed, setConfirmed] = useState(false);
  const native = nativePlatform();

  const check = async () => {
    setBusy(true);
    setError(null);
    setPending(null);
    setConfirmed(false);
    try {
      const target = parseConnectTarget(value, code, showCode);
      const probe = await probeHost(target.origin, {
        fingerprint: target.fingerprint,
      });
      setPending({
        ...target,
        ...probe,
        fingerprint: normalizeFingerprint(target.fingerprint ?? probe.fingerprint),
        pairing: Boolean(target.pairingCode),
      });
    } catch (cause) {
      setError(
        cause instanceof ConnectError ? cause.message : connectFailureMessage(cause),
      );
    } finally {
      setBusy(false);
    }
  };

  const scan = async () => {
    setScanning(true);
    setError(null);
    try {
      const scanned = await scanPairingQr();
      try {
        const target = parseConnectTarget(scanned, '', false);
        if (!target.pairingCode || !target.fingerprint) {
          throw new Error('Not a pairing link.');
        }
      } catch {
        setError(
          'That QR code is not a StoryForge pairing link. Scan the pairing QR code from the host Settings page.',
        );
        return;
      }
      setValue(scanned);
    } catch (cause) {
      if (cause instanceof ScanCancelledError) {
        return;
      }
      if (cause instanceof CameraPermissionError) {
        setError(
          'Camera access is denied. Allow camera access in the device settings, or paste the pairing link.',
        );
        return;
      }
      setError('Cannot scan the QR code. Paste the pairing link instead.');
    } finally {
      setScanning(false);
    }
  };

  const confirm = async () => {
    if (!pending || (pending.fingerprint && !confirmed) || confirming) {
      return;
    }
    setConfirming(true);
    setError(null);
    try {
      if (native) {
        await nativePinHost(pending.origin, pending.fingerprint);
      }
      saveHostPairing(pending.origin, pending.fingerprint);
      let target = pending.target;
      if (pending.pairing && pending.pairingCode) {
        const hasFingerprint = Boolean(
          new URL(pending.target).searchParams.get('fingerprint'),
        );
        if (!hasFingerprint && pending.fingerprint) {
          target = buildPairingTarget(
            pending.origin,
            pending.pairingCode,
            pending.fingerprint,
          );
        }
      }
      onConnect(target);
    } catch (cause) {
      setError(
        cause instanceof Error && cause.message
          ? cause.message
          : 'Cannot save the host certificate pin.',
      );
    } finally {
      setConfirming(false);
    }
  };

  return (
    <main className="connect auth-shell">
      <BrandHeading title="StoryForge" />
      <p className="muted">
        Connect to the StoryForge host on your computer. The shell loads the
        host UI after it connects.
      </p>

      {pending ? (
        <ConnectHost
          host={pending}
          confirmed={confirmed}
          error={error}
          busy={confirming}
          nativeShell={native}
          onConfirmedChange={setConfirmed}
          onConfirm={() => void confirm()}
          onChangeHost={() => {
            setPending(null);
            setConfirmed(false);
            setError(null);
          }}
        />
      ) : (
        <form
          noValidate
          aria-busy={busy}
          onSubmit={(event) => {
            event.preventDefault();
            void check();
          }}
        >
          <label className="field">
            <span className="required-field">Host URL</span>
            <input
              type="url"
              inputMode="url"
              autoComplete="url"
              required
              value={value}
              onChange={(event) => setValue(event.target.value)}
            />
          </label>
          <p className="muted small">
            Scan the pairing QR code in the mobile app, paste the pairing link,
            or enter the host URL. Use the host from the owner's Settings page.
          </p>
          {native && (
            <BusyButton
              busy={scanning}
              busyLabel="Opening camera…"
              disabled={busy || confirming}
              onClick={() => void scan()}
            >
              Scan QR code
            </BusyButton>
          )}
          {showCode ? (
            <label className="field">
              <span className="required-field">One-time code</span>
              <input
                autoComplete="one-time-code"
                autoCapitalize="characters"
                required
                value={code}
                onChange={(event) => setCode(event.target.value)}
              />
            </label>
          ) : (
            <BusyButton onClick={() => setShowCode(true)}>
              Pair with a one-time code
            </BusyButton>
          )}
          {error && <ErrorNotice message={error} />}
          <BusyButton
            type="submit"
            className="primary"
            busy={busy}
            busyLabel="Checking host…"
          >
            Connect
          </BusyButton>
        </form>
      )}
    </main>
  );
}
