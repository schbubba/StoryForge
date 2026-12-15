import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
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
      if (url === '/api/projects?includeArchived=false&limit=200') {
        return Promise.resolve(reply([active]));
      }
      if (url === '/api/projects?includeArchived=true&limit=200') {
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
      if (url === '/api/projects?includeArchived=false&limit=200') {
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

  it('reloads instead of re-creating when the post-create refresh fails', async () => {
    let listCalls = 0;
    let postCalls = 0;
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/projects?includeArchived=false&limit=200') {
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
      if (url === '/api/projects?includeArchived=false&limit=200') {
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
