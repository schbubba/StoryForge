import { describe, expect, it } from 'vitest';
import { errorText, ruleLabel, triggerSummary } from './rulesFailuresDisplay';

describe('rulesFailuresDisplay', () => {
  it('formats event, fixed, interval, weekly and reference triggers', () => {
    expect(
      triggerSummary({ kind: 'event', eventType: 'work_item.updated', source: 'internal' }),
    ).toBe('Event work_item.updated from internal');
    expect(triggerSummary({ kind: 'time', fixedAt: '2026-12-22T10:00:00Z' })).toContain(
      'Fixed at ',
    );
    expect(triggerSummary({ kind: 'time', intervalSeconds: 60, timeZone: 'UTC' })).toBe(
      'Every 60s (UTC)',
    );
    expect(
      triggerSummary({
        kind: 'time',
        daysOfWeek: ['mon', 'wed'],
        localTime: '09:00',
        timeZone: 'Europe/London',
      }),
    ).toBe('Weekly mon, wed at 09:00 (Europe/London)');
    expect(
      triggerSummary({
        kind: 'time',
        reference: 'operation.due_at',
        offsetSeconds: -30,
        referenceId: 'op_1',
      }),
    ).toBe('-30s from operation.due_at (op_1)');
    expect(triggerSummary({ kind: 'time' })).toBe('time');
  });

  it('returns an error message or fallback text', () => {
    expect(errorText(new Error('Request failed.'), 'Fallback')).toBe('Request failed.');
    expect(errorText('not an error', 'Fallback')).toBe('Fallback');
  });

  it('formats rule names and versions with an id fallback', () => {
    const names = new Map([['rule_1', 'Event workflow rule']]);
    expect(ruleLabel(names, 'rule_1', 2)).toBe('Event workflow rule v2');
    expect(ruleLabel(names, 'rule_1')).toBe('Event workflow rule');
    expect(ruleLabel(names, 'rule_missing', 1)).toBe('rule_missing v1');
  });
});
