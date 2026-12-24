import { request, requestDetailed } from '../http';

import { newIdempotencyKey, post, queryString, resourcePath, resourceTypePath } from './shared';

import type { CalendarWeeklyWindow } from './calendars';

export type ResourceType = {
  resourceTypeId: string;
  organizationId: string;
  key: string;
  name: string;
  description?: string | null;
  capacityShape: string;
  maxCapacity: number;
  defaultCapacity: number;
  allowSameOperationOverlap: boolean;
  defaultSetupBufferSeconds: number;
  defaultTeardownBufferSeconds: number;
  defaultMinGapSeconds: number;
  version: number;
  createdAt: string;
  updatedAt: string;
};

export type ResourceTypeWriteRequest = {
  key?: string;
  name?: string;
  description?: string | null;
  capacityShape?: string;
  maxCapacity?: number;
  defaultCapacity?: number;
  allowSameOperationOverlap?: boolean;
  defaultSetupBufferSeconds?: number;
  defaultTeardownBufferSeconds?: number;
  defaultMinGapSeconds?: number;
};

export type ResourceException = {
  startsAt: string;
  endsAt: string;
  reasonCode: string;
};

export type Resource = {
  resourceId: string;
  organizationId: string;
  resourceTypeId: string;
  resourceTypeKey: string;
  name: string;
  description?: string | null;
  status: string;
  capacityShape: string;
  timeZone: string;
  calendarId?: string | null;
  referenceType?: string | null;
  referenceId?: string | null;
  capacity: number;
  location?: string | null;
  weeklyWindows: CalendarWeeklyWindow[];
  exceptions: ResourceException[];
  setupBufferSeconds: number;
  teardownBufferSeconds: number;
  minGapSeconds: number;
  allowSameOperationOverlap: boolean;
  version: number;
  createdAt: string;
  updatedAt: string;
};

export type ResourceWriteRequest = {
  resourceTypeId?: string;
  name?: string;
  description?: string | null;
  status?: string;
  timeZone?: string;
  calendarId?: string | null;
  referenceType?: string | null;
  referenceId?: string | null;
  capacity?: number;
  location?: string | null;
  weeklyWindows?: CalendarWeeklyWindow[];
  exceptions?: ResourceException[];
  setupBufferSeconds?: number;
  teardownBufferSeconds?: number;
  minGapSeconds?: number;
};

export type ResourceAvailabilityWindow = {
  startAt: string;
  endAt: string;
  remainingCapacity: number;
};

export type ResourceBlockingReservation = {
  reservationId: string;
  reservationSetId: string;
  resourceId: string;
  status: string;
  quantity: number;
  startAt: string;
  endAt: string;
  blockedStartAt: string;
  blockedEndAt: string;
  holdExpiresAt?: string | null;
};

export type ResourceAvailability = {
  resourceId: string;
  resourceTypeId: string;
  capacityShape: string;
  timeZone: string;
  from: string;
  to: string;
  asOf: string;
  capacity: number;
  windows: ResourceAvailabilityWindow[];
  conflicts: ResourceBlockingReservation[];
  exceptions: ResourceException[];
};

export type ResourceAlternative = {
  resourceId: string;
  startAt: string;
  endAt: string;
  quantity: number;
  remainingCapacity: number;
};

export type ResourceAlternatives = {
  resourceId: string;
  from: string;
  to: string;
  asOf: string;
  quantity: number;
  alternatives: ResourceAlternative[];
};

export const resourcesApi = {
  resourceTypes: () =>
    request<{ items: ResourceType[] }>('/api/operations/resource-types'),

  resourceType: (resourceTypeId: string) =>
    request<ResourceType>(resourceTypePath(resourceTypeId)),

  createResourceType: (body: ResourceTypeWriteRequest) =>
    post<ResourceType>('/api/operations/resource-types', body, 'resource-type'),

  updateResourceType: async (
    resourceTypeId: string,
    body: ResourceTypeWriteRequest,
  ) => {
    const { etag } = await requestDetailed<ResourceType>(
      resourceTypePath(resourceTypeId),
    );
    return request<ResourceType>(resourceTypePath(resourceTypeId), {
      method: 'PATCH',
      headers: {
        'Idempotency-Key': newIdempotencyKey('resource-type'),
        ...(etag ? { 'If-Match': etag } : {}),
      },
      body: JSON.stringify(body),
    });
  },

  deleteResourceType: async (resourceTypeId: string) => {
    const { etag } = await requestDetailed<ResourceType>(
      resourceTypePath(resourceTypeId),
    );
    return request<{ deleted: boolean; resourceTypeId: string }>(
      resourceTypePath(resourceTypeId),
      {
        method: 'DELETE',
        headers: {
          'Idempotency-Key': newIdempotencyKey('resource-type-delete'),
          ...(etag ? { 'If-Match': etag } : {}),
        },
      },
    );
  },

  resources: (filters?: { status?: string }) =>
    request<{ items: Resource[] }>(
      `/api/operations/resources${queryString(filters ?? {})}`,
    ),

  resource: (resourceId: string) => request<Resource>(resourcePath(resourceId)),

  createResource: (body: ResourceWriteRequest) =>
    post<Resource>('/api/operations/resources', body, 'resource'),

  updateResource: async (resourceId: string, body: ResourceWriteRequest) => {
    const { etag } = await requestDetailed<Resource>(resourcePath(resourceId));
    return request<Resource>(resourcePath(resourceId), {
      method: 'PATCH',
      headers: {
        'Idempotency-Key': newIdempotencyKey('resource'),
        ...(etag ? { 'If-Match': etag } : {}),
      },
      body: JSON.stringify(body),
    });
  },

  deleteResource: async (resourceId: string) => {
    const { etag } = await requestDetailed<Resource>(resourcePath(resourceId));
    return request<{ deleted: boolean; resourceId: string }>(
      resourcePath(resourceId),
      {
        method: 'DELETE',
        headers: {
          'Idempotency-Key': newIdempotencyKey('resource-delete'),
          ...(etag ? { 'If-Match': etag } : {}),
        },
      },
    );
  },

  resourceAvailability: (
    resourceId: string,
    params: { from: string; to: string; asOf?: string },
  ) =>
    request<ResourceAvailability>(
      `${resourcePath(resourceId)}/availability${queryString(params)}`,
    ),

  resourceAlternatives: (
    resourceId: string,
    params: {
      from: string;
      to: string;
      quantity: number;
      limit?: number;
      asOf?: string;
    },
  ) =>
    request<ResourceAlternatives>(
      `${resourcePath(resourceId)}/alternatives${queryString(params)}`,
    ),
};
