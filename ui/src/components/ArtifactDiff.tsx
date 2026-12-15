import { useEffect, useRef, useState } from 'react';
import {
  api,
  type ArtifactDiff as ArtifactDiffData,
  type ArtifactVersionDetail,
} from '../api/client';
import { BusyButton, ErrorNotice, errorState, type ErrorState } from './Feedback';

interface ArtifactDiffProps {
  projectId: string;
  detail: ArtifactVersionDetail;
}

export function ArtifactDiff({ projectId, detail }: ArtifactDiffProps) {
  const [diff, setDiff] = useState<ArtifactDiffData | null>(null);
  const [diffError, setDiffError] = useState<ErrorState | null>(null);
  const [diffBusy, setDiffBusy] = useState(false);
  const active = useRef(true);

  useEffect(() => {
    active.current = true;
    return () => {
      active.current = false;
    };
  }, []);

  if (detail.parents.length === 0) {
    return null;
  }

  const compare = async () => {
    setDiffBusy(true);
    setDiffError(null);
    try {
      const nextDiff = await api.getArtifactDiff(
        projectId,
        detail.artifactId,
        detail.version,
      );
      if (!active.current) {
        return;
      }
      setDiff(nextDiff);
    } catch (cause) {
      if (active.current) {
        setDiffError(errorState(cause, () => void compare()));
      }
    } finally {
      if (active.current) {
        setDiffBusy(false);
      }
    }
  };

  return (
    <>
      <BusyButton
        busy={diffBusy}
        busyLabel="Comparing…"
        onClick={() => void compare()}
      >
        Compare with parent
      </BusyButton>
      {diffError !== null && <ErrorNotice error={diffError} />}
      {diff && (
        <div className="table-wrap">
          <table className="table">
            <thead>
              <tr>
                <th>Path</th>
                <th>Before</th>
                <th>After</th>
              </tr>
            </thead>
            <tbody>
              {diff.changes.map((change) => (
                <tr key={change.path}>
                  <td>
                    <code>{change.path}</code>
                  </td>
                  <td className="muted">{change.before ?? '—'}</td>
                  <td>{change.after ?? '—'}</td>
                </tr>
              ))}
              {diff.changes.length === 0 && (
                <tr>
                  <td colSpan={3} className="muted">
                    No changes against the parent.
                  </td>
                </tr>
              )}
            </tbody>
          </table>
        </div>
      )}
    </>
  );
}
