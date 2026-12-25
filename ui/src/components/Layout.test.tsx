import { describe, expect, it, vi } from 'vitest';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { Layout } from './Layout';
import { OrganizationProvider } from '../lib/organizationContext';
import { reply } from '../test/reply';

function Shell() {
  return (
    <Routes>
      <Route element={<Layout />}>
        <Route index element={<h1>Workflows</h1>} />
        <Route path="projects" element={<h1>Projects</h1>} />
        <Route
          path="projects/:projectId"
          element={<h1>Project detail</h1>}
        />
        <Route path="runs" element={<h1>Runs</h1>} />
        <Route path="runs/:runId" element={<h1>Run detail</h1>} />
        <Route path="batches" element={<h1>Batches</h1>} />
        <Route path="batches/:batchId" element={<h1>Batch detail</h1>} />
        <Route path="operations" element={<h1>Operations today</h1>} />
        <Route
          path="operations/:operationId"
          element={<h1>Operation detail</h1>}
        />
      </Route>
    </Routes>
  );
}

function renderShell() {
  return render(
    <MemoryRouter initialEntries={['/']}>
      <Shell />
    </MemoryRouter>,
  );
}

describe('Layout', () => {
  it('keeps skip link, active navigation and keyboard focus order usable across routes', async () => {
    const user = userEvent.setup();
    renderShell();

    const skip = screen.getByRole('link', { name: 'Skip to main content' });
    const brand = screen.getByRole('link', { name: 'StoryForge' });
    const menu = screen.getByRole('button', { name: 'Menu' });
    const workflows = screen.getByRole('link', { name: 'Workflows' });
    const projects = screen.getByRole('link', { name: 'Projects' });
    const nav = screen.getByRole('navigation', { name: 'Primary navigation' });

    expect(skip).toHaveAttribute('href', '#main-content');
    expect(screen.getByRole('main')).toHaveAttribute('id', 'main-content');
    expect(menu).toHaveAttribute('aria-expanded', 'false');
    expect(menu).toHaveAttribute('aria-controls', 'primary-navigation');
    expect(within(menu).getByText('Workflows')).toBeInTheDocument();
    expect(nav).toHaveAttribute('id', 'primary-navigation');
    expect(nav).toHaveAttribute('data-open', 'false');
    expect(within(nav).getAllByRole('link')).toHaveLength(10);
    expect(workflows).toHaveAttribute('aria-current', 'page');

    await user.tab();
    expect(skip).toHaveFocus();
    await user.tab();
    expect(brand).toHaveFocus();
    await user.tab();
    expect(menu).toHaveFocus();
    await user.tab();
    expect(workflows).toHaveFocus();
    await user.tab();
    expect(projects).toHaveFocus();

    await user.click(projects);
    expect(
      await screen.findByRole('heading', { name: 'Projects' }),
    ).toBeInTheDocument();
    await waitFor(() => expect(screen.getByRole('main')).toHaveFocus());
    expect(screen.getByRole('link', { name: 'Projects' })).toHaveAttribute(
      'aria-current',
      'page',
    );
    expect(within(menu).getByText('Projects')).toBeInTheDocument();
  });

  it('toggles the navigation menu and closes it with Escape or outside click', async () => {
    const user = userEvent.setup();
    renderShell();

    const menu = screen.getByRole('button', { name: 'Menu' });
    const nav = screen.getByRole('navigation', { name: 'Primary navigation' });

    await user.click(menu);
    expect(menu).toHaveAttribute('aria-expanded', 'true');
    expect(nav).toHaveAttribute('data-open', 'true');
    expect(within(nav).getByRole('link', { name: 'Settings' })).toBeInTheDocument();

    await user.keyboard('{Escape}');
    expect(menu).toHaveAttribute('aria-expanded', 'false');
    expect(nav).toHaveAttribute('data-open', 'false');
    expect(menu).toHaveFocus();

    await user.click(menu);
    expect(menu).toHaveAttribute('aria-expanded', 'true');
    await user.click(screen.getByRole('heading', { name: 'Workflows' }));
    expect(menu).toHaveAttribute('aria-expanded', 'false');
    expect(nav).toHaveAttribute('data-open', 'false');
    expect(menu).toHaveFocus();

    await user.click(menu);
    await user.click(menu);
    expect(menu).toHaveAttribute('aria-expanded', 'false');
    expect(menu).toHaveFocus();
  });

  it('closes the navigation menu on route change and keeps main focus', async () => {
    const user = userEvent.setup();
    renderShell();

    const menu = screen.getByRole('button', { name: 'Menu' });
    const nav = screen.getByRole('navigation', { name: 'Primary navigation' });

    await user.click(menu);
    expect(menu).toHaveAttribute('aria-expanded', 'true');
    await user.click(within(nav).getByRole('link', { name: 'Projects' }));

    expect(
      await screen.findByRole('heading', { name: 'Projects' }),
    ).toBeInTheDocument();
    expect(menu).toHaveAttribute('aria-expanded', 'false');
    expect(nav).toHaveAttribute('data-open', 'false');
    await waitFor(() => expect(screen.getByRole('main')).toHaveFocus());
    expect(menu).not.toHaveFocus();
  });

  it('returns focus to the menu button when the current route link is selected', async () => {
    const user = userEvent.setup();
    renderShell();

    const menu = screen.getByRole('button', { name: 'Menu' });
    const nav = screen.getByRole('navigation', { name: 'Primary navigation' });

    await user.click(menu);
    await user.click(within(nav).getByRole('link', { name: 'Workflows' }));

    expect(menu).toHaveAttribute('aria-expanded', 'false');
    expect(nav).toHaveAttribute('data-open', 'false');
    expect(menu).toHaveFocus();
  });

  it('closes the mobile menu when the viewport widens past 800px', async () => {
    const listeners = new Set<(event: MediaQueryListEvent) => void>();
    const mediaQuery = {
      matches: true,
      media: '(max-width: 800px)',
      addEventListener: vi.fn(
        (_event: string, listener: (event: MediaQueryListEvent) => void) => {
          listeners.add(listener);
        },
      ),
      removeEventListener: vi.fn(
        (_event: string, listener: (event: MediaQueryListEvent) => void) => {
          listeners.delete(listener);
        },
      ),
    } as unknown as MediaQueryList;
    vi.stubGlobal(
      'matchMedia',
      vi.fn(() => mediaQuery),
    );
    try {
      const user = userEvent.setup();
      renderShell();

      const menu = screen.getByRole('button', { name: 'Menu' });
      const nav = screen.getByRole('navigation', { name: 'Primary navigation' });

      await user.click(menu);
      expect(menu).toHaveAttribute('aria-expanded', 'true');
      expect(nav).toHaveAttribute('data-open', 'true');

      act(() => {
        for (const listener of listeners) {
          listener({ matches: false } as MediaQueryListEvent);
        }
      });

      expect(menu).toHaveAttribute('aria-expanded', 'false');
      expect(nav).toHaveAttribute('data-open', 'false');
    } finally {
      vi.unstubAllGlobals();
    }
  });

  it('moves focus to main when the skip link is activated', async () => {
    const user = userEvent.setup();
    renderShell();

    await user.click(screen.getByRole('link', { name: 'Skip to main content' }));

    expect(screen.getByRole('main')).toHaveFocus();
  });

  it('switches the active organization from the header selector', async () => {
    const user = userEvent.setup();
    const identity = {
      mode: 'Network',
      actor: 'owner',
      scopes: ['read', 'admin'],
      kind: 'owner',
      userId: 'u_owner',
      displayName: 'Owner',
      activeOrganizationId: 'org_one',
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
    const switchedIdentity = {
      ...identity,
      activeOrganizationId: 'org_two',
      organizations: identity.organizations.map((item) => ({
        ...item,
        isActive: item.organizationId === 'org_two',
      })),
    };
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/organizations/active' && init?.method === 'PUT') {
        return Promise.resolve(reply(switchedIdentity.organizations[1]));
      }
      if (url === '/api/auth/me') {
        return Promise.resolve(reply(switchedIdentity));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={['/']}>
        <OrganizationProvider identity={identity}>
          <Shell />
        </OrganizationProvider>
      </MemoryRouter>,
    );

    const select = screen.getByLabelText('Active organization');
    expect(select).toHaveValue('org_one');
    await user.selectOptions(select, 'org_two');
    await waitFor(() => expect(select).toHaveValue('org_two'));
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/organizations/active',
      expect.objectContaining({
        method: 'PUT',
        body: JSON.stringify({ organizationId: 'org_two' }),
      }),
    );
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/auth/me',
      expect.anything(),
    );
  });

  it.each([
    ['/projects/project_one', 'Project detail', 'Projects'],
    ['/runs/run_one', 'Run detail', 'Runs'],
    ['/batches/batch_one', 'Batch detail', 'Batches'],
    ['/operations/op_one', 'Operation detail', 'Operations today'],
  ])(
    'redirects safely from %s when the active organization changes',
    async (detailPath, detailHeading, listHeading) => {
      const user = userEvent.setup();
      let activeOrganizationId = 'org_one';
      const organizations = [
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
      ];
      const identity = {
        mode: 'Network',
        actor: 'owner',
        scopes: ['read', 'admin'],
        kind: 'owner',
        userId: 'u_owner',
        displayName: 'Owner',
        activeOrganizationId,
        organizations: organizations.map((item) => ({
          ...item,
          isActive: item.organizationId === activeOrganizationId,
        })),
      };
      const fetchMock = vi.fn(
        (input: RequestInfo | URL, init?: RequestInit) => {
          const url = String(input);
          if (url === '/api/organizations/active' && init?.method === 'PUT') {
            const body = JSON.parse(String(init.body)) as {
              organizationId: string;
            };
            activeOrganizationId = body.organizationId;
            return Promise.resolve(
              reply(
                organizations.find(
                  (item) => item.organizationId === activeOrganizationId,
                ),
              ),
            );
          }
          if (url === '/api/auth/me') {
            return Promise.resolve(
              reply({
                ...identity,
                activeOrganizationId,
                organizations: organizations.map((item) => ({
                  ...item,
                  isActive: item.organizationId === activeOrganizationId,
                })),
              }),
            );
          }
          return Promise.resolve(reply({ error: 'not found' }, 404));
        },
      );
      vi.stubGlobal('fetch', fetchMock);

      render(
        <MemoryRouter initialEntries={[detailPath]}>
          <OrganizationProvider identity={identity}>
            <Shell />
          </OrganizationProvider>
        </MemoryRouter>,
      );

      expect(
        await screen.findByRole('heading', { name: detailHeading }),
      ).toBeInTheDocument();
      await user.selectOptions(
        screen.getByLabelText('Active organization'),
        'org_two',
      );
      expect(
        await screen.findByRole('heading', { name: listHeading }),
      ).toBeInTheDocument();
      expect(
        screen.queryByRole('heading', { name: detailHeading }),
      ).not.toBeInTheDocument();
    },
  );

  it('announces offline and online changes', async () => {
    renderShell();

    expect(screen.queryByText(/You are offline/)).not.toBeInTheDocument();
    act(() => window.dispatchEvent(new Event('offline')));
    expect(await screen.findByRole('status')).toHaveTextContent(
      /You are offline/,
    );
    act(() => window.dispatchEvent(new Event('online')));
    await waitFor(() =>
      expect(screen.queryByRole('status')).not.toBeInTheDocument(),
    );
  });
});
