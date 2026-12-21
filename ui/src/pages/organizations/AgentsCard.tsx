import { useEffect, useRef, useState } from 'react';
import {
  ApiError,
  api,
  type Agent,
  type Organization,
} from '../../api/client';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import {
  BusyButton,
  EmptyState,
  ErrorNotice,
  LoadingState,
  PermissionDenied,
  errorState,
  messageError,
  type ErrorState,
} from '../../components/Feedback';
import { when } from '../../lib/format';
import { permissionRequiredText } from '../../lib/permissions';
import { RoleSelector } from './RoleSelector';

type IssuedToken = {
  agentName: string;
  token: string;
  prefix: string;
  scopes: string[];
  expiresAt: string | null;
};

export function AgentsCard({
  organization,
  canRead,
  canManage,
}: {
  organization: Organization;
  canRead: boolean;
  canManage: boolean;
}) {
  const [agents, setAgents] = useState<Agent[]>([]);
  const [selectedAgentId, setSelectedAgentId] = useState<string | null>(null);
  const [loading, setLoading] = useState(canRead);
  const [loadError, setLoadError] = useState<ErrorState | null>(null);
  const [actionError, setActionError] = useState<ErrorState | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [busy, setBusy] = useState<string | null>(null);
  const [refresh, setRefresh] = useState(0);
  const [issuedToken, setIssuedToken] = useState<IssuedToken | null>(null);
  const [revokeTarget, setRevokeTarget] = useState<Agent | null>(null);
  const [createName, setCreateName] = useState('');
  const [createDescription, setCreateDescription] = useState('');
  const [createInstructions, setCreateInstructions] = useState('');
  const [createRoles, setCreateRoles] = useState<string[]>([]);
  const [editName, setEditName] = useState('');
  const [editDescription, setEditDescription] = useState('');
  const [editInstructions, setEditInstructions] = useState('');
  const [editRoles, setEditRoles] = useState<string[]>([]);
  const alive = useRef(true);

  useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
    };
  }, []);

  useEffect(() => {
    setAgents([]);
    setSelectedAgentId(null);
    setIssuedToken(null);
    setLoadError(null);
    setActionError(null);
    setNotice(null);
    setRevokeTarget(null);
    setCreateName('');
    setCreateDescription('');
    setCreateInstructions('');
    setCreateRoles([]);
  }, [organization.organizationId]);

  useEffect(() => {
    if (!canRead) {
      setAgents([]);
      setLoading(false);
      return undefined;
    }
    let active = true;
    setLoading(true);
    setLoadError(null);
    api
      .agents(organization.organizationId)
      .then((list) => {
        if (!active || !alive.current) {
          return;
        }
        setAgents(list);
        setSelectedAgentId((current) =>
          current && list.some((agent) => agent.agentId === current)
            ? current
            : (list[0]?.agentId ?? null),
        );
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
  }, [organization.organizationId, canRead, refresh]);

  const selectedAgent =
    agents.find((agent) => agent.agentId === selectedAgentId) ?? null;

  useEffect(() => {
    if (selectedAgent === null) {
      setEditName('');
      setEditDescription('');
      setEditInstructions('');
      setEditRoles([]);
      return;
    }
    setEditName(selectedAgent.name);
    setEditDescription(selectedAgent.description ?? '');
    setEditInstructions(selectedAgent.instructions);
    setEditRoles([...selectedAgent.organizationRoles]);
  }, [selectedAgent]);

  const replaceAgent = (next: Agent) => {
    setAgents((list) =>
      list.map((agent) => (agent.agentId === next.agentId ? next : agent)),
    );
  };

  const mutate = async (
    key: string,
    action: () => Promise<void>,
    successMessage?: string,
  ) => {
    if (busy !== null) {
      return;
    }
    setBusy(key);
    setActionError(null);
    setNotice(null);
    try {
      await action();
      if (alive.current && successMessage) {
        setNotice(successMessage);
      }
    } catch (cause) {
      if (alive.current) {
        setActionError(errorState(cause));
        // A refused state change can mean another session changed the agent;
        // reload it so the available actions match the stored state.
        if (
          cause instanceof ApiError &&
          (cause.status === 403 || cause.status === 409)
        ) {
          setRefresh((value) => value + 1);
        }
      }
    } finally {
      if (alive.current) {
        setBusy(null);
      }
    }
  };

  const selectAgent = (agentId: string) => {
    setSelectedAgentId(agentId);
    setIssuedToken(null);
    setNotice(null);
    setActionError(null);
  };

  const createAgent = (event: React.FormEvent) => {
    event.preventDefault();
    if (busy !== null) {
      return;
    }
    const name = createName.trim();
    if (!name) {
      setActionError(messageError('An agent name is required.'));
      return;
    }
    if (!createInstructions.trim()) {
      setActionError(messageError('Agent instructions are required.'));
      return;
    }
    void mutate(
      'create',
      async () => {
        const created = await api.createAgent(organization.organizationId, {
          name,
          description: createDescription.trim(),
          instructions: createInstructions,
          roles: createRoles,
        });
        if (!alive.current) {
          return;
        }
        setAgents((list) => [...list, created.agent]);
        setSelectedAgentId(created.agent.agentId);
        setIssuedToken({
          agentName: created.agent.name,
          token: created.token.token,
          prefix: created.token.tokenPrefix,
          scopes: created.token.scopes,
          expiresAt: created.token.expiresAt ?? null,
        });
        setCreateName('');
        setCreateDescription('');
        setCreateInstructions('');
        setCreateRoles([]);
      },
      'Agent created.',
    );
  };

  const saveAgent = (event: React.FormEvent) => {
    event.preventDefault();
    if (selectedAgent === null || busy !== null) {
      return;
    }
    const name = editName.trim();
    if (!name) {
      setActionError(messageError('An agent name is required.'));
      return;
    }
    if (!editInstructions.trim()) {
      setActionError(messageError('Agent instructions are required.'));
      return;
    }
    void mutate(
      `update:${selectedAgent.agentId}`,
      async () => {
        const updated = await api.updateAgent(
          organization.organizationId,
          selectedAgent.agentId,
          {
            name,
            description: editDescription.trim(),
            instructions: editInstructions,
            roles: editRoles,
          },
        );
        if (alive.current) {
          replaceAgent(updated);
        }
      },
      'Agent saved.',
    );
  };

  const rotateToken = (agent: Agent) => {
    void mutate(
      `rotate:${agent.agentId}`,
      async () => {
        const rotated = await api.rotateAgentToken(
          organization.organizationId,
          agent.agentId,
          {},
        );
        if (!alive.current) {
          return;
        }
        setIssuedToken({
          agentName: agent.name,
          token: rotated.token.token,
          prefix: rotated.token.tokenPrefix,
          scopes: rotated.token.scopes,
          expiresAt: rotated.token.expiresAt ?? null,
        });
        setRefresh((value) => value + 1);
      },
      'Agent token rotated.',
    );
  };

  const changeStatus = (agent: Agent, action: 'disable' | 'enable') => {
    void mutate(
      `${action}:${agent.agentId}`,
      async () => {
        const updated =
          action === 'disable'
            ? await api.disableAgent(
                organization.organizationId,
                agent.agentId,
              )
            : await api.enableAgent(
                organization.organizationId,
                agent.agentId,
              );
        if (alive.current) {
          replaceAgent(updated);
        }
      },
      action === 'disable' ? 'Agent disabled.' : 'Agent enabled.',
    );
  };

  const revokeAgent = async () => {
    const agent = revokeTarget;
    if (agent === null) {
      return;
    }
    await mutate(
      `revoke:${agent.agentId}`,
      async () => {
        const updated = await api.revokeAgent(
          organization.organizationId,
          agent.agentId,
        );
        if (alive.current) {
          replaceAgent(updated);
        }
      },
      'Agent revoked.',
    );
    if (alive.current) {
      setRevokeTarget(null);
    }
  };

  return (
    <section
      className="card"
      aria-labelledby="agents-heading"
      aria-busy={loading || undefined}
    >
      <h2 id="agents-heading" tabIndex={-1}>
        Agents
      </h2>
      {!canRead ? (
        <PermissionDenied>
          {permissionRequiredText(
            'Reading agents',
            'organization.agents.read',
            organization.permissions,
          ) ?? 'You cannot read the agents of this organization.'}
        </PermissionDenied>
      ) : (
        <>
          <p className="muted">
            Agents start workflow runs under a linked service identity. Tokens
            are shown once, when created or rotated.
          </p>
          {issuedToken !== null && (
            <div className="one-time-token" role="status">
              <strong>Copy this token now. It is shown once.</strong>
              <p className="muted small">
                Dismissing this notice removes the full token from the page. It
                cannot be shown again.
              </p>
              <code className="secret-value">{issuedToken.token}</code>
              <dl className="facts">
                <dt>Agent</dt>
                <dd>{issuedToken.agentName}</dd>
                <dt>Prefix</dt>
                <dd>
                  <code>{issuedToken.prefix}</code>
                </dd>
                <dt>Scopes</dt>
                <dd>{issuedToken.scopes.join(', ')}</dd>
                <dt>Expires</dt>
                <dd>
                  {issuedToken.expiresAt ? when(issuedToken.expiresAt) : 'Never'}
                </dd>
              </dl>
              <div className="actions">
                <BusyButton onClick={() => setIssuedToken(null)}>
                  Dismiss token
                </BusyButton>
              </div>
            </div>
          )}
          {actionError !== null && <ErrorNotice error={actionError} />}
          {notice !== null && (
            <p className="notice notice-success" role="status">
              {notice}
            </p>
          )}
          {loadError !== null && <ErrorNotice error={loadError} />}
          {loading && agents.length === 0 ? (
            <LoadingState label="Loading agents…" />
          ) : (
            <>
              {agents.length === 0 ? (
                <EmptyState>No agents were found.</EmptyState>
              ) : (
                <ul className="list" aria-label="Agents">
                  {agents.map((agent) => (
                    <li key={agent.agentId} className="list-item">
                      <div>
                        <strong>{agent.name}</strong>
                        <p className="muted">
                          {agent.description || 'No description.'}
                        </p>
                        <p className="muted small">
                          Status:{' '}
                          <span className={`tag state-${agent.status}`}>
                            {agent.status}
                          </span>
                        </p>
                      </div>
                      {agent.agentId !== selectedAgentId && (
                        <div className="actions">
                          <button
                            type="button"
                            aria-label={`Select agent ${agent.name}`}
                            onClick={() => selectAgent(agent.agentId)}
                          >
                            Select
                          </button>
                        </div>
                      )}
                    </li>
                  ))}
                </ul>
              )}

              {selectedAgent !== null && (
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
                  <pre className="agent-instructions">
                    {selectedAgent.instructions}
                  </pre>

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
                    <form noValidate onSubmit={saveAgent}>
                      <h4>Update agent</h4>
                      <label className="field">
                        <span>Agent name</span>
                        <input
                          required
                          maxLength={120}
                          value={editName}
                          onChange={(event) => setEditName(event.target.value)}
                        />
                      </label>
                      <label className="field">
                        <span>Agent description</span>
                        <textarea
                          rows={2}
                          maxLength={500}
                          value={editDescription}
                          onChange={(event) =>
                            setEditDescription(event.target.value)
                          }
                        />
                      </label>
                      <label className="field">
                        <span>Agent instructions</span>
                        <textarea
                          rows={6}
                          value={editInstructions}
                          onChange={(event) =>
                            setEditInstructions(event.target.value)
                          }
                        />
                      </label>
                      <RoleSelector
                        legend="Agent organization roles"
                        roles={editRoles}
                        onChange={setEditRoles}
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
                          onClick={() => rotateToken(selectedAgent)}
                        >
                          Rotate token
                        </BusyButton>
                      )}
                      {selectedAgent.status === 'active' && (
                        <BusyButton
                          busy={busy === `disable:${selectedAgent.agentId}`}
                          busyLabel="Disabling…"
                          onClick={() =>
                            changeStatus(selectedAgent, 'disable')
                          }
                        >
                          Disable agent
                        </BusyButton>
                      )}
                      {selectedAgent.status === 'disabled' && (
                        <BusyButton
                          busy={busy === `enable:${selectedAgent.agentId}`}
                          busyLabel="Enabling…"
                          onClick={() => changeStatus(selectedAgent, 'enable')}
                        >
                          Enable agent
                        </BusyButton>
                      )}
                      {selectedAgent.status !== 'revoked' && (
                        <BusyButton
                          className="danger"
                          busy={busy === `revoke:${selectedAgent.agentId}`}
                          busyLabel="Revoking…"
                          onClick={() => setRevokeTarget(selectedAgent)}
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
              )}
            </>
          )}

          {canManage && (
            <form noValidate onSubmit={createAgent}>
              <h3>Create agent</h3>
              <label className="field">
                <span>New agent name</span>
                <input
                  required
                  maxLength={120}
                  value={createName}
                  onChange={(event) => setCreateName(event.target.value)}
                />
              </label>
              <label className="field">
                <span>New agent description</span>
                <textarea
                  rows={2}
                  maxLength={500}
                  value={createDescription}
                  onChange={(event) => setCreateDescription(event.target.value)}
                />
              </label>
              <label className="field">
                <span>New agent instructions</span>
                <textarea
                  rows={6}
                  value={createInstructions}
                  onChange={(event) =>
                    setCreateInstructions(event.target.value)
                  }
                />
              </label>
              <RoleSelector
                legend="New agent organization roles"
                roles={createRoles}
                onChange={setCreateRoles}
              />
              <BusyButton
                type="submit"
                className="primary"
                busy={busy === 'create'}
                busyLabel="Creating…"
              >
                Create agent
              </BusyButton>
            </form>
          )}

          <ConfirmDialog
            open={revokeTarget !== null}
            title="Revoke this agent?"
            confirmLabel="Yes, revoke agent"
            busyLabel="Revoking…"
            danger
            busy={busy === `revoke:${revokeTarget?.agentId}`}
            onConfirm={() => void revokeAgent()}
            onCancel={() => setRevokeTarget(null)}
          >
            Revoking is permanent. The agent cannot be enabled again. Its
            profile, instruction revisions and run history stay for audit.
          </ConfirmDialog>
        </>
      )}
    </section>
  );
}
