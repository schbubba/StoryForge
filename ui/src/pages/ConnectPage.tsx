import { useState } from 'react';
import { BusyButton, ErrorNotice } from '../components/Feedback';
import { ConnectHost } from '../components/ConnectHost';
import { hostKey } from '../lib/host';
import {
  ConnectError,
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
  const [pending, setPending] = useState<ConnectHostInfo | null>(null);
  const [confirmed, setConfirmed] = useState(false);

  const check = async () => {
    setBusy(true);
    setError(null);
    setPending(null);
    setConfirmed(false);
    try {
      const target = parseConnectTarget(value, code, showCode);
      const probe = await probeHost(target.origin);
      setPending({
        ...target,
        ...probe,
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

  const confirm = () => {
    if (!pending || (pending.fingerprint && !confirmed)) {
      return;
    }
    window.localStorage.setItem(hostKey, pending.origin);
    onConnect(pending.target);
  };

  return (
    <main className="connect auth-shell">
      <h1>StoryForge</h1>
      <p className="muted">
        Connect to the StoryForge host on your computer. The shell loads the
        host UI after it connects.
      </p>

      {pending ? (
        <ConnectHost
          host={pending}
          confirmed={confirmed}
          error={error}
          onConfirmedChange={setConfirmed}
          onConfirm={confirm}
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
            Paste the pairing link from the QR code, or enter the host URL. Use
            the host from the owner's Settings page.
          </p>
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
