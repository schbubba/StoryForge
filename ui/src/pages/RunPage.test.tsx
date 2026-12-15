import { afterEach, describe, expect, it, vi } from 'vitest';
import { act, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes, useNavigate } from 'react-router-dom';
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

class FakeEventSource {
  static instances: FakeEventSource[] = [];
  onmessage: ((event: MessageEvent<string>) => void) | null = null;
  onerror: ((event: Event) => void) | null = null;
  closed = false;

  constructor(readonly url: string) {
    FakeEventSource.instances.push(this);
  }

  close() {
    this.closed = true;
  }

  message(event: unknown) {
    this.onmessage?.({ data: JSON.stringify(event) } as MessageEvent<string>);
  }

  error() {
    this.onerror?.(new Event('error'));
  }
}

function RunSwitcher() {
  const navigate = useNavigate();
  return (
    <>
      <button type="button" onClick={() => navigate('/runs/run_2')}>
        Next run
      </button>
      <RunPage />
    </>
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

  it('explains the missing approval scope to a read/run device', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL) => {
        if (String(input) === '/api/auth/me') {
          return Promise.resolve(
            reply({ mode: 'Network', actor: 'tablet', scopes: ['read', 'run'], kind: 'device' }),
          );
        }
        return Promise.resolve(reply(waiting));
      }),
    );

    renderRun();

    expect(await screen.findByText('Permission required')).toBeInTheDocument();
    expect(screen.getByText(/read, run/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Approve' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Reject' })).not.toBeInTheDocument();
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

  it('asks for confirmation before cancelling a run', async () => {
    const fetchMock = vi.fn().mockResolvedValue(reply(running));
    vi.stubGlobal('fetch', fetchMock);

    renderRun();
    await screen.findByText('draft');

    await userEvent.click(screen.getByRole('button', { name: 'Cancel run' }));
    expect(screen.getByRole('dialog')).toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(fetchMock).not.toHaveBeenCalledWith(
      '/api/runs/run_1/cancel',
      expect.anything(),
    );
  });

  it('shows a failed cancel with its request id and no retry button', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      if (String(input).endsWith('/cancel')) {
        return Promise.resolve(
          reply({ error: 'Cancel failed.' }, 500, { 'X-Request-Id': 'req_cancel' }),
        );
      }
      return Promise.resolve(reply(running));
    });
    vi.stubGlobal('fetch', fetchMock);

    renderRun();
    await screen.findByText('draft');

    await userEvent.click(screen.getByRole('button', { name: 'Cancel run' }));
    await userEvent.click(screen.getByRole('button', { name: 'Yes, cancel run' }));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Cancel failed.');
    expect(alert).toHaveTextContent('req_cancel');
    expect(screen.queryByRole('button', { name: 'Try again' })).not.toBeInTheDocument();
  });

  it('shows a failed approval decision with its request id and no retry button', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      if (String(input).endsWith('/decision')) {
        return Promise.resolve(
          reply({ error: 'Decision failed.' }, 500, { 'X-Request-Id': 'req_decision' }),
        );
      }
      return Promise.resolve(reply(waiting));
    });
    vi.stubGlobal('fetch', fetchMock);

    renderRun();
    await screen.findByText('Approval needed');
    await userEvent.click(screen.getByRole('button', { name: 'Approve' }));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Decision failed.');
    expect(alert).toHaveTextContent('req_decision');
    expect(screen.queryByRole('button', { name: 'Try again' })).not.toBeInTheDocument();
  });

  it('shows streamed events and keeps listening after a transient error', async () => {
    FakeEventSource.instances = [];
    vi.stubGlobal('EventSource', FakeEventSource);
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(reply(running)));

    renderRun();
    await screen.findByText('draft');
    const source = FakeEventSource.instances[0];
    expect(source.url).toBe('/api/runs/run_1/events');

    act(() =>
      source.message({
        sequence: 1,
        type: 'run.queued',
        payload: '{}',
        createdAt: '2026-12-12T00:00:00Z',
      }),
    );
    expect(await screen.findByText('run.queued')).toBeInTheDocument();

    act(() => source.error());
    expect(source.closed).toBe(false);

    act(() =>
      source.message({
        sequence: 2,
        type: 'run.started',
        payload: '{}',
        createdAt: '2026-12-12T00:00:01Z',
      }),
    );
    expect(await screen.findByText('run.started')).toBeInTheDocument();
  });

  it('clears events when the run changes', async () => {
    FakeEventSource.instances = [];
    vi.stubGlobal('EventSource', FakeEventSource);
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(reply(running)));

    render(
      <MemoryRouter initialEntries={['/runs/run_1']}>
        <Routes>
          <Route path="/runs/:runId" element={<RunSwitcher />} />
        </Routes>
      </MemoryRouter>,
    );
    await screen.findByText('draft');
    const first = FakeEventSource.instances[0];
    act(() =>
      first.message({
        sequence: 1,
        type: 'old.event',
        payload: '{}',
        createdAt: '2026-12-12T00:00:00Z',
      }),
    );
    expect(await screen.findByText('old.event')).toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: 'Next run' }));

    await waitFor(() => expect(FakeEventSource.instances).toHaveLength(2));
    expect(first.closed).toBe(true);
    expect(screen.queryByText('old.event')).not.toBeInTheDocument();
    const second = FakeEventSource.instances[1];
    expect(second.url).toBe('/api/runs/run_2/events');
    act(() =>
      second.message({
        sequence: 1,
        type: 'new.event',
        payload: '{}',
        createdAt: '2026-12-12T00:00:01Z',
      }),
    );
    expect(await screen.findByText('new.event')).toBeInTheDocument();
  });
});
