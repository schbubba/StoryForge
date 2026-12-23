import type { FormEvent } from 'react';
import type { Agent, Organization } from '../../api/client';
import { BusyButton, PermissionDenied } from '../../components/Feedback';
import { when } from '../../lib/format';
import { permissionRequiredText } from '../../lib/permissions';
import { RoleSelector } from './RoleSelector';

interface AgentDetailsProps {
  selectedAgent: Agent;
  organization: Organization;
  canManage: boolean;
  busy: string | null;
  editName: string;
  editDescription: string;
  editInstructions: string;
  editRoles: string[];
  onEditNameChange: (value: string) => void;
  onEditDescriptionChange: (value: string) => void;
  onEditInstructionsChange: (value: string) => void;
  onEditRolesChange: (roles: string[]) => void;
  onSave: (event: FormEvent) => void;
  onRotateToken: (agent: Agent) => void;
  onChangeStatus: (agent: Agent, action: 'disable' | 'enable') => void;
  onRevoke: (agent: Agent) => void;
}

export function AgentDetails({
  selectedAgent,
  organization,
  canManage,
  busy,
  editName,
  editDescription,
  editInstructions,
  editRoles,
  onEditNameChange,
  onEditDescriptionChange,
  onEditInstructionsChange,
  onEditRolesChange,
  onSave,
  onRotateToken,
  onChangeStatus,
  onRevoke,
}: AgentDetailsProps) {
  return (
    <div className="agent-details">
      <h3>Agent details</h3>
      <dl className="facts">
        <dt>Agent ID</dt>
        <dd>
          <code>{selectedAgent.agentId}</code>
        </dd>
        <dt>Status</dt>
        <dd>{selectedAgent.status}</dd>
        <dt>Description</dt>
        <dd>{selectedAgent.description || '—'}</dd>
        <dt>Service identity</dt>
        <dd>
          <code>{selectedAgent.serviceIdentityId}</code>
        </dd>
        <dt>Organization roles</dt>
        <dd>
          {selectedAgent.organizationRoles.length > 0
            ? selectedAgent.organizationRoles.join(', ')
            : 'None'}
        </dd>
        <dt>Project roles</dt>
        <dd>
          {selectedAgent.projectRoles.length > 0 ? (
            <ul className="list">
              {selectedAgent.projectRoles.map((projectRole) => (
                <li key={projectRole.projectId}>
                  <code>{projectRole.projectId}</code>:{' '}
                  {projectRole.roles.join(', ')}
                </li>
              ))}
            </ul>
          ) : (
            'None'
          )}
        </dd>
        <dt>Current revision</dt>
        <dd>{selectedAgent.currentInstructionRevision}</dd>
        <dt>Instructions SHA-256</dt>
        <dd>
          <code>{selectedAgent.instructionsSha256}</code>
        </dd>
        <dt>Created</dt>
        <dd>{when(selectedAgent.createdAt)}</dd>
        <dt>Updated</dt>
        <dd>{when(selectedAgent.updatedAt)}</dd>
      </dl>

      <h4>Current instructions</h4>
      <pre className="agent-instructions">{selectedAgent.instructions}</pre>

      <h4>Token scopes and metadata</h4>
      {selectedAgent.tokens.length === 0 ? (
        <p className="muted">No tokens issued.</p>
      ) : (
        <ul className="list" aria-label="Agent tokens">
          {selectedAgent.tokens.map((token) => (
            <li key={token.tokenId} className="list-item">
              <div>
                <strong>{token.name}</strong>
                <p className="muted">
                  Prefix <code>{token.prefix}</code> — scopes{' '}
                  {token.scopes.join(', ')}
                </p>
                <p className="muted small">
                  Created {when(token.createdAt)} ·{' '}
                  {token.expiresAt
                    ? `Expires ${when(token.expiresAt)}`
                    : 'Never expires'}{' '}
                  ·{' '}
                  {token.lastUsedAt
                    ? `Last used ${when(token.lastUsedAt)}`
                    : 'Never used'}{' '}
                  ·{' '}
                  {token.revokedAt
                    ? `Revoked ${when(token.revokedAt)}`
                    : 'Active'}
                </p>
              </div>
            </li>
          ))}
        </ul>
      )}

      {canManage && selectedAgent.status !== 'revoked' && (
        <form noValidate onSubmit={onSave}>
          <h4>Update agent</h4>
          <label className="field">
            <span>Agent name</span>
            <input
              required
              maxLength={120}
              value={editName}
              onChange={(event) => onEditNameChange(event.target.value)}
            />
          </label>
          <label className="field">
            <span>Agent description</span>
            <textarea
              rows={2}
              maxLength={500}
              value={editDescription}
              onChange={(event) => onEditDescriptionChange(event.target.value)}
            />
          </label>
          <label className="field">
            <span>Agent instructions</span>
            <textarea
              rows={6}
              value={editInstructions}
              onChange={(event) =>
                onEditInstructionsChange(event.target.value)
              }
            />
          </label>
          <RoleSelector
            legend="Agent organization roles"
            roles={editRoles}
            onChange={onEditRolesChange}
          />
          <BusyButton
            type="submit"
            className="primary"
            busy={busy === `update:${selectedAgent.agentId}`}
            busyLabel="Saving…"
          >
            Save agent
          </BusyButton>
        </form>
      )}

      {canManage && (
        <div className="actions">
          {selectedAgent.status === 'active' && (
            <BusyButton
              busy={busy === `rotate:${selectedAgent.agentId}`}
              busyLabel="Rotating…"
              onClick={() => onRotateToken(selectedAgent)}
            >
              Rotate token
            </BusyButton>
          )}
          {selectedAgent.status === 'active' && (
            <BusyButton
              busy={busy === `disable:${selectedAgent.agentId}`}
              busyLabel="Disabling…"
              onClick={() => onChangeStatus(selectedAgent, 'disable')}
            >
              Disable agent
            </BusyButton>
          )}
          {selectedAgent.status === 'disabled' && (
            <BusyButton
              busy={busy === `enable:${selectedAgent.agentId}`}
              busyLabel="Enabling…"
              onClick={() => onChangeStatus(selectedAgent, 'enable')}
            >
              Enable agent
            </BusyButton>
          )}
          {selectedAgent.status !== 'revoked' && (
            <BusyButton
              className="danger"
              busy={busy === `revoke:${selectedAgent.agentId}`}
              busyLabel="Revoking…"
              onClick={() => onRevoke(selectedAgent)}
            >
              Revoke agent
            </BusyButton>
          )}
        </div>
      )}
      {!canManage && (
        <PermissionDenied>
          {permissionRequiredText(
            'Managing agents',
            'organization.agents.manage',
            organization.permissions,
          ) ?? 'You cannot manage the agents of this organization.'}
        </PermissionDenied>
      )}
    </div>
  );
}
