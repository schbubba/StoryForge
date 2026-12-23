import type { FormEvent } from 'react';
import { BusyButton } from '../../components/Feedback';
import { RoleSelector } from './RoleSelector';

interface AgentCreateFormProps {
  createName: string;
  createDescription: string;
  createInstructions: string;
  createRoles: string[];
  busy: string | null;
  onCreateNameChange: (value: string) => void;
  onCreateDescriptionChange: (value: string) => void;
  onCreateInstructionsChange: (value: string) => void;
  onCreateRolesChange: (roles: string[]) => void;
  onSubmit: (event: FormEvent) => void;
}

export function AgentCreateForm({
  createName,
  createDescription,
  createInstructions,
  createRoles,
  busy,
  onCreateNameChange,
  onCreateDescriptionChange,
  onCreateInstructionsChange,
  onCreateRolesChange,
  onSubmit,
}: AgentCreateFormProps) {
  return (
    <form noValidate onSubmit={onSubmit}>
      <h3>Create agent</h3>
      <label className="field">
        <span>New agent name</span>
        <input
          required
          maxLength={120}
          value={createName}
          onChange={(event) => onCreateNameChange(event.target.value)}
        />
      </label>
      <label className="field">
        <span>New agent description</span>
        <textarea
          rows={2}
          maxLength={500}
          value={createDescription}
          onChange={(event) => onCreateDescriptionChange(event.target.value)}
        />
      </label>
      <label className="field">
        <span>New agent instructions</span>
        <textarea
          rows={6}
          value={createInstructions}
          onChange={(event) =>
            onCreateInstructionsChange(event.target.value)
          }
        />
      </label>
      <RoleSelector
        legend="New agent organization roles"
        roles={createRoles}
        onChange={onCreateRolesChange}
      />
      <BusyButton
        type="submit"
        className="primary"
        busy={busy === 'create'}
        busyLabel="Creating…"
      >
        Create agent
      </BusyButton>
    </form>
  );
}
