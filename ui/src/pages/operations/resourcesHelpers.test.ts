import { afterEach, describe, expect, it, vi } from 'vitest';
import {
  errorText,
  initialRange,
  optionalUtc,
  pad,
  parseJsonArray,
  toLocalInput,
  utc,
} from './resourcesHelpers';

describe('resources page helpers', () => {
  afterEach(() => {
    vi.useRealTimers();
  });

  it('pads local datetime input values and starts at local midnight', () => {
    expect(pad(4)).toBe('04');
    expect(toLocalInput(new Date(2026, 11, 22, 9, 5))).toBe(
      '2026-12-22T09:05',
    );

    vi.useFakeTimers();
    vi.setSystemTime(new Date(2026, 11, 22, 13, 45));
    expect(initialRange()).toEqual({
      from: '2026-12-22T00:00',
      to: '2026-12-23T00:00',
    });
  });

  it('parses JSON arrays and rejects other JSON values', () => {
    expect(parseJsonArray('[1,2]', 'Weekly windows')).toEqual([1, 2]);
    expect(() => parseJsonArray('{}', 'Weekly windows')).toThrow(
      'Weekly windows must be a JSON array.',
    );
  });

  it('converts required and optional date inputs to UTC', () => {
    expect(utc('2026-12-22T09:00:00Z')).toBe('2026-12-22T09:00:00.000Z');
    expect(() => utc('not-a-date')).toThrow('Enter a valid date and time.');
    expect(optionalUtc('  ')).toBeUndefined();
    expect(optionalUtc('2026-12-22T09:00:00Z')).toBe(
      '2026-12-22T09:00:00.000Z',
    );
  });

  it('uses an error message when present and the fallback otherwise', () => {
    expect(errorText(new Error('Server failed.'), 'Fallback.')).toBe(
      'Server failed.',
    );
    expect(errorText('bad value', 'Fallback.')).toBe('Fallback.');
  });
});
