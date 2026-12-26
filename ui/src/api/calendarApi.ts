import { request, requestDetailed } from './http';
import { newIdempotencyKey, post } from './operations/shared';

export type CalendarSourceType =
  | 'native_event'
  | 'commitment'
  | 'work_item'
  | 'decision'
  | 'reservation'
  | 'automation_trigger';

export type CalendarEntryAction =
  | 'open'
  | 'edit_in_calendar'
  | 'edit_in_owner'
  | 'fulfill_commitment'
  | 'cancel_commitment'
  | 'complete_work_item'
  | 'cancel_work_item'
  | 'assign_work_item'
  | 'decide'
  | 'confirm_reservation'
  | 'move_reservation'
  | 'cancel_reservation'
  | 'fulfill_reservation'
  | 'mark_no_show'
  | 'retry_trigger'
  | 'toggle_trigger';

export type PlatformCalendarEntrySource = {
  sourceType: CalendarSourceType | string;
  sourceId: string;
  calendarId?: string;
  reservationSetId?: string;
  operationId?: string;
  projectId?: string;
  resourceId?: string;
};

export type PlatformCalendarEntry = {
  entryId: string;
  entryType: CalendarSourceType | string;
  source: PlatformCalendarEntrySource;
  title: string;
  startAt?: string;
  endAt?: string;
  pointInTime: boolean;
  allDay: boolean;
  startDate?: string;
  endDateExclusive?: string;
  timeZone: string;
  status: string;
  category: string;
  visibility: string;
  deepLink?: string;
  editableInCalendar: boolean;
  allowedActions: CalendarEntryAction[] | string[];
  sourceVersion?: number;
};

export type PlatformCalendarSourceStatus = {
  source: CalendarSourceType | string;
  status: 'ok' | 'forbidden' | 'unavailable' | 'truncated' | string;
  count: number;
  reasonCode?: string;
};

export type PlatformCalendarEntriesResponse = {
  asOf: string;
  generatedAt: string;
  displayTimeZone: string;
  range: { from: string; to: string };
  entries: PlatformCalendarEntry[];
  nextCursor?: string | null;
  truncated: boolean;
  sourceStatus: PlatformCalendarSourceStatus[];
};

export type PlatformCalendar = {
  calendarId: string;
  organizationId: string;
  scope: 'personal' | 'project' | 'organization' | string;
  ownerUserId?: string | null;
  projectId?: string | null;
  name: string;
  description?: string | null;
  timeZone: string;
  status: 'active' | 'archived' | string;
  version: number;
  createdAt: string;
  updatedAt: string;
};

export type PlatformCalendarRecurrence = {
  frequency: 'DAILY' | 'WEEKLY' | string;
  interval: number;
  byDay: string[];
  count?: number | null;
  until?: string | null;
};

export type PlatformCalendarRecurrenceInput = {
  frequency: 'DAILY' | 'WEEKLY';
  interval: number;
  byDay: string[];
  count?: number | null;
  until?: string | null;
};

export type PlatformCalendarOccurrenceException = {
  occurrenceKey: string;
  action: string;
  allDay?: boolean | null;
  startAt?: string | null;
  endAt?: string | null;
  startDate?: string | null;
  endDateExclusive?: string | null;
  title?: string | null;
  description?: string | null;
  location?: string | null;
  meetingUrl?: string | null;
  reminders?: PlatformCalendarReminder[] | null;
};

export type PlatformCalendarParticipant = {
  userId: string;
  role: 'organizer' | 'attendee' | string;
  response: 'pending' | 'accepted' | 'tentative' | 'declined' | string;
};

export type PlatformCalendarReminder = {
  minutesBefore: number;
  method: 'display' | string;
};

export type PlatformCalendarEvent = {
  eventId: string;
  calendarId: string;
  organizationId: string;
  organizerUserId: string;
  title: string;
  description?: string | null;
  location?: string | null;
  meetingUrl?: string | null;
  visibility: string;
  status: string;
  allDay: boolean;
  startAt?: string | null;
  endAt?: string | null;
  startDate?: string | null;
  endDateExclusive?: string | null;
  timeZone: string;
  recurrence?: PlatformCalendarRecurrence | null;
  exceptions: PlatformCalendarOccurrenceException[];
  participants: PlatformCalendarParticipant[];
  reminders: PlatformCalendarReminder[];
  sequence: number;
  version: number;
  createdAt: string;
  updatedAt: string;
  cancelledAt?: string | null;
};

export type PlatformCalendarEventBusy = {
  eventId: string;
  calendarId: string;
  visibility: 'busy' | string;
  status: string;
  allDay: boolean;
  startAt?: string | null;
  endAt?: string | null;
  startDate?: string | null;
  endDateExclusive?: string | null;
  timeZone: string;
  sequence: number;
  version: number;
  updatedAt: string;
  cancelledAt?: string | null;
};

export type PlatformCalendarEventResponse =
  | PlatformCalendarEvent
  | PlatformCalendarEventBusy;

export type PlatformCalendarEventInput = {
  calendarId?: string;
  title?: string;
  description?: string | null;
  location?: string | null;
  meetingUrl?: string | null;
  visibility?: 'default' | 'private' | string;
  status?: 'confirmed' | 'tentative' | string;
  allDay?: boolean;
  startAt?: string;
  endAt?: string;
  startDate?: string;
  endDateExclusive?: string;
  timeZone?: string;
  recurrence?: PlatformCalendarRecurrenceInput | null;
  participants?: PlatformCalendarParticipant[];
  reminders?: PlatformCalendarReminder[];
};

export type PlatformCalendarOccurrenceInput = {
  title?: string;
  description?: string | null;
  location?: string | null;
  meetingUrl?: string | null;
  allDay?: boolean;
  startAt?: string;
  endAt?: string;
  startDate?: string;
  endDateExclusive?: string;
  reminders?: PlatformCalendarReminder[] | null;
};

export type PlatformCalendarEntriesQuery = {
  from: string;
  to: string;
  timeZone?: string;
  sources?: string[];
  calendarIds?: string[];
  projectId?: string;
  operationId?: string;
  resourceId?: string;
  includeCancelled?: boolean;
  asOf?: string;
  limit?: number;
  cursor?: string;
};

function entriesQueryString(params: PlatformCalendarEntriesQuery): string {
  const search = new URLSearchParams();
  const add = (key: string, value: string | number | boolean | undefined) => {
    if (value !== undefined && value !== '') {
      search.set(key, String(value));
    }
  };
  add('from', params.from);
  add('to', params.to);
  add('timeZone', params.timeZone);
  if (params.sources && params.sources.length > 0) {
    search.set('sources', params.sources.join(','));
  }
  if (params.calendarIds && params.calendarIds.length > 0) {
    search.set('calendarIds', params.calendarIds.join(','));
  }
  add('projectId', params.projectId);
  add('operationId', params.operationId);
  add('resourceId', params.resourceId);
  if (params.includeCancelled !== undefined) {
    search.set('includeCancelled', String(params.includeCancelled));
  }
  add('asOf', params.asOf);
  add('limit', params.limit);
  add('cursor', params.cursor);
  const text = search.toString();
  return text ? `?${text}` : '';
}

const eventPath = (eventId: string) =>
  `/api/calendar/events/${encodeURIComponent(eventId)}`;

const occurrencePath = (eventId: string, occurrenceKey: string) =>
  `${eventPath(eventId)}/occurrences/${encodeURIComponent(occurrenceKey)}`;

function writeHeaders(prefix: string, etag?: string | null) {
  return {
    'Idempotency-Key': newIdempotencyKey(prefix),
    ...(etag ? { 'If-Match': etag } : {}),
  };
}

export const calendarApi = {
  entries: (params: PlatformCalendarEntriesQuery) =>
    request<PlatformCalendarEntriesResponse>(
      `/api/calendar/entries${entriesQueryString(params)}`,
    ),

  calendars: () =>
    request<{ calendars: PlatformCalendar[] }>('/api/calendar/calendars'),

  event: (eventId: string) =>
    requestDetailed<PlatformCalendarEventResponse>(eventPath(eventId)),

  createEvent: (body: PlatformCalendarEventInput) =>
    post<PlatformCalendarEvent>('/api/calendar/events', body, 'calendar-event'),

  updateEvent: (
    eventId: string,
    body: PlatformCalendarEventInput,
    etag?: string | null,
  ) =>
    request<PlatformCalendarEvent>(eventPath(eventId), {
      method: 'PATCH',
      headers: writeHeaders('calendar-event-update', etag),
      body: JSON.stringify(body),
    }),

  cancelEvent: async (eventId: string, etag?: string | null) =>
    request<PlatformCalendarEvent>(`${eventPath(eventId)}/cancel`, {
      method: 'POST',
      headers: writeHeaders('calendar-event-cancel', etag),
      body: '{}',
    }),

  updateOccurrence: (
    eventId: string,
    occurrenceKey: string,
    body: PlatformCalendarOccurrenceInput,
    etag?: string | null,
  ) =>
    request<PlatformCalendarEvent>(occurrencePath(eventId, occurrenceKey), {
      method: 'PATCH',
      headers: writeHeaders('calendar-occurrence-update', etag),
      body: JSON.stringify(body),
    }),

  cancelOccurrence: async (
    eventId: string,
    occurrenceKey: string,
    etag?: string | null,
  ) =>
    request<PlatformCalendarEvent>(occurrencePath(eventId, occurrenceKey), {
      method: 'DELETE',
      headers: writeHeaders('calendar-occurrence-cancel', etag),
      body: '{}',
    }),
};
