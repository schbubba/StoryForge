import type { OrganizationMember } from '../../api/client';
import { BusyButton, EmptyState } from '../../components/Feedback';
import { ASSIGNABLE_ROLES } from './roles';

export function OwnershipCard({
  members,
  transferUserId,
  previousOwnerRole,
  onTransferUserIdChange,
  onPreviousOwnerRoleChange,
  onTransfer,
  busy,
}: {
  members: OrganizationMember[];
  transferUserId: string;
  previousOwnerRole: string;
  onTransferUserIdChange: (value: string) => void;
  onPreviousOwnerRoleChange: (value: string) => void;
  onTransfer: () => Promise<void>;
  busy: string | null;
}) {
  const nonOwnerMembers = members.filter((member) => !member.isOwner);
  return (
    <section className="card" aria-labelledby="ownership-heading">
      <h2 id="ownership-heading" tabIndex={-1}>
        Transfer ownership
      </h2>
      {nonOwnerMembers.length === 0 ? (
        <EmptyState>
          Add another active member before transferring ownership.
        </EmptyState>
      ) : (
        <form
          onSubmit={(event) => {
            event.preventDefault();
            void onTransfer();
          }}
        >
          <label className="field">
            <span>New owner</span>
            <select
              value={transferUserId}
              onChange={(event) =>
                onTransferUserIdChange(event.target.value)
              }
            >
              <option value="">Select a member</option>
              {nonOwnerMembers.map((member) => (
                <option key={member.userId} value={member.userId}>
                  {member.displayName}
                </option>
              ))}
            </select>
          </label>
          <label className="field">
            <span>Previous owner role</span>
            <select
              value={previousOwnerRole}
              onChange={(event) =>
                onPreviousOwnerRoleChange(event.target.value)
              }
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
            busy={busy === 'transfer-ownership'}
            busyLabel="Transferring…"
          >
            Transfer ownership
          </BusyButton>
        </form>
      )}
    </section>
  );
}
