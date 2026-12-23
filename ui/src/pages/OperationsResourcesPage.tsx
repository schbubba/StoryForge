import { useEffect, useState, type FormEvent } from 'react';
import { Link } from 'react-router-dom';
import { operationsApi } from '../api/operationsApi';
import type {
  ReservationSet,
  ReservationWriteRequest,
  Resource,
  ResourceAlternatives,
  ResourceAvailability,
  ResourceException,
  ResourceTypeWriteRequest,
} from '../api/operationsApi';
import { ApiError } from '../api/http';
import {
  EmptyState,
  ErrorNotice,
  LoadingState,
  PermissionDenied,
} from '../components/Feedback';
import { PageHeader } from '../components/PageHeader';
import { permissionRequiredText } from '../lib/permissions';
import {
  SessionPermissionsBoundary,
  useSessionPermissions,
} from '../lib/sessionPermissions';
import { useAsyncLoad } from '../lib/useAsyncLoad';
import { OperationsNav, formatDateTime } from './operations/shared';

export function OperationsResourcesPage() {
  return (
    <SessionPermissionsBoundary>
      <OperationsResourcesContent />
    </SessionPermissionsBoundary>
  );
}

function pad(value: number): string {
  return String(value).padStart(2, '0');
}

function toLocalInput(date: Date): string {
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(
    date.getDate(),
  )}T${pad(date.getHours())}:${pad(date.getMinutes())}`;
}

function initialRange() {
  const start = new Date();
  start.setHours(0, 0, 0, 0);
  const end = new Date(start.getTime() + 24 * 60 * 60 * 1000);
  return { from: toLocalInput(start), to: toLocalInput(end) };
}

function parseJsonArray<T>(text: string, label: string): T[] {
  const value: unknown = JSON.parse(text);
  if (!Array.isArray(value)) {
    throw new Error(`${label} must be a JSON array.`);
  }
  return value as T[];
}

function errorText(cause: unknown, fallback: string): string {
  return cause instanceof Error ? cause.message : fallback;
}

function utc(value: string): string {
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) {
    throw new Error('Enter a valid date and time.');
  }
  return date.toISOString();
}

function optionalUtc(value: string): string | undefined {
  return value.trim() ? utc(value) : undefined;
}

type ConflictView = {
  code: string;
  detail: string;
  failingResourceId: string;
  competingReservationIds: string[];
};

const rangeDefaults = initialRange();
const defaultStartIso = new Date(rangeDefaults.from).toISOString();
const defaultEndIso = new Date(rangeDefaults.to).toISOString();

function OperationsResourcesContent() {
  const { can, permissions } = useSessionPermissions();
  const canRead = can('operations.read');
  const canManage = can('operations.resources.manage');
  const canReserve = can('operations.reservations.write');

  const [fromInput, setFromInput] = useState(rangeDefaults.from);
  const [toInput, setToInput] = useState(rangeDefaults.to);
  const [asOfInput, setAsOfInput] = useState('');

  const load = () => {
    const from = utc(fromInput);
    const to = utc(toInput);
    const asOf = optionalUtc(asOfInput);
    return Promise.all([
      operationsApi.resourceTypes(),
      operationsApi.resources(),
      operationsApi.calendars(),
      operationsApi.reservations({ from, to, asOf }),
    ]).then(([resourceTypes, resources, calendars, reservations]) => ({
      resourceTypes: resourceTypes.items,
      resources: resources.items,
      calendars: calendars.items,
      reservations: reservations.items,
    }));
  };
  const { data, error, busy, reload } = useAsyncLoad(load, canRead);

  // Resource type form.
  const [typeKey, setTypeKey] = useState('');
  const [typeName, setTypeName] = useState('');
  const [typeShape, setTypeShape] = useState('calendar_time');
  const [typeMaxCapacity, setTypeMaxCapacity] = useState('1');
  const [typeDefaultCapacity, setTypeDefaultCapacity] = useState('1');
  const [typeSameOp, setTypeSameOp] = useState(false);
  const [typeBusy, setTypeBusy] = useState(false);
  const [typeError, setTypeError] = useState<string | null>(null);
  const [typeNotice, setTypeNotice] = useState<string | null>(null);

  // Resource form.
  const [resourceTypeId, setResourceTypeId] = useState('');
  const [newResourceName, setNewResourceName] = useState('');
  const [resourceDescription, setResourceDescription] = useState('');
  const [resourceTimeZone, setResourceTimeZone] = useState('UTC');
  const [resourceCalendarId, setResourceCalendarId] = useState('');
  const [resourceCapacity, setResourceCapacity] = useState('');
  const [resourceLocation, setResourceLocation] = useState('');
  const [resourceWeeklyWindows, setResourceWeeklyWindows] = useState('[]');
  const [resourceExceptions, setResourceExceptions] = useState('[]');
  const [resourceBusy, setResourceBusy] = useState(false);
  const [resourceError, setResourceError] = useState<string | null>(null);
  const [resourceNotice, setResourceNotice] = useState<string | null>(null);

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
  const resourceTypeValue =
    resourceTypeId || data?.resourceTypes[0]?.resourceTypeId || '';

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

  if (!canRead) {
    return (
      <>
        <PageHeader title="Resources & reservations" />
        <PermissionDenied>
          {permissionRequiredText(
            'Viewing resources',
            'operations.read',
            permissions,
          ) ?? 'Resources need the operations.read permission.'}
        </PermissionDenied>
      </>
    );
  }

  const applyRange = (event: FormEvent) => {
    event.preventDefault();
    setAlternatives(null);
    setAlternativesError(null);
    reload();
  };

  const saveResourceType = async (event: FormEvent) => {
    event.preventDefault();
    setTypeError(null);
    setTypeNotice(null);
    setTypeBusy(true);
    try {
      const body: ResourceTypeWriteRequest = {
        key: typeKey.trim(),
        name: typeName.trim(),
        capacityShape: typeShape,
        maxCapacity: Number(typeMaxCapacity) || 1,
        defaultCapacity: Number(typeDefaultCapacity) || 1,
        allowSameOperationOverlap: typeSameOp,
      };
      await operationsApi.createResourceType(body);
      setTypeKey('');
      setTypeName('');
      setTypeNotice('Resource type created.');
      reload();
    } catch (cause) {
      setTypeError(errorText(cause, 'Could not create the resource type.'));
    } finally {
      setTypeBusy(false);
    }
  };

  const saveResource = async (event: FormEvent) => {
    event.preventDefault();
    setResourceError(null);
    setResourceNotice(null);
    setResourceBusy(true);
    try {
      const capacity = resourceCapacity.trim()
        ? Number(resourceCapacity)
        : undefined;
      await operationsApi.createResource({
        resourceTypeId: resourceTypeValue,
        name: newResourceName.trim(),
        description: resourceDescription.trim() || null,
        timeZone: resourceTimeZone.trim(),
        calendarId: resourceCalendarId || null,
        capacity,
        location: resourceLocation.trim() || null,
        weeklyWindows: parseJsonArray(resourceWeeklyWindows, 'Weekly windows'),
        exceptions: parseJsonArray<ResourceException>(
          resourceExceptions,
          'Exceptions',
        ),
      });
      setNewResourceName('');
      setResourceDescription('');
      setResourceLocation('');
      setResourceNotice('Resource created.');
      reload();
    } catch (cause) {
      setResourceError(errorText(cause, 'Could not create the resource.'));
    } finally {
      setResourceBusy(false);
    }
  };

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

  const calendarName = (calendarId?: string | null) => {
    if (!calendarId) {
      return 'No calendar';
    }
    return (
      data?.calendars.find((calendar) => calendar.calendarId === calendarId)
        ?.name ?? calendarId
    );
  };

  const resourceLabel = (resourceId: string) =>
    data?.resources.find((resource) => resource.resourceId === resourceId)
      ?.name ?? resourceId;

  return (
    <>
      <PageHeader title="Resources & reservations" />
      <OperationsNav />
      {busy && !data && <LoadingState label="Loading resources…" />}
      {error && (
        <ErrorNotice
          error={error}
          title="Could not load resources"
          onRetry={reload}
        />
      )}
      {data && (
        <div className="operations-stack">
          <section className="card" aria-labelledby="range-heading">
            <h2 id="range-heading">Resource calendar range</h2>
            <form className="operations-form" onSubmit={applyRange}>
              <label className="field">
                <span>Range start</span>
                <input
                  type="datetime-local"
                  value={fromInput}
                  onChange={(event) => setFromInput(event.target.value)}
                  required
                />
              </label>
              <label className="field">
                <span>Range end</span>
                <input
                  type="datetime-local"
                  value={toInput}
                  onChange={(event) => setToInput(event.target.value)}
                  required
                />
              </label>
              <label className="field">
                <span>As of (optional)</span>
                <input
                  type="datetime-local"
                  value={asOfInput}
                  onChange={(event) => setAsOfInput(event.target.value)}
                />
              </label>
              <div className="actions">
                <button className="primary" type="submit">
                  Load range
                </button>
              </div>
            </form>
          </section>

          <section className="card" aria-labelledby="resources-heading">
            <h2 id="resources-heading">Resources</h2>
            {data.resources.length === 0 ? (
              <EmptyState>No resources yet.</EmptyState>
            ) : (
              <ul className="operations-list">
                {data.resources.map((resource: Resource) => (
                  <li key={resource.resourceId}>
                    <strong>{resource.name}</strong> · {resource.resourceTypeKey}{' '}
                    · {resource.capacityShape} · {resource.timeZone} · capacity{' '}
                    {resource.capacity} · calendar{' '}
                    {calendarName(resource.calendarId)} · status{' '}
                    {resource.status}
                    {canRead && (
                      <>
                        {' '}
                        <button
                          type="button"
                          onClick={() => {
                            setAvailabilityResourceId(resource.resourceId);
                            void loadAvailabilityFor(resource.resourceId);
                          }}
                        >
                          Show availability
                        </button>
                      </>
                    )}
                  </li>
                ))}
              </ul>
            )}
          </section>

          <section className="card" aria-labelledby="types-heading">
            <h2 id="types-heading">Resource types</h2>
            <p className="muted small">
              Calendars: {data.calendars.length ? data.calendars.map((calendar) => `${calendar.name} (${calendar.calendarId})`).join(', ') : 'none'}
            </p>
            {data.resourceTypes.length === 0 ? (
              <EmptyState>No resource types yet.</EmptyState>
            ) : (
              <ul className="operations-list">
                {data.resourceTypes.map((type) => (
                  <li key={type.resourceTypeId}>
                    <strong>{type.name}</strong> ({type.key}) ·{' '}
                    {type.capacityShape} · max {type.maxCapacity} · default{' '}
                    {type.defaultCapacity} · same-operation overlap{' '}
                    {type.allowSameOperationOverlap ? 'yes' : 'no'}
                  </li>
                ))}
              </ul>
            )}
            {canManage ? (
              <form className="operations-form" onSubmit={saveResourceType}>
                <h3>New resource type</h3>
                <label className="field">
                  <span>Type key</span>
                  <input
                    value={typeKey}
                    onChange={(event) => setTypeKey(event.target.value)}
                    required
                  />
                </label>
                <label className="field">
                  <span>Type name</span>
                  <input
                    value={typeName}
                    onChange={(event) => setTypeName(event.target.value)}
                    required
                  />
                </label>
                <label className="field">
                  <span>Capacity shape</span>
                  <select
                    value={typeShape}
                    onChange={(event) => setTypeShape(event.target.value)}
                  >
                    <option value="calendar_time">Calendar time</option>
                    <option value="quantity">Quantity</option>
                    <option value="external_slot">External slot</option>
                  </select>
                </label>
                <label className="field">
                  <span>Max capacity</span>
                  <input
                    type="number"
                    min={1}
                    value={typeMaxCapacity}
                    onChange={(event) => setTypeMaxCapacity(event.target.value)}
                    required
                  />
                </label>
                <label className="field">
                  <span>Default capacity</span>
                  <input
                    type="number"
                    min={1}
                    value={typeDefaultCapacity}
                    onChange={(event) =>
                      setTypeDefaultCapacity(event.target.value)
                    }
                    required
                  />
                </label>
                <label className="field">
                  <span>
                    <input
                      type="checkbox"
                      checked={typeSameOp}
                      onChange={(event) => setTypeSameOp(event.target.checked)}
                    />{' '}
                    Allow same-operation overlap
                  </span>
                </label>
                {typeError && (
                  <ErrorNotice
                    message={typeError}
                    title="Could not create resource type"
                  />
                )}
                {typeNotice && <p role="status">{typeNotice}</p>}
                <div className="actions">
                  <button className="primary" type="submit" disabled={typeBusy}>
                    {typeBusy ? 'Saving…' : 'Create resource type'}
                  </button>
                </div>
              </form>
            ) : (
              <p className="muted">
                Managing resource types needs the operations.resources.manage permission.
              </p>
            )}
          </section>

          <section className="card" aria-labelledby="new-resource-heading">
            <h2 id="new-resource-heading">New resource</h2>
            {canManage ? (
              <form className="operations-form" onSubmit={saveResource}>
                <label className="field">
                  <span>Resource type</span>
                  <select
                    value={resourceTypeValue}
                    onChange={(event) => setResourceTypeId(event.target.value)}
                    required
                  >
                    <option value="">Select a resource type</option>
                    {data.resourceTypes.map((type) => (
                      <option key={type.resourceTypeId} value={type.resourceTypeId}>
                        {type.name} ({type.key})
                      </option>
                    ))}
                  </select>
                </label>
                <label className="field">
                  <span>Resource name</span>
                  <input
                    value={newResourceName}
                    onChange={(event) => setNewResourceName(event.target.value)}
                    required
                  />
                </label>
                <label className="field">
                  <span>Resource description</span>
                  <input
                    value={resourceDescription}
                    onChange={(event) =>
                      setResourceDescription(event.target.value)
                    }
                  />
                </label>
                <label className="field">
                  <span>Resource time zone</span>
                  <input
                    value={resourceTimeZone}
                    onChange={(event) => setResourceTimeZone(event.target.value)}
                    required
                  />
                </label>
                <label className="field">
                  <span>Resource calendar</span>
                  <select
                    value={resourceCalendarId}
                    onChange={(event) =>
                      setResourceCalendarId(event.target.value)
                    }
                  >
                    <option value="">No calendar</option>
                    {data.calendars.map((calendar) => (
                      <option
                        key={calendar.calendarId}
                        value={calendar.calendarId}
                      >
                        {calendar.name} ({calendar.calendarId})
                      </option>
                    ))}
                  </select>
                </label>
                <label className="field">
                  <span>Resource capacity</span>
                  <input
                    type="number"
                    min={0}
                    value={resourceCapacity}
                    onChange={(event) => setResourceCapacity(event.target.value)}
                    placeholder="Inherit from type"
                  />
                </label>
                <label className="field">
                  <span>Resource location</span>
                  <input
                    value={resourceLocation}
                    onChange={(event) => setResourceLocation(event.target.value)}
                  />
                </label>
                <label className="field">
                  <span>Weekly windows (JSON)</span>
                  <textarea
                    rows={4}
                    value={resourceWeeklyWindows}
                    onChange={(event) =>
                      setResourceWeeklyWindows(event.target.value)
                    }
                  />
                </label>
                <label className="field">
                  <span>Exceptions (JSON)</span>
                  <textarea
                    rows={4}
                    value={resourceExceptions}
                    onChange={(event) =>
                      setResourceExceptions(event.target.value)
                    }
                  />
                </label>
                {resourceError && (
                  <ErrorNotice
                    message={resourceError}
                    title="Could not create resource"
                  />
                )}
                {resourceNotice && <p role="status">{resourceNotice}</p>}
                <div className="actions">
                  <button
                    className="primary"
                    type="submit"
                    disabled={resourceBusy || !resourceTypeValue}
                  >
                    {resourceBusy ? 'Saving…' : 'Create resource'}
                  </button>
                </div>
              </form>
            ) : (
              <p className="muted">
                Creating resources needs the operations.resources.manage permission.
              </p>
            )}
          </section>

          <section className="card" aria-labelledby="availability-heading">
            <h2 id="availability-heading">Availability</h2>
            <label className="field">
              <span>Availability resource</span>
              <select
                value={selectedAvailabilityId}
                onChange={(event) =>
                  setAvailabilityResourceId(event.target.value)
                }
              >
                {data.resources.map((resource) => (
                  <option key={resource.resourceId} value={resource.resourceId}>
                    {resource.name} ({resource.resourceId})
                  </option>
                ))}
              </select>
            </label>
            <div className="actions">
              <button
                type="button"
                onClick={() => void loadAvailabilityFor(selectedAvailabilityId)}
                disabled={!selectedAvailabilityId || availabilityBusy}
              >
                {availabilityBusy ? 'Loading…' : 'Load availability'}
              </button>
            </div>
            {availabilityError && (
              <ErrorNotice
                message={availabilityError}
                title="Could not load availability"
              />
            )}
            {availability && (
              <div>
                <p>
                  Capacity {availability.capacity} · {availability.timeZone} ·
                  from {formatDateTime(availability.from)} to{' '}
                  {formatDateTime(availability.to)} · as of{' '}
                  {formatDateTime(availability.asOf)}
                </p>
                {availability.windows.length === 0 ? (
                  <EmptyState>No available windows in this range.</EmptyState>
                ) : (
                  <ul className="operations-list">
                    {availability.windows.map((window, index) => (
                      <li key={`${window.startAt}-${index}`}>
                        {formatDateTime(window.startAt)} –{' '}
                        {formatDateTime(window.endAt)} · remaining capacity{' '}
                        {window.remainingCapacity}
                      </li>
                    ))}
                  </ul>
                )}
                {availability.conflicts.length > 0 && (
                  <div>
                    <h3>Blocking reservations</h3>
                    <ul className="operations-list">
                      {availability.conflicts.map((conflictItem) => (
                        <li key={conflictItem.reservationId}>
                          {conflictItem.reservationId} ·{' '}
                          {conflictItem.status} · quantity{' '}
                          {conflictItem.quantity} · blocked{' '}
                          {formatDateTime(conflictItem.blockedStartAt)} –{' '}
                          {formatDateTime(conflictItem.blockedEndAt)}
                        </li>
                      ))}
                    </ul>
                  </div>
                )}
              </div>
            )}
          </section>

          <section className="card" aria-labelledby="reservations-heading">
            <h2 id="reservations-heading">Reservations</h2>
            {holdNotice && <p role="status">{holdNotice}</p>}
            {actionError && (
              <ErrorNotice message={actionError} title="Reservation command failed" />
            )}
            {data.reservations.length === 0 ? (
              <EmptyState>No reservations in this range.</EmptyState>
            ) : (
              <ul className="operations-list">
                {data.reservations.map((set) => {
                  const operationId = set.operationId ?? set.items[0]?.operationId;
                  const workItemId = set.workItemId ?? set.items[0]?.workItemId;
                  const busyAction = actionBusyId === set.reservationSetId;
                  return (
                    <li key={set.reservationSetId}>
                      <strong>{set.reservationSetId}</strong> · {set.status} · v
                      {set.version}
                      {set.holdExpiresAt && (
                        <> · hold expires {formatDateTime(set.holdExpiresAt)}</>
                      )}
                      <div>
                        {set.items.map((item) => (
                          <span key={item.reservationId}>
                            {resourceLabel(item.resourceId)} × {item.quantity} (
                            {formatDateTime(item.startAt)} –{' '}
                            {formatDateTime(item.endAt)}){' '}
                          </span>
                        ))}
                      </div>
                      {(operationId || workItemId) && (
                        <div className="operations-timeline-links small">
                          {operationId && (
                            <Link
                              to={`/operations/${encodeURIComponent(operationId)}`}
                            >
                              Operation {operationId}
                            </Link>
                          )}
                          {operationId && workItemId && ', '}
                          {workItemId && (
                            <Link
                              to={`/operations/work-items/${encodeURIComponent(workItemId)}`}
                            >
                              Work item {workItemId}
                            </Link>
                          )}
                        </div>
                      )}
                      {canReserve && (
                        <div className="actions">
                          {set.status === 'held' && (
                            <button
                              type="button"
                              disabled={busyAction}
                              onClick={() =>
                                void runReservationAction(
                                  set.reservationSetId,
                                  'confirm',
                                )
                              }
                            >
                              Confirm
                            </button>
                          )}
                          {(set.status === 'held' ||
                            set.status === 'confirmed') && (
                            <>
                              <button
                                type="button"
                                disabled={busyAction}
                                onClick={() => startMove(set)}
                              >
                                Move
                              </button>
                              <button
                                type="button"
                                disabled={busyAction}
                                onClick={() =>
                                  void runReservationAction(
                                    set.reservationSetId,
                                    'cancel',
                                  )
                                }
                              >
                                Cancel
                              </button>
                            </>
                          )}
                          {set.status === 'confirmed' && (
                            <>
                              <button
                                type="button"
                                disabled={busyAction}
                                onClick={() =>
                                  void runReservationAction(
                                    set.reservationSetId,
                                    'fulfill',
                                  )
                                }
                              >
                                Fulfill
                              </button>
                              <button
                                type="button"
                                disabled={busyAction}
                                onClick={() =>
                                  void runReservationAction(
                                    set.reservationSetId,
                                    'no-show',
                                  )
                                }
                              >
                                Mark no-show
                              </button>
                            </>
                          )}
                        </div>
                      )}
                      {canReserve && moveSetId === set.reservationSetId && (
                        <form className="operations-form" onSubmit={saveMove}>
                          <label className="field">
                            <span>New start (ISO)</span>
                            <input
                              value={moveStart}
                              onChange={(event) =>
                                setMoveStart(event.target.value)
                              }
                              required
                            />
                          </label>
                          <label className="field">
                            <span>New end (ISO)</span>
                            <input
                              value={moveEnd}
                              onChange={(event) => setMoveEnd(event.target.value)}
                              required
                            />
                          </label>
                          <label className="field">
                            <span>New hold minutes</span>
                            <input
                              type="number"
                              min={1}
                              value={moveHoldMinutes}
                              onChange={(event) =>
                                setMoveHoldMinutes(event.target.value)
                              }
                            />
                          </label>
                          <div className="actions">
                            <button
                              className="primary"
                              type="submit"
                              disabled={busyAction}
                            >
                              Save move
                            </button>
                            <button
                              type="button"
                              onClick={() => setMoveSetId(null)}
                            >
                              Cancel move
                            </button>
                          </div>
                        </form>
                      )}
                    </li>
                  );
                })}
              </ul>
            )}
            {canReserve ? (
              <form className="operations-form" onSubmit={holdReservation}>
                <h3>Hold a reservation</h3>
                <label className="field">
                  <span>Hold resource</span>
                  <select
                    value={holdResourceValue}
                    onChange={(event) => setHoldResourceId(event.target.value)}
                    required
                  >
                    {data.resources.map((resource) => (
                      <option
                        key={resource.resourceId}
                        value={resource.resourceId}
                      >
                        {resource.name} ({resource.resourceId})
                      </option>
                    ))}
                  </select>
                </label>
                <label className="field">
                  <span>Start (ISO)</span>
                  <input
                    value={holdStart}
                    onChange={(event) => setHoldStart(event.target.value)}
                    required
                  />
                </label>
                <label className="field">
                  <span>End (ISO)</span>
                  <input
                    value={holdEnd}
                    onChange={(event) => setHoldEnd(event.target.value)}
                    required
                  />
                </label>
                <label className="field">
                  <span>Quantity</span>
                  <input
                    type="number"
                    min={1}
                    value={holdQuantity}
                    onChange={(event) => setHoldQuantity(event.target.value)}
                  />
                </label>
                <label className="field">
                  <span>Hold minutes</span>
                  <input
                    type="number"
                    min={1}
                    value={holdMinutes}
                    onChange={(event) => setHoldMinutes(event.target.value)}
                  />
                </label>
                <label className="field">
                  <span>Operation id (optional)</span>
                  <input
                    value={holdOperationId}
                    onChange={(event) => setHoldOperationId(event.target.value)}
                  />
                </label>
                <label className="field">
                  <span>Work item id (optional)</span>
                  <input
                    value={holdWorkItemId}
                    onChange={(event) => setHoldWorkItemId(event.target.value)}
                  />
                </label>
                <label className="field">
                  <span>Commitment id (optional)</span>
                  <input
                    value={holdCommitmentId}
                    onChange={(event) => setHoldCommitmentId(event.target.value)}
                  />
                </label>
                {holdError && (
                  <ErrorNotice message={holdError} title="Could not hold reservation" />
                )}
                <div className="actions">
                  <button className="primary" type="submit" disabled={holdBusy}>
                    {holdBusy ? 'Holding…' : 'Hold reservation'}
                  </button>
                </div>
              </form>
            ) : (
              <p className="muted">
                Holding or changing reservations needs the operations.reservations.write permission.
              </p>
            )}
          </section>

          {conflict && (
            <section className="card" role="alert" aria-labelledby="conflict-heading">
              <h2 id="conflict-heading">Reservation conflict</h2>
              <p>
                Code: <code>{conflict.code}</code>
              </p>
              <p>{conflict.detail}</p>
              <p>
                Failing resource: <strong>{conflict.failingResourceId}</strong>
              </p>
              <p>
                Competing reservations:{' '}
                {conflict.competingReservationIds.length > 0
                  ? conflict.competingReservationIds.join(', ')
                  : 'none'}
              </p>
            </section>
          )}

          <section className="card" aria-labelledby="alternatives-heading">
            <h2 id="alternatives-heading">Alternative slots</h2>
            <div className="actions">
              <button
                type="button"
                disabled={!selectedAvailabilityId || alternativesBusy}
                onClick={() =>
                  void loadAlternativesFor(
                    selectedAvailabilityId,
                    Math.max(1, Number(holdQuantity) || 1),
                  )
                }
              >
                {alternativesBusy ? 'Loading…' : 'Find alternatives'}
              </button>
            </div>
            {alternativesError && (
              <ErrorNotice
                message={alternativesError}
                title="Could not load alternatives"
              />
            )}
            {alternatives && (
              <div>
                {alternatives.alternatives.length === 0 ? (
                  <EmptyState>No alternative slots found.</EmptyState>
                ) : (
                  <ul className="operations-list">
                    {alternatives.alternatives.map((slot, index) => (
                      <li key={`${slot.startAt}-${index}`}>
                        {resourceLabel(slot.resourceId)} ·{' '}
                        {formatDateTime(slot.startAt)} –{' '}
                        {formatDateTime(slot.endAt)} · quantity {slot.quantity} ·
                        remaining capacity {slot.remainingCapacity}
                      </li>
                    ))}
                  </ul>
                )}
              </div>
            )}
          </section>
        </div>
      )}
    </>
  );
}
