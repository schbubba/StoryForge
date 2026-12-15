import { afterEach, describe, expect, it, vi } from 'vitest';
import { act, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import type { WorkflowRunSummary } from '../api/client';
import { reply } from '../test/reply';
import { RunsPage } from './RunsPage';

const project = {
  projectId: 'project_1',
  name: 'First project',
  description: null,
  status: 'active',
  runCount: 0,
  createdAt: '2026-12-13T00:00:00Z',
  updatedAt: '2026-12-13T00:00:00Z',
};

const packageSummary = {
  id: 'short-drama-episode',
  name: 'Short-drama episode',
  version: '1.0.0',
  description: 'Draft and review one episode.',
  path: 'short-drama-episode',
  metadata: {},
};

const run: WorkflowRunSummary = {
  runId: 'run_1',
  workflowId: 'short-drama-episode',
  workflowVersion: '1.0.0',
  status: 'running',
  error: null,
  createdAt: '2026-12-13T00:00:00Z',
  updatedAt: '2026-12-13T00:00:00Z',
  projectId: 'project_1',
};

function replyFor(url: string, runs: WorkflowRunSummary[]) {
  if (url === '/api/workflows') {
    return Promise.resolve(reply({ packages: [packageSummary], diagnostics: [] }));
  }
  if (url.startsWith('/api/projects?')) {
    return Promise.resolve(reply([project]));
  }
  if (url.startsWith('/api/runs?')) {
    return Promise.resolve(reply(runs));
  }
  return Promise.resolve(reply({ error: 'not found' }, 404));
}

afterEach(() => vi.unstubAllGlobals());

describe('RunsPage', () => {
  it('shows a filtered workflow run with an active indicator', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => replyFor(String(input), [run]));
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={['/runs?workflow=short-drama-episode%401.0.0']}>
        <Routes>
          <Route path="/runs" element={<RunsPage />} />
        </Routes>
      </MemoryRouter>,
    );

    expect(
      await screen.findByText('Recent runs for short-drama-episode@1.0.0.'),
    ).toBeInTheDocument();
    expect(await screen.findByRole('link', { name: 'run_1' })).toBeInTheDocument();
    expect(screen.getByText('1 active run in this list.')).toBeInTheDocument();
    expect(screen.getByText('Active')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'project_1' })).toHaveAttribute(
      'href',
      '/projects/project_1',
    );
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/runs?limit=51&offset=0&workflowId=short-drama-episode&workflowVersion=1.0.0',
      expect.anything(),
    );
  });

  it('applies project and status filters to the API query', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) =>
      replyFor(String(input), [run]),
    );
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={['/runs']}>
        <Routes>
          <Route path="/runs" element={<RunsPage />} />
        </Routes>
      </MemoryRouter>,
    );
    await screen.findByRole('link', { name: 'run_1' });

    await userEvent.selectOptions(screen.getByLabelText('Project'), 'project_1');
    await waitFor(() =>
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/runs?limit=51&offset=0&projectId=project_1',
        expect.anything(),
      ),
    );

    await userEvent.selectOptions(screen.getByLabelText('Status'), 'failed');
    await waitFor(() =>
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/runs?limit=51&offset=0&projectId=project_1&status=failed',
        expect.anything(),
      ),
    );
  });

  it('refreshes active rows in the background', async () => {
    let poll: (() => void) | null = null;
    const intervalSpy = vi
      .spyOn(globalThis, 'setInterval')
      .mockImplementation(((callback: TimerHandler) => {
        poll = callback as () => void;
        return 1 as unknown as number;
      }) as typeof setInterval);
    let polled = false;
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/runs?limit=51&offset=0') {
        return Promise.resolve(reply([run]));
      }
      if (url === '/api/runs?limit=50&offset=0') {
        polled = true;
        return Promise.resolve(reply([{ ...run, status: 'succeeded' }]));
      }
      return replyFor(url, []);
    });
    vi.stubGlobal('fetch', fetchMock);

    try {
      render(
        <MemoryRouter initialEntries={['/runs']}>
          <Routes>
            <Route path="/runs" element={<RunsPage />} />
          </Routes>
        </MemoryRouter>,
      );
      await screen.findByRole('link', { name: 'run_1' });
      expect(screen.getByText('1 active run in this list.')).toBeInTheDocument();
      expect(poll).not.toBeNull();

      act(() => poll?.());
      await waitFor(() => expect(polled).toBe(true));
      await waitFor(() =>
        expect(
          screen.queryByText('1 active run in this list.'),
        ).not.toBeInTheDocument(),
      );
      expect(screen.getAllByText('Succeeded').length).toBeGreaterThan(0);
    } finally {
      intervalSpy.mockRestore();
    }
  });

  it('loads more runs without duplicates', async () => {
    const firstPage = Array.from({ length: 51 }, (_, index) => ({
      ...run,
      runId: `run_${index + 1}`,
      status: 'succeeded' as const,
      projectId: null,
    }));
    const secondPage = [
      { ...run, runId: 'run_51', status: 'succeeded' as const, projectId: null },
    ];
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/workflows') {
        return Promise.resolve(reply({ packages: [packageSummary], diagnostics: [] }));
      }
      if (url.startsWith('/api/projects?')) {
        return Promise.resolve(reply([project]));
      }
      if (url === '/api/runs?limit=51&offset=0') {
        return Promise.resolve(reply(firstPage));
      }
      if (url === '/api/runs?limit=51&offset=50') {
        return Promise.resolve(reply(secondPage));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={['/runs']}>
        <Routes>
          <Route path="/runs" element={<RunsPage />} />
        </Routes>
      </MemoryRouter>,
    );

    expect(await screen.findByText('Showing 50 runs.')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Load more' }));
    await waitFor(() =>
      expect(screen.getByText('Showing 51 runs.')).toBeInTheDocument(),
    );
    expect(screen.getAllByRole('link', { name: /^run_/ })).toHaveLength(51);
  });
});
