import type { OrganizationInvitation } from '../../api/client';
import { BusyButton, EmptyState } from '../../components/Feedback';
import { RoleSelector } from './RoleSelector';

export function OrganizationInvitationsCard({
  invitations,
  busy,
  canManage,
  canRead,
  inviteLoginName,
  inviteRoles,
  onInviteLoginNameChange,
  onInviteRolesChange,
  onInvite,
  onRevoke,
}: {
  invitations: OrganizationInvitation[];
  busy: string | null;
  canManage: boolean;
  canRead: boolean;
  inviteLoginName: string;
  inviteRoles: string[];
  onInviteLoginNameChange: (value: string) => void;
  onInviteRolesChange: (roles: string[]) => void;
  onInvite: () => Promise<void>;
  onRevoke: (invitationId: string) => Promise<void>;
}) {
  return (
    <section className="card" aria-labelledby="org-invitations-heading">
      <h2 id="org-invitations-heading" tabIndex={-1}>
        Member invitations
      </h2>
      {canManage && (
        <form
          onSubmit={(event) => {
            event.preventDefault();
            void onInvite();
          }}
        >
          <label className="field">
            <span>Invite login name</span>
            <input
              required
              maxLength={64}
              value={inviteLoginName}
              onChange={(event) =>
                onInviteLoginNameChange(event.target.value)
              }
            />
          </label>
          <RoleSelector
            legend="Invitation roles"
            roles={inviteRoles}
            onChange={onInviteRolesChange}
          />
          <BusyButton
            type="submit"
            className="primary"
            busy={busy === 'invite-member'}
            busyLabel="Inviting…"
          >
            Invite member
          </BusyButton>
        </form>
      )}
      {canRead ? (
        invitations.length === 0 ? (
          <EmptyState>No invitations were found.</EmptyState>
        ) : (
          <ul className="list">
            {invitations.map((invitation) => (
              <li key={invitation.invitationId} className="list-item">
                <div>
                  <strong>
                    {invitation.invitedDisplayName ||
                      invitation.invitedUserId}
                  </strong>
                  <p className="muted">
                    {invitation.invitedLoginName
                      ? `${invitation.invitedLoginName} — `
                      : ''}
                    {invitation.status} — {invitation.roles.join(', ')}
                  </p>
                </div>
                {invitation.status === 'pending' && canManage && (
                  <div className="actions">
                    <BusyButton
                      className="danger"
                      busy={
                        busy === `revoke-invitation:${invitation.invitationId}`
                      }
                      busyLabel="Revoking…"
                      onClick={() =>
                        void onRevoke(invitation.invitationId)
                      }
                    >
                      Revoke invitation
                    </BusyButton>
                  </div>
                )}
              </li>
            ))}
          </ul>
        )
      ) : (
        <EmptyState>
          You cannot read invitations for this organization. Ask an organization
          administrator for the organization.members.read permission.
        </EmptyState>
      )}
    </section>
  );
}
