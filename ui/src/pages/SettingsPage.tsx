import { useEffect, useRef, useState } from 'react';
import { QRCodeSVG } from 'qrcode.react';
import {
  api,
  type Device,
  type HostInfo,
  type Me,
  type OpenApiDocument,
  type PairingGrant,
  type Readiness,
} from '../api/client';
import {
  BusyButton,
  ErrorNotice,
  LoadingState,
  PermissionDenied,
  errorState,
  type ErrorState,
} from '../components/Feedback';
import { PageHeader } from '../components/PageHeader';

export function SettingsPage() {
  const [document, setDocument] = useState<OpenApiDocument | null>(null);
  const [info, setInfo] = useState<HostInfo | null>(null);
  const [readiness, setReadiness] = useState<Readiness | null>(null);
  const [documentError, setDocumentError] = useState<ErrorState | null>(null);
  const [infoError, setInfoError] = useState<ErrorState | null>(null);
  const [readinessError, setReadinessError] = useState<ErrorState | null>(null);
  const [hostBusy, setHostBusy] = useState(true);
  const [me, setMe] = useState<Me | null>(null);
  const [devices, setDevices] = useState<Device[]>([]);
  const [pairing, setPairing] = useState<PairingGrant | null>(null);
  const [pairBusy, setPairBusy] = useState(false);
  const [revokingId, setRevokingId] = useState<string | null>(null);
  const [devicesBusy, setDevicesBusy] = useState(false);
  const [accessError, setAccessError] = useState<ErrorState | null>(null);
  const [loggingOut, setLoggingOut] = useState(false);
  const [grant, setGrant] = useState({ run: true, approve: false, admin: false });

  const admin = me?.scopes.includes('admin') ?? false;
  const network = me?.mode === 'Network';
  const scopes = [
    'read',
    ...(grant.run || grant.admin ? ['run'] : []),
    ...(grant.approve || grant.admin ? ['approve'] : []),
    ...(grant.admin ? ['admin'] : []),
  ];
  const scopesRef = useRef(scopes);
  scopesRef.current = scopes;

  const loadDocument = async () => {
    setDocumentError(null);
    try {
      setDocument(await api.openApiDocument());
    } catch (cause) {
      setDocumentError(errorState(cause, () => void loadDocument()));
    }
  };

  const loadHost = async () => {
    setHostBusy(true);
    setInfoError(null);
    setReadinessError(null);
    try {
      setInfo(await api.info());
    } catch (cause) {
      setInfoError(errorState(cause, () => void loadHost()));
    }
    try {
      setReadiness(await api.readiness());
    } catch (cause) {
      setReadinessError(errorState(cause, () => void loadHost()));
    }
    setHostBusy(false);
  };

  const loadDevices = async () => {
    setDevicesBusy(true);
    setAccessError(null);
    try {
      setDevices(await api.devices());
    } catch (cause) {
      setAccessError(errorState(cause, () => void loadDevices()));
    } finally {
      setDevicesBusy(false);
    }
  };

  useEffect(() => {
    void loadDocument();
    void loadHost();

    api
      .me()
      .then(async (identity) => {
        setMe(identity);
        if (identity.scopes.includes('admin')) {
          await loadDevices();
        }
      })
      .catch(() => {
        // The login page owns an absent session; this page stays usable.
      });
  }, []);

  const pair = async () => {
    setPairBusy(true);
    setAccessError(null);
    try {
      setPairing(await api.pairingCode(scopesRef.current));
    } catch (cause) {
      setAccessError(errorState(cause, () => void pair()));
    } finally {
      setPairBusy(false);
    }
  };

  const revoke = async (id: string) => {
    setRevokingId(id);
    setAccessError(null);
    try {
      await api.revokeDevice(id);
      await loadDevices();
    } catch (cause) {
      setAccessError(errorState(cause, () => void revoke(id)));
    } finally {
      setRevokingId(null);
    }
  };

  const logout = async () => {
    setLoggingOut(true);
    try {
      await api.logout();
    } finally {
      window.location.reload();
    }
  };

  return (
    <section className="page">
      <PageHeader title="Settings" description="This host and its API." />

      {documentError !== null && <ErrorNotice error={documentError} />}

      <section className="card">
        <h2>Host</h2>
        <dl className="facts">
          <dt>Host</dt>
          <dd>
            {info
              ? `${info.product} ${info.version} · ${info.securityMode} access`
              : 'Unknown'}
          </dd>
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
          <dt>Readiness</dt>
          <dd>
            {readiness
              ? readiness.status === 'ready'
                ? 'Ready'
                : `Degraded: ${readiness.checks
                    .filter((check) => check.status !== 'ok')
                    .map((check) => check.name)
                    .join(', ')}`
              : 'Unknown'}
          </dd>
          <dt>API</dt>
          <dd>
            <a href="/openapi.app.json">OpenAPI document</a>
          </dd>
        </dl>
        {hostBusy && <LoadingState label="Loading host status…" />}
        {infoError !== null && <ErrorNotice error={infoError} />}
        {readinessError !== null && <ErrorNotice error={readinessError} />}
        {network && (
          <BusyButton
            busy={loggingOut}
            busyLabel="Signing out…"
            onClick={() => void logout()}
          >
            Sign out
          </BusyButton>
        )}
        <p className="muted small">
          To change the host on a mobile device, clear the app data and connect
          again from the shell's connect screen.
        </p>
      </section>

      {network && !admin && (
        <PermissionDenied>
          Device pairing and device management need admin access.
        </PermissionDenied>
      )}

      {network && admin && (
        <section className="card" aria-busy={devicesBusy || undefined}>
          <h2>Devices</h2>
          {devicesBusy && <LoadingState label="Loading devices…" />}
          <p className="muted">
            Scan the code with a tablet camera. Choose what the device may do. Read
            is always included. The code gives the device these scopes for 30 days
            and expires in two minutes. The code carries the certificate
            fingerprint.
          </p>
          <fieldset className="scopes">
            <legend>Device access</legend>
            <label>
              <input type="checkbox" checked disabled readOnly />
              Read access (always included)
            </label>
            <label>
              <input
                type="checkbox"
                checked={grant.run || grant.admin}
                disabled={grant.admin}
                onChange={(event) =>
                  setGrant({ ...grant, run: event.target.checked })
                }
              />
              Run workflows
            </label>
            <label>
              <input
                type="checkbox"
                checked={grant.approve || grant.admin}
                disabled={grant.admin}
                onChange={(event) =>
                  setGrant({ ...grant, approve: event.target.checked })
                }
              />
              Approve runs
            </label>
            <label>
              <input
                type="checkbox"
                checked={grant.admin}
                onChange={(event) =>
                  setGrant({
                    run: event.target.checked || grant.run,
                    approve: event.target.checked || grant.approve,
                    admin: event.target.checked,
                  })
                }
              />
              Admin access
            </label>
          </fieldset>
          <p className="muted small">
            Approval and admin access let the device decide runs. Admin also
            manages devices, tokens and pairing. Grant them only to a device you
            trust.
          </p>
          <BusyButton
            className="primary"
            busy={pairBusy}
            busyLabel="Pairing…"
            disabled={revokingId !== null || devicesBusy}
            onClick={() => void pair()}
          >
            Pair a device
          </BusyButton>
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
                <dt>Scopes</dt>
                <dd>{pairing.scopes.join(', ')}</dd>
              </dl>
            </div>
          )}
          {accessError !== null && <ErrorNotice error={accessError} />}
          {devices.length > 0 && (
            <ul className="list">
              {devices.map((device) => {
                const revoking = revokingId === device.id;
                return (
                  <li key={device.id}>
                    <span>
                      {device.actor} · {device.scopes.join(', ')} · ends{' '}
                      {new Date(device.expiresAt).toLocaleDateString()}
                      {device.revokedAt ? ' · revoked' : ''}
                    </span>
                    {!device.revokedAt && (
                      <BusyButton
                        busy={revoking}
                        busyLabel="Revoking…"
                        disabled={pairBusy || revokingId !== null || devicesBusy}
                        onClick={() => void revoke(device.id)}
                      >
                        Revoke
                      </BusyButton>
                    )}
                  </li>
                );
              })}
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
