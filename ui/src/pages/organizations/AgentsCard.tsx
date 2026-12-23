import { useEffect, useRef, useState } from 'react';
import {
  ApiError,
  api,
  type Agent,
  type Organization,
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
import { permissionRequiredText } from '../../lib/permissions';
import { AgentCreateForm } from './AgentCreateForm';
import { AgentDetails } from './AgentDetails';
import { OneTimeTokenPanel } from './OneTimeTokenPanel';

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
    const focusAgents = () => {
      if (window.location.hash !== '#agents') {
        return;
      }
      document.getElementById('agents')?.scrollIntoView({ block: 'start' });
      document.getElementById('agents-heading')?.focus({ preventScroll: true });
    };
    focusAgents();
    window.addEventListener('hashchange', focusAgents);
    return () => window.removeEventListener('hashchange', focusAgents);
  }, []);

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
      id="agents"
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
            <OneTimeTokenPanel
              details={{
                entityLabel: 'Agent',
                entityValue: issuedToken.agentName,
                token: issuedToken.token,
                prefix: issuedToken.prefix,
                scopes: issuedToken.scopes,
                expiresAt: issuedToken.expiresAt,
                hint: 'Dismissing this notice removes the full token from the page. It cannot be shown again.',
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
                <AgentDetails
                  selectedAgent={selectedAgent}
                  organization={organization}
                  canManage={canManage}
                  busy={busy}
                  editName={editName}
                  editDescription={editDescription}
                  editInstructions={editInstructions}
                  editRoles={editRoles}
                  onEditNameChange={setEditName}
                  onEditDescriptionChange={setEditDescription}
                  onEditInstructionsChange={setEditInstructions}
                  onEditRolesChange={setEditRoles}
                  onSave={saveAgent}
                  onRotateToken={rotateToken}
                  onChangeStatus={changeStatus}
                  onRevoke={setRevokeTarget}
                />
              )}
            </>
          )}

          {canManage && (
            <AgentCreateForm
              createName={createName}
              createDescription={createDescription}
              createInstructions={createInstructions}
              createRoles={createRoles}
              busy={busy}
              onCreateNameChange={setCreateName}
              onCreateDescriptionChange={setCreateDescription}
              onCreateInstructionsChange={setCreateInstructions}
              onCreateRolesChange={setCreateRoles}
              onSubmit={createAgent}
            />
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
