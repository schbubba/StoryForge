import { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { api, type ArtifactVersionDetail } from '../api/client';
import { when } from '../lib/format';
import { ArtifactDiff } from './ArtifactDiff';
import { ArtifactPreview } from './ArtifactPreview';
import { ErrorNotice, LoadingState, errorState, type ErrorState } from './Feedback';

export interface ArtifactSelection {
  projectId: string;
  artifactId: string;
  version: number;
}

interface ArtifactDetailProps {
  projectId: string;
  selected: ArtifactSelection;
  onSelect: (selection: ArtifactSelection) => void;
}

export function ArtifactDetail({ projectId, selected, onSelect }: ArtifactDetailProps) {
  const [detail, setDetail] = useState<ArtifactVersionDetail | null>(null);
  const [error, setError] = useState<ErrorState | null>(null);
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    let active = true;
    const load = async () => {
      setError(null);
      setDetail(null);
      if (selected.projectId !== projectId) {
        setBusy(false);
        return;
      }
      setBusy(true);
      try {
        const version = await api.getArtifactVersion(
          projectId,
          selected.artifactId,
          selected.version,
        );
        if (active) {
          setDetail(version);
        }
      } catch (cause) {
        if (active) {
          setError(errorState(cause, () => void load()));
        }
      } finally {
        if (active) {
          setBusy(false);
        }
      }
    };
    void load();
    return () => {
      active = false;
    };
  }, [projectId, selected]);

  return (
    <>
      {busy && <LoadingState label="Loading artifact version…" />}
      {error !== null && <ErrorNotice error={error} />}
      {detail && (
        <section className="artifact-detail">
          <h3>
            {detail.artifactId}@{detail.version}
          </h3>
          <p className="muted small">
            {detail.fileName ? `${detail.fileName} · ` : ''}
            {detail.artifactType} · {detail.mediaType} · {detail.byteLength} bytes ·{' '}
            created {when(detail.createdAt)}
            {detail.runId && (
              <>
                {' '}· run <Link to={`/runs/${detail.runId}`}>{detail.runId}</Link>
              </>
            )}
          </p>
          <p className="muted small">
            Content hash {detail.contentHash ?? '—'}
          </p>
          <ArtifactPreview
            key={`preview:${detail.artifactId}@${detail.version}`}
            detail={detail}
          />

          <p>
            <strong>Parent:</strong>{' '}
            {detail.parents.length === 0 ? (
              <span className="muted">
                This is the first version, so it has no parent.
              </span>
            ) : (
              detail.parents.map((parent) => (
                <button
                  key={`${parent.artifactId}@${parent.version}`}
                  type="button"
                  onClick={() =>
                    onSelect({
                      projectId,
                      artifactId: parent.artifactId,
                      version: parent.version,
                    })
                  }
                >
                  {parent.artifactId}@{parent.version}
                </button>
              ))
            )}
          </p>
          <p>
            <strong>Children:</strong>{' '}
            {detail.children.length === 0 ? (
              <span className="muted">None yet.</span>
            ) : (
              detail.children.map((child) => (
                <button
                  key={`${child.artifactId}@${child.version}`}
                  type="button"
                  onClick={() =>
                    onSelect({
                      projectId,
                      artifactId: child.artifactId,
                      version: child.version,
                    })
                  }
                >
                  {child.artifactId}@{child.version}
                </button>
              ))
            )}
          </p>

          <ArtifactDiff
            key={`diff:${detail.artifactId}@${detail.version}`}
            projectId={projectId}
            detail={detail}
          />
        </section>
      )}
    </>
  );
}
