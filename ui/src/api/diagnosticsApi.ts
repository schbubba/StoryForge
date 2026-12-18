import { request } from './http';
import type {
  DiagnosticOccurrence,
  DiagnosticOccurrencePage,
  DiagnosticOccurrenceQuery,
} from './types';

function occurrenceQuery(query: DiagnosticOccurrenceQuery): URLSearchParams {
  const params = new URLSearchParams({
    limit: String(Math.min(100, Math.max(1, query.limit ?? 50))),
    offset: String(Math.max(0, query.offset ?? 0)),
  });
  const values: Array<[string, string | number | undefined]> = [
    ['since', query.since],
    ['until', query.until],
    ['severity', query.severity],
    ['category', query.category],
    ['boundary', query.boundary],
    ['code', query.code],
    ['operation', query.operation],
    ['workflow', query.workflow],
    ['run', query.run],
    ['step', query.step],
    ['attempt', query.attempt],
    ['project', query.project],
    ['provider', query.provider],
    ['integration', query.integration],
    ['connection', query.connection],
    ['fingerprint', query.fingerprint],
    ['trace', query.trace],
  ];
  for (const [name, value] of values) {
    if (value === undefined || value === null) {
      continue;
    }
    const text = String(value).trim();
    if (text) {
      params.set(name, text);
    }
  }
  return params;
}

export const diagnosticsApi = {
  listDiagnosticOccurrences: (query: DiagnosticOccurrenceQuery = {}) =>
    request<DiagnosticOccurrencePage>(
      `/api/diagnostics/occurrences?${occurrenceQuery(query).toString()}`,
    ),

  getDiagnosticOccurrence: (occurrenceId: string) =>
    request<DiagnosticOccurrence>(
      `/api/diagnostics/occurrences/${encodeURIComponent(occurrenceId)}`,
    ),
};
