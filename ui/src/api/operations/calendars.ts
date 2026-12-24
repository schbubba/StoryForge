import { request, requestDetailed } from '../http';

import { calendarPath, newIdempotencyKey, post, put } from './shared';

import type { Commitment } from './operations';

export type OrganizationTimeZone = {
  organizationId: string;
  timeZone: string;
  updatedAt?: string | null;
  updatedByUserId?: string | null;
};

export type CalendarTimeWindow = {
  start: string;
  end: string;
};

export type CalendarWeeklyWindow = {
  dayOfWeek: string;
  start: string;
  end: string;
};

export type CalendarDateOverride = {
  date: string;
  windows: CalendarTimeWindow[];
  reasonCode?: string | null;
};

export type CalendarDatedException = {
  date: string;
  windows: CalendarTimeWindow[];
  reasonCode?: string | null;
};

export type CalendarClosure = {
  startDate: string;
  endDate: string;
  reasonCode?: string | null;
};

export type Calendar = {
  calendarId: string;
  organizationId: string;
  name: string;
  description?: string | null;
  timeZone: string;
  weeklyWindows: CalendarWeeklyWindow[];
  dateOverrides: CalendarDateOverride[];
  datedExceptions: CalendarDatedException[];
  closures: CalendarClosure[];
  version: number;
  createdAt: string;
  updatedAt: string;
};

export type CalendarWriteRequest = {
  name?: string;
  description?: string | null;
  timeZone?: string;
  weeklyWindows?: CalendarWeeklyWindow[];
  dateOverrides?: CalendarDateOverride[];
  datedExceptions?: CalendarDatedException[];
  closures?: CalendarClosure[];
};

export type CommitmentRiskPolicy = {
  organizationId: string;
  operationTypeKey?: string | null;
  atRiskLeadSeconds: number;
  requireIncompleteWork: boolean;
  updatedAt: string;
};

export type CommitmentRiskPolicyView = {
  defaultPolicy: CommitmentRiskPolicy;
  operationTypePolicies: CommitmentRiskPolicy[];
};

export type CommitmentRiskItem = {
  commitment: Commitment;
  operationTypeKey: string;
  riskStatus: string;
  reasonCode: string;
  effectiveDueAt?: string | null;
  referenceAt?: string | null;
  breachAt?: string | null;
  breachedAt?: string | null;
};

export const calendarsApi = {
  organizationTimeZone: () =>
    request<OrganizationTimeZone>('/api/operations/organization-time-zone'),

  updateOrganizationTimeZone: (timeZone: string) =>
    put<OrganizationTimeZone>(
      '/api/operations/organization-time-zone',
      { timeZone },
      'organization-time-zone',
    ),

  calendars: () => request<{ items: Calendar[] }>('/api/operations/calendars'),

  calendar: (calendarId: string) => request<Calendar>(calendarPath(calendarId)),

  createCalendar: (body: CalendarWriteRequest) =>
    post<Calendar>('/api/operations/calendars', body, 'calendar'),

  updateCalendar: async (calendarId: string, body: CalendarWriteRequest) => {
    const { etag } = await requestDetailed<Calendar>(calendarPath(calendarId));
    return request<Calendar>(calendarPath(calendarId), {
      method: 'PATCH',
      headers: {
        'Idempotency-Key': newIdempotencyKey('calendar'),
        ...(etag ? { 'If-Match': etag } : {}),
      },
      body: JSON.stringify(body),
    });
  },

  deleteCalendar: async (calendarId: string) => {
    const { etag } = await requestDetailed<Calendar>(calendarPath(calendarId));
    return request<{ deleted: boolean; calendarId: string }>(
      calendarPath(calendarId),
      {
        method: 'DELETE',
        headers: {
          'Idempotency-Key': newIdempotencyKey('calendar-delete'),
          ...(etag ? { 'If-Match': etag } : {}),
        },
      },
    );
  },

  riskPolicy: () =>
    request<CommitmentRiskPolicyView>('/api/operations/risk-policy'),

  updateRiskPolicy: (body: {
    operationTypeKey?: string;
    atRiskLeadSeconds: number;
    requireIncompleteWork: boolean;
  }) => put<CommitmentRiskPolicy>('/api/operations/risk-policy', body, 'risk-policy'),
};
