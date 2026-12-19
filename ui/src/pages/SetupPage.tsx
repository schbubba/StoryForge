import { useState } from 'react';
import { api } from '../api/client';
import { BrandHeading } from '../components/BrandMark';
import {
  BusyButton,
  ErrorNotice,
  errorState,
  messageError,
  type ErrorState,
} from '../components/Feedback';

export function SetupPage() {
  const [token, setToken] = useState('');
  const [name, setName] = useState('owner');
  const [password, setPassword] = useState('');
  const [error, setError] = useState<ErrorState | null>(null);
  const [busy, setBusy] = useState(false);
  const [done, setDone] = useState(false);

  const submit = async (event: React.FormEvent) => {
    event.preventDefault();
    const trimmedToken = token.trim();
    const trimmedName = name.trim();
    if (!trimmedToken) {
      setError(messageError('Enter the setup token from the host output.'));
      return;
    }
    if (trimmedName.length < 2) {
      setError(messageError('The owner name must be at least two characters.'));
      return;
    }
    if (password.length < 12) {
      setError(messageError('The password must be at least 12 characters.'));
      return;
    }

    setError(null);
    setBusy(true);
    try {
      await api.setup(trimmedToken, trimmedName, password);
      setToken('');
      setPassword('');
      setDone(true);
    } catch (cause) {
      setError(errorState(cause));
    } finally {
      setBusy(false);
    }
  };

  return (
    <main className="connect auth-shell">
      <BrandHeading title="First setup" />
      <p className="muted">
        Start the host in local mode and read the setup token from its output.
        This page works over loopback only. The token expires after 15 minutes.
      </p>
      {done ? (
        <p role="status">
          The owner account exists. Stop the host and start it again with{' '}
          <code>--mode network</code>, then open the host URL and sign in.
        </p>
      ) : (
        <form noValidate aria-busy={busy} onSubmit={(event) => void submit(event)}>
          <label className="field">
            <span className="required-field">Setup token</span>
            <input
              autoComplete="off"
              required
              value={token}
              onChange={(event) => setToken(event.target.value)}
            />
          </label>
          <label className="field">
            <span className="required-field">Owner name</span>
            <input
              autoComplete="username"
              required
              minLength={2}
              value={name}
              onChange={(event) => setName(event.target.value)}
            />
          </label>
          <label className="field">
            <span className="required-field">Password (12 or more characters)</span>
            <input
              type="password"
              autoComplete="new-password"
              required
              minLength={12}
              value={password}
              onChange={(event) => setPassword(event.target.value)}
            />
          </label>
          {error !== null && <ErrorNotice error={error} />}
          <BusyButton
            type="submit"
            className="primary"
            busy={busy}
            busyLabel="Creating the owner…"
          >
            Create the owner
          </BusyButton>
        </form>
      )}
    </main>
  );
}
