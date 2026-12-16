import { useEffect, useRef, useState } from 'react';
import { QRCodeSVG } from 'qrcode.react';
import { api, type Device, type PairingGrant } from '../api/client';
import { ConfirmDialog } from './ConfirmDialog';
import {
  BusyButton,
  ErrorNotice,
  LoadingState,
  errorState,
  type ErrorState,
} from './Feedback';
import { when } from '../lib/format';

export function DeviceAccessPanel({
  refreshToken = 0,
}: {
  refreshToken?: number;
}) {
  const [devices, setDevices] = useState<Device[]>([]);
  const [pairing, setPairing] = useState<PairingGrant | null>(null);
  const [pairBusy, setPairBusy] = useState(false);
  const [revokingId, setRevokingId] = useState<string | null>(null);
  const [deviceToRevoke, setDeviceToRevoke] = useState<Device | null>(null);
  const [devicesBusy, setDevicesBusy] = useState(false);
  const [accessError, setAccessError] = useState<ErrorState | null>(null);
  const [grant, setGrant] = useState({ run: true, approve: false, admin: false });
  const alive = useRef(true);
  const loadRequest = useRef(0);

  const scopes = [
    'read',
    ...(grant.run || grant.admin ? ['run'] : []),
    ...(grant.approve || grant.admin ? ['approve'] : []),
    ...(grant.admin ? ['admin'] : []),
  ];
  const scopesRef = useRef(scopes);
  scopesRef.current = scopes;

  const loadDevices = async () => {
    if (!alive.current) {
      return;
    }
    const request = ++loadRequest.current;
    setDevicesBusy(true);
    setAccessError(null);
    try {
      const next = await api.devices();
      if (alive.current && request === loadRequest.current) {
        setDevices(next);
      }
    } catch (cause) {
      if (alive.current && request === loadRequest.current) {
        setAccessError(errorState(cause, () => void loadDevices()));
      }
    } finally {
      if (alive.current && request === loadRequest.current) {
        setDevicesBusy(false);
      }
    }
  };

  useEffect(() => {
    alive.current = true;
    void loadDevices();
    return () => {
      alive.current = false;
      loadRequest.current += 1;
    };
  }, [refreshToken]);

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

  return (
    <section
      className="card"
      aria-labelledby="settings-devices"
      aria-busy={devicesBusy || undefined}
    >
      <h2 id="settings-devices" tabIndex={-1}>
        Devices
      </h2>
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
  );
}
