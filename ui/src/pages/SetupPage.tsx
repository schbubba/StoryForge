import { useState } from 'react';
import { api } from '../api/client';
import { BusyButton, ErrorNotice, errorState, type ErrorState } from '../components/Feedback';

export function SetupPage() {
  const [token, setToken] = useState('');
  const [name, setName] = useState('owner');
  const [password, setPassword] = useState('');
  const [error, setError] = useState<ErrorState | null>(null);
  const [busy, setBusy] = useState(false);
  const [done, setDone] = useState(false);

  const submit = async (event: React.FormEvent) => {
    event.preventDefault();
    setError(null);
    setBusy(true);
    try {
      await api.setup(token, name, password);
      setDone(true);
    } catch (cause) {
      setError(errorState(cause));
    } finally {
      setBusy(false);
    }
  };

  return (
    <main className="connect auth-shell">
      <h1>First setup</h1>
      <p className="muted">
        Start the host in local mode and read the setup token from its output.
        This page works over loopback only.
      </p>
      {done ? (
        <p>
          The owner account exists. Stop the host and start it again with{' '}
          <code>--mode network</code>.
        </p>
      ) : (
        <form aria-busy={busy} onSubmit={(event) => void submit(event)}>
          <label className="field">
            <span>Setup token</span>
            <input
              autoComplete="off"
              value={token}
              onChange={(event) => setToken(event.target.value)}
            />
          </label>
          <label className="field">
            <span>Owner name</span>
            <input
              autoComplete="username"
              value={name}
              onChange={(event) => setName(event.target.value)}
            />
          </label>
          <label className="field">
            <span>Password (12 or more characters)</span>
            <input
              type="password"
              autoComplete="new-password"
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
