import type {
  DiagnosticEventRecord,
  DiagnosticOccurrence,
} from '../api/types';

export const DIAGNOSTIC_SEVERITIES = [
  { value: '', label: 'Errors and warnings' },
  { value: 'error', label: 'Errors' },
  { value: 'warning', label: 'Warnings' },
] as const;

export const DIAGNOSTIC_CATEGORIES = [
  'workflow',
  'validation',
  'inference',
  'provider',
  'integration',
  'configuration',
  'security',
  'storage',
  'host',
  'runtime',
] as const;

export const DIAGNOSTIC_BOUNDARIES = [
  'host.api',
  'host.cli',
  'host.conductor',
  'host.persistence',
  'workflow.runtime',
  'inference.service',
  'provider.adapter',
  'integration.catalog',
] as const;

export const DIAGNOSTIC_TIME_RANGES = [
  { value: '1h', label: 'Last hour', ms: 60 * 60 * 1000 },
  { value: '24h', label: 'Last 24 hours', ms: 24 * 60 * 60 * 1000 },
  { value: '7d', label: 'Last 7 days', ms: 7 * 24 * 60 * 60 * 1000 },
  { value: '30d', label: 'Last 30 days', ms: 30 * 24 * 60 * 60 * 1000 },
] as const;

export type DiagnosticTimeRange = (typeof DIAGNOSTIC_TIME_RANGES)[number]['value'];

export function diagnosticSince(
  range: DiagnosticTimeRange,
  now: number = Date.now(),
): string {
  const match = DIAGNOSTIC_TIME_RANGES.find((item) => item.value === range);
  return new Date(now - (match?.ms ?? 24 * 60 * 60 * 1000)).toISOString();
}

export function isDebugSeverity(severity: string | null | undefined): boolean {
  return (severity ?? '').trim().toLowerCase() === 'debug';
}

export function isVisibleOccurrence(occurrence: DiagnosticOccurrence): boolean {
  return (
    typeof occurrence?.occurrenceId === 'string' &&
    occurrence.occurrenceId.length > 0 &&
    typeof occurrence.message === 'string' &&
    !isDebugSeverity(occurrence.severity)
  );
}

export function visibleStructuredDiagnostics(
  events: DiagnosticEventRecord[] | null | undefined,
): DiagnosticEventRecord[] {
  if (!Array.isArray(events)) {
    return [];
  }
  return events.filter(
    (event) =>
      event !== null &&
      typeof event === 'object' &&
      !isDebugSeverity(event.severity) &&
      (typeof event.code === 'string' || typeof event.message === 'string'),
  );
}

export function severityLabel(severity: string | null | undefined): string {
  const value = (severity ?? '').trim().toLowerCase();
  if (value === 'error') {
    return 'Error';
  }
  if (value === 'warning') {
    return 'Warning';
  }
  if (value === 'debug') {
    return 'Debug';
  }
  return value ? value : 'Unknown';
}

export function severityTone(
  severity: string | null | undefined,
): 'error' | 'warning' | 'neutral' {
  const value = (severity ?? '').trim().toLowerCase();
  if (value === 'error') {
    return 'error';
  }
  if (value === 'warning') {
    return 'warning';
  }
  return 'neutral';
}

export function fingerprintGroupKey(
  occurrence: Pick<DiagnosticOccurrence, 'fingerprint' | 'fingerprintVersion'>,
): string {
  return `${occurrence.fingerprintVersion}:${occurrence.fingerprint}`;
}

export interface DiagnosticFingerprintGroup {
  key: string;
  fingerprint: string;
  fingerprintVersion: string;
  code: string;
  severity: string;
  category: string;
  sourceBoundary: string;
  message: string;
  count: number;
  firstSeenAt: string;
  lastSeenAt: string;
  occurrences: DiagnosticOccurrence[];
}

export function groupOccurrencesByFingerprint(
  occurrences: DiagnosticOccurrence[],
): DiagnosticFingerprintGroup[] {
  const groups = new Map<string, DiagnosticFingerprintGroup>();
  for (const occurrence of occurrences) {
    if (!isVisibleOccurrence(occurrence)) {
      continue;
    }
    const key = fingerprintGroupKey(occurrence);
    const existing = groups.get(key);
    if (!existing) {
      groups.set(key, {
        key,
        fingerprint: occurrence.fingerprint,
        fingerprintVersion: occurrence.fingerprintVersion,
        code: occurrence.code,
        severity: occurrence.severity,
        category: occurrence.category,
        sourceBoundary: occurrence.sourceBoundary,
        message: occurrence.message,
        count: 1,
        firstSeenAt: occurrence.timestamp,
        lastSeenAt: occurrence.timestamp,
        occurrences: [occurrence],
      });
      continue;
    }
    existing.count += 1;
    existing.occurrences.push(occurrence);
    if (Date.parse(occurrence.timestamp) < Date.parse(existing.firstSeenAt)) {
      existing.firstSeenAt = occurrence.timestamp;
    }
    if (Date.parse(occurrence.timestamp) > Date.parse(existing.lastSeenAt)) {
      existing.lastSeenAt = occurrence.timestamp;
    }
  }
  return Array.from(groups.values()).sort(
    (left, right) => Date.parse(right.lastSeenAt) - Date.parse(left.lastSeenAt),
  );
}

export interface DiagnosticLinkTarget {
  runPath: string | null;
  stepPath: string | null;
}

export function diagnosticLinks(
  occurrence: Pick<DiagnosticOccurrence, 'runId' | 'stepId' | 'attempt'>,
): DiagnosticLinkTarget {
  if (!occurrence.runId) {
    return { runPath: null, stepPath: null };
  }
  const runPath = `/runs/${encodeURIComponent(occurrence.runId)}`;
  if (!occurrence.stepId) {
    return { runPath, stepPath: null };
  }
  const attempt = occurrence.attempt ?? null;
  const hash =
    attempt !== null
      ? `#step-${encodeURIComponent(occurrence.stepId)}-${attempt}`
      : '#run-history';
  return {
    runPath,
    stepPath: `${runPath}${hash}`,
  };
}

const SAFE_DETAIL_KEYS = new Set([
  'attempt',
  'count',
  'error_family',
  'http_status',
  'limit',
  'limit_name',
  'retry_after_seconds',
  'setting',
  'status_code',
  'upstream_status',
]);

export function safeDetailEntries(
  details: Record<string, unknown> | null | undefined,
): Array<[string, string]> {
  if (!details || typeof details !== 'object' || Array.isArray(details)) {
    return [];
  }
  const entries: Array<[string, string]> = [];
  for (const [key, value] of Object.entries(details)) {
    if (!SAFE_DETAIL_KEYS.has(key)) {
      continue;
    }
    if (
      typeof value === 'string' ||
      typeof value === 'number' ||
      typeof value === 'boolean' ||
      value === null
    ) {
      entries.push([key, value === null ? '—' : String(value)]);
    }
  }
  return entries.slice(0, 16);
}
