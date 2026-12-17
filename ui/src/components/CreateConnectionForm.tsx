import { BusyButton } from './Feedback';

export type CreateConnectionValues = {
  serviceKind: string;
  label: string;
  accountLabel: string;
};

export function CreateConnectionForm({
  values,
  busy,
  onChange,
  onSubmit,
}: {
  values: CreateConnectionValues;
  busy: boolean;
  onChange: (values: CreateConnectionValues) => void;
  onSubmit: () => void;
}) {
  return (
    <>
      <h3>Add a connection</h3>
      <form
        noValidate
        onSubmit={(event) => {
          event.preventDefault();
          onSubmit();
        }}
      >
        <label className="field">
          <span>Service kind</span>
          <input
            type="text"
            placeholder="inference:openai"
            value={values.serviceKind}
            onChange={(event) =>
              onChange({ ...values, serviceKind: event.target.value })
            }
          />
        </label>
        <label className="field">
          <span>Label</span>
          <input
            type="text"
            maxLength={120}
            value={values.label}
            onChange={(event) =>
              onChange({ ...values, label: event.target.value })
            }
          />
        </label>
        <label className="field">
          <span>Account label</span>
          <input
            type="text"
            maxLength={200}
            value={values.accountLabel}
            onChange={(event) =>
              onChange({ ...values, accountLabel: event.target.value })
            }
          />
        </label>
        <p className="muted small">
          Use inference:&lt;id&gt; or media:&lt;id&gt;. Set the secret after the
          connection is created.
        </p>
        <BusyButton
          type="submit"
          className="primary"
          busy={busy}
          busyLabel="Creating…"
        >
          Create connection
        </BusyButton>
      </form>
    </>
  );
}
