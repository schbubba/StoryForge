import { describe, expect, it } from 'vitest';
import type { WorkflowRunDetail } from '../api/client';
import {
  attemptsFromSteps,
  batchCanCancel,
  batchIsActive,
  durationText,
  eventDetail,
  recoveryFor,
} from './runs';

const baseRun: WorkflowRunDetail = {
  runId: 'run_1',
  workflowId: 'episode-workflow',
  workflowVersion: '1.0.0',
  status: 'running',
  error: null,
  createdAt: '2026-12-12T00:00:00Z',
  updatedAt: '2026-12-12T00:01:00Z',
  steps: [],
  approvals: [],
};

describe('run helpers', () => {
  it('selects retry step, retry run, resume, and terminal explanations', () => {
    const failedStep: WorkflowRunDetail = {
      ...baseRun,
      status: 'failed',
      steps: [
        {
          stepId: 'draft',
          attempt: 1,
          status: 'failed',
          outputs: [],
          diagnostics: ['boom'],
          provider: 'mock',
          model: 'text',
          requestId: 'req-1',
        },
      ],
    };
    expect(recoveryFor(failedStep, [])).toMatchObject({
      kind: 'retry-step',
      stepId: 'draft',
    });

    const failedBeforeStep: WorkflowRunDetail = { ...baseRun, status: 'failed' };
    expect(recoveryFor(failedBeforeStep, [])).toMatchObject({ kind: 'retry-run' });

    expect(recoveryFor(baseRun, [])).toMatchObject({ kind: 'resume' });
    expect(recoveryFor({ ...baseRun, status: 'waiting_for_approval' }, [])).toMatchObject({
      kind: 'none',
    });
    expect(recoveryFor({ ...baseRun, status: 'succeeded' }, [])).toMatchObject({
      kind: 'none',
    });
  });

  it('formats duration and converts fallback steps', () => {
    expect(durationText(null, null)).toBe('—');
    expect(durationText('2026-12-12T00:00:00Z', null)).toBe('In progress');
    expect(durationText('2026-12-12T00:00:00Z', '2026-12-12T00:00:01Z')).toBe('1.0 s');
    expect(
      attemptsFromSteps([
        {
          stepId: 'draft',
          attempt: 1,
          status: 'succeeded',
          outputs: [],
          diagnostics: [],
          provider: null,
          model: null,
          requestId: null,
        },
      ]),
    ).toHaveLength(1);
    expect(batchIsActive('queued')).toBe(true);
    expect(batchIsActive('succeeded')).toBe(false);
    expect(batchCanCancel('empty')).toBe(true);
    expect(batchCanCancel('partial')).toBe(false);
  });

  it('shows only known safe event payload fields', () => {
    expect(
      eventDetail(
        JSON.stringify({
          stepId: 'draft',
          attempt: 2,
          passed: false,
          summary: 'Score below threshold.',
          retrying: true,
          retriesUsed: 1,
          maxRetries: 2,
          path: '/secret/path',
          token: 'secret-token',
        }),
      ),
    ).toBe(
      'draft · attempt 2 · failed · retrying · retry 1 of 2 · Score below threshold.',
    );
    expect(eventDetail('{}')).toBeNull();
    expect(eventDetail('not-json')).toBeNull();
    expect(eventDetail(JSON.stringify({ decision: 'approved', actor: 'owner' }))).toBe(
      'approved · by owner',
    );
  });
});
