import { useState, type FormEvent } from 'react';
import { useSearchParams } from 'react-router-dom';
import { operationsApi, type Resource } from '../api/operationsApi';
import {
  EmptyState,
  ErrorNotice,
  LoadingState,
  PermissionDenied,
} from '../components/Feedback';
import { PageHeader } from '../components/PageHeader';
import { useDeepLinkFocus } from '../lib/deepLinkFocus';
import { permissionRequiredText } from '../lib/permissions';
import {
  SessionPermissionsBoundary,
  useSessionPermissions,
} from '../lib/sessionPermissions';
import { useAsyncLoad } from '../lib/useAsyncLoad';
import { OperationsNav } from './operations/shared';
import { AlternativesSection } from './operations/AlternativesSection';
import { AvailabilitySection } from './operations/AvailabilitySection';
import { NewResourceSection } from './operations/NewResourceSection';
import { ReservationConflictCard } from './operations/ReservationConflictCard';
import { ReservationsSection } from './operations/ReservationsSection';
import { ResourceTypesSection } from './operations/ResourceTypesSection';
import {
  optionalUtc,
  rangeDefaults,
  utc,
} from './operations/resourcesHelpers';
import {
  useResourceForm,
  useResourceTypeForm,
} from './operations/resourcesForms';
import { useReservationWorkspace } from './operations/useReservationWorkspace';

export function OperationsResourcesPage() {
  return (
    <SessionPermissionsBoundary>
      <OperationsResourcesContent />
    </SessionPermissionsBoundary>
  );
}

function OperationsResourcesContent() {
  const { can, permissions } = useSessionPermissions();
  const canRead = can('operations.read');
  const canManage = can('operations.resources.manage');
  const canReserve = can('operations.reservations.write');

  const [searchParams] = useSearchParams();
  const selectedReservationSetId = searchParams.get('reservationSetId') ?? '';
  const [fromInput, setFromInput] = useState(rangeDefaults.from);
  const [toInput, setToInput] = useState(rangeDefaults.to);
  const [asOfInput, setAsOfInput] = useState('');

  const load = () => {
    const from = utc(fromInput);
    const to = utc(toInput);
    const asOf = optionalUtc(asOfInput);
    const linkedReservation = selectedReservationSetId
      ? operationsApi
          .reservationSet(selectedReservationSetId)
          .catch(() => null)
      : Promise.resolve(null);
    return Promise.all([
      operationsApi.resourceTypes(),
      operationsApi.resources(),
      operationsApi.calendars(),
      operationsApi.reservations({ from, to, asOf }),
      linkedReservation,
    ]).then(([resourceTypes, resources, calendars, reservations, linked]) => {
      const items =
        linked &&
        !reservations.items.some(
          (set) => set.reservationSetId === linked.reservationSetId,
        )
          ? [linked, ...reservations.items]
          : reservations.items;
      return {
        resourceTypes: resourceTypes.items,
        resources: resources.items,
        calendars: calendars.items,
        reservations: items,
      };
    });
  };
  const { data, error, busy, reload } = useAsyncLoad(load, canRead);
  useDeepLinkFocus(
    selectedReservationSetId
      ? `reservation-set-${selectedReservationSetId}`
      : null,
    Boolean(data),
  );
  const workspace = useReservationWorkspace({
    data,
    reload,
    fromInput,
    toInput,
    asOfInput,
    canRead,
  });
  const resourceTypeForm = useResourceTypeForm(reload);
  const resourceForm = useResourceForm(data?.resourceTypes ?? [], reload);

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
    workspace.resetAlternatives();
    reload();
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
                          onClick={() =>
                            workspace.showAvailability(resource.resourceId)
                          }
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

          <ResourceTypesSection
            resourceTypes={data.resourceTypes}
            calendars={data.calendars}
            canManage={canManage}
            form={resourceTypeForm}
          />

          <NewResourceSection
            resourceTypes={data.resourceTypes}
            calendars={data.calendars}
            canManage={canManage}
            form={resourceForm}
          />

          <AvailabilitySection
            resources={data.resources}
            workspace={workspace}
          />

          <ReservationsSection
            resources={data.resources}
            reservations={data.reservations}
            canReserve={canReserve}
            workspace={workspace}
            selectedReservationSetId={selectedReservationSetId}
          />

          {workspace.conflict && (
            <ReservationConflictCard conflict={workspace.conflict} />
          )}

          <AlternativesSection workspace={workspace} />
        </div>
      )}
    </>
  );
}
