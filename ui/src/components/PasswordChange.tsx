import { useState } from 'react';
import { api, ApiError } from '../api/client';
import {
  BusyButton,
  ErrorNotice,
  messageError,
  type ErrorState,
} from './Feedback';
import { authFailureMessage } from '../lib/format';

function passwordError(cause: unknown): string {
  if (cause instanceof ApiError && cause.status === 401 && cause.message === 'The current password is wrong.') {
    return 'The current password is wrong. Enter the password you use now.';
  }
  return authFailureMessage(cause, 'The name or password is wrong.');
}

export function PasswordChange({ onChanged }: { onChanged?: () => void }) {
  const [current, setCurrent] = useState('');
  const [next, setNext] = useState('');
  const [confirm, setConfirm] = useState('');
  const [error, setError] = useState<ErrorState | null>(null);
  const [done, setDone] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const submit = async (event: React.FormEvent) => {
    event.preventDefault();
    if (!current) {
      setError(messageError('Enter your current password.'));
      setDone(null);
      return;
    }
    if (next.length < 12) {
      setError(messageError('The new password must be at least 12 characters.'));
      setDone(null);
      return;
    }
    if (next !== confirm) {
      setError(messageError('The new password and confirmation do not match.'));
      setDone(null);
      return;
    }

    setBusy(true);
    setError(null);
    setDone(null);
    try {
      await api.changePassword(current, next);
      setCurrent('');
      setNext('');
      setConfirm('');
      setDone(
        'Password changed. Other owner sessions and paired devices were signed out.',
      );
      onChanged?.();
    } catch (cause) {
      setError(
        messageError(
          passwordError(cause),
          cause instanceof ApiError ? cause.requestId : null,
        ),
      );
    } finally {
      setBusy(false);
    }
  };

  return (
    <section className="card" aria-labelledby="settings-password" aria-busy={busy}>
      <h2 id="settings-password" tabIndex={-1}>
        Change password
      </h2>
      <p className="muted">
        Your current session stays signed in. Other owner sessions and paired
        devices are signed out.
      </p>
      <form noValidate onSubmit={(event) => void submit(event)}>
        <label className="field">
          <span className="required-field">Current password</span>
          <input
            type="password"
            autoComplete="current-password"
            required
            value={current}
            onChange={(event) => setCurrent(event.target.value)}
          />
        </label>
        <label className="field">
          <span className="required-field">New password (12 or more characters)</span>
          <input
            type="password"
            autoComplete="new-password"
            required
            minLength={12}
            value={next}
            onChange={(event) => setNext(event.target.value)}
          />
        </label>
        <label className="field">
          <span className="required-field">Confirm new password</span>
          <input
            type="password"
            autoComplete="new-password"
            required
            value={confirm}
            onChange={(event) => setConfirm(event.target.value)}
          />
        </label>
        {error !== null && <ErrorNotice error={error} />}
        {done !== null && (
          <p className="notice notice-success" role="status">
            {done}
          </p>
        )}
        <BusyButton
          type="submit"
          className="primary"
          busy={busy}
          busyLabel="Changing password…"
        >
          Change password
        </BusyButton>
      </form>
    </section>
  );
}
