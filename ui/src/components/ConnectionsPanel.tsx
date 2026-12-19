import { useRef, useState } from 'react';
import {
  api,
  type Connection,
  type ConnectionCredentialStatus,
} from '../api/client';
import { credentialError } from '../lib/connections';
import { adminPermissionText } from '../lib/hostOperations';
import { useSessionPermissions } from '../lib/sessionPermissions';
import { useAlive, useAsyncLoad } from '../lib/useAsyncLoad';
import { ConfirmDialog } from './ConfirmDialog';
import {
  ConnectionCard,
  type ConnectionEditValues,
} from './ConnectionCard';
import {
  CreateConnectionForm,
  type CreateConnectionValues,
} from './CreateConnectionForm';
import {
  EmptyState,
  ErrorNotice,
  LoadingState,
  errorState,
  messageError,
  type ErrorState,
} from './Feedback';

const emptyCreateValues: CreateConnectionValues = {
  serviceKind: '',
  label: '',
  accountLabel: '',
};

export function ConnectionsPanel() {
  const { scopes, permissions, can } = useSessionPermissions();
  const admin = can('connection.manage', 'admin');
  const { data, setData, error: loadError, busy } = useAsyncLoad(
    api.listConnections,
  );
  const alive = useAlive();
  const busyRef = useRef(false);
  const [rowBusy, setRowBusy] = useState<string | null>(null);
  const [actionError, setActionError] = useState<ErrorState | null>(null);
  const [actionSuccess, setActionSuccess] = useState<string | null>(null);
  const [actionWarning, setActionWarning] = useState<string | null>(null);
  const [createValues, setCreateValues] =
    useState<CreateConnectionValues>(emptyCreateValues);
  const [createBusy, setCreateBusy] = useState(false);
  const [editValues, setEditValues] = useState<
    Record<string, ConnectionEditValues>
  >({});
  const [credentialValues, setCredentialValues] = useState<
    Record<string, string>
  >({});
  const [removeTarget, setRemoveTarget] = useState<Connection | null>(null);
  const [removeBusy, setRemoveBusy] = useState(false);

  const connections = data?.connections ?? [];

  const clearMessages = () => {
    setActionError(null);
    setActionSuccess(null);
    setActionWarning(null);
  };

  const updateRow = (updated: Connection) => {
    setData((current) =>
      current
        ? {
            connections: current.connections.map((connection) =>
              connection.connectionId === updated.connectionId
                ? updated
                : connection,
            ),
          }
        : current,
    );
  };

  const editFor = (connection: Connection): ConnectionEditValues =>
    editValues[connection.connectionId] ?? {
      label: connection.label,
      accountLabel: connection.accountLabel ?? '',
    };

  const createConnection = async () => {
    if (busyRef.current || !alive.current) {
      return;
    }
    const serviceKind = createValues.serviceKind.trim();
    const label = createValues.label.trim();
    const accountLabel = createValues.accountLabel.trim();
    if (!serviceKind || !label) {
      clearMessages();
      setActionError(messageError('Enter a service kind and label.'));
      return;
    }

    busyRef.current = true;
    setCreateBusy(true);
    clearMessages();
    try {
      const created = await api.createConnection({
        serviceKind,
        label,
        ...(accountLabel ? { accountLabel } : {}),
      });
      if (!alive.current) {
        return;
      }
      setData((current) =>
        current
          ? { connections: [...current.connections, created] }
          : { connections: [created] },
      );
      setCreateValues(emptyCreateValues);
      setActionSuccess(
        `Connection ${created.label} created. Set its credential before use.`,
      );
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

  const saveDetails = async (connection: Connection) => {
    if (busyRef.current || !alive.current) {
      return;
    }
    const values = editFor(connection);
    const label = values.label.trim();
    const accountLabel = values.accountLabel.trim();
    if (!label) {
      clearMessages();
      setActionError(messageError('Enter a connection label.'));
      return;
    }

    busyRef.current = true;
    setRowBusy(`edit:${connection.connectionId}`);
    clearMessages();
    try {
      const updated = await api.updateConnection(connection.connectionId, {
        label,
        accountLabel,
      });
      if (!alive.current) {
        return;
      }
      updateRow(updated);
      setEditValues((current) => {
        const next = { ...current };
        delete next[connection.connectionId];
        return next;
      });
      setActionSuccess(`Connection ${updated.label} saved.`);
    } catch (cause) {
      if (alive.current) {
        setActionError(errorState(cause));
      }
    } finally {
      busyRef.current = false;
      if (alive.current) {
        setRowBusy(null);
      }
    }
  };

  const changeStatus = async (
    connection: Connection,
    status: 'active' | 'disabled',
  ) => {
    if (busyRef.current || !alive.current) {
      return;
    }
    busyRef.current = true;
    setRowBusy(`status:${connection.connectionId}`);
    clearMessages();
    try {
      const updated = await api.updateConnection(connection.connectionId, {
        status,
      });
      if (!alive.current) {
        return;
      }
      updateRow(updated);
      setActionSuccess(
        status === 'disabled'
          ? `Connection ${updated.label} disabled. Its project grants were revoked.`
          : `Connection ${updated.label} enabled.`,
      );
    } catch (cause) {
      if (alive.current) {
        setActionError(errorState(cause));
      }
    } finally {
      busyRef.current = false;
      if (alive.current) {
        setRowBusy(null);
      }
    }
  };

  const verifyConnection = async (connection: Connection) => {
    if (busyRef.current || !alive.current) {
      return;
    }
    busyRef.current = true;
    setRowBusy(`verify:${connection.connectionId}`);
    clearMessages();
    try {
      const updated = await api.verifyConnection(connection.connectionId);
      if (!alive.current) {
        return;
      }
      updateRow(updated);
      if (updated.verification?.passed) {
        setActionSuccess(`Verification passed for ${updated.label}.`);
      } else {
        const detail = updated.verification?.detail;
        setActionWarning(
          `Verification failed for ${updated.label}.${detail ? ` ${detail}` : ''}`,
        );
      }
    } catch (cause) {
      if (alive.current) {
        setActionError(errorState(cause));
      }
    } finally {
      busyRef.current = false;
      if (alive.current) {
        setRowBusy(null);
      }
    }
  };

  const applyCredentialStatus = (
    connection: Connection,
    status: ConnectionCredentialStatus,
  ) => {
    updateRow({
      ...connection,
      secretSet: status.apiKeySet,
      verification: null,
      verifiedAt: null,
    });
    setActionWarning(status.warning);
  };

  const saveCredential = async (connection: Connection) => {
    if (busyRef.current || !alive.current) {
      return;
    }
    const value = credentialValues[connection.connectionId] ?? '';
    if (!value.trim()) {
      clearMessages();
      setActionError(
        messageError(`Enter an API key for ${connection.connectionId} to save.`),
      );
      return;
    }

    busyRef.current = true;
    setRowBusy(`credential:${connection.connectionId}`);
    clearMessages();
    try {
      const status = await api.updateConnectionCredential(
        connection.connectionId,
        value,
      );
      if (!alive.current) {
        return;
      }
      applyCredentialStatus(connection, status);
      setActionSuccess(
        status.restartRequired
          ? `API key saved for ${connection.connectionId}. Restart the runtime before you use this connection.`
          : `API key saved for ${connection.connectionId}.`,
      );
    } catch (cause) {
      if (alive.current) {
        setActionError(credentialError(cause, [value, value.trim()]));
      }
    } finally {
      if (alive.current) {
        setCredentialValues((current) => ({
          ...current,
          [connection.connectionId]: '',
        }));
      }
      busyRef.current = false;
      if (alive.current) {
        setRowBusy(null);
      }
    }
  };

  const removeCredential = async () => {
    const connection = removeTarget;
    if (!connection || busyRef.current || !alive.current) {
      return;
    }
    busyRef.current = true;
    setRemoveBusy(true);
    clearMessages();
    try {
      const status = await api.updateConnectionCredential(
        connection.connectionId,
        null,
      );
      if (!alive.current) {
        return;
      }
      applyCredentialStatus(connection, status);
      setRemoveTarget(null);
      setActionSuccess(
        status.restartRequired
          ? `API key removed for ${connection.connectionId}. Restart the runtime before you use this connection.`
          : `API key removed for ${connection.connectionId}.`,
      );
    } catch (cause) {
      if (alive.current) {
        setRemoveTarget(null);
        setActionError(credentialError(cause, []));
      }
    } finally {
      busyRef.current = false;
      if (alive.current) {
        setRemoveBusy(false);
      }
    }
  };

  return (
    <section className="card" aria-labelledby="connections-heading">
      <h2 id="connections-heading" tabIndex={-1}>
        Connections
      </h2>
      <p className="muted small">
        User connections hold non-secret metadata here and a write-only
        credential in the runtime vault. Installation defaults are read-only
        and stay managed through provider settings.
      </p>

      {loadError !== null && <ErrorNotice error={loadError} />}
      {busy && data === null && <LoadingState label="Loading connections…" />}
      {actionError !== null && (
        <ErrorNotice title="Connection action failed" error={actionError} />
      )}
      {actionWarning !== null && (
        <p className="notice notice-warning" role="status">
          {actionWarning}
        </p>
      )}
      {actionSuccess !== null && (
        <p className="notice notice-success" role="status">
          {actionSuccess}
        </p>
      )}

      {data !== null && (
        <>
          {connections.length === 0 ? (
            <EmptyState>No connections are available.</EmptyState>
          ) : (
            <div className="provider-list">
              {connections.map((connection) => (
                <ConnectionCard
                  key={connection.connectionId}
                  connection={connection}
                  admin={admin}
                  edit={editFor(connection)}
                  credentialValue={
                    credentialValues[connection.connectionId] ?? ''
                  }
                  rowBusy={rowBusy}
                  onEditChange={(values) =>
                    setEditValues((current) => ({
                      ...current,
                      [connection.connectionId]: values,
                    }))
                  }
                  onSaveDetails={() => void saveDetails(connection)}
                  onChangeStatus={(status) =>
                    void changeStatus(connection, status)
                  }
                  onVerify={() => void verifyConnection(connection)}
                  onCredentialChange={(value) =>
                    setCredentialValues((current) => ({
                      ...current,
                      [connection.connectionId]: value,
                    }))
                  }
                  onSaveCredential={() => void saveCredential(connection)}
                  onRequestRemove={() => {
                    clearMessages();
                    setRemoveTarget(connection);
                  }}
                />
              ))}
            </div>
          )}

          {admin ? (
            <CreateConnectionForm
              values={createValues}
              busy={createBusy}
              onChange={setCreateValues}
              onSubmit={() => void createConnection()}
            />
          ) : (
            scopes !== null && (
              <p className="muted small">
                {adminPermissionText(
                  'Creating and changing connections',
                  scopes,
                  'connection.manage',
                  permissions,
                )}
              </p>
            )
          )}
        </>
      )}

      <ConfirmDialog
        open={removeTarget !== null}
        title="Remove connection credential"
        confirmLabel="Remove API key"
        busyLabel="Removing…"
        danger
        busy={removeBusy}
        onConfirm={() => void removeCredential()}
        onCancel={() => setRemoveTarget(null)}
      >
        <p>
          Remove the stored API key for{' '}
          <strong>{removeTarget?.label}</strong>? The connection will have no
          credential until you set a new one.
        </p>
      </ConfirmDialog>
    </section>
  );
}
