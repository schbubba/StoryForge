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

export type PlatformCalendarFeed = {
  feedId: string;
  calendarId: string;
  organizationId: string;
  scope: string;
  publisherUserId: string;
  fields: string[];
  status: 'active' | 'revoked' | string;
  tokenVersion: number;
  createdAt: string;
  rotatedAt?: string | null;
  revokedAt?: string | null;
  updatedAt: string;
  version: number;
  feedUrl?: string | null;
};

export type PlatformCalendarFeedPreviewEntry = {
  eventId: string;
  title: string;
  allDay: boolean;
  startAt?: string | null;
  endAt?: string | null;
  startDate?: string | null;
  endDateExclusive?: string | null;
  timeZone: string;
  status: string;
  sequence: number;
  description?: string | null;
  location?: string | null;
  reminders?: number[] | null;
};

export type PlatformCalendarFeedPreview = {
  calendarId: string;
  from: string;
  to: string;
  fields: string[];
  entries: PlatformCalendarFeedPreviewEntry[];
  excludedPrivateCount: number;
  entryCount: number;
  truncated: boolean;
  warnings: string[];
};

export type PlatformCalendarConnection = {
  connectionId: string;
  provider: string;
  ownerType: string;
  ownerUserId: string;
  status: string;
  grantedScopes: string[];
  accountLabel?: string | null;
  createdAt: string;
  updatedAt: string;
  revokedAt?: string | null;
  version: number;
};

export type PlatformCalendarBinding = {
  bindingId: string;
  connectionId: string;
  calendarId: string;
  direction: string;
  status: string;
  externalCalendarId: string;
  lastSuccessAt?: string | null;
  lastErrorCode?: string | null;
  version: number;
  createdAt: string;
  updatedAt: string;
};

export type PlatformCalendarGoogleStart = {
  authorizationUrl: string;
  state: string;
  codeChallenge: string;
  codeChallengeMethod: string;
  scopes: string[];
  consentText: string;
  returnRoute: string;
};

export type PlatformCalendarSyncBindingStatus = {
  bindingId: string;
  calendarId: string;
  direction: string;
  status: string;
  externalCalendarId: string;
  lastSuccessAt?: string | null;
  lastErrorCode?: string | null;
  pendingCount: number;
  unknownCount: number;
  failedCount: number;
  conflictCount: number;
  skippedUnsupportedCount: number;
  version: number;
};

export type PlatformCalendarSyncStatus = {
  connections: Array<
    PlatformCalendarConnection & {
      bindings: PlatformCalendarSyncBindingStatus[];
    }
  >;
};

export type PlatformCalendarConflict = {
  conflictId: string;
  connectionId: string;
  bindingId: string;
  eventId: string;
  fields: string[];
  localVersion: number;
  externalEtag?: string | null;
  state: string;
  version: number;
  createdAt: string;
  updatedAt: string;
};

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

  feeds: () =>
    request<{ feeds: PlatformCalendarFeed[] }>('/api/calendar/feeds'),

  previewFeed: (calendarId: string, fields: string[]) =>
    request<PlatformCalendarFeedPreview>('/api/calendar/feeds/preview', {
      method: 'POST',
      body: JSON.stringify({ calendarId, fields }),
    }),

  createFeed: (calendarId: string, fields: string[]) =>
    request<PlatformCalendarFeed>('/api/calendar/feeds', {
      method: 'POST',
      headers: writeHeaders('calendar-feed'),
      body: JSON.stringify({ calendarId, fields }),
    }),

  updateFeed: (feedId: string, fields: string[], etag?: string | null) =>
    request<PlatformCalendarFeed>(`/api/calendar/feeds/${encodeURIComponent(feedId)}`, {
      method: 'PATCH',
      headers: writeHeaders('calendar-feed-update', etag),
      body: JSON.stringify({ fields }),
    }),

  rotateFeed: (feedId: string, etag?: string | null) =>
    request<PlatformCalendarFeed>(
      `/api/calendar/feeds/${encodeURIComponent(feedId)}/rotate`,
      {
        method: 'POST',
        headers: writeHeaders('calendar-feed-rotate', etag),
        body: '{}',
      },
    ),

  revokeFeed: (feedId: string, etag?: string | null) =>
    request<{ feedId: string; status: string; revokedAt?: string | null; fields: string[]; version: number }>(`/api/calendar/feeds/${encodeURIComponent(feedId)}`, {
      method: 'DELETE',
      headers: writeHeaders('calendar-feed-revoke', etag),
      body: '{}',
    }),

  connections: () =>
    request<{ connections: PlatformCalendarConnection[] }>('/api/calendar/connections'),

  startGoogleConnection: (returnRoute = '/calendar') =>
    request<PlatformCalendarGoogleStart>('/api/calendar/connections/google/start', {
      method: 'POST',
      body: JSON.stringify({ ownerType: 'user', returnRoute }),
    }),

  disconnectConnection: (connectionId: string, etag?: string | null) =>
    request<PlatformCalendarConnection>(
      `/api/calendar/connections/${encodeURIComponent(connectionId)}`,
      {
        method: 'DELETE',
        headers: writeHeaders('calendar-connection-disconnect', etag),
        body: '{}',
      },
    ),

  bindings: (connectionId: string) =>
    request<{ bindings: PlatformCalendarBinding[] }>(
      `/api/calendar/connections/${encodeURIComponent(connectionId)}/bindings`,
    ),

  createBinding: (connectionId: string, calendarId: string) =>
    request<PlatformCalendarBinding>(
      `/api/calendar/connections/${encodeURIComponent(connectionId)}/bindings`,
      {
        method: 'POST',
        headers: writeHeaders('calendar-binding'),
        body: JSON.stringify({ calendarId }),
      },
    ),

  updateBinding: (
    bindingId: string,
    status: 'active' | 'paused' | 'disabled',
    etag?: string | null,
  ) =>
    request<PlatformCalendarBinding>(
      `/api/calendar/sync/bindings/${encodeURIComponent(bindingId)}`,
      {
        method: 'PATCH',
        headers: writeHeaders('calendar-binding-update', etag),
        body: JSON.stringify({ status }),
      },
    ),

  syncConnection: (connectionId: string) =>
    request<{ queued: boolean; enqueued: number; processed: number; skipped: Array<{ eventId: string; bindingId: string; reasonCode: string }> }>(
      `/api/calendar/connections/${encodeURIComponent(connectionId)}/sync`,
      { method: 'POST' },
    ),

  syncStatus: () =>
    request<PlatformCalendarSyncStatus>('/api/calendar/sync/status'),

  conflicts: () =>
    request<{ conflicts: PlatformCalendarConflict[] }>('/api/calendar/sync/conflicts'),

  resolveConflict: (
    conflictId: string,
    resolution: 'local' | 'external',
    etag?: string | null,
  ) =>
    request<{ conflictId: string; state: string; resolution: string; eventId: string }>(
      `/api/calendar/sync/conflicts/${encodeURIComponent(conflictId)}/resolve`,
      {
        method: 'POST',
        headers: writeHeaders('calendar-conflict-resolve', etag),
        body: JSON.stringify({ resolution }),
      },
    ),
};
