import { request } from '../http';

let keySequence = 0;

export function newIdempotencyKey(prefix = 'operations-ui'): string {
  const random =
    typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function'
      ? crypto.randomUUID()
      : `${Date.now().toString(36)}-${(keySequence += 1).toString(36)}`;
  return `${prefix}-${random}`;
}

export function post<T>(path: string, body: unknown, prefix: string): Promise<T> {
  return request<T>(path, {
    method: 'POST',
    headers: { 'Idempotency-Key': newIdempotencyKey(prefix) },
    body: JSON.stringify(body ?? {}),
  });
}

export function put<T>(path: string, body: unknown, prefix: string): Promise<T> {
  return request<T>(path, {
    method: 'PUT',
    headers: { 'Idempotency-Key': newIdempotencyKey(prefix) },
    body: JSON.stringify(body ?? {}),
  });
}

export function queryString(params: Record<string, string | number | undefined | null>) {
  const search = new URLSearchParams();
  for (const [key, value] of Object.entries(params)) {
    if (value !== undefined && value !== null && value !== '') {
      search.set(key, String(value));
    }
  }
  const text = search.toString();
  return text ? `?${text}` : '';
}

export const operationPath = (operationId: string) =>
  `/api/operations/${encodeURIComponent(operationId)}`;
export const workItemPath = (workItemId: string) =>
  `/api/operations/work-items/${encodeURIComponent(workItemId)}`;
export const queuePath = (queueId: string) =>
  `/api/operations/queues/${encodeURIComponent(queueId)}`;
export const rulePath = (ruleId: string) =>
  `/api/operations/rules/${encodeURIComponent(ruleId)}`;
export const triggerPath = (triggerId: string) =>
  `/api/operations/triggers/${encodeURIComponent(triggerId)}`;
export const calendarPath = (calendarId: string) =>
  `/api/operations/calendars/${encodeURIComponent(calendarId)}`;
export const resourceTypePath = (resourceTypeId: string) =>
  `/api/operations/resource-types/${encodeURIComponent(resourceTypeId)}`;
export const resourcePath = (resourceId: string) =>
  `/api/operations/resources/${encodeURIComponent(resourceId)}`;
export const reservationSetPath = (reservationSetId: string) =>
  `/api/operations/reservations/${encodeURIComponent(reservationSetId)}`;
