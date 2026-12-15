import { useCallback, useEffect, useRef, useState } from 'react';
import { Link } from 'react-router-dom';
import {
  api,
  type ArtifactDecision,
  type ArtifactVersionDetail,
  type ArtifactVersionSummary,
} from '../api/client';
import { artifactDownloadName, artifactHasRunSource } from '../lib/artifacts';
import { formatBytes, when } from '../lib/format';
import { ArtifactDiff } from './ArtifactDiff';
import { ArtifactPreview } from './ArtifactPreview';
import { ArtifactReviewPanel } from './ArtifactReviewPanel';
import { ErrorNotice, LoadingState, errorState, type ErrorState } from './Feedback';
import { StatusBadge } from './StatusBadge';

export interface ArtifactSelection {
  projectId: string;
  artifactId: string;
  version: number;
}

interface ArtifactDetailProps {
  projectId: string;
  selected: ArtifactSelection;
  onSelect: (selection: ArtifactSelection) => void;
  versions?: ArtifactVersionSummary[];
  compareVersion?: number | null;
  autoCompare?: boolean;
  onCompareVersionChange?: (version: number | null) => void;
  actor?: string | null;
  scopes?: string[] | null;
  onReviewChanged?: () => void;
}

export function ArtifactDetail({
  projectId,
  selected,
  onSelect,
  versions = [],
  compareVersion = null,
  autoCompare = false,
  onCompareVersionChange,
  actor = null,
  scopes = null,
  onReviewChanged,
}: ArtifactDetailProps) {
  const [detail, setDetail] = useState<ArtifactVersionDetail | null>(null);
  const [error, setError] = useState<ErrorState | null>(null);
  const [busy, setBusy] = useState(false);
  const [reloadDetailToken, setReloadDetailToken] = useState(0);
  const contentRequests = useRef(new Map<string, Promise<string>>());
  const lastSelection = useRef<string | null>(null);
  const selectedProjectId = selected.projectId;
  const selectedArtifactId = selected.artifactId;
  const selectedVersion = selected.version;

  useEffect(() => {
    let active = true;
    const selectionKey = `${selectedProjectId}:${selectedArtifactId}:${selectedVersion}`;
    const selectionChanged = lastSelection.current !== selectionKey;
    lastSelection.current = selectionKey;
    const load = async () => {
      setError(null);
      if (selectionChanged) {
        setDetail(null);
      }
      if (selectedProjectId !== projectId) {
        setBusy(false);
        return;
      }
      setBusy(true);
      try {
        const version = await api.getArtifactVersion(
          projectId,
          selectedArtifactId,
          selectedVersion,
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
  }, [
    projectId,
    selectedProjectId,
    selectedArtifactId,
    selectedVersion,
    reloadDetailToken,
  ]);

  const loadContent = useCallback((link: string) => {
    const cached = contentRequests.current.get(link);
    if (cached) {
      return cached;
    }
    const request = api.artifactContent(link);
    contentRequests.current.set(link, request);
    request.catch(() => {
      if (contentRequests.current.get(link) === request) {
        contentRequests.current.delete(link);
      }
    });
    return request;
  }, []);

  return (
    <>
      {busy && <LoadingState label="Loading artifact version…" />}
      {error !== null && <ErrorNotice error={error} />}
      {detail && (
        <section className="artifact-detail">
          <div className="artifact-detail-header">
            <div>
              <h3>
                {detail.artifactId}@{detail.version}
              </h3>
              <p className="muted small">
                {detail.fileName
                  ? `${artifactDownloadName(detail)} · `
                  : ''}
                {detail.artifactType} · {detail.mediaType} ·{' '}
                {formatBytes(detail.byteLength)} · created{' '}
                {when(detail.createdAt)}
              </p>
            </div>
            {detail.contentLink && (
              <div className="actions">
                <a
                  href={detail.contentLink}
                  download={artifactDownloadName(detail)}
                >
                  Download
                </a>
              </div>
            )}
          </div>

          <dl className="facts artifact-facts">
            <dt>Status</dt>
            <dd>
              <StatusBadge status={detail.status} />
            </dd>
            <dt>Media type</dt>
            <dd>{detail.mediaType || 'unknown'}</dd>
            <dt>Size</dt>
            <dd>
              {formatBytes(detail.byteLength)} ({detail.byteLength} bytes)
            </dd>
            <dt>Content hash</dt>
            <dd>
              <code>{detail.contentHash ?? '—'}</code>
            </dd>
            {detail.episodeId && (
              <>
                <dt>Episode</dt>
                <dd>{detail.episodeId}</dd>
              </>
            )}
            {detail.decision && (
              <>
                <dt>Decision</dt>
                <dd>
                  <StatusBadge status={detail.decision.decision} /> by{' '}
                  <strong>{detail.decision.actor}</strong> ·{' '}
                  {when(detail.decision.decidedAt)}
                  {detail.decision.comment && (
                    <div className="muted small">
                      Note: {detail.decision.comment}
                    </div>
                  )}
                </dd>
              </>
            )}
            <dt>Producing run</dt>
            <dd>
              {artifactHasRunSource(detail.artifactType) && detail.runId ? (
                <Link to={`/runs/${encodeURIComponent(detail.runId)}`}>
                  {detail.runId}
                </Link>
              ) : detail.artifactType === 'revision' ? (
                <span className="muted">Revision version; no run recorded.</span>
              ) : (
                <span className="muted">No producing run.</span>
              )}
            </dd>
            <dt>Producing step</dt>
            <dd>
              {artifactHasRunSource(detail.artifactType) &&
              detail.runId &&
              detail.stepId ? (
                <>
                  <Link
                    to={`/runs/${encodeURIComponent(detail.runId)}#step-${encodeURIComponent(
                      detail.stepId,
                    )}-${detail.attempt}`}
                  >
                    {detail.stepId}
                  </Link>
                  {detail.attempt > 0 && (
                    <span className="muted"> · attempt {detail.attempt}</span>
                  )}
                </>
              ) : (
                <span className="muted">No producing step.</span>
              )}
            </dd>
          </dl>

          <ArtifactPreview
            key={`preview:${detail.artifactId}@${detail.version}`}
            detail={detail}
            loadContent={loadContent}
          />

          <div className="artifact-lineage">
            <p>
              <strong>Parents:</strong>{' '}
              {detail.parents.length === 0 ? (
                <span className="muted">
                  This is the first version, so it has no parent.
                </span>
              ) : (
                detail.parents.map((parent) => (
                  <button
                    key={`${parent.artifactId}@${parent.version}-${parent.role}`}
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
                    {parent.role ? ` (${parent.role})` : ''}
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
                    key={`${child.artifactId}@${child.version}-${child.role}`}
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
                    {child.role ? ` (${child.role})` : ''}
                  </button>
                ))
              )}
            </p>
          </div>

          <ArtifactDiff
            key={`diff:${detail.artifactId}@${detail.version}`}
            projectId={projectId}
            detail={detail}
            versions={versions}
            loadContent={loadContent}
            compareVersion={compareVersion}
            autoCompare={autoCompare}
            onCompareVersionChange={onCompareVersionChange}
          />

          {detail.artifactType !== 'upload' && (
            <ArtifactReviewPanel
              projectId={projectId}
              artifactId={detail.artifactId}
              version={detail.version}
              decision={detail.decision ?? null}
              actor={actor}
              scopes={scopes}
              onDecisionRecorded={(decision: ArtifactDecision) => {
                setDetail((current) =>
                  current ? { ...current, decision } : current,
                );
                onReviewChanged?.();
              }}
              onDecisionConflict={() => {
                setReloadDetailToken((value) => value + 1);
                onReviewChanged?.();
              }}
              onOpenVersion={(version) =>
                onSelect({
                  projectId,
                  artifactId: detail.artifactId,
                  version,
                })
              }
              onRevisionChanged={() => {
                setReloadDetailToken((value) => value + 1);
                onReviewChanged?.();
              }}
              onArtifactsChanged={() => onReviewChanged?.()}
            />
          )}
        </section>
      )}
    </>
  );
}
