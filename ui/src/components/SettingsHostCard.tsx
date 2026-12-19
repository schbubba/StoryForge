import type { SessionIdentity } from '../lib/sessionPermissions';
import type { HostStatus } from '../lib/useHostStatus';
import { BusyButton, ErrorNotice, LoadingState } from './Feedback';

export function SettingsHostCard({
  host,
  me,
  network,
  loggingOut,
  onSignOut,
}: {
  host: HostStatus;
  me: SessionIdentity | null;
  network: boolean;
  loggingOut: boolean;
  onSignOut: () => void;
}) {
  return (
    <section className="card" aria-labelledby="settings-host">
      <h2 id="settings-host" tabIndex={-1}>
        Host
      </h2>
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
            <dd>{me.actor ?? 'unknown'} ({me.scopes.join(', ')})</dd>
          </>
        )}
        <dt>Readiness</dt>
        <dd>{host.readinessLabel}</dd>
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
          onClick={onSignOut}
        >
          Sign out
        </BusyButton>
      )}
      <p className="muted small">
        To change the host on a mobile device, clear the app data and connect
        again from the shell's connect screen.
      </p>
    </section>
  );
}
