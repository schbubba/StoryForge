import type { ChangeEvent, FormEvent } from 'react';
import {
  DIAGNOSTIC_BOUNDARIES,
  DIAGNOSTIC_CATEGORIES,
  DIAGNOSTIC_SEVERITIES,
  DIAGNOSTIC_TIME_RANGES,
} from '../../lib/diagnostics';
import { BusyButton } from '../Feedback';
import type { DiagnosticFilters } from './types';

interface DiagnosticFilterFormProps {
  idPrefix: string;
  draft: DiagnosticFilters;
  loading: boolean;
  onUpdateDraft: (
    key: keyof DiagnosticFilters,
  ) => (event: ChangeEvent<HTMLInputElement | HTMLSelectElement>) => void;
  onApply: (event: FormEvent<HTMLFormElement>) => void;
  onReset: () => void;
  onRefresh: () => void;
}

export function DiagnosticFilterForm({
  idPrefix,
  draft,
  loading,
  onUpdateDraft,
  onApply,
  onReset,
  onRefresh,
}: DiagnosticFilterFormProps) {
  return (
    <form
      className="diagnostic-filters"
      aria-label="Diagnostic filters"
      onSubmit={onApply}
    >
      <label className="field">
        <span>Time range</span>
        <select
          aria-label="Time range"
          value={draft.range}
          onChange={onUpdateDraft('range')}
        >
          {DIAGNOSTIC_TIME_RANGES.map((range) => (
            <option key={range.value} value={range.value}>
              {range.label}
            </option>
          ))}
        </select>
      </label>
      <label className="field">
        <span>Severity</span>
        <select
          aria-label="Severity"
          value={draft.severity}
          onChange={onUpdateDraft('severity')}
        >
          {DIAGNOSTIC_SEVERITIES.map((severity) => (
            <option key={severity.value} value={severity.value}>
              {severity.label}
            </option>
          ))}
        </select>
      </label>
      <label className="field">
        <span>Category</span>
        <select
          aria-label="Category"
          value={draft.category}
          onChange={onUpdateDraft('category')}
        >
          <option value="">All categories</option>
          {DIAGNOSTIC_CATEGORIES.map((category) => (
            <option key={category} value={category}>
              {category}
            </option>
          ))}
        </select>
      </label>
      <label className="field">
        <span>Boundary</span>
        <select
          aria-label="Boundary"
          value={draft.boundary}
          onChange={onUpdateDraft('boundary')}
        >
          <option value="">All boundaries</option>
          {DIAGNOSTIC_BOUNDARIES.map((boundary) => (
            <option key={boundary} value={boundary}>
              {boundary}
            </option>
          ))}
        </select>
      </label>
      <label className="field" htmlFor={`${idPrefix}-workflow`}>
        <span>Workflow</span>
        <input
          id={`${idPrefix}-workflow`}
          type="text"
          value={draft.workflow}
          onChange={onUpdateDraft('workflow')}
          placeholder="id@version"
        />
      </label>
      <label className="field" htmlFor={`${idPrefix}-run`}>
        <span>Run ID</span>
        <input
          id={`${idPrefix}-run`}
          type="text"
          value={draft.run}
          onChange={onUpdateDraft('run')}
        />
      </label>
      <label className="field" htmlFor={`${idPrefix}-step`}>
        <span>Step ID</span>
        <input
          id={`${idPrefix}-step`}
          type="text"
          value={draft.step}
          onChange={onUpdateDraft('step')}
        />
      </label>
      <label className="field" htmlFor={`${idPrefix}-provider`}>
        <span>Provider</span>
        <input
          id={`${idPrefix}-provider`}
          type="text"
          value={draft.provider}
          onChange={onUpdateDraft('provider')}
        />
      </label>
      <label className="field" htmlFor={`${idPrefix}-integration`}>
        <span>Integration</span>
        <input
          id={`${idPrefix}-integration`}
          type="text"
          value={draft.integration}
          onChange={onUpdateDraft('integration')}
        />
      </label>
      <label className="field" htmlFor={`${idPrefix}-fingerprint`}>
        <span>Fingerprint</span>
        <input
          id={`${idPrefix}-fingerprint`}
          type="text"
          value={draft.fingerprint}
          onChange={onUpdateDraft('fingerprint')}
        />
      </label>
      <div className="actions diagnostic-filter-actions">
        <BusyButton
          className="primary"
          type="submit"
          busy={loading}
          busyLabel="Loading errors and warnings…"
        >
          Apply filters
        </BusyButton>
        <button type="button" onClick={onReset} disabled={loading}>
          Reset filters
        </button>
        <button type="button" onClick={onRefresh} disabled={loading}>
          Refresh
        </button>
      </div>
    </form>
  );
}
