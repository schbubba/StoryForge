import { afterEach, describe, expect, it, vi } from 'vitest';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { reply } from '../test/reply';
import { OrganizationProvider } from '../lib/organizationContext';
import { SessionPermissionsProvider } from '../lib/sessionPermissions';
import { OrganizationsPage } from './OrganizationsPage';

const ownerPermissions = [
  'organization.create',
  'organization.read',
  'organization.update',
  'organization.remove',
  'organization.members.read',
  'organization.members.manage',
  'organization.ownership.transfer',
  'organization.service_identities.read',
  'organization.service_identities.manage',
  'project.create',
  'project.read',
];

const identity = {
  mode: 'Network',
  actor: 'owner',
  scopes: ['read', 'run', 'approve', 'admin'],
  kind: 'owner',
  userId: 'u_owner',
  displayName: 'Owner',
  permissions: ownerPermissions,
};

type TestOrganization = {
  organizationId: string;
  name: string;
  description: string | null;
  ownerUserId: string;
  status: string;
  isActive: boolean;
  roles: string[];
  permissions: string[];
  createdAt: string;
  updatedAt: string;
};

type TestMember = {
  organizationId: string;
  userId: string;
  displayName: string;
  loginName: string;
  status: string;
  isOwner: boolean;
  roles: string[];
};

type TestInvitation = {
  invitationId: string;
  organizationId: string;
  organizationName: string;
  invitedUserId: string;
  invitedDisplayName: string;
  invitedLoginName: string;
  invitedByUserId: string;
  roles: string[];
  status: string;
  createdAt: string;
  updatedAt: string;
  respondedAt: string | null;
};

const timestamp = '2026-12-19T00:00:00Z';

function organization(
  organizationId: string,
  name: string,
  overrides: Partial<TestOrganization> = {},
): TestOrganization {
  return {
    organizationId,
    name,
    description: null,
    ownerUserId: 'u_owner',
    status: 'active',
    isActive: false,
    roles: ['owner'],
    permissions: ownerPermissions,
    createdAt: timestamp,
    updatedAt: timestamp,
    ...overrides,
  };
}

function invitation(
  invitationId: string,
  organizationId: string,
  organizationName: string,
  overrides: Partial<TestInvitation> = {},
): TestInvitation {
  return {
    invitationId,
    organizationId,
    organizationName,
    invitedUserId: 'u_member',
    invitedDisplayName: 'Member',
    invitedLoginName: 'member',
    invitedByUserId: 'u_owner',
    roles: ['viewer'],
    status: 'pending',
    createdAt: timestamp,
    updatedAt: timestamp,
    respondedAt: null,
    ...overrides,
  };
}

function renderPage() {
  return render(
    <SessionPermissionsProvider identity={identity}>
      <OrganizationsPage />
    </SessionPermissionsProvider>,
  );
}

afterEach(() => vi.unstubAllGlobals());

describe('OrganizationsPage', () => {
  it('accepts an invitation and switches the active organization', async () => {
    const user = userEvent.setup();
    let organizations = [
      organization('org_local', 'Local organization', { isActive: true }),
      organization('org_second', 'Second organization'),
    ];
    let myInvitations = [
      invitation('inv_1', 'org_second', 'Second organization'),
    ];
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = init?.method ?? 'GET';
      if (url === '/api/organizations' && method === 'GET') {
        return Promise.resolve(reply(organizations));
      }
      if (url === '/api/invitations' && method === 'GET') {
        return Promise.resolve(reply(myInvitations));
      }
      if (url === '/api/invitations/inv_1/accept' && method === 'POST') {
        myInvitations = [];
        return Promise.resolve(
          reply({
            ...myInvitations[0],
            invitationId: 'inv_1',
            organizationId: 'org_second',
            organizationName: 'Second organization',
            invitedUserId: 'u_member',
            invitedDisplayName: 'Member',
            invitedLoginName: 'member',
            invitedByUserId: 'u_owner',
            roles: ['viewer'],
            status: 'accepted',
            createdAt: timestamp,
            updatedAt: timestamp,
            respondedAt: timestamp,
          }),
        );
      }
      if (url === '/api/organizations/active' && method === 'PUT') {
        const body = JSON.parse(String(init?.body)) as {
          organizationId: string;
        };
        organizations = organizations.map((item) => ({
          ...item,
          isActive: item.organizationId === body.organizationId,
        }));
        return Promise.resolve(
          reply(
            organizations.find(
              (item) => item.organizationId === body.organizationId,
            ),
          ),
        );
      }
      if (/\/api\/organizations\/[^/]+\/members$/.test(url)) {
        const organizationId = url.split('/')[3];
        return Promise.resolve(
          reply({
            organizationId,
            members: [
              {
                organizationId,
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
      if (/\/api\/organizations\/[^/]+\/invitations$/.test(url)) {
        return Promise.resolve(reply([]));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    renderPage();

    expect(
      await screen.findByRole('heading', { name: 'Organizations' }),
    ).toBeInTheDocument();
    expect(
      await screen.findAllByText('Second organization', { selector: 'strong' }),
    ).not.toHaveLength(0);
    await user.click(screen.getByRole('button', { name: 'Accept' }));
    expect(
      await screen.findByText(
        'Invitation accepted. Select the organization to use it.',
      ),
    ).toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/invitations/inv_1/accept',
      expect.objectContaining({ method: 'POST' }),
    );
    expect(
      await screen.findByText('There are no pending invitations.'),
    ).toBeInTheDocument();

    const secondItem = screen
      .getAllByText('Second organization', { selector: 'strong' })
      .map((node) => node.closest('li')!)
      .find((item) =>
        within(item).queryByRole('button', { name: 'Make active' }),
      )!;
    await user.click(
      within(secondItem).getByRole('button', { name: 'Make active' }),
    );
    expect(
      await screen.findByText(
        'Active organization changed to Second organization.',
      ),
    ).toBeInTheDocument();
    await waitFor(() =>
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/organizations/active',
        expect.objectContaining({
          method: 'PUT',
          body: JSON.stringify({ organizationId: 'org_second' }),
        }),
      ),
    );
    await waitFor(() =>
      expect(
        within(
          screen
            .getAllByText('Second organization', { selector: 'strong' })
            .map((node) => node.closest('li')!)
            .find((item) => within(item).queryByText('Active'))!,
        ).getByText('Active'),
      ).toBeInTheDocument(),
    );
  });

  it('creates an organization, updates its profile, invites a member and saves roles', async () => {
    const user = userEvent.setup();
    const organizations: TestOrganization[] = [
      organization('org_local', 'Local organization', { isActive: true }),
    ];
    const membersByOrg: Record<string, TestMember[]> = {
      org_local: [
        {
          organizationId: 'org_local',
          userId: 'u_owner',
          displayName: 'Owner',
          loginName: 'owner',
          status: 'active',
          isOwner: true,
          roles: ['owner'],
        },
        {
          organizationId: 'org_local',
          userId: 'u_member',
          displayName: 'Member',
          loginName: 'member',
          status: 'active',
          isOwner: false,
          roles: ['viewer'],
        },
      ],
    };
    const invitationsByOrg: Record<string, TestInvitation[]> = {
      org_local: [],
    };
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = init?.method ?? 'GET';
      if (url === '/api/organizations' && method === 'GET') {
        return Promise.resolve(reply(organizations));
      }
      if (url === '/api/invitations' && method === 'GET') {
        return Promise.resolve(reply([]));
      }
      if (/\/api\/organizations\/[^/]+\/members$/.test(url)) {
        const organizationId = url.split('/')[3];
        return Promise.resolve(
          reply({
            organizationId,
            members: membersByOrg[organizationId] ?? [],
          }),
        );
      }
      if (/\/api\/organizations\/[^/]+\/invitations$/.test(url)) {
        const organizationId = url.split('/')[3];
        if (method === 'POST') {
          const body = JSON.parse(String(init?.body)) as {
            loginName: string;
            roles: string[];
          };
          const created = invitation(
            'inv_new',
            organizationId,
            organizations.find(
              (item) => item.organizationId === organizationId,
            )?.name ?? 'Organization',
            {
              invitedUserId: 'u_new',
              invitedDisplayName: 'New User',
              invitedLoginName: body.loginName,
              roles: body.roles,
            },
          );
          invitationsByOrg[organizationId] = [
            ...(invitationsByOrg[organizationId] ?? []),
            created,
          ];
          return Promise.resolve(reply(created, 201));
        }
        return Promise.resolve(reply(invitationsByOrg[organizationId] ?? []));
      }
      if (url === '/api/organizations' && method === 'POST') {
        const body = JSON.parse(String(init?.body)) as {
          name: string;
          description: string | null;
        };
        const created = organization('org_third', body.name, {
          description: body.description,
          isActive: true,
        });
        organizations.forEach((item) => {
          item.isActive = false;
        });
        organizations.push(created);
        membersByOrg.org_third = [
          {
            organizationId: 'org_third',
            userId: 'u_owner',
            displayName: 'Owner',
            loginName: 'owner',
            status: 'active',
            isOwner: true,
            roles: ['owner'],
          },
          {
            organizationId: 'org_third',
            userId: 'u_member',
            displayName: 'Member',
            loginName: 'member',
            status: 'active',
            isOwner: false,
            roles: ['viewer'],
          },
        ];
        invitationsByOrg.org_third = [];
        return Promise.resolve(reply(created, 201));
      }
      if (
        url === '/api/organizations/org_third' &&
        method === 'PATCH'
      ) {
        const body = JSON.parse(String(init?.body)) as {
          name: string;
          description: string | null;
        };
        const target = organizations.find(
          (item) => item.organizationId === 'org_third',
        )!;
        target.name = body.name;
        target.description = body.description;
        return Promise.resolve(reply(target));
      }
      if (
        url === '/api/organizations/org_third/members/u_member' &&
        method === 'PUT'
      ) {
        const body = JSON.parse(String(init?.body)) as { roles: string[] };
        const member = membersByOrg.org_third.find(
          (item) => item.userId === 'u_member',
        )!;
        member.roles = body.roles;
        return Promise.resolve(reply(member));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    renderPage();

    expect(
      await screen.findByText('Local organization', { selector: 'strong' }),
    ).toBeInTheDocument();
    await user.type(
      screen.getByLabelText('Organization name'),
      'Third organization',
    );
    await user.type(screen.getByLabelText('Description'), 'Third description');
    await user.click(
      screen.getByRole('button', { name: 'Create organization' }),
    );
    expect(
      await screen.findByText(
        'Organization created. It is now the active organization.',
      ),
    ).toBeInTheDocument();
    await waitFor(() =>
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/organizations',
        expect.objectContaining({
          method: 'POST',
          body: expect.stringContaining('"name":"Third organization"'),
        }),
      ),
    );

    const profileName = await screen.findByLabelText('Profile name');
    await user.clear(profileName);
    await user.type(profileName, 'Renamed organization');
    const profileDescription = screen.getByLabelText('Profile description');
    await user.clear(profileDescription);
    await user.type(profileDescription, 'Updated profile');
    await user.click(
      screen.getByRole('button', { name: 'Save organization profile' }),
    );
    expect(
      await screen.findByText('Organization profile saved.'),
    ).toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/organizations/org_third',
      expect.objectContaining({
        method: 'PATCH',
        body: expect.stringContaining('"description":"Updated profile"'),
      }),
    );
    await user.clear(screen.getByLabelText('Profile description'));
    await user.click(
      screen.getByRole('button', { name: 'Save organization profile' }),
    );
    await waitFor(() =>
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/organizations/org_third',
        expect.objectContaining({
          method: 'PATCH',
          body: JSON.stringify({
            name: 'Renamed organization',
            description: '',
          }),
        }),
      ),
    );

    await user.type(screen.getByLabelText('Invite login name'), 'newuser');
    await user.click(screen.getByRole('button', { name: 'Invite member' }));
    expect(
      await screen.findByText('Invitation created.'),
    ).toBeInTheDocument();
    expect(await screen.findByText('New User')).toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/organizations/org_third/invitations',
      expect.objectContaining({
        method: 'POST',
        body: expect.stringContaining('"loginName":"newuser"'),
      }),
    );

    const rolesGroup = await screen.findByRole('group', {
      name: 'Member roles',
    });
    await user.click(within(rolesGroup).getByLabelText('manager'));
    await user.click(screen.getByRole('button', { name: 'Save roles' }));
    expect(
      await screen.findByText('Roles saved for Member.'),
    ).toBeInTheDocument();
    await waitFor(() =>
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/organizations/org_third/members/u_member',
        expect.objectContaining({
          method: 'PUT',
          body: JSON.stringify({ roles: ['viewer', 'manager'] }),
        }),
      ),
    );
  }, 15000);

  it('disables and enables the selected organization', async () => {
    const user = userEvent.setup();
    let organizations = [
      organization('org_local', 'Local organization', { isActive: true }),
    ];
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = init?.method ?? 'GET';
      if (url === '/api/organizations' && method === 'GET') {
        return Promise.resolve(reply(organizations));
      }
      if (url === '/api/invitations' && method === 'GET') {
        return Promise.resolve(reply([]));
      }
      if (/\/api\/organizations\/[^/]+\/members$/.test(url)) {
        return Promise.resolve(reply({ organizationId: 'org_local', members: [] }));
      }
      if (/\/api\/organizations\/[^/]+\/invitations$/.test(url)) {
        return Promise.resolve(reply([]));
      }
      if (url === '/api/organizations/org_local/disable') {
        organizations = organizations.map((item) => ({
          ...item,
          status: 'disabled',
        }));
        return Promise.resolve(reply(organizations[0]));
      }
      if (url === '/api/organizations/org_local/enable') {
        organizations = organizations.map((item) => ({
          ...item,
          status: 'active',
        }));
        return Promise.resolve(reply(organizations[0]));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    renderPage();

    await user.click(
      await screen.findByRole('button', { name: 'Disable organization' }),
    );
    expect(
      await screen.findByText('Organization disabled.'),
    ).toBeInTheDocument();
    await user.click(
      await screen.findByRole('button', { name: 'Enable organization' }),
    );
    expect(
      await screen.findByText('Organization enabled.'),
    ).toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Remove organization' }),
    ).not.toBeInTheDocument();
  });

  it('removes the selected organization and loads the fallback organization', async () => {
    const user = userEvent.setup();
    let removed = false;
    let organizations = [
      organization('org_local', 'Local organization', { isActive: true }),
      organization('org_second', 'Second organization'),
    ];
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = init?.method ?? 'GET';
      if (url === '/api/organizations' && method === 'GET') {
        return Promise.resolve(reply(organizations));
      }
      if (url === '/api/invitations' && method === 'GET') {
        return Promise.resolve(reply([]));
      }
      if (url === '/api/organizations/org_second/remove') {
        removed = true;
        organizations = [organizations[0]];
        return Promise.resolve(
          reply({
            ...organizations[0],
            organizationId: 'org_second',
            name: 'Second organization',
            status: 'removed',
            isActive: false,
          }),
        );
      }
      if (/\/api\/organizations\/[^/]+\/members$/.test(url)) {
        const organizationId = url.split('/')[3];
        if (removed && organizationId === 'org_second') {
          return Promise.resolve(
            reply({ error: 'Organization not found.' }, 404),
          );
        }
        return Promise.resolve(
          reply({
            organizationId,
            members: [
              {
                organizationId,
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
      if (/\/api\/organizations\/[^/]+\/invitations$/.test(url)) {
        if (removed && url.includes('org_second')) {
          return Promise.resolve(
            reply({ error: 'Organization not found.' }, 404),
          );
        }
        return Promise.resolve(reply([]));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    renderPage();

    const secondItem = (
      await screen.findByText('Second organization', { selector: 'strong' })
    ).closest('li')!;
    await user.click(
      within(secondItem).getByRole('button', { name: 'Manage' }),
    );
    await user.click(
      await screen.findByRole('button', { name: 'Remove organization' }),
    );
    expect(
      await screen.findByText('Organization removed.'),
    ).toBeInTheDocument();
    expect(screen.queryByText('Organization not found.')).not.toBeInTheDocument();
    expect(
      await screen.findByText('Local organization — active (active)'),
    ).toBeInTheDocument();
  });

  it('ignores an older organization refresh after rapid active-organization changes', async () => {
    const deferredResponse = () => {
      let resolve!: (response: Response) => void;
      const promise = new Promise<Response>((done) => {
        resolve = done;
      });
      return { promise, resolve };
    };
    const organizationsFor = (activeId: string) => [
      organization('org_one', 'First organization', {
        isActive: activeId === 'org_one',
      }),
      organization('org_two', 'Second organization', {
        isActive: activeId === 'org_two',
      }),
      organization('org_three', 'Third organization', {
        isActive: activeId === 'org_three',
      }),
    ];
    const providerIdentityFor = (activeId: string) => ({
      ...identity,
      activeOrganizationId: activeId,
      organizations: organizationsFor(activeId).map((item) => ({
        organizationId: item.organizationId,
        name: item.name,
        ownerUserId: item.ownerUserId,
        status: item.status,
        roles: item.roles,
        isActive: item.isActive,
      })),
    });
    let currentIdentity = providerIdentityFor('org_one');
    const pendingOrganizationLists: Array<{
      promise: Promise<Response>;
      resolve: (response: Response) => void;
    }> = [];
    let organizationListCalls = 0;
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/me') {
        return Promise.resolve(reply(currentIdentity));
      }
      if (url === '/api/organizations') {
        organizationListCalls += 1;
        if (organizationListCalls === 1) {
          return Promise.resolve(reply(organizationsFor('org_one')));
        }
        const gate = deferredResponse();
        pendingOrganizationLists.push(gate);
        return gate.promise;
      }
      if (url === '/api/invitations') {
        return Promise.resolve(reply([]));
      }
      const membersMatch = /^\/api\/organizations\/([^/]+)\/members$/.exec(url);
      if (membersMatch) {
        const organizationId = membersMatch[1];
        return Promise.resolve(
          reply({
            organizationId,
            members: [
              {
                organizationId,
                userId: `u_${organizationId}`,
                displayName: `Owner ${organizationId}`,
                loginName: 'owner',
                status: 'active',
                isOwner: true,
                roles: ['owner'],
              },
              {
                organizationId,
                userId: `m_${organizationId}`,
                displayName: `Member ${organizationId}`,
                loginName: 'member',
                status: 'active',
                isOwner: false,
                roles: ['viewer'],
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

    const renderTree = (providerIdentity: typeof currentIdentity) => (
      <SessionPermissionsProvider identity={identity}>
        <OrganizationProvider identity={providerIdentity}>
          <OrganizationsPage />
        </OrganizationProvider>
      </SessionPermissionsProvider>
    );
    const { rerender } = render(renderTree(currentIdentity));

    expect(
      await screen.findByText('First organization — active (active)'),
    ).toBeInTheDocument();
    currentIdentity = providerIdentityFor('org_two');
    rerender(renderTree(currentIdentity));
    await waitFor(() => expect(pendingOrganizationLists).toHaveLength(1));
    currentIdentity = providerIdentityFor('org_three');
    rerender(renderTree(currentIdentity));
    await waitFor(() => expect(pendingOrganizationLists).toHaveLength(2));

    pendingOrganizationLists[1].resolve(
      reply(organizationsFor('org_three')),
    );
    expect(
      await screen.findByText('Third organization — active (active)'),
    ).toBeInTheDocument();
    expect(
      await screen.findByText('Member org_three', { selector: 'strong' }),
    ).toBeInTheDocument();

    pendingOrganizationLists[0].resolve(reply(organizationsFor('org_two')));
    await act(async () => {
      await new Promise((resolve) => setTimeout(resolve, 0));
    });
    expect(
      screen.getByText('Third organization — active (active)'),
    ).toBeInTheDocument();
    expect(
      screen.queryByText('Second organization — active (active)'),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByText('Member org_two', { selector: 'strong' }),
    ).not.toBeInTheDocument();
    expect(
      fetchMock.mock.calls.some(
        ([input]) => String(input) === '/api/organizations/org_two/members',
      ),
    ).toBe(false);
  });

  it('rejects an invitation, revokes an invitation, and transfers ownership', async () => {
    const user = userEvent.setup();
    let myInvitations = [
      invitation('inv_reject', 'org_second', 'Second organization'),
    ];
    let orgInvitations = [
      invitation('inv_revoke', 'org_local', 'Local organization'),
    ];
    const members: TestMember[] = [
      {
        organizationId: 'org_local',
        userId: 'u_owner',
        displayName: 'Owner',
        loginName: 'owner',
        status: 'active',
        isOwner: true,
        roles: ['owner'],
      },
      {
        organizationId: 'org_local',
        userId: 'u_member',
        displayName: 'Member',
        loginName: 'member',
        status: 'active',
        isOwner: false,
        roles: ['viewer'],
      },
    ];
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = init?.method ?? 'GET';
      if (url === '/api/organizations' && method === 'GET') {
        return Promise.resolve(
          reply([
            organization('org_local', 'Local organization', {
              isActive: true,
            }),
          ]),
        );
      }
      if (url === '/api/invitations' && method === 'GET') {
        return Promise.resolve(reply(myInvitations));
      }
      if (
        url === '/api/invitations/inv_reject/reject' &&
        method === 'POST'
      ) {
        myInvitations = [];
        return Promise.resolve(
          reply({ ...invitation('inv_reject', 'org_second', 'Second organization'), status: 'rejected' }),
        );
      }
      if (/\/api\/organizations\/[^/]+\/members$/.test(url)) {
        return Promise.resolve(
          reply({ organizationId: 'org_local', members }),
        );
      }
      if (url === '/api/organizations/org_local/invitations' && method === 'GET') {
        return Promise.resolve(reply(orgInvitations));
      }
      if (
        url === '/api/organizations/org_local/invitations/inv_revoke' &&
        method === 'DELETE'
      ) {
        orgInvitations = [];
        return Promise.resolve(reply({}, 204));
      }
      if (url === '/api/organizations/org_local/ownership' && method === 'POST') {
        return Promise.resolve(
          reply(
            organization('org_local', 'Local organization', {
              isActive: true,
              ownerUserId: 'u_member',
            }),
          ),
        );
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    renderPage();

    await user.click(
      await screen.findByRole('button', { name: 'Reject' }),
    );
    expect(
      await screen.findByText('Invitation rejected.'),
    ).toBeInTheDocument();
    await user.click(
      await screen.findByRole('button', { name: 'Revoke invitation' }),
    );
    expect(
      await screen.findByText('Invitation revoked.'),
    ).toBeInTheDocument();
    await user.click(
      screen.getByRole('button', { name: 'Transfer ownership' }),
    );
    expect(
      await screen.findByText('Organization ownership transferred.'),
    ).toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/organizations/org_local/ownership',
      expect.objectContaining({
        method: 'POST',
        body: expect.stringContaining('"newOwnerUserId":"u_member"'),
      }),
    );
  }, 15000);
});
