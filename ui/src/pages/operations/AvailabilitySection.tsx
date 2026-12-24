import type { Resource } from '../../api/operationsApi';
import { EmptyState, ErrorNotice } from '../../components/Feedback';
import { formatDateTime } from './shared';
import type { ReservationWorkspace } from './useReservationWorkspace';

export function AvailabilitySection({
  resources,
  workspace,
}: {
  resources: Resource[];
  workspace: ReservationWorkspace;
}) {
  return (
    <section className="card" aria-labelledby="availability-heading">
      <h2 id="availability-heading">Availability</h2>
      <label className="field">
        <span>Availability resource</span>
        <select
          value={workspace.selectedAvailabilityId}
          onChange={(event) =>
            workspace.setAvailabilityResourceId(event.target.value)
          }
        >
          {resources.map((resource) => (
            <option key={resource.resourceId} value={resource.resourceId}>
              {resource.name} ({resource.resourceId})
            </option>
          ))}
        </select>
      </label>
      <div className="actions">
        <button
          type="button"
          onClick={() =>
            void workspace.loadAvailabilityFor(
              workspace.selectedAvailabilityId,
            )
          }
          disabled={
            !workspace.selectedAvailabilityId || workspace.availabilityBusy
          }
        >
          {workspace.availabilityBusy ? 'Loading…' : 'Load availability'}
        </button>
      </div>
      {workspace.availabilityError && (
        <ErrorNotice
          message={workspace.availabilityError}
          title="Could not load availability"
        />
      )}
      {workspace.availability && (
        <div>
          <p>
            Capacity {workspace.availability.capacity} ·{' '}
            {workspace.availability.timeZone} · from{' '}
            {formatDateTime(workspace.availability.from)} to{' '}
            {formatDateTime(workspace.availability.to)} · as of{' '}
            {formatDateTime(workspace.availability.asOf)}
          </p>
          {workspace.availability.windows.length === 0 ? (
            <EmptyState>No available windows in this range.</EmptyState>
          ) : (
            <ul className="operations-list">
              {workspace.availability.windows.map((window, index) => (
                <li key={`${window.startAt}-${index}`}>
                  {formatDateTime(window.startAt)} –{' '}
                  {formatDateTime(window.endAt)} · remaining capacity{' '}
                  {window.remainingCapacity}
                </li>
              ))}
            </ul>
          )}
          {workspace.availability.conflicts.length > 0 && (
            <div>
              <h3>Blocking reservations</h3>
              <ul className="operations-list">
                {workspace.availability.conflicts.map((conflictItem) => (
                  <li key={conflictItem.reservationId}>
                    {conflictItem.reservationId} · {conflictItem.status} · quantity{' '}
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
  );
}
