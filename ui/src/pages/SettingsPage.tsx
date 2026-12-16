import { useEffect, useRef, useState } from 'react';
import { QRCodeSVG } from 'qrcode.react';
import {
  api,
  type Device,
  type Me,
  type OpenApiDocument,
  type PairingGrant,
} from '../api/client';
import { ApiTokensPanel } from '../components/ApiTokensPanel';
import { ConfirmDialog } from '../components/ConfirmDialog';
import {
  BusyButton,
  ErrorNotice,
  LoadingState,
  PermissionDenied,
  errorState,
  type ErrorState,
} from '../components/Feedback';
import { HostBackupsPanel } from '../components/HostBackupsPanel';
import { HostDiagnosticsPanel } from '../components/HostDiagnosticsPanel';
import { HostSettingsPanel } from '../components/HostSettingsPanel';
import { HostTlsPanel } from '../components/HostTlsPanel';
import { PageHeader } from '../components/PageHeader';
import { PasswordChange } from '../components/PasswordChange';
import { ProviderSettingsPanel } from '../components/ProviderSettingsPanel';
import { when } from '../lib/format';
import { useHostStatus } from '../lib/useHostStatus';

export function SettingsPage() {
  const [document, setDocument] = useState<OpenApiDocument | null>(null);
  const [documentError, setDocumentError] = useState<ErrorState | null>(null);
  const [me, setMe] = useState<Me | null>(null);
  const host = useHostStatus({ full: true });
  const [devices, setDevices] = useState<Device[]>([]);
  const [pairing, setPairing] = useState<PairingGrant | null>(null);
  const [pairBusy, setPairBusy] = useState(false);
  const [revokingId, setRevokingId] = useState<string | null>(null);
  const [deviceToRevoke, setDeviceToRevoke] = useState<Device | null>(null);
  const [devicesBusy, setDevicesBusy] = useState(false);
  const [accessError, setAccessError] = useState<ErrorState | null>(null);
  const [loggingOut, setLoggingOut] = useState(false);
  const [grant, setGrant] = useState({ run: true, approve: false, admin: false });
  const alive = useRef(true);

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
    if (!alive.current) {
      return;
    }
    setDocumentError(null);
    try {
      const next = await api.openApiDocument();
      if (alive.current) {
        setDocument(next);
      }
    } catch (cause) {
      if (alive.current) {
        setDocumentError(errorState(cause, () => void loadDocument()));
      }
    }
  };

  const loadDevices = async () => {
    if (!alive.current) {
      return;
    }
    setDevicesBusy(true);
    setAccessError(null);
    try {
      const next = await api.devices();
      if (alive.current) {
        setDevices(next);
      }
    } catch (cause) {
      if (alive.current) {
        setAccessError(errorState(cause, () => void loadDevices()));
      }
    } finally {
      if (alive.current) {
        setDevicesBusy(false);
      }
    }
  };

  useEffect(() => {
    alive.current = true;
    void loadDocument();

    api
      .me()
      .then(async (identity) => {
        if (!alive.current) {
          return;
        }
        setMe(identity);
        if (identity.scopes.includes('admin')) {
          await loadDevices();
        }
      })
      .catch(() => {
        // The login page owns an absent session; this page stays usable.
      });

    return () => {
      alive.current = false;
    };
  }, []);

  const pair = async () => {
    if (!alive.current) {
      return;
    }
    setPairBusy(true);
    setAccessError(null);
    try {
      const next = await api.pairingCode(scopesRef.current);
      if (alive.current) {
        setPairing(next);
      }
    } catch (cause) {
      if (alive.current) {
        setAccessError(errorState(cause, () => void pair()));
      }
    } finally {
      if (alive.current) {
        setPairBusy(false);
      }
    }
  };

  const revoke = async (id: string) => {
    if (!alive.current) {
      return;
    }
    setRevokingId(id);
    setAccessError(null);
    try {
      await api.revokeDevice(id);
      if (alive.current) {
        setDeviceToRevoke(null);
        await loadDevices();
      }
    } catch (cause) {
      if (alive.current) {
        setDeviceToRevoke(null);
        setAccessError(errorState(cause, () => void revoke(id)));
      }
    } finally {
      if (alive.current) {
        setRevokingId(null);
      }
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
      <PageHeader
        title="Settings"
        description="This host, its settings, and its API."
      />

      {documentError !== null && <ErrorNotice error={documentError} />}

      <section className="card">
        <h2>Host</h2>
        <dl className="facts">
          <dt>Host</dt>
          <dd>
            {host.info
              ? `${host.info.product} ${host.info.version} · ${host.info.securityMode} access`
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
            {host.readinessLabel}
          </dd>
          <dt>API</dt>
          <dd>
            <a href="/openapi.app.json">OpenAPI document</a>
          </dd>
        </dl>
        {host.busy && <LoadingState label="Loading host status…" />}
        {host.infoError !== null && <ErrorNotice error={host.infoError} />}
        {host.readinessError !== null && <ErrorNotice error={host.readinessError} />}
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

      <HostSettingsPanel admin={admin} scopes={me?.scopes ?? null} />
      <ProviderSettingsPanel admin={admin} scopes={me?.scopes ?? null} />
      <HostTlsPanel admin={admin} scopes={me?.scopes ?? null} />
      <HostBackupsPanel admin={admin} scopes={me?.scopes ?? null} />
      <HostDiagnosticsPanel admin={admin} scopes={me?.scopes ?? null} />

      {network && admin && <PasswordChange onChanged={() => void loadDevices()} />}
      {network && admin && <ApiTokensPanel />}

      {network && !admin && (
        <PermissionDenied>
          API token management, device pairing and device management need admin
          access. This session has:{' '}
          {me?.scopes.join(', ') ?? 'unknown scopes'}.
        </PermissionDenied>
      )}

      {network && admin && (
        <section className="card" aria-busy={devicesBusy || undefined}>
          <h2>Devices</h2>
          {devicesBusy && <LoadingState label="Loading devices…" />}
          <p className="muted">
            In the mobile app, scan this QR code from the connect screen, or
            paste the pairing link or one-time code there. Choose what the device
            may do. Read is always included. The code gives the device these
            scopes for 30 days and expires in two minutes. The code carries the
            certificate fingerprint.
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
              <QRCodeSVG
                value={pairing.url}
                size={180}
                title="Pairing QR code"
                aria-label="Pairing QR code"
              />
              <dl className="facts">
                <dt>Code</dt>
                <dd className="mono">{pairing.code}</dd>
                <dt>Link</dt>
                <dd className="mono small">{pairing.url}</dd>
                <dt>Fingerprint</dt>
                <dd className="mono small">{pairing.fingerprint}</dd>
                <dt>Scopes</dt>
                <dd>{pairing.scopes.join(', ')}</dd>
                <dt>Expires</dt>
                <dd>{when(pairing.expiresAt)}</dd>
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
                        onClick={() => setDeviceToRevoke(device)}
                      >
                        Revoke
                      </BusyButton>
                    )}
                  </li>
                );
              })}
            </ul>
          )}
          <ConfirmDialog
            open={deviceToRevoke !== null}
            title="Revoke device"
            confirmLabel="Revoke device"
            busyLabel="Revoking…"
            danger
            busy={revokingId === deviceToRevoke?.id}
            onCancel={() => {
              if (revokingId === null) {
                setDeviceToRevoke(null);
              }
            }}
            onConfirm={() => {
              if (deviceToRevoke !== null) {
                void revoke(deviceToRevoke.id);
              }
            }}
          >
            {deviceToRevoke && (
              <p>
                Revoke the device session for{' '}
                <strong>{deviceToRevoke.actor}</strong> ({' '}
                {deviceToRevoke.scopes.join(', ')})? It will need a new pairing
                code to connect again.
              </p>
            )}
          </ConfirmDialog>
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
          Host backups and diagnostics use the controls above. This page never
          shows secrets or absolute paths.
        </p>
      </section>
    </section>
  );
}
