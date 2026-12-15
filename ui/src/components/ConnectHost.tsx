import { BusyButton, ErrorNotice } from './Feedback';
import { readinessSummaryText } from '../lib/format';
import type { ConnectHost as ConnectHostInfo } from '../lib/connect';

interface ConnectHostProps {
  host: ConnectHostInfo;
  confirmed: boolean;
  error: string | null;
  busy?: boolean;
  nativeShell?: boolean;
  onConfirmedChange: (confirmed: boolean) => void;
  onConfirm: () => void;
  onChangeHost: () => void;
}

export function ConnectHost({
  host,
  confirmed,
  error,
  busy = false,
  nativeShell = false,
  onConfirmedChange,
  onConfirm,
  onChangeHost,
}: ConnectHostProps) {
  return (
    <>
      <section className="host-summary" aria-label="Host found">
        <dl className="facts">
          <dt>Host</dt>
          <dd>
            {host.info.product} {host.info.version} · {host.info.securityMode} access
          </dd>
          <dt>Address</dt>
          <dd className="mono small">{host.origin}</dd>
          <dt>Readiness</dt>
          <dd>
            {host.readiness
              ? readinessSummaryText(host.readiness)
              : host.readinessNote ?? 'Unknown'}
          </dd>
          {host.fingerprint && (
            <>
              <dt>Certificate fingerprint</dt>
              <dd className="mono small">{host.fingerprint}</dd>
            </>
          )}
        </dl>
      </section>

      {host.pairing && (
        <p className="muted small">
          The next page shows the scopes this host will grant the device. Check
          them before you confirm the device.
        </p>
      )}

      {host.fingerprint && (
        <>
          <label className="field inline">
            <input
              type="checkbox"
              checked={confirmed}
              onChange={(event) => onConfirmedChange(event.target.checked)}
            />
            <span>I compared this fingerprint with the host's Settings page.</span>
          </label>
          <p className="muted small">
            {nativeShell
              ? 'This app pins this certificate fingerprint for the host. If the host certificate changes, pair the device again with a new QR code.'
              : 'The mobile app pins this certificate fingerprint after you confirm it. Compare it carefully before you continue.'}
          </p>
        </>
      )}

      {error && <ErrorNotice message={error} />}

      <div className="actions">
        <BusyButton
          className="primary"
          busy={busy}
          busyLabel="Saving host…"
          disabled={Boolean(host.fingerprint && !confirmed)}
          onClick={onConfirm}
        >
          {host.pairing ? 'Continue to pairing' : 'Continue to host'}
        </BusyButton>
        <BusyButton disabled={busy} onClick={onChangeHost}>
          Change host
        </BusyButton>
      </div>
    </>
  );
}
