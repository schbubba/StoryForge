import { useState } from 'react';

export function SetupPage() {
  const [token, setToken] = useState('');
  const [name, setName] = useState('owner');
  const [password, setPassword] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [done, setDone] = useState(false);

  const submit = async (event: React.FormEvent) => {
    event.preventDefault();
    setError(null);
    const response = await fetch('/api/auth/setup', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ token, name, password }),
    });
    if (response.ok) {
      setDone(true);
      return;
    }

    const body = (await response.json().catch(() => null)) as { error?: string } | null;
    setError(body?.error ?? 'Setup failed.');
  };

  return (
    <main className="connect">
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
        <form onSubmit={(event) => void submit(event)}>
          <label className="field">
            <span>Setup token</span>
            <input value={token} onChange={(event) => setToken(event.target.value)} />
          </label>
          <label className="field">
            <span>Owner name</span>
            <input value={name} onChange={(event) => setName(event.target.value)} />
          </label>
          <label className="field">
            <span>Password (12 or more characters)</span>
            <input
              type="password"
              value={password}
              onChange={(event) => setPassword(event.target.value)}
            />
          </label>
          {error && <p className="error" role="alert">{error}</p>}
          <button type="submit" className="primary">
            Create the owner
          </button>
        </form>
      )}
    </main>
  );
}
