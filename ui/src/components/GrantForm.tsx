import { Link } from 'react-router-dom';
import type { Connection } from '../api/client';
import { connectionOperations } from '../lib/connections';
import { BusyButton, EmptyState } from './Feedback';

export function GrantForm({
  connections,
  selectedConnection,
  operations,
  isDefault,
  busy,
  onSelect,
  onToggleOperation,
  onDefaultChange,
  onSubmit,
}: {
  connections: Connection[];
  selectedConnection: Connection | undefined;
  operations: string[];
  isDefault: boolean;
  busy: boolean;
  onSelect: (connectionId: string) => void;
  onToggleOperation: (operation: string, checked: boolean) => void;
  onDefaultChange: (checked: boolean) => void;
  onSubmit: () => void;
}) {
  return (
    <>
      <h3>Grant a connection</h3>
      {connections.length === 0 ? (
        <EmptyState>
          No un-granted active connections are available.{' '}
          <Link to="/settings#connections-heading">
            Create a connection in Settings
          </Link>
          .
        </EmptyState>
      ) : (
        <form
          noValidate
          onSubmit={(event) => {
            event.preventDefault();
            onSubmit();
          }}
        >
          <label className="field">
            <span>Connection</span>
            <select
              value={selectedConnection?.connectionId ?? ''}
              onChange={(event) => onSelect(event.target.value)}
            >
              {connections.map((connection) => (
                <option
                  key={connection.connectionId}
                  value={connection.connectionId}
                >
                  {connection.label} ({connection.serviceKind})
                </option>
              ))}
            </select>
          </label>
          {selectedConnection && (
            <fieldset className="scopes">
              <legend>Allowed operations</legend>
              {connectionOperations(selectedConnection.serviceKind).map(
                (operation) => (
                  <label key={operation}>
                    <input
                      type="checkbox"
                      aria-label={`${operation} for new grant`}
                      checked={operations.includes(operation)}
                      onChange={(event) =>
                        onToggleOperation(operation, event.target.checked)
                      }
                    />
                    {operation}
                  </label>
                ),
              )}
            </fieldset>
          )}
          <label className="checkbox-field">
            <input
              type="checkbox"
              aria-label="Set new grant as project default"
              checked={isDefault}
              onChange={(event) => onDefaultChange(event.target.checked)}
            />
            Set as project default
          </label>
          <BusyButton
            type="submit"
            className="primary"
            busy={busy}
            busyLabel="Granting…"
          >
            Grant connection
          </BusyButton>
        </form>
      )}
    </>
  );
}
