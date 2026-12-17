import type { Connection } from '../api/client';
import { BusyButton } from './Feedback';

export function ConnectionCredentialForm({
  connection,
  value,
  busy,
  onChange,
  onSave,
  onRequestRemove,
}: {
  connection: Connection;
  value: string;
  busy: boolean;
  onChange: (value: string) => void;
  onSave: () => void;
  onRequestRemove: () => void;
}) {
  return (
    <>
      <form
        className="provider-endpoint-row"
        noValidate
        onSubmit={(event) => {
          event.preventDefault();
          onSave();
        }}
      >
        <label className="field">
          <span>New API key for {connection.connectionId}</span>
          <input
            type="password"
            autoComplete="new-password"
            value={value}
            onChange={(event) => onChange(event.target.value)}
          />
        </label>
        <BusyButton type="submit" busy={busy} busyLabel="Saving…">
          Save API key for {connection.connectionId}
        </BusyButton>
      </form>
      {connection.secretSet && (
        <div className="actions">
          <BusyButton onClick={onRequestRemove}>
            Remove API key for {connection.connectionId}
          </BusyButton>
        </div>
      )}
    </>
  );
}
