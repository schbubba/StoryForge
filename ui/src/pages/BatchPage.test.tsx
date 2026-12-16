import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import type { BatchDetail } from '../api/client';
import { reply } from '../test/reply';
import { BatchPage } from './BatchPage';

const batch: BatchDetail = {
  batchId: 'batch_1',
  workflowId: 'short-drama-episode',
  workflowVersion: '1.0.0',
  projectId: 'project_1',
  status: 'running',
  createdAt: '2026-12-13T00:00:00Z',
  runs: [
    { runId: 'run_1', status: 'running' },
    { runId: 'run_2', status: 'queued' },
  ],
};

function renderBatch() {
  return render(
    <MemoryRouter initialEntries={['/batches/batch_1']}>
      <Routes>
        <Route path="/batches/:batchId" element={<BatchPage />} />
      </Routes>
    </MemoryRouter>,
  );
}

afterEach(() => vi.unstubAllGlobals());

describe('BatchPage', () => {
  it('shows batch details and child-run links', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(reply(batch)));

    renderBatch();

    expect(await screen.findByRole('link', { name: 'run_1' })).toHaveAttribute(
      'href',
      '/runs/run_1',
    );
    expect(screen.getByRole('link', { name: 'run_2' })).toHaveAttribute(
      'href',
      '/runs/run_2',
    );
    expect(screen.getByText('Cancel batch')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Start batch' })).toHaveAttribute(
      'href',
      '/batches?create=1',
    );
  });

  it('asks for confirmation and cancels a batch', async () => {
    const cancelled: BatchDetail = { ...batch, status: 'cancelled' };
    let cancelledRequest = false;
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/batches/batch_1/cancel') {
        cancelledRequest = true;
        return Promise.resolve(reply(cancelled));
      }
      if (url === '/api/auth/me') {
        return Promise.resolve(
          reply({ mode: 'Local', actor: 'owner', scopes: ['read', 'run'], kind: 'local' }),
        );
      }
      return Promise.resolve(reply(cancelledRequest ? cancelled : batch));
    });
    vi.stubGlobal('fetch', fetchMock);

    renderBatch();
    await screen.findByText('Cancel batch');
    await userEvent.click(screen.getByRole('button', { name: 'Cancel batch' }));
    expect(screen.getByRole('dialog')).toHaveTextContent(
      'This cancels child runs that are still queued.',
    );
    await userEvent.click(screen.getByRole('button', { name: 'Yes, cancel batch' }));

    await waitFor(() =>
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/batches/batch_1/cancel',
        expect.objectContaining({ method: 'POST' }),
      ),
    );
    expect(
      await screen.findByText(
        'This batch has finished. No cancel action is available.',
      ),
    ).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Cancel batch' })).not.toBeInTheDocument();
  });

  it('keeps cancel available for an empty batch', async () => {
    const empty: BatchDetail = { ...batch, status: 'empty', runs: [] };
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(reply(empty)));

    renderBatch();

    expect(await screen.findByText('Cancel batch')).toBeInTheDocument();
    expect(screen.getByText('This batch has no child runs.')).toBeInTheDocument();
  });

  it('shows a refused cancel and refreshes the batch state', async () => {
    const finished: BatchDetail = { ...batch, status: 'succeeded' };
    let refused = false;
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/batches/batch_1/cancel') {
        refused = true;
        return Promise.resolve(
          reply({ error: 'Batch already finished.' }, 409, {
            'X-Request-Id': 'req_batch',
          }),
        );
      }
      if (url === '/api/auth/me') {
        return Promise.resolve(
          reply({ mode: 'Local', actor: 'owner', scopes: ['read', 'run'], kind: 'local' }),
        );
      }
      return Promise.resolve(reply(refused ? finished : batch));
    });
    vi.stubGlobal('fetch', fetchMock);

    renderBatch();
    await screen.findByText('Cancel batch');
    await userEvent.click(screen.getByRole('button', { name: 'Cancel batch' }));
    await userEvent.click(screen.getByRole('button', { name: 'Yes, cancel batch' }));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Batch already finished.');
    expect(alert).toHaveTextContent('req_batch');
    expect(
      await screen.findByText(
        'This batch has finished. No cancel action is available.',
      ),
    ).toBeInTheDocument();
  });
});
