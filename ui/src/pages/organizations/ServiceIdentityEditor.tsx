import { useEffect, useRef, useState, type FormEvent } from 'react';
import type { ServiceIdentity } from '../../api/client';
import { BusyButton, messageError, type ErrorState } from '../../components/Feedback';
import { RoleSelector } from './RoleSelector';

export function ServiceIdentityEditor({
  identity,
  busy,
  syncVersion,
  onError,
  onSaveProfile,
  onSaveRoles,
  onRotate,
  onRevoke,
}: {
  identity: ServiceIdentity;
  busy: string | null;
  syncVersion: number;
  onError: (error: ErrorState) => void;
  onSaveProfile: (name: string, description: string) => void;
  onSaveRoles: (roles: string[]) => void;
  onRotate: () => void;
  onRevoke: () => void;
}) {
  const [name, setName] = useState(identity.name);
  const [description, setDescription] = useState(identity.description ?? '');
  const [roles, setRoles] = useState<string[]>([...identity.roles]);
  const syncedVersion = useRef(syncVersion);

  useEffect(() => {
    if (syncVersion === syncedVersion.current) {
      return;
    }
    syncedVersion.current = syncVersion;
    setName(identity.name);
    setDescription(identity.description ?? '');
    setRoles([...identity.roles]);
  }, [identity, syncVersion]);

  const saveProfile = (event: FormEvent) => {
    event.preventDefault();
    if (busy !== null) {
      return;
    }
    const trimmedName = name.trim();
    if (!trimmedName) {
      onError(messageError('A service identity name is required.'));
      return;
    }
    onSaveProfile(trimmedName, description.trim());
  };

  const saveRoles = () => {
    if (busy !== null) {
      return;
    }
    if (roles.length === 0) {
      onError(
        messageError(
          'Select at least one organization role, or revoke the service identity.',
        ),
      );
      return;
    }
    onSaveRoles(roles);
  };

  return (
    <>
      <form noValidate onSubmit={saveProfile}>
        <h3>Edit service identity</h3>
        <label className="field">
          <span>Service identity name</span>
          <input
            required
            maxLength={120}
            value={name}
            onChange={(event) => setName(event.target.value)}
          />
        </label>
        <label className="field">
          <span>Service identity description</span>
          <textarea
            rows={2}
            maxLength={500}
            value={description}
            onChange={(event) => setDescription(event.target.value)}
          />
        </label>
        <BusyButton
          type="submit"
          className="primary"
          busy={busy === `update:${identity.serviceIdentityId}`}
          busyLabel="Saving…"
        >
          Save service identity
        </BusyButton>
      </form>

      <div>
        <h3>Organization roles</h3>
        <RoleSelector
          legend="Service identity organization roles"
          roles={roles}
          onChange={setRoles}
        />
        <BusyButton
          busy={busy === `roles:${identity.serviceIdentityId}`}
          busyLabel="Saving…"
          onClick={saveRoles}
        >
          Save roles
        </BusyButton>
      </div>

      <div className="actions">
        <BusyButton
          busy={busy === `rotate:${identity.serviceIdentityId}`}
          busyLabel="Rotating…"
          onClick={onRotate}
        >
          Rotate token
        </BusyButton>
        <BusyButton
          className="danger"
          busy={busy === `revoke:${identity.serviceIdentityId}`}
          busyLabel="Revoking…"
          onClick={onRevoke}
        >
          Revoke service identity
        </BusyButton>
      </div>
    </>
  );
}
