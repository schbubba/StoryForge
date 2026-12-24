import type {
  Calendar,
  ReservationSet,
  Resource,
  ResourceType,
} from '../../api/operationsApi';

export function pad(value: number): string {
  return String(value).padStart(2, '0');
}

export function toLocalInput(date: Date): string {
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(
    date.getDate(),
  )}T${pad(date.getHours())}:${pad(date.getMinutes())}`;
}

export function initialRange() {
  const start = new Date();
  start.setHours(0, 0, 0, 0);
  const end = new Date(start.getTime() + 24 * 60 * 60 * 1000);
  return { from: toLocalInput(start), to: toLocalInput(end) };
}

export function parseJsonArray<T>(text: string, label: string): T[] {
  const value: unknown = JSON.parse(text);
  if (!Array.isArray(value)) {
    throw new Error(`${label} must be a JSON array.`);
  }
  return value as T[];
}

export function errorText(cause: unknown, fallback: string): string {
  return cause instanceof Error ? cause.message : fallback;
}

export function utc(value: string): string {
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) {
    throw new Error('Enter a valid date and time.');
  }
  return date.toISOString();
}

export function optionalUtc(value: string): string | undefined {
  return value.trim() ? utc(value) : undefined;
}

export type ConflictView = {
  code: string;
  detail: string;
  failingResourceId: string;
  competingReservationIds: string[];
};

export type ResourcesPageData = {
  resourceTypes: ResourceType[];
  resources: Resource[];
  calendars: Calendar[];
  reservations: ReservationSet[];
};

export const rangeDefaults = initialRange();
export const defaultStartIso = new Date(rangeDefaults.from).toISOString();
export const defaultEndIso = new Date(rangeDefaults.to).toISOString();
