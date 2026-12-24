import type { BusinessEvent } from '../api/operationsApi';
import { EmptyState } from '../components/Feedback';
import {
  displayValue,
  fieldEntries,
  formatDateTime,
} from './operations/shared';

type RecentEventsSectionProps = {
  events: BusinessEvent[];
  canReadEvents: boolean;
};

export function RecentEventsSection({
  events,
  canReadEvents,
}: RecentEventsSectionProps) {
  return (
    <section className="card" aria-labelledby="events-heading">
      <h2 id="events-heading">Recent events</h2>
      {!canReadEvents ? (
        <p className="muted small">
          Viewing operations events needs the operations.read permission.
        </p>
      ) : events.length === 0 ? (
        <EmptyState>No operations events yet.</EmptyState>
      ) : (
        <div className="table-wrap">
          <table className="table">
            <thead>
              <tr>
                <th>Event</th>
                <th>Subject</th>
                <th>Source</th>
                <th>Occurred</th>
                <th>Payload</th>
              </tr>
            </thead>
            <tbody>
              {events.map((event) => (
                <tr key={event.sequence}>
                  <td>
                    <strong>{event.eventType}</strong>
                    {event.correlationId && (
                      <>
                        <br />
                        <span className="muted small">
                          correlation {event.correlationId}
                        </span>
                      </>
                    )}
                  </td>
                  <td>
                    {event.subjectType} {event.subjectId}
                  </td>
                  <td>{event.source}</td>
                  <td>{formatDateTime(event.occurredAt)}</td>
                  <td className="small">
                    {fieldEntries(event.payload)
                      .slice(0, 6)
                      .map(([key, value]) => `${key}=${displayValue(value)}`)
                      .join(' · ') || '—'}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </section>
  );
}
