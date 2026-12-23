import { useState, type FormEvent } from 'react';
import type { ServiceIdentityCreateRequest } from '../../api/client';
import { BusyButton, messageError, type ErrorState } from '../../components/Feedback';
import { RoleSelector } from './RoleSelector';

const TOKEN_SCOPES = ['read', 'run', 'approve'] as const;
const DEFAULT_SCOPES = ['read', 'run'];

function toggleValue(values: string[], value: string) {
  return values.includes(value)
    ? values.filter((item) => item !== value)
    : [...values, value];
}

export function ServiceIdentityCreateForm({
  busy,
  onError,
  onCreate,
}: {
  busy: boolean;
  onError: (error: ErrorState) => void;
  onCreate: (body: ServiceIdentityCreateRequest) => Promise<boolean>;
}) {
  const [name, setName] = useState('');
  const [description, setDescription] = useState('');
  const [roles, setRoles] = useState<string[]>([]);
  const [scopes, setScopes] = useState<string[]>([...DEFAULT_SCOPES]);
  const [expiresInDays, setExpiresInDays] = useState('');
  const [tokenName, setTokenName] = useState('');

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    if (busy) {
      return;
    }
    const trimmedName = name.trim();
    if (!trimmedName) {
      onError(messageError('A service identity name is required.'));
      return;
    }
    if (roles.length === 0) {
      onError(messageError('Select at least one organization role.'));
      return;
    }
    if (scopes.length === 0) {
      onError(messageError('Select at least one token scope.'));
      return;
    }
    let parsedExpiry: number | null = null;
    if (expiresInDays.trim()) {
      const parsed = Number(expiresInDays);
      if (!Number.isInteger(parsed) || parsed < 1 || parsed > 3650) {
        onError(
          messageError('Expiry must be a whole number of days from 1 to 3650.'),
        );
        return;
      }
      parsedExpiry = parsed;
    }
    const created = await onCreate({
      name: trimmedName,
      description: description.trim(),
      roles,
      scopes,
      expiresInDays: parsedExpiry,
      tokenName: tokenName.trim() || null,
    });
    if (!created) {
      return;
    }
    setName('');
    setDescription('');
    setRoles([]);
    setScopes([...DEFAULT_SCOPES]);
    setExpiresInDays('');
    setTokenName('');
  };

  return (
    <form noValidate onSubmit={(event) => void submit(event)}>
      <h3>Create service identity</h3>
      <label className="field">
        <span>New service identity name</span>
        <input
          required
          maxLength={120}
          value={name}
          onChange={(event) => setName(event.target.value)}
        />
      </label>
      <label className="field">
        <span>New service identity description</span>
        <textarea
          rows={2}
          maxLength={500}
          value={description}
          onChange={(event) => setDescription(event.target.value)}
        />
      </label>
      <RoleSelector
        legend="New service identity organization roles"
        roles={roles}
        onChange={setRoles}
      />
      <fieldset className="field">
        <legend>New token scopes</legend>
        <div className="role-options">
          {TOKEN_SCOPES.map((scope) => (
            <label key={scope}>
              <input
                type="checkbox"
                checked={scopes.includes(scope)}
                onChange={() =>
                  setScopes((current) => toggleValue(current, scope))
                }
              />
              <span>{scope}</span>
            </label>
          ))}
        </div>
      </fieldset>
      <label className="field">
        <span>New token name (optional)</span>
        <input
          maxLength={120}
          value={tokenName}
          onChange={(event) => setTokenName(event.target.value)}
        />
      </label>
      <label className="field">
        <span>Token expires in days (optional)</span>
        <input
          type="number"
          min={1}
          max={3650}
          placeholder="90"
          value={expiresInDays}
          onChange={(event) => setExpiresInDays(event.target.value)}
        />
      </label>
      <BusyButton
        type="submit"
        className="primary"
        busy={busy}
        busyLabel="Creating…"
      >
        Create service identity
      </BusyButton>
    </form>
  );
}
