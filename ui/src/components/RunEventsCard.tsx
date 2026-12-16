import { useEffect, useRef, useState } from 'react';
import { isActive, type WorkflowRunEvent } from '../api/client';
import { when } from '../lib/format';
import { eventDetail } from '../lib/runs';

type StreamState = 'connecting' | 'live' | 'reconnecting' | 'unavailable' | 'ended';

const STREAM_LABELS: Record<StreamState, string> = {
  connecting: 'Connecting…',
  live: 'Live',
  reconnecting: 'Reconnecting…',
  unavailable: 'Polling only',
  ended: 'Run finished',
};

export function RunEventsCard({
  runId,
  runStatus,
}: {
  runId: string;
  runStatus: string;
}) {
  const [events, setEvents] = useState<WorkflowRunEvent[]>([]);
  const [streamState, setStreamState] = useState<StreamState>('connecting');
  const runStatusRef = useRef<string | null>(runStatus);
  runStatusRef.current = runStatus;

  useEffect(() => {
    setEvents([]);
    if (!runId || typeof EventSource === 'undefined') {
      setStreamState('unavailable');
      return;
    }

    const source = new EventSource(`/api/runs/${encodeURIComponent(runId)}/events`);
    source.onopen = () => {
      const status = runStatusRef.current;
      if (status !== null && !isActive(status)) {
        setStreamState('ended');
        return;
      }
      setStreamState('live');
    };
    source.onmessage = (message) => {
      try {
        const event = JSON.parse(message.data) as WorkflowRunEvent;
        if (typeof event.sequence === 'number') {
          setEvents((current) => {
            if (current.some((item) => item.sequence === event.sequence)) {
              return current;
            }
            return [...current, event].sort(
              (left, right) => left.sequence - right.sequence,
            );
          });
        }
      } catch {
        // The stream can carry a keep-alive frame that is not JSON.
      }
    };
    // EventSource reconnects with Last-Event-ID; the host resumes after the
    // last sequence. Sequence deduplication keeps the list stable across that
    // reconnect, and the list keeps every received event.
    source.onerror = () => {
      const status = runStatusRef.current;
      if (status !== null && !isActive(status)) {
        setStreamState('ended');
        return;
      }
      setStreamState('reconnecting');
    };
    return () => source.close();
  }, [runId]);

  const streamDisplay: StreamState =
    runStatus !== null && !isActive(runStatus) ? 'ended' : streamState;

  return (
    <section className="card" aria-labelledby="run-events">
      <h2 id="run-events" tabIndex={-1}>
        Events
      </h2>
      <p className="muted small" role="status">
        Stream: {STREAM_LABELS[streamDisplay]}
      </p>
      {events.length === 0 ? (
        <p className="muted small">No events recorded yet.</p>
      ) : (
        <ul className="events" aria-live="polite">
          {events.map((event) => {
            const detail = eventDetail(event.payload);
            return (
              <li key={event.sequence}>
                <span className="muted">{when(event.createdAt)}</span>{' '}
                <code>{event.type}</code>
                {detail && (
                  <span className="muted small event-detail"> {detail}</span>
                )}
              </li>
            );
          })}
        </ul>
      )}
    </section>
  );
}
