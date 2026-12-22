import { Link, NavLink } from 'react-router-dom';
import type { OperationsTimelineEntry } from '../../api/operationsApi';

const sections = [
  { to: '/operations', label: 'Today', end: true },
  { to: '/operations/work-items', label: 'Work items' },
  { to: '/operations/queues', label: 'Queues' },
  { to: '/operations/decisions', label: 'Decisions' },
  { to: '/operations/definitions', label: 'Definitions' },
];

export function OperationsNav() {
  return (
    <nav className="operations-nav" aria-label="Operations sections">
      {sections.map((section) => (
        <NavLink
          key={section.to}
          to={section.to}
          end={section.end}
          className={({ isActive }) =>
            isActive ? 'nav-link active' : 'nav-link'
          }
        >
          {section.label}
        </NavLink>
      ))}
    </nav>
  );
}

export function formatDateTime(value?: string | null): string {
  if (!value) {
    return '—';
  }
  const date = new Date(value);
  return Number.isNaN(date.getTime()) ? value : date.toLocaleString();
}

export function displayValue(value: unknown): string {
  if (value === null || value === undefined || value === '') {
    return '—';
  }
  if (typeof value === 'string') {
    return value;
  }
  if (typeof value === 'number' || typeof value === 'boolean') {
    return String(value);
  }
  return JSON.stringify(value);
}

export function fieldEntries(value: Record<string, unknown> | undefined) {
  return Object.entries(value ?? {});
}

function linkHref(link: OperationsTimelineEntry['links'][number]): string | null {
  switch (link.type) {
    case 'operation':
      return `/operations/${encodeURIComponent(link.id)}`;
    case 'work_item':
      return `/operations/work-items/${encodeURIComponent(link.id)}`;
    case 'queue':
      return `/operations/queues/${encodeURIComponent(link.id)}`;
    case 'decision':
      return '/operations/decisions';
    case 'project':
      return `/projects/${encodeURIComponent(link.id)}`;
    case 'run':
      return `/runs/${encodeURIComponent(link.id)}`;
    default:
      return null;
  }
}

function TimelineLinks({ links }: { links: OperationsTimelineEntry['links'] }) {
  if (!links || links.length === 0) {
    return null;
  }
  return (
    <p className="operations-timeline-links small">
      Links:{' '}
      {links.map((link, index) => {
        const href = linkHref(link);
        const label = `${link.type.replace(/_/g, ' ')} ${link.id}${link.relation ? ` (${link.relation})` : ''}`;
        return (
          <span key={`${link.type}-${link.id}-${index}`}>
            {index > 0 && ', '}
            {href ? <Link to={href}>{label}</Link> : <span>{label}</span>}
          </span>
        );
      })}
    </p>
  );
}

export function TimelineList({
  entries,
  nextCursor,
  onLoadMore,
  loadingMore = false,
}: {
  entries: OperationsTimelineEntry[];
  nextCursor?: string | null;
  onLoadMore?: () => void;
  loadingMore?: boolean;
}) {
  if (entries.length === 0) {
    return <p className="muted">No timeline entries yet.</p>;
  }
  return (
    <>
      <ol className="operations-timeline">
        {entries.map((entry) => (
          <li key={entry.timelineId} className="operations-timeline-item">
            <div className="operations-timeline-head">
              <strong>{entry.eventType}</strong>
              <span className="muted small">
                {formatDateTime(entry.occurredAt)}
              </span>
            </div>
            <p className="small">
              Actor: {entry.actorType}
              {entry.actorId ? ` (${entry.actorId})` : ''} · {entry.summaryCode}
            </p>
            <TimelineLinks links={entry.links} />
          </li>
        ))}
      </ol>
      {nextCursor && onLoadMore && (
        <div className="actions">
          <button type="button" onClick={onLoadMore} disabled={loadingMore}>
            {loadingMore ? 'Loading more timeline…' : 'Load more timeline'}
          </button>
        </div>
      )}
    </>
  );
}

export function parseJsonObject(text: string): Record<string, unknown> {
  const trimmed = text.trim();
  if (!trimmed) {
    return {};
  }
  let parsed: unknown;
  try {
    parsed = JSON.parse(trimmed);
  } catch {
    throw new Error('Enter a valid JSON object.');
  }
  if (parsed === null || typeof parsed !== 'object' || Array.isArray(parsed)) {
    throw new Error('Enter a valid JSON object.');
  }
  return parsed as Record<string, unknown>;
}
