import { api } from '../api/client';
import { formatBytes, when } from '../lib/format';
import { adminPermissionText } from '../lib/hostOperations';
import { useSessionPermissions } from '../lib/sessionPermissions';
import { useAsyncLoad } from '../lib/useAsyncLoad';
import {
  EmptyState,
  ErrorNotice,
  LoadingState,
} from './Feedback';

const timeOrNever = (value: string | null | undefined) =>
  value ? when(value) : 'Never';

export function FullInstanceBackupsPanel() {
  const { scopes, permissions, can } = useSessionPermissions();
  const canRead = can('installation.read', 'read');
  const { data, error, busy } = useAsyncLoad(
    api.listFullInstanceBackups,
    canRead,
  );

  return (
    <section className="card" aria-labelledby="full-instance-backups-heading">
      <h2 id="full-instance-backups-heading" tabIndex={-1}>
        Full-instance backups
      </h2>
      <p className="muted small">
        Full-instance backups are encrypted .sfbackup archives written by the
        backup schedule or the CLI. They include every database, certificates,
        logs and vault files. Restore is CLI-only on an empty data directory and
        needs the passphrase. It is not available here.
      </p>
      <p className="muted small">
        The Partial host backups section above creates a partial host backup.
        It is not a full-instance backup.
      </p>
      {!canRead && (
        <p className="muted small">
          {adminPermissionText(
            'Viewing full-instance backup status',
            scopes,
            'installation.read',
            permissions,
          )}
        </p>
      )}
      {canRead && busy && data === null && (
        <LoadingState label="Loading full-instance backups…" />
      )}
      {canRead && error !== null && <ErrorNotice error={error} />}
      {canRead && data !== null && (
        <>
          <dl className="facts">
            <dt>Schedule</dt>
            <dd>{data.status.scheduleEnabled ? 'Enabled' : 'Disabled'}</dd>
            <dt>Interval</dt>
            <dd>{data.status.intervalHours} hours</dd>
            <dt>Retention</dt>
            <dd>{data.status.retentionCount} archives</dd>
            <dt>Next scheduled</dt>
            <dd>{timeOrNever(data.status.nextScheduledAt)}</dd>
            <dt>Last attempt</dt>
            <dd>{timeOrNever(data.status.lastAttemptAt)}</dd>
            <dt>Last success</dt>
            <dd>{timeOrNever(data.status.lastSuccessAt)}</dd>
            <dt>Last failure</dt>
            <dd>{timeOrNever(data.status.lastFailureAt)}</dd>
            <dt>Last backup</dt>
            <dd>
              {data.status.lastBackupId ? (
                <>
                  <span className="mono">{data.status.lastBackupId}</span>
                  {data.status.lastSizeBytes !== null && (
                    <span className="muted small">
                      {' '}
                      · {formatBytes(data.status.lastSizeBytes)}
                    </span>
                  )}
                </>
              ) : (
                'None'
              )}
            </dd>
            <dt>Last error</dt>
            <dd>{data.status.lastError ?? 'None'}</dd>
          </dl>
          <h3>Archives</h3>
          {data.backups.length === 0 ? (
            <EmptyState>No full-instance backups yet.</EmptyState>
          ) : (
            <ul className="list">
              {data.backups.map((backup) => (
                <li key={backup.backupId}>
                  <strong className="mono">{backup.backupId}</strong>
                  <span className="muted small">
                    {when(backup.createdAt)} · {formatBytes(backup.sizeBytes)}
                    {backup.encrypted ? ' · Encrypted' : ''}
                  </span>
                </li>
              ))}
            </ul>
          )}
        </>
      )}
    </section>
  );
}
