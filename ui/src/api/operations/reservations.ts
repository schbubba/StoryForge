import { request, requestDetailed } from '../http';

import { newIdempotencyKey, post, queryString, reservationSetPath } from './shared';

export type ReservationItem = {
  reservationId: string;
  organizationId: string;
  reservationSetId: string;
  resourceId: string;
  resourceTypeId: string;
  operationId?: string | null;
  commitmentId?: string | null;
  workItemId?: string | null;
  quantity: number;
  startAt: string;
  endAt: string;
  blockedStartAt: string;
  blockedEndAt: string;
  status: string;
  version: number;
  holdExpiresAt?: string | null;
  setupBufferSeconds: number;
  teardownBufferSeconds: number;
  minGapSeconds: number;
  createdAt: string;
  updatedAt: string;
};

export type ReservationSet = {
  reservationSetId: string;
  organizationId: string;
  status: string;
  version: number;
  operationId?: string | null;
  commitmentId?: string | null;
  workItemId?: string | null;
  holdExpiresAt?: string | null;
  createdAt: string;
  updatedAt: string;
  cancelledAt?: string | null;
  fulfilledAt?: string | null;
  noShowAt?: string | null;
  items: ReservationItem[];
};

export type ReservationWriteRequest = {
  resourceId?: string;
  startAt: string;
  endAt: string;
  quantity?: number;
  items?: Array<{
    resourceId: string;
    startAt?: string;
    endAt?: string;
    quantity?: number;
  }>;
  operationId?: string;
  commitmentId?: string;
  workItemId?: string;
  holdMinutes?: number;
};

async function reservationCommand(
  reservationSetId: string,
  action: string,
  body: unknown,
): Promise<ReservationSet> {
  const { etag } = await requestDetailed<ReservationSet>(
    reservationSetPath(reservationSetId),
  );
  return request<ReservationSet>(
    `${reservationSetPath(reservationSetId)}/${action}`,
    {
      method: 'POST',
      headers: {
        'Idempotency-Key': newIdempotencyKey(`reservation-${action}`),
        ...(etag ? { 'If-Match': etag } : {}),
      },
      body: JSON.stringify(body ?? {}),
    },
  );
}

export const reservationsApi = {
  reservations: (filters?: {
    resourceId?: string;
    from?: string;
    to?: string;
    asOf?: string;
    status?: string;
    limit?: number;
  }) =>
    request<{ items: ReservationSet[] }>(
      `/api/operations/reservations${queryString(filters ?? {})}`,
    ),

  reservationSet: (reservationSetId: string) =>
    request<ReservationSet>(reservationSetPath(reservationSetId)),

  holdReservation: (body: ReservationWriteRequest) =>
    post<ReservationSet>('/api/operations/reservations', body, 'reservation'),

  confirmReservation: (reservationSetId: string) =>
    reservationCommand(reservationSetId, 'confirm', {}),

  moveReservation: (
    reservationSetId: string,
    body: { startAt: string; endAt: string; holdMinutes?: number },
  ) => reservationCommand(reservationSetId, 'move', body),

  cancelReservation: (reservationSetId: string, reasonCode?: string) =>
    reservationCommand(
      reservationSetId,
      'cancel',
      reasonCode ? { reasonCode } : {},
    ),

  fulfillReservation: (reservationSetId: string) =>
    reservationCommand(reservationSetId, 'fulfill', {}),

  markReservationNoShow: (reservationSetId: string) =>
    reservationCommand(reservationSetId, 'mark-no-show', {}),
};
