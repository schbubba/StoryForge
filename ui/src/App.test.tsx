import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { reply } from './test/reply';
import App from './App';

afterEach(() => vi.unstubAllGlobals());

const switchOrganizations = [
  {
    organizationId: 'org_one',
    name: 'First organization',
    ownerUserId: 'u_owner',
    status: 'active',
    isActive: true,
    roles: ['owner'],
  },
  {
    organizationId: 'org_two',
    name: 'Second organization',
    ownerUserId: 'u_owner',
    status: 'active',
    isActive: false,
    roles: ['owner'],
  },
];

function mockOrganizationSwitchFetch(
  permissions: string[],
  respond: (
    url: string,
    init: RequestInit | undefined,
    activeOrganizationId: string,
  ) => Promise<Response> | null,
) {
  let activeOrganizationId = 'org_one';
  const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input);
    if (url === '/api/auth/me') {
      return Promise.resolve(
        reply({
          mode: 'Network',
          actor: 'owner',
          scopes: ['read', 'run', 'approve', 'admin'],
          permissions,
          kind: 'owner',
          userId: 'u_owner',
          displayName: 'Owner',
          activeOrganizationId,
          organizations: switchOrganizations.map((item) => ({
            ...item,
            isActive: item.organizationId === activeOrganizationId,
          })),
        }),
      );
    }
    if (url === '/api/organizations/active' && init?.method === 'PUT') {
      const body = JSON.parse(String(init.body)) as {
        organizationId: string;
      };
      activeOrganizationId = body.organizationId;
      return Promise.resolve(
        reply(
          switchOrganizations.find(
            (item) => item.organizationId === activeOrganizationId,
          ),
        ),
      );
    }
    const custom = respond(url, init, activeOrganizationId);
    if (custom) {
      return custom;
    }
    return Promise.resolve(reply({ error: 'not found' }, 404));
  });
  vi.stubGlobal('fetch', fetchMock);
  return { fetchMock };
}

describe('App', () => {
  it('shows a not-found page inside the app shell', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn().mockResolvedValue(
        reply({ mode: 'local', actor: 'local', scopes: ['admin'], kind: 'owner' }),
      ),
    );

    render(
      <MemoryRouter initialEntries={['/missing-page']}>
        <App />
      </MemoryRouter>,
    );

    expect(
      await screen.findByRole('heading', { name: 'Page not found' }),
    ).toBeInTheDocument();
    expect(screen.getByRole('navigation', { name: 'Primary navigation' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Skip to main content' })).toHaveAttribute(
      'href',
      '#main-content',
    );
  });

  it('returns to sign-in with an expiry notice after a mid-session 401', async () => {
    const identity = {
      mode: 'Network',
      actor: 'owner',
      scopes: ['read', 'run', 'admin'],
      kind: 'owner',
    };
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL) => {
        const url = String(input);
        if (url === '/api/auth/me') {
          return Promise.resolve(reply(identity));
        }
        if (url === '/api/info') {
          return Promise.resolve(
            reply({
              product: 'StoryForge',
              version: '1.0.0',
              securityMode: 'network',
              capabilities: ['runs'],
            }),
          );
        }
        if (url === '/openapi.app.json') {
          return Promise.resolve(reply({ info: { title: 'StoryForge', version: '1.0.0' } }));
        }
        if (url === '/api/health/ready/summary') {
          return Promise.resolve(reply({ status: 'degraded' }));
        }
        if (url === '/api/health/ready' || url === '/api/auth/devices') {
          return Promise.resolve(reply({ error: 'Authentication required.' }, 401));
        }
        return Promise.reject(new Error(`Unexpected request: ${url}`));
      }),
    );

    render(
      <MemoryRouter initialEntries={['/settings']}>
        <App />
      </MemoryRouter>,
    );

    expect(
      await screen.findByText('Your session expired. Sign in again to continue.'),
    ).toBeInTheDocument();
    expect(await screen.findByRole('button', { name: 'Sign in' })).toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'Settings' })).not.toBeInTheDocument();
  });

  it('applies explicit permissions from the session to routed controls', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL) => {
        const url = String(input);
        if (url === '/api/auth/me') {
          return Promise.resolve(
            reply({
              mode: 'Network',
              actor: 'viewer',
              scopes: ['read', 'run', 'admin'],
              permissions: ['project.read'],
              kind: 'user',
            }),
          );
        }
        if (url.startsWith('/api/projects?')) {
          return Promise.resolve(reply([]));
        }
        return Promise.resolve(reply({ error: 'not found' }, 404));
      }),
    );

    render(
      <MemoryRouter initialEntries={['/projects']}>
        <App />
      </MemoryRouter>,
    );

    expect(
      await screen.findByText(
        'Creating a project needs the project.create permission.',
      ),
    ).toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Create project' }),
    ).not.toBeInTheDocument();
  });

  it('reloads the current organization-scoped page after switching from the header', async () => {
    const user = userEvent.setup();
    let activeOrganizationId = 'org_one';
    const identity = {
      mode: 'Network',
      actor: 'owner',
      scopes: ['read', 'run', 'approve', 'admin'],
      permissions: ['project.read', 'project.create'],
      kind: 'owner',
      userId: 'u_owner',
      displayName: 'Owner',
      activeOrganizationId,
      organizations: [
        {
          organizationId: 'org_one',
          name: 'First organization',
          ownerUserId: 'u_owner',
          status: 'active',
          isActive: true,
          roles: ['owner'],
        },
        {
          organizationId: 'org_two',
          name: 'Second organization',
          ownerUserId: 'u_owner',
          status: 'active',
          isActive: false,
          roles: ['owner'],
        },
      ],
    };
    const projectFor = (organizationId: string) => ({
      projectId: `project_${organizationId}`,
      name:
        organizationId === 'org_one' ? 'First project' : 'Second project',
      description: null,
      status: 'active',
      runCount: 0,
      createdAt: '2026-12-19T00:00:00Z',
      updatedAt: '2026-12-19T00:00:00Z',
    });
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/auth/me') {
        return Promise.resolve(
          reply({
            ...identity,
            activeOrganizationId,
            organizations: identity.organizations.map((item) => ({
              ...item,
              isActive: item.organizationId === activeOrganizationId,
            })),
          }),
        );
      }
      if (url === '/api/organizations/active' && init?.method === 'PUT') {
        const body = JSON.parse(String(init.body)) as {
          organizationId: string;
        };
        activeOrganizationId = body.organizationId;
        return Promise.resolve(
          reply(
            identity.organizations.find(
              (item) => item.organizationId === activeOrganizationId,
            ),
          ),
        );
      }
      if (url.startsWith('/api/projects?')) {
        return Promise.resolve(reply([projectFor(activeOrganizationId)]));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={['/projects']}>
        <App />
      </MemoryRouter>,
    );

    expect(await screen.findByText('First project')).toBeInTheDocument();
    await user.selectOptions(
      screen.getByLabelText('Active organization'),
      'org_two',
    );
    expect(await screen.findByText('Second project')).toBeInTheDocument();
    expect(screen.queryByText('First project')).not.toBeInTheDocument();
    expect(
      fetchMock.mock.calls.filter(([input]) =>
        String(input).startsWith('/api/projects?'),
      ),
    ).toHaveLength(2);
  });

  it('keeps organization notices when the active organization changes from the header', async () => {
    const user = userEvent.setup();
    let activeOrganizationId = 'org_one';
    const organizationPermissions = [
      'organization.create',
      'organization.read',
      'organization.update',
      'organization.remove',
      'organization.members.read',
      'organization.members.manage',
    ];
    const organizations = [
      {
        organizationId: 'org_one',
        name: 'First organization',
        description: null,
        ownerUserId: 'u_owner',
        status: 'active',
        roles: ['owner'],
        permissions: organizationPermissions,
        createdAt: '2026-12-19T00:00:00Z',
        updatedAt: '2026-12-19T00:00:00Z',
      },
      {
        organizationId: 'org_two',
        name: 'Second organization',
        description: null,
        ownerUserId: 'u_owner',
        status: 'active',
        roles: ['owner'],
        permissions: organizationPermissions,
        createdAt: '2026-12-19T00:00:00Z',
        updatedAt: '2026-12-19T00:00:00Z',
      },
    ];
    const identity = {
      mode: 'Network',
      actor: 'owner',
      scopes: ['read', 'run', 'approve', 'admin'],
      permissions: organizationPermissions,
      kind: 'owner',
      userId: 'u_owner',
      displayName: 'Owner',
      organizations: organizations.map((item) => ({
        organizationId: item.organizationId,
        name: item.name,
        ownerUserId: item.ownerUserId,
        status: item.status,
        roles: item.roles,
        isActive: item.organizationId === activeOrganizationId,
      })),
    };
    const currentOrganizations = () =>
      organizations.map((item) => ({
        ...item,
        isActive: item.organizationId === activeOrganizationId,
      }));
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/auth/me') {
        return Promise.resolve(
          reply({
            ...identity,
            activeOrganizationId,
            organizations: identity.organizations.map((item) => ({
              ...item,
              isActive: item.organizationId === activeOrganizationId,
            })),
          }),
        );
      }
      if (url === '/api/organizations/active' && init?.method === 'PUT') {
        const body = JSON.parse(String(init.body)) as {
          organizationId: string;
        };
        activeOrganizationId = body.organizationId;
        return Promise.resolve(
          reply(
            currentOrganizations().find(
              (item) => item.organizationId === activeOrganizationId,
            ),
          ),
        );
      }
      if (url === '/api/organizations') {
        return Promise.resolve(reply(currentOrganizations()));
      }
      if (url === '/api/invitations') {
        return Promise.resolve(reply([]));
      }
      const membersMatch = /^\/api\/organizations\/([^/]+)\/members$/.exec(url);
      if (membersMatch) {
        return Promise.resolve(
          reply({
            organizationId: membersMatch[1],
            members: [
              {
                organizationId: membersMatch[1],
                userId: 'u_owner',
                displayName: 'Owner',
                loginName: 'owner',
                status: 'active',
                isOwner: true,
                roles: ['owner'],
              },
            ],
          }),
        );
      }
      if (/^\/api\/organizations\/[^/]+\/invitations$/.test(url)) {
        return Promise.resolve(reply([]));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);
    const requestCount = (path: string) =>
      fetchMock.mock.calls.filter(([input]) => String(input) === path).length;

    render(
      <MemoryRouter initialEntries={['/organizations']}>
        <App />
      </MemoryRouter>,
    );

    const secondItem = (
      await screen.findByText('Second organization', { selector: 'strong' })
    ).closest('li')!;
    await waitFor(() =>
      expect(requestCount('/api/organizations/org_one/members')).toBe(1),
    );
    expect(requestCount('/api/auth/me')).toBe(1);
    await user.click(
      within(secondItem).getByRole('button', { name: 'Make active' }),
    );
    expect(
      await screen.findByText(
        'Active organization changed to Second organization.',
      ),
    ).toBeInTheDocument();
    const select = screen.getByLabelText('Active organization');
    await waitFor(() => expect(select).toHaveValue('org_two'));
    await waitFor(() => expect(requestCount('/api/organizations')).toBe(2));
    await waitFor(() => expect(requestCount('/api/invitations')).toBe(2));
    expect(requestCount('/api/auth/me')).toBe(2);
    await waitFor(() =>
      expect(requestCount('/api/organizations/org_two/members')).toBe(1),
    );
    await waitFor(() =>
      expect(requestCount('/api/organizations/org_two/invitations')).toBe(1),
    );

    await user.selectOptions(select, 'org_one');
    await waitFor(() => expect(select).toHaveValue('org_one'));
    expect(
      screen.getByText('Active organization changed to Second organization.'),
    ).toBeInTheDocument();
    await waitFor(() => {
      const firstItem = screen
        .getByText('First organization', { selector: 'strong' })
        .closest('li')!;
      expect(within(firstItem).getByText('Active')).toBeInTheDocument();
    });
    await waitFor(() => expect(requestCount('/api/organizations')).toBe(3));
    await waitFor(() => expect(requestCount('/api/invitations')).toBe(3));
    expect(requestCount('/api/auth/me')).toBe(3);
    await waitFor(() =>
      expect(requestCount('/api/organizations/org_one/members')).toBe(2),
    );
    await waitFor(() =>
      expect(requestCount('/api/organizations/org_one/invitations')).toBe(2),
    );
  });

  it('redirects from an organization detail route when the active organization changes', async () => {
    const user = userEvent.setup();
    let activeOrganizationId = 'org_one';
    const identity = {
      mode: 'Network',
      actor: 'owner',
      scopes: ['read', 'run', 'approve', 'admin'],
      permissions: ['project.read', 'project.create'],
      kind: 'owner',
      userId: 'u_owner',
      displayName: 'Owner',
      organizations: [
        {
          organizationId: 'org_one',
          name: 'First organization',
          ownerUserId: 'u_owner',
          status: 'active',
          roles: ['owner'],
        },
        {
          organizationId: 'org_two',
          name: 'Second organization',
          ownerUserId: 'u_owner',
          status: 'active',
          roles: ['owner'],
        },
      ],
    };
    const projectFor = (organizationId: string) => ({
      projectId: `project_${organizationId}`,
      name:
        organizationId === 'org_one' ? 'First project' : 'Second project',
      description: null,
      status: 'active',
      runCount: 0,
      createdAt: '2026-12-19T00:00:00Z',
      updatedAt: '2026-12-19T00:00:00Z',
    });
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/auth/me') {
        return Promise.resolve(
          reply({
            ...identity,
            activeOrganizationId,
            organizations: identity.organizations.map((item) => ({
              ...item,
              isActive: item.organizationId === activeOrganizationId,
            })),
          }),
        );
      }
      if (url === '/api/organizations/active' && init?.method === 'PUT') {
        const body = JSON.parse(String(init.body)) as {
          organizationId: string;
        };
        activeOrganizationId = body.organizationId;
        return Promise.resolve(
          reply(
            identity.organizations.find(
              (item) => item.organizationId === activeOrganizationId,
            ),
          ),
        );
      }
      if (url.startsWith('/api/projects?')) {
        return Promise.resolve(reply([projectFor(activeOrganizationId)]));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={['/projects/project_one']}>
        <App />
      </MemoryRouter>,
    );

    await waitFor(() =>
      expect(
        fetchMock.mock.calls.some(
          ([input]) => String(input) === '/api/projects/project_one',
        ),
      ).toBe(true),
    );
    await user.selectOptions(
      screen.getByLabelText('Active organization'),
      'org_two',
    );
    expect(
      await screen.findByRole('heading', { level: 1, name: 'Projects' }),
    ).toBeInTheDocument();
    expect(await screen.findByText('Second project')).toBeInTheDocument();
    expect(
      fetchMock.mock.calls.filter(
        ([input]) => String(input) === '/api/projects/project_one',
      ),
    ).toHaveLength(1);
  });

  it('navigates the primary routes with one h1, empty states and route focus', async () => {
    const user = userEvent.setup();
    const identity = {
      mode: 'Network',
      actor: 'owner',
      scopes: ['read', 'run', 'approve', 'admin'],
      kind: 'owner',
    };
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
        const url = String(input);
        if (url === '/api/auth/me') {
          return Promise.resolve(reply(identity));
        }
        if (url === '/openapi.app.json') {
          return Promise.resolve(
            reply({ info: { title: 'StoryForge', version: '1.0.0' } }),
          );
        }
        if (url === '/api/info') {
          return Promise.resolve(
            reply({
              product: 'StoryForge',
              version: '1.0.0',
              securityMode: 'network',
              capabilities: ['runs'],
            }),
          );
        }
        if (url === '/api/health/ready') {
          return Promise.resolve(
            reply({ status: 'ready', checks: [] }),
          );
        }
        if (url === '/api/health/ready/summary') {
          return Promise.resolve(reply({ status: 'ready' }));
        }
        if (url === '/api/settings') {
          return Promise.resolve(
            reply({
              securityMode: 'network',
              host: '127.0.0.1',
              port: 5180,
              maxJsonBodyBytes: 1048576,
              maxUploadBytes: 26214400,
              restartRequired: false,
              featureFlags: { projects: true, runs: true },
            }),
          );
        }
        if (url === '/api/settings/providers') {
          return Promise.resolve(reply({ providers: [] }));
        }
        if (url === '/api/settings/tls') {
          return Promise.resolve(
            reply({
              mode: 'network',
              hasCertificate: false,
              daysRemaining: 0,
              restartRequired: false,
            }),
          );
        }
        if (url === '/api/settings/backups') {
          return Promise.resolve(reply({ backups: [] }));
        }
        if (url.startsWith('/api/diagnostics/occurrences')) {
          return Promise.resolve(
            reply({ items: [], total: 0, limit: 50, offset: 0, runtimeUnavailable: false }),
          );
        }
        if (url === '/api/auth/tokens' || url === '/api/auth/devices') {
          return Promise.resolve(reply([]));
        }
        if (url === '/api/organizations' || url === '/api/invitations') {
          return Promise.resolve(reply([]));
        }
        if (url === '/api/workflows') {
          return Promise.resolve(reply({ packages: [], diagnostics: [] }));
        }
        if (
          url.startsWith('/api/projects') ||
          url.startsWith('/api/runs') ||
          url.startsWith('/api/batches')
        ) {
          return Promise.resolve(reply([]));
        }
        return Promise.resolve(reply({ error: 'not found' }, 404));
      });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={['/']}>
        <App />
      </MemoryRouter>,
    );

    expect(
      await screen.findByRole('heading', { level: 1, name: 'Workflows' }),
    ).toBeInTheDocument();
    const nav = screen.getByRole('navigation', { name: 'Primary navigation' });
    const routes: Array<[string, string]> = [
      ['Projects', 'Projects'],
      ['Artifacts', 'Artifacts'],
      ['Runs', 'Runs'],
      ['Approvals', 'Approvals'],
      ['Batches', 'Batches'],
      ['Reports', 'Reports'],
      ['Organizations', 'Organizations'],
      ['Settings', 'Settings'],
      ['Workflows', 'Workflows'],
    ];

    for (const [linkName, heading] of routes) {
      await user.click(within(nav).getByRole('link', { name: linkName }));
      expect(
        await screen.findByRole('heading', { level: 1, name: heading }),
      ).toBeInTheDocument();
      expect(screen.getAllByRole('heading', { level: 1 })).toHaveLength(1);
      await waitFor(() => expect(screen.getByRole('main')).toHaveFocus());
    }
    expect(
      fetchMock.mock.calls.filter(
        ([input]) => String(input) === '/api/auth/me',
      ),
    ).toHaveLength(1);
  });

  it('clears and reloads the workflow catalog after an organization switch', async () => {
    const user = userEvent.setup();
    const packageFor = (organizationId: string) => ({
      id: organizationId === 'org_one' ? 'alpha-workflow' : 'beta-workflow',
      name:
        organizationId === 'org_one' ? 'Alpha workflow' : 'Beta workflow',
      version: '1.0.0',
      description: 'Scoped workflow package.',
      category: 'general',
      subcategory: null,
      path: `${organizationId}-workflow-v1.0.0`,
      metadata: {},
      scope: 'organization',
    });
    const installationPackage = {
      id: 'shared-workflow',
      name: 'Shared workflow',
      version: '1.0.0',
      description: 'Shared installation package.',
      category: 'general',
      subcategory: null,
      path: 'shared-workflow-v1.0.0',
      metadata: {},
      scope: 'installation',
    };
    const { fetchMock } = mockOrganizationSwitchFetch(
      ['workflow.read', 'project.read'],
      (url, _init, activeOrganizationId) => {
        if (url === '/api/workflows') {
          return Promise.resolve(
            reply({
              packages: [installationPackage, packageFor(activeOrganizationId)],
              diagnostics: [],
            }),
          );
        }
        if (url.startsWith('/api/projects?')) {
          return Promise.resolve(reply([]));
        }
        return null;
      },
    );

    render(
      <MemoryRouter initialEntries={['/']}>
        <App />
      </MemoryRouter>,
    );

    expect(
      await screen.findByRole('button', { name: /Alpha workflow/i }),
    ).toBeInTheDocument();
    expect(
      screen.getByRole('button', { name: /Shared workflow/i }),
    ).toBeInTheDocument();
    await user.selectOptions(
      screen.getByLabelText('Active organization'),
      'org_two',
    );
    expect(
      await screen.findByRole('button', { name: /Beta workflow/i }),
    ).toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: /Alpha workflow/i }),
    ).not.toBeInTheDocument();
    expect(
      screen.getByRole('button', { name: /Shared workflow/i }),
    ).toBeInTheDocument();
    expect(
      fetchMock.mock.calls.filter(
        ([input]) => String(input) === '/api/workflows',
      ),
    ).toHaveLength(2);
  });

  it('clears and reloads workflow drafts and versions after an organization switch', async () => {
    const user = userEvent.setup();
    const draftFor = (organizationId: string) => ({
      draftId: organizationId === 'org_one' ? 'draft_alpha' : 'draft_beta',
      id: organizationId === 'org_one' ? 'alpha-draft' : 'beta-draft',
      name: organizationId === 'org_one' ? 'Alpha draft' : 'Beta draft',
      version: '1.0.0',
      description: 'Scoped draft.',
      createdAt: '2026-12-19T00:00:00Z',
      updatedAt: '2026-12-19T00:00:00Z',
      publishedVersions: [],
    });
    const { fetchMock } = mockOrganizationSwitchFetch(
      [
        'workflow.read',
        'workflow.write',
        'workflow.execute',
        'project.read',
      ],
      (url, _init, activeOrganizationId) => {
        if (url === '/api/workflow-builder/templates') {
          return Promise.resolve(
            reply([
              {
                id: 'text-generation',
                name: 'Text generation',
                description: 'Starter template.',
              },
            ]),
          );
        }
        if (url === '/api/workflow-builder/drafts') {
          return Promise.resolve(reply([draftFor(activeOrganizationId)]));
        }
        if (url === '/api/workflows') {
          return Promise.resolve(reply({ packages: [], diagnostics: [] }));
        }
        if (url === '/api/workflow-contracts') {
          return Promise.resolve(reply({ stepTypes: [], capabilities: [] }));
        }
        if (url.startsWith('/api/projects?')) {
          return Promise.resolve(reply([]));
        }
        return null;
      },
    );

    render(
      <MemoryRouter initialEntries={['/workflow-builder']}>
        <App />
      </MemoryRouter>,
    );

    expect(
      await screen.findByRole('button', { name: /Alpha draft/i }),
    ).toBeInTheDocument();
    await user.selectOptions(
      screen.getByLabelText('Active organization'),
      'org_two',
    );
    expect(
      await screen.findByRole('button', { name: /Beta draft/i }),
    ).toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: /Alpha draft/i }),
    ).not.toBeInTheDocument();
    expect(
      fetchMock.mock.calls.filter(
        ([input]) => String(input) === '/api/workflow-builder/drafts',
      ),
    ).toHaveLength(2);
    expect(
      fetchMock.mock.calls.filter(
        ([input]) => String(input) === '/api/workflows',
      ),
    ).toHaveLength(2);
  });
});
