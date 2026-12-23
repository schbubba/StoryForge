import type { Organization, OrganizationMember } from '../../api/client';
import {
  BusyButton,
  EmptyState,
  PermissionDenied,
} from '../../components/Feedback';
import { permissionRequiredText } from '../../lib/permissions';
import { ASSIGNABLE_ROLES } from './roles';
import { RoleSelector } from './RoleSelector';

export function MembersCard({
  organization,
  members,
  memberRoleDrafts,
  onRolesChange,
  busy,
  canRead,
  canManage,
  onSaveRoles,
  onRemoveMember,
  onCreateUser,
  userDisplayName,
  userLoginName,
  userPassword,
  userRole,
  onUserDisplayNameChange,
  onUserLoginNameChange,
  onUserPasswordChange,
  onUserRoleChange,
}: {
  organization: Organization;
  members: OrganizationMember[];
  memberRoleDrafts: Record<string, string[]>;
  onRolesChange: (userId: string, roles: string[]) => void;
  busy: string | null;
  canRead: boolean;
  canManage: boolean;
  onSaveRoles: (member: OrganizationMember) => Promise<void>;
  onRemoveMember: (member: OrganizationMember) => Promise<void>;
  onCreateUser: () => Promise<void>;
  userDisplayName: string;
  userLoginName: string;
  userPassword: string;
  userRole: string;
  onUserDisplayNameChange: (value: string) => void;
  onUserLoginNameChange: (value: string) => void;
  onUserPasswordChange: (value: string) => void;
  onUserRoleChange: (value: string) => void;
}) {
  return (
    <section className="card" aria-labelledby="members-heading">
      <h2 id="members-heading" tabIndex={-1}>
        Members and roles
      </h2>
      {canRead ? (
        members.length === 0 ? (
          <EmptyState>No members were found.</EmptyState>
        ) : (
          <ul className="list">
            {members.map((member) => (
              <li key={member.userId} className="list-item">
                <div>
                  <strong>{member.displayName}</strong>
                  <p className="muted">
                    {member.loginName ?? member.userId} —{' '}
                    {member.status ?? 'active'}
                    {member.isOwner ? ' — owner' : ''}
                  </p>
                  {!member.isOwner && canManage && (
                    <RoleSelector
                      legend="Member roles"
                      roles={memberRoleDrafts[member.userId] ?? []}
                      onChange={(roles) =>
                        onRolesChange(member.userId, roles)
                      }
                    />
                  )}
                </div>
                {!member.isOwner && canManage && (
                  <div className="actions">
                    <BusyButton
                      busy={busy === `roles:${member.userId}`}
                      busyLabel="Saving…"
                      onClick={() => void onSaveRoles(member)}
                    >
                      Save roles
                    </BusyButton>
                    <BusyButton
                      className="danger"
                      busy={busy === `remove-member:${member.userId}`}
                      busyLabel="Removing…"
                      onClick={() => void onRemoveMember(member)}
                    >
                      Remove member
                    </BusyButton>
                  </div>
                )}
              </li>
            ))}
          </ul>
        )
      ) : (
        <PermissionDenied>
          {permissionRequiredText(
            'Reading organization members',
            'organization.members.read',
            organization.permissions,
          ) ?? 'You cannot read the members of this organization.'}{' '}
          Ask an organization administrator for the organization.members.read
          permission.
        </PermissionDenied>
      )}

      {canManage && (
        <form
          onSubmit={(event) => {
            event.preventDefault();
            void onCreateUser();
          }}
        >
          <h3>Create local user</h3>
          <label className="field">
            <span>Display name</span>
            <input
              required
              maxLength={120}
              value={userDisplayName}
              onChange={(event) =>
                onUserDisplayNameChange(event.target.value)
              }
            />
          </label>
          <label className="field">
            <span>Login name</span>
            <input
              required
              maxLength={64}
              value={userLoginName}
              onChange={(event) => onUserLoginNameChange(event.target.value)}
            />
          </label>
          <label className="field">
            <span>Password</span>
            <input
              required
              type="password"
              minLength={12}
              value={userPassword}
              onChange={(event) => onUserPasswordChange(event.target.value)}
            />
          </label>
          <label className="field">
            <span>New user role</span>
            <select
              value={userRole}
              onChange={(event) => onUserRoleChange(event.target.value)}
            >
              {ASSIGNABLE_ROLES.map((role) => (
                <option key={role} value={role}>
                  {role}
                </option>
              ))}
            </select>
          </label>
          <BusyButton
            type="submit"
            className="primary"
            busy={busy === 'create-user'}
            busyLabel="Creating…"
          >
            Create local user
          </BusyButton>
        </form>
      )}
    </section>
  );
}
