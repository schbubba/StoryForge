import { useEffect, useRef, useState } from 'react';
import { Link } from 'react-router-dom';
import {
  api,
  ApiError,
  type ProjectDetail,
  type QaBlocker,
  type QaStatus,
} from '../api/client';
import { hasPermission, permissionRequiredText } from '../lib/permissions';
import { artifactBrowserUrl } from '../lib/artifacts';
import { loadProjectFamilies } from '../lib/artifactFamilies';
import {
  exportLineageSources,
  type ExportLineageSource,
} from '../lib/deliverables';
import {
  EXPORT_FORMAT_LABEL,
  buildStoredExport,
  exportDownloadUrl,
  loadStoredExport,
  saveStoredExport,
  type StoredExport,
} from '../lib/exportStorage';
import { formatBytes, when } from '../lib/format';
import {
  BusyButton,
  ErrorNotice,
  LoadingState,
  PermissionDenied,
  errorState,
  type ErrorState,
} from './Feedback';
import { QaBlockerList } from './QaBlockerList';

interface ProjectExportPanelProps {
  projectId: string;
  project: ProjectDetail;
  scopes: string[] | null;
  permissions?: string[] | null;
  refreshToken?: number;
}

type ExportErrorState = ErrorState & {
  blockers: QaBlocker[];
  blocked: boolean;
};

function LineageList({
  projectId,
  sources,
}: {
  projectId: string;
  sources: ExportLineageSource[];
}) {
  if (sources.length === 0) {
    return (
      <p className="muted small">No source artifact versions were recorded.</p>
    );
  }
  return (
    <ul className="export-lineage">
      {sources.map((source) => (
        <li key={`${source.artifactId}@${source.version}`}>
          <Link
            to={artifactBrowserUrl(
              projectId,
              source.artifactId,
              source.version,
            )}
          >
            {source.artifactId}@{source.version}
          </Link>
          {source.runId && (
            <>
              {' '}
              · <Link to={`/runs/${source.runId}`}>Run {source.runId}</Link>
            </>
          )}
        </li>
      ))}
    </ul>
  );
}

export function ProjectExportPanel({
  projectId,
  project,
  scopes,
  permissions = null,
  refreshToken = 0,
}: ProjectExportPanelProps) {
  const [qa, setQa] = useState<QaStatus | null>(null);
  const [qaLoading, setQaLoading] = useState(true);
  const [qaError, setQaError] = useState<ErrorState | null>(null);
  const [qaReloadToken, setQaReloadToken] = useState(0);
  const [exportBusy, setExportBusy] = useState(false);
  const [exportError, setExportError] = useState<ExportErrorState | null>(null);
  const [lastExport, setLastExport] = useState<StoredExport | null>(() =>
    loadStoredExport(projectId),
  );
  const alive = useRef(true);
  const busyRef = useRef(false);
  const scopesLoaded = scopes !== null;
  const canRun = hasPermission(permissions, scopes, 'project.export', 'run');
  const canRead = hasPermission(permissions, scopes, 'artifact.read', 'read');

  useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
    };
  }, []);

  useEffect(() => {
    let active = true;
    setQaLoading(true);
    setQaError(null);
    api
      .getProjectQaStatus(projectId)
      .then((status) => {
        if (active) {
          setQa(status);
        }
      })
      .catch((cause: unknown) => {
        if (active) {
          setQaError(
            errorState(cause, () => setQaReloadToken((value) => value + 1)),
          );
        }
      })
      .finally(() => {
        if (active) {
          setQaLoading(false);
        }
      });
    return () => {
      active = false;
    };
  }, [projectId, refreshToken, qaReloadToken]);

  const createExport = async () => {
    if (!alive.current || busyRef.current || !canRun) {
      return;
    }
    busyRef.current = true;
    setExportBusy(true);
    setExportError(null);
    try {
      const latestArtifacts = await loadProjectFamilies(projectId);
      if (!alive.current) {
        return;
      }
      const file = await api.createExport(projectId);
      if (!alive.current) {
        return;
      }
      const stored = buildStoredExport(
        projectId,
        file,
        exportLineageSources(latestArtifacts),
      );
      setLastExport(stored);
      saveStoredExport(projectId, stored);
    } catch (cause) {
      if (!alive.current) {
        return;
      }
      const isBlocked = cause instanceof ApiError && cause.status === 409;
      const blockers = cause instanceof ApiError ? cause.blockers : [];
      setExportError({
        ...errorState(
          cause,
          isBlocked ? undefined : () => void createExport(),
        ),
        blockers,
        blocked: isBlocked,
      });
    } finally {
      busyRef.current = false;
      if (alive.current) {
        setExportBusy(false);
      }
    }
  };

  const gateBlockers = qa?.gate.blockers ?? [];
  const gateBlocked =
    qa !== null &&
    qaError === null &&
    (!qa.gate.ready || gateBlockers.length > 0);
  const noApprovedArtifacts =
    qa !== null &&
    qaError === null &&
    !gateBlocked &&
    qa.summary.approved === 0;
  const serverBlockers = exportError?.blockers ?? [];
  const blocked = gateBlocked || exportError?.blocked === true;
  const archived = project.status !== 'active';

  return (
    <section
      className="card project-section project-export"
      aria-labelledby="project-export-heading"
    >
      <h2 id="project-export-heading" tabIndex={-1}>
        Export
      </h2>
      <p className="muted small">
        Export approved artifact versions and uploaded files as one file. This
        host offers one export format. The file includes source artifact
        versions and run links below.
      </p>
      {qaLoading && qa === null && qaError === null && (
        <LoadingState label="Checking export gate…" />
      )}
      {qaError !== null && <ErrorNotice error={qaError} />}
      {gateBlocked && (
        <div className="qa-gate qa-gate-blocked export-gate-blocked">
          <h3>Export blocked by the review gate</h3>
          <p>
            The review gate is open. Complete every review blocker before you
            export.
          </p>
          <QaBlockerList projectId={projectId} blockers={gateBlockers} />
        </div>
      )}
      {exportError !== null && (
        <ErrorNotice
          title={
            exportError.blocked
              ? exportError.blockers.length > 0
                ? 'Export blocked by the QA gate'
                : 'Export blocked'
              : 'Export failed'
          }
          error={exportError}
        >
          {serverBlockers.length > 0 && (
            <div className="export-blockers">
              <p>The open QA gate has these blockers:</p>
              <QaBlockerList projectId={projectId} blockers={serverBlockers} />
            </div>
          )}
          {exportError.blocked && serverBlockers.length === 0 && (
            <p>
              <Link to={`/artifacts?project=${encodeURIComponent(projectId)}`}>
                Review artifact versions
              </Link>{' '}
              in the artifact browser.
            </p>
          )}
        </ErrorNotice>
      )}
      {scopesLoaded && !canRun && (
        <PermissionDenied>
          {permissionRequiredText('Exporting', 'project.export', permissions) ?? (
            <>
              Exporting needs the run scope. This session has:{' '}
              {scopes?.join(', ') || 'none'}.
            </>
          )}
        </PermissionDenied>
      )}
      {scopesLoaded &&
        canRun &&
        qa !== null &&
        qaError === null &&
        !qaLoading &&
        !blocked && (
          <>
            {archived ? (
              <p className="notice notice-warning" role="status">
                This project is archived. Restore it before you export.
              </p>
            ) : noApprovedArtifacts ? (
              <p className="notice notice-warning" role="status">
                Export needs at least one approved artifact version. Approve an
                artifact version in the review flow first.
              </p>
            ) : (
              <div className="export-controls">
                <label className="field export-format">
                  <span>Format</span>
                  <select defaultValue="markdown" disabled={exportBusy}>
                    <option value="markdown">{EXPORT_FORMAT_LABEL}</option>
                  </select>
                </label>
                <div className="actions">
                  <BusyButton
                    className="primary"
                    busy={exportBusy}
                    busyLabel="Exporting…"
                    onClick={() => void createExport()}
                  >
                    Export project
                  </BusyButton>
                </div>
                {exportBusy && (
                  <p className="muted small" role="status">
                    Exporting approved artifacts into one file…
                  </p>
                )}
              </div>
            )}
          </>
        )}
      {lastExport !== null && (
        <div className="export-complete" aria-busy={exportBusy}>
          <h3>Export completed</h3>
          <p role="status">
            <strong>{lastExport.export.fileName}</strong> ·{' '}
            {EXPORT_FORMAT_LABEL} ·{' '}
            {formatBytes(lastExport.export.sizeBytes)} ·{' '}
            {when(lastExport.export.createdAt)}
          </p>
          <dl className="facts">
            <dt>Export ID</dt>
            <dd>
              <code>{lastExport.export.exportId}</code>
            </dd>
          </dl>
          {canRead ? (
            <div className="actions">
              <a
                href={exportDownloadUrl(lastExport.export.exportId)}
                download={lastExport.export.fileName}
              >
                Download export
              </a>
            </div>
          ) : (
            scopesLoaded && (
              <PermissionDenied>
                {permissionRequiredText(
                  'Downloading an export',
                  'artifact.read',
                  permissions,
                ) ?? (
                  <>
                    Downloading an export needs the read scope. This session
                    has: {scopes?.join(', ') || 'none'}.
                  </>
                )}
              </PermissionDenied>
            )
          )}
          <h4>Source lineage</h4>
          <LineageList projectId={projectId} sources={lastExport.sources} />
        </div>
      )}
    </section>
  );
}
