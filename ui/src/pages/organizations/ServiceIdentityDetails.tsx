import { Link } from 'react-router-dom';
import type { ServiceIdentity } from '../../api/client';
import type { ErrorState } from '../../components/Feedback';
import { when } from '../../lib/format';
import { ServiceIdentityEditor } from './ServiceIdentityEditor';
import { ServiceIdentityProjectRoles } from './ServiceIdentityProjectRoles';

export function ServiceIdentityDetails({
  organizationId,
  identity,
  selectedAgentLinked,
  selectedActive,
  selectedEditable,
  canManage,
  busy,
  editorSync,
  mutate,
  onError,
  onSaveProfile,
  onSaveRoles,
  onRotate,
  onRevoke,
  onOpenAgentsSection,
}: {
  organizationId: string;
  identity: ServiceIdentity;
  selectedAgentLinked: boolean;
  selectedActive: boolean;
  selectedEditable: boolean;
  canManage: boolean;
  busy: string | null;
  editorSync: number;
  mutate: (
    key: string,
    action: () => Promise<void>,
    successMessage?: string,
  ) => Promise<boolean>;
  onError: (error: ErrorState) => void;
  onSaveProfile: (name: string, description: string) => void;
  onSaveRoles: (roles: string[]) => void;
  onRotate: () => void;
  onRevoke: () => void;
  onOpenAgentsSection: () => void;
}) {
  return (
    <div className="agent-details">
      <h3>{identity.name} details</h3>
      <dl className="facts">
        <dt>Service identity ID</dt>
        <dd>
          <code>{identity.serviceIdentityId}</code>
        </dd>
        <dt>Status</dt>
        <dd>
          <span className={`tag state-${identity.status}`}>
            {identity.status}
          </span>
        </dd>
        <dt>Organization roles</dt>
        <dd>{identity.roles.join(', ') || 'None'}</dd>
        {identity.agentId && (
          <>
            <dt>Linked agent</dt>
            <dd>
              <code>{identity.agentId}</code>
            </dd>
          </>
        )}
      </dl>

      <h3>Tokens</h3>
      {identity.tokens.length === 0 ? (
        <p className="muted">No tokens.</p>
      ) : (
        <ul className="list" aria-label={`Tokens for ${identity.name}`}>
          {identity.tokens.map((token) => (
            <li key={token.tokenId} className="list-item">
              <div>
                <strong>{token.name}</strong>
                <p className="muted small">
                  <code>{token.prefix}</code> · scopes{' '}
                  {token.scopes.join(', ')}
                </p>
                <p className="muted small">
                  Created {when(token.createdAt)} · Expires{' '}
                  {token.expiresAt ? when(token.expiresAt) : 'Never'}{' '}
                  · Last used{' '}
                  {token.lastUsedAt ? when(token.lastUsedAt) : 'Never'}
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
            <code>{identity.agentId}</code>. Manage its roles, token and status
            in the Agents section; the controls here are read-only.
          </p>
          <p>
            <Link to="/organizations#agents" onClick={onOpenAgentsSection}>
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
            key={`${organizationId}:${identity.serviceIdentityId}`}
            identity={identity}
            busy={busy}
            syncVersion={editorSync}
            onError={onError}
            onSaveProfile={onSaveProfile}
            onSaveRoles={onSaveRoles}
            onRotate={onRotate}
            onRevoke={onRevoke}
          />

          <ServiceIdentityProjectRoles
            key={`project-roles:${organizationId}:${identity.serviceIdentityId}`}
            organizationId={organizationId}
            identityId={identity.serviceIdentityId}
            busy={busy}
            mutate={mutate}
            onError={onError}
          />
        </>
      ) : null}
    </div>
  );
}
