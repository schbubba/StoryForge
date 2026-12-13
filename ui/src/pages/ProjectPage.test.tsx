import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { reply } from '../test/reply';
import { ProjectPage } from './ProjectPage';

const detail = {
  projectId: 'project_1',
  name: 'First project',
  description: 'One body of work.',
  status: 'active',
  createdAt: '2026-12-13T00:00:00Z',
  updatedAt: '2026-12-13T00:00:00Z',
};

afterEach(() => vi.unstubAllGlobals());

describe('ProjectPage', () => {
  it('shows only the runs of this project', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/projects/project_1') {
        return Promise.resolve(reply(detail));
      }
      if (url === '/api/runs?limit=500') {
        return Promise.resolve(
          reply([
            {
              runId: 'run_inside',
              workflowId: 'short-drama-episode',
              workflowVersion: '1.0.0',
              status: 'queued',
              error: null,
              createdAt: '2026-12-13T00:00:00Z',
              updatedAt: '2026-12-13T00:00:00Z',
              projectId: 'project_1',
            },
            {
              runId: 'run_other',
              workflowId: 'example-story',
              workflowVersion: '1.0.0',
              status: 'queued',
              error: null,
              createdAt: '2026-12-13T00:00:00Z',
              updatedAt: '2026-12-13T00:00:00Z',
              projectId: 'project_2',
            },
          ]),
        );
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={['/projects/project_1']}>
        <Routes>
          <Route path="/projects/:projectId" element={<ProjectPage />} />
        </Routes>
      </MemoryRouter>,
    );

    expect(await screen.findByText('First project')).toBeInTheDocument();
    expect(await screen.findByText('run_inside')).toBeInTheDocument();
    expect(screen.queryByText('run_other')).not.toBeInTheDocument();
  });
});
