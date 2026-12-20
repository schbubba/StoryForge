import { Link } from 'react-router-dom';
import {
  diagnosticLinks,
  severityLabel,
  severityTone,
  type DiagnosticFingerprintGroup,
} from '../../lib/diagnostics';
import { oneLine, when } from '../../lib/format';

interface DiagnosticGroupsProps {
  groups: DiagnosticFingerprintGroup[];
}

export function DiagnosticGroups({ groups }: DiagnosticGroupsProps) {
  if (groups.length === 0) {
    return null;
  }

  return (
    <>
      <h3>Fingerprint groups</h3>
      <div className="diagnostic-groups">
        {groups.map((group) => (
          <details className="diagnostic-group" key={group.key}>
            <summary>
              <span
                className={`diagnostic-severity severity-${severityTone(
                  group.severity,
                )}`}
              >
                {severityLabel(group.severity)}
              </span>{' '}
              <code>{group.code}</code>{' '}
              <span>{oneLine(group.message)}</span>{' '}
              <span className="muted small">
                {group.count}{' '}
                {group.count === 1 ? 'occurrence' : 'occurrences'} · last{' '}
                {when(group.lastSeenAt)}
              </span>
            </summary>
            <ul className="diagnostic-group-list">
              {group.occurrences.map((occurrence) => {
                const links = diagnosticLinks(occurrence);
                return (
                  <li key={occurrence.occurrenceId}>
                    <span className="muted">{when(occurrence.timestamp)}</span>{' '}
                    <code>{occurrence.operation}</code>{' '}
                    {links.runPath && occurrence.runId && (
                      <>
                        <Link to={links.runPath}>
                          Run {occurrence.runId}
                        </Link>{' '}
                      </>
                    )}
                    {links.stepPath && occurrence.stepId && (
                      <Link to={links.stepPath}>
                        Step {occurrence.stepId}
                      </Link>
                    )}
                  </li>
                );
              })}
            </ul>
          </details>
        ))}
      </div>
    </>
  );
}
