import { afterEach, describe, expect, it, vi } from 'vitest';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes, useNavigate } from 'react-router-dom';
import type {
  WorkflowRunArtifact,
  WorkflowRunAttempt,
  WorkflowRunDetail,
} from '../api/client';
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

function renderRun(entry = '/runs/run_1') {
  return render(
    <MemoryRouter initialEntries={[entry]}>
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
  onopen: ((event: Event) => void) | null = null;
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

  open() {
    this.onopen?.(new Event('open'));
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

  it('scrolls to a step anchor from an artifact link', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(reply(waiting)));
    const scrollIntoView = vi.fn();
    const original = Element.prototype.scrollIntoView;
    Element.prototype.scrollIntoView = scrollIntoView;
    try {
      renderRun('/runs/run_1#step-draft-1');

      expect(await screen.findByText('draft')).toBeInTheDocument();
      await waitFor(() => expect(scrollIntoView).toHaveBeenCalled());
      expect(scrollIntoView.mock.instances[0]).toBe(
        document.getElementById('step-draft-1'),
      );
    } finally {
      if (original) {
        Element.prototype.scrollIntoView = original;
      } else {
        Reflect.deleteProperty(Element.prototype, 'scrollIntoView');
      }
    }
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

  it('uses approval.review permission when the API returns permissions', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL) => {
        if (String(input) === '/api/auth/me') {
          return Promise.resolve(
            reply({
              mode: 'Network',
              actor: 'viewer',
              kind: 'user',
              scopes: ['read', 'run', 'approve', 'admin'],
              permissions: ['project.read', 'workflow.read', 'artifact.read'],
            }),
          );
        }
        return Promise.resolve(reply(waiting));
      }),
    );

    renderRun();

    expect(
      await screen.findByText(
        'Approving or rejecting needs the approval.review permission.',
      ),
    ).toBeInTheDocument();
    expect(screen.getAllByText('Permission required').length).toBeGreaterThan(0);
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
    expect((await screen.findAllByText('Running')).length).toBeGreaterThan(0);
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

  it('shows streamed events, reconnects without duplicates, and keeps order', async () => {
    FakeEventSource.instances = [];
    vi.stubGlobal('EventSource', FakeEventSource);
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(reply(running)));

    renderRun();
    await screen.findByText('draft');
    await waitFor(() => expect(FakeEventSource.instances).toHaveLength(1));
    const source = FakeEventSource.instances[0];
    expect(source.url).toBe('/api/runs/run_1/events');
    act(() => source.open());
    expect(screen.getByText('Stream: Live')).toBeInTheDocument();

    act(() =>
      source.message({
        sequence: 2,
        type: 'run.started',
        payload: '{}',
        createdAt: '2026-12-12T00:00:01Z',
      }),
    );
    act(() =>
      source.message({
        sequence: 1,
        type: 'run.queued',
        payload: '{}',
        createdAt: '2026-12-12T00:00:00Z',
      }),
    );
    act(() =>
      source.message({
        sequence: 2,
        type: 'run.started',
        payload: '{}',
        createdAt: '2026-12-12T00:00:01Z',
      }),
    );
    const events = Array.from(document.querySelectorAll('.events li')).map(
      (item) => item.textContent,
    );
    expect(events).toHaveLength(2);
    expect(events[0]).toContain('run.queued');
    expect(events[1]).toContain('run.started');

    act(() => source.error());
    expect(source.closed).toBe(false);
    expect(screen.getByText('Stream: Reconnecting…')).toBeInTheDocument();

    act(() =>
      source.message({
        sequence: 3,
        type: 'evaluation.failed',
        payload: JSON.stringify({
          stepId: 'quality',
          attempt: 1,
          passed: false,
          summary: 'Score below threshold.',
          retrying: true,
          retriesUsed: 1,
          maxRetries: 2,
        }),
        createdAt: '2026-12-12T00:00:02Z',
      }),
    );
    expect(await screen.findByText('evaluation.failed')).toBeInTheDocument();
    expect(
      await screen.findByText(/Score below threshold\./),
    ).toBeInTheDocument();
    expect(screen.getByText(/retry 1 of 2/)).toBeInTheDocument();
  });

  it('shows ordered attempts, timing, diagnostics, and output references', async () => {
    const failedRun: WorkflowRunDetail = {
      ...waiting,
      status: 'failed',
      pendingStepId: null,
      error: 'Step draft failed.',
    };
    const attempts: WorkflowRunAttempt[] = [
      {
        stepId: 'draft',
        attempt: 1,
        status: 'superseded',
        outputs: ['draft-text'],
        diagnostics: [],
        provider: 'mock',
        model: 'mock-text',
        requestId: 'req-first',
        startedAt: '2026-12-12T00:00:00Z',
        finishedAt: '2026-12-12T00:00:00.500Z',
      },
      {
        stepId: 'draft',
        attempt: 2,
        status: 'failed',
        outputs: ['text'],
        diagnostics: ['Provider timed out.'],
        provider: 'mock',
        model: 'mock-text',
        requestId: 'req-attempt',
        startedAt: '2026-12-12T00:00:00Z',
        finishedAt: '2026-12-12T00:00:01Z',
      },
    ];
    const artifacts: WorkflowRunArtifact[] = [
      {
        stepId: 'draft',
        attempt: 1,
        artifactId: 'sha256:abc',
        mediaType: 'application/json',
        byteLength: 1234,
        source: 'result',
        createdAt: '2026-12-12T00:00:01Z',
        outputs: ['text'],
      },
    ];
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL) => {
        const url = String(input);
        if (url === '/api/auth/me') {
          return Promise.resolve(
            reply({ mode: 'Local', actor: 'owner', scopes: ['read', 'run'], kind: 'local' }),
          );
        }
        if (url.endsWith('/steps')) {
          return Promise.resolve(reply({ runId: 'run_1', steps: attempts }));
        }
        if (url.endsWith('/artifacts')) {
          return Promise.resolve(reply(artifacts));
        }
        return Promise.resolve(reply(failedRun));
      }),
    );

    renderRun();

    expect(await screen.findByText('Provider timed out.')).toBeInTheDocument();
    expect(screen.getByText('req-attempt')).toBeInTheDocument();
    expect(screen.getByText('req-first')).toBeInTheDocument();
    expect(screen.getByText('Superseded')).toBeInTheDocument();
    expect(screen.getByText(/Duration 1\.0 s/)).toBeInTheDocument();
    expect(screen.getByText(/Duration 500 ms/)).toBeInTheDocument();
    const firstAttempt = document.getElementById('step-draft-1')!;
    const secondAttempt = document.getElementById('step-draft-2')!;
    expect(
      firstAttempt.compareDocumentPosition(secondAttempt) &
        Node.DOCUMENT_POSITION_FOLLOWING,
    ).toBeTruthy();
    expect(screen.getByText('sha256:abc')).toBeInTheDocument();
    expect(screen.getByText(/Step output references/)).toBeInTheDocument();
    expect(screen.queryByText('artifacts/draft.json')).not.toBeInTheDocument();
    expect(screen.getByText('Run error')).toBeInTheDocument();
    expect(screen.getAllByText('text').length).toBeGreaterThan(0);
  });

  it('shows structured step diagnostics and hides debug-only records', async () => {
    const failedRun: WorkflowRunDetail = {
      ...waiting,
      status: 'failed',
      pendingStepId: null,
      error: 'Step draft failed.',
    };
    const attempts: WorkflowRunAttempt[] = [
      {
        stepId: 'draft',
        attempt: 2,
        status: 'failed',
        outputs: [],
        diagnostics: ['Legacy fallback should not appear.'],
        provider: 'mock',
        model: 'mock-text',
        requestId: 'req-structured',
        startedAt: '2026-12-12T00:00:00Z',
        finishedAt: '2026-12-12T00:00:01Z',
        diagnosticEvents: [
          {
            occurrenceId: 'occ_host_11111111',
            timestamp: '2026-12-12T00:00:01Z',
            severity: 'error',
            code: 'provider.timeout',
            category: 'provider',
            sourceBoundary: 'workflow.runtime',
            operation: 'workflow.step.execute',
            message: 'Provider call timed out.',
            retryable: true,
            fingerprint: 'v1:11111111111111111111111111111111',
            fingerprintVersion: 'v1',
          },
          {
            occurrenceId: 'occ_host_22222222',
            timestamp: '2026-12-12T00:00:01Z',
            severity: 'debug',
            code: 'debug.detail',
            operation: 'workflow.step.execute',
            message: 'Debug detail must not appear.',
          },
        ],
      },
    ];
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL) => {
        const url = String(input);
        if (url === '/api/auth/me') {
          return Promise.resolve(
            reply({ mode: 'Local', actor: 'owner', scopes: ['read', 'run'], kind: 'local' }),
          );
        }
        if (url.endsWith('/steps')) {
          return Promise.resolve(reply({ runId: 'run_1', steps: attempts }));
        }
        if (url.endsWith('/artifacts')) {
          return Promise.resolve(reply([]));
        }
        return Promise.resolve(reply(failedRun));
      }),
    );

    renderRun();

    expect(await screen.findByText('provider.timeout')).toBeInTheDocument();
    expect(screen.getByText('Provider call timed out.')).toBeInTheDocument();
    expect(screen.getByText('(retryable)')).toBeInTheDocument();
    expect(screen.queryByText('Debug detail must not appear.')).not.toBeInTheDocument();
    expect(
      screen.queryByText('Legacy fallback should not appear.'),
    ).not.toBeInTheDocument();
  });

  it('retries the failed step of a failed run', async () => {
    const failedRun: WorkflowRunDetail = {
      ...waiting,
      status: 'failed',
      pendingStepId: null,
      steps: [
        {
          stepId: 'draft',
          attempt: 1,
          status: 'failed',
          outputs: [],
          diagnostics: [],
          provider: null,
          model: null,
          requestId: null,
        },
      ],
    };
    const attempts: WorkflowRunAttempt[] = [
      {
        stepId: 'draft',
        attempt: 1,
        status: 'failed',
        outputs: [],
        diagnostics: [],
        provider: null,
        model: null,
        requestId: null,
        startedAt: null,
        finishedAt: null,
      },
    ];
    let retried = false;
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url.endsWith('/steps/draft/retry')) {
        retried = true;
        return Promise.resolve(reply(running));
      }
      if (url === '/api/auth/me') {
        return Promise.resolve(
          reply({ mode: 'Local', actor: 'owner', scopes: ['read', 'run'], kind: 'local' }),
        );
      }
      if (url.endsWith('/steps')) {
        return Promise.resolve(reply({ runId: 'run_1', steps: attempts }));
      }
      if (url.endsWith('/artifacts')) {
        return Promise.resolve(reply([]));
      }
      return Promise.resolve(reply(retried ? running : failedRun));
    });
    vi.stubGlobal('fetch', fetchMock);

    renderRun();
    await userEvent.click(
      await screen.findByRole('button', { name: 'Retry failed step draft' }),
    );

    await waitFor(() =>
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/runs/run_1/steps/draft/retry',
        expect.objectContaining({ method: 'POST' }),
      ),
    );
  });

  it('retries a failed run before its first step', async () => {
    const failedRun: WorkflowRunDetail = {
      ...waiting,
      status: 'failed',
      pendingStepId: null,
      steps: [],
      error: 'Package could not be loaded.',
    };
    let retried = false;
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url.endsWith('/retry')) {
        retried = true;
        return Promise.resolve(reply(running));
      }
      if (url === '/api/auth/me') {
        return Promise.resolve(
          reply({ mode: 'Local', actor: 'owner', scopes: ['read', 'run'], kind: 'local' }),
        );
      }
      if (url.endsWith('/steps')) {
        return Promise.resolve(reply({ runId: 'run_1', steps: [] }));
      }
      if (url.endsWith('/artifacts')) {
        return Promise.resolve(reply([]));
      }
      return Promise.resolve(reply(retried ? running : failedRun));
    });
    vi.stubGlobal('fetch', fetchMock);

    renderRun();
    await userEvent.click(await screen.findByRole('button', { name: 'Retry run' }));

    await waitFor(() =>
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/runs/run_1/retry',
        expect.objectContaining({ method: 'POST' }),
      ),
    );
  });

  it('resumes an interrupted run', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/me') {
        return Promise.resolve(
          reply({ mode: 'Local', actor: 'owner', scopes: ['read', 'run'], kind: 'local' }),
        );
      }
      if (url.endsWith('/steps')) {
        return Promise.resolve(reply({ runId: 'run_1', steps: [] }));
      }
      if (url.endsWith('/artifacts')) {
        return Promise.resolve(reply([]));
      }
      return Promise.resolve(reply(running));
    });
    vi.stubGlobal('fetch', fetchMock);

    renderRun();
    await userEvent.click(
      await screen.findByRole('button', { name: 'Resume interrupted run' }),
    );

    await waitFor(() =>
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/runs/run_1/resume',
        expect.objectContaining({ method: 'POST' }),
      ),
    );
  });

  it('shows why recovery is unavailable on a finished run', async () => {
    const succeeded: WorkflowRunDetail = {
      ...waiting,
      status: 'succeeded',
      pendingStepId: null,
    };
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(reply(succeeded)));

    renderRun();

    expect(
      await screen.findByText(
        'This run finished successfully. No recovery action is available.',
      ),
    ).toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Retry run' }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Resume interrupted run' }),
    ).not.toBeInTheDocument();
    expect(screen.getByText('Stream: Run finished')).toBeInTheDocument();
  });

  it('falls back to detail steps when history requests fail', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/me') {
        return Promise.resolve(
          reply({ mode: 'Local', actor: 'owner', scopes: ['read', 'run'], kind: 'local' }),
        );
      }
      if (url.endsWith('/steps')) {
        return Promise.resolve(
          reply({ error: 'Steps unavailable.' }, 500, {
            'X-Request-Id': 'req_history',
          }),
        );
      }
      if (url.endsWith('/artifacts')) {
        return Promise.resolve(reply([]));
      }
      return Promise.resolve(reply(waiting));
    });
    vi.stubGlobal('fetch', fetchMock);

    renderRun();

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Steps unavailable.');
    expect(alert).toHaveTextContent('req_history');
    expect(screen.getByText('draft')).toBeInTheDocument();
  });

  it('refreshes the run after a refused state change', async () => {
    const cancelled: WorkflowRunDetail = {
      ...running,
      status: 'cancelled',
    };
    let refused = false;
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/me') {
        return Promise.resolve(
          reply({ mode: 'Local', actor: 'owner', scopes: ['read', 'run'], kind: 'local' }),
        );
      }
      if (url.endsWith('/cancel')) {
        refused = true;
        return Promise.resolve(
          reply({ error: 'Run was already cancelled.' }, 409, {
            'X-Request-Id': 'req_cancel',
          }),
        );
      }
      if (url.endsWith('/steps')) {
        return Promise.resolve(reply({ runId: 'run_1', steps: [] }));
      }
      if (url.endsWith('/artifacts')) {
        return Promise.resolve(reply([]));
      }
      return Promise.resolve(reply(refused ? cancelled : running));
    });
    vi.stubGlobal('fetch', fetchMock);

    renderRun();
    await screen.findByRole('button', { name: 'Cancel run' });
    await userEvent.click(screen.getByRole('button', { name: 'Cancel run' }));
    await userEvent.click(screen.getByRole('button', { name: 'Yes, cancel run' }));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Run was already cancelled.');
    expect(alert).toHaveTextContent('req_cancel');
    expect((await screen.findAllByText('Cancelled')).length).toBeGreaterThan(0);
    expect(screen.queryByRole('button', { name: 'Cancel run' })).not.toBeInTheDocument();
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
    await waitFor(() => expect(FakeEventSource.instances).toHaveLength(1));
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

  it('provides section links for run sections and focuses the target heading', async () => {
    FakeEventSource.instances = [];
    vi.stubGlobal('EventSource', FakeEventSource);
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(reply(waiting)));
    vi.stubGlobal(
      'matchMedia',
      vi.fn(() => ({ matches: true })),
    );
    const scrollIntoView = vi.fn();
    const original = Element.prototype.scrollIntoView;
    Element.prototype.scrollIntoView = scrollIntoView;
    try {
      renderRun();

      const nav = await screen.findByRole('navigation', {
        name: 'Run sections',
      });
      for (const [label, id] of [
        ['Run details', 'run-summary'],
        ['Approval', 'run-approval'],
        ['Deliverables', 'run-deliverables'],
        ['Steps and attempts', 'run-history'],
        ['Events', 'run-events'],
      ] as const) {
        expect(within(nav).getByRole('link', { name: label })).toHaveAttribute(
          'href',
          `#${id}`,
        );
        expect(document.getElementById(id)).toHaveAttribute('tabindex', '-1');
      }

      await userEvent.click(
        within(nav).getByRole('link', { name: 'Events' }),
      );
      expect(screen.getByRole('heading', { name: 'Events' })).toHaveFocus();
      expect(scrollIntoView).toHaveBeenCalledWith({
        block: 'start',
        behavior: 'auto',
      });
    } finally {
      if (original) {
        Element.prototype.scrollIntoView = original;
      } else {
        Reflect.deleteProperty(Element.prototype, 'scrollIntoView');
      }
    }
  });
});
