import { request } from './http';
import type {
  Agent,
  AgentCreateRequest,
  AgentCreated,
  AgentRevision,
  AgentRotateRequest,
  AgentTokenRotated,
  AgentUpdateRequest,
} from './types';

const agentsPath = (organizationId: string) =>
  `/api/organizations/${encodeURIComponent(organizationId)}/agents`;

const agentPath = (organizationId: string, agentId: string) =>
  `${agentsPath(organizationId)}/${encodeURIComponent(agentId)}`;

export const agentsApi = {
  agents: (organizationId: string) =>
    request<Agent[]>(agentsPath(organizationId)),

  agent: (organizationId: string, agentId: string) =>
    request<Agent>(agentPath(organizationId, agentId)),

  createAgent: (organizationId: string, body: AgentCreateRequest) =>
    request<AgentCreated>(agentsPath(organizationId), {
      method: 'POST',
      body: JSON.stringify(body),
    }),

  updateAgent: (
    organizationId: string,
    agentId: string,
    body: AgentUpdateRequest,
  ) =>
    request<Agent>(agentPath(organizationId, agentId), {
      method: 'PATCH',
      body: JSON.stringify(body),
    }),

  rotateAgentToken: (
    organizationId: string,
    agentId: string,
    body: AgentRotateRequest = {},
  ) =>
    request<AgentTokenRotated>(`${agentPath(organizationId, agentId)}/rotate`, {
      method: 'POST',
      body: JSON.stringify(body),
    }),

  disableAgent: (organizationId: string, agentId: string) =>
    request<Agent>(`${agentPath(organizationId, agentId)}/disable`, {
      method: 'POST',
    }),

  enableAgent: (organizationId: string, agentId: string) =>
    request<Agent>(`${agentPath(organizationId, agentId)}/enable`, {
      method: 'POST',
    }),

  revokeAgent: (organizationId: string, agentId: string) =>
    request<Agent>(`${agentPath(organizationId, agentId)}/revoke`, {
      method: 'POST',
    }),

  agentRevision: (
    organizationId: string,
    agentId: string,
    revision: number,
  ) =>
    request<AgentRevision>(
      `${agentPath(organizationId, agentId)}/revisions/${revision}`,
    ),
};
