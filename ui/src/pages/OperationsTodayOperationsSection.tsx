import type { FormEvent } from 'react';
import { Link } from 'react-router-dom';
import type { Operation, Party } from '../api/operationsApi';
import { EmptyState, ErrorNotice } from '../components/Feedback';
import { displayValue, fieldEntries } from './operations/shared';

export function OperationsSection({
  operations,
  parties,
  canWrite,
  operationTypeKey,
  title,
  fieldsText,
  selectedPartyId,
  formError,
  submitting,
  onOperationTypeKeyChange,
  onTitleChange,
  onFieldsTextChange,
  onSelectedPartyIdChange,
  onSubmit,
}: {
  operations: Operation[];
  parties: Party[];
  canWrite: boolean;
  operationTypeKey: string;
  title: string;
  fieldsText: string;
  selectedPartyId: string;
  formError: string | null;
  submitting: boolean;
  onOperationTypeKeyChange: (value: string) => void;
  onTitleChange: (value: string) => void;
  onFieldsTextChange: (value: string) => void;
  onSelectedPartyIdChange: (value: string) => void;
  onSubmit: (event: FormEvent) => void;
}) {
  return (
    <section className="card" aria-labelledby="operations-list-heading">
      <h2 id="operations-list-heading">Operations</h2>
      {operations.length === 0 ? (
        <EmptyState>No operations yet.{canWrite ? ' Create one below.' : ''}</EmptyState>
      ) : (
        <div className="table-wrap">
          <table className="table">
            <thead>
              <tr>
                <th>Operation</th>
                <th>Type</th>
                <th>State</th>
                <th>Fields</th>
              </tr>
            </thead>
            <tbody>
              {operations.map((operation) => (
                <tr key={operation.operationId}>
                  <td>
                    <Link
                      to={`/operations/${encodeURIComponent(operation.operationId)}`}
                    >
                      {operation.title}
                    </Link>
                  </td>
                  <td>{operation.operationTypeKey}</td>
                  <td>
                    <span className="badge">{operation.state}</span>
                  </td>
                  <td>
                    {fieldEntries(operation.fields)
                      .slice(0, 3)
                      .map(([key, value]) => `${key}: ${displayValue(value)}`)
                      .join(' · ') || '—'}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      {canWrite ? (
        <form className="operations-form" onSubmit={onSubmit}>
          <h3>New operation</h3>
          <label className="field">
            <span>Operation type key</span>
            <input
              value={operationTypeKey}
              onChange={(event) => onOperationTypeKeyChange(event.target.value)}
              required
            />
          </label>
          <label className="field">
            <span>Client (party, optional)</span>
            <select
              value={selectedPartyId}
              onChange={(event) => onSelectedPartyIdChange(event.target.value)}
            >
              <option value="">No client</option>
              {parties.map((party) => (
                <option key={party.partyId} value={party.partyId}>
                  {party.displayName}
                </option>
              ))}
            </select>
          </label>
          <label className="field">
            <span>Title</span>
            <input
              value={title}
              onChange={(event) => onTitleChange(event.target.value)}
              required
            />
          </label>
          <label className="field">
            <span>Fields (JSON)</span>
            <textarea
              rows={3}
              value={fieldsText}
              onChange={(event) => onFieldsTextChange(event.target.value)}
            />
          </label>
          {formError && (
            <ErrorNotice message={formError} title="Could not create operation" />
          )}
          <div className="actions">
            <button className="primary" type="submit" disabled={submitting}>
              {submitting ? 'Creating…' : 'Create operation'}
            </button>
          </div>
        </form>
      ) : (
        <p className="muted small">
          Creating operations needs the operations.write permission.
        </p>
      )}
    </section>
  );
}
