import type { Connection } from '../api/client';
import { connectionStatusLabel } from '../lib/connections';
import { BusyButton } from './Feedback';
import { ConnectionCredentialForm } from './ConnectionCredentialForm';

export type ConnectionEditValues = {
  label: string;
  accountLabel: string;
};

export function ConnectionCard({
  connection,
  admin,
  edit,
  credentialValue,
  rowBusy,
  onEditChange,
  onSaveDetails,
  onChangeStatus,
  onVerify,
  onCredentialChange,
  onSaveCredential,
  onRequestRemove,
}: {
  connection: Connection;
  admin: boolean;
  edit: ConnectionEditValues;
  credentialValue: string;
  rowBusy: string | null;
  onEditChange: (values: ConnectionEditValues) => void;
  onSaveDetails: () => void;
  onChangeStatus: (status: 'active' | 'disabled') => void;
  onVerify: () => void;
  onCredentialChange: (value: string) => void;
  onSaveCredential: () => void;
  onRequestRemove: () => void;
}) {
  const readOnly = connection.ownerUserId === null;
  const verification = connection.verification;
  const statusBusy = rowBusy === `status:${connection.connectionId}`;

  return (
    <article
      className="provider-card"
      aria-labelledby={`connection-${connection.connectionId}-heading`}
    >
      <div className="provider-header">
        <h3 id={`connection-${connection.connectionId}-heading`}>
          {connection.label}
        </h3>
        <div className="provider-badges">
          <span className="badge">{connection.serviceKind}</span>
          <span
            className={`badge ${
              connection.status === 'active'
                ? 'badge-succeeded'
                : 'badge-skipped'
            }`}
          >
            {connectionStatusLabel(connection.status)}
          </span>
          <span
            className={`badge ${
              connection.secretSet ? 'badge-succeeded' : 'badge-skipped'
            }`}
          >
            {connection.secretSet ? 'Credential set' : 'Credential not set'}
          </span>
          {verification && (
            <span
              className={`badge ${
                verification.passed ? 'badge-approved' : 'badge-skipped'
              }`}
            >
              {verification.passed ? 'Verified' : 'Verification failed'}
            </span>
          )}
          {readOnly && (
            <>
              <span className="badge">Installation default</span>
              <span className="badge">Read-only</span>
            </>
          )}
        </div>
      </div>
      <dl className="facts">
        <dt>Connection ID</dt>
        <dd className="mono">{connection.connectionId}</dd>
        <dt>Service kind</dt>
        <dd>{connection.serviceKind}</dd>
        <dt>Account label</dt>
        <dd>{connection.accountLabel ?? 'Not set'}</dd>
      </dl>

      {verification && (
        <p
          className={`notice ${
            verification.passed ? 'notice-success' : 'notice-warning'
          }`}
        >
          {verification.passed ? 'Verification passed' : 'Verification failed'}:
          status {verification.statusCode} in{' '}
          {verification.latencyMs.toFixed(1)} ms at {verification.checkedAt}.{' '}
          {verification.detail}
        </p>
      )}

      {readOnly ? (
        <p className="muted small">
          Installation defaults are managed through provider settings and are
          read-only here.
        </p>
      ) : (
        admin && (
          <>
            <form
              className="connection-edit"
              noValidate
              onSubmit={(event) => {
                event.preventDefault();
                onSaveDetails();
              }}
            >
              <label className="field">
                <span>Label for {connection.connectionId}</span>
                <input
                  type="text"
                  maxLength={120}
                  value={edit.label}
                  onChange={(event) =>
                    onEditChange({ ...edit, label: event.target.value })
                  }
                />
              </label>
              <label className="field">
                <span>Account label for {connection.connectionId}</span>
                <input
                  type="text"
                  maxLength={200}
                  value={edit.accountLabel}
                  onChange={(event) =>
                    onEditChange({ ...edit, accountLabel: event.target.value })
                  }
                />
              </label>
              <div className="actions">
                <BusyButton
                  type="submit"
                  busy={rowBusy === `edit:${connection.connectionId}`}
                  busyLabel="Saving…"
                >
                  Save details for {connection.connectionId}
                </BusyButton>
                {connection.status === 'active' ? (
                  <BusyButton
                    busy={statusBusy}
                    busyLabel="Disabling…"
                    onClick={() => onChangeStatus('disabled')}
                  >
                    Disable connection {connection.connectionId}
                  </BusyButton>
                ) : (
                  <BusyButton
                    busy={statusBusy}
                    busyLabel="Enabling…"
                    onClick={() => onChangeStatus('active')}
                  >
                    Enable connection {connection.connectionId}
                  </BusyButton>
                )}
                <BusyButton
                  busy={rowBusy === `verify:${connection.connectionId}`}
                  busyLabel="Verifying…"
                  onClick={onVerify}
                >
                  Verify connection {connection.connectionId}
                </BusyButton>
              </div>
            </form>

            <ConnectionCredentialForm
              connection={connection}
              value={credentialValue}
              busy={rowBusy === `credential:${connection.connectionId}`}
              onChange={onCredentialChange}
              onSave={onSaveCredential}
              onRequestRemove={onRequestRemove}
            />
          </>
        )
      )}
    </article>
  );
}
