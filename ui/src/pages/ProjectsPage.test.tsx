import { afterEach, describe, expect, it, vi } from 'vitest';
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { reply } from '../test/reply';
import { ProjectsPage } from './ProjectsPage';

const active = {
  projectId: 'project_1',
  name: 'First project',
  description: 'One body of work.',
  status: 'active',
  runCount: 2,
  createdAt: '2026-12-13T00:00:00Z',
  updatedAt: '2026-12-13T00:00:00Z',
};

const archived = {
  ...active,
  projectId: 'project_2',
  name: 'Old project',
  status: 'archived',
  runCount: 0,
};

afterEach(() => vi.unstubAllGlobals());

describe('ProjectsPage', () => {
  it('lists active projects and shows archived ones on request', async () => {
    let includeArchived = false;
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/projects?includeArchived=false&limit=51') {
        return Promise.resolve(reply([active]));
      }
      if (url === '/api/projects?includeArchived=true&limit=51') {
        includeArchived = true;
        return Promise.resolve(reply([active, archived]));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={['/projects']}>
        <Routes>
          <Route path="/projects" element={<ProjectsPage />} />
          <Route path="/projects/:projectId" element={<p>project page</p>} />
        </Routes>
      </MemoryRouter>,
    );

    expect(await screen.findByText('First project')).toBeInTheDocument();
    expect(screen.queryByText('Old project')).not.toBeInTheDocument();

    await userEvent.click(screen.getByLabelText(/show archived projects/i));

    expect(await screen.findByText('Old project')).toBeInTheDocument();
    expect(includeArchived).toBe(true);
  });

  it('creates a project with a description', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/projects?includeArchived=false&limit=51') {
        return Promise.resolve(reply([]));
      }
      if (url === '/api/projects' && init?.method === 'POST') {
        return Promise.resolve(reply(active, 201));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={['/projects']}>
        <Routes>
          <Route path="/projects" element={<ProjectsPage />} />
        </Routes>
      </MemoryRouter>,
    );

    await userEvent.type(await screen.findByLabelText(/name/i), 'First project');
    await userEvent.type(screen.getByLabelText(/description/i), 'One body of work.');
    await userEvent.click(screen.getByRole('button', { name: /create project/i }));

    await waitFor(() =>
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/projects',
        expect.objectContaining({
          method: 'POST',
          body: expect.stringContaining('"name":"First project"'),
        }),
      ),
    );
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/projects',
      expect.objectContaining({
        body: expect.stringContaining('"description":"One body of work."'),
      }),
    );
  });

  it('hides the create form when the session cannot create projects', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/me') {
        return Promise.resolve(
          reply({
            mode: 'Network',
            actor: 'viewer',
            scopes: ['read', 'run', 'admin'],
            permissions: ['project.read', 'workflow.read', 'artifact.read'],
            kind: 'user',
          }),
        );
      }
      if (url.startsWith('/api/projects?')) {
        return Promise.resolve(reply([active]));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={['/projects']}>
        <Routes>
          <Route path="/projects" element={<ProjectsPage />} />
        </Routes>
      </MemoryRouter>,
    );

    expect(await screen.findByText('First project')).toBeInTheDocument();
    expect(
      await screen.findByText(
        'Creating a project needs the project.create permission.',
      ),
    ).toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Create project' }),
    ).not.toBeInTheDocument();
  });

  it('shows a loading state and then the empty state', async () => {
    let resolveList: ((value: Response) => void) | undefined;
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      if (String(input) === '/api/auth/me') {
        return Promise.resolve(reply({ mode: 'Local', actor: 'owner', scopes: ['read', 'run'], kind: 'owner' }));
      }
      return new Promise<Response>((resolve) => {
        resolveList = resolve;
      });
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={['/projects']}>
        <Routes>
          <Route path="/projects" element={<ProjectsPage />} />
        </Routes>
      </MemoryRouter>,
    );

    expect(screen.getByText('Loading projects…')).toBeInTheDocument();
    await act(async () => {
      resolveList?.(reply([]));
    });
    expect(
      await screen.findByText('No active projects. Create one above.'),
    ).toBeInTheDocument();
    expect(screen.queryByText('Loading projects…')).not.toBeInTheDocument();
  });

  it('loads the next page and shows the project count', async () => {
    const firstPage = Array.from({ length: 51 }, (_, index) => ({
      ...active,
      projectId: `project_${index + 1}`,
      name: `Project ${index + 1}`,
    }));
    const extraRow = firstPage[50];
    const secondPage = [
      { ...active, projectId: 'project_51', name: 'Project 51' },
    ];
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/projects?includeArchived=false&limit=51') {
        return Promise.resolve(reply(firstPage));
      }
      if (url === '/api/projects?includeArchived=false&limit=51&offset=50') {
        return Promise.resolve(reply(secondPage));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={['/projects']}>
        <Routes>
          <Route path="/projects" element={<ProjectsPage />} />
        </Routes>
      </MemoryRouter>,
    );

    expect(await screen.findByText('Project 50')).toBeInTheDocument();
    expect(screen.queryByText('Project 51')).not.toBeInTheDocument();
    expect(extraRow.name).toBe('Project 51');
    expect(screen.getByText(/Showing 50 projects/)).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Load more projects' }));

    expect(await screen.findByText('Project 51')).toBeInTheDocument();
    expect(screen.getByText(/Showing 51 projects/)).toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Load more projects' }),
    ).not.toBeInTheDocument();
  });

  it('hides load more when the server returns exactly 50 rows', async () => {
    const firstPage = Array.from({ length: 50 }, (_, index) => ({
      ...active,
      projectId: `project_${index + 1}`,
      name: `Project ${index + 1}`,
    }));
    vi.stubGlobal(
      'fetch',
      vi.fn(() => Promise.resolve(reply(firstPage))),
    );

    render(
      <MemoryRouter initialEntries={['/projects']}>
        <Routes>
          <Route path="/projects" element={<ProjectsPage />} />
        </Routes>
      </MemoryRouter>,
    );

    expect(await screen.findByText('Project 50')).toBeInTheDocument();
    expect(screen.getByText(/Showing 50 projects/)).toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Load more projects' }),
    ).not.toBeInTheDocument();
  });

  it('keeps load more busy and retries a failed page', async () => {
    const firstPage = Array.from({ length: 51 }, (_, index) => ({
      ...active,
      projectId: `project_${index + 1}`,
      name: `Project ${index + 1}`,
    }));
    let pageCalls = 0;
    let resolveMore: ((value: Response) => void) | undefined;
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/projects?includeArchived=false&limit=51') {
        return Promise.resolve(reply(firstPage));
      }
      if (url === '/api/projects?includeArchived=false&limit=51&offset=50') {
        pageCalls += 1;
        return new Promise<Response>((resolve) => {
          resolveMore = resolve;
        });
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={['/projects']}>
        <Routes>
          <Route path="/projects" element={<ProjectsPage />} />
        </Routes>
      </MemoryRouter>,
    );

    const more = await screen.findByRole('button', {
      name: 'Load more projects',
    });
    fireEvent.click(more);
    expect(await screen.findByRole('button', { name: 'Loading more…' })).toBeDisabled();
    fireEvent.click(screen.getByRole('button', { name: 'Loading more…' }));
    expect(pageCalls).toBe(1);

    await act(async () => {
      resolveMore?.(
        reply({ error: 'More failed.' }, 500, { 'X-Request-Id': 'req_more' }),
      );
    });
    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('More failed.');
    expect(alert).toHaveTextContent('req_more');

    pageCalls = 0;
    fireEvent.click(screen.getByRole('button', { name: 'Try again' }));
    await waitFor(() => expect(pageCalls).toBe(1));
    await act(async () => {
      resolveMore?.(
        reply([{ ...active, projectId: 'project_51', name: 'Project 51' }]),
      );
    });
    expect(await screen.findByText('Project 51')).toBeInTheDocument();
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it('reloads instead of re-creating when the post-create refresh fails', async () => {
    let listCalls = 0;
    let postCalls = 0;
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/projects?includeArchived=false&limit=51') {
        listCalls += 1;
        if (listCalls === 2) {
          return Promise.resolve(
            reply({ error: 'List failed.' }, 500, { 'X-Request-Id': 'req_list' }),
          );
        }
        return Promise.resolve(reply(listCalls === 1 ? [] : [active]));
      }
      if (url === '/api/projects' && init?.method === 'POST') {
        postCalls += 1;
        return Promise.resolve(reply(active, 201));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={['/projects']}>
        <Routes>
          <Route path="/projects" element={<ProjectsPage />} />
        </Routes>
      </MemoryRouter>,
    );

    await userEvent.type(await screen.findByLabelText(/name/i), 'First project');
    await userEvent.click(screen.getByRole('button', { name: /create project/i }));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('List failed.');
    expect(alert).toHaveTextContent('req_list');
    await userEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(await screen.findByText('First project')).toBeInTheDocument();
    expect(postCalls).toBe(1);
    expect(listCalls).toBe(3);
  });

  it('shows a validation error without a retry button', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(reply([])));

    render(
      <MemoryRouter initialEntries={['/projects']}>
        <Routes>
          <Route path="/projects" element={<ProjectsPage />} />
        </Routes>
      </MemoryRouter>,
    );

    await userEvent.type(await screen.findByLabelText(/name/i), '   ');
    await userEvent.click(screen.getByRole('button', { name: /create project/i }));

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'A project name is required.',
    );
    expect(screen.queryByRole('button', { name: 'Try again' })).not.toBeInTheDocument();
  });

  it('retries a failed project creation from the error notice', async () => {
    let fail = true;
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/projects?includeArchived=false&limit=51') {
        return Promise.resolve(reply([]));
      }
      if (url === '/api/projects' && init?.method === 'POST') {
        if (fail) {
          fail = false;
          return Promise.resolve(
            reply({ error: 'Save failed.' }, 500, { 'X-Request-Id': 'req_create' }),
          );
        }
        return Promise.resolve(reply(active, 201));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={['/projects']}>
        <Routes>
          <Route path="/projects" element={<ProjectsPage />} />
        </Routes>
      </MemoryRouter>,
    );

    await userEvent.type(await screen.findByLabelText(/name/i), 'First project');
    await userEvent.click(screen.getByRole('button', { name: /create project/i }));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Save failed.');
    expect(alert).toHaveTextContent('req_create');
    await userEvent.click(screen.getByRole('button', { name: 'Try again' }));
    await waitFor(() =>
      expect(
        fetchMock.mock.calls.filter(
          ([url, init]) => String(url) === '/api/projects' && init?.method === 'POST',
        ),
      ).toHaveLength(2),
    );
  });
});
