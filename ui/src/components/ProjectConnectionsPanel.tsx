import { useEffect, useRef, useState } from 'react';
import {
  api,
  type Connection,
  type ProjectConnectionGrant,
} from '../api/client';
import {
  connectionOperations,
  toggleOperation,
} from '../lib/connections';
import { adminPermissionText } from '../lib/hostOperations';
import { hasPermission } from '../lib/permissions';
import { useAlive, useAsyncLoad } from '../lib/useAsyncLoad';
import {
  EmptyState,
  ErrorNotice,
  LoadingState,
  errorState,
  messageError,
  type ErrorState,
} from './Feedback';
import { GrantCard, type GrantEdit } from './GrantCard';
import { GrantForm } from './GrantForm';

function availableConnectionsFor(
  data: {
    grants: ProjectConnectionGrant[];
    connections: Connection[];
  } | null,
) {
  if (!data) {
    return [];
  }
  const granted = new Set(data.grants.map((grant) => grant.connectionId));
  return data.connections.filter(
    (connection) =>
      connection.status === 'active' && !granted.has(connection.connectionId),
  );
}

export function ProjectConnectionsPanel({
  projectId,
  scopes,
  permissions = null,
}: {
  projectId: string;
  scopes: string[] | null;
  permissions?: string[] | null;
}) {
  const load = async () => {
    const [grantList, connectionList] = await Promise.all([
      api.listProjectConnections(projectId),
      api.listConnections(),
    ]);
    return {
      grants: grantList.grants,
      connections: connectionList.connections,
    };
  };
  const { data, setData, error: loadError, busy } = useAsyncLoad(load);
  const alive = useAlive();
  const busyRef = useRef(false);
  const [grantEdits, setGrantEdits] = useState<Record<string, GrantEdit>>({});
  const [selectedConnectionId, setSelectedConnectionId] = useState('');
  const [newOperations, setNewOperations] = useState<string[]>([]);
  const [newDefault, setNewDefault] = useState(false);
  const [grantBusy, setGrantBusy] = useState(false);
  const [rowBusy, setRowBusy] = useState<string | null>(null);
  const [actionError, setActionError] = useState<ErrorState | null>(null);
  const [actionSuccess, setActionSuccess] = useState<string | null>(null);

  const canManage = hasPermission(
    permissions,
    scopes,
    'project.connections.manage',
    'admin',
  );
  const scopesLoaded = scopes !== null;
  const availableConnections = availableConnectionsFor(data);
  const selectedConnection =
    availableConnections.find(
      (connection) => connection.connectionId === selectedConnectionId,
    ) ?? availableConnections[0];

  useEffect(() => {
    if (!data) {
      return;
    }
    const available = availableConnectionsFor(data);
    if (
      !available.some(
        (connection) => connection.connectionId === selectedConnectionId,
      )
    ) {
      const first = available[0];
      setSelectedConnectionId(first?.connectionId ?? '');
      setNewOperations(first ? connectionOperations(first.serviceKind) : []);
      setNewDefault(false);
    }
  }, [data, selectedConnectionId]);

  const clearMessages = () => {
    setActionError(null);
    setActionSuccess(null);
  };

  const editFor = (grant: ProjectConnectionGrant): GrantEdit =>
    grantEdits[grant.connectionId] ?? {
      operations: grant.operations,
      isDefault: grant.isDefault,
    };

  const applyGrant = (saved: ProjectConnectionGrant) => {
    setData((current) => {
      if (!current) {
        return current;
      }
      const existing = current.grants.some(
        (grant) => grant.connectionId === saved.connectionId,
      );
      const grants = current.grants
        .map((grant) => {
          if (grant.connectionId === saved.connectionId) {
            return saved;
          }
          if (saved.isDefault && grant.serviceKind === saved.serviceKind) {
            return { ...grant, isDefault: false };
          }
          return grant;
        })
        .concat(existing ? [] : [saved]);
      return { ...current, grants };
    });
    setGrantEdits((current) => {
      const next = { ...current };
      delete next[saved.connectionId];
      return next;
    });
  };

  const selectConnection = (connectionId: string) => {
    setSelectedConnectionId(connectionId);
    const connection = availableConnections.find(
      (item) => item.connectionId === connectionId,
    );
    setNewOperations(
      connection ? connectionOperations(connection.serviceKind) : [],
    );
    setNewDefault(false);
  };

  const grantConnection = async () => {
    if (busyRef.current || !alive.current) {
      return;
    }
    if (!selectedConnection) {
      clearMessages();
      setActionError(messageError('Choose a connection to grant.'));
      return;
    }
    if (newOperations.length === 0) {
      clearMessages();
      setActionError(messageError('Choose at least one operation.'));
      return;
    }

    busyRef.current = true;
    setGrantBusy(true);
    clearMessages();
    try {
      const saved = await api.grantProjectConnection(
        projectId,
        selectedConnection.connectionId,
        { operations: newOperations, default: newDefault },
      );
      if (!alive.current) {
        return;
      }
      applyGrant(saved);
      setNewDefault(false);
      setActionSuccess(`Connection ${saved.label} granted to this project.`);
    } catch (cause) {
      if (alive.current) {
        setActionError(errorState(cause));
      }
    } finally {
      busyRef.current = false;
      if (alive.current) {
        setGrantBusy(false);
      }
    }
  };

  const saveGrant = async (grant: ProjectConnectionGrant) => {
    if (busyRef.current || !alive.current) {
      return;
    }
    const edit = editFor(grant);
    if (edit.operations.length === 0) {
      clearMessages();
      setActionError(messageError('Choose at least one operation.'));
      return;
    }

    busyRef.current = true;
    setRowBusy(`save:${grant.connectionId}`);
    clearMessages();
    try {
      const saved = await api.grantProjectConnection(
        projectId,
        grant.connectionId,
        { operations: edit.operations, default: edit.isDefault },
      );
      if (!alive.current) {
        return;
      }
      applyGrant(saved);
      setActionSuccess(`Grant for ${saved.label} saved.`);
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

  const revokeGrant = async (grant: ProjectConnectionGrant) => {
    if (busyRef.current || !alive.current) {
      return;
    }
    busyRef.current = true;
    setRowBusy(`revoke:${grant.connectionId}`);
    clearMessages();
    try {
      await api.revokeProjectConnectionGrant(projectId, grant.connectionId);
      if (!alive.current) {
        return;
      }
      setData((current) =>
        current
          ? {
              ...current,
              grants: current.grants.filter(
                (item) => item.connectionId !== grant.connectionId,
              ),
            }
          : current,
      );
      setGrantEdits((current) => {
        const next = { ...current };
        delete next[grant.connectionId];
        return next;
      });
      setActionSuccess(`Grant for ${grant.label} revoked.`);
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

  const connectionFor = (connectionId: string): Connection | undefined =>
    data?.connections.find(
      (connection) => connection.connectionId === connectionId,
    );

  return (
    <div className="project-connections">
      {loadError !== null && <ErrorNotice error={loadError} />}
      {busy && data === null && (
        <LoadingState label="Loading project connections…" />
      )}
      {actionError !== null && (
        <ErrorNotice title="Project connection action failed" error={actionError} />
      )}
      {actionSuccess !== null && (
        <p className="notice notice-success" role="status">
          {actionSuccess}
        </p>
      )}

      {data !== null && (
        <>
          <h3>Project grants</h3>
          {data.grants.length === 0 ? (
            <EmptyState>
              No connections are granted to this project.
            </EmptyState>
          ) : (
            <div className="provider-list">
              {data.grants.map((grant) => (
                <GrantCard
                  key={grant.connectionId}
                  grant={grant}
                  edit={editFor(grant)}
                  canAdmin={canManage}
                  installationDefault={
                    connectionFor(grant.connectionId)?.ownerUserId === null
                  }
                  rowBusy={rowBusy}
                  onEditChange={(edit) =>
                    setGrantEdits((current) => ({
                      ...current,
                      [grant.connectionId]: edit,
                    }))
                  }
                  onSave={() => void saveGrant(grant)}
                  onRevoke={() => void revokeGrant(grant)}
                />
              ))}
            </div>
          )}

          {canManage ? (
            <GrantForm
              connections={availableConnections}
              selectedConnection={selectedConnection}
              operations={newOperations}
              isDefault={newDefault}
              busy={grantBusy}
              onSelect={selectConnection}
              onToggleOperation={(operation, checked) =>
                setNewOperations((current) =>
                  toggleOperation(current, operation, checked),
                )
              }
              onDefaultChange={setNewDefault}
              onSubmit={() => void grantConnection()}
            />
          ) : (
            scopesLoaded && (
              <p className="muted small">
                {adminPermissionText(
                  'Changing project connections',
                  scopes,
                  'project.connections.manage',
                  permissions,
                )}
              </p>
            )
          )}
        </>
      )}
    </div>
  );
}
