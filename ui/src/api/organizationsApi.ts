import { request } from './http';
import type {
  Organization,
  OrganizationInvitation,
  OrganizationMember,
} from './types';

const orgPath = (organizationId: string) =>
  `/api/organizations/${encodeURIComponent(organizationId)}`;

export const organizationsApi = {
  organizations: () => request<Organization[]>('/api/organizations'),

  activeOrganization: () =>
    request<Organization>('/api/organizations/active'),

  setActiveOrganization: (organizationId: string) =>
    request<Organization>('/api/organizations/active', {
      method: 'PUT',
      body: JSON.stringify({ organizationId }),
    }),

  createOrganization: (body: { name: string; description?: string | null }) =>
    request<Organization>('/api/organizations', {
      method: 'POST',
      body: JSON.stringify(body),
    }),

  updateOrganization: (
    organizationId: string,
    body: { name?: string; description?: string | null },
  ) =>
    request<Organization>(orgPath(organizationId), {
      method: 'PATCH',
      body: JSON.stringify(body),
    }),

  disableOrganization: (organizationId: string) =>
    request<Organization>(`${orgPath(organizationId)}/disable`, {
      method: 'POST',
    }),

  enableOrganization: (organizationId: string) =>
    request<Organization>(`${orgPath(organizationId)}/enable`, {
      method: 'POST',
    }),

  removeOrganization: (organizationId: string) =>
    request<Organization>(`${orgPath(organizationId)}/remove`, {
      method: 'POST',
    }),

  leaveOrganization: (organizationId: string) =>
    request<void>(`${orgPath(organizationId)}/leave`, {
      method: 'POST',
    }),

  organizationMembers: (organizationId: string) =>
    request<{ organizationId: string; members: OrganizationMember[] }>(
      `${orgPath(organizationId)}/members`,
    ),

  setOrganizationMemberRoles: (
    organizationId: string,
    userId: string,
    roles: string[],
  ) =>
    request<OrganizationMember>(
      `${orgPath(organizationId)}/members/${encodeURIComponent(userId)}`,
      { method: 'PUT', body: JSON.stringify({ roles }) },
    ),

  removeOrganizationMember: (organizationId: string, userId: string) =>
    request<void>(
      `${orgPath(organizationId)}/members/${encodeURIComponent(userId)}`,
      { method: 'DELETE' },
    ),

  createOrganizationUser: (
    organizationId: string,
    body: {
      displayName: string;
      loginName: string;
      password: string;
      roles: string[];
    },
  ) =>
    request<OrganizationMember>(`${orgPath(organizationId)}/users`, {
      method: 'POST',
      body: JSON.stringify(body),
    }),

  organizationInvitations: (organizationId: string) =>
    request<OrganizationInvitation[]>(
      `${orgPath(organizationId)}/invitations`,
    ),

  inviteToOrganization: (
    organizationId: string,
    body: { userId?: string; loginName?: string; roles: string[] },
  ) =>
    request<OrganizationInvitation>(`${orgPath(organizationId)}/invitations`, {
      method: 'POST',
      body: JSON.stringify(body),
    }),

  revokeOrganizationInvitation: (
    organizationId: string,
    invitationId: string,
  ) =>
    request<void>(
      `${orgPath(organizationId)}/invitations/${encodeURIComponent(invitationId)}`,
      { method: 'DELETE' },
    ),

  myInvitations: () =>
    request<OrganizationInvitation[]>('/api/invitations'),

  acceptInvitation: (invitationId: string) =>
    request<OrganizationInvitation>(
      `/api/invitations/${encodeURIComponent(invitationId)}/accept`,
      { method: 'POST' },
    ),

  rejectInvitation: (invitationId: string) =>
    request<OrganizationInvitation>(
      `/api/invitations/${encodeURIComponent(invitationId)}/reject`,
      { method: 'POST' },
    ),

  transferOrganizationOwnership: (
    organizationId: string,
    body: { newOwnerUserId: string; previousOwnerRole?: string | null },
  ) =>
    request<Organization>(`${orgPath(organizationId)}/ownership`, {
      method: 'POST',
      body: JSON.stringify(body),
    }),
};
