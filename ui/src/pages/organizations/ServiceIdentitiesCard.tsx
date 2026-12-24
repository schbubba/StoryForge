import { Link } from 'react-router-dom';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import {
  EmptyState,
  ErrorNotice,
  LoadingState,
  PermissionDenied,
} from '../../components/Feedback';
import { OneTimeTokenPanel } from './OneTimeTokenPanel';
import { ServiceIdentityCreateForm } from './ServiceIdentityCreateForm';
import { ServiceIdentityDetails } from './ServiceIdentityDetails';
import {
  isAgentLinked,
  useServiceIdentities,
} from './useServiceIdentities';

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
  const {
    identities,
    selected,
    selectedAgentLinked,
    selectedActive,
    selectedEditable,
    loading,
    loadError,
    actionError,
    setActionError,
    notice,
    busy,
    issuedToken,
    setIssuedToken,
    revokeTarget,
    setRevokeTarget,
    editorSync,
    mutate,
    selectIdentity,
    createIdentity,
    saveIdentity,
    saveRoles,
    rotateToken,
    revokeIdentity,
  } = useServiceIdentities({
    organizationId,
    canRead,
    canManage,
    onChanged,
  });

  const openAgentsSection = () => {
    window.setTimeout(() => {
      document.getElementById('agents')?.scrollIntoView({ block: 'start' });
      document.getElementById('agents-heading')?.focus({ preventScroll: true });
    }, 0);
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
                        {identity.serviceIdentityId !== selected?.serviceIdentityId && (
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
                <ServiceIdentityDetails
                  organizationId={organizationId}
                  identity={selected}
                  selectedAgentLinked={selectedAgentLinked}
                  selectedActive={selectedActive}
                  selectedEditable={selectedEditable}
                  canManage={canManage}
                  busy={busy}
                  editorSync={editorSync}
                  mutate={mutate}
                  onError={setActionError}
                  onSaveProfile={(name, description) =>
                    saveIdentity(selected, name, description)
                  }
                  onSaveRoles={(roles) => saveRoles(selected, roles)}
                  onRotate={() => rotateToken(selected)}
                  onRevoke={() => setRevokeTarget(selected)}
                  onOpenAgentsSection={openAgentsSection}
                />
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
