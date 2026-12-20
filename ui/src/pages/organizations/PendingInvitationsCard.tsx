import type { OrganizationInvitation } from '../../api/client';
import { BusyButton, EmptyState } from '../../components/Feedback';

export function PendingInvitationsCard({
  invitations,
  busy,
  onRespond,
}: {
  invitations: OrganizationInvitation[];
  busy: string | null;
  onRespond: (invitationId: string, accept: boolean) => Promise<void>;
}) {
  return (
    <section className="card" aria-labelledby="invitations-heading">
      <h2 id="invitations-heading" tabIndex={-1}>
        Your invitations
      </h2>
      {invitations.length === 0 ? (
        <EmptyState>There are no pending invitations.</EmptyState>
      ) : (
        <ul className="list">
          {invitations.map((invitation) => (
            <li key={invitation.invitationId} className="list-item">
              <div>
                <strong>{invitation.organizationName}</strong>
                <p className="muted">Roles: {invitation.roles.join(', ')}</p>
              </div>
              <div className="actions">
                <BusyButton
                  className="primary"
                  busy={busy === `accept:${invitation.invitationId}`}
                  busyLabel="Accepting…"
                  onClick={() =>
                    void onRespond(invitation.invitationId, true)
                  }
                >
                  Accept
                </BusyButton>
                <BusyButton
                  busy={busy === `reject:${invitation.invitationId}`}
                  busyLabel="Rejecting…"
                  onClick={() =>
                    void onRespond(invitation.invitationId, false)
                  }
                >
                  Reject
                </BusyButton>
              </div>
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}
