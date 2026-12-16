import { describe, expect, it, vi } from 'vitest';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { Layout } from './Layout';

function Shell() {
  return (
    <Routes>
      <Route element={<Layout />}>
        <Route index element={<h1>Workflows</h1>} />
        <Route path="projects" element={<h1>Projects</h1>} />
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
    expect(within(nav).getAllByRole('link')).toHaveLength(7);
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
