import type { FormEvent } from 'react';
import type { Party } from '../api/operationsApi';
import { EmptyState, ErrorNotice } from '../components/Feedback';

export function ClientsSection({
  parties,
  canWrite,
  partyName,
  partyKind,
  partyError,
  partyBusy,
  onPartyNameChange,
  onPartyKindChange,
  onSubmit,
}: {
  parties: Party[];
  canWrite: boolean;
  partyName: string;
  partyKind: string;
  partyError: string | null;
  partyBusy: boolean;
  onPartyNameChange: (value: string) => void;
  onPartyKindChange: (value: string) => void;
  onSubmit: (event: FormEvent) => void;
}) {
  return (
    <section className="card" aria-labelledby="clients-heading">
      <h2 id="clients-heading">Clients</h2>
      {parties.length === 0 ? (
        <EmptyState>No clients yet.</EmptyState>
      ) : (
        <ul>
          {parties.map((party) => (
            <li key={party.partyId}>
              {party.displayName} ({party.kind})
            </li>
          ))}
        </ul>
      )}
      {canWrite && (
        <form className="operations-form" onSubmit={onSubmit}>
          <label className="field">
            <span>Client name</span>
            <input
              value={partyName}
              onChange={(event) => onPartyNameChange(event.target.value)}
              required
            />
          </label>
          <label className="field">
            <span>Client kind</span>
            <select
              value={partyKind}
              onChange={(event) => onPartyKindChange(event.target.value)}
            >
              <option value="organization">organization</option>
              <option value="person">person</option>
            </select>
          </label>
          {partyError && (
            <ErrorNotice message={partyError} title="Could not create client" />
          )}
          <div className="actions">
            <button className="primary" type="submit" disabled={partyBusy}>
              {partyBusy ? 'Creating…' : 'Create client'}
            </button>
          </div>
        </form>
      )}
    </section>
  );
}
