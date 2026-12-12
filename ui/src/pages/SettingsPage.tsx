import { useEffect, useState } from 'react';
import { errorMessage } from '../lib/format';

interface OpenApiInfo {
  info?: {
    title?: string;
    version?: string;
    description?: string;
  };
}

export function SettingsPage() {
  const [document, setDocument] = useState<OpenApiInfo | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    fetch('/openapi.app.json')
      .then((response) => {
        if (!response.ok) {
          throw new Error(`The API document returned ${response.status}.`);
        }
        return response.json() as Promise<OpenApiInfo>;
      })
      .then(setDocument)
      .catch((cause: unknown) => setError(errorMessage(cause)));
  }, []);

  return (
    <section className="page">
      <header className="page-header">
        <div>
          <h1>Settings</h1>
          <p className="muted">This host and its API.</p>
        </div>
      </header>

      {error && <p className="error" role="alert">{error}</p>}

      <section className="card">
        <h2>Host</h2>
        <dl className="facts">
          <dt>Origin</dt>
          <dd className="mono">{window.location.origin}</dd>
          <dt>Access</dt>
          <dd>Loopback only. The host refuses non-loopback binds.</dd>
          <dt>API</dt>
          <dd>
            <a href="/openapi.app.json">OpenAPI document</a>
          </dd>
        </dl>
        <p className="muted small">
          To change the host on a mobile device, clear the app data and connect
          again from the shell's connect screen.
        </p>
      </section>

      {document?.info && (
        <section className="card">
          <h2>Application API</h2>
          <dl className="facts">
            <dt>Title</dt>
            <dd>{document.info.title}</dd>
            <dt>Version</dt>
            <dd>{document.info.version}</dd>
          </dl>
          {document.info.description && <p className="muted">{document.info.description}</p>}
        </section>
      )}

      <section className="card">
        <h2>Data</h2>
        <p className="muted">
          Runs, steps and approvals are stored by the host in its data directory.
          This page cannot change them.
        </p>
      </section>
    </section>
  );
}
