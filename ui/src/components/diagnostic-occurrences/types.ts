import type { DiagnosticTimeRange } from '../../lib/diagnostics';

export interface DiagnosticFilters {
  range: DiagnosticTimeRange;
  severity: string;
  category: string;
  boundary: string;
  workflow: string;
  run: string;
  step: string;
  provider: string;
  integration: string;
  fingerprint: string;
}

export const INITIAL_DIAGNOSTIC_FILTERS: DiagnosticFilters = {
  range: '24h',
  severity: '',
  category: '',
  boundary: '',
  workflow: '',
  run: '',
  step: '',
  provider: '',
  integration: '',
  fingerprint: '',
};

export const DIAGNOSTIC_PAGE_LIMIT = 50;
