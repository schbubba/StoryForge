import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { reply } from '../test/reply';
import { RunsPage } from './RunsPage';

afterEach(() => vi.unstubAllGlobals());

describe('RunsPage', () => {
  it('asks the host for the selected workflow runs', async () => {
    const fetchMock = vi.fn(() =>
      Promise.resolve(
        reply([
          {
            runId: 'run_1',
            workflowId: 'short-drama-episode',
            workflowVersion: '1.0.0',
            status: 'succeeded',
            error: null,
            createdAt: '2026-12-13T00:00:00Z',
            updatedAt: '2026-12-13T00:00:00Z',
          },
        ]),
      ),
    );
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
    expect(await screen.findByText('short-drama-episode@1.0.0')).toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/runs?limit=50&offset=0&workflowId=short-drama-episode&workflowVersion=1.0.0',
      expect.anything(),
    );
  });
});
