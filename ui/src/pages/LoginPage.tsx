import { useState } from 'react';
import { api, ApiError } from '../api/client';
import { BusyButton, ErrorNotice, messageError, type ErrorState } from '../components/Feedback';

const WRONG_PASSWORD = 'The name or password is wrong.';
const STATUS_FALLBACK = 'Request failed with status 401.';
const UNREACHABLE = 'Cannot reach the host.';

function loginError(error: unknown): string {
  if (!(error instanceof ApiError)) {
    return UNREACHABLE;
  }
  if (error.status === 401) {
    return !error.message || error.message === STATUS_FALLBACK ? WRONG_PASSWORD : error.message;
  }
  return error.message || WRONG_PASSWORD;
}

export function LoginPage() {
  const [name, setName] = useState('owner');
  const [password, setPassword] = useState('');
  const [error, setError] = useState<ErrorState | null>(null);
  const [busy, setBusy] = useState(false);

  const submit = async (event: React.FormEvent) => {
    event.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await api.login(name, password);
      window.location.reload();
    } catch (cause) {
      setError(
        messageError(
          loginError(cause),
          cause instanceof ApiError ? cause.requestId : null,
        ),
      );
    } finally {
      setBusy(false);
    }
  };

  return (
    <main className="connect auth-shell">
      <h1>StoryForge</h1>
      <p className="muted">Sign in to this host.</p>
      <form aria-busy={busy} onSubmit={(event) => void submit(event)}>
        <label className="field">
          <span>Owner name</span>
          <input
            autoComplete="username"
            value={name}
            onChange={(event) => setName(event.target.value)}
          />
        </label>
        <label className="field">
          <span>Password</span>
          <input
            type="password"
            autoComplete="current-password"
            value={password}
            onChange={(event) => setPassword(event.target.value)}
          />
        </label>
        {error && <ErrorNotice error={error} />}
        <BusyButton type="submit" className="primary" busy={busy} busyLabel="Signing in…">
          Sign in
        </BusyButton>
      </form>
    </main>
  );
}
