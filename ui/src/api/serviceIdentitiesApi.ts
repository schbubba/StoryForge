import { request } from './http';
import type {
  ProjectMember,
  ServiceIdentity,
  ServiceIdentityCreateRequest,
  ServiceIdentityCreated,
  ServiceIdentityRolesRequest,
  ServiceIdentityRotateRequest,
  ServiceIdentityTokenCreated,
  ServiceIdentityUpdateRequest,
} from './types';

const serviceIdentitiesPath = (organizationId: string) =>
  `/api/organizations/${encodeURIComponent(organizationId)}/service-identities`;

const serviceIdentityPath = (
  organizationId: string,
  serviceIdentityId: string,
) =>
  `${serviceIdentitiesPath(organizationId)}/${encodeURIComponent(serviceIdentityId)}`;

export type ServiceIdentityRolesResult = {
  serviceIdentityId: string;
  organizationId: string;
  roles: string[];
};

export type ProjectMembersResponse = {
  projectId: string;
  members: ProjectMember[];
};

export const serviceIdentitiesApi = {
  serviceIdentities: (organizationId: string) =>
    request<ServiceIdentity[]>(serviceIdentitiesPath(organizationId)),

  createServiceIdentity: (
    organizationId: string,
    body: ServiceIdentityCreateRequest,
  ) =>
    request<ServiceIdentityCreated>(serviceIdentitiesPath(organizationId), {
      method: 'POST',
      body: JSON.stringify(body),
    }),

  updateServiceIdentity: (
    organizationId: string,
    serviceIdentityId: string,
    body: ServiceIdentityUpdateRequest,
  ) =>
    request<ServiceIdentity>(
      serviceIdentityPath(organizationId, serviceIdentityId),
      {
        method: 'PATCH',
        body: JSON.stringify(body),
      },
    ),

  setServiceIdentityRoles: (
    organizationId: string,
    serviceIdentityId: string,
    roles: string[],
  ) =>
    request<ServiceIdentityRolesResult>(
      `${serviceIdentityPath(organizationId, serviceIdentityId)}/roles`,
      {
        method: 'PUT',
        body: JSON.stringify({ roles } satisfies ServiceIdentityRolesRequest),
      },
    ),

  rotateServiceIdentityToken: (
    organizationId: string,
    serviceIdentityId: string,
    body: ServiceIdentityRotateRequest = {},
  ) =>
    request<ServiceIdentityTokenCreated>(
      `${serviceIdentityPath(organizationId, serviceIdentityId)}/rotate`,
      {
        method: 'POST',
        body: JSON.stringify(body),
      },
    ),

  revokeServiceIdentity: (
    organizationId: string,
    serviceIdentityId: string,
  ) =>
    request<void>(serviceIdentityPath(organizationId, serviceIdentityId), {
      method: 'DELETE',
    }),

  projectMembers: (projectId: string) =>
    request<ProjectMembersResponse>(
      `/api/projects/${encodeURIComponent(projectId)}/members`,
    ),

  setProjectServiceIdentityRoles: (
    projectId: string,
    serviceIdentityId: string,
    roles: string[],
  ) =>
    request<ProjectMember>(
      `/api/projects/${encodeURIComponent(projectId)}/service-identities/${encodeURIComponent(serviceIdentityId)}`,
      {
        method: 'PUT',
        body: JSON.stringify({ roles }),
      },
    ),

  removeProjectServiceIdentityRoles: (
    projectId: string,
    serviceIdentityId: string,
  ) =>
    request<void>(
      `/api/projects/${encodeURIComponent(projectId)}/service-identities/${encodeURIComponent(serviceIdentityId)}`,
      { method: 'DELETE' },
    ),
};
