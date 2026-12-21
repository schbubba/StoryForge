import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { Agent, Organization } from '../../api/client';
import { reply } from '../../test/reply';
import { AgentsCard } from './AgentsCard';

const timestamp = '2026-12-19T00:00:00Z';
const sha = 'b'.repeat(64);

const organization: Organization = {
  organizationId: 'org_local',
  name: 'Local organization',
  description: null,
  ownerUserId: 'u_owner',
  status: 'active',
  isActive: true,
  roles: ['owner'],
  permissions: [
    'organization.read',
    'organization.agents.read',
    'organization.agents.manage',
  ],
  createdAt: timestamp,
  updatedAt: timestamp,
};

function agent(overrides: Partial<Agent> = {}): Agent {
  return {
    agentId: 'agent_ceo',
    organizationId: 'org_local',
    serviceIdentityId: 'svc_ceo',
    name: 'CEO',
    description: 'Runs the company',
    status: 'active',
    createdByUserId: 'u_owner',
    createdAt: timestamp,
    updatedAt: timestamp,
    organizationRoles: ['contributor'],
    projectRoles: [{ projectId: 'proj_a', roles: ['contributor'] }],
    instructions: '# CEO rules',
    currentInstructionRevision: 2,
    instructionsSha256: sha,
    tokens: [
      {
        tokenId: 'tok_1',
        name: 'default',
        prefix: 'sf_agt_ab12',
        scopes: ['read', 'agent'],
        createdAt: timestamp,
        expiresAt: '2027-03-19T00:00:00Z',
        lastUsedAt: null,
        revokedAt: null,
      },
    ],
    ...overrides,
  };
}

afterEach(() => vi.unstubAllGlobals());

describe('AgentsCard', () => {
  it('lists agents and shows details, permissions and token metadata without actions for read-only users', async () => {
    const fetchMock = vi.fn().mockResolvedValue(reply([agent()]));
    vi.stubGlobal('fetch', fetchMock);

    render(
      <AgentsCard
        organization={{
          ...organization,
          permissions: ['organization.read', 'organization.agents.read'],
        }}
        canRead
        canManage={false}
      />,
    );

    const list = await screen.findByRole('list', { name: 'Agents' });
    expect(within(list).getByText('CEO')).toBeInTheDocument();
    expect(within(list).getByText('Runs the company')).toBeInTheDocument();
    expect(within(list).getByText('active')).toBeInTheDocument();

    const details = screen.getByRole('heading', {
      name: 'Agent details',
    }).parentElement!;
    expect(within(details).getByText('agent_ceo')).toBeInTheDocument();
    expect(within(details).getByText('svc_ceo')).toBeInTheDocument();
    expect(within(details).getByText('proj_a')).toBeInTheDocument();
    expect(within(details).getByText('# CEO rules')).toBeInTheDocument();
    expect(within(details).getByText('2')).toBeInTheDocument();
    expect(within(details).getByText(sha)).toBeInTheDocument();
    expect(within(details).getByText('sf_agt_ab12')).toBeInTheDocument();
    expect(within(details).getByText(/scopes read, agent/)).toBeInTheDocument();
    expect(within(details).getByText('default')).toBeInTheDocument();
    expect(
      screen.getByText(
        'Managing agents needs the organization.agents.manage permission.',
      ),
    ).toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Create agent' }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Save agent' }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Rotate token' }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Disable agent' }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Enable agent' }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Revoke agent' }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: /delete/i }),
    ).not.toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/organizations/org_local/agents',
      expect.anything(),
    );
  });

  it('shows a created and rotated token once, then keeps only the prefix and metadata', async () => {
    const user = userEvent.setup();
    const createdAgent = agent({
      agentId: 'agent_new',
      serviceIdentityId: 'svc_new',
      name: 'Research agent',
      description: 'Finds sources',
      organizationRoles: ['manager'],
      projectRoles: [],
      instructions: 'Be careful.',
      currentInstructionRevision: 1,
      instructionsSha256: 'd'.repeat(64),
      tokens: [
        {
          tokenId: 'tok_new',
          name: 'default',
          prefix: 'sf_agt_new',
          scopes: ['read', 'agent'],
          createdAt: timestamp,
          expiresAt: '2027-03-19T00:00:00Z',
          lastUsedAt: null,
          revokedAt: null,
        },
      ],
    });
    const rotatedAgent = agent({
      ...createdAgent,
      updatedAt: '2026-12-19T00:05:00Z',
      tokens: [
        {
          tokenId: 'tok_rot',
          name: 'default',
          prefix: 'sf_agt_rot',
          scopes: ['read', 'agent'],
          createdAt: '2026-12-19T00:05:00Z',
          expiresAt: '2027-06-19T00:00:00Z',
          lastUsedAt: null,
          revokedAt: null,
        },
      ],
    });
    let currentAgents: Agent[] = [];
    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        const method = init?.method ?? 'GET';
        if (
          url === '/api/organizations/org_local/agents' &&
          method === 'GET'
        ) {
          return Promise.resolve(reply(currentAgents));
        }
        if (
          url === '/api/organizations/org_local/agents' &&
          method === 'POST'
        ) {
          currentAgents = [createdAgent];
          return Promise.resolve(
            reply(
              {
                agent: createdAgent,
                token: {
                  tokenId: 'tok_new',
                  tokenPrefix: 'sf_agt_new',
                  token: 'sf_agt_secret_value',
                  scopes: ['read', 'agent'],
                  expiresAt: '2027-03-19T00:00:00Z',
                },
              },
              201,
            ),
          );
        }
        if (
          url === '/api/organizations/org_local/agents/agent_new/rotate' &&
          method === 'POST'
        ) {
          currentAgents = [rotatedAgent];
          return Promise.resolve(
            reply({
              agentId: 'agent_new',
              serviceIdentityId: 'svc_new',
              token: {
                tokenId: 'tok_rot',
                tokenPrefix: 'sf_agt_rot',
                token: 'sf_agt_rotated_secret',
                scopes: ['read', 'agent'],
                expiresAt: '2027-06-19T00:00:00Z',
              },
            }),
          );
        }
        return Promise.resolve(reply({ error: 'not found' }, 404));
      },
    );
    vi.stubGlobal('fetch', fetchMock);

    render(
      <AgentsCard organization={organization} canRead canManage />,
    );

    expect(await screen.findByText('No agents were found.')).toBeInTheDocument();
    await user.type(screen.getByLabelText('New agent name'), 'Research agent');
    await user.type(
      screen.getByLabelText('New agent description'),
      'Finds sources',
    );
    await user.type(
      screen.getByLabelText('New agent instructions'),
      'Be careful.',
    );
    const createRoles = screen.getByRole('group', {
      name: 'New agent organization roles',
    });
    await user.click(within(createRoles).getByLabelText('manager'));
    await user.click(screen.getByRole('button', { name: 'Create agent' }));

    expect(
      await screen.findByText('Copy this token now. It is shown once.'),
    ).toBeInTheDocument();
    expect(screen.getByText('sf_agt_secret_value')).toBeInTheDocument();
    expect(screen.getByText('Agent created.')).toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/organizations/org_local/agents',
      expect.objectContaining({
        method: 'POST',
        body: JSON.stringify({
          name: 'Research agent',
          description: 'Finds sources',
          instructions: 'Be careful.',
          roles: ['manager'],
        }),
      }),
    );

    await user.click(screen.getByRole('button', { name: 'Dismiss token' }));
    expect(screen.queryByText('sf_agt_secret_value')).not.toBeInTheDocument();
    expect(screen.getByText('sf_agt_new')).toBeInTheDocument();
    expect(screen.getAllByText(/scopes read, agent/).length).toBeGreaterThan(0);

    await user.click(screen.getByRole('button', { name: 'Rotate token' }));
    expect(
      await screen.findByText('sf_agt_rotated_secret'),
    ).toBeInTheDocument();
    expect(screen.getByText('Agent token rotated.')).toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/organizations/org_local/agents/agent_new/rotate',
      expect.objectContaining({ method: 'POST' }),
    );
    expect(
      screen.queryByText('sf_agt_secret_value'),
    ).not.toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Dismiss token' }));
    expect(
      screen.queryByText('sf_agt_rotated_secret'),
    ).not.toBeInTheDocument();
    expect(await screen.findByText('sf_agt_rot')).toBeInTheDocument();
    expect(screen.queryByText('sf_agt_new')).not.toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: /delete/i }),
    ).not.toBeInTheDocument();
  }, 15000);

  it('reflects lifecycle states in actions and keeps revoked agents permanent', async () => {
    const user = userEvent.setup();
    let current = agent();
    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        const method = init?.method ?? 'GET';
        if (
          url === '/api/organizations/org_local/agents' &&
          method === 'GET'
        ) {
          return Promise.resolve(reply([current]));
        }
        if (
          url === '/api/organizations/org_local/agents/agent_ceo/disable' &&
          method === 'POST'
        ) {
          current = {
            ...current,
            status: 'disabled',
            updatedAt: '2026-12-19T00:01:00Z',
          };
          return Promise.resolve(reply(current));
        }
        if (
          url === '/api/organizations/org_local/agents/agent_ceo/enable' &&
          method === 'POST'
        ) {
          current = {
            ...current,
            status: 'active',
            updatedAt: '2026-12-19T00:02:00Z',
          };
          return Promise.resolve(reply(current));
        }
        if (
          url === '/api/organizations/org_local/agents/agent_ceo/revoke' &&
          method === 'POST'
        ) {
          current = {
            ...current,
            status: 'revoked',
            updatedAt: '2026-12-19T00:03:00Z',
          };
          return Promise.resolve(reply(current));
        }
        return Promise.resolve(reply({ error: 'not found' }, 404));
      },
    );
    vi.stubGlobal('fetch', fetchMock);

    render(
      <AgentsCard organization={organization} canRead canManage />,
    );

    expect(await screen.findByText('CEO')).toBeInTheDocument();
    expect(
      screen.getByRole('button', { name: 'Rotate token' }),
    ).toBeInTheDocument();
    expect(
      screen.getByRole('button', { name: 'Disable agent' }),
    ).toBeInTheDocument();
    expect(
      screen.getByRole('button', { name: 'Revoke agent' }),
    ).toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Enable agent' }),
    ).not.toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Disable agent' }));
    expect(await screen.findByText('Agent disabled.')).toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/organizations/org_local/agents/agent_ceo/disable',
      expect.objectContaining({ method: 'POST' }),
    );
    expect(
      screen.getByRole('button', { name: 'Enable agent' }),
    ).toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Disable agent' }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Rotate token' }),
    ).not.toBeInTheDocument();
    expect(
      screen.getByRole('button', { name: 'Save agent' }),
    ).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Enable agent' }));
    expect(await screen.findByText('Agent enabled.')).toBeInTheDocument();
    expect(
      screen.getByRole('button', { name: 'Disable agent' }),
    ).toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Enable agent' }),
    ).not.toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Revoke agent' }));
    expect(screen.getByRole('dialog')).toBeInTheDocument();
    await user.click(
      screen.getByRole('button', { name: 'Yes, revoke agent' }),
    );
    expect(await screen.findByText('Agent revoked.')).toBeInTheDocument();
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/organizations/org_local/agents/agent_ceo/revoke',
      expect.objectContaining({ method: 'POST' }),
    );
    for (const name of [
      'Rotate token',
      'Disable agent',
      'Enable agent',
      'Revoke agent',
      'Save agent',
    ]) {
      expect(
        screen.queryByRole('button', { name }),
      ).not.toBeInTheDocument();
    }
    expect(
      screen.queryByRole('button', { name: /delete/i }),
    ).not.toBeInTheDocument();
  }, 15000);

  it('updates an agent and surfaces 403 and 409 responses', async () => {
    const user = userEvent.setup();
    let current = agent();
    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        const method = init?.method ?? 'GET';
        if (
          url === '/api/organizations/org_local/agents' &&
          method === 'GET'
        ) {
          return Promise.resolve(reply([current]));
        }
        if (
          url === '/api/organizations/org_local/agents/agent_ceo' &&
          method === 'PATCH'
        ) {
          const body = JSON.parse(String(init?.body)) as {
            name: string;
            description: string;
            instructions: string;
            roles: string[];
          };
          current = {
            ...current,
            name: body.name,
            description: body.description,
            instructions: body.instructions,
            organizationRoles: body.roles,
            updatedAt: '2026-12-19T00:04:00Z',
          };
          return Promise.resolve(reply(current));
        }
        if (
          url === '/api/organizations/org_local/agents/agent_ceo/rotate' &&
          method === 'POST'
        ) {
          return Promise.resolve(
            reply(
              { error: 'The agent is not active and cannot receive a token.' },
              409,
            ),
          );
        }
        if (
          url === '/api/organizations/org_local/agents/agent_ceo/disable' &&
          method === 'POST'
        ) {
          return Promise.resolve(
            reply(
              { error: 'You do not have permission to manage agents.' },
              403,
            ),
          );
        }
        return Promise.resolve(reply({ error: 'not found' }, 404));
      },
    );
    vi.stubGlobal('fetch', fetchMock);

    render(
      <AgentsCard organization={organization} canRead canManage />,
    );

    expect(await screen.findByText('CEO')).toBeInTheDocument();
    await waitFor(() =>
      expect(screen.getByLabelText('Agent name')).toHaveValue('CEO'),
    );
    const nameInput = screen.getByLabelText('Agent name');
    await user.clear(nameInput);
    await user.type(nameInput, 'Chief agent');
    const instructions = screen.getByLabelText('Agent instructions');
    await user.clear(instructions);
    await user.type(instructions, '# Updated rules');
    await user.click(screen.getByRole('button', { name: 'Save agent' }));

    expect(await screen.findByText('Agent saved.')).toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/organizations/org_local/agents/agent_ceo',
      expect.objectContaining({
        method: 'PATCH',
        body: expect.stringContaining('"name":"Chief agent"'),
      }),
    );
    expect(await screen.findByText('Chief agent')).toBeInTheDocument();
    expect(
      screen.getByText('# Updated rules', { selector: 'pre' }),
    ).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Rotate token' }));
    let alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent(
      'The agent is not active and cannot receive a token.',
    );
    await waitFor(() =>
      expect(
        fetchMock.mock.calls.filter(
          ([input, init]) =>
            String(input) === '/api/organizations/org_local/agents' &&
            (init?.method ?? 'GET') === 'GET',
        ),
      ).toHaveLength(2),
    );
    expect(screen.getByText('Chief agent')).toBeInTheDocument();
    expect(
      screen.queryByText('Copy this token now. It is shown once.'),
    ).not.toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Disable agent' }));
    await waitFor(() =>
      expect(screen.getByRole('alert')).toHaveTextContent(
        'You do not have permission to manage agents.',
      ),
    );
    alert = screen.getByRole('alert');
    expect(alert).toHaveTextContent(
      'You do not have permission to manage agents.',
    );
    expect(
      screen.getByRole('button', { name: 'Disable agent' }),
    ).toBeInTheDocument();
    expect(
      screen.getByText('active', { selector: 'span.tag' }),
    ).toBeInTheDocument();
  }, 15000);
});
