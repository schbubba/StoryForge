import type { Organization } from '../../api/client';
import { BusyButton, PermissionDenied } from '../../components/Feedback';
import { permissionRequiredText } from '../../lib/permissions';

export function OrganizationProfileCard({
  organization,
  busy,
  canUpdate,
  canRemove,
  profileName,
  profileDescription,
  onProfileNameChange,
  onProfileDescriptionChange,
  onUpdateProfile,
  onChangeLifecycle,
  canLeave = false,
  onRequestLeave,
}: {
  organization: Organization;
  busy: string | null;
  canUpdate: boolean;
  canRemove: boolean;
  profileName: string;
  profileDescription: string;
  onProfileNameChange: (value: string) => void;
  onProfileDescriptionChange: (value: string) => void;
  onUpdateProfile: () => Promise<void>;
  onChangeLifecycle: (action: 'disable' | 'enable' | 'remove') => void;
  canLeave?: boolean;
  onRequestLeave?: () => void;
}) {
  return (
    <section className="card" aria-labelledby="profile-heading">
      <h2 id="profile-heading" tabIndex={-1}>
        Organization profile
      </h2>
      <p className="muted">
        {organization.name} — {organization.status}
        {organization.isActive ? ' (active)' : ''}
      </p>
      {organization.status === 'disabled' && (
        <div className="notice notice-warning" role="status">
          <strong className="notice-title">Organization disabled</strong>
          <p>
            Members cannot use this organization's projects, workflows or
            tokens while it is disabled. Membership, projects and stored data
            stay in place.{' '}
            {canRemove
              ? 'Use Enable organization to restore access.'
              : 'Ask a member with organization.remove to enable it.'}
          </p>
        </div>
      )}
      {canUpdate ? (
        <form
          onSubmit={(event) => {
            event.preventDefault();
            void onUpdateProfile();
          }}
        >
          <label className="field">
            <span>Profile name</span>
            <input
              required
              maxLength={120}
              value={profileName}
              onChange={(event) => onProfileNameChange(event.target.value)}
            />
          </label>
          <label className="field">
            <span>Profile description</span>
            <textarea
              rows={2}
              maxLength={500}
              value={profileDescription}
              onChange={(event) =>
                onProfileDescriptionChange(event.target.value)
              }
            />
          </label>
          <BusyButton
            type="submit"
            className="primary"
            busy={busy === 'update-profile'}
            busyLabel="Saving…"
          >
            Save organization profile
          </BusyButton>
        </form>
      ) : (
        <PermissionDenied>
          {permissionRequiredText(
            'Updating the organization profile',
            'organization.update',
            organization.permissions,
          ) ?? 'You cannot update this organization.'}
        </PermissionDenied>
      )}
      {canRemove ? (
        <div className="actions">
          {organization.status === 'active' && (
            <BusyButton
              busy={busy === 'lifecycle:disable'}
              busyLabel="Disabling…"
              onClick={() => onChangeLifecycle('disable')}
            >
              Disable organization
            </BusyButton>
          )}
          {organization.status === 'disabled' && (
            <BusyButton
              busy={busy === 'lifecycle:enable'}
              busyLabel="Enabling…"
              onClick={() => onChangeLifecycle('enable')}
            >
              Enable organization
            </BusyButton>
          )}
          {organization.organizationId !== 'org_local' &&
            organization.status !== 'removed' && (
              <BusyButton
                className="danger"
                busy={busy === 'lifecycle:remove'}
                busyLabel="Removing…"
                onClick={() => onChangeLifecycle('remove')}
              >
                Remove organization
              </BusyButton>
            )}
        </div>
      ) : (
        <p className="muted">
          Changing the organization lifecycle needs the organization.remove
          permission. Ask an owner or administrator for help.
        </p>
      )}
      {canLeave && onRequestLeave && (
        <div className="actions">
          <BusyButton
            className="danger"
            busy={busy === 'lifecycle:leave'}
            busyLabel="Leaving…"
            onClick={onRequestLeave}
          >
            Leave organization
          </BusyButton>
        </div>
      )}
    </section>
  );
}
