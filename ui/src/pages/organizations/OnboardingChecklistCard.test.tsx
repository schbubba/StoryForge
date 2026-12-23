import { afterEach, describe, expect, it, vi } from 'vitest';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type {
  Organization,
  OrganizationInvitation,
  OrganizationMember,
} from '../../api/client';
import { reply } from '../../test/reply';
import { OnboardingChecklistCard } from './OnboardingChecklistCard';

const organization = (
  organizationId: string,
  overrides: Partial<Organization> = {},
): Organization => ({
  organizationId,
  name: 'Test organization',
  description: null,
  ownerUserId: 'u_owner',
  status: 'active',
  isActive: true,
  roles: ['owner'],
  permissions: [],
  createdAt: '2026-12-23T00:00:00Z',
  updatedAt: '2026-12-23T00:00:00Z',
  ...overrides,
});

const owner: OrganizationMember = {
  organizationId: 'org_one',
  userId: 'u_owner',
  displayName: 'Owner',
  loginName: 'owner',
  status: 'active',
  isOwner: true,
  roles: ['owner'],
};

const props = {
  organization: organization('org_one'),
  members: [owner] as OrganizationMember[],
  invitations: [] as OrganizationInvitation[],
  canReadMembers: true,
  canReadServiceIdentities: true,
  canReadProjects: true,
  canUpdateProfile: true,
  canManageMembers: true,
};

function mockFetch({
  identities = [] as { serviceIdentityId: string; status: string }[],
  projects = [] as { projectId: string; organizationId: string }[],
  runs = [] as { runId: string; projectId: string; status: string }[],
  readinessStatus = 'ready',
  readinessCode = 200,
} = {}) {
  const fetchMock = vi.fn((input: RequestInfo | URL) => {
    const url = String(input);
    if (url.endsWith('/service-identities')) {
      return Promise.resolve(reply(identities));
    }
    if (url.startsWith('/api/projects?')) {
      return Promise.resolve(reply(projects));
    }
    if (url.startsWith('/api/runs?')) {
      return Promise.resolve(reply(runs));
    }
    if (url === '/api/health/ready/summary') {
      return Promise.resolve(
        readinessCode === 200
          ? reply({ status: readinessStatus })
          : reply({ error: 'readiness unavailable' }, readinessCode),
      );
    }
    return Promise.resolve(reply({ error: 'not found' }, 404));
  });
  vi.stubGlobal('fetch', fetchMock);
  return fetchMock;
}

afterEach(() => {
  vi.unstubAllGlobals();
  window.localStorage.clear();
});

describe('OnboardingChecklistCard', () => {
  it('shows real page links and accurate done states from live data', async () => {
    mockFetch({
      identities: [{ serviceIdentityId: 'si_1', status: 'active' }],
      projects: [{ projectId: 'p_one', organizationId: 'org_one' }],
      runs: [{ runId: 'run_1', projectId: 'p_one', status: 'succeeded' }],
      readinessStatus: 'ready',
    });
    render(
      <OnboardingChecklistCard
        {...props}
        organization={organization('org_one', {
          description: 'A real organization',
        })}
        members={[
          owner,
          {
            ...owner,
            userId: 'u_member',
            displayName: 'Member',
            loginName: 'member',
            isOwner: false,
            roles: ['viewer'],
          },
        ]}
      />,
    );

    expect(
      await screen.findByRole('heading', { name: 'Organization setup' }),
    ).toBeInTheDocument();
    await waitFor(() =>
      expect(screen.getAllByText('Done')).toHaveLength(5),
    );
    expect(
      screen.getByRole('link', { name: 'Open organization profile' }),
    ).toHaveAttribute('href', '#profile-heading');
    expect(
      screen.getByRole('link', { name: 'Open members and invitations' }),
    ).toHaveAttribute('href', '#members-heading');
    expect(
      screen.getByRole('link', { name: 'Open service identities' }),
    ).toHaveAttribute('href', '#service-identities-heading');
    expect(screen.getByRole('link', { name: 'Open Settings' })).toHaveAttribute(
      'href',
      '/settings',
    );
    expect(screen.getByRole('link', { name: 'Open Runs' })).toHaveAttribute(
      'href',
      '/runs',
    );
  });

  it('shows incomplete steps and links to create or start work', async () => {
    mockFetch({
      projects: [{ projectId: 'p_one', organizationId: 'org_one' }],
      runs: [],
    });
    render(<OnboardingChecklistCard {...props} />);

    expect(await screen.findByText('Add a short description so members know what this organization is for.')).toBeInTheDocument();
    expect(
      screen.getByText('Invite a teammate or create a local user for the organization.'),
    ).toBeInTheDocument();
    expect(
      screen.getByText(
        'Open Workflows, choose a package and start a run for a project.',
      ),
    ).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Open Workflows' })).toHaveAttribute(
      'href',
      '/',
    );
    await waitFor(() => expect(screen.getAllByText('To do')).toHaveLength(4));
  });

  it('dismisses, persists the dismissal, and returns to the checklist', async () => {
    const user = userEvent.setup();
    mockFetch();
    const { unmount } = render(<OnboardingChecklistCard {...props} />);

    await user.click(await screen.findByRole('button', { name: 'Dismiss checklist' }));
    expect(
      screen.getByText('The setup checklist is hidden for this organization.'),
    ).toBeInTheDocument();
    expect(
      window.localStorage.getItem('storyforge.organization-onboarding.org_one'),
    ).toBe('dismissed');

    unmount();
    render(<OnboardingChecklistCard {...props} />);
    expect(
      screen.getByRole('button', { name: 'Show onboarding checklist' }),
    ).toBeInTheDocument();

    await user.click(
      screen.getByRole('button', { name: 'Show onboarding checklist' }),
    );
    expect(
      screen.getByRole('heading', { name: 'Organization setup' }),
    ).toBeInTheDocument();
    expect(
      window.localStorage.getItem('storyforge.organization-onboarding.org_one'),
    ).toBeNull();
  });

  it('shows unavailable permission and failure states with recovery guidance', async () => {
    mockFetch({ readinessCode: 503 });
    render(
      <OnboardingChecklistCard
        {...props}
        canReadMembers={false}
        canReadServiceIdentities={false}
        canReadProjects={false}
        canUpdateProfile={false}
        canManageMembers={false}
      />,
    );

    expect(
      await screen.findByText(
        'Your session cannot read members or invitations. Ask an administrator for organization.members.read.',
      ),
    ).toBeInTheDocument();
    expect(
      screen.getByText(
        'Your session cannot check member roles or service identities. Ask an administrator for read access.',
      ),
    ).toBeInTheDocument();
    expect(
      screen.getByText(
        'Your session cannot read projects or runs. Open Workflows if you can start a run.',
      ),
    ).toBeInTheDocument();
    expect(
      await screen.findByText(
        'The readiness check did not answer. Open Settings to check the host and runtime.',
      ),
    ).toBeInTheDocument();
    expect(
      screen.getByText(
        'Ask a member with organization.update to add a profile description.',
      ),
    ).toBeInTheDocument();
    await waitFor(() =>
      expect(screen.getAllByText('Unavailable')).toHaveLength(4),
    );
  });

  it('refreshes service identity state when refreshSignal changes', async () => {
    const identities: { serviceIdentityId: string; status: string }[] = [];
    mockFetch({ identities });
    const { rerender } = render(
      <OnboardingChecklistCard {...props} refreshSignal={0} />,
    );

    await waitFor(() => expect(screen.getAllByText('To do')).toHaveLength(4));
    identities.push({ serviceIdentityId: 'si_new', status: 'active' });
    rerender(<OnboardingChecklistCard {...props} refreshSignal={1} />);

    await waitFor(() => expect(screen.getAllByText('Done')).toHaveLength(2));
    expect(
      screen.getByText(
        'Organization roles or a service identity are configured.',
      ),
    ).toBeInTheDocument();
  });

  it('ignores stale checklist responses after the organization changes', async () => {
    let resolveOld!: (response: Response) => void;
    const oldRequest = new Promise<Response>((resolve) => {
      resolveOld = resolve;
    });
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/organizations/org_old/service-identities') {
        return oldRequest;
      }
      if (url === '/api/organizations/org_new/service-identities') {
        return Promise.resolve(reply([]));
      }
      if (url.startsWith('/api/projects?')) {
        return Promise.resolve(reply([]));
      }
      if (url === '/api/health/ready/summary') {
        return Promise.resolve(reply({ status: 'ready' }));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    const { rerender } = render(
      <OnboardingChecklistCard
        {...props}
        organization={organization('org_old')}
      />,
    );
    await waitFor(() =>
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/organizations/org_old/service-identities',
        expect.anything(),
      ),
    );

    rerender(
      <OnboardingChecklistCard
        {...props}
        organization={organization('org_new')}
      />,
    );
    await waitFor(() =>
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/organizations/org_new/service-identities',
        expect.anything(),
      ),
    );
    const accessStep = screen
      .getByText('Set roles or create a service identity')
      .closest('li')!;
    await waitFor(() => expect(accessStep).toHaveTextContent('To do'));

    await act(async () => {
      resolveOld(
        reply([
          { serviceIdentityId: 'si_old', status: 'active' },
          { serviceIdentityId: 'si_old_2', status: 'active' },
        ]),
      );
      await new Promise((resolve) => setTimeout(resolve, 0));
    });

    expect(within(accessStep).getByText('To do')).toBeInTheDocument();
    expect(within(accessStep).queryByText('Done')).not.toBeInTheDocument();
  });
});
