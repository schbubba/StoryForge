import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import type { WorkflowRunDetail } from '../api/client';
import { reply } from '../test/reply';
import { RunPage } from './RunPage';

const waiting: WorkflowRunDetail = {
  runId: 'run_1',
  workflowId: 'short-drama-episode',
  workflowVersion: '1.0.0',
  status: 'waiting_for_approval',
  error: null,
  createdAt: '2026-12-12T00:00:00Z',
  updatedAt: '2026-12-12T00:01:00Z',
  steps: [
    {
      stepId: 'draft',
      attempt: 1,
      status: 'succeeded',
      outputs: ['text'],
      diagnostics: [],
      provider: 'mock',
      model: 'mock-text',
      requestId: 'req-1',
    },
  ],
  approvals: [],
  pendingStepId: 'review',
  pendingPrompt: 'Approve the draft?',
  pendingInputs: ['subject'],
};

const running: WorkflowRunDetail = {
  ...waiting,
  status: 'running',
  pendingStepId: null,
  approvals: [
    {
      stepId: 'review',
      decision: 'approved',
      actor: 'local',
      note: null,
      decidedAt: '2026-12-12T00:02:00Z',
      round: 1,
    },
  ],
};

function renderRun() {
  return render(
    <MemoryRouter initialEntries={['/runs/run_1']}>
      <Routes>
        <Route path="/runs/:runId" element={<RunPage />} />
      </Routes>
    </MemoryRouter>,
  );
}

afterEach(() => vi.unstubAllGlobals());

describe('RunPage', () => {
  it('shows the steps and asks for a decision on a waiting run', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(reply(waiting)));

    renderRun();

    expect(await screen.findByText('draft')).toBeInTheDocument();
    expect(screen.getByText('Approval needed')).toBeInTheDocument();
    expect(screen.getByText('Approve the draft?')).toBeInTheDocument();
    expect(screen.getByText('Covers: subject.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Approve' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Reject' })).toBeInTheDocument();
    expect(screen.getByText('text')).toBeInTheDocument();
  });

  it('sends an approval decision and shows the resumed run', async () => {
    let decided = false;
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      if (String(input).endsWith('/decision')) {
        decided = true;
        return Promise.resolve(reply(running));
      }
      return Promise.resolve(reply(decided ? running : waiting));
    });
    vi.stubGlobal('fetch', fetchMock);

    renderRun();
    await screen.findByText('Approval needed');

    await userEvent.type(screen.getByRole('textbox'), 'Looks good');
    await userEvent.click(screen.getByRole('button', { name: 'Approve' }));

    await waitFor(() =>
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/runs/run_1/steps/review/decision',
        expect.objectContaining({
          method: 'POST',
          body: JSON.stringify({ decision: 'approved', note: 'Looks good' }),
        }),
      ),
    );
    expect(await screen.findByText('Running')).toBeInTheDocument();
    expect(screen.queryByText('Approval needed')).not.toBeInTheDocument();
  });
});
