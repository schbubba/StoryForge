import { BusyButton, ErrorNotice } from '../Feedback';

export function TemplateCreateForm({
  newKey,
  newTitle,
  validation,
  busy,
  onKeyChange,
  onTitleChange,
  onCreate,
  onCancel,
}: {
  newKey: string;
  newTitle: string;
  validation: string | null;
  busy: boolean;
  onKeyChange: (value: string) => void;
  onTitleChange: (value: string) => void;
  onCreate: () => void;
  onCancel: () => void;
}) {
  return (
    <section className="card" aria-labelledby="create-template-heading">
      <h3 id="create-template-heading">New report template</h3>
      <label className="field">
        <span>Template key</span>
        <input
          value={newKey}
          onChange={(event) => onKeyChange(event.target.value)}
          placeholder="project.standard"
        />
      </label>
      <label className="field">
        <span>Title</span>
        <input value={newTitle} onChange={(event) => onTitleChange(event.target.value)} />
      </label>
      {validation && <ErrorNotice message={validation} title="Template validation" />}
      <div className="actions">
        <BusyButton className="primary" busy={busy} busyLabel="Creating draft…" onClick={onCreate}>
          Create draft
        </BusyButton>
        <button type="button" onClick={onCancel}>
          Cancel
        </button>
      </div>
    </section>
  );
}
