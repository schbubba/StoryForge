import { useEffect, useState } from 'react';
import { QRCodeSVG } from 'qrcode.react';
import { api, type Device, type Me, type PairingGrant } from '../api/client';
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
  const [me, setMe] = useState<Me | null>(null);
  const [devices, setDevices] = useState<Device[]>([]);
  const [pairing, setPairing] = useState<PairingGrant | null>(null);
  const [accessError, setAccessError] = useState<string | null>(null);

  const admin = me?.scopes.includes('admin') ?? false;
  const network = me?.mode === 'Network';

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

    api
      .me()
      .then(async (identity) => {
        setMe(identity);
        if (identity.scopes.includes('admin')) {
          setDevices(await api.devices());
        }
      })
      .catch(() => {
        // The login page owns an absent session; this page stays usable.
      });
  }, []);

  const pair = async () => {
    setAccessError(null);
    try {
      setPairing(await api.pairingCode(['read', 'run']));
    } catch (cause) {
      setAccessError(errorMessage(cause));
    }
  };

  const revoke = async (id: string) => {
    setAccessError(null);
    try {
      await api.revokeDevice(id);
      setDevices(await api.devices());
    } catch (cause) {
      setAccessError(errorMessage(cause));
    }
  };

  const logout = async () => {
    try {
      await api.logout();
    } finally {
      window.location.reload();
    }
  };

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
          <dd>
            {network
              ? 'Network. This host needs a sign-in, uses TLS and accepts paired devices.'
              : 'Loopback only. The host refuses non-loopback binds.'}
          </dd>
          {me && (
            <>
              <dt>Signed in as</dt>
              <dd>{me.actor} ({me.scopes.join(', ')})</dd>
            </>
          )}
          <dt>API</dt>
          <dd>
            <a href="/openapi.app.json">OpenAPI document</a>
          </dd>
        </dl>
        {network && (
          <button type="button" onClick={() => void logout()}>
            Sign out
          </button>
        )}
        <p className="muted small">
          To change the host on a mobile device, clear the app data and connect
          again from the shell's connect screen.
        </p>
      </section>

      {network && admin && (
        <section className="card">
          <h2>Devices</h2>
          <p className="muted">
            Scan the code with a tablet camera. The code gives the device read and
            run access for 30 days and expires in two minutes. The code carries the
            certificate fingerprint.
          </p>
          <button type="button" className="primary" onClick={() => void pair()}>
            Pair a device
          </button>
          {pairing && (
            <div className="pairing">
              <QRCodeSVG value={pairing.url} size={180} />
              <dl className="facts">
                <dt>Code</dt>
                <dd className="mono">{pairing.code}</dd>
                <dt>Link</dt>
                <dd className="mono small">{pairing.url}</dd>
                <dt>Fingerprint</dt>
                <dd className="mono small">{pairing.fingerprint}</dd>
              </dl>
            </div>
          )}
          {accessError && <p className="error" role="alert">{accessError}</p>}
          {devices.length > 0 && (
            <ul className="list">
              {devices.map((device) => (
                <li key={device.id}>
                  <span>
                    {device.actor} · {device.scopes.join(', ')} · ends{' '}
                    {new Date(device.expiresAt).toLocaleDateString()}
                    {device.revokedAt ? ' · revoked' : ''}
                  </span>
                  {!device.revokedAt && (
                    <button type="button" onClick={() => void revoke(device.id)}>
                      Revoke
                    </button>
                  )}
                </li>
              ))}
            </ul>
          )}
        </section>
      )}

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
