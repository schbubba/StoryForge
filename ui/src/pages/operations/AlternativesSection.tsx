import { EmptyState, ErrorNotice } from '../../components/Feedback';
import { formatDateTime } from './shared';
import type { ReservationWorkspace } from './useReservationWorkspace';

export function AlternativesSection({
  workspace,
}: {
  workspace: ReservationWorkspace;
}) {
  return (
    <section className="card" aria-labelledby="alternatives-heading">
      <h2 id="alternatives-heading">Alternative slots</h2>
      <div className="actions">
        <button
          type="button"
          disabled={
            !workspace.selectedAvailabilityId || workspace.alternativesBusy
          }
          onClick={() =>
            void workspace.loadAlternativesFor(
              workspace.selectedAvailabilityId,
              Math.max(1, Number(workspace.holdQuantity) || 1),
            )
          }
        >
          {workspace.alternativesBusy ? 'Loading…' : 'Find alternatives'}
        </button>
      </div>
      {workspace.alternativesError && (
        <ErrorNotice
          message={workspace.alternativesError}
          title="Could not load alternatives"
        />
      )}
      {workspace.alternatives && (
        <div>
          {workspace.alternatives.alternatives.length === 0 ? (
            <EmptyState>No alternative slots found.</EmptyState>
          ) : (
            <ul className="operations-list">
              {workspace.alternatives.alternatives.map((slot, index) => (
                <li key={`${slot.startAt}-${index}`}>
                  {workspace.resourceLabel(slot.resourceId)} ·{' '}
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
  );
}
