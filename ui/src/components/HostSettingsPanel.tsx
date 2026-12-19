import { useEffect, useRef, useState } from 'react';
import { api } from '../api/client';
import { adminPermissionText, hostSecurityModeLabel } from '../lib/hostOperations';
import { formatBytes } from '../lib/format';
import { useSessionPermissions } from '../lib/sessionPermissions';
import { useAlive, useAsyncLoad } from '../lib/useAsyncLoad';
import {
  BusyButton,
  ErrorNotice,
  LoadingState,
  errorState,
  messageError,
  type ErrorState,
} from './Feedback';

export function HostSettingsPanel() {
  const { scopes, permissions, can } = useSessionPermissions();
  const canRead = can('installation.read', 'read');
  const admin = can('installation.manage', 'admin');
  const { data, setData, error, busy } = useAsyncLoad(
    api.hostSettings,
    canRead,
  );
  const alive = useAlive();
  const [mode, setMode] = useState<'local' | 'network'>('local');
  const [host, setHost] = useState('');
  const [port, setPort] = useState('');
  const [saveBusy, setSaveBusy] = useState(false);
  const [saveError, setSaveError] = useState<ErrorState | null>(null);
  const [saved, setSaved] = useState<string | null>(null);
  const submitting = useRef(false);

  useEffect(() => {
    if (data === null) {
      return;
    }
    setMode(data.securityMode);
    setHost(data.host);
    setPort(String(data.port));
  }, [data]);

  const submit = async (event: React.FormEvent) => {
    event.preventDefault();
    if (submitting.current || saveBusy) {
      return;
    }
    setSaved(null);
    const hostValue = host.trim();
    if (!hostValue) {
      setSaveError(messageError('Enter a host IP address.'));
      return;
    }
    const portText = port.trim();
    const portValue = Number(portText);
    if (
      !/^\d+$/.test(portText) ||
      !Number.isInteger(portValue) ||
      portValue < 0 ||
      portValue > 65535
    ) {
      setSaveError(messageError('Enter a port between 0 and 65535.'));
      return;
    }

    submitting.current = true;
    setSaveBusy(true);
    setSaveError(null);
    setSaved(null);
    try {
      const updated = await api.updateHostSettings({
        securityMode: mode,
        host: hostValue,
        port: portValue,
      });
      if (!alive.current) {
        return;
      }
      setData(updated);
      setSaved(
        updated.restartRequired
          ? 'Host settings saved. Restart the host to apply these changes.'
          : 'Host settings saved.',
      );
    } catch (cause) {
      if (alive.current) {
        setSaveError(errorState(cause));
      }
    } finally {
      submitting.current = false;
      if (alive.current) {
        setSaveBusy(false);
      }
    }
  };

  return (
    <section className="card" aria-labelledby="host-settings-heading">
      <h2 id="host-settings-heading" tabIndex={-1}>
        Host settings
      </h2>
      {!canRead && (
        <p className="muted small">
          {adminPermissionText(
            'Changing host settings',
            scopes,
            'installation.manage',
            permissions,
          )}
        </p>
      )}
      {canRead && busy && data === null && (
        <LoadingState label="Loading host settings…" />
      )}
      {canRead && error !== null && <ErrorNotice error={error} />}
      {canRead && data !== null && (
        <>
          <dl className="facts">
            <dt>Security mode</dt>
            <dd>{hostSecurityModeLabel(data.securityMode)}</dd>
            <dt>Bind address</dt>
            <dd className="mono">
              {data.host}:{data.port}
            </dd>
            <dt>Max JSON body</dt>
            <dd>{formatBytes(data.maxJsonBodyBytes)}</dd>
            <dt>Max upload</dt>
            <dd>{formatBytes(data.maxUploadBytes)}</dd>
            <dt>Feature flags</dt>
            <dd>
              {Object.keys(data.featureFlags).length === 0
                ? 'None reported'
                : Object.entries(data.featureFlags)
                    .map(([name, enabled]) => `${name}: ${enabled ? 'On' : 'Off'}`)
                    .join(', ')}
            </dd>
          </dl>
          {data.restartRequired && (
            <p className="notice notice-warning" role="status">
              Restart required. Saved host changes are not active until the host
              restarts.
            </p>
          )}
          <p className="muted small">
            Changes to security mode, bind address, or port need a host restart.
          </p>
          {admin ? (
            <form noValidate onSubmit={(event) => void submit(event)}>
              <label className="field">
                <span>Security mode</span>
                <select
                  value={mode}
                  onChange={(event) =>
                    setMode(event.target.value as 'local' | 'network')
                  }
                >
                  <option value="local">Local</option>
                  <option value="network">Network</option>
                </select>
              </label>
              <label className="field">
                <span>Bind address</span>
                <input
                  type="text"
                  value={host}
                  onChange={(event) => setHost(event.target.value)}
                />
              </label>
              <label className="field">
                <span>Port</span>
                <input
                  type="number"
                  min={0}
                  max={65535}
                  value={port}
                  onChange={(event) => setPort(event.target.value)}
                />
              </label>
              {saveError !== null && (
                <ErrorNotice title="Host settings not saved" error={saveError} />
              )}
              {saved !== null && (
                <p className="notice notice-success" role="status">
                  {saved}
                </p>
              )}
              <BusyButton
                type="submit"
                className="primary"
                busy={saveBusy}
                busyLabel="Saving host settings…"
              >
                Save host settings
              </BusyButton>
            </form>
          ) : (
            <p className="muted small">
              {adminPermissionText(
                'Changing host settings',
                scopes,
                'installation.manage',
                permissions,
              )}
            </p>
          )}
        </>
      )}
    </section>
  );
}
