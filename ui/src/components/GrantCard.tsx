import type { ProjectConnectionGrant } from '../api/client';
import {
  connectionOperations,
  connectionStatusLabel,
  toggleOperation,
} from '../lib/connections';
import { BusyButton } from './Feedback';

export type GrantEdit = {
  operations: string[];
  isDefault: boolean;
};

export function GrantCard({
  grant,
  edit,
  canAdmin,
  installationDefault,
  rowBusy,
  onEditChange,
  onSave,
  onRevoke,
}: {
  grant: ProjectConnectionGrant;
  edit: GrantEdit;
  canAdmin: boolean;
  installationDefault: boolean;
  rowBusy: string | null;
  onEditChange: (edit: GrantEdit) => void;
  onSave: () => void;
  onRevoke: () => void;
}) {
  return (
    <article
      className="provider-card"
      aria-labelledby={`grant-${grant.connectionId}-heading`}
    >
      <div className="provider-header">
        <h3 id={`grant-${grant.connectionId}-heading`}>{grant.label}</h3>
        <div className="provider-badges">
          <span className="badge">{grant.serviceKind}</span>
          <span
            className={`badge ${
              grant.connectionStatus === 'active'
                ? 'badge-succeeded'
                : 'badge-skipped'
            }`}
          >
            {connectionStatusLabel(grant.connectionStatus)}
          </span>
          {grant.isDefault && (
            <span className="badge badge-approved">Project default</span>
          )}
          {installationDefault && (
            <span className="badge">Installation default</span>
          )}
        </div>
      </div>
      <dl className="facts">
        <dt>Connection ID</dt>
        <dd className="mono">{grant.connectionId}</dd>
        <dt>Service kind</dt>
        <dd>{grant.serviceKind}</dd>
      </dl>

      {canAdmin ? (
        <form
          noValidate
          onSubmit={(event) => {
            event.preventDefault();
            onSave();
          }}
        >
          <fieldset className="scopes">
            <legend>Allowed operations for {grant.label}</legend>
            {connectionOperations(grant.serviceKind).map((operation) => (
              <label key={operation}>
                <input
                  type="checkbox"
                  aria-label={`${operation} for ${grant.connectionId}`}
                  checked={edit.operations.includes(operation)}
                  onChange={(event) =>
                    onEditChange({
                      ...edit,
                      operations: toggleOperation(
                        edit.operations,
                        operation,
                        event.target.checked,
                      ),
                    })
                  }
                />
                {operation}
              </label>
            ))}
          </fieldset>
          <label className="checkbox-field">
            <input
              type="checkbox"
              aria-label={`Set ${grant.connectionId} as project default`}
              checked={edit.isDefault}
              onChange={(event) =>
                onEditChange({ ...edit, isDefault: event.target.checked })
              }
            />
            Set as project default
          </label>
          <div className="actions">
            <BusyButton
              type="submit"
              busy={rowBusy === `save:${grant.connectionId}`}
              busyLabel="Saving…"
            >
              Save grant for {grant.connectionId}
            </BusyButton>
            <BusyButton
              busy={rowBusy === `revoke:${grant.connectionId}`}
              busyLabel="Revoking…"
              onClick={onRevoke}
            >
              Revoke grant for {grant.connectionId}
            </BusyButton>
          </div>
        </form>
      ) : (
        <dl className="facts">
          <dt>Allowed operations</dt>
          <dd>{grant.operations.join(', ')}</dd>
        </dl>
      )}
    </article>
  );
}
