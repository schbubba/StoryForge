import { describe, expect, it } from 'vitest';
import { approvalId, approvalItemKey } from './approvals';

describe('approval keys', () => {
  it('uses run and step for the URL and includes attempt for the item key', () => {
    expect(approvalId('run_1', 'review')).toBe('run_1:review');
    expect(
      approvalItemKey({ runId: 'run_1', stepId: 'review', attempt: 2 }),
    ).toBe('run_1:review:2');
  });
});
