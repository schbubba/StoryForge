import type { ConflictView } from './resourcesHelpers';

export function ReservationConflictCard({
  conflict,
}: {
  conflict: ConflictView;
}) {
  return (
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
  );
}
