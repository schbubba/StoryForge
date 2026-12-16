import { Link } from 'react-router-dom';
import type { QaBlocker } from '../api/client';
import { artifactBrowserUrl } from '../lib/artifacts';

export function QaBlockerList({
  projectId,
  blockers,
}: {
  projectId: string;
  blockers: QaBlocker[];
}) {
  if (blockers.length === 0) {
    return null;
  }
  return (
    <ul className="qa-blocker-list">
      {blockers.map((blocker, index) => (
        <li key={`${blocker.code}:${blocker.artifactId}@${blocker.version}:${index}`}>
          <span>{blocker.message}</span> <code>{blocker.code}</code>{' '}
          <Link
            to={artifactBrowserUrl(
              projectId,
              blocker.artifactId,
              blocker.version,
            )}
          >
            Open {blocker.artifactId}@{blocker.version}
          </Link>
        </li>
      ))}
    </ul>
  );
}
