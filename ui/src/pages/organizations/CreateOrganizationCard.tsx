import { BusyButton } from '../../components/Feedback';

export function CreateOrganizationCard({
  name,
  description,
  onNameChange,
  onDescriptionChange,
  onSubmit,
  busy,
}: {
  name: string;
  description: string;
  onNameChange: (value: string) => void;
  onDescriptionChange: (value: string) => void;
  onSubmit: () => Promise<void>;
  busy: boolean;
}) {
  return (
    <form
      className="card"
      aria-labelledby="create-organization-heading"
      onSubmit={(event) => {
        event.preventDefault();
        void onSubmit();
      }}
    >
      <h2 id="create-organization-heading">Create organization</h2>
      <label className="field">
        <span>Organization name</span>
        <input
          required
          maxLength={120}
          value={name}
          onChange={(event) => onNameChange(event.target.value)}
        />
      </label>
      <label className="field">
        <span>Description</span>
        <textarea
          rows={2}
          maxLength={500}
          value={description}
          onChange={(event) => onDescriptionChange(event.target.value)}
        />
      </label>
      <BusyButton
        type="submit"
        className="primary"
        busy={busy}
        busyLabel="Creating…"
      >
        Create organization
      </BusyButton>
    </form>
  );
}
