import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import type { OrganizationInvitation } from '../../api/client';
import { PendingInvitationsCard } from './PendingInvitationsCard';

const invitation: OrganizationInvitation = {
  invitationId: 'inv_1',
  organizationId: 'org_second',
  organizationName: 'Second organization',
  invitedUserId: 'u_member',
  invitedDisplayName: 'Member',
  invitedLoginName: 'member',
  invitedByUserId: 'u_owner',
  roles: ['viewer', 'manager'],
  status: 'pending',
  createdAt: '2026-12-19T00:00:00Z',
  updatedAt: '2026-12-19T00:00:00Z',
  respondedAt: null,
};

describe('PendingInvitationsCard', () => {
  it('shows an empty state without pending invitations', () => {
    render(
      <PendingInvitationsCard
        invitations={[]}
        busy={null}
        onRespond={vi.fn()}
      />,
    );
    expect(
      screen.getByText('There are no pending invitations.'),
    ).toBeInTheDocument();
  });

  it('reports accept and reject actions with the busy key', async () => {
    const user = userEvent.setup();
    const onRespond = vi.fn().mockResolvedValue(undefined);
    const { rerender } = render(
      <PendingInvitationsCard
        invitations={[invitation]}
        busy="accept:inv_1"
        onRespond={onRespond}
      />,
    );

    expect(screen.getByText('Second organization')).toBeInTheDocument();
    expect(screen.getByText('Roles: viewer, manager')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Accepting…' })).toBeDisabled();
    await user.click(screen.getByRole('button', { name: 'Reject' }));
    expect(onRespond).toHaveBeenCalledWith('inv_1', false);

    rerender(
      <PendingInvitationsCard
        invitations={[invitation]}
        busy={null}
        onRespond={onRespond}
      />,
    );
    await user.click(screen.getByRole('button', { name: 'Accept' }));
    expect(onRespond).toHaveBeenCalledWith('inv_1', true);
  });
});
