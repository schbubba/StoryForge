import type { Organization, OrganizationMember } from '../../api/client';

export function resolveSelectedOrganizationId(
  list: Organization[],
  wanted: string | null | undefined,
): string | null {
  if (wanted && list.some((item) => item.organizationId === wanted)) {
    return wanted;
  }
  return (
    list.find((item) => item.isActive)?.organizationId ??
    list[0]?.organizationId ??
    null
  );
}

export function draftRolesForMembers(
  members: OrganizationMember[],
): Record<string, string[]> {
  return Object.fromEntries(
    members.map((member) => [
      member.userId,
      member.roles.filter((role) => role !== 'owner'),
    ]),
  );
}

export function firstNonOwnerUserId(members: OrganizationMember[]): string {
  return members.find((member) => !member.isOwner)?.userId ?? '';
}
