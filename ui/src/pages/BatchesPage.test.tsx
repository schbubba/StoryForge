import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import type { BatchSummary } from '../api/client';
import { reply } from '../test/reply';
import { BatchesPage } from './BatchesPage';

const project = {
  projectId: 'project_1',
  name: 'First project',
  description: null,
  status: 'active',
  runCount: 0,
  createdAt: '2026-12-13T00:00:00Z',
  updatedAt: '2026-12-13T00:00:00Z',
};

const batch: BatchSummary = {
  batchId: 'batch_1',
  workflowId: 'short-drama-episode',
  workflowVersion: '1.0.0',
  projectId: 'project_1',
  status: 'running',
  runCount: 2,
  createdAt: '2026-12-13T00:00:00Z',
};

function replyFor(url: string) {
  if (url.startsWith('/api/projects?')) {
    return Promise.resolve(reply([project]));
  }
  if (url.startsWith('/api/batches?')) {
    return Promise.resolve(reply([batch]));
  }
  return Promise.resolve(reply({ error: 'not found' }, 404));
}

afterEach(() => vi.unstubAllGlobals());

describe('BatchesPage', () => {
  it('lists batches with child count and active indicator', async () => {
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => replyFor(String(input))));

    render(
      <MemoryRouter initialEntries={['/batches']}>
        <Routes>
          <Route path="/batches" element={<BatchesPage />} />
        </Routes>
      </MemoryRouter>,
    );

    expect(await screen.findByRole('link', { name: 'batch_1' })).toHaveAttribute(
      'href',
      '/batches/batch_1',
    );
    expect(screen.getByText('1 active batch in this list.')).toBeInTheDocument();
    expect(screen.getByText('Active')).toBeInTheDocument();
    expect(screen.getByText('2')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'project_1' })).toHaveAttribute(
      'href',
      '/projects/project_1',
    );
  });

  it('applies project and status filters to the API query', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => replyFor(String(input)));
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={['/batches']}>
        <Routes>
          <Route path="/batches" element={<BatchesPage />} />
        </Routes>
      </MemoryRouter>,
    );
    await screen.findByRole('link', { name: 'batch_1' });

    await userEvent.selectOptions(screen.getByLabelText('Project'), 'project_1');
    await waitFor(() =>
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/batches?limit=51&offset=0&projectId=project_1',
        expect.anything(),
      ),
    );

    await userEvent.selectOptions(screen.getByLabelText('Status'), 'failed');
    await waitFor(() =>
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/batches?limit=51&offset=0&projectId=project_1&status=failed',
        expect.anything(),
      ),
    );
  });
});
