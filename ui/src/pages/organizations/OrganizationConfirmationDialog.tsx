import { ConfirmDialog } from '../../components/ConfirmDialog';

export type OrganizationConfirmation =
  | { type: 'lifecycle'; action: 'disable' | 'enable' | 'remove' }
  | { type: 'transfer' }
  | { type: 'leave' };

const lifecycleCopy = {
  disable: {
    title: (name: string) => `Disable ${name}?`,
    confirmLabel: 'Disable organization',
    busyLabel: 'Disabling…',
  },
  enable: {
    title: (name: string) => `Enable ${name}?`,
    confirmLabel: 'Enable organization',
    busyLabel: 'Enabling…',
  },
  remove: {
    title: (name: string) => `Remove ${name}?`,
    confirmLabel: 'Remove organization',
    busyLabel: 'Removing…',
  },
} as const;

export function OrganizationConfirmationDialog({
  confirmation,
  organizationName,
  selectedMemberName,
  previousOwnerRole,
  busy,
  onConfirm,
  onCancel,
}: {
  confirmation: OrganizationConfirmation;
  organizationName: string;
  selectedMemberName: string | undefined;
  previousOwnerRole: string;
  busy: boolean;
  onConfirm: () => void;
  onCancel: () => void;
}) {
  const lifecycle =
    confirmation.type === 'lifecycle'
      ? lifecycleCopy[confirmation.action]
      : null;
  const title = lifecycle
    ? lifecycle.title(organizationName)
    : confirmation.type === 'transfer'
      ? `Transfer ownership of ${organizationName}?`
      : `Leave ${organizationName}?`;
  const confirmLabel =
    lifecycle?.confirmLabel ??
    (confirmation.type === 'transfer'
      ? 'Transfer ownership'
      : 'Leave organization');
  const busyLabel =
    lifecycle?.busyLabel ??
    (confirmation.type === 'transfer' ? 'Transferring…' : 'Leaving…');
  const danger =
    confirmation.type === 'leave' ||
    (confirmation.type === 'lifecycle' &&
      confirmation.action === 'remove');

  return (
    <ConfirmDialog
      open
      title={title}
      confirmLabel={confirmLabel}
      busyLabel={busyLabel}
      danger={danger}
      busy={busy}
      onConfirm={onConfirm}
      onCancel={onCancel}
    >
      {confirmation.type === 'lifecycle' &&
        confirmation.action === 'disable' && (
          <>
            <p>
              Members will lose access to this organization, and its tokens and
              API requests will be blocked while it is disabled.
            </p>
            <p>
              Projects, workflows, runs, artifacts, invitations and membership
              stay stored. A member with organization.remove can enable it
              again.
            </p>
          </>
        )}
      {confirmation.type === 'lifecycle' &&
        confirmation.action === 'enable' && (
          <p>
            Members regain access with their existing roles. Tokens,
            invitations, projects and workflows stay as they were.
          </p>
        )}
      {confirmation.type === 'lifecycle' &&
        confirmation.action === 'remove' && (
          <>
            <p>
              Removing this organization ends member access and makes its
              projects, workflows, runs, invitations and tokens unavailable.
            </p>
            <p>
              Ownership of projects and work assigned to members is not
              transferred automatically. Make sure work and project ownership
              are handed over first. This action cannot be undone from this
              page.
            </p>
          </>
        )}
      {confirmation.type === 'transfer' && (
        <>
          <p>
            <strong>{selectedMemberName ?? 'The selected member'}</strong>{' '}
            becomes the organization owner and gets full owner controls. The
            current owner gets the role “{previousOwnerRole}”.
          </p>
          <p>
            Members, tokens, invitations, projects and work stay with the
            organization. Transfer project ownership separately where needed.
          </p>
        </>
      )}
      {confirmation.type === 'leave' && (
        <>
          <p>
            You will lose access to this organization and its projects,
            workflows, runs, artifacts and invitations. Your assigned roles and
            project roles in this organization stop working.
          </p>
          <p>
            Transfer any projects you own and ask an owner to transfer
            organization ownership if needed before you leave. An administrator
            must invite you again to return.
          </p>
        </>
      )}
    </ConfirmDialog>
  );
}
