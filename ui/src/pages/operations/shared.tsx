import { useEffect, useState } from 'react';
import { Link, NavLink } from 'react-router-dom';
import { EmptyState } from '../../components/Feedback';
import {
  operationsApi,
  type ArtifactEvidence,
  type LinkedRunsResponse,
  type OperationsTimelineEntry,
  type RelatedOperation,
} from '../../api/operationsApi';
import { useSessionPermissions } from '../../lib/sessionPermissions';

const sections = [
  { to: '/operations', label: 'Today', end: true },
  { to: '/operations/work-items', label: 'Work items' },
  { to: '/operations/queues', label: 'Queues' },
  { to: '/operations/decisions', label: 'Decisions' },
  { to: '/operations/rules', label: 'Rules & failures' },
  { to: '/operations/calendars', label: 'Calendars & time zone' },
  { to: '/operations/resources', label: 'Resources & reservations' },
  { to: '/operations/integrations', label: 'Integrations' },
  { to: '/operations/reports', label: 'Reports & saved views' },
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

export function RelatedOperations({
  targetType,
  targetId,
}: {
  targetType: 'run' | 'artifact' | 'project';
  targetId: string;
}) {
  const { permissions } = useSessionPermissions();
  const canRead =
    Array.isArray(permissions) && permissions.includes('operations.read');
  const [items, setItems] = useState<RelatedOperation[]>([]);

  useEffect(() => {
    if (!canRead || !targetId) {
      setItems([]);
      return;
    }
    let active = true;
    operationsApi
      .relatedOperations(targetType, targetId)
      .then((result) => {
        if (active) {
          setItems(result.items ?? []);
        }
      })
      .catch(() => {
        if (active) {
          setItems([]);
        }
      });
    return () => {
      active = false;
    };
  }, [canRead, targetId, targetType]);

  if (!canRead || items.length === 0) {
    return null;
  }

  return (
    <section className="card" aria-labelledby={`related-operations-${targetType}`}>
      <h2 id={`related-operations-${targetType}`}>Related operations</h2>
      <ul className="operations-list">
        {items.map((item) => (
          <li key={item.linkId}>
            <Link to={`/operations/${encodeURIComponent(item.operationId)}`}>
              {item.title}
            </Link>{' '}
            · <span className="badge">{item.state}</span>
            {item.relation ? ` · ${item.relation}` : ''}
          </li>
        ))}
      </ul>
    </section>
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
        const label = `${link.type.replace(/_/g, ' ')} ${link.id}${link.version ? `@${link.version}` : ''}${link.relation ? ` (${link.relation})` : ''}`;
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
              {typeof entry.metadata.status === 'string'
                ? ` · status ${entry.metadata.status}`
                : ''}
              {typeof entry.metadata.waitingStepId === 'string'
                ? ` · waiting at ${entry.metadata.waitingStepId}`
                : ''}
              {entry.correlationId ? ` · correlation ${entry.correlationId}` : ''}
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

export function LinkedRunList({
  runs,
  requests,
}: {
  runs: LinkedRunsResponse['items'];
  requests: LinkedRunsResponse['requests'];
}) {
  if (runs.length === 0 && requests.length === 0) {
    return <EmptyState>No linked workflow runs yet.</EmptyState>;
  }
  return (
    <div className="operations-stack">
      {runs.length > 0 && (
        <ul className="operations-list">
          {runs.map((run) => (
            <li key={run.linkId}>
              <p>
                <Link to={`/runs/${encodeURIComponent(run.runId)}`}>
                  {run.runId}
                </Link>{' '}
                · <span className="badge">{run.status ?? 'unknown'}</span>
                {run.relation ? ` · ${run.relation}` : ''}
                {run.observed ? '' : ' · not observed yet'}
              </p>
              {run.waitingStepId && (
                <p className="small">
                  Waiting at step {run.waitingStepId} in the existing run
                  approval inbox. Operations does not duplicate this decision.
                </p>
              )}
              {run.status === 'failed' && (
                <p className="small">
                  The run failed. Open the run to inspect diagnostics and retry.
                </p>
              )}
            </li>
          ))}
        </ul>
      )}
      {requests.length > 0 && (
        <div>
          <h3>Run requests</h3>
          <ul className="operations-list">
            {requests.map((request) => (
              <li key={request.outboxId}>
                <p>
                  {request.workflowId} v{request.workflowVersion} ·{' '}
                  <span className="badge">{request.status}</span> · key{' '}
                  {request.requestKey}
                </p>
                {request.lastError && (
                  <p className="small">Last error: {request.lastError}</p>
                )}
              </li>
            ))}
          </ul>
        </div>
      )}
    </div>
  );
}

export function ArtifactEvidenceList({
  items,
}: {
  items: ArtifactEvidence[];
}) {
  if (items.length === 0) {
    return <EmptyState>No artifact evidence references yet.</EmptyState>;
  }
  return (
    <ul className="operations-list">
      {items.map((item) => (
        <li key={item.linkId}>
          {item.status === 'available' && item.projectId ? (
            <>
              <p>
                <Link
                  to={`/artifacts?project=${encodeURIComponent(item.projectId)}&artifact=${encodeURIComponent(item.artifactId)}${item.version ? `&version=${item.version}` : ''}`}
                >
                  {item.artifactId}
                  {item.version ? `@${item.version}` : ''}
                </Link>{' '}
                · {item.relation}
                {item.artifactType ? ` · ${item.artifactType}` : ''}
                {item.mediaType ? ` · ${item.mediaType}` : ''}
              </p>
              <p className="small">
                {item.runId ? `Run ${item.runId}` : 'No run source'}
                {item.stepId ? ` · step ${item.stepId}` : ''}
                {item.contentUrl ? (
                  <>
                    {' '}
                    · <a href={item.contentUrl}>Open content</a>
                  </>
                ) : null}
              </p>
            </>
          ) : (
            <p>
              {item.artifactId}
              {item.version ? `@${item.version}` : ''} · {item.relation} ·{' '}
              <span className="badge">unavailable</span>
            </p>
          )}
          {item.status !== 'available' && (
            <p className="small muted">
              The artifact is missing, no longer accessible, or not visible to
              this session.
            </p>
          )}
        </li>
      ))}
    </ul>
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
