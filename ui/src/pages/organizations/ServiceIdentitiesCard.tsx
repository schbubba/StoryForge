import { useEffect, useRef, useState } from 'react';
import { Link } from 'react-router-dom';
import {
  ApiError,
  api,
  type ServiceIdentity,
  type ServiceIdentityCreateRequest,
} from '../../api/client';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import {
  EmptyState,
  ErrorNotice,
  LoadingState,
  PermissionDenied,
  errorState,
  messageError,
  type ErrorState,
} from '../../components/Feedback';
import { when } from '../../lib/format';
import { OneTimeTokenPanel } from './OneTimeTokenPanel';
import { ServiceIdentityCreateForm } from './ServiceIdentityCreateForm';
import { ServiceIdentityEditor } from './ServiceIdentityEditor';
import { ServiceIdentityProjectRoles } from './ServiceIdentityProjectRoles';

type IssuedToken = {
  identityName: string;
  token: string;
  prefix: string;
  scopes: string[];
  expiresAt: string | null;
};

function isAgentLinked(identity: ServiceIdentity) {
  return identity.agentId !== null && identity.agentId !== undefined && identity.agentId !== '';
}

export function ServiceIdentitiesCard({
  organizationId,
  canRead,
  canManage,
  onChanged,
}: {
  organizationId: string;
  canRead: boolean;
  canManage: boolean;
  onChanged?: () => void;
}) {
  const [identities, setIdentities] = useState<ServiceIdentity[]>([]);
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [loading, setLoading] = useState(canRead);
  const [loadError, setLoadError] = useState<ErrorState | null>(null);
  const [actionError, setActionError] = useState<ErrorState | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [busy, setBusy] = useState<string | null>(null);
  const [refresh, setRefresh] = useState(0);
  const [issuedToken, setIssuedToken] = useState<IssuedToken | null>(null);
  const [revokeTarget, setRevokeTarget] = useState<ServiceIdentity | null>(null);
  const [editorSync, setEditorSync] = useState(0);

  const alive = useRef(true);
  const externalReload = useRef(false);

  useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
    };
  }, []);

  useEffect(() => {
    setIdentities([]);
    setSelectedId(null);
    setIssuedToken(null);
    setLoadError(null);
    setActionError(null);
    setNotice(null);
    setRevokeTarget(null);
  }, [organizationId]);

  useEffect(() => {
    if (!canRead) {
      setIdentities([]);
      setLoading(false);
      return undefined;
    }
    let active = true;
    setLoading(true);
    setLoadError(null);
    api
      .serviceIdentities(organizationId)
      .then((list) => {
        if (!active || !alive.current) {
          return;
        }
        setIdentities(list);
        setSelectedId((current) =>
          current && list.some((item) => item.serviceIdentityId === current)
            ? current
            : (list[0]?.serviceIdentityId ?? null),
        );
        if (externalReload.current) {
          externalReload.current = false;
          setEditorSync((value) => value + 1);
        }
      })
      .catch((cause) => {
        if (active && alive.current) {
          setLoadError(errorState(cause, () => setRefresh((value) => value + 1)));
        }
      })
      .finally(() => {
        if (active && alive.current) {
          setLoading(false);
        }
      });
    return () => {
      active = false;
    };
  }, [organizationId, canRead, refresh]);

  const selected =
    identities.find((item) => item.serviceIdentityId === selectedId) ?? null;
  const selectedAgentLinked = selected !== null && isAgentLinked(selected);
  const selectedActive = selected?.status === 'active';
  const selectedEditable =
    canManage &&
    selected !== null &&
    !selectedAgentLinked &&
    selectedActive;

  const replaceIdentity = (next: ServiceIdentity) => {
    setIdentities((list) =>
      list.map((item) =>
        item.serviceIdentityId === next.serviceIdentityId ? next : item,
      ),
    );
  };

  const mutate = async (
    key: string,
    action: () => Promise<void>,
    successMessage?: string,
  ) => {
    if (busy !== null) {
      return false;
    }
    setBusy(key);
    setActionError(null);
    setNotice(null);
    try {
      await action();
      if (alive.current) {
        if (successMessage) {
          setNotice(successMessage);
        }
        onChanged?.();
      }
      return true;
    } catch (cause) {
      if (alive.current) {
        setActionError(errorState(cause));
        if (
          cause instanceof ApiError &&
          (cause.status === 403 || cause.status === 409)
        ) {
          if (key.startsWith('update:') || key.startsWith('roles:')) {
            externalReload.current = true;
          }
          setRefresh((value) => value + 1);
        }
      }
      return false;
    } finally {
      if (alive.current) {
        setBusy(null);
      }
    }
  };

  const selectIdentity = (serviceIdentityId: string) => {
    setSelectedId(serviceIdentityId);
    setIssuedToken(null);
    setNotice(null);
    setActionError(null);
  };

  const openAgentsSection = () => {
    window.setTimeout(() => {
      document.getElementById('agents')?.scrollIntoView({ block: 'start' });
      document.getElementById('agents-heading')?.focus({ preventScroll: true });
    }, 0);
  };

  const createIdentity = async (
    body: ServiceIdentityCreateRequest,
  ): Promise<boolean> => {
    if (!canManage || busy !== null) {
      return false;
    }
    return mutate(
      'create',
      async () => {
        const created = await api.createServiceIdentity(organizationId, body);
        if (!alive.current) {
          return;
        }
        setIssuedToken({
          identityName: created.name,
          token: created.token,
          prefix: created.tokenPrefix,
          scopes: created.scopes,
          expiresAt: created.expiresAt ?? null,
        });
        setSelectedId(created.serviceIdentityId);
        setRefresh((value) => value + 1);
      },
      'Service identity created.',
    );
  };

  const saveIdentity = (
    identity: ServiceIdentity,
    name: string,
    description: string,
  ) => {
    if (busy !== null) {
      return;
    }
    void mutate(
      `update:${identity.serviceIdentityId}`,
      async () => {
        const updated = await api.updateServiceIdentity(
          organizationId,
          identity.serviceIdentityId,
          { name, description },
        );
        if (alive.current) {
          replaceIdentity(updated);
        }
      },
      'Service identity saved.',
    );
  };

  const saveRoles = (identity: ServiceIdentity, roles: string[]) => {
    if (busy !== null) {
      return;
    }
    void mutate(
      `roles:${identity.serviceIdentityId}`,
      async () => {
        await api.setServiceIdentityRoles(
          organizationId,
          identity.serviceIdentityId,
          roles,
        );
        if (alive.current) {
          setRefresh((value) => value + 1);
        }
      },
      'Service identity roles saved.',
    );
  };

  const rotateToken = (identity: ServiceIdentity) => {
    if (!canManage || isAgentLinked(identity) || busy !== null) {
      return;
    }
    void mutate(
      `rotate:${identity.serviceIdentityId}`,
      async () => {
        const rotated = await api.rotateServiceIdentityToken(
          organizationId,
          identity.serviceIdentityId,
          {},
        );
        if (!alive.current) {
          return;
        }
        setIssuedToken({
          identityName: identity.name,
          token: rotated.token,
          prefix: rotated.prefix,
          scopes: rotated.scopes,
          expiresAt: rotated.expiresAt ?? null,
        });
        setRefresh((value) => value + 1);
      },
      'Service identity token rotated.',
    );
  };

  const revokeIdentity = async () => {
    const target = revokeTarget;
    if (!target || busy !== null) {
      return;
    }
    if (isAgentLinked(target)) {
      setActionError(
        messageError(
          'Agent-linked service identities must be managed through the Agents section.',
        ),
      );
      setRevokeTarget(null);
      return;
    }
    await mutate(
      `revoke:${target.serviceIdentityId}`,
      async () => {
        await api.revokeServiceIdentity(
          organizationId,
          target.serviceIdentityId,
        );
        if (alive.current) {
          if (selectedId === target.serviceIdentityId) {
            setIssuedToken(null);
          }
          setRefresh((value) => value + 1);
        }
      },
      'Service identity revoked.',
    );
    if (alive.current) {
      setRevokeTarget(null);
    }
  };

  return (
    <section
      className="card"
      aria-labelledby="service-identities-heading"
      aria-busy={loading || undefined}
    >
      <h2 id="service-identities-heading" tabIndex={-1}>
        Service identities
      </h2>
      {!canRead ? (
        <PermissionDenied>
          Listing service identities needs the organization.service_identities.read
          permission.
        </PermissionDenied>
      ) : (
        <>
          <p className="muted">
            Service identities give non-human clients scoped access to this
            organization. Tokens are shown once, when created or rotated.
            Agent-linked identities are managed in the Agents section.
          </p>
          {!canManage && (
            <PermissionDenied>
              Managing service identities needs the
              organization.service_identities.manage permission.
            </PermissionDenied>
          )}
          {issuedToken !== null && (
            <OneTimeTokenPanel
              details={{
                entityLabel: 'Service identity',
                entityValue: issuedToken.identityName,
                token: issuedToken.token,
                prefix: issuedToken.prefix,
                scopes: issuedToken.scopes,
                expiresAt: issuedToken.expiresAt,
                hint: 'Closing this panel removes the full token from the page. It cannot be shown again.',
              }}
              onDismiss={() => setIssuedToken(null)}
            />
          )}
          {actionError !== null && <ErrorNotice error={actionError} />}
          {notice !== null && (
            <p className="notice notice-success" role="status">
              {notice}
            </p>
          )}
          {loadError !== null && <ErrorNotice error={loadError} />}
          {loading && identities.length === 0 ? (
            <LoadingState label="Loading service identities…" />
          ) : (
            <>
              {identities.length === 0 ? (
                <EmptyState>No service identities were found.</EmptyState>
              ) : (
                <ul className="list" aria-label="Service identities">
                  {identities.map((identity) => (
                    <li key={identity.serviceIdentityId} className="list-item">
                      <div>
                        <strong>{identity.name}</strong>
                        <p className="muted">
                          {identity.description || 'No description.'}
                        </p>
                        <p className="muted small">
                          Status:{' '}
                          <span className={`tag state-${identity.status}`}>
                            {identity.status}
                          </span>
                          {isAgentLinked(identity) && (
                            <> — Managed by agent</>
                          )}
                        </p>
                        <p className="muted small">
                          Organization roles:{' '}
                          {identity.roles.join(', ') || 'None'}
                        </p>
                      </div>
                      <div className="actions">
                        {identity.serviceIdentityId !== selectedId && (
                          <button
                            type="button"
                            aria-label={`Select service identity ${identity.name}`}
                            onClick={() =>
                              selectIdentity(identity.serviceIdentityId)
                            }
                          >
                            Select
                          </button>
                        )}
                        {isAgentLinked(identity) && (
                          <Link
                            to="/organizations#agents"
                            onClick={openAgentsSection}
                          >
                            Open the Agents section
                          </Link>
                        )}
                      </div>
                    </li>
                  ))}
                </ul>
              )}

              {selected !== null && (
                <div className="agent-details">
                  <h3>{selected.name} details</h3>
                  <dl className="facts">
                    <dt>Service identity ID</dt>
                    <dd>
                      <code>{selected.serviceIdentityId}</code>
                    </dd>
                    <dt>Status</dt>
                    <dd>
                      <span className={`tag state-${selected.status}`}>
                        {selected.status}
                      </span>
                    </dd>
                    <dt>Organization roles</dt>
                    <dd>{selected.roles.join(', ') || 'None'}</dd>
                    {selected.agentId && (
                      <>
                        <dt>Linked agent</dt>
                        <dd>
                          <code>{selected.agentId}</code>
                        </dd>
                      </>
                    )}
                  </dl>

                  <h3>Tokens</h3>
                  {selected.tokens.length === 0 ? (
                    <p className="muted">No tokens.</p>
                  ) : (
                    <ul
                      className="list"
                      aria-label={`Tokens for ${selected.name}`}
                    >
                      {selected.tokens.map((token) => (
                        <li key={token.tokenId} className="list-item">
                          <div>
                            <strong>{token.name}</strong>
                            <p className="muted small">
                              <code>{token.prefix}</code> · scopes{' '}
                              {token.scopes.join(', ')}
                            </p>
                            <p className="muted small">
                              Created {when(token.createdAt)} · Expires{' '}
                              {token.expiresAt
                                ? when(token.expiresAt)
                                : 'Never'}{' '}
                              · Last used{' '}
                              {token.lastUsedAt
                                ? when(token.lastUsedAt)
                                : 'Never'}
                              {token.revokedAt
                                ? ` · Revoked ${when(token.revokedAt)}`
                                : ''}
                            </p>
                          </div>
                        </li>
                      ))}
                    </ul>
                  )}

                  {selectedAgentLinked ? (
                    <div className="notice notice-warning" role="status">
                      <strong className="notice-title">Managed by agent</strong>
                      <p>
                        This service identity belongs to agent{' '}
                        <code>{selected.agentId}</code>. Manage its roles, token
                        and status in the Agents section; the controls here are
                        read-only.
                      </p>
                      <p>
                        <Link
                          to="/organizations#agents"
                          onClick={openAgentsSection}
                        >
                          Open the Agents section
                        </Link>
                      </p>
                    </div>
                  ) : canManage && !selectedActive ? (
                    <p className="muted">
                      Revoked service identities cannot be changed.
                    </p>
                  ) : selectedEditable ? (
                    <>
                      <ServiceIdentityEditor
                        key={`${organizationId}:${selected.serviceIdentityId}`}
                        identity={selected}
                        busy={busy}
                        syncVersion={editorSync}
                        onError={setActionError}
                        onSaveProfile={(name, description) =>
                          saveIdentity(selected, name, description)
                        }
                        onSaveRoles={(roles) => saveRoles(selected, roles)}
                        onRotate={() => rotateToken(selected)}
                        onRevoke={() => setRevokeTarget(selected)}
                      />

                      <ServiceIdentityProjectRoles
                        key={`project-roles:${organizationId}:${selected.serviceIdentityId}`}
                        organizationId={organizationId}
                        identityId={selected.serviceIdentityId}
                        busy={busy}
                        mutate={mutate}
                        onError={setActionError}
                      />
                    </>
                  ) : null}
                </div>
              )}

              {canManage && (
                <ServiceIdentityCreateForm
                  key={organizationId}
                  busy={busy === 'create'}
                  onError={setActionError}
                  onCreate={createIdentity}
                />
              )}

              <ConfirmDialog
                open={revokeTarget !== null}
                title="Revoke this service identity?"
                confirmLabel="Yes, revoke service identity"
                busyLabel="Revoking…"
                danger
                busy={busy === `revoke:${revokeTarget?.serviceIdentityId}`}
                onConfirm={() => void revokeIdentity()}
                onCancel={() => setRevokeTarget(null)}
              >
                Revoking this service identity also revokes all of its tokens
                immediately. This cannot be undone; the identity record stays
                for audit. Agent-linked identities must be revoked from the
                Agents section.
              </ConfirmDialog>
            </>
          )}
        </>
      )}
    </section>
  );
}

export default ServiceIdentitiesCard;
