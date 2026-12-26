import type {
  PlatformCalendarEntry,
  PlatformCalendarEvent,
} from '../api/calendarApi';

export type CalendarView = 'day' | 'week' | 'month' | 'agenda';

export const CALENDAR_VIEWS: CalendarView[] = [
  'day',
  'week',
  'month',
  'agenda',
];

export const OPERATIONAL_SOURCE_TYPES = [
  'commitment',
  'work_item',
  'decision',
  'reservation',
  'automation_trigger',
] as const;

export const ALL_SOURCE_TYPES = [
  'native_event',
  ...OPERATIONAL_SOURCE_TYPES,
] as const;

type ZonedParts = {
  year: number;
  month: number;
  day: number;
  hour: number;
  minute: number;
  second: number;
};

const formatterCache = new Map<string, Intl.DateTimeFormat>();

function partsFormatter(timeZone: string): Intl.DateTimeFormat {
  let formatter = formatterCache.get(timeZone);
  if (!formatter) {
    formatter = new Intl.DateTimeFormat('en-US', {
      timeZone,
      hourCycle: 'h23',
      year: 'numeric',
      month: '2-digit',
      day: '2-digit',
      hour: '2-digit',
      minute: '2-digit',
      second: '2-digit',
    });
    formatterCache.set(timeZone, formatter);
  }
  return formatter;
}

export function isValidTimeZone(timeZone: string): boolean {
  if (!timeZone || typeof Intl === 'undefined') {
    return false;
  }
  try {
    new Intl.DateTimeFormat('en-US', { timeZone });
    return true;
  } catch {
    return false;
  }
}

export function browserTimeZone(): string {
  try {
    const zone = Intl.DateTimeFormat().resolvedOptions().timeZone;
    return zone && isValidTimeZone(zone) ? zone : 'UTC';
  } catch {
    return 'UTC';
  }
}

function safeZone(timeZone: string): string {
  return isValidTimeZone(timeZone) ? timeZone : 'UTC';
}

export function zonedParts(date: Date, timeZone: string): ZonedParts {
  const values: Record<string, string> = {};
  for (const part of partsFormatter(safeZone(timeZone)).formatToParts(date)) {
    if (part.type !== 'literal') {
      values[part.type] = part.value;
    }
  }
  return {
    year: Number(values.year),
    month: Number(values.month),
    day: Number(values.day),
    hour: Number(values.hour ?? 0) % 24,
    minute: Number(values.minute ?? 0),
    second: Number(values.second ?? 0),
  };
}

const pad = (value: number) => String(value).padStart(2, '0');

export function isValidDateKey(value: string | null | undefined): value is string {
  if (!value || !/^\d{4}-\d{2}-\d{2}$/.test(value)) {
    return false;
  }
  const [year, month, day] = value.split('-').map(Number);
  const date = new Date(Date.UTC(year, month - 1, day));
  return (
    date.getUTCFullYear() === year &&
    date.getUTCMonth() === month - 1 &&
    date.getUTCDate() === day
  );
}

function dateKeyFromParts(parts: ZonedParts): string {
  return `${parts.year}-${pad(parts.month)}-${pad(parts.day)}`;
}

export function dateKeyInZone(date: Date, timeZone: string): string {
  return dateKeyFromParts(zonedParts(date, timeZone));
}

export function todayDateKey(timeZone: string): string {
  return dateKeyInZone(new Date(), timeZone);
}

export function addDaysKey(dateKey: string, days: number): string {
  const [year, month, day] = dateKey.split('-').map(Number);
  const date = new Date(Date.UTC(year, month - 1, day + days));
  return `${date.getUTCFullYear()}-${pad(date.getUTCMonth() + 1)}-${pad(date.getUTCDate())}`;
}

/** Monday = 0 ... Sunday = 6. */
function weekdayIndex(dateKey: string): number {
  const [year, month, day] = dateKey.split('-').map(Number);
  const dow = new Date(Date.UTC(year, month - 1, day)).getUTCDay();
  return (dow + 6) % 7;
}

export function startOfWeekKey(dateKey: string): string {
  return addDaysKey(dateKey, -weekdayIndex(dateKey));
}

export function monthStartKey(dateKey: string): string {
  return `${dateKey.slice(0, 7)}-01`;
}

export function monthGridStartKey(dateKey: string): string {
  return startOfWeekKey(monthStartKey(dateKey));
}

/**
 * Interprets local wall time in an IANA zone and returns the UTC instant.
 * The fixed point iteration resolves offset changes at DST boundaries.
 */
export function zonedDateTimeToUtc(
  dateKey: string,
  timeText: string,
  timeZone: string,
): Date {
  const [year, month, day] = dateKey.split('-').map(Number);
  const timeParts = timeText.split(':').map(Number);
  const hour = timeParts[0] ?? 0;
  const minute = timeParts[1] ?? 0;
  const second = timeParts[2] ?? 0;
  const target = Date.UTC(year, month - 1, day, hour, minute, second);
  let guess = new Date(target);
  const zone = safeZone(timeZone);
  const wallMs = (instant: Date) => {
    const parts = zonedParts(instant, zone);
    return Date.UTC(
      parts.year,
      parts.month - 1,
      parts.day,
      parts.hour,
      parts.minute,
      parts.second,
    );
  };
  for (let index = 0; index < 4; index += 1) {
    const difference = target - wallMs(guess);
    if (difference === 0) {
      return guess;
    }
    guess = new Date(guess.getTime() + difference);
  }
  if (wallMs(guess) === target) {
    return guess;
  }
  // The local time is in a spring-forward gap. Return the first valid instant
  // whose wall time is at or after the requested target (for example, 03:00
  // for a requested 02:30 at a 02:00 jump).
  let low = guess.getTime() - 3 * 60 * 60 * 1000;
  let high = guess.getTime() + 3 * 60 * 60 * 1000;
  if (
    wallMs(new Date(low)) < target &&
    wallMs(new Date(high)) >= target
  ) {
    while (high - low > 1) {
      const middle = Math.floor((low + high) / 2);
      if (wallMs(new Date(middle)) >= target) {
        high = middle;
      } else {
        low = middle;
      }
    }
    return new Date(high);
  }
  return guess;
}

export function dateKeyStartUtc(dateKey: string, timeZone: string): Date {
  return zonedDateTimeToUtc(dateKey, '00:00', timeZone);
}

export function utcToZonedDateTimeInput(
  value: string | Date,
  timeZone: string,
): string {
  const date = value instanceof Date ? value : new Date(value);
  if (Number.isNaN(date.getTime())) {
    return '';
  }
  const parts = zonedParts(date, safeZone(timeZone));
  return `${dateKeyFromParts(parts)}T${pad(parts.hour)}:${pad(parts.minute)}`;
}

export function zonedDateTimeInputToUtcIso(
  value: string,
  timeZone: string,
): string {
  const match = /^(\d{4}-\d{2}-\d{2})T(\d{2}):(\d{2})$/.exec(value);
  if (!match || !isValidDateKey(match[1])) {
    return '';
  }
  return zonedDateTimeToUtc(
    match[1],
    `${match[2]}:${match[3]}`,
    timeZone,
  ).toISOString();
}

export function rangeForView(
  view: CalendarView,
  dateKey: string,
  timeZone: string,
): { from: Date; to: Date; startDateKey: string; endDateKeyExclusive: string; dayKeys: string[] } {
  const zone = safeZone(timeZone);
  let startKey = dateKey;
  let days = 1;
  if (view === 'week') {
    startKey = startOfWeekKey(dateKey);
    days = 7;
  } else if (view === 'month') {
    startKey = monthGridStartKey(dateKey);
    days = 42;
  } else if (view === 'agenda') {
    startKey = dateKey;
    days = 30;
  }
  const endKeyExclusive = addDaysKey(startKey, days);
  const dayKeys = Array.from({ length: days }, (_, index) =>
    addDaysKey(startKey, index),
  );
  return {
    from: dateKeyStartUtc(startKey, zone),
    to: dateKeyStartUtc(endKeyExclusive, zone),
    startDateKey: startKey,
    endDateKeyExclusive: endKeyExclusive,
    dayKeys,
  };
}

export function shiftDateForView(
  view: CalendarView,
  dateKey: string,
  direction: -1 | 1,
): string {
  if (view === 'month') {
    const [year, month] = dateKey.split('-').map(Number);
    const target = new Date(Date.UTC(year, month - 1 + direction, 1));
    const targetMonth = `${target.getUTCFullYear()}-${pad(target.getUTCMonth() + 1)}-01`;
    const day = Number(dateKey.slice(8, 10));
    const maxDay = new Date(
      Date.UTC(target.getUTCFullYear(), target.getUTCMonth() + 1, 0),
    ).getUTCDate();
    return `${targetMonth.slice(0, 8)}${pad(Math.min(day, maxDay))}`;
  }
  if (view === 'week') {
    return addDaysKey(dateKey, direction * 7);
  }
  if (view === 'agenda') {
    return addDaysKey(dateKey, direction * 30);
  }
  return addDaysKey(dateKey, direction);
}

export function formatDateKey(
  dateKey: string,
  options: Intl.DateTimeFormatOptions,
): string {
  if (!isValidDateKey(dateKey)) {
    return dateKey;
  }
  const [year, month, day] = dateKey.split('-').map(Number);
  const date = new Date(Date.UTC(year, month - 1, day, 12));
  return new Intl.DateTimeFormat('en-US', {
    ...options,
    timeZone: 'UTC',
  }).format(date);
}

export function formatTimestampInZone(
  value: string | Date,
  timeZone: string,
  options: Intl.DateTimeFormatOptions,
): string {
  const date = value instanceof Date ? value : new Date(value);
  if (Number.isNaN(date.getTime())) {
    return '';
  }
  return new Intl.DateTimeFormat('en-US', {
    ...options,
    timeZone: safeZone(timeZone),
  }).format(date);
}

export function formatTime(value: string | Date, timeZone: string): string {
  return formatTimestampInZone(value, timeZone, {
    hour: 'numeric',
    minute: '2-digit',
  });
}

export function formatEntryWhen(
  entry: PlatformCalendarEntry,
  displayTimeZone: string,
): string {
  if (entry.allDay && entry.startDate) {
    const endExclusive = entry.endDateExclusive ?? addDaysKey(entry.startDate, 1);
    const lastDay = addDaysKey(endExclusive, -1);
    const start = formatDateKey(entry.startDate, {
      weekday: 'short',
      month: 'short',
      day: 'numeric',
      year: 'numeric',
    });
    if (lastDay === entry.startDate) {
      return `${start} · All day`;
    }
    const end = formatDateKey(lastDay, {
      month: 'short',
      day: 'numeric',
      year:
        lastDay.slice(0, 4) === entry.startDate.slice(0, 4) ? undefined : 'numeric',
    });
    return `${start} – ${end} · All day`;
  }
  if (!entry.startAt) {
    return entry.pointInTime ? 'Time not set' : 'Time not set';
  }
  const startDate = dateKeyInZone(new Date(entry.startAt), displayTimeZone);
  const start = formatTimestampInZone(entry.startAt, displayTimeZone, {
    weekday: 'short',
    month: 'short',
    day: 'numeric',
    year: 'numeric',
  });
  const startTime = formatTime(entry.startAt, displayTimeZone);
  if (!entry.endAt) {
    return `${start} · ${startTime}`;
  }
  const endDate = dateKeyInZone(new Date(entry.endAt), displayTimeZone);
  const endTime = formatTime(entry.endAt, displayTimeZone);
  if (startDate === endDate) {
    return `${start} · ${startTime}–${endTime}`;
  }
  const end = formatTimestampInZone(entry.endAt, displayTimeZone, {
    weekday: 'short',
    month: 'short',
    day: 'numeric',
    year: 'numeric',
  });
  return `${start} ${startTime} – ${end} ${endTime}`;
}

export function entryStartInstant(
  entry: PlatformCalendarEntry,
  timeZone: string,
): number {
  if (entry.allDay && entry.startDate) {
    return dateKeyStartUtc(entry.startDate, timeZone).getTime();
  }
  if (entry.startAt) {
    const value = new Date(entry.startAt).getTime();
    return Number.isNaN(value) ? 0 : value;
  }
  return 0;
}

export function sortEntries(
  entries: PlatformCalendarEntry[],
  timeZone: string,
): PlatformCalendarEntry[] {
  return [...entries].sort((left, right) => {
    const byStart = entryStartInstant(left, timeZone) - entryStartInstant(right, timeZone);
    if (byStart !== 0) {
      return byStart;
    }
    return left.title.localeCompare(right.title);
  });
}

export function entryOccursOnDateKey(
  entry: PlatformCalendarEntry,
  dateKey: string,
  timeZone: string,
): boolean {
  if (entry.allDay && entry.startDate) {
    const end = entry.endDateExclusive ?? addDaysKey(entry.startDate, 1);
    return dateKey >= entry.startDate && dateKey < end;
  }
  if (!entry.startAt) {
    return false;
  }
  const start = new Date(entry.startAt).getTime();
  if (Number.isNaN(start)) {
    return false;
  }
  const dayStart = dateKeyStartUtc(dateKey, timeZone).getTime();
  const dayEnd = dateKeyStartUtc(addDaysKey(dateKey, 1), timeZone).getTime();
  const end = entry.endAt ? new Date(entry.endAt).getTime() : start;
  if (Number.isNaN(end) || end <= start) {
    return start >= dayStart && start < dayEnd;
  }
  return start < dayEnd && end > dayStart;
}

export function entriesOnDateKey(
  entries: PlatformCalendarEntry[],
  dateKey: string,
  timeZone: string,
): PlatformCalendarEntry[] {
  return sortEntries(
    entries.filter((entry) => entryOccursOnDateKey(entry, dateKey, timeZone)),
    timeZone,
  );
}

/**
 * Recovers the original occurrence key for an expanded native event entry.
 * Moved exceptions carry their original key; for normal occurrences the key
 * is the wall-clock start in the event time zone.
 */
export function occurrenceKeyForEntry(
  event: PlatformCalendarEvent,
  entry: PlatformCalendarEntry,
): string | null {
  if (!event.recurrence) {
    return null;
  }
  if (event.allDay) {
    if (!entry.startDate) {
      return null;
    }
    const movedException = (event.exceptions ?? []).find(
      (exception) =>
        exception.action === 'modified' &&
        exception.startDate === entry.startDate &&
        (!exception.endDateExclusive ||
          !entry.endDateExclusive ||
          exception.endDateExclusive === entry.endDateExclusive),
    );
    return movedException
      ? movedException.occurrenceKey
      : entry.startDate.replace(/-/g, '');
  }
  if (!entry.startAt) {
    return null;
  }
  const entryTime = new Date(entry.startAt).getTime();
  const matchingException = (event.exceptions ?? []).find(
    (exception) =>
      exception.action === 'modified' &&
      exception.startAt &&
      new Date(exception.startAt).getTime() === entryTime,
  );
  if (matchingException) {
    return matchingException.occurrenceKey;
  }
  const parts = zonedParts(new Date(entry.startAt), event.timeZone);
  return `${parts.year}${pad(parts.month)}${pad(parts.day)}T${pad(parts.hour)}${pad(parts.minute)}${pad(parts.second)}`;
}

export function defaultEventTimes(timeZone: string): {
  startInput: string;
  endInput: string;
  dateKey: string;
} {
  const zone = safeZone(timeZone);
  const dateKey = todayDateKey(zone);
  const parts = zonedParts(new Date(), zone);
  const startHour = (parts.hour + 1) % 24;
  const startDateKey =
    parts.hour === 23 ? addDaysKey(dateKey, 1) : dateKey;
  const startInput = `${startDateKey}T${pad(startHour)}:00`;
  const startUtc = zonedDateTimeToUtc(startDateKey, `${pad(startHour)}:00`, zone);
  const endInput = utcToZonedDateTimeInput(
    new Date(startUtc.getTime() + 60 * 60000),
    zone,
  );
  return {
    startInput,
    endInput,
    dateKey,
  };
}

export function safeHttpUrl(value: string | null | undefined): string | null {
  if (!value) {
    return null;
  }
  try {
    const url = new URL(value);
    return url.protocol === 'http:' || url.protocol === 'https:'
      ? url.toString()
      : null;
  } catch {
    return null;
  }
}
