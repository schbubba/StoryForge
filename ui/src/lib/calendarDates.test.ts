import { describe, expect, it } from 'vitest';
import type {
  PlatformCalendarEntry,
  PlatformCalendarEvent,
} from '../api/calendarApi';
import {
  addDaysKey,
  dateKeyInZone,
  entriesOnDateKey,
  formatEntryWhen,
  isValidDateKey,
  monthGridStartKey,
  occurrenceKeyForEntry,
  rangeForView,
  shiftDateForView,
  startOfWeekKey,
  utcToZonedDateTimeInput,
  zonedDateTimeInputToUtcIso,
  zonedDateTimeToUtc,
} from './calendarDates';

function entry(overrides: Partial<PlatformCalendarEntry>): PlatformCalendarEntry {
  return {
    entryId: 'entry_1',
    entryType: 'native_event',
    source: { sourceType: 'native_event', sourceId: 'evt_1' },
    title: 'Entry',
    pointInTime: false,
    allDay: false,
    timeZone: 'America/New_York',
    status: 'confirmed',
    category: 'event',
    visibility: 'default',
    editableInCalendar: false,
    allowedActions: [],
    ...overrides,
  };
}

function seriesEvent(
  overrides: Partial<PlatformCalendarEvent> = {},
): PlatformCalendarEvent {
  return {
    eventId: 'evt_series',
    calendarId: 'cal_1',
    organizationId: 'org_1',
    organizerUserId: 'u_1',
    title: 'Series',
    visibility: 'default',
    status: 'confirmed',
    allDay: false,
    startAt: '2027-03-09T15:00:00.000Z',
    endAt: '2027-03-09T15:30:00.000Z',
    timeZone: 'America/New_York',
    recurrence: {
      frequency: 'WEEKLY',
      interval: 1,
      byDay: ['TU'],
      count: 5,
      until: null,
    },
    exceptions: [],
    participants: [],
    reminders: [],
    sequence: 0,
    version: 1,
    createdAt: '2027-03-01T00:00:00.000Z',
    updatedAt: '2027-03-01T00:00:00.000Z',
    ...overrides,
  };
}

describe('calendar date and time zone helpers', () => {
  it('converts zoned wall time to UTC across DST boundaries', () => {
    expect(
      zonedDateTimeToUtc('2027-03-09', '10:00', 'America/New_York').toISOString(),
    ).toBe('2027-03-09T15:00:00.000Z');
    expect(
      zonedDateTimeToUtc('2027-03-14', '10:00', 'America/New_York').toISOString(),
    ).toBe('2027-03-14T14:00:00.000Z');
    expect(
      zonedDateTimeToUtc('2027-03-14', '02:30', 'America/New_York').toISOString(),
    ).toBe('2027-03-14T07:00:00.000Z');
    expect(
      zonedDateTimeInputToUtcIso('2027-03-14T02:30', 'America/New_York'),
    ).toBe('2027-03-14T07:00:00.000Z');
    expect(
      zonedDateTimeInputToUtcIso('2027-03-09T10:00', 'America/New_York'),
    ).toBe('2027-03-09T15:00:00.000Z');
    expect(
      utcToZonedDateTimeInput('2027-03-09T15:00:00.000Z', 'America/New_York'),
    ).toBe('2027-03-09T10:00');
    expect(dateKeyInZone(new Date('2027-03-10T03:00:00.000Z'), 'America/New_York')).toBe(
      '2027-03-09',
    );
  });

  it('computes day, week, month and agenda ranges in the display zone', () => {
    expect(isValidDateKey('2027-03-09')).toBe(true);
    expect(isValidDateKey('2027-02-30')).toBe(false);
    expect(addDaysKey('2027-03-31', 1)).toBe('2027-04-01');
    expect(startOfWeekKey('2027-03-09')).toBe('2027-03-08');
    expect(startOfWeekKey('2027-03-14')).toBe('2027-03-08');
    expect(monthGridStartKey('2027-03-09')).toBe('2027-03-01');

    const day = rangeForView('day', '2027-03-09', 'America/New_York');
    expect(day.from.toISOString()).toBe('2027-03-09T05:00:00.000Z');
    expect(day.to.toISOString()).toBe('2027-03-10T05:00:00.000Z');
    expect(day.dayKeys).toEqual(['2027-03-09']);

    const week = rangeForView('week', '2027-03-09', 'America/New_York');
    expect(week.startDateKey).toBe('2027-03-08');
    expect(week.endDateKeyExclusive).toBe('2027-03-15');
    expect(week.dayKeys).toHaveLength(7);

    const month = rangeForView('month', '2027-03-09', 'America/New_York');
    expect(month.dayKeys).toHaveLength(42);
    expect(month.startDateKey).toBe('2027-03-01');

    const agenda = rangeForView('agenda', '2027-03-09', 'America/New_York');
    expect(agenda.dayKeys).toHaveLength(30);

    expect(shiftDateForView('month', '2027-01-31', 1)).toBe('2027-02-28');
    expect(shiftDateForView('week', '2027-03-09', -1)).toBe('2027-03-02');
    expect(shiftDateForView('agenda', '2027-03-09', 1)).toBe('2027-04-08');
  });

  it('groups all-day and timed entries by local date and formats them', () => {
    const allDay = entry({
      entryId: 'all_day',
      title: 'Conference',
      allDay: true,
      startDate: '2027-03-09',
      endDateExclusive: '2027-03-11',
      timeZone: 'America/New_York',
    });
    const timed = entry({
      entryId: 'timed',
      title: 'Team sync',
      startAt: '2027-03-09T15:00:00.000Z',
      endAt: '2027-03-09T16:00:00.000Z',
      timeZone: 'America/New_York',
    });
    expect(
      entriesOnDateKey([timed, allDay], '2027-03-09', 'America/New_York').map(
        (item) => item.entryId,
      ),
    ).toEqual(['all_day', 'timed']);
    expect(
      entriesOnDateKey([timed, allDay], '2027-03-10', 'America/New_York').map(
        (item) => item.entryId,
      ),
    ).toEqual(['all_day']);
    expect(formatEntryWhen(allDay, 'America/New_York')).toContain('All day');
    expect(formatEntryWhen(timed, 'America/New_York')).toContain('10:00 AM');
    expect(formatEntryWhen(timed, 'America/New_York')).toContain('11:00 AM');

    const overnight = entry({
      entryId: 'overnight',
      startAt: '2027-03-10T02:00:00.000Z',
      endAt: '2027-03-10T07:00:00.000Z',
    });
    expect(
      entriesOnDateKey([overnight], '2027-03-09', 'America/New_York').map(
        (item) => item.entryId,
      ),
    ).toEqual(['overnight']);
    expect(
      entriesOnDateKey([overnight], '2027-03-10', 'America/New_York').map(
        (item) => item.entryId,
      ),
    ).toEqual(['overnight']);
    expect(
      entriesOnDateKey([overnight], '2027-03-11', 'America/New_York'),
    ).toEqual([]);
  });

  it('derives occurrence keys from normal and moved recurring entries', () => {
    const event = seriesEvent();
    expect(
      occurrenceKeyForEntry(
        event,
        entry({
          startAt: '2027-03-16T14:00:00.000Z',
          endAt: '2027-03-16T14:30:00.000Z',
        }),
      ),
    ).toBe('20270316T100000');

    const movedEvent = seriesEvent({
      exceptions: [
        {
          occurrenceKey: '20270323T100000',
          action: 'modified',
          allDay: false,
          startAt: '2027-03-24T15:00:00.000Z',
          endAt: '2027-03-24T15:30:00.000Z',
          title: 'Moved',
        },
      ],
    });
    expect(
      occurrenceKeyForEntry(
        movedEvent,
        entry({
          startAt: '2027-03-24T15:00:00.000Z',
          endAt: '2027-03-24T15:30:00.000Z',
        }),
      ),
    ).toBe('20270323T100000');
    const allDaySeries = seriesEvent({
      allDay: true,
      startAt: null,
      endAt: null,
      startDate: '2027-03-09',
      endDateExclusive: '2027-03-10',
      recurrence: {
        frequency: 'DAILY',
        interval: 1,
        byDay: [],
        count: 5,
        until: null,
      },
    });
    expect(
      occurrenceKeyForEntry(
        allDaySeries,
        entry({ allDay: true, startDate: '2027-03-09', startAt: undefined }),
      ),
    ).toBe('20270309');

    const movedAllDay = seriesEvent({
      ...allDaySeries,
      exceptions: [
        {
          occurrenceKey: '20270310',
          action: 'modified',
          allDay: true,
          startDate: '2027-03-12',
          endDateExclusive: '2027-03-13',
          title: 'Moved all day',
        },
      ],
    });
    expect(
      occurrenceKeyForEntry(
        movedAllDay,
        entry({
          allDay: true,
          startDate: '2027-03-12',
          endDateExclusive: '2027-03-13',
          startAt: undefined,
        }),
      ),
    ).toBe('20270310');
  });
});
