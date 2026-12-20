import { describe, expect, it } from 'vitest';
import type { Organization, OrganizationMember } from '../../api/client';
import {
  draftRolesForMembers,
  firstNonOwnerUserId,
  resolveSelectedOrganizationId,
} from './helpers';

const timestamp = '2026-12-19T00:00:00Z';

function organization(
  organizationId: string,
  overrides: Partial<Organization> = {},
): Organization {
  return {
    organizationId,
    name: organizationId,
    description: null,
    ownerUserId: 'u_owner',
    status: 'active',
    isActive: false,
    roles: ['owner'],
    permissions: [],
    createdAt: timestamp,
    updatedAt: timestamp,
    ...overrides,
  };
}

function member(
  userId: string,
  overrides: Partial<OrganizationMember> = {},
): OrganizationMember {
  return {
    organizationId: 'org_local',
    userId,
    displayName: userId,
    loginName: userId,
    status: 'active',
    isOwner: false,
    roles: ['viewer'],
    ...overrides,
  };
}

describe('organization helpers', () => {
  it('resolves the selected organization from the preferred, active, or first item', () => {
    const list = [
      organization('org_one'),
      organization('org_two', { isActive: true }),
    ];
    expect(resolveSelectedOrganizationId(list, 'org_one')).toBe('org_one');
    expect(resolveSelectedOrganizationId(list, 'missing')).toBe('org_two');
    expect(
      resolveSelectedOrganizationId([organization('org_one')], null),
    ).toBe('org_one');
    expect(resolveSelectedOrganizationId([], 'org_one')).toBeNull();
  });

  it('builds member role drafts without the owner role', () => {
    expect(
      draftRolesForMembers([
        member('u_owner', { isOwner: true, roles: ['owner'] }),
        member('u_member', { roles: ['owner', 'viewer', 'manager'] }),
      ]),
    ).toEqual({
      u_owner: [],
      u_member: ['viewer', 'manager'],
    });
  });

  it('finds the first non-owner member', () => {
    expect(
      firstNonOwnerUserId([
        member('u_owner', { isOwner: true }),
        member('u_member'),
      ]),
    ).toBe('u_member');
    expect(firstNonOwnerUserId([member('u_owner', { isOwner: true })])).toBe(
      '',
    );
  });
});
