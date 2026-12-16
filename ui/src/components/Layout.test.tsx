import { describe, expect, it } from 'vitest';
import { act, render, screen, waitFor } from '@testing-library/react';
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
    const workflows = screen.getByRole('link', { name: 'Workflows' });
    const projects = screen.getByRole('link', { name: 'Projects' });

    expect(skip).toHaveAttribute('href', '#main-content');
    expect(screen.getByRole('main')).toHaveAttribute('id', 'main-content');
    expect(workflows).toHaveAttribute('aria-current', 'page');

    await user.tab();
    expect(skip).toHaveFocus();
    await user.tab();
    expect(brand).toHaveFocus();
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
