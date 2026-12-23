import { useRef, useState } from 'react';
import { api } from '../api/client';
import { formatBytes, when } from '../lib/format';
import { adminPermissionText } from '../lib/hostOperations';
import { useSessionPermissions } from '../lib/sessionPermissions';
import { useAlive, useAsyncLoad } from '../lib/useAsyncLoad';
import {
  BusyButton,
  EmptyState,
  ErrorNotice,
  LoadingState,
  errorState,
  type ErrorState,
} from './Feedback';

export function HostBackupsPanel() {
  const { scopes, permissions, can } = useSessionPermissions();
  const canRead = can('installation.read', 'read');
  const admin = can('installation.manage', 'admin');
  const { data, setData, error, busy } = useAsyncLoad(
    api.listHostBackups,
    canRead,
  );
  const alive = useAlive();
  const busyRef = useRef(false);
  const [createBusy, setCreateBusy] = useState(false);
  const [actionError, setActionError] = useState<ErrorState | null>(null);
  const [created, setCreated] = useState<string | null>(null);

  const createBackup = async () => {
    if (busyRef.current || !alive.current) {
      return;
    }
    busyRef.current = true;
    setCreateBusy(true);
    setActionError(null);
    setCreated(null);
    try {
      const backup = await api.createHostBackup();
      if (!alive.current) {
        return;
      }
      setData((current) => ({
        backups: [
          backup,
          ...(current?.backups ?? []).filter(
            (item) => item.backupId !== backup.backupId,
          ),
        ],
      }));
      setCreated('Backup created.');
    } catch (cause) {
      if (alive.current) {
        setActionError(errorState(cause));
      }
    } finally {
      busyRef.current = false;
      if (alive.current) {
        setCreateBusy(false);
      }
    }
  };

  return (
    <section className="card" aria-labelledby="host-backups-heading">
      <h2 id="host-backups-heading" tabIndex={-1}>
        Partial host backups
      </h2>
      <p className="muted small">
        These partial host backups include the databases, host settings,
        project files, workflow packages, and builder drafts. They omit
        inference, audit and rate-limit databases, certificates, logs and vault
        files. They are stored on the host and are not full-instance backups.
      </p>
      {!canRead && (
        <p className="muted small">
          {adminPermissionText(
            'Creating a backup',
            scopes,
            'installation.manage',
            permissions,
          )}
        </p>
      )}
      {canRead && busy && data === null && (
        <LoadingState label="Loading backups…" />
      )}
      {canRead && error !== null && <ErrorNotice error={error} />}
      {canRead && !admin ? (
        <p className="muted small">
          {adminPermissionText(
            'Creating a backup',
            scopes,
            'installation.manage',
            permissions,
          )}
        </p>
      ) : canRead ? (
        <div className="actions">
          <BusyButton
            className="primary"
            busy={createBusy}
            busyLabel="Creating backup…"
            onClick={() => void createBackup()}
          >
            Create backup
          </BusyButton>
        </div>
      ) : null}
      {actionError !== null && (
        <ErrorNotice title="Backup not created" error={actionError} />
      )}
      {created !== null && (
        <p className="notice notice-success" role="status">
          {created}
        </p>
      )}
      {canRead &&
        data !== null &&
        (data.backups.length === 0 ? (
          <EmptyState>No backups yet.</EmptyState>
        ) : (
          <ul className="list">
            {data.backups.map((backup) => (
              <li key={backup.backupId}>
                <strong className="mono">{backup.backupId}</strong>
                <span className="muted small">
                  {when(backup.createdAt)} · {formatBytes(backup.sizeBytes)}
                </span>
              </li>
            ))}
          </ul>
        ))}
    </section>
  );
}
