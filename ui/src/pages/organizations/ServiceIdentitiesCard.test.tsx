import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import type {
  ProjectMember,
  ProjectSummary,
  ServiceIdentity,
} from '../../api/client';
import { reply } from '../../test/reply';
import { ServiceIdentitiesCard } from './ServiceIdentitiesCard';

const timestamp = '2026-12-19T00:00:00Z';

function token(overrides: Record<string, unknown> = {}) {
  return {
    tokenId: 'tok_1',
    name: 'default',
    prefix: 'sf_svc_ab12',
    scopes: ['read', 'run'],
    createdAt: timestamp,
    expiresAt: '2027-03-19T00:00:00Z',
    lastUsedAt: null,
    revokedAt: null,
    ...overrides,
  } as ServiceIdentity['tokens'][number];
}

function identity(
  overrides: Partial<ServiceIdentity> = {},
): ServiceIdentity {
  return {
    serviceIdentityId: 'svc_ci',
    organizationId: 'org_local',
    agentId: null,
    name: 'CI worker',
    description: 'Builds releases',
    status: 'active',
    createdByUserId: 'u_owner',
    roles: ['contributor'],
    createdAt: timestamp,
    updatedAt: timestamp,
    tokens: [token()],
    ...overrides,
  };
}

function project(
  projectId: string,
  name: string,
  organizationId = 'org_local',
): ProjectSummary {
  return {
    projectId,
    name,
    description: null,
    status: 'active',
    runCount: 0,
    createdAt: timestamp,
    updatedAt: timestamp,
    organizationId,
  };
}

function renderCard(
  overrides: Partial<{
    organizationId: string;
    canRead: boolean;
    canManage: boolean;
    onChanged: () => void;
  }> = {},
) {
  return render(
    <MemoryRouter>
      <ServiceIdentitiesCard
        organizationId={overrides.organizationId ?? 'org_local'}
        canRead={overrides.canRead ?? true}
        canManage={overrides.canManage ?? true}
        onChanged={overrides.onChanged}
      />
    </MemoryRouter>,
  );
}

beforeEach(() => {
  window.localStorage.clear();
});

afterEach(() => vi.unstubAllGlobals());

describe('ServiceIdentitiesCard', () => {
  it('denies reading without the read permission and shows a read-only list without mutation controls', async () => {
    const fetchMock = vi.fn();
    vi.stubGlobal('fetch', fetchMock);

    const { rerender } = render(
      <MemoryRouter>
        <ServiceIdentitiesCard
          organizationId="org_local"
          canRead={false}
          canManage={false}
        />
      </MemoryRouter>,
    );

    expect(
      screen.getByRole('heading', { name: 'Service identities' }),
    ).toBeInTheDocument();
    expect(
      screen.getByText(
        'Listing service identities needs the organization.service_identities.read permission.',
      ),
    ).toBeInTheDocument();
    expect(fetchMock).not.toHaveBeenCalled();
    expect(screen.queryByText('CI worker')).not.toBeInTheDocument();

    fetchMock.mockResolvedValueOnce(
      reply([
        identity(),
        identity({
          serviceIdentityId: 'svc_agent',
          name: 'Agent worker',
          agentId: 'agent_ceo',
        }),
      ]),
    );
    rerender(
      <MemoryRouter>
        <ServiceIdentitiesCard
          organizationId="org_local"
          canRead
          canManage={false}
        />
      </MemoryRouter>,
    );

    expect(await screen.findByText('CI worker')).toBeInTheDocument();
    expect(screen.getAllByText('Agent worker').length).toBeGreaterThan(0);
    expect(
      screen.getByText(
        'Managing service identities needs the organization.service_identities.manage permission.',
      ),
    ).toBeInTheDocument();
    const agentLinks = screen.getAllByRole('link', {
      name: 'Open the Agents section',
    });
    expect(agentLinks.length).toBeGreaterThan(0);
    for (const link of agentLinks) {
      expect(link).toHaveAttribute('href', '/organizations#agents');
    }
    expect(screen.getByText('sf_svc_ab12')).toBeInTheDocument();
    expect(screen.getAllByText(/scopes read, run/).length).toBeGreaterThan(0);

    for (const name of [
      'Create service identity',
      'Save service identity',
      'Save roles',
      'Rotate token',
      'Revoke service identity',
      'Save project roles',
      'Remove project roles',
    ]) {
      expect(
        screen.queryByRole('button', { name }),
      ).not.toBeInTheDocument();
    }
  });

  it('creates, reveals once, updates, saves roles, rotates and revokes an identity', async () => {
    const user = userEvent.setup();
    const onChanged = vi.fn();
    let current: ServiceIdentity[] = [];
    let createdBody: unknown = null;

    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        const method = init?.method ?? 'GET';
        if (
          url === '/api/projects?includeArchived=true&limit=100' &&
          method === 'GET'
        ) {
          return Promise.resolve(reply([]));
        }
        if (
          url === '/api/organizations/org_local/service-identities' &&
          method === 'GET'
        ) {
          return Promise.resolve(reply(current));
        }
        if (
          url === '/api/organizations/org_local/service-identities' &&
          method === 'POST'
        ) {
          createdBody = JSON.parse(String(init?.body));
          const body = createdBody as {
            name: string;
            description?: string | null;
            roles: string[];
            scopes: string[];
            expiresInDays?: number | null;
            tokenName?: string | null;
          };
          const created = {
            serviceIdentityId: 'svc_new',
            organizationId: 'org_local',
            name: body.name,
            description: body.description,
            status: 'active',
            roles: body.roles,
            tokenId: 'tok_new',
            tokenPrefix: 'sf_svc_new',
            token: 'sf_svc_secret_create',
            scopes: body.scopes,
            expiresAt: '2027-01-18T00:00:00Z',
            createdAt: timestamp,
          };
          current = [
            identity({
              serviceIdentityId: 'svc_new',
              name: body.name,
              description: body.description,
              roles: body.roles,
              tokens: [
                token({
                  tokenId: 'tok_new',
                  name: body.tokenName ?? body.name,
                  prefix: 'sf_svc_new',
                  scopes: body.scopes,
                  expiresAt: '2027-01-18T00:00:00Z',
                }),
              ],
            }),
          ];
          return Promise.resolve(reply(created, 201));
        }
        if (
          url === '/api/organizations/org_local/service-identities/svc_new' &&
          method === 'PATCH'
        ) {
          const body = JSON.parse(String(init?.body)) as {
            name: string;
            description?: string | null;
          };
          current = current.map((item) =>
            item.serviceIdentityId === 'svc_new'
              ? {
                  ...item,
                  name: body.name,
                  description: body.description,
                  updatedAt: '2026-12-19T00:05:00Z',
                }
              : item,
          );
          return Promise.resolve(reply(current[0]));
        }
        if (
          url ===
            '/api/organizations/org_local/service-identities/svc_new/roles' &&
          method === 'PUT'
        ) {
          const body = JSON.parse(String(init?.body)) as { roles: string[] };
          current = current.map((item) =>
            item.serviceIdentityId === 'svc_new'
              ? { ...item, roles: body.roles }
              : item,
          );
          return Promise.resolve(
            reply({
              serviceIdentityId: 'svc_new',
              organizationId: 'org_local',
              roles: body.roles,
            }),
          );
        }
        if (
          url ===
            '/api/organizations/org_local/service-identities/svc_new/rotate' &&
          method === 'POST'
        ) {
          current = current.map((item) =>
            item.serviceIdentityId === 'svc_new'
              ? {
                  ...item,
                  tokens: [
                    token({
                      tokenId: 'tok_rot',
                      name: 'ci token',
                      prefix: 'sf_svc_rot',
                      scopes: ['read', 'run'],
                      expiresAt: '2027-06-19T00:00:00Z',
                    }),
                  ],
                }
              : item,
          );
          return Promise.resolve(
            reply({
              serviceIdentityId: 'svc_new',
              tokenId: 'tok_rot',
              name: 'ci token',
              prefix: 'sf_svc_rot',
              token: 'sf_svc_secret_rotate',
              scopes: ['read', 'run'],
              expiresAt: '2027-06-19T00:00:00Z',
              createdAt: timestamp,
            }),
          );
        }
        if (
          url === '/api/organizations/org_local/service-identities/svc_new' &&
          method === 'DELETE'
        ) {
          current = current.map((item) =>
            item.serviceIdentityId === 'svc_new'
              ? { ...item, status: 'revoked', updatedAt: timestamp }
              : item,
          );
          return Promise.resolve(reply(null, 204));
        }
        return Promise.resolve(reply({ error: 'not found' }, 404));
      },
    );
    vi.stubGlobal('fetch', fetchMock);

    renderCard({ onChanged });

    expect(
      await screen.findByText('No service identities were found.'),
    ).toBeInTheDocument();

    await user.click(
      screen.getByRole('button', { name: 'Create service identity' }),
    );
    expect(
      await screen.findByText('A service identity name is required.'),
    ).toBeInTheDocument();
    expect(fetchMock).not.toHaveBeenCalledWith(
      '/api/organizations/org_local/service-identities',
      expect.objectContaining({ method: 'POST' }),
    );

    await user.type(
      screen.getByLabelText('New service identity name'),
      'CI worker',
    );
    await user.type(
      screen.getByLabelText('New service identity description'),
      'Builds releases',
    );
    const createRoles = screen.getByRole('group', {
      name: 'New service identity organization roles',
    });
    await user.click(within(createRoles).getByLabelText('manager'));
    const scopes = screen.getByRole('group', { name: 'New token scopes' });
    expect(within(scopes).getByLabelText('read')).toBeChecked();
    expect(within(scopes).getByLabelText('run')).toBeChecked();
    expect(within(scopes).getByLabelText('approve')).not.toBeChecked();
    await user.type(
      screen.getByLabelText('New token name (optional)'),
      'ci token',
    );
    await user.type(
      screen.getByLabelText('Token expires in days (optional)'),
      '30',
    );
    await user.click(
      screen.getByRole('button', { name: 'Create service identity' }),
    );

    expect(
      await screen.findByText('Copy this token now. It is shown once.'),
    ).toBeInTheDocument();
    expect(screen.getByText('sf_svc_secret_create')).toBeInTheDocument();
    expect(screen.getByText('Service identity created.')).toBeInTheDocument();
    expect(createdBody).toEqual({
      name: 'CI worker',
      description: 'Builds releases',
      roles: ['manager'],
      scopes: ['read', 'run'],
      expiresInDays: 30,
      tokenName: 'ci token',
    });
    expect(onChanged).toHaveBeenCalledTimes(1);
    expect(window.localStorage.length).toBe(0);
    expect(JSON.stringify(window.localStorage)).not.toContain(
      'sf_svc_secret_create',
    );

    await user.click(screen.getByRole('button', { name: 'Dismiss token' }));
    expect(
      screen.queryByText('sf_svc_secret_create'),
    ).not.toBeInTheDocument();
    expect(await screen.findByText('sf_svc_new')).toBeInTheDocument();
    expect(screen.getAllByText(/scopes read, run/).length).toBeGreaterThan(0);

    await waitFor(() =>
      expect(screen.getByLabelText('Service identity name')).toHaveValue(
        'CI worker',
      ),
    );
    const editName = screen.getByLabelText('Service identity name');
    await user.clear(editName);
    await user.type(editName, 'CI release worker');
    await user.click(
      screen.getByRole('button', { name: 'Save service identity' }),
    );
    expect(
      await screen.findByText('Service identity saved.'),
    ).toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/organizations/org_local/service-identities/svc_new',
      expect.objectContaining({
        method: 'PATCH',
        body: JSON.stringify({
          name: 'CI release worker',
          description: 'Builds releases',
        }),
      }),
    );

    const editRoles = screen.getByRole('group', {
      name: 'Service identity organization roles',
    });
    await user.click(within(editRoles).getByLabelText('administrator'));
    await user.click(screen.getByRole('button', { name: 'Save roles' }));
    expect(
      await screen.findByText('Service identity roles saved.'),
    ).toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/organizations/org_local/service-identities/svc_new/roles',
      expect.objectContaining({
        method: 'PUT',
        body: JSON.stringify({ roles: ['manager', 'administrator'] }),
      }),
    );

    await user.click(screen.getByRole('button', { name: 'Rotate token' }));
    expect(
      await screen.findByText('sf_svc_secret_rotate'),
    ).toBeInTheDocument();
    expect(
      screen.getByText('Service identity token rotated.'),
    ).toBeInTheDocument();
    expect(screen.queryByText('sf_svc_secret_create')).not.toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/organizations/org_local/service-identities/svc_new/rotate',
      expect.objectContaining({
        method: 'POST',
        body: JSON.stringify({}),
      }),
    );
    await user.click(screen.getByRole('button', { name: 'Dismiss token' }));
    expect(
      screen.queryByText('sf_svc_secret_rotate'),
    ).not.toBeInTheDocument();
    expect(await screen.findByText('sf_svc_rot')).toBeInTheDocument();

    await user.click(
      screen.getByRole('button', { name: 'Revoke service identity' }),
    );
    expect(screen.getByRole('dialog')).toBeInTheDocument();
    expect(
      screen.getByText(/also revokes all of its tokens immediately/),
    ).toBeInTheDocument();
    await user.click(
      screen.getByRole('button', { name: 'Yes, revoke service identity' }),
    );
    expect(
      await screen.findByText('Service identity revoked.'),
    ).toBeInTheDocument();
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/organizations/org_local/service-identities/svc_new',
      expect.objectContaining({ method: 'DELETE' }),
    );
    await waitFor(() =>
      expect(screen.getByText(/Revoked service identities cannot be changed/)).toBeInTheDocument(),
    );
    for (const name of [
      'Save service identity',
      'Save roles',
      'Rotate token',
      'Revoke service identity',
    ]) {
      expect(
        screen.queryByRole('button', { name }),
      ).not.toBeInTheDocument();
    }
    expect(window.localStorage.length).toBe(0);
  }, 20000);

  it('locks agent-linked identities and routes them to the Agents section', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/projects?includeArchived=true&limit=100') {
        return Promise.resolve(reply([]));
      }
      if (url === '/api/organizations/org_local/service-identities') {
        return Promise.resolve(
          reply([
            identity({
              serviceIdentityId: 'svc_agent',
              name: 'Agent worker',
              agentId: 'agent_ceo',
            }),
          ]),
        );
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    renderCard();

    expect(await screen.findByText('Agent worker')).toBeInTheDocument();
    expect(screen.getAllByText('Managed by agent').length).toBeGreaterThan(0);
    const links = screen.getAllByRole('link', {
      name: 'Open the Agents section',
    });
    expect(links.length).toBeGreaterThan(0);
    for (const link of links) {
      expect(link).toHaveAttribute('href', '/organizations#agents');
    }
    expect(screen.getAllByText('agent_ceo').length).toBeGreaterThan(0);
    for (const name of [
      'Save service identity',
      'Save roles',
      'Rotate token',
      'Revoke service identity',
      'Save project roles',
      'Remove project roles',
    ]) {
      expect(
        screen.queryByRole('button', { name }),
      ).not.toBeInTheDocument();
    }
    expect(
      screen.getByRole('button', { name: 'Create service identity' }),
    ).toBeInTheDocument();
    expect(
      screen.getByRole('group', {
        name: 'New service identity organization roles',
      }),
    ).toBeInTheDocument();
  });

  it('assigns and removes project roles for the selected organization project', async () => {
    const user = userEvent.setup();
    let projectMemberRoles: string[] = ['contributor'];
    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        const method = init?.method ?? 'GET';
        if (
          url === '/api/projects?includeArchived=true&limit=100' &&
          method === 'GET'
        ) {
          return Promise.resolve(
            reply([
              project('proj_a', 'Alpha'),
              project('proj_other', 'Other org project', 'org_other'),
            ]),
          );
        }
        if (
          url === '/api/organizations/org_local/service-identities' &&
          method === 'GET'
        ) {
          return Promise.resolve(reply([identity()]));
        }
        if (url === '/api/projects/proj_a/members' && method === 'GET') {
          const members: ProjectMember[] = [
            {
              projectId: 'proj_a',
              organizationId: 'org_local',
              principalType: 'service',
              principalId: 'svc_ci',
              displayName: 'CI worker',
              status: 'active',
              roles: projectMemberRoles,
              isOwner: false,
            },
          ];
          return Promise.resolve(
            reply({ projectId: 'proj_a', members }),
          );
        }
        if (
          url === '/api/projects/proj_a/service-identities/svc_ci' &&
          method === 'PUT'
        ) {
          const body = JSON.parse(String(init?.body)) as { roles: string[] };
          projectMemberRoles = body.roles;
          return Promise.resolve(
            reply({
              projectId: 'proj_a',
              organizationId: 'org_local',
              principalType: 'service',
              principalId: 'svc_ci',
              displayName: 'CI worker',
              status: 'active',
              roles: projectMemberRoles,
              isOwner: false,
            }),
          );
        }
        if (
          url === '/api/projects/proj_a/service-identities/svc_ci' &&
          method === 'DELETE'
        ) {
          projectMemberRoles = [];
          return Promise.resolve(reply(null, 204));
        }
        return Promise.resolve(reply({ error: 'not found' }, 404));
      },
    );
    vi.stubGlobal('fetch', fetchMock);

    renderCard();

    const projectSelect = await screen.findByLabelText('Project');
    expect(within(projectSelect).getByRole('option', { name: 'Alpha' })).toBeInTheDocument();
    expect(
      within(projectSelect).queryByRole('option', { name: 'Other org project' }),
    ).not.toBeInTheDocument();
    await waitFor(() => {
      const roles = screen.getByRole('group', { name: 'Project roles' });
      expect(within(roles).getByLabelText('contributor')).toBeChecked();
    });
    const removeButton = screen.getByRole('button', {
      name: 'Remove project roles',
    });
    expect(removeButton).toBeEnabled();

    await user.click(
      within(screen.getByRole('group', { name: 'Project roles' })).getByLabelText(
        'manager',
      ),
    );
    await user.click(
      screen.getByRole('button', { name: 'Save project roles' }),
    );
    expect(await screen.findByText('Project roles saved.')).toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/projects/proj_a/service-identities/svc_ci',
      expect.objectContaining({
        method: 'PUT',
        body: JSON.stringify({ roles: ['contributor', 'manager'] }),
      }),
    );
    await waitFor(() => {
      const roles = screen.getByRole('group', { name: 'Project roles' });
      expect(within(roles).getByLabelText('manager')).toBeChecked();
    });

    await user.click(
      screen.getByRole('button', { name: 'Remove project roles' }),
    );
    expect(
      await screen.findByText('Project roles removed.'),
    ).toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/projects/proj_a/service-identities/svc_ci',
      expect.objectContaining({ method: 'DELETE' }),
    );
    await waitFor(() =>
      expect(
        screen.getByRole('button', { name: 'Remove project roles' }),
      ).toBeDisabled(),
    );
  }, 15000);

  it('keeps identity editing usable when project roles cannot be loaded', async () => {
    const user = userEvent.setup();
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/projects?includeArchived=true&limit=100') {
        return Promise.resolve(reply([project('proj_a', 'Alpha')]));
      }
      if (url === '/api/organizations/org_local/service-identities') {
        return Promise.resolve(reply([identity()]));
      }
      if (url === '/api/projects/proj_a/members') {
        return Promise.resolve(
          reply({ error: 'Project member access is denied.' }, 403),
        );
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    renderCard();

    expect(
      await screen.findByText('Project member access is denied.'),
    ).toBeInTheDocument();
    expect(
      screen.queryByRole('group', { name: 'Project roles' }),
    ).not.toBeInTheDocument();
    expect(
      screen.getByRole('button', { name: 'Save service identity' }),
    ).toBeInTheDocument();
    await user.click(
      screen.getByRole('button', { name: 'Save service identity' }),
    );
    expect(
      await waitFor(() =>
        expect(fetchMock).toHaveBeenCalledWith(
          '/api/organizations/org_local/service-identities/svc_ci',
          expect.objectContaining({ method: 'PATCH' }),
        ),
      ),
    ).toBeTruthy();
  });

  it('shows actionable errors, refreshes after conflicts and ignores stale organization responses', async () => {
    const user = userEvent.setup();
    let resolveOrgA: ((value: Response) => void) | null = null;
    const orgAPromise = new Promise<Response>((resolve) => {
      resolveOrgA = resolve;
    });
    let getCount = 0;
    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        const method = init?.method ?? 'GET';
        if (url === '/api/projects?includeArchived=true&limit=100') {
          return Promise.resolve(reply([]));
        }
        if (
          url === '/api/organizations/org_a/service-identities' &&
          method === 'GET'
        ) {
          getCount += 1;
          return orgAPromise;
        }
        if (
          url === '/api/organizations/org_b/service-identities' &&
          method === 'GET'
        ) {
          return Promise.resolve(
            reply([
              identity({
                organizationId: 'org_b',
                serviceIdentityId: 'svc_b',
                name: 'B worker',
              }),
            ]),
          );
        }
        if (
          url === '/api/organizations/org_local/service-identities/svc_ci/rotate' &&
          method === 'POST'
        ) {
          return Promise.resolve(
            reply(
              { error: 'Service identity belongs to agent agent_ceo.' },
              409,
            ),
          );
        }
        return Promise.resolve(reply({ error: 'not found' }, 404));
      },
    );
    vi.stubGlobal('fetch', fetchMock);

    const { rerender, unmount } = render(
      <MemoryRouter>
        <ServiceIdentitiesCard
          organizationId="org_a"
          canRead
          canManage
        />
      </MemoryRouter>,
    );
    expect(getCount).toBe(1);
    rerender(
      <MemoryRouter>
        <ServiceIdentitiesCard
          organizationId="org_b"
          canRead
          canManage
        />
      </MemoryRouter>,
    );
    expect(await screen.findByText('B worker')).toBeInTheDocument();
    await act(async () => {
      resolveOrgA?.(
        reply([
          identity({
            organizationId: 'org_a',
            serviceIdentityId: 'svc_a',
            name: 'A worker',
          }),
        ]),
      );
    });
    await waitFor(() => {
      expect(screen.queryByText('A worker')).not.toBeInTheDocument();
      expect(screen.getAllByText('B worker').length).toBeGreaterThan(0);
    });

    unmount();
    vi.stubGlobal('fetch', fetchMock);
    fetchMock.mockImplementation(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        const method = init?.method ?? 'GET';
        if (url === '/api/projects?includeArchived=true&limit=100') {
          return Promise.resolve(reply([]));
        }
        if (
          url === '/api/organizations/org_local/service-identities' &&
          method === 'GET'
        ) {
          return Promise.resolve(reply([identity()]));
        }
        if (
          url === '/api/organizations/org_local/service-identities' &&
          method === 'POST'
        ) {
          return Promise.resolve(
            reply(
              { error: 'Service identity belongs to agent agent_ceo.' },
              409,
            ),
          );
        }
        if (
          url === '/api/organizations/org_local/service-identities/svc_ci/rotate' &&
          method === 'POST'
        ) {
          return Promise.resolve(
            reply({ error: 'The service identity is revoked.' }, 409),
          );
        }
        return Promise.resolve(reply({ error: 'not found' }, 404));
      },
    );

    renderCard();
    expect(await screen.findByText('CI worker')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Rotate token' }));
    expect(
      await screen.findByText('The service identity is revoked.'),
    ).toBeInTheDocument();
    expect(
      fetchMock.mock.calls.filter(
        ([input, init]) =>
          String(input) ===
            '/api/organizations/org_local/service-identities' &&
          (init?.method ?? 'GET') === 'GET',
      ).length,
    ).toBeGreaterThanOrEqual(2);
  }, 20000);

  it('retries a failed identity load and validates create inputs', async () => {
    const user = userEvent.setup();
    let loads = 0;
    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        const method = init?.method ?? 'GET';
        if (url === '/api/projects?includeArchived=true&limit=100') {
          return Promise.resolve(reply([]));
        }
        if (
          url === '/api/organizations/org_local/service-identities' &&
          method === 'GET'
        ) {
          loads += 1;
          return loads === 1
            ? Promise.resolve(reply({ error: 'Temporary load failure.' }, 503))
            : Promise.resolve(reply([identity()]));
        }
        return Promise.resolve(reply({ error: 'not found' }, 404));
      },
    );
    vi.stubGlobal('fetch', fetchMock);

    renderCard();
    expect(
      await screen.findByText('Temporary load failure.'),
    ).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Try again' }));
    expect(await screen.findByText('CI worker')).toBeInTheDocument();

    await user.type(
      screen.getByLabelText('New service identity name'),
      'New worker',
    );
    await user.click(
      screen.getByRole('button', { name: 'Create service identity' }),
    );
    expect(
      await screen.findByText('Select at least one organization role.'),
    ).toBeInTheDocument();

    await user.click(
      within(
        screen.getByRole('group', {
          name: 'New service identity organization roles',
        }),
      ).getByLabelText('viewer'),
    );
    const scopes = screen.getByRole('group', { name: 'New token scopes' });
    await user.click(within(scopes).getByLabelText('read'));
    await user.click(within(scopes).getByLabelText('run'));
    await user.click(
      screen.getByRole('button', { name: 'Create service identity' }),
    );
    expect(
      await screen.findByText('Select at least one token scope.'),
    ).toBeInTheDocument();

    await user.click(within(scopes).getByLabelText('read'));
    await user.type(
      screen.getByLabelText('Token expires in days (optional)'),
      '0',
    );
    await user.click(
      screen.getByRole('button', { name: 'Create service identity' }),
    );
    expect(
      await screen.findByText(
        'Expiry must be a whole number of days from 1 to 3650.',
      ),
    ).toBeInTheDocument();
  }, 15000);

  it('keeps unsaved profile text and role choices across separate saves', async () => {
    const user = userEvent.setup();
    let current = [identity()];
    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        const method = init?.method ?? 'GET';
        if (
          url === '/api/projects?includeArchived=true&limit=100' &&
          method === 'GET'
        ) {
          return Promise.resolve(reply([]));
        }
        if (
          url === '/api/organizations/org_local/service-identities' &&
          method === 'GET'
        ) {
          return Promise.resolve(reply(current));
        }
        if (
          url === '/api/organizations/org_local/service-identities/svc_ci' &&
          method === 'PATCH'
        ) {
          const body = JSON.parse(String(init?.body)) as {
            name: string;
            description?: string | null;
          };
          current = current.map((item) => ({
            ...item,
            name: body.name,
            description: body.description,
          }));
          return Promise.resolve(reply(current[0]));
        }
        if (
          url ===
            '/api/organizations/org_local/service-identities/svc_ci/roles' &&
          method === 'PUT'
        ) {
          const body = JSON.parse(String(init?.body)) as { roles: string[] };
          current = current.map((item) => ({ ...item, roles: body.roles }));
          return Promise.resolve(
            reply({
              serviceIdentityId: 'svc_ci',
              organizationId: 'org_local',
              roles: body.roles,
            }),
          );
        }
        return Promise.resolve(reply({ error: 'not found' }, 404));
      },
    );
    vi.stubGlobal('fetch', fetchMock);

    renderCard();
    expect(await screen.findByText('CI worker')).toBeInTheDocument();
    const description = screen.getByLabelText('Service identity description');
    await user.clear(description);
    await user.type(description, 'Unsaved profile text');
    await user.click(screen.getByRole('button', { name: 'Save roles' }));
    expect(
      await screen.findByText('Service identity roles saved.'),
    ).toBeInTheDocument();
    expect(screen.getByLabelText('Service identity description')).toHaveValue(
      'Unsaved profile text',
    );

    const organizationRoles = screen.getByRole('group', {
      name: 'Service identity organization roles',
    });
    await user.click(within(organizationRoles).getByLabelText('viewer'));
    const name = screen.getByLabelText('Service identity name');
    await user.clear(name);
    await user.type(name, 'Edited worker');
    await user.click(
      screen.getByRole('button', { name: 'Save service identity' }),
    );
    expect(
      await screen.findByText('Service identity saved.'),
    ).toBeInTheDocument();
    expect(within(organizationRoles).getByLabelText('viewer')).toBeChecked();
    expect(
      within(organizationRoles).getByLabelText('contributor'),
    ).toBeChecked();
  }, 15000);

  it('resyncs editor fields after a conflict refresh', async () => {
    const user = userEvent.setup();
    let getCount = 0;
    let patchCount = 0;
    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        const method = init?.method ?? 'GET';
        if (
          url.startsWith('/api/projects?includeArchived=true&limit=100') &&
          method === 'GET'
        ) {
          return Promise.resolve(reply([]));
        }
        if (
          url === '/api/organizations/org_local/service-identities' &&
          method === 'GET'
        ) {
          getCount += 1;
          return Promise.resolve(
            reply([
              identity(
                getCount > 1
                  ? {
                      name: 'Server worker',
                      description: 'Server side edit',
                      roles: ['manager'],
                    }
                  : {},
              ),
            ]),
          );
        }
        if (
          url === '/api/organizations/org_local/service-identities/svc_ci' &&
          method === 'PATCH'
        ) {
          patchCount += 1;
          return Promise.resolve(reply({ error: 'Conflict' }, 409));
        }
        return Promise.resolve(reply({ error: 'not found' }, 404));
      },
    );
    vi.stubGlobal('fetch', fetchMock);

    renderCard();
    expect(
      await screen.findByDisplayValue('Builds releases'),
    ).toBeInTheDocument();
    const description = screen.getByLabelText('Service identity description');
    await user.clear(description);
    await user.type(description, 'Local edit');
    await user.click(
      screen.getByRole('button', { name: 'Save service identity' }),
    );
    expect(await screen.findByText(/Conflict/)).toBeInTheDocument();
    await waitFor(() =>
      expect(screen.getByLabelText('Service identity description')).toHaveValue(
        'Server side edit',
      ),
    );
    expect(screen.getByLabelText('Service identity name')).toHaveValue(
      'Server worker',
    );
    expect(patchCount).toBe(1);
    expect(getCount).toBeGreaterThanOrEqual(2);
  });
});
