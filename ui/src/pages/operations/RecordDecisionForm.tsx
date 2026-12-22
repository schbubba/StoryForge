import { useState, type FormEvent } from 'react';
import { operationsApi } from '../../api/operationsApi';
import { ErrorNotice } from '../../components/Feedback';

export function RecordDecisionForm({
  workItemId,
  decisionId,
  onRecorded,
}: {
  workItemId: string;
  decisionId: string;
  onRecorded: () => void;
}) {
  const [outcome, setOutcome] = useState('approved');
  const [note, setNote] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    setError(null);
    setBusy(true);
    try {
      await operationsApi.recordWorkItemDecision(workItemId, {
        decisionId,
        outcome,
        note: note.trim() || undefined,
      });
      setNote('');
      onRecorded();
    } catch (cause) {
      setError(
        cause instanceof Error ? cause.message : 'Could not record the decision.',
      );
    } finally {
      setBusy(false);
    }
  };

  return (
    <form className="operations-inline-form" onSubmit={submit}>
      <label className="field">
        <span>Outcome</span>
        <select
          value={outcome}
          onChange={(event) => setOutcome(event.target.value)}
        >
          <option value="approved">approved</option>
          <option value="rejected">rejected</option>
          <option value="change_requested">change_requested</option>
        </select>
      </label>
      <label className="field">
        <span>Note</span>
        <input value={note} onChange={(event) => setNote(event.target.value)} />
      </label>
      {error && <ErrorNotice message={error} title="Could not record decision" />}
      <div className="actions">
        <button className="primary" type="submit" disabled={busy}>
          {busy ? 'Recording…' : 'Record decision'}
        </button>
      </div>
    </form>
  );
}
