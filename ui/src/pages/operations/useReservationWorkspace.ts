import { useEffect, useState, type FormEvent } from 'react';
import {
  operationsApi,
  type ResourceAlternatives,
  type ResourceAvailability,
  type ReservationSet,
  type ReservationWriteRequest,
} from '../../api/operationsApi';
import { ApiError } from '../../api/http';
import {
  defaultEndIso,
  defaultStartIso,
  errorText,
  optionalUtc,
  utc,
  type ConflictView,
  type ResourcesPageData,
} from './resourcesHelpers';

export function useReservationWorkspace({
  data,
  reload,
  fromInput,
  toInput,
  asOfInput,
  canRead,
}: {
  data: ResourcesPageData | null;
  reload: () => void;
  fromInput: string;
  toInput: string;
  asOfInput: string;
  canRead: boolean;
}) {
  // Availability and alternatives.
  const [availabilityResourceId, setAvailabilityResourceId] = useState('');
  const [availability, setAvailability] = useState<ResourceAvailability | null>(
    null,
  );
  const [availabilityError, setAvailabilityError] = useState<string | null>(
    null,
  );
  const [availabilityBusy, setAvailabilityBusy] = useState(false);
  const [alternatives, setAlternatives] = useState<ResourceAlternatives | null>(
    null,
  );
  const [alternativesError, setAlternativesError] = useState<string | null>(
    null,
  );
  const [alternativesBusy, setAlternativesBusy] = useState(false);

  // Hold form and command state.
  const [holdResourceId, setHoldResourceId] = useState('');
  const [holdStart, setHoldStart] = useState(defaultStartIso);
  const [holdEnd, setHoldEnd] = useState(defaultEndIso);
  const [holdQuantity, setHoldQuantity] = useState('1');
  const [holdMinutes, setHoldMinutes] = useState('15');
  const [holdOperationId, setHoldOperationId] = useState('');
  const [holdWorkItemId, setHoldWorkItemId] = useState('');
  const [holdCommitmentId, setHoldCommitmentId] = useState('');
  const [holdBusy, setHoldBusy] = useState(false);
  const [holdError, setHoldError] = useState<string | null>(null);
  const [holdNotice, setHoldNotice] = useState<string | null>(null);
  const [conflict, setConflict] = useState<ConflictView | null>(null);

  const [actionBusyId, setActionBusyId] = useState<string | null>(null);
  const [actionError, setActionError] = useState<string | null>(null);
  const [moveSetId, setMoveSetId] = useState<string | null>(null);
  const [moveStart, setMoveStart] = useState('');
  const [moveEnd, setMoveEnd] = useState('');
  const [moveHoldMinutes, setMoveHoldMinutes] = useState('');

  const selectedAvailabilityId =
    availabilityResourceId || data?.resources[0]?.resourceId || '';
  const holdResourceValue =
    holdResourceId || data?.resources[0]?.resourceId || '';

  async function loadAvailabilityFor(resourceId: string) {
    if (!resourceId) {
      return;
    }
    setAvailabilityError(null);
    setAvailabilityBusy(true);
    try {
      const next = await operationsApi.resourceAvailability(resourceId, {
        from: utc(fromInput),
        to: utc(toInput),
        asOf: optionalUtc(asOfInput),
      });
      setAvailability(next);
    } catch (cause) {
      setAvailabilityError(
        errorText(cause, 'Could not load resource availability.'),
      );
    } finally {
      setAvailabilityBusy(false);
    }
  }

  async function loadAlternativesFor(
    resourceId: string,
    quantity: number,
    rangeFrom?: string,
    rangeTo?: string,
  ) {
    if (!resourceId) {
      return;
    }
    setAlternativesError(null);
    setAlternativesBusy(true);
    try {
      const next = await operationsApi.resourceAlternatives(resourceId, {
        from: rangeFrom ?? utc(fromInput),
        to: rangeTo ?? utc(toInput),
        quantity: Math.max(1, quantity || 1),
        limit: 5,
        asOf: optionalUtc(asOfInput),
      });
      setAlternatives(next);
    } catch (cause) {
      setAlternativesError(
        errorText(cause, 'Could not load alternative slots.'),
      );
    } finally {
      setAlternativesBusy(false);
    }
  }

  useEffect(() => {
    if (!canRead || !data || data.resources.length === 0) {
      return;
    }
    if (availability || availabilityBusy) {
      return;
    }
    const firstResourceId = data.resources[0].resourceId;
    const resourceId = availabilityResourceId || firstResourceId;
    if (!availabilityResourceId) {
      setAvailabilityResourceId(resourceId);
    }
    void loadAvailabilityFor(resourceId);
    // The first resource loads once when the resource list arrives.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [data, canRead]);

  const holdReservation = async (event: FormEvent) => {
    event.preventDefault();
    setHoldError(null);
    setHoldNotice(null);
    setConflict(null);
    setAlternatives(null);
    setAlternativesError(null);
    setHoldBusy(true);
    try {
      const quantity = Math.max(1, Number(holdQuantity) || 1);
      const body: ReservationWriteRequest = {
        resourceId: holdResourceValue,
        startAt: utc(holdStart),
        endAt: utc(holdEnd),
        quantity,
        holdMinutes: Number(holdMinutes) || 15,
      };
      if (holdOperationId.trim()) body.operationId = holdOperationId.trim();
      if (holdWorkItemId.trim()) body.workItemId = holdWorkItemId.trim();
      if (holdCommitmentId.trim()) body.commitmentId = holdCommitmentId.trim();
      await operationsApi.holdReservation(body);
      setHoldNotice('Reservation held.');
      reload();
      if (selectedAvailabilityId) {
        void loadAvailabilityFor(selectedAvailabilityId);
      }
    } catch (cause) {
      if (
        cause instanceof ApiError &&
        (cause.code === 'operations.reservation-conflict' ||
          (cause.status === 409 && cause.failingResourceId))
      ) {
        const failingResourceId =
          cause.failingResourceId || holdResourceValue;
        setConflict({
          code: cause.code ?? 'operations.reservation-conflict',
          detail: cause.detail ?? cause.message,
          failingResourceId,
          competingReservationIds: cause.competingReservationIds,
        });
        void loadAlternativesFor(
          failingResourceId,
          Math.max(1, Number(holdQuantity) || 1),
          utc(holdStart),
          utc(holdEnd),
        );
      } else {
        setHoldError(errorText(cause, 'Could not hold the reservation.'));
      }
    } finally {
      setHoldBusy(false);
    }
  };

  const runReservationAction = async (
    reservationSetId: string,
    action: 'confirm' | 'cancel' | 'fulfill' | 'no-show',
  ) => {
    setActionError(null);
    setActionBusyId(reservationSetId);
    try {
      if (action === 'confirm') {
        await operationsApi.confirmReservation(reservationSetId);
      } else if (action === 'cancel') {
        await operationsApi.cancelReservation(reservationSetId);
      } else if (action === 'fulfill') {
        await operationsApi.fulfillReservation(reservationSetId);
      } else {
        await operationsApi.markReservationNoShow(reservationSetId);
      }
      reload();
      if (selectedAvailabilityId) {
        void loadAvailabilityFor(selectedAvailabilityId);
      }
    } catch (cause) {
      setActionError(
        errorText(cause, 'Could not change the reservation.'),
      );
    } finally {
      setActionBusyId(null);
    }
  };

  const saveMove = async (event: FormEvent) => {
    event.preventDefault();
    if (!moveSetId) {
      return;
    }
    setActionError(null);
    setActionBusyId(moveSetId);
    try {
      await operationsApi.moveReservation(moveSetId, {
        startAt: utc(moveStart),
        endAt: utc(moveEnd),
        holdMinutes: moveHoldMinutes.trim()
          ? Number(moveHoldMinutes)
          : undefined,
      });
      setMoveSetId(null);
      reload();
      if (selectedAvailabilityId) {
        void loadAvailabilityFor(selectedAvailabilityId);
      }
    } catch (cause) {
      setActionError(errorText(cause, 'Could not move the reservation.'));
    } finally {
      setActionBusyId(null);
    }
  };

  const startMove = (set: ReservationSet) => {
    const first = set.items[0];
    setMoveSetId(set.reservationSetId);
    setMoveStart(first?.startAt ?? '');
    setMoveEnd(first?.endAt ?? '');
    setMoveHoldMinutes('');
  };

  const resourceLabel = (resourceId: string) =>
    data?.resources.find((resource) => resource.resourceId === resourceId)
      ?.name ?? resourceId;

  const showAvailability = (resourceId: string) => {
    setAvailabilityResourceId(resourceId);
    void loadAvailabilityFor(resourceId);
  };

  const resetAlternatives = () => {
    setAlternatives(null);
    setAlternativesError(null);
  };

  return {
    availabilityResourceId,
    setAvailabilityResourceId,
    availability,
    availabilityError,
    availabilityBusy,
    alternatives,
    alternativesError,
    alternativesBusy,
    holdResourceId,
    setHoldResourceId,
    holdStart,
    setHoldStart,
    holdEnd,
    setHoldEnd,
    holdQuantity,
    setHoldQuantity,
    holdMinutes,
    setHoldMinutes,
    holdOperationId,
    setHoldOperationId,
    holdWorkItemId,
    setHoldWorkItemId,
    holdCommitmentId,
    setHoldCommitmentId,
    holdBusy,
    holdError,
    holdNotice,
    conflict,
    actionBusyId,
    actionError,
    moveSetId,
    setMoveSetId,
    moveStart,
    setMoveStart,
    moveEnd,
    setMoveEnd,
    moveHoldMinutes,
    setMoveHoldMinutes,
    selectedAvailabilityId,
    holdResourceValue,
    loadAvailabilityFor,
    loadAlternativesFor,
    holdReservation,
    runReservationAction,
    saveMove,
    startMove,
    resourceLabel,
    showAvailability,
    resetAlternatives,
  };
}

export type ReservationWorkspace = ReturnType<typeof useReservationWorkspace>;
