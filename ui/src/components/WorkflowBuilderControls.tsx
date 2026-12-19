import { useEffect, useRef, useState } from 'react';
import type { BuilderDiagnostic } from '../api/workflowBuilderApi';

interface KeyValueRow {
  id: number;
  key: string;
  value: string;
}

function rowsFromEntries(entries: Record<string, string>): KeyValueRow[] {
  return Object.entries(entries).map(([key, value], index) => ({
    id: index + 1,
    key,
    value,
  }));
}

function objectFromRows(rows: readonly KeyValueRow[]): Record<string, string> {
  const result: Record<string, string> = {};
  for (const row of rows) {
    const key = row.key.trim();
    if (key) {
      result[key] = row.value;
    }
  }
  return result;
}

interface KeyValueEditorProps {
  label: string;
  entries: Record<string, string>;
  disabled?: boolean;
  addLabel?: string;
  onChange: (entries: Record<string, string>) => void;
}

export function KeyValueEditor({
  label,
  entries,
  disabled = false,
  addLabel = 'Add entry',
  onChange,
}: KeyValueEditorProps) {
  const [rows, setRows] = useState<KeyValueRow[]>(() =>
    rowsFromEntries(entries),
  );
  const nextId = useRef(rows.length + 1);
  const latestEntries = useRef(entries);
  latestEntries.current = entries;

  useEffect(() => {
    const current = objectFromRows(rows);
    if (JSON.stringify(current) !== JSON.stringify(latestEntries.current)) {
      setRows(rowsFromEntries(latestEntries.current));
      nextId.current =
        Object.keys(latestEntries.current).length + 2;
    }
    // rows is intentionally omitted: edits update both sides together.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [entries]);

  const apply = (next: KeyValueRow[]) => {
    setRows(next);
    onChange(objectFromRows(next));
  };

  return (
    <fieldset className="builder-kv">
      <legend>{label}</legend>
      {rows.length === 0 && (
        <p className="muted small">No entries yet.</p>
      )}
      {rows.map((row, index) => (
        <div className="builder-kv-row" key={row.id}>
          <label className="sr-only" htmlFor={`${label}-key-${row.id}`}>
            {label} key {index + 1}
          </label>
          <input
            id={`${label}-key-${row.id}`}
            placeholder="Key"
            disabled={disabled}
            value={row.key}
            onChange={(event) =>
              apply(
                rows.map((item) =>
                  item.id === row.id
                    ? { ...item, key: event.target.value }
                    : item,
                ),
              )
            }
          />
          <label className="sr-only" htmlFor={`${label}-value-${row.id}`}>
            {label} value {index + 1}
          </label>
          <input
            id={`${label}-value-${row.id}`}
            placeholder="Value"
            disabled={disabled}
            value={row.value}
            onChange={(event) =>
              apply(
                rows.map((item) =>
                  item.id === row.id
                    ? { ...item, value: event.target.value }
                    : item,
                ),
              )
            }
          />
          <button
            type="button"
            className="danger"
            disabled={disabled}
            aria-label={`Remove ${label} entry ${index + 1}`}
            onClick={() => apply(rows.filter((item) => item.id !== row.id))}
          >
            Remove
          </button>
        </div>
      ))}
      <div>
        <button
          type="button"
          disabled={disabled}
          onClick={() => {
            const id = nextId.current;
            nextId.current += 1;
            apply([...rows, { id, key: '', value: '' }]);
          }}
        >
          {addLabel}
        </button>
      </div>
    </fieldset>
  );
}

interface BuilderDiagnosticsProps {
  diagnostics: readonly BuilderDiagnostic[];
  emptyLabel?: string;
}

export function BuilderDiagnostics({
  diagnostics,
  emptyLabel,
}: BuilderDiagnosticsProps) {
  if (diagnostics.length === 0) {
    return emptyLabel ? <p className="muted small">{emptyLabel}</p> : null;
  }
  return (
    <ul className="builder-diagnostics">
      {diagnostics.map((diagnostic, index) => (
        <li key={`${diagnostic.code}-${index}`}>
          <span
            className={
              diagnostic.severity === 'error'
                ? 'diagnostic-severity severity-error'
                : 'diagnostic-severity severity-warning'
            }
          >
            {diagnostic.severity}
          </span>{' '}
          <code>{diagnostic.code}</code>: {diagnostic.message}
          {diagnostic.stepId && (
            <span className="muted small"> (step {diagnostic.stepId})</span>
          )}
          {diagnostic.modelId && (
            <span className="muted small"> (model {diagnostic.modelId})</span>
          )}
          {diagnostic.file && (
            <span className="muted small"> [{diagnostic.file}]</span>
          )}
        </li>
      ))}
    </ul>
  );
}
