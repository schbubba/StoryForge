import { useState } from 'react';
import { api } from '../api/client';

export function LoginPage() {
  const [name, setName] = useState('owner');
  const [password, setPassword] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const submit = async (event: React.FormEvent) => {
    event.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await api.login(name, password);
      window.location.reload();
    } catch {
      setError('The name or password is wrong.');
    } finally {
      setBusy(false);
    }
  };

  return (
    <main className="connect">
      <h1>StorivaraOS</h1>
      <p className="muted">Sign in to this host.</p>
      <form onSubmit={(event) => void submit(event)}>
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
        {error && <p className="error" role="alert">{error}</p>}
        <button type="submit" className="primary" disabled={busy}>
          {busy ? 'Signing in…' : 'Sign in'}
        </button>
      </form>
    </main>
  );
}
