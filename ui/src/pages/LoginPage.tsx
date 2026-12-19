import { useState } from 'react';
import { api, ApiError } from '../api/client';
import { BrandHeading } from '../components/BrandMark';
import { BusyButton, ErrorNotice, messageError, type ErrorState } from '../components/Feedback';
import { HostSummary } from '../components/HostSummary';
import { authFailureMessage } from '../lib/format';

const WRONG_PASSWORD = 'The name or password is wrong.';

export function LoginPage({ notice }: { notice?: string | null }) {
  const [name, setName] = useState('owner');
  const [password, setPassword] = useState('');
  const [error, setError] = useState<ErrorState | null>(null);
  const [busy, setBusy] = useState(false);

  const submit = async (event: React.FormEvent) => {
    event.preventDefault();
    const trimmedName = name.trim();
    if (!trimmedName || !password) {
      setError(
        messageError(
          !trimmedName && !password
            ? 'Enter the owner name and password.'
            : !trimmedName
              ? 'Enter the owner name.'
              : 'Enter the password.',
        ),
      );
      return;
    }

    setBusy(true);
    setError(null);
    try {
      await api.login(trimmedName, password);
      window.location.reload();
    } catch (cause) {
      setError(
        messageError(
          authFailureMessage(cause, WRONG_PASSWORD),
          cause instanceof ApiError ? cause.requestId : null,
        ),
      );
    } finally {
      setBusy(false);
    }
  };

  return (
    <main className="connect auth-shell">
      <BrandHeading title="StoryForge" />
      <p className="muted">Sign in to this host.</p>
      <HostSummary />
      {notice && (
        <div className="notice notice-warning" role="status">
          {notice}
        </div>
      )}
      <form noValidate aria-busy={busy} onSubmit={(event) => void submit(event)}>
        <label className="field">
          <span className="required-field">Owner name</span>
          <input
            autoComplete="username"
            required
            value={name}
            onChange={(event) => setName(event.target.value)}
          />
        </label>
        <label className="field">
          <span className="required-field">Password</span>
          <input
            type="password"
            autoComplete="current-password"
            required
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
