import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import type { Agent, Organization } from '../../api/client';
import { reply } from '../../test/reply';
import { SessionPermissionsProvider } from '../../lib/sessionPermissions';
import { OrganizationsPage } from '../OrganizationsPage';

const timestamp = '2026-12-19T00:00:00Z';

const identity = {
  mode: 'Network',
  actor: 'owner',
  scopes: ['read', 'run', 'approve', 'admin'],
  kind: 'owner',
  userId: 'u_owner',
  displayName: 'Owner',
  permissions: ['organization.create', 'organization.read'],
};

const organization: Organization = {
  organizationId: 'org_local',
  name: 'Local organization',
  description: null,
  ownerUserId: 'u_owner',
  status: 'active',
  isActive: true,
  roles: ['owner'],
  permissions: ['organization.read', 'organization.members.read'],
  createdAt: timestamp,
  updatedAt: timestamp,
};

const agent: Agent = {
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
  projectRoles: [],
  instructions: '# CEO rules',
  currentInstructionRevision: 1,
  instructionsSha256: 'b'.repeat(64),
  tokens: [],
};

function renderPage() {
  return render(
    <SessionPermissionsProvider identity={identity}>
      <OrganizationsPage />
    </SessionPermissionsProvider>,
  );
}

function pageFetch(permissions: string[], agents: Agent[]) {
  return vi.fn((input: RequestInfo | URL) => {
    const url = String(input);
    if (url === '/api/organizations') {
      return Promise.resolve(
        reply([{ ...organization, permissions }]),
      );
    }
    if (url === '/api/invitations') {
      return Promise.resolve(reply([]));
    }
    if (url === '/api/organizations/org_local/members') {
      return Promise.resolve(reply({ organizationId: 'org_local', members: [] }));
    }
    if (url === '/api/organizations/org_local/invitations') {
      return Promise.resolve(reply([]));
    }
    if (url === '/api/organizations/org_local/agents') {
      return Promise.resolve(reply(agents));
    }
    return Promise.resolve(reply({ error: 'not found' }, 404));
  });
}

afterEach(() => vi.unstubAllGlobals());

describe('OrganizationsPage agents section', () => {
  it('shows the agents list read-only when the user can read agents', async () => {
    const fetchMock = pageFetch(
      ['organization.read', 'organization.members.read', 'organization.agents.read'],
      [agent],
    );
    vi.stubGlobal('fetch', fetchMock);

    renderPage();

    expect(
      await screen.findByRole('heading', { name: 'Agents' }),
    ).toBeInTheDocument();
    expect(await screen.findByText('CEO')).toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Create agent' }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Save agent' }),
    ).not.toBeInTheDocument();
    expect(
      fetchMock.mock.calls.some(
        ([input]) => String(input) === '/api/organizations/org_local/agents',
      ),
    ).toBe(true);
  });

  it('hides agent data without organization.agents.read', async () => {
    const fetchMock = pageFetch(
      ['organization.read', 'organization.members.read'],
      [agent],
    );
    vi.stubGlobal('fetch', fetchMock);

    renderPage();

    expect(
      await screen.findByText(
        'Reading agents needs the organization.agents.read permission.',
      ),
    ).toBeInTheDocument();
    expect(screen.queryByText('CEO')).not.toBeInTheDocument();
    expect(
      fetchMock.mock.calls.some(
        ([input]) => String(input) === '/api/organizations/org_local/agents',
      ),
    ).toBe(false);
  });
});
